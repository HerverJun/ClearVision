// EdgeDetectionCore.cs
// 边缘检测算子纯托管参数解析、条件参数物理隔离、连续浮点高位深 Canny/Sobel/Scharr/Laplacian 内核与精确图像位深契约（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum EdgeDetectionMethod
{
    Canny = 0,
    Sobel = 1,
    Scharr = 2,
    Laplacian = 3,
    OnnxEdge = 4
}

internal enum EdgeDetectionAutoStrategy
{
    MedianIntensity = 0,
    GradientPercentile = 1,
    RecallGuardPercentile = 2,
    OtsuGradient = 3
}

internal readonly record struct EdgeDetectionSettings(
    EdgeDetectionMethod Method,
    string CanonicalMethodName,
    bool EffectiveAutoThreshold,
    EdgeDetectionAutoStrategy EffectiveAutoStrategy,
    string EffectiveAutoStrategyName,
    double EffectiveAutoThresholdSigma,
    double EffectiveThreshold1,
    double EffectiveThreshold2,
    bool EffectiveEnableGaussianBlur,
    int EffectiveGaussianKernelSize,
    int EffectiveApertureSize,
    bool EffectiveL2Gradient,
    string EffectiveEdgeModelPath,
    string EffectiveEdgeModelId,
    string EffectiveModelCatalogPath,
    double EffectiveEdgeBinarizationThreshold);

internal readonly record struct EdgeDetectionIntensityDomainPlan(
    bool IsConstant,
    double DomainMin,
    double DomainMax,
    double ScaleToContinuousByteDomain,
    double OffsetBeforeScale);

internal readonly record struct EdgeDetectionBufferExecutionResult(
    byte[] EdgeMask,
    int Width,
    int Height,
    int EdgePixelCount,
    double EdgePixelRatio,
    double Threshold1Used,
    double Threshold2Used);

internal static class EdgeDetectionCore
{
    public const string DefaultMethodName = "Canny";
    public const double DefaultThreshold1 = 50.0;
    public const double DefaultThreshold2 = 150.0;
    public const double MinAllowedThreshold = 0.0;
    public const double MaxAllowedThreshold = 255.0;

    public const bool DefaultAutoThreshold = false;
    public const string DefaultAutoStrategyName = "MedianIntensity";
    public const double DefaultAutoThresholdSigma = 0.33;
    public const double MaxAllowedAutoThresholdSigma = 1.0;

    public const bool DefaultEnableGaussianBlur = true;
    public const int DefaultGaussianKernelSize = 5;
    public const int MinAllowedGaussianKernelSize = 3;
    public const int MaxAllowedGaussianKernelSize = 15;
    public const double DefaultGaussianBlurSigma = 1.0;

    public const int DefaultApertureSize = 3;
    public const bool DefaultL2Gradient = false;
    public const double DefaultEdgeBinarizationThreshold = 0.5;

    private const double Tan22Deg5 = 0.41421356237309503; // sqrt(2) - 1
    private const double Tan67Deg5 = 2.414213562373095;   // sqrt(2) + 1
    private const double PositiveResponseFloor = 1e-6;
    private const int MaxPercentileSampleCount = 262_144;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out EdgeDetectionSettings settings,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = default;

        if (!TryReadMethodParam(@operator, out var method, out var canonicalMethodName, out error))
        {
            return false;
        }

        // 分支 1：OnnxEdge 模式与传统梯度参数彻底物理隔离（不读取任何梯度/高斯/自动阈值参数）
        if (method == EdgeDetectionMethod.OnnxEdge)
        {
            if (!TryReadStrictOptionalStringParam(@operator, "EdgeModelPath", out var edgeModelPath) ||
                !TryReadStrictOptionalStringParam(@operator, "EdgeModelId", out var edgeModelId) ||
                !TryReadStrictOptionalStringParam(@operator, "ModelCatalogPath", out var modelCatalogPath))
            {
                return Fail("OnnxEdge model source parameters must be valid string values.", out error);
            }

            var hasModelSource =
                !string.IsNullOrWhiteSpace(edgeModelPath) ||
                !string.IsNullOrWhiteSpace(edgeModelId) ||
                !string.IsNullOrWhiteSpace(modelCatalogPath);
            if (!hasModelSource)
            {
                return Fail("OnnxEdge requires EdgeModelPath, EdgeModelId, or ModelCatalogPath.", out error);
            }

            if (!TryReadStrictDoubleParam(@operator, "EdgeBinarizationThreshold", DefaultEdgeBinarizationThreshold, out var edgeThreshold) ||
                edgeThreshold < 0.0 ||
                edgeThreshold > 1.0)
            {
                return Fail("EdgeBinarizationThreshold must be between 0 and 1.", out error);
            }

            settings = new EdgeDetectionSettings(
                Method: EdgeDetectionMethod.OnnxEdge,
                CanonicalMethodName: canonicalMethodName,
                EffectiveAutoThreshold: false,
                EffectiveAutoStrategy: EdgeDetectionAutoStrategy.MedianIntensity,
                EffectiveAutoStrategyName: "OnnxEdge",
                EffectiveAutoThresholdSigma: DefaultAutoThresholdSigma,
                EffectiveThreshold1: DefaultThreshold1,
                EffectiveThreshold2: DefaultThreshold2,
                EffectiveEnableGaussianBlur: false,
                EffectiveGaussianKernelSize: DefaultGaussianKernelSize,
                EffectiveApertureSize: DefaultApertureSize,
                EffectiveL2Gradient: DefaultL2Gradient,
                EffectiveEdgeModelPath: edgeModelPath,
                EffectiveEdgeModelId: edgeModelId,
                EffectiveModelCatalogPath: modelCatalogPath,
                EffectiveEdgeBinarizationThreshold: edgeThreshold);
            error = string.Empty;
            return true;
        }

        // 分支 2：传统梯度/二阶导数方法（Canny / Sobel / Scharr / Laplacian），彻底隔离所有 OnnxEdge 参数
        if (!TryReadStrictBoolParam(@operator, "AutoThreshold", DefaultAutoThreshold, out var autoThreshold))
        {
            return Fail("AutoThreshold must be a valid boolean value (true or false).", out error);
        }

        var effectiveThreshold1 = DefaultThreshold1;
        var effectiveThreshold2 = DefaultThreshold2;
        var effectiveAutoStrategy = EdgeDetectionAutoStrategy.MedianIntensity;
        var effectiveAutoStrategyName = DefaultAutoStrategyName;
        var effectiveAutoSigma = DefaultAutoThresholdSigma;

        if (!autoThreshold)
        {
            // 手动阈值态：彻底隔离 AutoThresholdStrategy 与 AutoThresholdSigma
            if (!TryReadStrictDoubleParam(@operator, "Threshold1", DefaultThreshold1, out var threshold1) ||
                threshold1 < MinAllowedThreshold ||
                threshold1 > MaxAllowedThreshold)
            {
                return Fail("Threshold1 must be between 0 and 255.", out error);
            }

            effectiveThreshold1 = threshold1;

            // Threshold2 仅在 Method == Canny 且 AutoThreshold == false 时生效；Sobel/Scharr/Laplacian 彻底隔离 Threshold2
            if (method == EdgeDetectionMethod.Canny)
            {
                if (!TryReadStrictDoubleParam(@operator, "Threshold2", DefaultThreshold2, out var threshold2) ||
                    threshold2 < MinAllowedThreshold ||
                    threshold2 > MaxAllowedThreshold)
                {
                    return Fail("Threshold2 must be between 0 and 255.", out error);
                }

                effectiveThreshold2 = threshold2;
            }
        }
        else
        {
            // 自动阈值态：彻底隔离 Threshold1 与 Threshold2
            if (!TryReadAutoStrategyParam(@operator, out effectiveAutoStrategy, out effectiveAutoStrategyName, out error))
            {
                return false;
            }

            // AutoThresholdSigma 仅在 AutoThresholdStrategy == MedianIntensity 时生效
            if (effectiveAutoStrategy == EdgeDetectionAutoStrategy.MedianIntensity)
            {
                if (!TryReadStrictDoubleParam(@operator, "AutoThresholdSigma", DefaultAutoThresholdSigma, out var sigma) ||
                    sigma <= 0.0 ||
                    sigma > MaxAllowedAutoThresholdSigma)
                {
                    return Fail("AutoThresholdSigma must be in (0, 1].", out error);
                }

                effectiveAutoSigma = sigma;
            }
        }

        if (!TryReadStrictBoolParam(@operator, "EnableGaussianBlur", DefaultEnableGaussianBlur, out var enableGaussianBlur))
        {
            return Fail("EnableGaussianBlur must be a valid boolean value (true or false).", out error);
        }

        var effectiveGaussianKernelSize = DefaultGaussianKernelSize;
        if (enableGaussianBlur)
        {
            if (!TryReadStrictIntParam(@operator, "GaussianKernelSize", DefaultGaussianKernelSize, out var kernelSize) ||
                kernelSize < MinAllowedGaussianKernelSize ||
                kernelSize > MaxAllowedGaussianKernelSize)
            {
                return Fail(
                    $"GaussianKernelSize must be an integer between {MinAllowedGaussianKernelSize} and {MaxAllowedGaussianKernelSize}.",
                    out error);
            }

            // 兼容既有偶数核参数（如 GaussianKernelSize = 4 -> 5）
            effectiveGaussianKernelSize = (kernelSize % 2 == 0) ? kernelSize + 1 : kernelSize;
        }

        var effectiveApertureSize = DefaultApertureSize;
        if (method is EdgeDetectionMethod.Canny or EdgeDetectionMethod.Sobel or EdgeDetectionMethod.Laplacian)
        {
            if (!TryReadApertureSizeParam(@operator, out effectiveApertureSize))
            {
                return Fail("ApertureSize must be 3, 5, or 7.", out error);
            }
        }

        var effectiveL2Gradient = DefaultL2Gradient;
        if (method is EdgeDetectionMethod.Canny or EdgeDetectionMethod.Sobel or EdgeDetectionMethod.Scharr)
        {
            if (!TryReadStrictBoolParam(@operator, "L2Gradient", DefaultL2Gradient, out effectiveL2Gradient))
            {
                return Fail("L2Gradient must be a valid boolean value (true or false).", out error);
            }
        }

        settings = new EdgeDetectionSettings(
            Method: method,
            CanonicalMethodName: canonicalMethodName,
            EffectiveAutoThreshold: autoThreshold,
            EffectiveAutoStrategy: effectiveAutoStrategy,
            EffectiveAutoStrategyName: effectiveAutoStrategyName,
            EffectiveAutoThresholdSigma: effectiveAutoSigma,
            EffectiveThreshold1: effectiveThreshold1,
            EffectiveThreshold2: effectiveThreshold2,
            EffectiveEnableGaussianBlur: enableGaussianBlur,
            EffectiveGaussianKernelSize: effectiveGaussianKernelSize,
            EffectiveApertureSize: effectiveApertureSize,
            EffectiveL2Gradient: effectiveL2Gradient,
            EffectiveEdgeModelPath: string.Empty,
            EffectiveEdgeModelId: string.Empty,
            EffectiveModelCatalogPath: string.Empty,
            EffectiveEdgeBinarizationThreshold: DefaultEdgeBinarizationThreshold);
        error = string.Empty;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        bool hasNonFiniteFloatValues,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            return Fail(
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count. Expected 1, 3, or 4 channels, got {channels}.",
                out error);
        }

        if (depthName is not ("CV_8U" or "CV_16U" or "CV_32F"))
        {
            return Fail(
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image bit depth '{depthName ?? "Unknown"}'. Supported depths: CV_8U, CV_16U, CV_32F.",
                out error);
        }

        if (depthName == "CV_32F" && hasNonFiniteFloatValues)
        {
            return Fail(
                "IMAGE_NONFINITE_INPUT: Input floating-point image contains non-finite values (NaN or Infinity).",
                out error);
        }

        error = string.Empty;
        return true;
    }

    public static bool TryPlanContinuousIntensityDomain(
        string depthName,
        double minValue,
        double maxValue,
        out EdgeDetectionIntensityDomainPlan plan,
        out string error)
    {
        plan = default;
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
        {
            return Fail(
                "IMAGE_NONFINITE_INPUT: Grayscale image contains non-finite intensity bounds (NaN or Infinity).",
                out error);
        }

        if (maxValue < minValue)
        {
            return Fail("Invalid grayscale intensity bounds (max < min).", out error);
        }

        if (maxValue == minValue)
        {
            plan = new EdgeDetectionIntensityDomainPlan(
                IsConstant: true,
                DomainMin: minValue,
                DomainMax: maxValue,
                ScaleToContinuousByteDomain: 0.0,
                OffsetBeforeScale: 0.0);
            error = string.Empty;
            return true;
        }

        double scale;
        double offset = 0.0;

        if (depthName == "CV_8U")
        {
            scale = 1.0;
        }
        else if (depthName == "CV_16U")
        {
            // 保精度标称满量程连续浮点映射：不截断为 byte，且不做隐式 MinMax 噪声放大
            scale = 255.0 / ushort.MaxValue;
        }
        else if (depthName == "CV_32F")
        {
            if (minValue >= -1e-6 && maxValue <= 1.0 + 1e-6)
            {
                scale = 255.0;
            }
            else if (minValue >= -1e-4 && maxValue <= 255.0 + 1e-3)
            {
                scale = 1.0;
            }
            else if (minValue >= -1e-2 && maxValue <= ushort.MaxValue + 1e-1)
            {
                scale = 255.0 / ushort.MaxValue;
            }
            else
            {
                var span = maxValue - minValue;
                if (!double.IsFinite(span) || span <= 0.0)
                {
                    return Fail(
                        "IMAGE_NONFINITE_INPUT: Floating-point dynamic range span overflowed.",
                        out error);
                }

                offset = minValue;
                scale = 255.0 / span;
                if (!double.IsFinite(scale) || scale <= 0.0)
                {
                    return Fail(
                        "IMAGE_NONFINITE_INPUT: Floating-point scaling factor is non-finite.",
                        out error);
                }
            }
        }
        else
        {
            return Fail($"IMAGE_DEPTH_UNSUPPORTED: Unsupported image bit depth '{depthName}'.", out error);
        }

        plan = new EdgeDetectionIntensityDomainPlan(
            IsConstant: false,
            DomainMin: minValue,
            DomainMax: maxValue,
            ScaleToContinuousByteDomain: scale,
            OffsetBeforeScale: offset);
        error = string.Empty;
        return true;
    }

    public static EdgeDetectionBufferExecutionResult ExecuteClassicalUInt8(
        ReadOnlySpan<byte> grayPixels,
        int width,
        int height,
        in EdgeDetectionSettings settings)
    {
        ValidateBufferDimensions(grayPixels.Length, width, height);
        var pixelCount = width * height;
        byte minVal = byte.MaxValue;
        byte maxVal = byte.MinValue;
        for (var i = 0; i < pixelCount; i++)
        {
            var v = grayPixels[i];
            if (v < minVal) minVal = v;
            if (v > maxVal) maxVal = v;
        }

        if (pixelCount <= 1 || maxVal <= minVal)
        {
            return CreateZeroEdgeResult(width, height, settings);
        }

        var continuous = new double[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            continuous[i] = grayPixels[i];
        }

        return ExecuteClassicalContinuous(continuous, width, height, in settings);
    }

    public static EdgeDetectionBufferExecutionResult ExecuteClassicalUInt16(
        ReadOnlySpan<ushort> grayPixels,
        int width,
        int height,
        in EdgeDetectionSettings settings)
    {
        ValidateBufferDimensions(grayPixels.Length, width, height);
        var pixelCount = width * height;
        ushort minVal = ushort.MaxValue;
        ushort maxVal = ushort.MinValue;
        for (var i = 0; i < pixelCount; i++)
        {
            var v = grayPixels[i];
            if (v < minVal) minVal = v;
            if (v > maxVal) maxVal = v;
        }

        if (pixelCount <= 1 || maxVal <= minVal)
        {
            return CreateZeroEdgeResult(width, height, settings);
        }

        const double scale = 255.0 / ushort.MaxValue;
        var continuous = new double[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            continuous[i] = grayPixels[i] * scale;
        }

        return ExecuteClassicalContinuous(continuous, width, height, in settings);
    }

    public static bool TryExecuteClassicalFloat32(
        ReadOnlySpan<float> grayPixels,
        int width,
        int height,
        in EdgeDetectionSettings settings,
        out EdgeDetectionBufferExecutionResult result,
        out string error)
    {
        ValidateBufferDimensions(grayPixels.Length, width, height);
        result = default;

        var pixelCount = width * height;
        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        for (var i = 0; i < pixelCount; i++)
        {
            var v = grayPixels[i];
            if (!float.IsFinite(v))
            {
                return Fail(
                    "IMAGE_NONFINITE_INPUT: Floating-point image contains non-finite values (NaN or Infinity).",
                    out error);
            }

            if (v < minVal) minVal = v;
            if (v > maxVal) maxVal = v;
        }

        if (!TryPlanContinuousIntensityDomain("CV_32F", minVal, maxVal, out var plan, out error))
        {
            return false;
        }

        if (pixelCount <= 1 || plan.IsConstant)
        {
            result = CreateZeroEdgeResult(width, height, settings);
            error = string.Empty;
            return true;
        }

        var continuous = new double[pixelCount];
        var offset = plan.OffsetBeforeScale;
        var scale = plan.ScaleToContinuousByteDomain;
        if (offset == 0.0)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                continuous[i] = grayPixels[i] * scale;
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                continuous[i] = (grayPixels[i] - offset) * scale;
            }
        }

        result = ExecuteClassicalContinuous(continuous, width, height, in settings);
        error = string.Empty;
        return true;
    }

    public static EdgeDetectionBufferExecutionResult ExecuteClassicalContinuous(
        ReadOnlySpan<double> continuousByteDomainGray,
        int width,
        int height,
        in EdgeDetectionSettings settings)
    {
        ValidateBufferDimensions(continuousByteDomainGray.Length, width, height);
        var pixelCount = width * height;
        if (pixelCount <= 1 || width < 2 && height < 2)
        {
            return CreateZeroEdgeResult(width, height, settings);
        }

        double[] working;
        if (settings.EffectiveEnableGaussianBlur)
        {
            working = ApplySeparableGaussianBlur(
                continuousByteDomainGray,
                width,
                height,
                settings.EffectiveGaussianKernelSize,
                DefaultGaussianBlurSigma);
        }
        else
        {
            working = continuousByteDomainGray.ToArray();
        }

        return settings.Method switch
        {
            EdgeDetectionMethod.Canny => ExecuteCannyContinuous(working, width, height, in settings),
            EdgeDetectionMethod.Sobel => ExecuteFirstOrderMagnitudeEdge(working, width, height, useScharr: false, in settings),
            EdgeDetectionMethod.Scharr => ExecuteFirstOrderMagnitudeEdge(working, width, height, useScharr: true, in settings),
            EdgeDetectionMethod.Laplacian => ExecuteLaplacianZeroCrossing(working, width, height, in settings),
            _ => throw new InvalidOperationException($"Unsupported classical edge detection method: {settings.Method}.")
        };
    }

    internal static double[] ApplySeparableGaussianBlur(
        ReadOnlySpan<double> src,
        int width,
        int height,
        int kernelSize,
        double sigma)
    {
        var effectiveKernel = kernelSize <= 1 ? 3 : (kernelSize % 2 == 0 ? kernelSize + 1 : kernelSize);
        var radius = effectiveKernel / 2;
        var weights = BuildGaussianKernel1D(effectiveKernel, sigma);

        var temp = new double[width * height];
        var dst = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (var k = -radius; k <= radius; k++)
                {
                    var sx = Reflect101(x + k, width);
                    sum += src[rowOffset + sx] * weights[k + radius];
                }

                temp[rowOffset + x] = sum;
            }
        }

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (var k = -radius; k <= radius; k++)
                {
                    var sy = Reflect101(y + k, height);
                    sum += temp[(sy * width) + x] * weights[k + radius];
                }

                dst[rowOffset + x] = sum;
            }
        }

        return dst;
    }

    private static EdgeDetectionBufferExecutionResult ExecuteCannyContinuous(
        double[] smoothed,
        int width,
        int height,
        in EdgeDetectionSettings settings)
    {
        ComputeFirstOrderGradients(
            smoothed,
            width,
            height,
            useScharr: false,
            apertureSize: settings.EffectiveApertureSize,
            l2Gradient: settings.EffectiveL2Gradient,
            out var gx,
            out var gy,
            out var magnitude);

        double lowThreshold;
        double highThreshold;
        if (settings.EffectiveAutoThreshold)
        {
            (lowThreshold, highThreshold) = EstimateAutoDualThresholds(
                smoothed,
                magnitude,
                settings.EffectiveAutoStrategy,
                settings.EffectiveAutoThresholdSigma);
        }
        else
        {
            lowThreshold = settings.EffectiveThreshold1;
            highThreshold = settings.EffectiveThreshold2;
        }

        var orderedLow = Math.Min(lowThreshold, highThreshold);
        var orderedHigh = Math.Max(lowThreshold, highThreshold);

        var pixelCount = width * height;
        var state = new byte[pixelCount]; // 0 = suppressed, 1 = weak edge, 2 = strong edge
        var stack = new int[pixelCount];
        var stackTop = 0;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var mag = magnitude[idx];
                if (mag <= PositiveResponseFloor || mag < orderedLow)
                {
                    continue;
                }

                var dx = gx[idx];
                var dy = gy[idx];
                var ax = Math.Abs(dx);
                var ay = Math.Abs(dy);

                double prevMag;
                double nextMag;
                bool isLocalMax;

                if (ay <= ax * Tan22Deg5)
                {
                    // 0° 水平梯度方向：左严格大于，右大于等于（消除平坦偶数阶跃双像素粗边）
                    prevMag = x > 0 ? magnitude[idx - 1] : 0.0;
                    nextMag = x + 1 < width ? magnitude[idx + 1] : 0.0;
                    isLocalMax = mag > prevMag && mag >= nextMag;
                }
                else if (ay >= ax * Tan67Deg5)
                {
                    // 90° 垂直梯度方向：上严格大于，下大于等于
                    prevMag = y > 0 ? magnitude[idx - width] : 0.0;
                    nextMag = y + 1 < height ? magnitude[idx + width] : 0.0;
                    isLocalMax = mag > prevMag && mag >= nextMag;
                }
                else if ((dx > 0.0 && dy > 0.0) || (dx < 0.0 && dy < 0.0))
                {
                    // 45° 主对角梯度方向：与 0°/90° 一致采用非对称 NMS，避免平顶斜边断裂
                    prevMag = (x > 0 && y > 0) ? magnitude[idx - width - 1] : 0.0;
                    nextMag = (x + 1 < width && y + 1 < height) ? magnitude[idx + width + 1] : 0.0;
                    isLocalMax = mag > prevMag && mag >= nextMag;
                }
                else
                {
                    // 135° 副对角梯度方向：与 0°/90° 一致采用非对称 NMS，避免平顶斜边断裂
                    prevMag = (x + 1 < width && y > 0) ? magnitude[idx - width + 1] : 0.0;
                    nextMag = (x > 0 && y + 1 < height) ? magnitude[idx + width - 1] : 0.0;
                    isLocalMax = mag > prevMag && mag >= nextMag;
                }

                if (!isLocalMax)
                {
                    continue;
                }

                if (mag >= orderedHigh && mag > PositiveResponseFloor)
                {
                    state[idx] = 2;
                    stack[stackTop++] = idx;
                }
                else if (mag >= orderedLow && mag > PositiveResponseFloor)
                {
                    state[idx] = 1;
                }
            }
        }

        // 8 邻域非递归双阈值滞后连通追踪
        while (stackTop > 0)
        {
            var current = stack[--stackTop];
            var cy = current / width;
            var cx = current - (cy * width);

            var nyStart = Math.Max(0, cy - 1);
            var nyEnd = Math.Min(height - 1, cy + 1);
            var nxStart = Math.Max(0, cx - 1);
            var nxEnd = Math.Min(width - 1, cx + 1);

            for (var ny = nyStart; ny <= nyEnd; ny++)
            {
                var nRow = ny * width;
                for (var nx = nxStart; nx <= nxEnd; nx++)
                {
                    var nIdx = nRow + nx;
                    if (state[nIdx] == 1)
                    {
                        state[nIdx] = 2;
                        stack[stackTop++] = nIdx;
                    }
                }
            }
        }

        var mask = new byte[pixelCount];
        var edgeCount = 0;
        for (var i = 0; i < pixelCount; i++)
        {
            if (state[i] == 2)
            {
                mask[i] = byte.MaxValue;
                edgeCount++;
            }
        }

        return new EdgeDetectionBufferExecutionResult(
            EdgeMask: mask,
            Width: width,
            Height: height,
            EdgePixelCount: edgeCount,
            EdgePixelRatio: (double)edgeCount / pixelCount,
            Threshold1Used: lowThreshold,
            Threshold2Used: highThreshold);
    }

    private static EdgeDetectionBufferExecutionResult ExecuteFirstOrderMagnitudeEdge(
        double[] smoothed,
        int width,
        int height,
        bool useScharr,
        in EdgeDetectionSettings settings)
    {
        ComputeFirstOrderGradients(
            smoothed,
            width,
            height,
            useScharr: useScharr,
            apertureSize: useScharr ? 3 : settings.EffectiveApertureSize,
            l2Gradient: settings.EffectiveL2Gradient,
            out _,
            out _,
            out var magnitude);

        double threshold1Used;
        double threshold2Used;
        double activeThreshold;
        if (settings.EffectiveAutoThreshold)
        {
            var (low, high) = EstimateAutoDualThresholds(
                smoothed,
                magnitude,
                settings.EffectiveAutoStrategy,
                settings.EffectiveAutoThresholdSigma);
            threshold1Used = low;
            threshold2Used = high;
            activeThreshold = high;
        }
        else
        {
            activeThreshold = settings.EffectiveThreshold1;
            threshold1Used = activeThreshold;
            threshold2Used = 0.0;
        }

        var pixelCount = width * height;
        var mask = new byte[pixelCount];
        var edgeCount = 0;
        for (var i = 0; i < pixelCount; i++)
        {
            var mag = magnitude[i];
            if (mag > PositiveResponseFloor && mag >= activeThreshold)
            {
                mask[i] = byte.MaxValue;
                edgeCount++;
            }
        }

        return new EdgeDetectionBufferExecutionResult(
            EdgeMask: mask,
            Width: width,
            Height: height,
            EdgePixelCount: edgeCount,
            EdgePixelRatio: (double)edgeCount / pixelCount,
            Threshold1Used: threshold1Used,
            Threshold2Used: threshold2Used);
    }

    private static EdgeDetectionBufferExecutionResult ExecuteLaplacianZeroCrossing(
        double[] smoothed,
        int width,
        int height,
        in EdgeDetectionSettings settings)
    {
        var laplacian = ComputeNormalizedLaplacian(smoothed, width, height, settings.EffectiveApertureSize);
        var pixelCount = width * height;
        var jumpStrength = new double[pixelCount];

        // 计算每个像素处的异号零交叉最大局部跳变幅值（且仅在更靠近零点侧或正破平局侧激活，保证单像素宽边缘）
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var center = laplacian[idx];
                var absCenter = Math.Abs(center);
                var bestJump = 0.0;

                if (absCenter <= PositiveResponseFloor)
                {
                    // 像素自身恰好位于零点：考察水平或垂直对称跨零异号对
                    if (x > 0 && x + 1 < width)
                    {
                        var left = laplacian[idx - 1];
                        var right = laplacian[idx + 1];
                        if ((left > PositiveResponseFloor && right < -PositiveResponseFloor) ||
                            (left < -PositiveResponseFloor && right > PositiveResponseFloor))
                        {
                            bestJump = Math.Max(bestJump, Math.Abs(left - right));
                        }
                    }

                    if (y > 0 && y + 1 < height)
                    {
                        var up = laplacian[idx - width];
                        var down = laplacian[idx + width];
                        if ((up > PositiveResponseFloor && down < -PositiveResponseFloor) ||
                            (up < -PositiveResponseFloor && down > PositiveResponseFloor))
                        {
                            bestJump = Math.Max(bestJump, Math.Abs(up - down));
                        }
                    }
                }
                else
                {
                    if (x + 1 < width)
                    {
                        EvaluateZeroCrossingNeighbor(center, absCenter, laplacian[idx + 1], ref bestJump);
                    }

                    if (x > 0)
                    {
                        EvaluateZeroCrossingNeighbor(center, absCenter, laplacian[idx - 1], ref bestJump);
                    }

                    if (y + 1 < height)
                    {
                        EvaluateZeroCrossingNeighbor(center, absCenter, laplacian[idx + width], ref bestJump);
                    }

                    if (y > 0)
                    {
                        EvaluateZeroCrossingNeighbor(center, absCenter, laplacian[idx - width], ref bestJump);
                    }
                }

                jumpStrength[idx] = bestJump;
            }
        }

        double threshold1Used;
        double threshold2Used;
        double activeThreshold;
        if (settings.EffectiveAutoThreshold)
        {
            var (low, high) = EstimateAutoDualThresholds(
                smoothed,
                jumpStrength,
                settings.EffectiveAutoStrategy,
                settings.EffectiveAutoThresholdSigma);
            threshold1Used = low;
            threshold2Used = high;
            activeThreshold = high;
        }
        else
        {
            activeThreshold = settings.EffectiveThreshold1;
            threshold1Used = activeThreshold;
            threshold2Used = 0.0;
        }

        var mask = new byte[pixelCount];
        var edgeCount = 0;
        for (var i = 0; i < pixelCount; i++)
        {
            var jump = jumpStrength[i];
            if (jump > PositiveResponseFloor && jump >= activeThreshold)
            {
                mask[i] = byte.MaxValue;
                edgeCount++;
            }
        }

        return new EdgeDetectionBufferExecutionResult(
            EdgeMask: mask,
            Width: width,
            Height: height,
            EdgePixelCount: edgeCount,
            EdgePixelRatio: (double)edgeCount / pixelCount,
            Threshold1Used: threshold1Used,
            Threshold2Used: threshold2Used);
    }

    private static void EvaluateZeroCrossingNeighbor(
        double center,
        double absCenter,
        double neighbor,
        ref double bestJump)
    {
        if (Math.Abs(neighbor) <= PositiveResponseFloor)
        {
            return;
        }

        if ((center > 0.0 && neighbor < 0.0) || (center < 0.0 && neighbor > 0.0))
        {
            var absNeighbor = Math.Abs(neighbor);
            var tieTol = 1e-9 * Math.Max(1.0, Math.Max(absCenter, absNeighbor));
            var isCloserOrPositiveTie = Math.Abs(absCenter - absNeighbor) <= tieTol
                ? center > 0.0
                : absCenter < absNeighbor;
            if (isCloserOrPositiveTie)
            {
                var jump = Math.Abs(center - neighbor);
                if (jump > bestJump)
                {
                    bestJump = jump;
                }
            }
        }
    }

    private static void ComputeFirstOrderGradients(
        double[] src,
        int width,
        int height,
        bool useScharr,
        int apertureSize,
        bool l2Gradient,
        out double[] gx,
        out double[] gy,
        out double[] magnitude)
    {
        GetFirstOrderSeparableKernels(useScharr, apertureSize, out var smoothKernel, out var derivKernel, out var scaleFactor);
        var gxRaw = ApplySeparable2D(src, width, height, derivKernel, smoothKernel);
        var gyRaw = ApplySeparable2D(src, width, height, smoothKernel, derivKernel);

        var pixelCount = width * height;
        gx = gxRaw;
        gy = gyRaw;
        magnitude = new double[pixelCount];

        for (var i = 0; i < pixelCount; i++)
        {
            var dx = gxRaw[i] * scaleFactor;
            var dy = gyRaw[i] * scaleFactor;
            gx[i] = dx;
            gy[i] = dy;
            magnitude[i] = l2Gradient
                ? Math.Sqrt((dx * dx) + (dy * dy))
                : Math.Abs(dx) + Math.Abs(dy);
        }
    }

    private static double[] ComputeNormalizedLaplacian(
        double[] src,
        int width,
        int height,
        int apertureSize)
    {
        var pixelCount = width * height;
        if (apertureSize <= 3)
        {
            // 各向同性 3x3 拉普拉斯核 [[0.5, 1, 0.5], [1, -6, 1], [0.5, 1, 0.5]]：常数与线性斜坡恒为 0，阶跃零交叉跳变精确为 4*Δ
            var result = new double[pixelCount];
            for (var y = 0; y < height; y++)
            {
                var ym1 = Reflect101(y - 1, height) * width;
                var y0 = y * width;
                var yp1 = Reflect101(y + 1, height) * width;

                for (var x = 0; x < width; x++)
                {
                    var xm1 = Reflect101(x - 1, width);
                    var xp1 = Reflect101(x + 1, width);

                    var corners = src[ym1 + xm1] + src[ym1 + xp1] + src[yp1 + xm1] + src[yp1 + xp1];
                    var axial = src[ym1 + x] + src[y0 + xm1] + src[y0 + xp1] + src[yp1 + x];
                    result[y0 + x] = (0.5 * corners) + axial - (6.0 * src[y0 + x]);
                }
            }

            return result;
        }

        double[] smoothKernel;
        double[] secondDerivKernel;
        if (apertureSize == 5)
        {
            smoothKernel = [1.0 / 16.0, 4.0 / 16.0, 6.0 / 16.0, 4.0 / 16.0, 1.0 / 16.0];
            secondDerivKernel = [2.0, 0.0, -4.0, 0.0, 2.0];
        }
        else
        {
            smoothKernel = [1.0 / 64.0, 6.0 / 64.0, 15.0 / 64.0, 20.0 / 64.0, 15.0 / 64.0, 6.0 / 64.0, 1.0 / 64.0];
            secondDerivKernel = [1.0, 2.0, -1.0, -4.0, -1.0, 2.0, 1.0];
        }

        var dxx = ApplySeparable2D(src, width, height, secondDerivKernel, smoothKernel);
        var dyy = ApplySeparable2D(src, width, height, smoothKernel, secondDerivKernel);
        for (var i = 0; i < pixelCount; i++)
        {
            dxx[i] += dyy[i];
        }

        return dxx;
    }

    private static void GetFirstOrderSeparableKernels(
        bool useScharr,
        int apertureSize,
        out double[] smoothKernel,
        out double[] derivKernel,
        out double scaleFactor)
    {
        if (useScharr)
        {
            // Scharr 3x3 旋转对称核（除以 4 对齐到标准 3x3 Sobel 阶跃响应 4*Δ 量纲）
            smoothKernel = [3.0, 10.0, 3.0];
            derivKernel = [-1.0, 0.0, 1.0];
            scaleFactor = 0.25;
            return;
        }

        switch (apertureSize)
        {
            case 5:
                smoothKernel = [1.0, 4.0, 6.0, 4.0, 1.0];
                derivKernel = [-1.0, -2.0, 0.0, 2.0, 1.0];
                scaleFactor = 1.0 / 12.0;
                break;
            case 7:
                smoothKernel = [1.0, 6.0, 15.0, 20.0, 15.0, 6.0, 1.0];
                derivKernel = [-1.0, -4.0, -5.0, 0.0, 5.0, 4.0, 1.0];
                scaleFactor = 1.0 / 160.0;
                break;
            default:
                smoothKernel = [1.0, 2.0, 1.0];
                derivKernel = [-1.0, 0.0, 1.0];
                scaleFactor = 1.0;
                break;
        }
    }

    private static double[] ApplySeparable2D(
        ReadOnlySpan<double> src,
        int width,
        int height,
        double[] kernelX,
        double[] kernelY)
    {
        var rx = kernelX.Length / 2;
        var ry = kernelY.Length / 2;
        var temp = new double[width * height];
        var dst = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (var k = -rx; k <= rx; k++)
                {
                    var sx = Reflect101(x + k, width);
                    sum += src[rowOffset + sx] * kernelX[k + rx];
                }

                temp[rowOffset + x] = sum;
            }
        }

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (var k = -ry; k <= ry; k++)
                {
                    var sy = Reflect101(y + k, height);
                    sum += temp[(sy * width) + x] * kernelY[k + ry];
                }

                dst[rowOffset + x] = sum;
            }
        }

        return dst;
    }

    internal static (double Low, double High) EstimateAutoDualThresholds(
        ReadOnlySpan<double> smoothedIntensity,
        ReadOnlySpan<double> responseMagnitude,
        EdgeDetectionAutoStrategy strategy,
        double sigma)
    {
        return strategy switch
        {
            EdgeDetectionAutoStrategy.GradientPercentile =>
                EstimatePercentileDualThresholds(smoothedIntensity, responseMagnitude, 0.70, 0.90),
            EdgeDetectionAutoStrategy.RecallGuardPercentile =>
                EstimatePercentileDualThresholds(smoothedIntensity, responseMagnitude, 0.50, 0.82),
            EdgeDetectionAutoStrategy.OtsuGradient =>
                EstimateOtsuDualThresholds(smoothedIntensity, responseMagnitude),
            _ => EstimateMedianIntensityDualThresholds(smoothedIntensity, responseMagnitude, sigma)
        };
    }

    private static (double Low, double High) EstimateMedianIntensityDualThresholds(
        ReadOnlySpan<double> smoothedIntensity,
        ReadOnlySpan<double> responseMagnitude,
        double sigma)
    {
        var median = EstimateSamplePercentile(smoothedIntensity, 0.50, positiveOnly: false);
        var maxMag = FindMaxFinite(responseMagnitude);

        // 当图像存在微弱亚 8-bit LSB 台阶（最大梯度远小于中值比例阈值）时，自适应锚定到有效正梯度域防漏检
        var low = Math.Clamp((1.0 - sigma) * median, 0.0, 255.0);
        var high = Math.Clamp((1.0 + sigma) * median, 0.0, 255.0);
        if (maxMag > PositiveResponseFloor && maxMag < low)
        {
            return EstimatePercentileDualThresholds(smoothedIntensity, responseMagnitude, 0.65, 0.88);
        }

        if (high <= low)
        {
            high = Math.Min(255.0, low + Math.Max(1e-4, low * 0.5 + 1e-4));
        }

        return (low, high);
    }

    private static (double Low, double High) EstimatePercentileDualThresholds(
        ReadOnlySpan<double> smoothedIntensity,
        ReadOnlySpan<double> responseMagnitude,
        double lowPercentile,
        double highPercentile)
    {
        var maxMag = FindMaxFinite(responseMagnitude);
        var low = EstimateSamplePercentile(responseMagnitude, lowPercentile, positiveOnly: true);
        var high = EstimateSamplePercentile(responseMagnitude, highPercentile, positiveOnly: true);
        if (high <= PositiveResponseFloor || maxMag <= PositiveResponseFloor)
        {
            var fallbackMedian = EstimateSamplePercentile(smoothedIntensity, 0.50, positiveOnly: false);
            var fbLow = Math.Clamp(fallbackMedian * 0.67, 0.0, 255.0);
            var fbHigh = Math.Clamp(Math.Max(fallbackMedian * 1.33, fbLow + 1.0), 1.0, 255.0);
            return (fbLow, fbHigh);
        }

        var ceiling = maxMag * 0.98;
        if (high > ceiling)
        {
            high = ceiling;
        }

        if (high <= low)
        {
            low = high * 0.5;
        }

        low = Math.Max(PositiveResponseFloor, low);
        if (high <= low)
        {
            high = maxMag;
            low = high * 0.5;
        }

        return (low, high);
    }

    private static (double Low, double High) EstimateOtsuDualThresholds(
        ReadOnlySpan<double> smoothedIntensity,
        ReadOnlySpan<double> responseMagnitude)
    {
        var maxMag = FindMaxFinite(responseMagnitude);
        if (maxMag <= PositiveResponseFloor)
        {
            return EstimatePercentileDualThresholds(smoothedIntensity, responseMagnitude, 0.55, 0.85);
        }

        const int bins = 256;
        Span<int> hist = stackalloc int[bins];
        var scale = (bins - 1) / maxMag;
        var total = 0;

        var stride = Math.Max(1, (int)Math.Sqrt(Math.Max(1.0, responseMagnitude.Length / (double)MaxPercentileSampleCount)));
        for (var i = 0; i < responseMagnitude.Length; i += stride)
        {
            var v = responseMagnitude[i];
            if (double.IsFinite(v) && v >= 0.0)
            {
                var bin = Math.Clamp((int)Math.Round(v * scale), 0, bins - 1);
                hist[bin]++;
                total++;
            }
        }

        if (total <= 0)
        {
            return EstimatePercentileDualThresholds(smoothedIntensity, responseMagnitude, 0.55, 0.85);
        }

        double sumAll = 0.0;
        for (var i = 0; i < bins; i++)
        {
            sumAll += (double)i * hist[i];
        }

        double sumBg = 0.0;
        var weightBg = 0;
        var maxVariance = -1.0;
        var bestBin = 0;

        for (var i = 0; i < bins; i++)
        {
            weightBg += hist[i];
            if (weightBg == 0)
            {
                continue;
            }

            var weightFg = total - weightBg;
            if (weightFg == 0)
            {
                break;
            }

            sumBg += (double)i * hist[i];
            var meanBg = sumBg / weightBg;
            var meanFg = (sumAll - sumBg) / weightFg;
            var diff = meanBg - meanFg;
            var betweenVariance = (double)weightBg * weightFg * diff * diff;
            if (betweenVariance > maxVariance)
            {
                maxVariance = betweenVariance;
                bestBin = i;
            }
        }

        if (bestBin <= 0)
        {
            return EstimatePercentileDualThresholds(smoothedIntensity, responseMagnitude, 0.55, 0.85);
        }

        var otsuContinuous = (bestBin / (double)(bins - 1)) * maxMag;
        var ceiling = maxMag * 0.98;
        var high = Math.Min(ceiling, otsuContinuous * 1.15);
        var low = Math.Max(PositiveResponseFloor, Math.Min(otsuContinuous * 0.50, high * 0.50));
        if (high <= low)
        {
            high = maxMag;
            low = high * 0.50;
        }

        return (low, high);
    }

    private static double EstimateSamplePercentile(
        ReadOnlySpan<double> values,
        double percentile,
        bool positiveOnly)
    {
        if (values.IsEmpty)
        {
            return 0.0;
        }

        var stride = Math.Max(1, (int)Math.Sqrt(Math.Max(1.0, values.Length / (double)MaxPercentileSampleCount)));
        var samples = new List<double>(Math.Min(values.Length, MaxPercentileSampleCount));
        for (var i = 0; i < values.Length; i += stride)
        {
            var v = values[i];
            if (!double.IsFinite(v))
            {
                continue;
            }

            if (!positiveOnly || v > PositiveResponseFloor)
            {
                samples.Add(v);
            }
        }

        if (samples.Count == 0)
        {
            return 0.0;
        }

        samples.Sort();
        var clampedP = Math.Clamp(percentile, 0.0, 1.0);
        var index = (int)Math.Clamp(Math.Round((samples.Count - 1) * clampedP), 0, samples.Count - 1);
        return samples[index];
    }

    private static double FindMaxFinite(ReadOnlySpan<double> values)
    {
        var max = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            if (double.IsFinite(v) && v > max)
            {
                max = v;
            }
        }

        return max;
    }

    private static double[] BuildGaussianKernel1D(int kernelSize, double sigma)
    {
        var radius = kernelSize / 2;
        var effectiveSigma = sigma > 0.0
            ? sigma
            : 0.3 * (((kernelSize - 1) * 0.5) - 1.0) + 0.8;
        var invTwoSigmaSq = 1.0 / (2.0 * effectiveSigma * effectiveSigma);
        var weights = new double[kernelSize];
        double sum = 0.0;

        for (var i = -radius; i <= radius; i++)
        {
            var w = Math.Exp(-(i * i) * invTwoSigmaSq);
            weights[i + radius] = w;
            sum += w;
        }

        for (var i = 0; i < kernelSize; i++)
        {
            weights[i] /= sum;
        }

        return weights;
    }

    private static int Reflect101(int index, int length)
    {
        if (length <= 1)
        {
            return 0;
        }

        while (index < 0 || index >= length)
        {
            if (index < 0)
            {
                index = -index;
            }

            if (index >= length)
            {
                index = (2 * length) - index - 2;
            }
        }

        return index;
    }

    private static void ValidateBufferDimensions(int bufferLength, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image width and height must be positive.");
        }

        var required = (long)width * height;
        if (required > int.MaxValue || bufferLength < required)
        {
            throw new ArgumentException($"Buffer length ({bufferLength}) is smaller than width * height ({required}).");
        }
    }

    private static EdgeDetectionBufferExecutionResult CreateZeroEdgeResult(
        int width,
        int height,
        in EdgeDetectionSettings settings)
    {
        var t1 = settings.EffectiveAutoThreshold ? 0.0 : settings.EffectiveThreshold1;
        var t2 = settings.EffectiveAutoThreshold
            ? (settings.Method == EdgeDetectionMethod.Canny ? 1.0 : 0.0)
            : (settings.Method == EdgeDetectionMethod.Canny ? settings.EffectiveThreshold2 : 0.0);
        return new EdgeDetectionBufferExecutionResult(
            EdgeMask: new byte[width * height],
            Width: width,
            Height: height,
            EdgePixelCount: 0,
            EdgePixelRatio: 0.0,
            Threshold1Used: t1,
            Threshold2Used: t2);
    }

    private static bool TryReadMethodParam(
        Operator @operator,
        out EdgeDetectionMethod method,
        out string canonicalName,
        out string error)
    {
        method = EdgeDetectionMethod.Canny;
        canonicalName = DefaultMethodName;

        var raw = FindRawParameter(@operator, "Method");
        if (raw is null)
        {
            error = string.Empty;
            return true;
        }

        string? text;
        if (raw is string s)
        {
            text = s;
        }
        else if (raw is EdgeDetectionMethod m)
        {
            method = m;
            canonicalName = m.ToString();
            error = string.Empty;
            return true;
        }
        else if (raw is JsonElement je && je.ValueKind == JsonValueKind.String)
        {
            text = je.GetString();
        }
        else
        {
            return Fail("Method must be Canny, Sobel, Scharr, Laplacian, or OnnxEdge.", out error);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail("Method must be Canny, Sobel, Scharr, Laplacian, or OnnxEdge.", out error);
        }

        var trimmed = text.Trim();
        if (trimmed.Equals("Canny", StringComparison.OrdinalIgnoreCase))
        {
            method = EdgeDetectionMethod.Canny;
            canonicalName = "Canny";
        }
        else if (trimmed.Equals("Sobel", StringComparison.OrdinalIgnoreCase))
        {
            method = EdgeDetectionMethod.Sobel;
            canonicalName = "Sobel";
        }
        else if (trimmed.Equals("Scharr", StringComparison.OrdinalIgnoreCase))
        {
            method = EdgeDetectionMethod.Scharr;
            canonicalName = "Scharr";
        }
        else if (trimmed.Equals("Laplacian", StringComparison.OrdinalIgnoreCase))
        {
            method = EdgeDetectionMethod.Laplacian;
            canonicalName = "Laplacian";
        }
        else if (trimmed.Equals("OnnxEdge", StringComparison.OrdinalIgnoreCase))
        {
            method = EdgeDetectionMethod.OnnxEdge;
            canonicalName = "OnnxEdge";
        }
        else
        {
            return Fail("Method must be Canny, Sobel, Scharr, Laplacian, or OnnxEdge.", out error);
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadAutoStrategyParam(
        Operator @operator,
        out EdgeDetectionAutoStrategy strategy,
        out string canonicalName,
        out string error)
    {
        strategy = EdgeDetectionAutoStrategy.MedianIntensity;
        canonicalName = DefaultAutoStrategyName;

        var raw = FindRawParameter(@operator, "AutoThresholdStrategy");
        if (raw is null)
        {
            error = string.Empty;
            return true;
        }

        string? text;
        if (raw is string s)
        {
            text = s;
        }
        else if (raw is EdgeDetectionAutoStrategy st)
        {
            strategy = st;
            canonicalName = st.ToString();
            error = string.Empty;
            return true;
        }
        else if (raw is JsonElement je && je.ValueKind == JsonValueKind.String)
        {
            text = je.GetString();
        }
        else
        {
            return Fail("AutoThresholdStrategy must be MedianIntensity, GradientPercentile, RecallGuardPercentile or OtsuGradient.", out error);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail("AutoThresholdStrategy must be MedianIntensity, GradientPercentile, RecallGuardPercentile or OtsuGradient.", out error);
        }

        var trimmed = text.Trim();
        if (trimmed.Equals("MedianIntensity", StringComparison.OrdinalIgnoreCase))
        {
            strategy = EdgeDetectionAutoStrategy.MedianIntensity;
            canonicalName = "MedianIntensity";
        }
        else if (trimmed.Equals("GradientPercentile", StringComparison.OrdinalIgnoreCase))
        {
            strategy = EdgeDetectionAutoStrategy.GradientPercentile;
            canonicalName = "GradientPercentile";
        }
        else if (trimmed.Equals("RecallGuardPercentile", StringComparison.OrdinalIgnoreCase))
        {
            strategy = EdgeDetectionAutoStrategy.RecallGuardPercentile;
            canonicalName = "RecallGuardPercentile";
        }
        else if (trimmed.Equals("OtsuGradient", StringComparison.OrdinalIgnoreCase))
        {
            strategy = EdgeDetectionAutoStrategy.OtsuGradient;
            canonicalName = "OtsuGradient";
        }
        else
        {
            return Fail("AutoThresholdStrategy must be MedianIntensity, GradientPercentile, RecallGuardPercentile or OtsuGradient.", out error);
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadApertureSizeParam(Operator @operator, out int apertureSize)
    {
        apertureSize = DefaultApertureSize;
        var raw = FindRawParameter(@operator, "ApertureSize");
        if (raw is null)
        {
            return true;
        }

        if (!TryParseStrictIntValue(raw, out var parsed))
        {
            return false;
        }

        if (parsed is not (3 or 5 or 7))
        {
            return false;
        }

        apertureSize = parsed;
        return true;
    }

    private static bool TryReadStrictOptionalStringParam(Operator @operator, string name, out string value)
    {
        value = string.Empty;
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            return true;
        }

        if (raw is string s)
        {
            value = s.Trim();
            return true;
        }

        if (raw is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                value = string.Empty;
                return true;
            }

            if (je.ValueKind == JsonValueKind.String)
            {
                value = (je.GetString() ?? string.Empty).Trim();
                return true;
            }

            return false;
        }

        return false;
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        value = defaultValue;
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            return true;
        }

        return TryParseStrictDoubleValue(raw, out value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        value = defaultValue;
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            return true;
        }

        return TryParseStrictIntValue(raw, out value);
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s when bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.True:
                value = true;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.False:
                value = false;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     bool.TryParse(je.GetString()?.Trim(), out var jsonBool):
                value = jsonBool;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleValue(object raw, out double value)
    {
        value = 0.0;
        switch (raw)
        {
            case bool:
                return false;
            case double d:
                if (!double.IsFinite(d)) return false;
                value = d;
                return true;
            case float f:
                if (!float.IsFinite(f)) return false;
                value = f;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case int i32:
                value = i32;
                return true;
            case uint u32:
                value = u32;
                return true;
            case long i64:
                value = i64;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case string s:
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                       double.IsFinite(parsed) &&
                       AssignOut(parsed, out value);
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                return je.TryGetDouble(out var jd) &&
                       double.IsFinite(jd) &&
                       AssignOut(jd, out value);
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                var js = je.GetString();
                return !string.IsNullOrWhiteSpace(js) &&
                       double.TryParse(js.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsp) &&
                       double.IsFinite(jsp) &&
                       AssignOut(jsp, out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictIntValue(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case bool:
                return false;
            case int i32:
                value = i32;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case long i64 when i64 >= int.MinValue && i64 <= int.MaxValue:
                value = (int)i64;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                value = (int)u32;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                value = (int)u64;
                return true;
            case double d when double.IsFinite(d) && d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue:
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f == MathF.Truncate(f) && f >= int.MinValue && f <= int.MaxValue:
                value = (int)f;
                return true;
            case decimal dec when dec == Math.Truncate(dec) && dec >= int.MinValue && dec <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s:
                return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) &&
                    double.IsFinite(jd) &&
                    jd == Math.Truncate(jd) &&
                    jd >= int.MinValue &&
                    jd <= int.MaxValue)
                {
                    value = (int)jd;
                    return true;
                }

                return false;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                var js = je.GetString();
                return !string.IsNullOrWhiteSpace(js) &&
                       int.TryParse(js.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    private static bool AssignOut(double source, out double target)
    {
        target = source;
        return true;
    }

    private static object? FindRawParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class EdgeDetectionExactImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isNative = depth == "CV_8U" && channels == 1;
                var conversionPolicy = (depth, channels) switch
                {
                    ("CV_8U", 1) => "None; native CV_8UC1 single-channel execution for Canny and floating-point promotion for Sobel/Scharr/Laplacian.",
                    ("CV_8U", _) => "BGR/BGRA -> CV_8UC1 grayscale without depth rescaling; RGB normalization for OnnxEdge.",
                    ("CV_16U", 1) => "CV_16UC1 promoted directly to continuous 0..255 floating-point intensity domain without 8-bit byte truncation.",
                    ("CV_16U", _) => "BGR/BGRA -> CV_16UC1 grayscale promoted to continuous 0..255 floating-point intensity domain without 8-bit byte truncation; 16-bit RGB normalization for OnnxEdge.",
                    ("CV_32F", 1) => "Finite CV_32FC1 evaluated directly in continuous 0..255 floating-point intensity domain without 8-bit byte truncation.",
                    _ => "BGR/BGRA -> finite CV_32FC1 grayscale evaluated directly in continuous 0..255 floating-point intensity domain without 8-bit byte truncation; finite RGB tensor normalization for OnnxEdge."
                };

                var dynamicRangePolicy = depth == "CV_8U"
                    ? "Native 8-bit 0..255 grayscale threshold and gradient domain."
                    : "Continuous 0..255 floating-point intensity and gradient domain preserving full 16U/32F sub-LSB step precision.";

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Single-channel, BGR, or BGRA image admitted for Canny, Sobel, Scharr, Laplacian, and OnnxEdge detection.",
                    ImageContractAdmission.Allowed,
                    isNative
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    conversionPolicy,
                    "Output Image is CV_8UC1 binary edge mask (0 or 255) and Edges is PNG-encoded byte[].",
                    dynamicRangePolicy,
                    depth == "CV_32F"
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported image channel count. Expected 1, 3, or 4 channels.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                if (channels == 2)
                {
                    variants.Add(CreateRejected(
                        depth,
                        2,
                        "Unsupported image channel count. Expected 1, 3, or 4 channels.",
                        "IMAGE_CHANNELS_UNSUPPORTED"));
                }
                else
                {
                    variants.Add(CreateRejected(
                        depth,
                        channels,
                        "Unsupported image bit depth for edge detection. Supported depths: CV_8U, CV_16U, CV_32F.",
                        "IMAGE_DEPTH_UNSUPPORTED"));
                }
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U", "CV_32F"],
            "Verified support for CV_8U, CV_16U, and finite CV_32F grayscale, BGR, and BGRA inputs.",
            "Explicit BGR/BGRA to single-channel grayscale conversion; CV_8U runs natively while CV_16U and finite CV_32F execute in continuous floating-point intensity domain without 8-bit byte quantization.",
            "Output Image is CV_8UC1 binary edge mask (0 or 255) and Edges is PNG-encoded byte[].",
            "Thresholds operate in the 0..255 intensity domain (continuous floating-point precision for CV_16U and CV_32F).",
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
            "No output; rejected before native or managed gradient execution.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
