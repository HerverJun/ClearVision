// RectangleDetectionCore.cs
// 矩形检测算子纯托管几何校验、参数解析与角度规范化核心（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct RectangleVertex2D(double X, double Y);

internal readonly record struct RectangleDetectionParameters(
    int MinArea,
    int MaxArea,
    double AngleTolerance,
    double ApproxEpsilon);

internal readonly record struct NormalizedRotatedRectangle(
    double NormalizedAngle,
    double LongSide,
    double ShortSide,
    bool IsNearSquare);

internal static class RectangleDetectionCore
{
    public const int DefaultMinArea = 100;
    public const int DefaultMaxArea = 10_000_000;
    public const int MaxAllowedArea = 100_000_000;
    public const double DefaultAngleTolerance = 15.0;
    public const double MinAngleTolerance = 0.0;
    public const double MaxAngleTolerance = 90.0;
    public const double DefaultApproxEpsilon = 0.02;
    public const double MinApproxEpsilon = 0.0001;
    public const double MaxApproxEpsilon = 1000.0;

    public const double MinEdgeLengthPx = 1.0;
    public const double MinPolygonAreaPx2 = 0.5;
    public const double VertexOrderYTolerancePx = 1e-2;
    public const double DefaultSquareAspectEpsilon = 1e-4;
    public const double AngleBoundaryEpsilon = 1e-9;
    public const double ZeroAngleEpsilon = 1e-12;

    private const double MinTurnSinEpsilon = 1e-4;
    private const double AngleComparisonEpsilon = 1e-11;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out RectangleDetectionParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictIntParam(@operator, "MinArea", DefaultMinArea, out var minArea) ||
            minArea < 0 || minArea > MaxAllowedArea)
        {
            return Fail($"MinArea must be a finite integer in [0, {MaxAllowedArea}].", out error);
        }

        if (!TryReadStrictIntParam(@operator, "MaxArea", DefaultMaxArea, out var maxArea) ||
            maxArea <= 0 || maxArea > MaxAllowedArea)
        {
            return Fail($"MaxArea must be a finite integer in [1, {MaxAllowedArea}].", out error);
        }

        if (minArea > maxArea)
        {
            return Fail("MinArea cannot be greater than MaxArea.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "AngleTolerance", DefaultAngleTolerance, out var angleTolerance) ||
            angleTolerance < MinAngleTolerance || angleTolerance > MaxAngleTolerance)
        {
            return Fail("AngleTolerance must be a finite number in [0.0, 90.0].", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "ApproxEpsilon", DefaultApproxEpsilon, out var approxEpsilon) ||
            approxEpsilon < MinApproxEpsilon || approxEpsilon > MaxApproxEpsilon)
        {
            return Fail("ApproxEpsilon must be a finite number in [0.0001, 1000.0].", out error);
        }

        parameters = new RectangleDetectionParameters(minArea, maxArea, angleTolerance, approxEpsilon);
        error = string.Empty;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        bool hasNonFiniteFloat,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            return Fail($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.", out error);
        }

        if (depthName is not ("CV_8U" or "CV_16U" or "CV_32F"))
        {
            return Fail($"Unsupported image depth '{depthName ?? "Unknown"}'. Expected CV_8U, CV_16U, or CV_32F.", out error);
        }

        if (depthName == "CV_32F" && hasNonFiniteFloat)
        {
            return Fail("Input image contains non-finite floating-point pixel values (NaN or Infinity).", out error);
        }

        error = string.Empty;
        return true;
    }

    public static bool IsAreaInRange(double area, int minArea, int maxArea) =>
        double.IsFinite(area) && area >= minArea && area <= maxArea;

    public static double ComputeApproxEpsilon(double perimeter, double approxEpsilon) =>
        approxEpsilon <= 1.0 ? perimeter * approxEpsilon : approxEpsilon;

    public static double ComputeSignedArea(IReadOnlyList<RectangleVertex2D> polygon)
    {
        if (polygon is null || polygon.Count < 3)
        {
            return 0.0;
        }

        double twiceArea = 0.0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var current = polygon[i];
            var next = polygon[(i + 1) % polygon.Count];
            twiceArea += (current.X * next.Y) - (next.X * current.Y);
        }

        return twiceArea * 0.5;
    }

    /// <summary>
    /// 在不破坏输入多边形周界拓扑连接顺序的前提下，统一有向面积为正（图像坐标系顺时针，SignedArea > 0），
    /// 并基于最小 Y 容差带（默认 0.01 px，匹配 CornerSubPix 收敛精度）+ 最小 X 的确定性规则旋转首顶点，
    /// 消除近水平顶边亚像素浮点抖动引起的 90° 顶点轮换跳变。
    /// </summary>
    public static RectangleVertex2D[] OrderVertices(
        IReadOnlyList<RectangleVertex2D> vertices,
        double yTolerancePx = VertexOrderYTolerancePx)
    {
        if (vertices is null)
        {
            return [];
        }

        var ordered = vertices.ToArray();
        if (ordered.Length != 4 || ordered.Any(v => !double.IsFinite(v.X) || !double.IsFinite(v.Y)))
        {
            return ordered;
        }

        if (ComputeSignedArea(ordered) < 0.0)
        {
            Array.Reverse(ordered);
        }

        var startIndex = SelectDeterministicStartIndex(ordered, yTolerancePx);
        if (startIndex == 0)
        {
            return ordered;
        }

        var rotated = new RectangleVertex2D[4];
        for (var offset = 0; offset < 4; offset++)
        {
            rotated[offset] = ordered[(startIndex + offset) % 4];
        }

        return rotated;
    }

    /// <summary>
    /// 校验精修后的四顶点多边形（含 CornerSubPix 亚像素漂移复验）：
    /// 1) 4 个顶点坐标全部有限；
    /// 2) 保持周界拓扑归一化方向后有向面积处于合理正区间（>= MinPolygonAreaPx2）；
    /// 3) 相邻 4 条边长均 >= minEdgeLengthPx；
    /// 4) 连续 4 条有向边叉积严格同号（全部严格大于正下界，拦截三点共线、凹四边形与沙漏自交四边形）；
    /// 5) 4 个内角相对于 90° 的偏差均 <= angleToleranceDeg。
    /// </summary>
    public static bool TryValidateAndOrderQuadrilateral(
        IReadOnlyList<RectangleVertex2D> vertices,
        double angleToleranceDeg,
        out RectangleVertex2D[] orderedVertices,
        out double signedArea,
        double minEdgeLengthPx = MinEdgeLengthPx,
        double yTolerancePx = VertexOrderYTolerancePx)
    {
        orderedVertices = [];
        signedArea = 0.0;

        if (vertices is not { Count: 4 } ||
            !double.IsFinite(angleToleranceDeg) ||
            angleToleranceDeg < MinAngleTolerance ||
            angleToleranceDeg > MaxAngleTolerance ||
            !double.IsFinite(minEdgeLengthPx) ||
            minEdgeLengthPx <= 0.0)
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            if (!double.IsFinite(vertices[i].X) || !double.IsFinite(vertices[i].Y))
            {
                return false;
            }
        }

        var candidate = OrderVertices(vertices, yTolerancePx);
        var area = ComputeSignedArea(candidate);
        if (!double.IsFinite(area) || area < MinPolygonAreaPx2)
        {
            return false;
        }

        Span<double> edgeX = stackalloc double[4];
        Span<double> edgeY = stackalloc double[4];
        Span<double> edgeLen = stackalloc double[4];

        for (var i = 0; i < 4; i++)
        {
            var curr = candidate[i];
            var next = candidate[(i + 1) % 4];
            var dx = next.X - curr.X;
            var dy = next.Y - curr.Y;
            var length = Math.Sqrt((dx * dx) + (dy * dy));
            if (!double.IsFinite(length) || length < minEdgeLengthPx)
            {
                return false;
            }

            edgeX[i] = dx;
            edgeY[i] = dy;
            edgeLen[i] = length;
        }

        for (var i = 0; i < 4; i++)
        {
            var prev = (i + 3) % 4;

            // Ordered polygon has SignedArea > 0, so every consecutive turn cross(e_prev, e_i) must be strictly positive.
            var cross = (edgeX[prev] * edgeY[i]) - (edgeY[prev] * edgeX[i]);
            var minPositiveCross = MinTurnSinEpsilon * edgeLen[prev] * edgeLen[i];
            if (!double.IsFinite(cross) || cross <= minPositiveCross)
            {
                return false;
            }

            // Interior angle at vertex i between u = prevVertex - currVertex = -e_prev and v = nextVertex - currVertex = e_i.
            var dot = -((edgeX[prev] * edgeX[i]) + (edgeY[prev] * edgeY[i]));
            var cos = Math.Clamp(dot / (edgeLen[prev] * edgeLen[i]), -1.0, 1.0);
            var interiorAngleDeg = Math.Acos(cos) * (180.0 / Math.PI);
            if (!double.IsFinite(interiorAngleDeg) ||
                Math.Abs(90.0 - interiorAngleDeg) > angleToleranceDeg + AngleComparisonEpsilon)
            {
                return false;
            }
        }

        orderedVertices = candidate;
        signedArea = area;
        return true;
    }

    /// <summary>
    /// 规范化旋转矩形长短边与主方向角：
    /// - 非正方形（|width - height| > eps * max(1, longSide)）：沿长边方向折算至 [-90°, 90°)，[90° - 1e-9, 90°] 确定性归入 -90°；
    /// - 正方形/近正方形（|width - height| <= eps * max(1, longSide)）：利用 90° 旋转对称性按模 90° 折算至 [-45°, 45°)，
    ///   [45° - 1e-9, 45°] 确定性归入 -45°，消除近正方形 width/height 翻转引起的 90° 跳变；
    /// - 统一将 -0.0（|angle| < 1e-12）归零为 +0.0。
    /// </summary>
    public static NormalizedRotatedRectangle NormalizeRotatedRectangle(
        double width,
        double height,
        double angleDeg,
        double squareAspectEpsilon = DefaultSquareAspectEpsilon)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || !double.IsFinite(angleDeg) ||
            width < 0.0 || height < 0.0)
        {
            return new NormalizedRotatedRectangle(0.0, 0.0, 0.0, false);
        }

        var longSide = Math.Max(width, height);
        var shortSide = Math.Min(width, height);
        var effectiveEpsilon = double.IsFinite(squareAspectEpsilon) && squareAspectEpsilon >= 0.0
            ? squareAspectEpsilon
            : DefaultSquareAspectEpsilon;
        var isNearSquare = (longSide - shortSide) <= effectiveEpsilon * Math.Max(1.0, longSide);

        if (isNearSquare)
        {
            var squareAngle = FoldSymmetricAngle(angleDeg, halfPeriod: 45.0);
            return new NormalizedRotatedRectangle(squareAngle, longSide, shortSide, IsNearSquare: true);
        }

        var alignedAngle = height > width ? angleDeg + 90.0 : angleDeg;
        var normalizedAngle = FoldSymmetricAngle(alignedAngle, halfPeriod: 90.0);
        return new NormalizedRotatedRectangle(normalizedAngle, longSide, shortSide, IsNearSquare: false);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && (double)f is >= int.MinValue and <= int.MaxValue && (double)f == Math.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case string str:
                return TryParseStrictIntString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) &&
                    double.IsFinite(jd) &&
                    jd is >= int.MinValue and <= int.MaxValue &&
                    jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictIntString(je.GetString(), out value);
            default:
                value = default;
                return false;
        }
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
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
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec) &&
            dec is >= int.MinValue and <= int.MaxValue &&
            dec == decimal.Truncate(dec))
        {
            value = (int)dec;
            return true;
        }

        return false;
    }

    private static int SelectDeterministicStartIndex(IReadOnlyList<RectangleVertex2D> ordered, double yTolerancePx)
    {
        var minY = ordered[0].Y;
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Y < minY)
            {
                minY = ordered[i].Y;
            }
        }

        var bandUpperY = minY + Math.Max(0.0, double.IsFinite(yTolerancePx) ? yTolerancePx : 0.0);
        var bestIndex = -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Y > bandUpperY)
            {
                continue;
            }

            if (bestIndex < 0 ||
                ordered[i].X < ordered[bestIndex].X ||
                (ordered[i].X == ordered[bestIndex].X && ordered[i].Y < ordered[bestIndex].Y))
            {
                bestIndex = i;
            }
        }

        return bestIndex >= 0 ? bestIndex : 0;
    }

    private static double FoldSymmetricAngle(double angle, double halfPeriod)
    {
        var period = 2.0 * halfPeriod;
        var wrapped = angle % period;
        if (wrapped >= halfPeriod)
        {
            wrapped -= period;
        }
        else if (wrapped < -halfPeriod)
        {
            wrapped += period;
        }

        if (wrapped >= halfPeriod - AngleBoundaryEpsilon || wrapped < -halfPeriod)
        {
            wrapped = -halfPeriod;
        }

        return Math.Abs(wrapped) < ZeroAngleEpsilon ? 0.0 : wrapped;
    }

    private static object? FindRawParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class RectangleDetectionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Input is converted to single-channel grayscale and affine-quantized to CV_8UC1 before GaussianBlur, Canny, and CornerSubPix.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && channels == 1
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1.",
                    "Output Image is always CV_8UC3 visualization; Rectangles and scalar geometry ports are pixel-domain measurements.",
                    "8-bit 0..255 Canny and CornerSubPix working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    "IMAGE_NONFINITE_INPUT",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(depth, channels, "Unsupported bit depth for rectangle contour detection.", "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny edge extraction and CornerSubPix.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 edge and subpixel corner working domain.",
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
            "No output; rejected before the native image call.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
