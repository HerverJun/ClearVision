// LineMeasurementCore.cs
// 零 OpenCV 依赖的直线测量纯托管核心：
// 1. 参数模式归一化与校验辅助
// 2. 图像边界交点与最远跨度求解（修复贴角/多交点退化缺陷）
// 3. 物理空间 Steger 1D 高斯导数卡尺截面定位（同时支持条纹中心与单台阶边缘）

using System.Globalization;
using System.Text.Json;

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

public readonly record struct LineCaliperSampleResult(
    bool Success,
    double SamplePosition,
    double PhysicalPositionPx,
    double LocalizationSigmaPx,
    double ResidualRmse,
    bool Ambiguous,
    bool IsStripeCenter)
{
    public static LineCaliperSampleResult NotFound =>
        new(false, double.NaN, double.NaN, double.NaN, double.NaN, false, false);
}

public static class LineMeasurementCore
{
    private const double IntersectionEps = 1e-9;
    private const double MinSpanLengthSq = 1e-6;

    public static string? ResolveMethod(string? raw)
    {
        return raw?.Trim() switch
        {
            "HoughLine" => "HoughLines",
            "HoughLines" => "HoughLines",
            "ProbabilisticHough" => "ProbabilisticHough",
            "FitLine" => "FitLine",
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

    /// <summary>
    /// 计算 FitLine 种子段霍夫累加阈值：
    /// 当用户阈值 &gt;= 40 时保持历史策略 Math.Max(40, threshold / 2)；
    /// 当用户主动降低阈值 (&lt; 40) 时不再强制抬高到 40。
    /// </summary>
    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw == null)
        {
            return false;
        }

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
                    return double.TryParse(je.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
                        && double.IsFinite(value);
                }

                return false;
            case string str:
                return double.TryParse(str.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
            default:
                return double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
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
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
                }

                return false;
            case string str:
                return int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }

    public static int ResolveFitLineSeedThreshold(int threshold)
    {
        var safeThreshold = Math.Max(1, threshold);
        return Math.Max(Math.Min(safeThreshold, 40), safeThreshold / 2);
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
    /// 优先识别跨种子线中心的反极性条纹中心（亮/暗细线），若为单台阶物体边界则直接定位最近的单边缘。
    /// </summary>
    public static LineCaliperSampleResult LocateCaliperPointGaussianDerivative(
        IReadOnlyList<double> profile,
        double samplePitchPx,
        double edgeThreshold,
        double sigmaPx,
        CancellationToken cancellationToken = default)
    {
        if (profile.Count < 5 || !double.IsFinite(samplePitchPx) || samplePitchPx <= 1e-9)
        {
            return LineCaliperSampleResult.NotFound;
        }

        var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(edgeThreshold, "Both", sigmaPx, samplePitchPx),
            cancellationToken);

        if (edges.Count == 0)
        {
            return LineCaliperSampleResult.NotFound;
        }

        var scanLengthPx = (profile.Count - 1) * samplePitchPx;
        var scanCenterPx = scanLengthPx * 0.5;
        var maxStripeWidthPx = scanLengthPx * 0.65;

        // 找离种子线中心最近的单边缘
        var bestEdge = edges[0];
        var bestEdgeDist = Math.Abs(bestEdge.PhysicalPositionPx - scanCenterPx);
        for (var i = 1; i < edges.Count; i++)
        {
            var dist = Math.Abs(edges[i].PhysicalPositionPx - scanCenterPx);
            if (dist < bestEdgeDist - 1e-9 || (Math.Abs(dist - bestEdgeDist) <= 1e-9 && edges[i].Strength > bestEdge.Strength))
            {
                bestEdge = edges[i];
                bestEdgeDist = dist;
            }
        }

        // 找离种子线中心最近的反极性相邻边缘对（亮/暗条纹中心）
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
            if (midDist < bestPairDist - 1e-9 || (Math.Abs(midDist - bestPairDist) <= 1e-9 && pairStrength > bestPairStrength))
            {
                hasBestPair = true;
                pairFirst = e1;
                pairSecond = e2;
                bestPairDist = midDist;
                bestPairStrength = pairStrength;
            }
        }

        // 若存在反极性条纹对：
        // - 对于典型细条纹（宽 <= 6 px），Hough 种子线常落在条纹一侧边缘，容差放宽至半宽 + 1.0 px 以避免沿线跳变；
        // - 对于更宽结构，仅当条纹中心紧贴种子线（不比最近单边更偏离超过 1.5 px）时才采用条纹中心，避免把远端无关反极性边误拼为条纹。
        var pairWidthPx = hasBestPair ? (pairSecond.PhysicalPositionPx - pairFirst.PhysicalPositionPx) : 0.0;
        var stripeCenterAllowancePx = pairWidthPx <= 6.0 ? (0.5 * pairWidthPx) + 1.0 : 1.5;
        if (hasBestPair && bestPairDist <= bestEdgeDist + stripeCenterAllowancePx)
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
                IsStripeCenter: true);
        }

        return new LineCaliperSampleResult(
            true,
            bestEdge.SamplePosition,
            bestEdge.PhysicalPositionPx,
            bestEdge.LocalizationSigmaPx,
            bestEdge.ResidualRmse,
            bestEdge.Ambiguous,
            IsStripeCenter: false);
    }
}
