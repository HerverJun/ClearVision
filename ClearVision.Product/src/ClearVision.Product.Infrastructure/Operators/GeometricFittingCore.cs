// GeometricFittingCore.cs
// GeometricFittingOperator 纯托管核心逻辑（零 OpenCV 依赖）：
// - 输入端口规范化（大小写不敏感匹配与冲突拦截，保留扩展键）
// - 参数与输入点集严格 InvariantCulture / IsFinite 解析（拒绝 bool、千分位逗号、NaN/Infinity）
// - 自适应上采样倍率与 <= 32768px 大画布安全几何辅助（线段二分、圆/椭圆离散采样）
// - 28 变体精确图像输入契约提供者（GeometricFittingImageContractProvider）

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 几何拟合参数校验与执行参数快照（纯托管，零 OpenCV 依赖）。
/// </summary>
public sealed record GeometricFittingParameters(
    string FitType,
    string PointSource,
    double Threshold,
    int MinArea,
    double EdgeSigma,
    double EdgeLowThreshold,
    double EdgeHighThreshold,
    int MinPoints,
    string ContourSelection,
    string RobustMethod,
    int RansacIterations,
    double RansacInlierThreshold);

/// <summary>
/// 纯托管二维线段（用于大画布二分与曲线离散绘制，规避 OpenCV 定点坐标溢出）。
/// </summary>
public readonly record struct GeometricFittingLineSegment(
    double X1,
    double Y1,
    double X2,
    double Y2);

/// <summary>
/// GeometricFittingOperator 的纯托管核心辅助工具（零 OpenCV 依赖）。
/// </summary>
public static class GeometricFittingCore
{
    public const int MaxCanvasDimension = 32768;
    public const int DefaultContourUpscale = 4;
    public const long MaxUpsampledPixels = 32_000_000;
    public const int MaxLineSegmentSpan = 8192;
    public const double SafeOpenCvCoordLimit = 16000.0;

    private static readonly string[] CanonicalInputPorts = ["Image", "Points"];
    private static readonly string[] ValidFitTypes = ["Line", "Circle", "Ellipse"];
    private static readonly string[] ValidPointSources = ["ThresholdContour", "SubpixelEdges", "InputPoints"];
    private static readonly string[] ValidContourSelections = ["LargestContour", "BestResidual", "AllContours"];
    private static readonly string[] ValidRobustMethods = ["LeastSquares", "Ransac", "GeoHuber", "GeoTukey", "RansacGeoTukey"];

    /// <summary>
    /// 仅对声明的 Image / Points 输入端口执行大小写不敏感匹配与原位规范化写回，
    /// 拒绝大小写冲突（如同时存在 Image 与 image），严禁拒绝其他扩展键，严禁克隆新字典。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        foreach (var canonical in CanonicalInputPorts)
        {
            List<string>? matches = null;
            foreach (var key in inputs.Keys)
            {
                if (string.Equals(key, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    matches ??= [];
                    matches.Add(key);
                }
            }

            if (matches is null || matches.Count == 0)
            {
                continue;
            }

            if (matches.Count > 1)
            {
                error = $"Conflicting input port keys differing only by case for '{canonical}': {string.Join(", ", matches)}.";
                return false;
            }

            var actualKey = matches[0];
            if (!string.Equals(actualKey, canonical, StringComparison.Ordinal))
            {
                var value = inputs[actualKey];
                inputs.Remove(actualKey);
                inputs[canonical] = value;
            }
        }

        return true;
    }

    /// <summary>
    /// 严格解析并校验全部算子参数（InvariantCulture、拒绝 bool、千分位逗号与 NaN/Infinity）。
    /// </summary>
    public static bool TryParseParameters(
        Operator @operator,
        out GeometricFittingParameters parameters,
        out string error)
    {
        parameters = default!;
        error = string.Empty;

        if (@operator is null)
        {
            error = "Operator cannot be null.";
            return false;
        }

        if (!TryReadStringParam(@operator, "PointSource", "ThresholdContour", out var pointSource))
        {
            error = "PointSource must be a valid string.";
            return false;
        }

        if (!TryMatchCanonical(pointSource, ValidPointSources, out pointSource))
        {
            error = $"PointSource must be one of: {string.Join(", ", ValidPointSources)}";
            return false;
        }

        if (!TryReadStringParam(@operator, "FitType", "Circle", out var fitType))
        {
            error = "FitType must be a valid string.";
            return false;
        }

        if (!TryMatchCanonical(fitType, ValidFitTypes, out fitType))
        {
            error = $"FitType must be one of: {string.Join(", ", ValidFitTypes)}";
            return false;
        }

        if (!TryReadStringParam(@operator, "ContourSelection", "BestResidual", out var contourSelection))
        {
            error = "ContourSelection must be a valid string.";
            return false;
        }

        if (!TryMatchCanonical(contourSelection, ValidContourSelections, out contourSelection))
        {
            error = "ContourSelection must be LargestContour, BestResidual, or AllContours.";
            return false;
        }

        if (!TryReadStringParam(@operator, "RobustMethod", "LeastSquares", out var robustMethod))
        {
            error = "RobustMethod must be a valid string.";
            return false;
        }

        if (!TryMatchCanonical(robustMethod, ValidRobustMethods, out robustMethod))
        {
            error = $"RobustMethod must be one of: {string.Join(", ", ValidRobustMethods)}";
            return false;
        }

        if (!TryReadDoubleParam(@operator, "Threshold", 127.0, out var threshold))
        {
            error = "Threshold must be a finite numeric value.";
            return false;
        }

        if (!TryReadIntParam(@operator, "MinArea", 100, out var minArea))
        {
            error = "MinArea must be a valid integer.";
            return false;
        }

        if (pointSource.Equals("ThresholdContour", StringComparison.OrdinalIgnoreCase))
        {
            if (!double.IsFinite(threshold) || threshold < 0.0 || threshold > 255.0)
            {
                error = "Threshold must be between 0 and 255.";
                return false;
            }

            if (minArea < 0)
            {
                error = "MinArea must be non-negative.";
                return false;
            }
        }

        if (!TryReadDoubleParam(@operator, "EdgeSigma", 1.2, out var edgeSigma))
        {
            error = "EdgeSigma must be a finite numeric value.";
            return false;
        }

        if (!TryReadDoubleParam(@operator, "EdgeLowThreshold", 25.0, out var edgeLow))
        {
            error = "EdgeLowThreshold must be a finite numeric value.";
            return false;
        }

        if (!TryReadDoubleParam(@operator, "EdgeHighThreshold", 60.0, out var edgeHigh))
        {
            error = "EdgeHighThreshold must be a finite numeric value.";
            return false;
        }

        if (pointSource.Equals("SubpixelEdges", StringComparison.OrdinalIgnoreCase))
        {
            if (!double.IsFinite(edgeSigma) || edgeSigma < 0.2 || edgeSigma > 10.0)
            {
                error = "EdgeSigma must be between 0.2 and 10.0.";
                return false;
            }

            if (!double.IsFinite(edgeLow) || edgeLow < 1.0 || edgeLow > 255.0)
            {
                error = "EdgeLowThreshold must be between 1.0 and 255.0.";
                return false;
            }

            if (!double.IsFinite(edgeHigh) || edgeHigh < 1.0 || edgeHigh > 255.0)
            {
                error = "EdgeHighThreshold must be between 1.0 and 255.0.";
                return false;
            }

            if (edgeLow > edgeHigh)
            {
                error = "EdgeLowThreshold cannot exceed EdgeHighThreshold.";
                return false;
            }
        }

        if (!TryReadIntParam(@operator, "MinPoints", 5, out var minPoints))
        {
            error = "MinPoints must be a valid integer.";
            return false;
        }

        if (minPoints < 3 || minPoints > 10000)
        {
            error = "MinPoints must be between 3 and 10000.";
            return false;
        }

        if (!TryReadIntParam(@operator, "RansacIterations", 200, out var ransacIterations))
        {
            error = "RansacIterations must be a valid integer.";
            return false;
        }

        if (ransacIterations < 10 || ransacIterations > 5000)
        {
            error = "RansacIterations must be between 10 and 5000.";
            return false;
        }

        if (!TryReadDoubleParam(@operator, "RansacInlierThreshold", 2.0, out var ransacInlierThreshold))
        {
            error = "RansacInlierThreshold must be a finite numeric value.";
            return false;
        }

        if (!double.IsFinite(ransacInlierThreshold) || ransacInlierThreshold < 0.1 || ransacInlierThreshold > 100.0)
        {
            error = "RansacInlierThreshold must be between 0.1 and 100.0.";
            return false;
        }

        parameters = new GeometricFittingParameters(
            FitType: fitType,
            PointSource: pointSource,
            Threshold: threshold,
            MinArea: minArea,
            EdgeSigma: edgeSigma,
            EdgeLowThreshold: edgeLow,
            EdgeHighThreshold: edgeHigh,
            MinPoints: minPoints,
            ContourSelection: contourSelection,
            RobustMethod: robustMethod,
            RansacIterations: ransacIterations,
            RansacInlierThreshold: ransacInlierThreshold);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static int GetTheoreticalMinPoints(string fitType) =>
        fitType.Trim().ToLowerInvariant() switch
        {
            "line" => 2,
            "ellipse" => 5,
            _ => 3
        };

    public static GeoRobustEstimator ResolveGeoEstimator(string robustMethod, out string canonicalName)
    {
        switch (robustMethod.Trim().ToLowerInvariant())
        {
            case "geohuber":
                canonicalName = "GeoHuber";
                return GeoRobustEstimator.Huber;
            case "geotukey":
                canonicalName = "GeoTukey";
                return GeoRobustEstimator.Tukey;
            case "ransacgeotukey":
                canonicalName = "RansacGeoTukey";
                return GeoRobustEstimator.RansacTukey;
            case "ransac":
                canonicalName = "Ransac";
                return GeoRobustEstimator.Ransac;
            default:
                canonicalName = "LeastSquares";
                return GeoRobustEstimator.L2;
        }
    }

    public static bool IsValidCanvasDimensions(int width, int height) =>
        width > 0 && height > 0 && width <= MaxCanvasDimension && height <= MaxCanvasDimension;

    /// <summary>
    /// 在不超过 OpenCV 尺寸上限与像素预算的前提下计算安全的轮廓上采样倍率。
    /// </summary>
    public static int ComputeEffectiveContourUpscale(
        int width,
        int height,
        int requestedUpscale = DefaultContourUpscale,
        int maxDimension = MaxCanvasDimension,
        long maxPixels = MaxUpsampledPixels)
    {
        if (width <= 0 || height <= 0 || requestedUpscale <= 1)
        {
            return 1;
        }

        var maxDim = Math.Max(width, height);
        var basePixels = (long)width * height;
        for (var scale = requestedUpscale; scale >= 1; scale--)
        {
            if ((long)maxDim * scale <= maxDimension && basePixels * scale * scale <= maxPixels)
            {
                return scale;
            }
        }

        return 1;
    }

    /// <summary>
    /// 纯托管输入点集多态解析（支持 GeoPoint2D / Position / DevernayEdgePoint / ArcCaliperPoint / 字典 X,Y / 反射 X,Y 属性），
    /// 严格拒绝 NaN/Infinity、千分位逗号字符串与 bool。
    /// </summary>
    public static bool TryExtractInputPoints(
        Dictionary<string, object>? inputs,
        out GeoPoint2D[] points,
        out string error)
    {
        points = Array.Empty<GeoPoint2D>();
        error = string.Empty;

        if (inputs is null || !inputs.TryGetValue("Points", out var raw) || raw is null)
        {
            error = "PointSource=InputPoints requires a non-empty Points input.";
            return false;
        }

        if (raw is string || raw is not IEnumerable enumerable)
        {
            error = "Points input must be an enumerable point collection.";
            return false;
        }

        var list = new List<GeoPoint2D>();
        var index = 0;
        foreach (var item in enumerable)
        {
            if (item is null)
            {
                index++;
                continue;
            }

            if (!TryConvertPointItem(item, out var pt, out var itemError))
            {
                error = $"Invalid point at index {index}: {itemError}";
                return false;
            }

            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            {
                error = $"Non-finite coordinate at index {index}: ({pt.X}, {pt.Y}).";
                return false;
            }

            list.Add(pt);
            index++;
        }

        if (list.Count == 0)
        {
            error = "No valid finite 2D coordinates found in Points input.";
            return false;
        }

        points = list.ToArray();
        return true;
    }

    /// <summary>
    /// 将长线段迭代二分为若干短线段（单段水平/垂直跨度不超过 maxSpan），规避大画布绘图溢出。
    /// </summary>
    public static IReadOnlyList<GeometricFittingLineSegment> BisectLineSegment(
        double x1,
        double y1,
        double x2,
        double y2,
        int maxSpan = MaxLineSegmentSpan)
    {
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
        {
            return Array.Empty<GeometricFittingLineSegment>();
        }

        var spanLimit = Math.Max(1, maxSpan);
        var dx = Math.Abs(x2 - x1);
        var dy = Math.Abs(y2 - y1);
        var maxDelta = Math.Max(dx, dy);
        if (maxDelta <= spanLimit)
        {
            return [new GeometricFittingLineSegment(x1, y1, x2, y2)];
        }

        var segments = new List<GeometricFittingLineSegment>();
        var stack = new Stack<(double x1, double y1, double x2, double y2, int depth)>();
        stack.Push((x1, y1, x2, y2, 0));

        while (stack.Count > 0)
        {
            var seg = stack.Pop();
            var segSpan = Math.Max(Math.Abs(seg.x2 - seg.x1), Math.Abs(seg.y2 - seg.y1));
            if (segSpan <= spanLimit || seg.depth >= 16)
            {
                segments.Add(new GeometricFittingLineSegment(seg.x1, seg.y1, seg.x2, seg.y2));
                continue;
            }

            var mx = seg.x1 + ((seg.x2 - seg.x1) * 0.5);
            var my = seg.y1 + ((seg.y2 - seg.y1) * 0.5);
            stack.Push((mx, my, seg.x2, seg.y2, seg.depth + 1));
            stack.Push((seg.x1, seg.y1, mx, my, seg.depth + 1));
        }

        return segments;
    }

    /// <summary>
    /// 将圆弧/整圆离散采样为短弦线段集合，便于大画布局部 SubMat 安全绘制。
    /// </summary>
    public static IReadOnlyList<GeometricFittingLineSegment> SampleCircleArcSegments(
        double centerX,
        double centerY,
        double radius,
        double startAngleRad = 0.0,
        double endAngleRad = Math.PI * 2.0,
        double maxChordErrorPx = 0.5,
        int maxSegments = 512)
    {
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !double.IsFinite(radius) || radius <= 0.0 ||
            !double.IsFinite(startAngleRad) || !double.IsFinite(endAngleRad))
        {
            return Array.Empty<GeometricFittingLineSegment>();
        }

        var sweep = endAngleRad - startAngleRad;
        if (Math.Abs(sweep) <= 1e-12)
        {
            return Array.Empty<GeometricFittingLineSegment>();
        }

        var err = double.IsFinite(maxChordErrorPx) && maxChordErrorPx > 0.01 ? maxChordErrorPx : 0.5;
        var ratio = Math.Clamp(1.0 - (err / Math.Max(radius, err)), -1.0, 1.0);
        var maxStep = Math.Max(2.0 * Math.Acos(ratio), 1e-3);
        var count = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / maxStep), 12, Math.Max(12, maxSegments));

        var segments = new List<GeometricFittingLineSegment>(count);
        var prevX = centerX + (radius * Math.Cos(startAngleRad));
        var prevY = centerY + (radius * Math.Sin(startAngleRad));
        for (var i = 1; i <= count; i++)
        {
            var angle = startAngleRad + (sweep * i / count);
            var nextX = centerX + (radius * Math.Cos(angle));
            var nextY = centerY + (radius * Math.Sin(angle));
            segments.Add(new GeometricFittingLineSegment(prevX, prevY, nextX, nextY));
            prevX = nextX;
            prevY = nextY;
        }

        return segments;
    }

    /// <summary>
    /// 将旋转椭圆离散采样为短弦线段集合，便于大画布局部 SubMat 安全绘制。
    /// </summary>
    public static IReadOnlyList<GeometricFittingLineSegment> SampleEllipseSegments(
        double centerX,
        double centerY,
        double majorAxis,
        double minorAxis,
        double angleDegrees,
        int maxSegments = 256)
    {
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) ||
            !double.IsFinite(majorAxis) || !double.IsFinite(minorAxis) ||
            !double.IsFinite(angleDegrees) ||
            majorAxis <= 0.0 || minorAxis <= 0.0)
        {
            return Array.Empty<GeometricFittingLineSegment>();
        }

        var a = majorAxis * 0.5;
        var b = minorAxis * 0.5;
        var angleRad = angleDegrees * Math.PI / 180.0;
        var cosA = Math.Cos(angleRad);
        var sinA = Math.Sin(angleRad);

        var maxR = Math.Max(a, b);
        var count = Math.Clamp((int)Math.Ceiling(2.0 * Math.PI * Math.Sqrt(Math.Max(maxR, 1.0)) * 1.5), 24, Math.Max(24, maxSegments));
        var segments = new List<GeometricFittingLineSegment>(count);

        var prevX = centerX + (a * cosA);
        var prevY = centerY + (a * sinA);
        for (var i = 1; i <= count; i++)
        {
            var t = (2.0 * Math.PI * i) / count;
            var lx = a * Math.Cos(t);
            var ly = b * Math.Sin(t);
            var nextX = centerX + (lx * cosA) - (ly * sinA);
            var nextY = centerY + (lx * sinA) + (ly * cosA);
            segments.Add(new GeometricFittingLineSegment(prevX, prevY, nextX, nextY));
            prevX = nextX;
            prevY = nextY;
        }

        return segments;
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case bool:
                value = double.NaN;
                return false;
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case string str:
            {
                var trimmed = str.Trim();
                if (trimmed.Length == 0 || trimmed.Contains(',', StringComparison.Ordinal))
                {
                    value = double.NaN;
                    return false;
                }

                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                    double.IsFinite(parsed))
                {
                    value = parsed;
                    return true;
                }

                value = double.NaN;
                return false;
            }
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd) && double.IsFinite(jd))
                {
                    value = jd;
                    return true;
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    var text = je.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(text) &&
                        !text.Contains(',', StringComparison.Ordinal) &&
                        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd) &&
                        double.IsFinite(jsd))
                    {
                        value = jsd;
                        return true;
                    }
                }

                value = double.NaN;
                return false;
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        switch (raw)
        {
            case bool:
                value = 0;
                return false;
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case float f when double.IsFinite(f) && Math.Truncate(f) == f && f >= int.MinValue && f <= int.MaxValue:
                value = (int)f;
                return true;
            case double d when double.IsFinite(d) && Math.Truncate(d) == d && d >= int.MinValue && d <= int.MaxValue:
                value = (int)d;
                return true;
            case decimal dec when Math.Truncate(dec) == dec && dec >= int.MinValue && dec <= int.MaxValue:
                value = (int)dec;
                return true;
            case string str:
            {
                var trimmed = str.Trim();
                if (trimmed.Length == 0 || trimmed.Contains(',', StringComparison.Ordinal))
                {
                    value = 0;
                    return false;
                }

                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }

                value = 0;
                return false;
            }
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    var text = je.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(text) &&
                        !text.Contains(',', StringComparison.Ordinal) &&
                        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi))
                    {
                        value = jsi;
                        return true;
                    }
                }

                value = 0;
                return false;
            default:
                value = 0;
                return false;
        }
    }

    private static bool TryConvertPointItem(object item, out GeoPoint2D point, out string error)
    {
        error = string.Empty;
        switch (item)
        {
            case GeoPoint2D gp:
                point = gp;
                return true;
            case Position pos:
                point = new GeoPoint2D(pos.X, pos.Y);
                return true;
            case DevernayEdgePoint dep:
                point = new GeoPoint2D(dep.X, dep.Y);
                return true;
            case ArcCaliperPoint acp:
                point = new GeoPoint2D(acp.X, acp.Y);
                return true;
            case IDictionary<string, object> dict:
                if (TryGetCoordinateFromDict(dict, "X", out var dx) &&
                    TryGetCoordinateFromDict(dict, "Y", out var dy))
                {
                    point = new GeoPoint2D(dx, dy);
                    return true;
                }

                point = default;
                error = "Dictionary point must contain valid finite numeric X and Y entries.";
                return false;
            case IDictionary legacyDict:
            {
                double? lx = null;
                double? ly = null;
                foreach (DictionaryEntry entry in legacyDict)
                {
                    var key = entry.Key?.ToString();
                    if (string.Equals(key, "X", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!TryParseStrictDouble(entry.Value, out var vx))
                        {
                            point = default;
                            error = "Legacy dictionary X coordinate is not a valid finite number.";
                            return false;
                        }

                        lx = vx;
                    }
                    else if (string.Equals(key, "Y", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!TryParseStrictDouble(entry.Value, out var vy))
                        {
                            point = default;
                            error = "Legacy dictionary Y coordinate is not a valid finite number.";
                            return false;
                        }

                        ly = vy;
                    }
                }

                if (lx.HasValue && ly.HasValue)
                {
                    point = new GeoPoint2D(lx.Value, ly.Value);
                    return true;
                }

                point = default;
                error = "Legacy dictionary point must contain X and Y entries.";
                return false;
            }
        }

        const System.Reflection.BindingFlags MemberFlags =
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.IgnoreCase;
        var type = item.GetType();
        var xProp = type.GetProperty("X", MemberFlags);
        var yProp = type.GetProperty("Y", MemberFlags);
        if (xProp is not null && yProp is not null)
        {
            if (TryParseStrictDouble(xProp.GetValue(item), out var rx) &&
                TryParseStrictDouble(yProp.GetValue(item), out var ry))
            {
                point = new GeoPoint2D(rx, ry);
                return true;
            }

            point = default;
            error = "Point X/Y properties must be valid finite numbers.";
            return false;
        }

        var xField = type.GetField("X", MemberFlags);
        var yField = type.GetField("Y", MemberFlags);
        if (xField is not null && yField is not null)
        {
            if (TryParseStrictDouble(xField.GetValue(item), out var fx) &&
                TryParseStrictDouble(yField.GetValue(item), out var fy))
            {
                point = new GeoPoint2D(fx, fy);
                return true;
            }

            point = default;
            error = "Point X/Y fields must be valid finite numbers.";
            return false;
        }

        point = default;
        error = $"Unsupported point element type '{type.Name}'.";
        return false;
    }

    private static bool TryGetCoordinateFromDict(IDictionary<string, object> dict, string key, out double value)
    {
        if (dict.TryGetValue(key, out var raw))
        {
            return TryParseStrictDouble(raw, out value);
        }

        foreach (var kvp in dict)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseStrictDouble(kvp.Value, out value);
            }
        }

        value = double.NaN;
        return false;
    }

    private static bool TryMatchCanonical(string input, string[] candidates, out string canonical)
    {
        foreach (var candidate in candidates)
        {
            if (string.Equals(input, candidate, StringComparison.OrdinalIgnoreCase))
            {
                canonical = candidate;
                return true;
            }
        }

        canonical = input;
        return false;
    }

    private static bool TryReadStringParam(Operator @operator, string name, string defaultValue, out string value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param is null || param.Value is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        if (param.Value is string s)
        {
            var trimmed = s.Trim();
            if (trimmed.Length == 0)
            {
                value = defaultValue;
                return true;
            }

            value = trimmed;
            return true;
        }

        if (param.Value is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            var trimmed = (je.GetString() ?? string.Empty).Trim();
            value = trimmed.Length == 0 ? defaultValue : trimmed;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryReadDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param is null || param.Value is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(param.Value, out value);
    }

    private static bool TryReadIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param is null || param.Value is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(param.Value, out value);
    }
}

/// <summary>
/// GeometricFittingOperator 的 28 变体精确图像输入契约提供者：
/// - 允许 CV_8U / CV_16U / CV_16S / CV_32F / CV_64F 的 1/3/4 通道（15 Allowed；CV_32F/CV_64F 强制 RejectNonFinite）
/// - 拒绝上述 5 种位深的 2 通道（IMAGE_CHANNELS_UNSUPPORTED）
/// - 拒绝 CV_8S / CV_32S 的 1..4 通道（IMAGE_DEPTH_UNSUPPORTED）
/// </summary>
public sealed class GeometricFittingImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : ["Image"];
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            var isFloating = depth is "CV_32F" or "CV_64F";
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "CV_8U C1 processes directly; C3/C4 convert via explicit grayscale luminance (BT.601 for CV_16S/CV_64F); higher depths scale linearly with overflow protection to [0, 255] CV_8UC1.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && ch == 1
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray (BT.601 for CV_16S/CV_64F); CV_16U/CV_16S/CV_32F/CV_64F -> overflow-safe affine range scaling to [0, 255] CV_8UC1 (constant image maps to 0).",
                    "Visualization Image output is always CV_8UC3; fitted geometry and residual statistics are double-precision values.",
                    "Consistent [0, 255] working luminance domain across ThresholdContour and Devernay SubpixelEdges paths.",
                    isFloating ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    isFloating ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; expected 1, 3, or 4 channels.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Unsupported bit depth for geometric fitting image input.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F grayscale, BGR, and BGRA images.",
            "Explicit color-to-gray conversion (BT.601 via Cv2.Split for CV_16SC3/C4 and CV_64FC3/C4); CV_8U stays native, higher depths use overflow-safe linear range scaling to [0, 255] CV_8UC1.",
            "Visualization Image output is always CV_8UC3.",
            "Consistent [0, 255] working luminance domain across ThresholdContour and SubpixelEdges paths.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before native execution.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
