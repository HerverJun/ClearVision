// ShadingCorrectionEngine.cs
// 光照校正纯托管核心算法引擎（零 OpenCV 依赖，可跨平台单元测试）
// 提供极性感知 2D 多项式 Tukey-IRLS 鲁棒背景曲面拟合、行分离解析求值、安全平场除法与降采样尺寸计算
// 作者：蘅芜君

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ShadingForegroundPolarity
{
    Auto = 0,
    DarkForeground = 1,
    BrightForeground = 2
}

internal enum ShadingTargetLevelMode
{
    BackgroundMedian = 0,
    BackgroundMean = 1,
    Fixed = 2
}

internal readonly record struct ShadingFlatFieldOptions(
    double MaxGain,
    double DarkOffset,
    ShadingTargetLevelMode TargetLevelMode,
    double FixedTargetLevel);

internal readonly record struct ShadingPolynomialOptions(
    int Order,
    ShadingForegroundPolarity Polarity,
    int MaxIterations = 6);

internal readonly record struct ShadingPolynomialFitResult(
    int Order,
    double[] Coefficients,
    int IterationsPerformed);

internal readonly record struct ShadingCorrectionStats(
    double BackgroundMin,
    double BackgroundMax,
    double BackgroundMean,
    double BackgroundMedian,
    double AppliedTargetLevel,
    double ClampedPixelRatio);

internal static class ShadingCorrectionEngine
{
    private const double MinFloorEpsilon = 1e-30;
    private const double RelativeEpsilonFactor = 1e-4;
    private const double RidgeRegularization = 1e-8;
    private const double MadScaleFactor = 1.4826;
    private const double TukeySymmetricC = 4.685;
    private const double TukeyForegroundC = 2.0;
    private const int MaxQuantileSamples = 16384;
    private const double GoldenRatioConjugate = 0.6180339887498949;

    /// <summary>
    /// 计算像素索引在 [-1, 1] 上的几何中心归一化坐标（与 INTER_AREA 区域降采样网格中心严格无偏对齐）。
    /// </summary>
    public static double NormalizedPixelCenter(int index, int length)
    {
        return length > 1 ? -1.0 + (2.0 * index + 1.0) / length : 0.0;
    }

    /// <summary>
    /// 计算多项式背景拟合用的降采样网格尺寸（长边不超过 maxDim，且不放大小图）。
    /// </summary>
    public static (int Width, int Height) ComputePolynomialGridSize(int width, int height, int maxDim = 64)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }

        var clampedMaxDim = Math.Max(8, maxDim);
        var maxSide = Math.Max(width, height);
        if (maxSide <= clampedMaxDim)
        {
            return (width, height);
        }

        var scale = (double)clampedMaxDim / maxSide;
        // 为极细长图像（如 4096x32 线阵条带）保留短轴至少 8 个采样点（且不放大小于 8 的轴），避免 2/3 阶多项式在短轴退化
        var minAxisSamples = Math.Min(clampedMaxDim, 8);
        var scaledW = Math.Clamp((int)Math.Round(width * scale), Math.Min(minAxisSamples, width), width);
        var scaledH = Math.Clamp((int)Math.Round(height * scale), Math.Min(minAxisSamples, height), height);
        return (scaledW, scaledH);
    }

    /// <summary>
    /// 计算形态学背景包络估计的降采样尺寸与各轴独立的等效奇数结构元核大小。
    /// </summary>
    public static (int ScaledWidth, int ScaledHeight, int ScaledKernelWidth, int ScaledKernelHeight, int SmoothKernelWidth, int SmoothKernelHeight) ComputeMorphologyDownsample(
        int width,
        int height,
        int kernelSize,
        int downsampleFactor)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }

        var factor = Math.Clamp(downsampleFactor, 1, 16);
        var scaledW = Math.Clamp(width / factor, Math.Min(16, width), width);
        var scaledH = Math.Clamp(height / factor, Math.Min(16, height), height);

        // 按水平/垂直实际缩放比分别换算结构元与平滑核，避免细长图像非等比缩放后短轴核足迹缩水
        var factorX = Math.Max(1.0, (double)width / scaledW);
        var factorY = Math.Max(1.0, (double)height / scaledH);

        var scaledKernelW = MakeOddAtLeast(3, (int)Math.Round(kernelSize / factorX));
        var scaledKernelH = MakeOddAtLeast(3, (int)Math.Round(kernelSize / factorY));
        var smoothKernelW = Math.Max(3, (scaledKernelW / 2) | 1);
        var smoothKernelH = Math.Max(3, (scaledKernelH / 2) | 1);

        return (scaledW, scaledH, scaledKernelW, scaledKernelH, smoothKernelW, smoothKernelH);
    }

    private static int MakeOddAtLeast(int minOdd, int value)
    {
        var clamped = Math.Max(minOdd, value);
        return clamped % 2 == 0 ? clamped + 1 : clamped;
    }

    /// <summary>
    /// 在单精度降采样网格上使用极性感知 Tukey-IRLS 拟合 2 阶或 3 阶二维多项式背景照度曲面。
    /// </summary>
    public static ShadingPolynomialFitResult FitRobustPolynomialBackground(
        ReadOnlySpan<float> grid,
        int width,
        int height,
        ShadingPolynomialOptions options)
    {
        var count = checked(width * height);
        if (grid.Length < count)
        {
            throw new ArgumentException("Grid buffer length is smaller than width * height.", nameof(grid));
        }

        var grid64 = new double[count];
        for (var i = 0; i < count; i++)
        {
            grid64[i] = grid[i];
        }

        return FitRobustPolynomialBackground((ReadOnlySpan<double>)grid64, width, height, options);
    }

    /// <summary>
    /// 在双精度降采样网格上使用极性感知 Tukey-IRLS 拟合 2 阶或 3 阶二维多项式背景照度曲面。
    /// </summary>
    public static ShadingPolynomialFitResult FitRobustPolynomialBackground(
        ReadOnlySpan<double> grid,
        int width,
        int height,
        ShadingPolynomialOptions options)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Grid dimensions must be positive.");
        }

        var count = checked(width * height);
        if (grid.Length < count)
        {
            throw new ArgumentException("Grid buffer length is smaller than width * height.", nameof(grid));
        }

        var order = options.Order == 3 ? 3 : 2;
        var termCount = order == 3 ? 10 : 6;
        var maxIterations = Math.Clamp(options.MaxIterations, 1, 20);

        // 若像素数少于多项式自由度，直接退化为常数背景（均值）
        if (count < termCount)
        {
            var mean = 0.0;
            for (var i = 0; i < count; i++)
            {
                mean += (grid[i] - mean) / (i + 1);
            }

            var fallbackCoeffs = new double[termCount];
            fallbackCoeffs[0] = Math.Max(0.0, mean);
            return new ShadingPolynomialFitResult(order, fallbackCoeffs, 0);
        }

        var nx = new double[width];
        var ny = new double[height];
        for (var x = 0; x < width; x++)
        {
            nx[x] = NormalizedPixelCenter(x, width);
        }

        for (var y = 0; y < height; y++)
        {
            ny[y] = NormalizedPixelCenter(y, height);
        }

        var design = new double[count * termCount];
        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        for (var y = 0; y < height; y++)
        {
            var py = ny[y];
            var py2 = py * py;
            var py3 = py2 * py;
            var rowOffset = y * width;

            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var val = grid[idx];
                if (val < minVal) minVal = val;
                if (val > maxVal) maxVal = val;

                var px = nx[x];
                var px2 = px * px;
                var baseIdx = idx * termCount;

                design[baseIdx] = 1.0;
                design[baseIdx + 1] = px;
                design[baseIdx + 2] = py;
                design[baseIdx + 3] = px2;
                design[baseIdx + 4] = px * py;
                design[baseIdx + 5] = py2;

                if (order == 3)
                {
                    design[baseIdx + 6] = px2 * px;
                    design[baseIdx + 7] = px2 * py;
                    design[baseIdx + 8] = px * py2;
                    design[baseIdx + 9] = py3;
                }
            }
        }

        var spanRange = maxVal - minVal;
        if (!double.IsFinite(spanRange) || spanRange <= 0.0)
        {
            var flatCoeffs = new double[termCount];
            flatCoeffs[0] = Math.Max(0.0, double.IsFinite(minVal) ? minVal : 0.0);
            return new ShadingPolynomialFitResult(order, flatCoeffs, 0);
        }

        var weights = new double[count];
        InitializePolaritySeedWeights(grid, count, termCount, options.Polarity, weights);

        var coeffs = new double[termCount];
        if (!SolveWeightedNormalEquations(design, grid, weights, count, termCount, coeffs))
        {
            Array.Fill(weights, 1.0);
            if (!SolveWeightedNormalEquations(design, grid, weights, count, termCount, coeffs))
            {
                coeffs[0] = Math.Max(0.0, 0.5 * minVal + 0.5 * maxVal);
            }
        }

        var residuals = new double[count];
        var scratch = new double[count];
        var iterationsDone = 0;

        for (var iter = 0; iter < maxIterations; iter++)
        {
            var inlierCount = 0;
            for (var i = 0; i < count; i++)
            {
                var pred = EvaluateRow(design, i * termCount, coeffs, termCount);
                var r = grid[i] - pred;
                residuals[i] = r;
                if (weights[i] > 0.05)
                {
                    scratch[inlierCount++] = r;
                }
            }

            if (inlierCount < termCount * 2)
            {
                Array.Copy(residuals, scratch, count);
                inlierCount = count;
            }

            Array.Sort(scratch, 0, inlierCount);
            var medRes = GetSortedQuantile(scratch, inlierCount, 0.50);
            for (var i = 0; i < inlierCount; i++)
            {
                scratch[i] = Math.Abs(scratch[i] - medRes);
            }

            Array.Sort(scratch, 0, inlierCount);
            var mad = GetSortedQuantile(scratch, inlierCount, 0.50);
            var sigma = Math.Max(MadScaleFactor * mad, 1e-4 * spanRange);
            var cSym = TukeySymmetricC * sigma;
            var cFg = TukeyForegroundC * sigma;

            var activeCount = 0;
            for (var i = 0; i < count; i++)
            {
                var r = residuals[i];
                var denom = options.Polarity switch
                {
                    ShadingForegroundPolarity.DarkForeground => r < 0.0 ? cFg : cSym,
                    ShadingForegroundPolarity.BrightForeground => r > 0.0 ? cFg : cSym,
                    _ => cSym
                };

                var u = r / denom;
                var absU = Math.Abs(u);
                if (absU < 1.0)
                {
                    var t = 1.0 - u * u;
                    var w = t * t;
                    weights[i] = w;
                    if (w > 1e-6)
                    {
                        activeCount++;
                    }
                }
                else
                {
                    weights[i] = 0.0;
                }
            }

            if (activeCount < termCount * 2)
            {
                break;
            }

            var nextCoeffs = new double[termCount];
            if (!SolveWeightedNormalEquations(design, grid, weights, count, termCount, nextCoeffs))
            {
                break;
            }

            coeffs = nextCoeffs;
            iterationsDone = iter + 1;
        }

        return new ShadingPolynomialFitResult(order, coeffs, iterationsDone);
    }

    /// <summary>
    /// 使用行分离秦九韶（Horner）方法在目标分辨率（如原图全尺寸）上解析重建非负多项式背景曲面（float 输出）。
    /// </summary>
    public static void EvaluatePolynomialSurface(
        ShadingPolynomialFitResult fit,
        int width,
        int height,
        Span<float> destination)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Surface dimensions must be positive.");
        }

        var count = checked(width * height);
        if (destination.Length < count)
        {
            throw new ArgumentException("Destination span is smaller than width * height.", nameof(destination));
        }

        var c = fit.Coefficients;
        if (c == null || c.Length < 6)
        {
            throw new ArgumentException("Polynomial fit coefficients must contain at least 6 terms.", nameof(fit));
        }

        var isOrder3 = fit.Order == 3 && c.Length >= 10;

        var nx = new double[width];
        for (var x = 0; x < width; x++)
        {
            nx[x] = NormalizedPixelCenter(x, width);
        }

        for (var y = 0; y < height; y++)
        {
            var py = NormalizedPixelCenter(y, height);
            var py2 = py * py;
            var rowOffset = y * width;

            if (isOrder3)
            {
                // P(x, y) = a0(y) + x * (a1(y) + x * (a2(y) + x * a3))
                var py3 = py2 * py;
                var a0 = c[0] + c[2] * py + c[5] * py2 + c[9] * py3;
                var a1 = c[1] + c[4] * py + c[8] * py2;
                var a2 = c[3] + c[7] * py;
                var a3 = c[6];

                for (var x = 0; x < width; x++)
                {
                    var px = nx[x];
                    var val = a0 + px * (a1 + px * (a2 + px * a3));
                    destination[rowOffset + x] = ClampToNonNegativeFloat(val);
                }
            }
            else
            {
                // P(x, y) = a0(y) + x * (a1(y) + x * a2)
                var a0 = c[0] + c[2] * py + c[5] * py2;
                var a1 = c[1] + c[4] * py;
                var a2 = c[3];

                for (var x = 0; x < width; x++)
                {
                    var px = nx[x];
                    var val = a0 + px * (a1 + px * a2);
                    destination[rowOffset + x] = ClampToNonNegativeFloat(val);
                }
            }
        }
    }

    /// <summary>
    /// 使用行分离秦九韶（Horner）方法在目标分辨率上解析重建非负多项式背景曲面（double 输出，供 CV_64F 无损路径使用）。
    /// </summary>
    public static void EvaluatePolynomialSurface(
        ShadingPolynomialFitResult fit,
        int width,
        int height,
        Span<double> destination)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Surface dimensions must be positive.");
        }

        var count = checked(width * height);
        if (destination.Length < count)
        {
            throw new ArgumentException("Destination span is smaller than width * height.", nameof(destination));
        }

        var c = fit.Coefficients;
        if (c == null || c.Length < 6)
        {
            throw new ArgumentException("Polynomial fit coefficients must contain at least 6 terms.", nameof(fit));
        }

        var isOrder3 = fit.Order == 3 && c.Length >= 10;

        var nx = new double[width];
        for (var x = 0; x < width; x++)
        {
            nx[x] = NormalizedPixelCenter(x, width);
        }

        for (var y = 0; y < height; y++)
        {
            var py = NormalizedPixelCenter(y, height);
            var py2 = py * py;
            var rowOffset = y * width;

            if (isOrder3)
            {
                var py3 = py2 * py;
                var a0 = c[0] + c[2] * py + c[5] * py2 + c[9] * py3;
                var a1 = c[1] + c[4] * py + c[8] * py2;
                var a2 = c[3] + c[7] * py;
                var a3 = c[6];

                for (var x = 0; x < width; x++)
                {
                    var px = nx[x];
                    var val = a0 + px * (a1 + px * (a2 + px * a3));
                    destination[rowOffset + x] = ClampToNonNegativeDouble(val);
                }
            }
            else
            {
                var a0 = c[0] + c[2] * py + c[5] * py2;
                var a1 = c[1] + c[4] * py;
                var a2 = c[3];

                for (var x = 0; x < width; x++)
                {
                    var px = nx[x];
                    var val = a0 + px * (a1 + px * a2);
                    destination[rowOffset + x] = ClampToNonNegativeDouble(val);
                }
            }
        }
    }

    /// <summary>
    /// 工业级安全平场除法（float 缓冲区版本）。
    /// </summary>
    public static ShadingCorrectionStats ApplySafeFlatFieldDivision(
        ReadOnlySpan<float> src,
        ReadOnlySpan<float> bg,
        Span<float> dst,
        ShadingFlatFieldOptions options)
    {
        var count = src.Length;
        if (bg.Length < count || dst.Length < count)
        {
            throw new ArgumentException("Source, background and destination spans must have matching lengths.");
        }

        if (count == 0)
        {
            return new ShadingCorrectionStats(0, 0, 0, 0, 0, 0);
        }

        var (stats, darkOffset, eps, targetAdj, minGain, maxGain, isDegenerateZeroBg) =
            AnalyzeBackgroundAndGainPlan(bg, options);

        if (isDegenerateZeroBg)
        {
            for (var i = 0; i < count; i++)
            {
                var sVal = darkOffset > 0.0 ? Math.Max(src[i] - darkOffset, 0.0) + darkOffset : src[i];
                dst[i] = ClampToFiniteFloat(sVal);
            }

            return stats;
        }

        var clampedCount = 0;
        for (var i = 0; i < count; i++)
        {
            var sAdj = darkOffset > 0.0 ? Math.Max((double)src[i] - darkOffset, 0.0) : src[i];
            var bAdj = bg[i] > darkOffset ? (double)bg[i] - darkOffset : 0.0;
            var denom = bAdj > eps ? bAdj : eps;

            var rawGain = targetAdj / denom;
            if (rawGain > maxGain)
            {
                clampedCount++;
                rawGain = maxGain;
            }
            else if (rawGain < minGain)
            {
                clampedCount++;
                rawGain = minGain;
            }

            dst[i] = ClampToFiniteFloat(sAdj * rawGain + darkOffset);
        }

        return stats with { ClampedPixelRatio = (double)clampedCount / count };
    }

    /// <summary>
    /// 工业级安全平场除法（double 无损缓冲区版本，供 CV_64F 全动态域使用）。
    /// </summary>
    public static ShadingCorrectionStats ApplySafeFlatFieldDivision(
        ReadOnlySpan<double> src,
        ReadOnlySpan<double> bg,
        Span<double> dst,
        ShadingFlatFieldOptions options)
    {
        var count = src.Length;
        if (bg.Length < count || dst.Length < count)
        {
            throw new ArgumentException("Source, background and destination spans must have matching lengths.");
        }

        if (count == 0)
        {
            return new ShadingCorrectionStats(0, 0, 0, 0, 0, 0);
        }

        var (stats, darkOffset, eps, targetAdj, minGain, maxGain, isDegenerateZeroBg) =
            AnalyzeBackgroundAndGainPlan(bg, options);

        if (isDegenerateZeroBg)
        {
            for (var i = 0; i < count; i++)
            {
                var sVal = darkOffset > 0.0 ? Math.Max(src[i] - darkOffset, 0.0) + darkOffset : src[i];
                dst[i] = ClampToFiniteDouble(sVal);
            }

            return stats;
        }

        var clampedCount = 0;
        for (var i = 0; i < count; i++)
        {
            var sAdj = darkOffset > 0.0 ? Math.Max(src[i] - darkOffset, 0.0) : src[i];
            var bAdj = bg[i] > darkOffset ? bg[i] - darkOffset : 0.0;
            var denom = bAdj > eps ? bAdj : eps;

            var rawGain = targetAdj / denom;
            if (rawGain > maxGain)
            {
                clampedCount++;
                rawGain = maxGain;
            }
            else if (rawGain < minGain)
            {
                clampedCount++;
                rawGain = minGain;
            }

            dst[i] = ClampToFiniteDouble(sAdj * rawGain + darkOffset);
        }

        return stats with { ClampedPixelRatio = (double)clampedCount / count };
    }

    public static ShadingCorrectionStats ComputeBasicStats(ReadOnlySpan<float> data)
    {
        var count = data.Length;
        if (count == 0)
        {
            return new ShadingCorrectionStats(0, 0, 0, 0, 0, 0);
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var mean = 0.0;

        for (var i = 0; i < count; i++)
        {
            var v = (double)data[i];
            if (v < min) min = v;
            if (v > max) max = v;
            mean += (v - mean) / (i + 1);
        }

        var sampleCount = Math.Min(count, MaxQuantileSamples);
        var samples = new double[sampleCount];
        for (var k = 0; k < sampleCount; k++)
        {
            samples[k] = data[GetStratifiedSampleIndex(k, sampleCount, count)];
        }

        Array.Sort(samples, 0, sampleCount);
        var median = GetSortedQuantile(samples, sampleCount, 0.50);
        return new ShadingCorrectionStats(min, max, mean, median, mean, 0.0);
    }

    public static ShadingCorrectionStats ComputeBasicStats(ReadOnlySpan<double> data)
    {
        var count = data.Length;
        if (count == 0)
        {
            return new ShadingCorrectionStats(0, 0, 0, 0, 0, 0);
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var mean = 0.0;

        for (var i = 0; i < count; i++)
        {
            var v = data[i];
            if (v < min) min = v;
            if (v > max) max = v;
            mean += (v - mean) / (i + 1);
        }

        var sampleCount = Math.Min(count, MaxQuantileSamples);
        var samples = new double[sampleCount];
        for (var k = 0; k < sampleCount; k++)
        {
            samples[k] = data[GetStratifiedSampleIndex(k, sampleCount, count)];
        }

        Array.Sort(samples, 0, sampleCount);
        var median = GetSortedQuantile(samples, sampleCount, 0.50);
        return new ShadingCorrectionStats(min, max, mean, median, mean, 0.0);
    }

    private static int GetStratifiedSampleIndex(int sampleIdx, int sampleCount, int totalCount)
    {
        if (sampleCount >= totalCount)
        {
            return sampleIdx;
        }

        var bucketStart = (long)sampleIdx * totalCount / sampleCount;
        var bucketEnd = (long)(sampleIdx + 1) * totalCount / sampleCount;
        var bucketLen = Math.Max(1L, bucketEnd - bucketStart);
        // 桶内采用黄金比例低差异相位偏移，避免线性等步长与图像行宽产生周期混叠
        var phase = ((sampleIdx + 0.5) * GoldenRatioConjugate) % 1.0;
        var offset = (long)(phase * bucketLen);
        if (offset >= bucketLen)
        {
            offset = bucketLen - 1;
        }

        return (int)(bucketStart + offset);
    }

    private static (
        ShadingCorrectionStats BaseStats,
        double DarkOffset,
        double Eps,
        double TargetAdj,
        double MinGain,
        double MaxGain,
        bool IsDegenerateZeroBg)
        AnalyzeBackgroundAndGainPlan(ReadOnlySpan<float> bg, ShadingFlatFieldOptions options)
    {
        var count = bg.Length;
        var maxGain = Math.Clamp(double.IsFinite(options.MaxGain) ? options.MaxGain : 4.0, 1.0, 20.0);
        var minGain = 1.0 / maxGain;
        var darkOffset = double.IsFinite(options.DarkOffset) && options.DarkOffset > 0.0 ? options.DarkOffset : 0.0;

        var rawBgMin = double.PositiveInfinity;
        var rawBgMax = double.NegativeInfinity;
        var rawBgMean = 0.0;
        var adjBgMean = 0.0;

        for (var i = 0; i < count; i++)
        {
            var bRaw = (double)bg[i];
            if (bRaw < rawBgMin) rawBgMin = bRaw;
            if (bRaw > rawBgMax) rawBgMax = bRaw;
            rawBgMean += (bRaw - rawBgMean) / (i + 1);

            var bAdj = bRaw > darkOffset ? bRaw - darkOffset : 0.0;
            adjBgMean += (bAdj - adjBgMean) / (i + 1);
        }

        var sampleCount = Math.Min(count, MaxQuantileSamples);
        var adjSamples = new double[sampleCount];
        var rawSamples = new double[sampleCount];
        for (var k = 0; k < sampleCount; k++)
        {
            var bRaw = (double)bg[GetStratifiedSampleIndex(k, sampleCount, count)];
            rawSamples[k] = bRaw;
            adjSamples[k] = bRaw > darkOffset ? bRaw - darkOffset : 0.0;
        }

        return FinalizeGainPlan(rawBgMin, rawBgMax, rawBgMean, adjBgMean, rawSamples, adjSamples, sampleCount, darkOffset, minGain, maxGain, options);
    }

    private static (
        ShadingCorrectionStats BaseStats,
        double DarkOffset,
        double Eps,
        double TargetAdj,
        double MinGain,
        double MaxGain,
        bool IsDegenerateZeroBg)
        AnalyzeBackgroundAndGainPlan(ReadOnlySpan<double> bg, ShadingFlatFieldOptions options)
    {
        var count = bg.Length;
        var maxGain = Math.Clamp(double.IsFinite(options.MaxGain) ? options.MaxGain : 4.0, 1.0, 20.0);
        var minGain = 1.0 / maxGain;
        var darkOffset = double.IsFinite(options.DarkOffset) && options.DarkOffset > 0.0 ? options.DarkOffset : 0.0;

        var rawBgMin = double.PositiveInfinity;
        var rawBgMax = double.NegativeInfinity;
        var rawBgMean = 0.0;
        var adjBgMean = 0.0;

        for (var i = 0; i < count; i++)
        {
            var bRaw = bg[i];
            if (bRaw < rawBgMin) rawBgMin = bRaw;
            if (bRaw > rawBgMax) rawBgMax = bRaw;
            rawBgMean += (bRaw - rawBgMean) / (i + 1);

            var bAdj = bRaw > darkOffset ? bRaw - darkOffset : 0.0;
            adjBgMean += (bAdj - adjBgMean) / (i + 1);
        }

        var sampleCount = Math.Min(count, MaxQuantileSamples);
        var adjSamples = new double[sampleCount];
        var rawSamples = new double[sampleCount];
        for (var k = 0; k < sampleCount; k++)
        {
            var bRaw = bg[GetStratifiedSampleIndex(k, sampleCount, count)];
            rawSamples[k] = bRaw;
            adjSamples[k] = bRaw > darkOffset ? bRaw - darkOffset : 0.0;
        }

        return FinalizeGainPlan(rawBgMin, rawBgMax, rawBgMean, adjBgMean, rawSamples, adjSamples, sampleCount, darkOffset, minGain, maxGain, options);
    }

    private static (
        ShadingCorrectionStats BaseStats,
        double DarkOffset,
        double Eps,
        double TargetAdj,
        double MinGain,
        double MaxGain,
        bool IsDegenerateZeroBg)
        FinalizeGainPlan(
            double rawBgMin,
            double rawBgMax,
            double rawBgMean,
            double adjBgMean,
            double[] rawSamples,
            double[] adjSamples,
            int sampleCount,
            double darkOffset,
            double minGain,
            double maxGain,
            ShadingFlatFieldOptions options)
    {
        Array.Sort(rawSamples, 0, sampleCount);
        Array.Sort(adjSamples, 0, sampleCount);

        var rawBgMedian = GetSortedQuantile(rawSamples, sampleCount, 0.50);
        var adjBgMedian = GetSortedQuantile(adjSamples, sampleCount, 0.50);
        var adjBgP95 = GetSortedQuantile(adjSamples, sampleCount, 0.95);
        var maxAdjBg = rawBgMax > darkOffset ? rawBgMax - darkOffset : 0.0;

        // 全黑或全处于暗偏置以下的退化背景：非 Fixed 模式下保持中性 1.0 增益，不虚报目标电平与截断比例
        if (maxAdjBg <= MinFloorEpsilon && options.TargetLevelMode != ShadingTargetLevelMode.Fixed)
        {
            var zeroStats = new ShadingCorrectionStats(
                BackgroundMin: rawBgMin,
                BackgroundMax: rawBgMax,
                BackgroundMean: rawBgMean,
                BackgroundMedian: rawBgMedian,
                AppliedTargetLevel: darkOffset,
                ClampedPixelRatio: 0.0);
            return (zeroStats, darkOffset, MinFloorEpsilon, 0.0, minGain, maxGain, true);
        }

        // 优先使用鲁棒背景尺度（P95 -> Median -> Mean），仅当鲁棒统计均退化时才回退到全局最大值，避免孤立高亮坏点抬高 eps 与目标亮度
        var robustBgScale = adjBgP95 > MinFloorEpsilon
            ? adjBgP95
            : (adjBgMedian > MinFloorEpsilon
                ? adjBgMedian
                : (adjBgMean > MinFloorEpsilon ? adjBgMean : maxAdjBg));
        var bgScale = Math.Max(robustBgScale, MinFloorEpsilon);
        var eps = Math.Max(MinFloorEpsilon, bgScale * RelativeEpsilonFactor);

        double targetAdj = options.TargetLevelMode switch
        {
            ShadingTargetLevelMode.BackgroundMean => adjBgMean > eps ? adjBgMean : bgScale,
            ShadingTargetLevelMode.Fixed => Math.Max(
                (double.IsFinite(options.FixedTargetLevel) ? options.FixedTargetLevel : rawBgMedian) - darkOffset,
                eps),
            _ => adjBgMedian > eps ? adjBgMedian : (adjBgMean > eps ? adjBgMean : bgScale)
        };

        var baseStats = new ShadingCorrectionStats(
            BackgroundMin: rawBgMin,
            BackgroundMax: rawBgMax,
            BackgroundMean: rawBgMean,
            BackgroundMedian: rawBgMedian,
            AppliedTargetLevel: ClampToFiniteDouble(targetAdj + darkOffset),
            ClampedPixelRatio: 0.0);

        return (baseStats, darkOffset, eps, targetAdj, minGain, maxGain, false);
    }

    private static float ClampToNonNegativeFloat(double value)
    {
        if (!double.IsFinite(value))
        {
            return value > 0.0 ? float.MaxValue : 0f;
        }

        if (value <= 0.0) return 0f;
        if (value >= float.MaxValue) return float.MaxValue;
        return (float)value;
    }

    private static double ClampToNonNegativeDouble(double value)
    {
        if (!double.IsFinite(value))
        {
            return value > 0.0 ? double.MaxValue : 0.0;
        }

        return value > 0.0 ? value : 0.0;
    }

    private static float ClampToFiniteFloat(double value)
    {
        if (double.IsNaN(value))
        {
            return 0f;
        }

        if (value >= float.MaxValue) return float.MaxValue;
        if (value <= -float.MaxValue) return -float.MaxValue;
        return (float)value;
    }

    private static double ClampToFiniteDouble(double value)
    {
        if (double.IsNaN(value))
        {
            return 0.0;
        }

        if (double.IsPositiveInfinity(value)) return double.MaxValue;
        if (double.IsNegativeInfinity(value)) return -double.MaxValue;
        return value;
    }

    private static void InitializePolaritySeedWeights(
        ReadOnlySpan<double> grid,
        int count,
        int termCount,
        ShadingForegroundPolarity polarity,
        double[] weights)
    {
        if (polarity == ShadingForegroundPolarity.Auto)
        {
            Array.Fill(weights, 1.0);
            return;
        }

        var sorted = new double[count];
        for (var i = 0; i < count; i++)
        {
            sorted[i] = grid[i];
        }

        Array.Sort(sorted);
        var (qLow, qHigh) = polarity == ShadingForegroundPolarity.DarkForeground
            ? (0.60, 0.97)
            : (0.03, 0.40);
        var lo = GetSortedQuantile(sorted, count, qLow);
        var hi = GetSortedQuantile(sorted, count, qHigh);

        var seedCount = 0;
        for (var i = 0; i < count; i++)
        {
            var v = grid[i];
            if (v >= lo && v <= hi)
            {
                weights[i] = 1.0;
                seedCount++;
            }
            else
            {
                weights[i] = 0.0;
            }
        }

        if (seedCount < termCount * 2)
        {
            Array.Fill(weights, 1.0);
        }
    }

    private static double EvaluateRow(double[] design, int rowOffset, double[] coeffs, int termCount)
    {
        var acc = 0.0;
        for (var j = 0; j < termCount; j++)
        {
            acc += design[rowOffset + j] * coeffs[j];
        }

        return acc;
    }

    private static bool SolveWeightedNormalEquations(
        double[] design,
        ReadOnlySpan<double> target,
        double[] weights,
        int count,
        int n,
        double[] solution)
    {
        var ata = new double[n * n];
        var atb = new double[n];

        for (var i = 0; i < count; i++)
        {
            var w = weights[i];
            if (w <= 0.0)
            {
                continue;
            }

            var rowOffset = i * n;
            var wz = w * target[i];

            for (var r = 0; r < n; r++)
            {
                var wr = w * design[rowOffset + r];
                atb[r] += design[rowOffset + r] * wz;

                var ataRow = r * n;
                for (var c = r; c < n; c++)
                {
                    ata[ataRow + c] += wr * design[rowOffset + c];
                }
            }
        }

        var maxDiag = 0.0;
        for (var r = 0; r < n; r++)
        {
            var d = Math.Abs(ata[r * n + r]);
            if (d > maxDiag) maxDiag = d;
        }

        var ridge = Math.Max(RidgeRegularization, maxDiag * 1e-12);
        for (var r = 0; r < n; r++)
        {
            ata[r * n + r] += ridge;
            for (var c = 0; c < r; c++)
            {
                ata[r * n + c] = ata[c * n + r];
            }
        }

        if (TrySolveCholesky(ata, atb, n, solution))
        {
            return true;
        }

        return TrySolveGaussianElimination(ata, atb, n, solution);
    }

    private static bool TrySolveCholesky(double[] a, double[] b, int n, double[] x)
    {
        var l = new double[n * n];

        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j <= i; j++)
            {
                var sum = a[i * n + j];
                for (var k = 0; k < j; k++)
                {
                    sum -= l[i * n + k] * l[j * n + k];
                }

                if (i == j)
                {
                    if (sum <= 0.0 || !double.IsFinite(sum))
                    {
                        return false;
                    }

                    l[i * n + j] = Math.Sqrt(sum);
                }
                else
                {
                    l[i * n + j] = sum / l[j * n + j];
                }
            }
        }

        var y = new double[n];
        for (var i = 0; i < n; i++)
        {
            var sum = b[i];
            for (var k = 0; k < i; k++)
            {
                sum -= l[i * n + k] * y[k];
            }

            y[i] = sum / l[i * n + i];
        }

        for (var i = n - 1; i >= 0; i--)
        {
            var sum = y[i];
            for (var k = i + 1; k < n; k++)
            {
                sum -= l[k * n + i] * x[k];
            }

            var val = sum / l[i * n + i];
            if (!double.IsFinite(val))
            {
                return false;
            }

            x[i] = val;
        }

        return true;
    }

    private static bool TrySolveGaussianElimination(double[] a, double[] b, int n, double[] x)
    {
        var mat = (double[])a.Clone();
        var rhs = (double[])b.Clone();

        for (var col = 0; col < n; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(mat[col * n + col]);
            for (var row = col + 1; row < n; row++)
            {
                var v = Math.Abs(mat[row * n + col]);
                if (v > maxAbs)
                {
                    maxAbs = v;
                    pivotRow = row;
                }
            }

            if (maxAbs <= 0.0 || !double.IsFinite(maxAbs))
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var k = col; k < n; k++)
                {
                    (mat[col * n + k], mat[pivotRow * n + k]) = (mat[pivotRow * n + k], mat[col * n + k]);
                }

                (rhs[col], rhs[pivotRow]) = (rhs[pivotRow], rhs[col]);
            }

            var pivot = mat[col * n + col];
            for (var row = col + 1; row < n; row++)
            {
                var factor = mat[row * n + col] / pivot;
                for (var k = col; k < n; k++)
                {
                    mat[row * n + k] -= factor * mat[col * n + k];
                }

                rhs[row] -= factor * rhs[col];
            }
        }

        for (var row = n - 1; row >= 0; row--)
        {
            var sum = rhs[row];
            for (var col = row + 1; col < n; col++)
            {
                sum -= mat[row * n + col] * x[col];
            }

            var val = sum / mat[row * n + row];
            if (!double.IsFinite(val))
            {
                return false;
            }

            x[row] = val;
        }

        return true;
    }

    private static double GetSortedQuantile(double[] sorted, int length, double q)
    {
        if (length <= 0)
        {
            return 0.0;
        }

        if (length == 1)
        {
            return sorted[0];
        }

        var pos = Math.Clamp(q, 0.0, 1.0) * (length - 1);
        var lower = (int)Math.Floor(pos);
        var upper = (int)Math.Ceiling(pos);
        if (lower == upper)
        {
            return sorted[lower];
        }

        var frac = pos - lower;
        return sorted[lower] + frac * (sorted[upper] - sorted[lower]);
    }
}
