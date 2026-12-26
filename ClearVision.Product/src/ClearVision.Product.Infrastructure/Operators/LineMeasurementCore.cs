// LineMeasurementCore.cs
// 零 OpenCV 依赖的直线测量纯托管核心：
// 1. 参数模式归一化与校验辅助
// 2. 图像边界交点与最远跨度求解（修复贴角/多交点退化缺陷）
// 3. 物理空间 Steger 1D 高斯导数卡尺截面定位（同时支持条纹中心、单台阶边缘及跨截面主极性一致性对齐）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public enum LineEdgeRefinementModel
{
    Legacy = 0,
    GaussianDerivative = 1
}

public readonly record struct LinePoint2D(double X, double Y);

public readonly record struct LineSpan2D(double StartX, double StartY, double EndX, double EndY)
{
    public double Length => Math.Sqrt(((EndX - StartX) * (EndX - StartX)) + ((EndY - StartY) * (EndY - StartY)));
}

public readonly record struct LineDrawSegment(int X1, int Y1, int X2, int Y2);

public readonly record struct LineCaliperSampleResult(
    bool Success,
    double SamplePosition,
    double PhysicalPositionPx,
    double LocalizationSigmaPx,
    double ResidualRmse,
    bool Ambiguous,
    bool IsStripeCenter,
    CaliperEdgePolarity? SingleEdgePolarity = null,
    double EdgeStrength = 0.0)
{
    public static LineCaliperSampleResult NotFound =>
        new(false, double.NaN, double.NaN, double.NaN, double.NaN, false, false, null, 0.0);
}

public static class LineMeasurementCore
{
    public const string ImageInputPort = "Image";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public const int MaxSupportedCanvasDimension = 32768;
    public const int LineBisectMaxSpan = 8192;

    private const double IntersectionEps = 1e-9;
    private const double MinSpanLengthSq = 1e-6;
    private static readonly string[] DeclaredInputPorts = [ImageInputPort];

    public static string? ResolveMethod(string? raw)
    {
        return raw?.Trim().ToLowerInvariant() switch
        {
            "houghline" => "HoughLines",
            "houghlines" => "HoughLines",
            "probabilistichough" => "ProbabilisticHough",
            "fitline" => "FitLine",
            _ => null
        };
    }

    public static LineEdgeRefinementModel? ResolveEdgeModel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return LineEdgeRefinementModel.Legacy;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "legacy" => LineEdgeRefinementModel.Legacy,
            "gaussianderivative" or "gaussian_derivative" => LineEdgeRefinementModel.GaussianDerivative,
            _ => null
        };
    }

    internal static GeometryRefinementLoss? ResolveFitLoss(string? raw)
    {
        return raw?.Trim().ToLowerInvariant() switch
        {
            "l2" => GeometryRefinementLoss.L2,
            "huber" => GeometryRefinementLoss.Huber,
            "welsch" => GeometryRefinementLoss.Welsch,
            _ => null
        };
    }

    public static bool TryReadStrictStringParam(Operator @operator, string name, string defaultValue, out string value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string s:
                value = s;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                value = je.GetString() ?? defaultValue;
                return true;
            default:
                value = defaultValue;
                return false;
        }
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            List<string>? matches = null;
            foreach (var key in inputs.Keys)
            {
                if (string.Equals(key, canonicalPort, StringComparison.OrdinalIgnoreCase))
                {
                    matches ??= new List<string>(2);
                    matches.Add(key);
                }
            }

            if (matches is null || matches.Count == 0)
            {
                continue;
            }

            if (matches.Count > 1)
            {
                error = $"Conflicting case-insensitive keys for input port '{canonicalPort}': {string.Join(", ", matches)}.";
                return false;
            }

            var existingKey = matches[0];
            if (!string.Equals(existingKey, canonicalPort, StringComparison.Ordinal))
            {
                var value = inputs[existingKey];
                inputs.Remove(existingKey);
                inputs[canonicalPort] = value;
            }
        }

        return true;
    }

    public static IReadOnlyList<LineDrawSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = LineBisectMaxSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<LineDrawSegment>();
        BisectLineSegmentRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectLineSegmentRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<LineDrawSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new LineDrawSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectLineSegmentRecursive(x1, y1, mx, my, maxSpan, output);
        BisectLineSegmentRecursive(mx, my, x2, y2, maxSpan, output);
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            raw = null!;
            return false;
        }

        if (parameter.Value is JsonElement je && je.ValueKind == JsonValueKind.Null)
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw == null)
        {
            return false;
        }

        switch (raw)
        {
            case bool:
                return false;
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
            case byte b:
                value = b;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd))
                {
                    value = jd;
                    return double.IsFinite(jd);
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                        && double.IsFinite(value);
                }

                return false;
            case string str:
                return double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
            default:
                return false;
        }
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        if (raw == null)
        {
            return false;
        }

        switch (raw)
        {
            case bool:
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
            case byte b:
                value = b;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f);
                return true;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return int.TryParse(je.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
                }

                return false;
            case string str:
                return int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    /// <summary>
    /// 计算 FitLine 种子段霍夫累加阈值：
    /// 保持历史下界保护 Math.Max(40, threshold / 2)，避免低阈值在强噪声/干扰场景下将碎片边缘桥接为虚假种子线段。
    /// </summary>
    public static int ResolveFitLineSeedThreshold(int threshold)
    {
        var safeThreshold = Math.Max(1, threshold);
        return Math.Max(40, safeThreshold / 2);
    }

    /// <summary>
    /// 计算物理空间高斯导数卡尺截面采样点数（约 0.5 px/sample，保证跨扫描宽度时物理尺度一致）。
    /// </summary>
    public static int ResolveGaussianCaliperSampleCount(double scanLengthPx)
    {
        var safeLength = double.IsFinite(scanLengthPx) ? Math.Max(scanLengthPx, 1.0) : 12.0;
        return Math.Clamp((int)Math.Round(safeLength * 2.0) + 1, 25, 129);
    }

    /// <summary>
    /// 由霍夫极坐标 (rho, theta) 计算直线在 [0, width-1] x [0, height-1] 图像边界内的最长有效跨度。
    /// </summary>
    public static bool TryCreateImageSpan(double rho, double theta, int width, int height, out LineSpan2D span)
    {
        span = default;
        if (width <= 1 || height <= 1 || !double.IsFinite(rho) || !double.IsFinite(theta))
        {
            return false;
        }

        var intersections = new List<LinePoint2D>(4);
        var cosTheta = Math.Cos(theta);
        var sinTheta = Math.Sin(theta);
        var maxX = width - 1.0;
        var maxY = height - 1.0;

        if (Math.Abs(sinTheta) > IntersectionEps)
        {
            var yAtLeft = rho / sinTheta;
            if (yAtLeft >= 0.0 && yAtLeft <= maxY)
            {
                intersections.Add(new LinePoint2D(0.0, yAtLeft));
            }

            var yAtRight = (rho - (maxX * cosTheta)) / sinTheta;
            if (yAtRight >= 0.0 && yAtRight <= maxY)
            {
                intersections.Add(new LinePoint2D(maxX, yAtRight));
            }
        }

        if (Math.Abs(cosTheta) > IntersectionEps)
        {
            var xAtTop = rho / cosTheta;
            if (xAtTop >= 0.0 && xAtTop <= maxX)
            {
                intersections.Add(new LinePoint2D(xAtTop, 0.0));
            }

            var xAtBottom = (rho - (maxY * sinTheta)) / cosTheta;
            if (xAtBottom >= 0.0 && xAtBottom <= maxX)
            {
                intersections.Add(new LinePoint2D(xAtBottom, maxY));
            }
        }

        return TryCreateSpanFromIntersections(intersections, out span);
    }

    /// <summary>
    /// 由方向向量 (vx, vy) 与线上一点 (x0, y0) 计算直线在图像边界内的最长有效跨度。
    /// </summary>
    public static bool TryCreateImageSpanFromDirection(
        double vx,
        double vy,
        double x0,
        double y0,
        int width,
        int height,
        out LineSpan2D span)
    {
        span = default;
        if (width <= 1 || height <= 1 ||
            !double.IsFinite(vx) || !double.IsFinite(vy) ||
            !double.IsFinite(x0) || !double.IsFinite(y0))
        {
            return false;
        }

        var intersections = new List<LinePoint2D>(4);
        var maxX = width - 1.0;
        var maxY = height - 1.0;

        if (Math.Abs(vx) > IntersectionEps)
        {
            var tLeft = (0.0 - x0) / vx;
            var yLeft = y0 + (tLeft * vy);
            if (yLeft >= 0.0 && yLeft <= maxY)
            {
                intersections.Add(new LinePoint2D(0.0, yLeft));
            }

            var tRight = (maxX - x0) / vx;
            var yRight = y0 + (tRight * vy);
            if (yRight >= 0.0 && yRight <= maxY)
            {
                intersections.Add(new LinePoint2D(maxX, yRight));
            }
        }

        if (Math.Abs(vy) > IntersectionEps)
        {
            var tTop = (0.0 - y0) / vy;
            var xTop = x0 + (tTop * vx);
            if (xTop >= 0.0 && xTop <= maxX)
            {
                intersections.Add(new LinePoint2D(xTop, 0.0));
            }

            var tBottom = (maxY - y0) / vy;
            var xBottom = x0 + (tBottom * vx);
            if (xBottom >= 0.0 && xBottom <= maxX)
            {
                intersections.Add(new LinePoint2D(xBottom, maxY));
            }
        }

        return TryCreateSpanFromIntersections(intersections, out span);
    }

    /// <summary>
    /// 从候选边界交点中选取距离最远的一对作为跨度端点，避免贴角产生多个近似重合点时退化为零长线段。
    /// </summary>
    public static bool TryCreateSpanFromIntersections(IReadOnlyList<LinePoint2D> intersections, out LineSpan2D span)
    {
        span = default;
        if (intersections.Count < 2)
        {
            return false;
        }

        var bestDistSq = -1.0;
        var bestI = -1;
        var bestJ = -1;
        for (var i = 0; i < intersections.Count - 1; i++)
        {
            var pi = intersections[i];
            if (!double.IsFinite(pi.X) || !double.IsFinite(pi.Y))
            {
                continue;
            }

            for (var j = i + 1; j < intersections.Count; j++)
            {
                var pj = intersections[j];
                if (!double.IsFinite(pj.X) || !double.IsFinite(pj.Y))
                {
                    continue;
                }

                var dx = pj.X - pi.X;
                var dy = pj.Y - pi.Y;
                var distSq = (dx * dx) + (dy * dy);
                if (distSq > bestDistSq)
                {
                    bestDistSq = distSq;
                    bestI = i;
                    bestJ = j;
                }
            }
        }

        if (bestI < 0 || bestJ < 0 || bestDistSq <= MinSpanLengthSq)
        {
            return false;
        }

        var start = intersections[bestI];
        var end = intersections[bestJ];
        span = new LineSpan2D(start.X, start.Y, end.X, end.Y);
        return true;
    }

    /// <summary>
    /// 在 1D 卡尺截面剖面上执行物理空间 Steger 高斯导数边缘检测并定位最贴近种子线中心的特征点：
    /// 优先识别跨种子线中心的反极性条纹中心（亮/暗细线），若为单台阶物体边界则定位最近的单边缘。
    /// </summary>
    public static LineCaliperSampleResult LocateCaliperPointGaussianDerivative(
        IReadOnlyList<double> profile,
        double samplePitchPx,
        double edgeThreshold,
        double sigmaPx,
        CancellationToken cancellationToken = default,
        CaliperEdgePolarity? preferredSingleEdgePolarity = null)
    {
        if (profile.Count < 5 || !double.IsFinite(samplePitchPx) || samplePitchPx <= 1e-9)
        {
            return LineCaliperSampleResult.NotFound;
        }

        var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(edgeThreshold, "Both", sigmaPx, samplePitchPx),
            cancellationToken);

        return SelectCaliperPointFromEdges(edges, profile.Count, samplePitchPx, preferredSingleEdgePolarity);
    }

    /// <summary>
    /// 对同一条种子直线上的多条法向卡尺截面联合执行 Steger 高斯导数定位：
    /// 当整条直线主要表现为单台阶边界而非细条纹时，通过跨截面加权投票锁定主跃迁极性（DarkToLight / LightToDark），
    /// 避免局部反光或邻近异极性干扰边导致截面特征点在内外边界间来回跳变。
    /// </summary>
    public static LineCaliperSampleResult[] LocateCaliperPointsAcrossSectionsGaussianDerivative(
        IReadOnlyList<IReadOnlyList<double>> profiles,
        double samplePitchPx,
        double edgeThreshold,
        double sigmaPx,
        CancellationToken cancellationToken = default)
    {
        if (profiles.Count == 0 || !double.IsFinite(samplePitchPx) || samplePitchPx <= 1e-9)
        {
            return Array.Empty<LineCaliperSampleResult>();
        }

        var sectionEdges = new List<CaliperDetectedEdge>?[profiles.Count];
        var results = new LineCaliperSampleResult[profiles.Count];
        var stripeVotes = 0;
        var singleEdgeVotes = 0;
        var darkToLightWeight = 0.0;
        var lightToDarkWeight = 0.0;

        for (var i = 0; i < profiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var profile = profiles[i];
            if (profile.Count < 5)
            {
                results[i] = LineCaliperSampleResult.NotFound;
                continue;
            }

            var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
                profile,
                new CaliperGaussianDerivativeOptions(edgeThreshold, "Both", sigmaPx, samplePitchPx),
                cancellationToken);
            sectionEdges[i] = edges;

            var initial = SelectCaliperPointFromEdges(edges, profile.Count, samplePitchPx, preferredSingleEdgePolarity: null);
            results[i] = initial;
            if (!initial.Success)
            {
                continue;
            }

            if (initial.IsStripeCenter)
            {
                stripeVotes++;
            }
            else if (initial.SingleEdgePolarity.HasValue)
            {
                singleEdgeVotes++;
                var scanCenterPx = (profile.Count - 1) * samplePitchPx * 0.5;
                var distPx = Math.Abs(initial.PhysicalPositionPx - scanCenterPx);
                var weight = Math.Max(1.0, initial.EdgeStrength) / (1.0 + distPx);
                if (initial.SingleEdgePolarity.Value == CaliperEdgePolarity.DarkToLight)
                {
                    darkToLightWeight += weight;
                }
                else
                {
                    lightToDarkWeight += weight;
                }
            }
        }

        var totalWeight = darkToLightWeight + lightToDarkWeight;
        if (singleEdgeVotes > stripeVotes && singleEdgeVotes >= 3 && totalWeight > 1e-9)
        {
            var dominantRatio = Math.Max(darkToLightWeight, lightToDarkWeight) / totalWeight;
            if (dominantRatio >= 0.55)
            {
                var dominantPolarity = darkToLightWeight >= lightToDarkWeight
                    ? CaliperEdgePolarity.DarkToLight
                    : CaliperEdgePolarity.LightToDark;

                for (var i = 0; i < profiles.Count; i++)
                {
                    var edges = sectionEdges[i];
                    if (edges == null || edges.Count == 0)
                    {
                        continue;
                    }

                    if (results[i].Success && !results[i].IsStripeCenter && results[i].SingleEdgePolarity == dominantPolarity)
                    {
                        continue;
                    }

                    results[i] = SelectCaliperPointFromEdges(
                        edges,
                        profiles[i].Count,
                        samplePitchPx,
                        dominantPolarity);
                }
            }
        }

        return results;
    }

    private static LineCaliperSampleResult SelectCaliperPointFromEdges(
        IReadOnlyList<CaliperDetectedEdge> edges,
        int profileCount,
        double samplePitchPx,
        CaliperEdgePolarity? preferredSingleEdgePolarity)
    {
        if (edges.Count == 0 || profileCount < 5)
        {
            return LineCaliperSampleResult.NotFound;
        }

        var scanLengthPx = (profileCount - 1) * samplePitchPx;
        var scanCenterPx = scanLengthPx * 0.5;
        var maxStripeWidthPx = scanLengthPx * 0.65;

        // 找离种子线中心最近的单边缘
        var nearestAnyEdge = edges[0];
        var nearestAnyDist = Math.Abs(nearestAnyEdge.PhysicalPositionPx - scanCenterPx);
        for (var i = 1; i < edges.Count; i++)
        {
            var dist = Math.Abs(edges[i].PhysicalPositionPx - scanCenterPx);
            if (dist < nearestAnyDist - 1e-9 ||
                (Math.Abs(dist - nearestAnyDist) <= 1e-9 && edges[i].Strength > nearestAnyEdge.Strength))
            {
                nearestAnyEdge = edges[i];
                nearestAnyDist = dist;
            }
        }

        // 若未指定主极性，则检查是否存在跨种子线中心的反极性条纹对（亮/暗条纹中心）
        if (!preferredSingleEdgePolarity.HasValue)
        {
            var hasBestPair = false;
            CaliperDetectedEdge pairFirst = default;
            CaliperDetectedEdge pairSecond = default;
            var bestPairDist = double.PositiveInfinity;
            var bestPairStrength = double.NegativeInfinity;

            for (var i = 0; i < edges.Count - 1; i++)
            {
                var e1 = edges[i];
                var e2 = edges[i + 1];
                if (e1.Polarity == e2.Polarity)
                {
                    continue;
                }

                var widthPx = e2.PhysicalPositionPx - e1.PhysicalPositionPx;
                if (widthPx <= 1e-6 || widthPx > maxStripeWidthPx)
                {
                    continue;
                }

                var midPx = 0.5 * (e1.PhysicalPositionPx + e2.PhysicalPositionPx);
                var midDist = Math.Abs(midPx - scanCenterPx);
                var pairStrength = 0.5 * (e1.Strength + e2.Strength);
                if (midDist < bestPairDist - 1e-9 ||
                    (Math.Abs(midDist - bestPairDist) <= 1e-9 && pairStrength > bestPairStrength))
                {
                    hasBestPair = true;
                    pairFirst = e1;
                    pairSecond = e2;
                    bestPairDist = midDist;
                    bestPairStrength = pairStrength;
                }
            }

            var pairWidthPx = hasBestPair ? (pairSecond.PhysicalPositionPx - pairFirst.PhysicalPositionPx) : 0.0;
            var stripeCenterAllowancePx = pairWidthPx <= 6.0 ? (0.5 * pairWidthPx) + 1.0 : 1.5;
            if (hasBestPair && bestPairDist <= nearestAnyDist + stripeCenterAllowancePx)
            {
                var samplePos = 0.5 * (pairFirst.SamplePosition + pairSecond.SamplePosition);
                var physPos = 0.5 * (pairFirst.PhysicalPositionPx + pairSecond.PhysicalPositionPx);
                var sigmaCenterPx = 0.5 * Math.Sqrt(
                    (pairFirst.LocalizationSigmaPx * pairFirst.LocalizationSigmaPx) +
                    (pairSecond.LocalizationSigmaPx * pairSecond.LocalizationSigmaPx));
                var rmse = Math.Sqrt(
                    0.5 * ((pairFirst.ResidualRmse * pairFirst.ResidualRmse) +
                           (pairSecond.ResidualRmse * pairSecond.ResidualRmse)));
                return new LineCaliperSampleResult(
                    true,
                    samplePos,
                    physPos,
                    sigmaCenterPx,
                    rmse,
                    pairFirst.Ambiguous || pairSecond.Ambiguous,
                    IsStripeCenter: true,
                    SingleEdgePolarity: null,
                    EdgeStrength: bestPairStrength);
            }
        }

        if (preferredSingleEdgePolarity.HasValue)
        {
            var foundPreferred = false;
            CaliperDetectedEdge bestPreferred = default;
            var bestPreferredDist = double.PositiveInfinity;
            var maxPreferredDist = scanLengthPx * 0.48;

            for (var i = 0; i < edges.Count; i++)
            {
                if (edges[i].Polarity != preferredSingleEdgePolarity.Value)
                {
                    continue;
                }

                var dist = Math.Abs(edges[i].PhysicalPositionPx - scanCenterPx);
                if (dist > maxPreferredDist)
                {
                    continue;
                }

                if (!foundPreferred ||
                    dist < bestPreferredDist - 1e-9 ||
                    (Math.Abs(dist - bestPreferredDist) <= 1e-9 && edges[i].Strength > bestPreferred.Strength))
                {
                    foundPreferred = true;
                    bestPreferred = edges[i];
                    bestPreferredDist = dist;
                }
            }

            if (!foundPreferred)
            {
                // 当前截面缺失主极性边（如局部遮挡/高光抹平），宁可跳过该截面也不误踩异极性干扰边
                return LineCaliperSampleResult.NotFound;
            }

            return new LineCaliperSampleResult(
                true,
                bestPreferred.SamplePosition,
                bestPreferred.PhysicalPositionPx,
                bestPreferred.LocalizationSigmaPx,
                bestPreferred.ResidualRmse,
                bestPreferred.Ambiguous,
                IsStripeCenter: false,
                SingleEdgePolarity: bestPreferred.Polarity,
                EdgeStrength: bestPreferred.Strength);
        }

        return new LineCaliperSampleResult(
            true,
            nearestAnyEdge.SamplePosition,
            nearestAnyEdge.PhysicalPositionPx,
            nearestAnyEdge.LocalizationSigmaPx,
            nearestAnyEdge.ResidualRmse,
            nearestAnyEdge.Ambiguous,
            IsStripeCenter: false,
            SingleEdgePolarity: nearestAnyEdge.Polarity,
            EdgeStrength: nearestAnyEdge.Strength);
    }
}

public sealed class LineMeasurementImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var targetPorts = imageInputPorts is { Count: > 0 } ? imageInputPorts : [LineMeasurementCore.ImageInputPort];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            LineMeasurementCore.AdmittedDepths,
            LineMeasurementCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for line detection and subpixel Steger Gaussian-derivative caliper refinement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow.",
            static (depth, channels) =>
                depth == LineMeasurementCore.DepthCv8U && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
            "Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling.",
            "Output Image is a CV_8UC3 visualization canvas with detected and refined green line segments overlaid using safe local SubMat drawing.",
            "Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT.",
            evidence,
            failureCode: LineMeasurementCore.FailureCodeNonFiniteInput,
            inputValuePolicy: static depth =>
                depth is LineMeasurementCore.DepthCv32F or LineMeasurementCore.DepthCv64F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            LineMeasurementCore.AdmittedDepths,
            LineMeasurementCore.RejectedChannels,
            "Two-channel images are outside the supported LineMeasurement input contract (supported channels: 1, 3, 4).",
            LineMeasurementCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            LineMeasurementCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not supported for LineMeasurement input images.",
            LineMeasurementCore.FailureCodeDepthUnsupported,
            evidence));

        return targetPorts.Select(port => new ImageInputContract(
            port,
            LineMeasurementCore.AdmittedDepths,
            LineMeasurementCore.AdmittedChannels,
            [LineMeasurementCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling.",
            "Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px.",
            "Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F",
            LineMeasurementCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
