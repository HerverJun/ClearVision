// DevernaySubpixelEdgeEngine.cs
// Devernay (1995) 连续高斯一阶导数亚像素非极大值抑制与滞后连通轮廓提取引擎（纯托管实现，零 OpenCV 依赖）

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Devernay 亚像素边缘点结果。
/// </summary>
public readonly record struct DevernayEdgePoint(
    double X,
    double Y,
    double NormalX,
    double NormalY,
    double Strength,
    int ContourId);

/// <summary>
/// Devernay 亚像素边缘检测汇总结果。
/// </summary>
public sealed class DevernayEdgeDetectionResult
{
    public static DevernayEdgeDetectionResult Empty { get; } = new(Array.Empty<DevernayEdgePoint>(), 0);

    public DevernayEdgeDetectionResult(IReadOnlyList<DevernayEdgePoint> points, int contourCount)
    {
        Points = points;
        ContourCount = contourCount;
    }

    public IReadOnlyList<DevernayEdgePoint> Points { get; }

    public int ContourCount { get; }
}

/// <summary>
/// 纯托管 Devernay (1995) 亚像素边缘检测核心引擎：
/// 1. Sobel-3x3 等效增益标定的可分离高斯平滑与一阶导数核；
/// 2. 沿主梯度坐标轴的 1D 抛物线亚像素非极大值抑制（消除 Canny 四方向量化与双线性采样偏置）；
/// 3. 基于浮点梯度幅值的双阈值滞后八连通轮廓提取。
/// </summary>
public static class DevernaySubpixelEdgeEngine
{
    /// <summary>
    /// Sobel 3x3 算子对阶跃边缘的等效增益系数，用于保持 LowThreshold/HighThreshold 与 Canny 路径量纲兼容。
    /// </summary>
    public const double DefaultSobelEquivalentGain = 4.0;

    private const double NumericalEpsilon = 1e-10;
    private const double MinEffectiveThreshold = 1e-6;

    /// <summary>
    /// 计算给定 sigma 下的可分离 1D 高斯平滑核与一阶导数相关核（用于 SepFilter2D / 互相关语义）。
    /// </summary>
    public static (double[] SmoothingKernel, double[] FirstDerivativeKernel, int Radius) CreateGaussianKernels(
        double sigma,
        double sobelEquivalentGain = DefaultSobelEquivalentGain)
    {
        var effectiveSigma = Math.Clamp(double.IsFinite(sigma) ? sigma : 1.0, 0.1, 10.0);
        var effectiveGain = double.IsFinite(sobelEquivalentGain) && sobelEquivalentGain > 0.0
            ? sobelEquivalentGain
            : DefaultSobelEquivalentGain;

        var radius = Math.Max(1, (int)Math.Ceiling(effectiveSigma * 3.0));
        var length = (radius * 2) + 1;
        var sigma2 = effectiveSigma * effectiveSigma;

        var smoothing = new double[length];
        double sum = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            var value = Math.Exp(-(i * i) / (2.0 * sigma2));
            smoothing[i + radius] = value;
            sum += value;
        }

        for (var i = 0; i < length; i++)
        {
            smoothing[i] /= sum;
        }

        var derivative = new double[length];
        double firstMoment = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            // 互相关语义 sum_i K[i+r] * I(x+i)：暗到亮阶跃边缘产生正梯度
            var rawDeriv = i * Math.Exp(-(i * i) / (2.0 * sigma2));
            derivative[i + radius] = rawDeriv;
            firstMoment += i * rawDeriv;
        }

        // 一阶矩归一化（sum_i i * d[i] = effectiveGain）：
        // 在 sigma >= 1.0 时与连续高斯一阶导数等价，在极小 sigma（如 0.1~0.3）时平滑退化为 Sobel 等效中心差分 [-2, 0, +2]，避免离散采样塌缩为零
        if (firstMoment > 1e-300)
        {
            var scale = effectiveGain / firstMoment;
            for (var i = 0; i < length; i++)
            {
                derivative[i] *= scale;
            }
        }
        else
        {
            Array.Clear(derivative);
            derivative[radius - 1] = -0.5 * effectiveGain;
            derivative[radius + 1] = 0.5 * effectiveGain;
        }

        return (smoothing, derivative, radius);
    }

    /// <summary>
    /// 纯托管二维可分离高斯一阶导数计算（Replicate 边界），用于无 OpenCV 环境直接执行端到端亚像素边缘提取。
    /// </summary>
    public static (double[] GradX, double[] GradY) ComputeSeparableGradients(
        ReadOnlySpan<double> gray,
        int width,
        int height,
        double sigma,
        double sobelEquivalentGain = DefaultSobelEquivalentGain,
        CancellationToken cancellationToken = default)
    {
        if (width <= 0 || height <= 0)
        {
            return (Array.Empty<double>(), Array.Empty<double>());
        }

        var pixelCount = width * height;
        if (gray.Length < pixelCount)
        {
            throw new ArgumentException("Input grayscale buffer length is smaller than width * height.", nameof(gray));
        }

        var (smoothKernel, derivKernel, radius) = CreateGaussianKernels(sigma, sobelEquivalentGain);

        var tempX = new double[pixelCount];
        var gradX = new double[pixelCount];
        var tempY = new double[pixelCount];
        var gradY = new double[pixelCount];

        // GradX: 水平一阶导数 + 垂直高斯平滑
        ConvolveHorizontalReplicate(gray, tempX, width, height, derivKernel, radius, cancellationToken);
        ConvolveVerticalReplicate(tempX, gradX, width, height, smoothKernel, radius, cancellationToken);

        // GradY: 水平高斯平滑 + 垂直一阶导数
        ConvolveHorizontalReplicate(gray, tempY, width, height, smoothKernel, radius, cancellationToken);
        ConvolveVerticalReplicate(tempY, gradY, width, height, derivKernel, radius, cancellationToken);

        return (gradX, gradY);
    }

    /// <summary>
    /// 从灰度缓冲直接执行完整的 Devernay 亚像素边缘检测（高斯一阶导数 + 轴向亚像素 NMS + 滞后连通轮廓提取）。
    /// </summary>
    public static DevernayEdgeDetectionResult DetectFromGrayBuffer(
        ReadOnlySpan<double> gray,
        int width,
        int height,
        double sigma,
        double lowThreshold,
        double highThreshold,
        int minContourLength = 3,
        double maxOffset = 0.5,
        CancellationToken cancellationToken = default)
    {
        if (width < 3 || height < 3)
        {
            return DevernayEdgeDetectionResult.Empty;
        }

        var (gradX, gradY) = ComputeSeparableGradients(
            gray,
            width,
            height,
            sigma,
            DefaultSobelEquivalentGain,
            cancellationToken);

        return DetectFromGradients(
            gradX,
            gradY,
            width,
            height,
            lowThreshold,
            highThreshold,
            minContourLength,
            maxOffset,
            cancellationToken);
    }

    /// <summary>
    /// 基于预计算的连续一阶梯度平面 (gradX, gradY) 执行 Devernay 1D 轴向亚像素 NMS 与双阈值滞后连通轮廓提取。
    /// </summary>
    public static DevernayEdgeDetectionResult DetectFromGradients(
        ReadOnlySpan<double> gradX,
        ReadOnlySpan<double> gradY,
        int width,
        int height,
        double lowThreshold,
        double highThreshold,
        int minContourLength = 3,
        double maxOffset = 0.5,
        CancellationToken cancellationToken = default)
    {
        if (width < 3 || height < 3)
        {
            return DevernayEdgeDetectionResult.Empty;
        }

        var pixelCount = width * height;
        if (gradX.Length < pixelCount)
        {
            throw new ArgumentException("gradX buffer length is smaller than width * height.", nameof(gradX));
        }

        if (gradY.Length < pixelCount)
        {
            throw new ArgumentException("gradY buffer length is smaller than width * height.", nameof(gradY));
        }

        var effectiveLow = Math.Max(MinEffectiveThreshold, double.IsFinite(lowThreshold) ? lowThreshold : MinEffectiveThreshold);
        var effectiveHigh = Math.Max(effectiveLow, double.IsFinite(highThreshold) ? highThreshold : effectiveLow);
        var effectiveMinContourLength = Math.Max(1, minContourLength);
        var effectiveMaxOffset = double.IsFinite(maxOffset) && maxOffset > 0.0
            ? Math.Min(maxOffset, 0.5)
            : 0.5;

        var gradMag = new double[pixelCount];
        var hasStrongCandidate = false;
        for (var i = 0; i < pixelCount; i++)
        {
            var gx = gradX[i];
            var gy = gradY[i];
            if (!double.IsFinite(gx) || !double.IsFinite(gy))
            {
                continue;
            }

            var mag = Math.Sqrt((gx * gx) + (gy * gy));
            gradMag[i] = mag;
            if (mag >= effectiveHigh)
            {
                hasStrongCandidate = true;
            }
        }

        if (!hasStrongCandidate)
        {
            return DevernayEdgeDetectionResult.Empty;
        }

        // edgeMask: 0 = 非边缘, 1 = 弱边缘 (>= low), 2 = 强边缘 (>= high)
        var edgeMask = new byte[pixelCount];
        var subX = new double[pixelCount];
        var subY = new double[pixelCount];
        var strongSeeds = new List<int>();

        for (var y = 1; y < height - 1; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;

            for (var x = 1; x < width - 1; x++)
            {
                var idx = rowOffset + x;
                var mCenter = gradMag[idx];
                if (mCenter < effectiveLow)
                {
                    continue;
                }

                var gx = gradX[idx];
                var gy = gradY[idx];
                if (Math.Abs(gx) >= Math.Abs(gy))
                {
                    var mLeft = gradMag[idx - 1];
                    var mRight = gradMag[idx + 1];
                    if (mCenter < mLeft || mCenter <= mRight)
                    {
                        continue;
                    }

                    var offset = ComputeParabolicOffset(mLeft, mCenter, mRight, effectiveMaxOffset);
                    if (!double.IsFinite(offset))
                    {
                        continue;
                    }

                    subX[idx] = x + offset;
                    subY[idx] = y;
                }
                else
                {
                    var mUp = gradMag[idx - width];
                    var mDown = gradMag[idx + width];
                    if (mCenter < mUp || mCenter <= mDown)
                    {
                        continue;
                    }

                    var offset = ComputeParabolicOffset(mUp, mCenter, mDown, effectiveMaxOffset);
                    if (!double.IsFinite(offset))
                    {
                        continue;
                    }

                    subX[idx] = x;
                    subY[idx] = y + offset;
                }

                if (mCenter >= effectiveHigh)
                {
                    edgeMask[idx] = 2;
                    strongSeeds.Add(idx);
                }
                else
                {
                    edgeMask[idx] = 1;
                }
            }
        }

        if (strongSeeds.Count == 0)
        {
            return DevernayEdgeDetectionResult.Empty;
        }

        var visited = new byte[pixelCount];
        var stack = new Stack<int>();
        var component = new List<int>();
        var resultPoints = new List<DevernayEdgePoint>(strongSeeds.Count);
        var contourCount = 0;

        foreach (var seed in strongSeeds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (visited[seed] != 0)
            {
                continue;
            }

            component.Clear();
            visited[seed] = 1;
            stack.Push(seed);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                component.Add(current);

                var cy = current / width;
                var cx = current - (cy * width);

                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = cy + dy;
                    if (ny < 1 || ny >= height - 1)
                    {
                        continue;
                    }

                    var nRow = ny * width;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0)
                        {
                            continue;
                        }

                        var nx = cx + dx;
                        if (nx < 1 || nx >= width - 1)
                        {
                            continue;
                        }

                        var nIdx = nRow + nx;
                        if (visited[nIdx] == 0 && edgeMask[nIdx] != 0)
                        {
                            visited[nIdx] = 1;
                            stack.Push(nIdx);
                        }
                    }
                }
            }

            if (component.Count < effectiveMinContourLength)
            {
                continue;
            }

            var contourId = contourCount;
            contourCount++;

            for (var i = 0; i < component.Count; i++)
            {
                var idx = component[i];
                var mag = gradMag[idx];
                if (mag <= NumericalEpsilon)
                {
                    continue;
                }

                resultPoints.Add(new DevernayEdgePoint(
                    X: subX[idx],
                    Y: subY[idx],
                    NormalX: gradX[idx] / mag,
                    NormalY: gradY[idx] / mag,
                    Strength: mag,
                    ContourId: contourId));
            }
        }

        return new DevernayEdgeDetectionResult(resultPoints, contourCount);
    }

    private static double ComputeParabolicOffset(double mPrev, double mCenter, double mNext, double maxOffset)
    {
        var denom = mPrev - (2.0 * mCenter) + mNext;
        var offset = Math.Abs(denom) > NumericalEpsilon
            ? 0.5 * (mPrev - mNext) / denom
            : 0.0;

        if (!double.IsFinite(offset))
        {
            return double.NaN;
        }

        return Math.Clamp(offset, -maxOffset, maxOffset);
    }

    private static void ConvolveHorizontalReplicate(
        ReadOnlySpan<double> src,
        double[] dst,
        int width,
        int height,
        double[] kernel,
        int radius,
        CancellationToken cancellationToken)
    {
        var maxX = width - 1;
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                double acc = 0.0;
                for (var k = -radius; k <= radius; k++)
                {
                    var sx = Math.Clamp(x + k, 0, maxX);
                    acc += src[rowOffset + sx] * kernel[k + radius];
                }

                dst[rowOffset + x] = acc;
            }
        }
    }

    private static void ConvolveVerticalReplicate(
        double[] src,
        double[] dst,
        int width,
        int height,
        double[] kernel,
        int radius,
        CancellationToken cancellationToken)
    {
        var maxY = height - 1;
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                double acc = 0.0;
                for (var k = -radius; k <= radius; k++)
                {
                    var sy = Math.Clamp(y + k, 0, maxY);
                    acc += src[(sy * width) + x] * kernel[k + radius];
                }

                dst[rowOffset + x] = acc;
            }
        }
    }
}
