// CaliperMeasurementEngine.cs
// 零 OpenCV 依赖的工业 1D 卡尺核心引擎：
// 1. Alpha-Trimmed Mean 鲁棒投影带统计（抑制局部反光与污点）
// 2. 物理空间 Steger 1D 高斯导数核（台阶增益归一化，彻底解耦采样倍率与阈值语义）
// 3. Cognex/Halcon 风格非相邻宽度评分边缘对匹配与单边选择

namespace ClearVision.Product.Infrastructure.Operators;

public enum CaliperEdgePolarity
{
    DarkToLight = 0,
    LightToDark = 1
}

public readonly record struct CaliperDetectedEdge(
    double SamplePosition,
    double PhysicalPositionPx,
    double Strength,
    CaliperEdgePolarity Polarity,
    double ResidualRmse,
    double LocalizationSigmaPx,
    bool Ambiguous);

public readonly record struct CaliperScoredPair(
    int FirstIndex,
    int SecondIndex,
    double WidthPx,
    double Score);

public sealed record CaliperGaussianDerivativeOptions(
    double EdgeThreshold,
    string Polarity = "Both",
    double SigmaPx = 1.2,
    double SamplePitchPx = 1.0);

public sealed record CaliperPairSelectionOptions(
    string PairDirection = "any",
    string PairSelect = "BestScore",
    int ExpectedCount = 1,
    double ExpectedWidthPx = 0.0,
    double MinWidthPx = 0.0,
    double MaxWidthPx = 0.0,
    double ScanCenterPx = 0.0);

public static class CaliperMeasurementEngine
{
    private const int CancellationCheckInterval = 256;
    private const double DirectFirMaxSigmaSamples = 16.0;
    private const double FastGaussianCutoffSigmas = 3.5;

    /// <summary>
    /// 计算垂直投影带上的算术均值或 Alpha-Trimmed Mean（裁剪首尾极值以抑制局部反光/划痕）。
    /// </summary>
    public static double ComputeTrimmedMean(ReadOnlySpan<double> samples, double trimRatio, double[]? scratchBuffer = null)
    {
        var count = samples.Length;
        if (count == 0)
        {
            return 0.0;
        }

        var clampedTrim = double.IsFinite(trimRatio) ? Math.Clamp(trimRatio, 0.0, 0.45) : 0.0;
        if (clampedTrim <= 1e-9 || count < 5)
        {
            double sum = 0.0;
            for (var i = 0; i < count; i++)
            {
                sum += samples[i];
            }

            return sum / count;
        }

        var buffer = scratchBuffer != null && scratchBuffer.Length >= count
            ? scratchBuffer
            : new double[count];
        samples.CopyTo(buffer.AsSpan(0, count));
        Array.Sort(buffer, 0, count);

        var trimCount = (int)Math.Floor(count * clampedTrim);
        if (trimCount * 2 >= count)
        {
            trimCount = (count - 1) / 2;
        }

        var start = trimCount;
        var end = count - trimCount;
        double trimmedSum = 0.0;
        for (var i = start; i < end; i++)
        {
            trimmedSum += buffer[i];
        }

        return trimmedSum / Math.Max(end - start, 1);
    }

    /// <summary>
    /// 构建物理空间 1D 一阶高斯导数卷积核，并按单位阶跃响应归一化：
    /// 对比度为 DeltaI 的台阶边卷积后的峰值响应严格等于 +DeltaI（暗到亮）或 -DeltaI（亮到暗）。
    /// </summary>
    public static double[] BuildStepNormalizedGaussianDerivativeKernel(double sigmaSamples)
    {
        var safeSigma = double.IsFinite(sigmaSamples) ? Math.Max(0.5, sigmaSamples) : 1.2;
        var radius = Math.Max(2, (int)Math.Ceiling(3.0 * safeSigma));
        var length = (radius * 2) + 1;
        var kernel = new double[length];
        var twoSigmaSq = 2.0 * safeSigma * safeSigma;
        double stepGain = 0.0;

        for (var k = -radius; k <= radius; k++)
        {
            // 卷积 (f * h)[i] = sum_k f[i - k] * h[k + radius]
            // DarkToLight 时右侧 i + m (即 k = -m < 0) 灰度更高，因此 k < 0 处权重取正
            var value = -k * Math.Exp(-(k * k) / twoSigmaSq);
            kernel[k + radius] = value;
            if (k < 0)
            {
                stepGain += Math.Abs(value);
            }
        }

        if (stepGain > 1e-12)
        {
            for (var i = 0; i < length; i++)
            {
                kernel[i] /= stepGain;
            }
        }

        return kernel;
    }

    /// <summary>
    /// 在物理空间（台阶对比度量纲）上无污染估计 1D 剖面的自适应边缘门限：
    /// 采用跨 1 像素物理步长的二阶差分 MAD 估计背景噪声，避免短扫描窗或密集条带被边缘高斯宽瓣自污染。
    /// </summary>
    public static double EstimateStepEdgeThreshold(
        IReadOnlyList<double> profile,
        double samplePitchPx = 1.0,
        double sigmaPx = 1.2,
        double minimumThreshold = 6.0,
        double maxAdaptiveThreshold = 45.0)
    {
        var safeMin = double.IsFinite(minimumThreshold) ? Math.Max(0.5, minimumThreshold) : 6.0;
        var safeMax = double.IsFinite(maxAdaptiveThreshold) ? Math.Max(safeMin, maxAdaptiveThreshold) : Math.Max(safeMin, 45.0);
        var n = profile.Count;
        if (n < 5)
        {
            return safeMin;
        }

        var pitch = double.IsFinite(samplePitchPx) && samplePitchPx > 1e-9 ? samplePitchPx : 1.0;
        var safeSigmaPx = double.IsFinite(sigmaPx) ? Math.Clamp(sigmaPx, 0.5, 10.0) : 1.2;
        var samplesPerPixel = 1.0 / pitch;
        if (samplesPerPixel > n)
        {
            return safeMin;
        }

        var step = Math.Max(1, (int)Math.Round(samplesPerPixel));

        // 扫描跨度过短（< ~4.5 px）时边缘本身主导大部分差分样本，直接回退至最小门限避免误杀真实低对比度边缘
        if (n < (4L * step) + 5L)
        {
            return safeMin;
        }

        var d2Count = n - (2 * step);
        var absSecondDiff = new double[d2Count];
        var validCount = 0;
        const double invSqrt6 = 0.40824829046386302;
        for (var i = step; i < n - step; i++)
        {
            var prev = profile[i - step];
            var curr = profile[i];
            var next = profile[i + step];
            if (!double.IsFinite(prev) || !double.IsFinite(curr) || !double.IsFinite(next))
            {
                continue;
            }

            absSecondDiff[validCount++] = Math.Abs(next - (2.0 * curr) + prev) * invSqrt6;
        }

        if (validCount == 0)
        {
            return safeMin;
        }

        Array.Sort(absSecondDiff, 0, validCount);
        var mid = validCount / 2;
        var medianAbsD2 = (validCount & 1) == 1
            ? absSecondDiff[mid]
            : 0.5 * (absSecondDiff[mid - 1] + absSecondDiff[mid]);

        // 正态噪声下 median(|d2|) * 1.4826 ≈ sigma_noise；台阶归一化高斯导数核对 1px 独立噪声的 L2 增益 ≈ 0.941 / sqrt(sigmaPx)
        var sigmaNoise = medianAbsD2 * 1.4826;
        var kernelNoiseGain = 0.941 / Math.Sqrt(safeSigmaPx);
        var adaptive = 4.0 * sigmaNoise * kernelNoiseGain;
        return Math.Clamp(adaptive, safeMin, safeMax);
    }

    /// <summary>
    /// 基于物理空间 Steger 1D 高斯导数模型检测亚像素边缘，输出无偏位置、拟合残差与多峰歧义度。
    /// </summary>
    public static List<CaliperDetectedEdge> DetectEdgesGaussianDerivative(
        IReadOnlyList<double> profile,
        CaliperGaussianDerivativeOptions options,
        CancellationToken cancellationToken = default)
    {
        var edges = new List<CaliperDetectedEdge>();
        var n = profile.Count;
        if (n < 5)
        {
            return edges;
        }

        var pitch = double.IsFinite(options.SamplePitchPx) && options.SamplePitchPx > 1e-9
            ? options.SamplePitchPx
            : 1.0;
        var sigmaPx = double.IsFinite(options.SigmaPx) ? Math.Clamp(options.SigmaPx, 0.5, 12.0) : 1.2;
        var sigmaSamples = Math.Max(0.5, sigmaPx / pitch);
        var threshold = double.IsFinite(options.EdgeThreshold) ? Math.Max(0.5, options.EdgeThreshold) : 18.0;

        var response = sigmaSamples <= DirectFirMaxSigmaSamples
            ? ComputeDirectGaussianDerivativeResponse(profile, sigmaSamples, cancellationToken)
            : ComputeFastGaussianDerivativeResponse(profile, sigmaSamples, cancellationToken);

        var minSepSamples = Math.Max(2.0, 1.5 * sigmaSamples);
        var evalRadius = Math.Clamp((int)Math.Ceiling(2.0 * sigmaSamples), 2, 12);
        var ambigExcl = Math.Max(2, (int)Math.Ceiling(1.5 * sigmaSamples));
        var ambigRadius = Math.Max(
            Math.Clamp((int)Math.Ceiling(5.0 * sigmaSamples), 6, 30),
            ambigExcl + Math.Clamp((int)Math.Ceiling(2.5 * sigmaSamples), 4, 128));

        for (var i = 1; i < n - 1; i++)
        {
            if (i % CancellationCheckInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var val = response[i];
            if (!double.IsFinite(val) || !double.IsFinite(response[i - 1]) || !double.IsFinite(response[i + 1]))
            {
                continue;
            }

            var mag = Math.Abs(val);
            if (mag < threshold)
            {
                continue;
            }

            var sign = val >= 0.0 ? 1.0 : -1.0;
            var left = response[i - 1] * sign;
            var right = response[i + 1] * sign;
            if (mag < left || mag < right || (mag == left && mag == right))
            {
                continue;
            }

            var polarity = sign > 0.0 ? CaliperEdgePolarity.DarkToLight : CaliperEdgePolarity.LightToDark;
            if (!PolarityMatches(polarity, options.Polarity))
            {
                continue;
            }

            var denom = left - (2.0 * mag) + right;
            var offset = Math.Abs(denom) <= 1e-12
                ? 0.0
                : Math.Clamp(0.5 * (left - right) / denom, -0.5, 0.5);
            var samplePos = Math.Clamp(i + offset, 0.0, n - 1.0);
            var physPos = samplePos * pitch;

            // 计算局部高斯导数包络残差 RMSE
            double residualSqSum = 0.0;
            var evalCount = 0;
            var evalStart = Math.Max(1, i - evalRadius);
            var evalEnd = Math.Min(n - 2, i + evalRadius);
            var twoSigmaSq = 2.0 * sigmaSamples * sigmaSamples;
            for (var idx = evalStart; idx <= evalEnd; idx++)
            {
                var d = idx - samplePos;
                var expected = mag * Math.Exp(-(d * d) / twoSigmaSq);
                var observed = Math.Max(0.0, response[idx] * sign);
                var diff = observed - expected;
                residualSqSum += diff * diff;
                evalCount++;
            }

            var residualRmse = Math.Sqrt(residualSqSum / Math.Max(evalCount, 1));
            var curvature = Math.Abs(denom);
            var sigmaSamplesEst = Math.Clamp(
                (residualRmse + 0.05) / Math.Max(curvature, 1e-4),
                0.02,
                2.0);
            var localizationSigmaPx = Math.Clamp(sigmaSamplesEst * pitch, 0.01, 2.0);

            // 检查邻域同极性次峰歧义
            double secondary = 0.0;
            var ambigStart = Math.Max(1, i - ambigRadius);
            var ambigEnd = Math.Min(n - 2, i + ambigRadius);
            for (var idx = ambigStart; idx <= ambigEnd; idx++)
            {
                if (Math.Abs(idx - i) <= ambigExcl)
                {
                    continue;
                }

                var cand = response[idx] * sign;
                if (cand > secondary)
                {
                    secondary = cand;
                }
            }

            var ambiguous = secondary >= mag * 0.82;
            var edge = new CaliperDetectedEdge(
                samplePos,
                physPos,
                mag,
                polarity,
                residualRmse,
                localizationSigmaPx,
                ambiguous);

            if (edges.Count > 0 && samplePos - edges[^1].SamplePosition < minSepSamples)
            {
                if (edge.Strength > edges[^1].Strength)
                {
                    edges[^1] = edge;
                }

                continue;
            }

            edges.Add(edge);
        }

        return edges;
    }

    private static double[] ComputeDirectGaussianDerivativeResponse(
        IReadOnlyList<double> profile,
        double sigmaSamples,
        CancellationToken cancellationToken)
    {
        var n = profile.Count;
        var kernel = BuildStepNormalizedGaussianDerivativeKernel(sigmaSamples);
        var radius = (kernel.Length - 1) / 2;
        var response = new double[n];

        for (var i = 0; i < n; i++)
        {
            if (i % CancellationCheckInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            double acc = 0.0;
            for (var k = -radius; k <= radius; k++)
            {
                var sampleIdx = Math.Clamp(i - k, 0, n - 1);
                acc += profile[sampleIdx] * kernel[k + radius];
            }

            response[i] = acc;
        }

        return response;
    }

    /// <summary>
    /// 针对高过采样（sigmaSamples &gt; DirectFirMaxSigmaSamples）的 O(N) 分块多极高斯导数卷积：
    /// 利用分部求和恒等式 (f * g'_sigma)[i] = sum_j (f[j+1] - f[j]) * exp(-(i - j - 0.5)^2 / (2*sigma^2))，
    /// 将相邻差分聚合到宽度约为 sigma/4 的块内做二阶泰勒矩展开，彻底消除核宽随采样密度爆炸，同时保持阶跃单位增益与零边界衰减。
    /// </summary>
    private static double[] ComputeFastGaussianDerivativeResponse(
        IReadOnlyList<double> profile,
        double sigmaSamples,
        CancellationToken cancellationToken)
    {
        var n = profile.Count;
        var diffCount = n - 1;
        var blockSize = (int)Math.Min(Math.Max(2.0, Math.Floor(sigmaSamples / 4.0)), Math.Max(2, diffCount));
        var blockCount = (diffCount + blockSize - 1) / blockSize;

        var s0 = new double[blockCount];
        var s1 = new double[blockCount];
        var s2 = new double[blockCount];
        var blockCenters = new double[blockCount];

        for (var q = 0; q < blockCount; q++)
        {
            var start = q * blockSize;
            var end = Math.Min(diffCount, start + blockSize);
            var center = 0.5 * (start + end);
            blockCenters[q] = center;

            double m0 = 0.0;
            double m1 = 0.0;
            double m2 = 0.0;
            for (var j = start; j < end; j++)
            {
                if (j % CancellationCheckInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var df = profile[j + 1] - profile[j];
                if (df == 0.0)
                {
                    continue;
                }

                var delta = (j + 0.5) - center;
                m0 += df;
                m1 += df * delta;
                m2 += df * delta * delta;
            }

            s0[q] = m0;
            s1[q] = m1;
            s2[q] = m2;
        }

        var response = new double[n];
        var sigmaSq = sigmaSamples * sigmaSamples;
        var invSigmaSq = 1.0 / sigmaSq;
        var halfInvSigmaSq = 0.5 * invSigmaSq;
        var halfInvSigma4 = 0.5 * invSigmaSq * invSigmaSq;
        var cutoff = (FastGaussianCutoffSigmas * sigmaSamples) + (0.5 * blockSize);
        var stepRatio = Math.Exp(-invSigmaSq);

        for (var q = 0; q < blockCount; q++)
        {
            var m0 = s0[q];
            var m1 = s1[q];
            var m2 = s2[q];
            if (m0 == 0.0 && m1 == 0.0 && m2 == 0.0)
            {
                continue;
            }

            var center = blockCenters[q];
            var iStart = (int)Math.Clamp(Math.Floor(center - cutoff), 0.0, n - 1.0);
            var iEnd = (int)Math.Clamp(Math.Ceiling(center + cutoff), 0.0, n - 1.0);
            var u = iStart - center;
            var w = Math.Exp(-(u * u) * halfInvSigmaSq);
            var r = Math.Exp(-((2.0 * u) + 1.0) * halfInvSigmaSq);

            for (var i = iStart; i <= iEnd; i++)
            {
                if ((i - iStart) % CancellationCheckInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (i != iStart)
                    {
                        u = i - center;
                        w = Math.Exp(-(u * u) * halfInvSigmaSq);
                        r = Math.Exp(-((2.0 * u) + 1.0) * halfInvSigmaSq);
                    }
                }

                var poly = m0 + (u * invSigmaSq * m1) + (((u * u) - sigmaSq) * halfInvSigma4 * m2);
                response[i] += w * poly;

                u += 1.0;
                w *= r;
                r *= stepRatio;
            }
        }

        return response;
    }

    /// <summary>
    /// 单边测量模式（single_edge）下的候选边筛选。
    /// </summary>
    public static List<CaliperDetectedEdge> SelectSingleEdges(
        IReadOnlyList<CaliperDetectedEdge> edges,
        string edgeSelect,
        int expectedCount,
        double scanCenterPx)
    {
        if (edges.Count == 0 || expectedCount <= 0)
        {
            return new List<CaliperDetectedEdge>();
        }

        var mode = edgeSelect?.Trim().ToLowerInvariant() ?? "first";
        return mode switch
        {
            "last" => edges
                .OrderByDescending(static e => e.PhysicalPositionPx)
                .Take(expectedCount)
                .ToList(),
            "strongest" => edges
                .OrderByDescending(static e => e.Strength)
                .ThenBy(static e => e.PhysicalPositionPx)
                .Take(expectedCount)
                .ToList(),
            "closesttocenter" or "closest_to_center" => edges
                .OrderBy(e => Math.Abs(e.PhysicalPositionPx - scanCenterPx))
                .ThenByDescending(static e => e.Strength)
                .Take(expectedCount)
                .ToList(),
            "all" => edges.ToList(),
            _ => edges
                .OrderBy(static e => e.PhysicalPositionPx)
                .Take(expectedCount)
                .ToList()
        };
    }

    /// <summary>
    /// Cognex/Halcon 风格非相邻宽度评分边缘对匹配：
    /// 支持跨过中间划痕/反光假边，按对比度与期望宽度贴合度联合打分并贪心选取互不重叠的 Top-K 边缘对。
    /// </summary>
    public static List<CaliperScoredPair> BuildScoredPairs(
        IReadOnlyList<CaliperDetectedEdge> edges,
        CaliperPairSelectionOptions options)
    {
        var result = new List<CaliperScoredPair>();
        if (edges.Count < 2 || options.ExpectedCount <= 0)
        {
            return result;
        }

        var direction = options.PairDirection?.Trim().ToLowerInvariant() ?? "any";
        var selectMode = options.PairSelect?.Trim().ToLowerInvariant() ?? "bestscore";
        var hasMinWidth = double.IsFinite(options.MinWidthPx) && options.MinWidthPx > 0.0;
        var hasMaxWidth = double.IsFinite(options.MaxWidthPx) && options.MaxWidthPx > 0.0;
        var hasExpectedWidth = double.IsFinite(options.ExpectedWidthPx) && options.ExpectedWidthPx > 0.0;
        var widthTolerance = hasExpectedWidth ? Math.Max(options.ExpectedWidthPx * 0.25, 5.0) : 1.0;

        var candidates = new List<(CaliperScoredPair Pair, double Contrast, double WidthDiff, double CenterDist)>();
        for (var i = 0; i < edges.Count - 1; i++)
        {
            var e1 = edges[i];
            for (var j = i + 1; j < edges.Count; j++)
            {
                var e2 = edges[j];
                if (e1.Polarity == e2.Polarity)
                {
                    continue;
                }

                if (!PairDirectionMatches(e1.Polarity, e2.Polarity, direction))
                {
                    continue;
                }

                var width = e2.PhysicalPositionPx - e1.PhysicalPositionPx;
                if (width <= 1e-6)
                {
                    continue;
                }

                if (hasMinWidth && width < options.MinWidthPx)
                {
                    continue;
                }

                if (hasMaxWidth && width > options.MaxWidthPx)
                {
                    continue;
                }

                var contrast = 0.5 * (e1.Strength + e2.Strength);
                var widthDiff = hasExpectedWidth ? Math.Abs(width - options.ExpectedWidthPx) : 0.0;
                var widthAffinity = hasExpectedWidth
                    ? Math.Exp(-0.5 * Math.Pow(widthDiff / widthTolerance, 2.0))
                    : 1.0;
                var score = contrast * (0.3 + (0.7 * widthAffinity));
                var midpoint = 0.5 * (e1.PhysicalPositionPx + e2.PhysicalPositionPx);
                var centerDist = Math.Abs(midpoint - options.ScanCenterPx);

                candidates.Add((new CaliperScoredPair(i, j, width, score), contrast, widthDiff, centerDist));
            }
        }

        if (candidates.Count == 0)
        {
            return result;
        }

        IEnumerable<(CaliperScoredPair Pair, double Contrast, double WidthDiff, double CenterDist)> ordered = selectMode switch
        {
            "strongest" => candidates
                .OrderByDescending(static c => c.Contrast)
                .ThenBy(static c => c.WidthDiff)
                .ThenBy(static c => c.Pair.FirstIndex),
            "first" => candidates
                .OrderBy(static c => c.Pair.FirstIndex)
                .ThenBy(static c => c.Pair.SecondIndex),
            "last" => candidates
                .OrderByDescending(static c => c.Pair.SecondIndex)
                .ThenByDescending(static c => c.Pair.FirstIndex),
            "closesttocenter" or "closest_to_center" => candidates
                .OrderBy(static c => c.CenterDist)
                .ThenByDescending(static c => c.Pair.Score),
            _ => candidates
                .OrderByDescending(static c => c.Pair.Score)
                .ThenBy(static c => c.WidthDiff)
                .ThenBy(static c => c.Pair.FirstIndex)
        };

        foreach (var candidate in ordered)
        {
            var overlaps = false;
            foreach (var selected in result)
            {
                // Reject shared endpoints as well as nested or crossing spans so skipped internal
                // scratch/burr edges cannot be re-emitted as a second overlapping measurement.
                if (candidate.Pair.FirstIndex <= selected.SecondIndex &&
                    selected.FirstIndex <= candidate.Pair.SecondIndex)
                {
                    overlaps = true;
                    break;
                }
            }

            if (overlaps)
            {
                continue;
            }

            result.Add(candidate.Pair);
            if (result.Count >= options.ExpectedCount)
            {
                break;
            }
        }

        return result;
    }

    private static bool PolarityMatches(CaliperEdgePolarity detected, string polarity)
    {
        return (polarity?.Trim().ToLowerInvariant() ?? "both") switch
        {
            "darktolight" => detected == CaliperEdgePolarity.DarkToLight,
            "lighttodark" => detected == CaliperEdgePolarity.LightToDark,
            _ => true
        };
    }

    private static bool PairDirectionMatches(CaliperEdgePolarity first, CaliperEdgePolarity second, string direction)
    {
        return direction switch
        {
            "positive_to_negative" => first == CaliperEdgePolarity.DarkToLight && second == CaliperEdgePolarity.LightToDark,
            "negative_to_positive" => first == CaliperEdgePolarity.LightToDark && second == CaliperEdgePolarity.DarkToLight,
            _ => true
        };
    }
}
