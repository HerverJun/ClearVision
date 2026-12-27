// LaplacianSharpenCore.cs
// 拉普拉斯锐化算子纯托管参数严格解析、二维有符号拉普拉斯卷积核生成与单通道/LuminanceBroadcast 饱和回写核心（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum LaplacianSharpenColorPolicy
{
    SingleChannel = 0,
    LuminanceBroadcast = 1
}

internal readonly record struct LaplacianSharpenParameters(
    int RawKernelSize,
    int EffectiveKernelSize,
    double Scale,
    double SharpenStrength)
{
    public bool IsIdentity => SharpenStrength == 0.0;
}

internal static class LaplacianSharpenCore
{
    public const int DefaultKernelSize = 3;
    public const int MinKernelSize = 1;
    public const int MaxKernelSize = 7;

    public const double DefaultScale = 1.0;
    public const double MinScale = 0.1;
    public const double MaxScale = 10.0;

    public const double DefaultSharpenStrength = 1.0;
    public const double MinSharpenStrength = 0.0;
    public const double MaxSharpenStrength = 5.0;

    // OpenCV BGR2GRAY 标准连续浮点亮度权重：Y = 0.114 * B + 0.587 * G + 0.299 * R
    public const double LuminanceBlueWeight = 0.114;
    public const double LuminanceGreenWeight = 0.587;
    public const double LuminanceRedWeight = 0.299;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string ColorPolicySingleChannel = "SingleChannel";
    public const string ColorPolicyLuminanceBroadcast = "LuminanceBroadcast";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    private static readonly double[] Kernel1Classic4NeighborFlat =
    [
        0.0,  1.0, 0.0,
        1.0, -4.0, 1.0,
        0.0,  1.0, 0.0
    ];

    private static readonly double[] SobelDeriv2Size3 = [1.0, -2.0, 1.0];
    private static readonly double[] SobelSmoothSize3 = [1.0, 2.0, 1.0];

    private static readonly double[] SobelDeriv2Size5 = [1.0, 0.0, -2.0, 0.0, 1.0];
    private static readonly double[] SobelSmoothSize5 = [1.0, 4.0, 6.0, 4.0, 1.0];

    private static readonly double[] SobelDeriv2Size7 = [1.0, 2.0, -1.0, -4.0, -1.0, 2.0, 1.0];
    private static readonly double[] SobelSmoothSize7 = [1.0, 6.0, 15.0, 20.0, 15.0, 6.0, 1.0];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out LaplacianSharpenParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "KernelSize", DefaultKernelSize, out var rawKernelSize) ||
            rawKernelSize < MinKernelSize ||
            rawKernelSize > MaxKernelSize)
        {
            error = $"核大小 KernelSize 必须为 [{MinKernelSize}, {MaxKernelSize}] 范围内的精确整数。";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Scale", DefaultScale, out var scale) ||
            scale < MinScale ||
            scale > MaxScale)
        {
            error = $"缩放因子 Scale 必须为 [{MinScale.ToString("0.0", CultureInfo.InvariantCulture)}, {MaxScale.ToString("0.0", CultureInfo.InvariantCulture)}] 范围内的有限浮点数。";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "SharpenStrength", DefaultSharpenStrength, out var sharpenStrength) ||
            sharpenStrength < MinSharpenStrength ||
            sharpenStrength > MaxSharpenStrength)
        {
            error = $"锐化强度 SharpenStrength 必须为 [{MinSharpenStrength.ToString("0.0", CultureInfo.InvariantCulture)}, {MaxSharpenStrength.ToString("0.0", CultureInfo.InvariantCulture)}] 范围内的有限浮点数。";
            return false;
        }

        if (sharpenStrength == 0.0)
        {
            sharpenStrength = 0.0;
        }

        var effectiveKernelSize = NormalizeKernelSize(rawKernelSize);
        parameters = new LaplacianSharpenParameters(
            rawKernelSize,
            effectiveKernelSize,
            scale,
            sharpenStrength);
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 在 [1, 7] 合法核尺寸范围内将偶数（2、4、6）向上规范化为下一奇数（3、5、7）。
    /// </summary>
    public static int NormalizeKernelSize(int rawKernelSize)
    {
        if (rawKernelSize < MinKernelSize || rawKernelSize > MaxKernelSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rawKernelSize),
                $"KernelSize must be in [{MinKernelSize}, {MaxKernelSize}], but received {rawKernelSize}.");
        }

        return (rawKernelSize & 1) == 0 ? rawKernelSize + 1 : rawKernelSize;
    }

    public static LaplacianSharpenColorPolicy ResolveColorPolicy(int channels) =>
        channels switch
        {
            1 => LaplacianSharpenColorPolicy.SingleChannel,
            3 => LaplacianSharpenColorPolicy.LuminanceBroadcast,
            _ => throw new ArgumentOutOfRangeException(
                nameof(channels),
                $"LaplacianSharpen only supports 1 or 3 channels, but received {channels}.")
        };

    public static string ResolveColorPolicyName(int channels) =>
        ResolveColorPolicy(channels) == LaplacianSharpenColorPolicy.LuminanceBroadcast
            ? ColorPolicyLuminanceBroadcast
            : ColorPolicySingleChannel;

    public static bool IsSupportedImageLayout(
        string depthName,
        int channels,
        out string failureCode,
        out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: Supported image depths are CV_8U, CV_16U and CV_32F, but received '{depthName}'.";
            return false;
        }

        if (channels is not (1 or 3))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: Only 1-channel and 3-channel images are supported, but received {channels} channels.";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 返回与 OpenCV getDerivKernels(dx=2, dy=0, ksize) 严格一致的一维二阶导卷积核（ksize = 3, 5, 7）。
    /// </summary>
    public static double[] GetSobelSecondDerivativeKernel1D(int effectiveKernelSize) =>
        effectiveKernelSize switch
        {
            3 => (double[])SobelDeriv2Size3.Clone(),
            5 => (double[])SobelDeriv2Size5.Clone(),
            7 => (double[])SobelDeriv2Size7.Clone(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(effectiveKernelSize),
                $"Sobel 1D second-derivative kernel requires effectiveKernelSize in {{3, 5, 7}}, got {effectiveKernelSize}.")
        };

    /// <summary>
    /// 返回与 OpenCV getDerivKernels(dx=2, dy=0, ksize) 严格一致的一维二项式平滑核（ksize = 3, 5, 7）。
    /// </summary>
    public static double[] GetSobelSmoothingKernel1D(int effectiveKernelSize) =>
        effectiveKernelSize switch
        {
            3 => (double[])SobelSmoothSize3.Clone(),
            5 => (double[])SobelSmoothSize5.Clone(),
            7 => (double[])SobelSmoothSize7.Clone(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(effectiveKernelSize),
                $"Sobel 1D smoothing kernel requires effectiveKernelSize in {{3, 5, 7}}, got {effectiveKernelSize}.")
        };

    /// <summary>
    /// 生成与 OpenCV Cv2.Laplacian 完全一致的二维有符号拉普拉斯卷积核：
    /// - ksize = 1：经典 3×3 四邻域各向同性二阶导核 [[0,1,0],[1,-4,1],[0,1,0]] × scale；
    /// - ksize = 3, 5, 7：Sobel 二阶导张量积核 scale × (S_y ⊗ D_x^(2) + D_y^(2) ⊗ S_x)。
    /// </summary>
    public static double[,] CreateLaplacianKernel2D(int effectiveKernelSize, double scale = 1.0)
    {
        ValidateEffectiveKernelSizeOrThrow(effectiveKernelSize);
        if (!double.IsFinite(scale))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be a finite number.");
        }

        if (effectiveKernelSize == 1)
        {
            var k1 = new double[3, 3];
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var v = Kernel1Classic4NeighborFlat[(r * 3) + c] * scale;
                    k1[r, c] = v == 0.0 ? 0.0 : v;
                }
            }

            return k1;
        }

        var (d2, smooth) = GetInternalSobelPair(effectiveKernelSize);
        var dim = effectiveKernelSize;
        var kernel = new double[dim, dim];
        for (var r = 0; r < dim; r++)
        {
            for (var c = 0; c < dim; c++)
            {
                var raw = (smooth[r] * d2[c]) + (d2[r] * smooth[c]);
                var scaled = raw * scale;
                kernel[r, c] = scaled == 0.0 ? 0.0 : scaled;
            }
        }

        return kernel;
    }

    /// <summary>
    /// 与 OpenCV BorderTypes.Default (BORDER_REFLECT_101) 严格对齐的边界反射索引映射。
    /// </summary>
    public static int Reflect101Index(int index, int length)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Dimension length must be positive.");
        }

        if (length == 1)
        {
            return 0;
        }

        var period = 2 * (length - 1);
        var mod = index % period;
        if (mod < 0)
        {
            mod += period;
        }

        return mod >= length ? period - mod : mod;
    }

    public static double ComputeLuminanceBgr(double blue, double green, double red) =>
        (LuminanceBlueWeight * blue) + (LuminanceGreenWeight * green) + (LuminanceRedWeight * red);

    public static byte SaturateToByte(double value)
    {
        if (value <= byte.MinValue)
        {
            return byte.MinValue;
        }

        if (value >= byte.MaxValue)
        {
            return byte.MaxValue;
        }

        return (byte)Math.Round(value, MidpointRounding.ToEven);
    }

    public static ushort SaturateToUInt16(double value)
    {
        if (value <= ushort.MinValue)
        {
            return ushort.MinValue;
        }

        if (value >= ushort.MaxValue)
        {
            return ushort.MaxValue;
        }

        return (ushort)Math.Round(value, MidpointRounding.ToEven);
    }

    /// <summary>
    /// 在连续双精度浮点域按 BORDER_REFLECT_101 计算单通道亮度图的有符号拉普拉斯响应图。
    /// </summary>
    public static double[] ComputeSignedLaplacianMap(
        ReadOnlySpan<double> luminance,
        int width,
        int height,
        int effectiveKernelSize,
        double scale = 1.0)
    {
        ValidateSingleChannelDimensionsOrThrow(luminance.Length, width, height);
        ValidateEffectiveKernelSizeOrThrow(effectiveKernelSize);
        if (!double.IsFinite(scale))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be a finite number.");
        }

        var kernel = CreateFlatKernel(effectiveKernelSize, scale, out var apertureDim);
        var radius = apertureDim / 2;
        var output = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var acc = 0.0;
                for (var ky = -radius; ky <= radius; ky++)
                {
                    var sy = Reflect101Index(y + ky, height);
                    var srcRow = sy * width;
                    var kernelRow = (ky + radius) * apertureDim;
                    for (var kx = -radius; kx <= radius; kx++)
                    {
                        var weight = kernel[kernelRow + kx + radius];
                        if (weight == 0.0)
                        {
                            continue;
                        }

                        var sx = Reflect101Index(x + kx, width);
                        acc += weight * luminance[srcRow + sx];
                    }
                }

                output[rowOffset + x] = acc == 0.0 ? 0.0 : acc;
            }
        }

        return output;
    }

    public static bool TryApplyByte(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        int channels,
        LaplacianSharpenParameters parameters,
        out byte[] output,
        out string error)
    {
        output = [];
        if (!TryValidateRuntimeBufferAndParameters(src.Length, width, height, channels, parameters, out error))
        {
            return false;
        }

        if (parameters.IsIdentity)
        {
            output = src.ToArray();
            return true;
        }

        var pixelCount = width * height;
        var luminance = ExtractContinuousLuminanceFromByte(src, pixelCount, channels);
        var unscaledLap = ComputeSignedLaplacianMap(luminance, width, height, parameters.EffectiveKernelSize, scale: 1.0);
        var factor = parameters.SharpenStrength * parameters.Scale;
        var dst = new byte[src.Length];

        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var sharpened = src[i] - (factor * unscaledLap[i]);
                if (!double.IsFinite(sharpened))
                {
                    error = $"{FailureCodeNonFiniteOutput}: Sharpened value overflowed at pixel index {i}.";
                    return false;
                }

                dst[i] = SaturateToByte(sharpened);
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var delta = factor * unscaledLap[i];
                var baseIdx = i * 3;
                for (var c = 0; c < 3; c++)
                {
                    var sharpened = src[baseIdx + c] - delta;
                    if (!double.IsFinite(sharpened))
                    {
                        error = $"{FailureCodeNonFiniteOutput}: Sharpened value overflowed at pixel index {i}, channel {c}.";
                        return false;
                    }

                    dst[baseIdx + c] = SaturateToByte(sharpened);
                }
            }
        }

        output = dst;
        return true;
    }

    public static bool TryApplyUInt16(
        ReadOnlySpan<ushort> src,
        int width,
        int height,
        int channels,
        LaplacianSharpenParameters parameters,
        out ushort[] output,
        out string error)
    {
        output = [];
        if (!TryValidateRuntimeBufferAndParameters(src.Length, width, height, channels, parameters, out error))
        {
            return false;
        }

        if (parameters.IsIdentity)
        {
            output = src.ToArray();
            return true;
        }

        var pixelCount = width * height;
        var luminance = ExtractContinuousLuminanceFromUInt16(src, pixelCount, channels);
        var unscaledLap = ComputeSignedLaplacianMap(luminance, width, height, parameters.EffectiveKernelSize, scale: 1.0);
        var factor = parameters.SharpenStrength * parameters.Scale;
        var dst = new ushort[src.Length];

        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var sharpened = src[i] - (factor * unscaledLap[i]);
                if (!double.IsFinite(sharpened))
                {
                    error = $"{FailureCodeNonFiniteOutput}: Sharpened value overflowed at pixel index {i}.";
                    return false;
                }

                dst[i] = SaturateToUInt16(sharpened);
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var delta = factor * unscaledLap[i];
                var baseIdx = i * 3;
                for (var c = 0; c < 3; c++)
                {
                    var sharpened = src[baseIdx + c] - delta;
                    if (!double.IsFinite(sharpened))
                    {
                        error = $"{FailureCodeNonFiniteOutput}: Sharpened value overflowed at pixel index {i}, channel {c}.";
                        return false;
                    }

                    dst[baseIdx + c] = SaturateToUInt16(sharpened);
                }
            }
        }

        output = dst;
        return true;
    }

    public static bool TryApplyFloat32(
        ReadOnlySpan<float> src,
        int width,
        int height,
        int channels,
        LaplacianSharpenParameters parameters,
        out float[] output,
        out string error)
    {
        output = [];
        if (!TryValidateRuntimeBufferAndParameters(src.Length, width, height, channels, parameters, out error))
        {
            return false;
        }

        // 前置非有限值门禁：即使 SharpenStrength == 0（恒等路径）也必须拒绝 NaN / ±Infinity 输入
        for (var i = 0; i < src.Length; i++)
        {
            if (!float.IsFinite(src[i]))
            {
                error = $"{FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity at element index {i}.";
                return false;
            }
        }

        if (parameters.IsIdentity)
        {
            output = src.ToArray();
            return true;
        }

        var pixelCount = width * height;
        var luminance = ExtractContinuousLuminanceFromFloat32(src, pixelCount, channels);
        var unscaledLap = ComputeSignedLaplacianMap(luminance, width, height, parameters.EffectiveKernelSize, scale: 1.0);
        var factor = parameters.SharpenStrength * parameters.Scale;
        var dst = new float[src.Length];

        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var sharpened = src[i] - (factor * unscaledLap[i]);
                var outFloat = (float)sharpened;
                if (!double.IsFinite(sharpened) || !float.IsFinite(outFloat))
                {
                    error = $"{FailureCodeNonFiniteOutput}: Sharpened CV_32F output overflowed to NaN or Infinity at pixel index {i}.";
                    return false;
                }

                dst[i] = outFloat;
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var delta = factor * unscaledLap[i];
                var baseIdx = i * 3;
                for (var c = 0; c < 3; c++)
                {
                    var sharpened = src[baseIdx + c] - delta;
                    var outFloat = (float)sharpened;
                    if (!double.IsFinite(sharpened) || !float.IsFinite(outFloat))
                    {
                        error = $"{FailureCodeNonFiniteOutput}: Sharpened CV_32F output overflowed to NaN or Infinity at pixel index {i}, channel {c}.";
                        return false;
                    }

                    dst[baseIdx + c] = outFloat;
                }
            }
        }

        output = dst;
        return true;
    }

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseRawInt(FindRawParameterValue(@operator, paramName), defaultValue, out value);
    }

    public static bool TryParseRawInt(
        object? raw,
        int defaultValue,
        out int value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                value = (int)u32;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                value = (int)u64;
                return true;
            case double d when TryConvertExactIntegralDouble(d, out var di):
                value = di;
                return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi):
                value = fi;
                return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s) && TryParseStrictIntegralString(s, out var si):
                value = si;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi))
                {
                    value = jdi;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseRawDouble(FindRawParameterValue(@operator, paramName), defaultValue, out value);
    }

    public static bool TryParseRawDouble(
        object? raw,
        double defaultValue,
        out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        const NumberStyles styles = NumberStyles.Float;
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
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32:
                value = u32;
                return true;
            case long l:
                value = l;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s when !string.IsNullOrWhiteSpace(s) &&
                               double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                double.TryParse(js.Trim(), styles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static double[] ExtractContinuousLuminanceFromByte(
        ReadOnlySpan<byte> src,
        int pixelCount,
        int channels)
    {
        var luminance = new double[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                luminance[i] = src[i];
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var idx = i * 3;
                luminance[i] = ComputeLuminanceBgr(src[idx], src[idx + 1], src[idx + 2]);
            }
        }

        return luminance;
    }

    private static double[] ExtractContinuousLuminanceFromUInt16(
        ReadOnlySpan<ushort> src,
        int pixelCount,
        int channels)
    {
        var luminance = new double[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                luminance[i] = src[i];
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var idx = i * 3;
                luminance[i] = ComputeLuminanceBgr(src[idx], src[idx + 1], src[idx + 2]);
            }
        }

        return luminance;
    }

    private static double[] ExtractContinuousLuminanceFromFloat32(
        ReadOnlySpan<float> src,
        int pixelCount,
        int channels)
    {
        var luminance = new double[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                luminance[i] = src[i];
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var idx = i * 3;
                luminance[i] = ComputeLuminanceBgr(src[idx], src[idx + 1], src[idx + 2]);
            }
        }

        return luminance;
    }

    private static (double[] Deriv2, double[] Smooth) GetInternalSobelPair(int effectiveKernelSize) =>
        effectiveKernelSize switch
        {
            3 => (SobelDeriv2Size3, SobelSmoothSize3),
            5 => (SobelDeriv2Size5, SobelSmoothSize5),
            7 => (SobelDeriv2Size7, SobelSmoothSize7),
            _ => throw new ArgumentOutOfRangeException(nameof(effectiveKernelSize))
        };

    private static double[] CreateFlatKernel(int effectiveKernelSize, double scale, out int apertureDim)
    {
        if (effectiveKernelSize == 1)
        {
            apertureDim = 3;
            var k1 = new double[9];
            for (var i = 0; i < 9; i++)
            {
                var v = Kernel1Classic4NeighborFlat[i] * scale;
                k1[i] = v == 0.0 ? 0.0 : v;
            }

            return k1;
        }

        apertureDim = effectiveKernelSize;
        var (d2, smooth) = GetInternalSobelPair(effectiveKernelSize);
        var flat = new double[apertureDim * apertureDim];
        for (var r = 0; r < apertureDim; r++)
        {
            var rowOffset = r * apertureDim;
            for (var c = 0; c < apertureDim; c++)
            {
                var v = ((smooth[r] * d2[c]) + (d2[r] * smooth[c])) * scale;
                flat[rowOffset + c] = v == 0.0 ? 0.0 : v;
            }
        }

        return flat;
    }

    private static void ValidateEffectiveKernelSizeOrThrow(int effectiveKernelSize)
    {
        if (effectiveKernelSize is not (1 or 3 or 5 or 7))
        {
            throw new ArgumentOutOfRangeException(
                nameof(effectiveKernelSize),
                $"Effective Laplacian kernel size must be one of {{1, 3, 5, 7}}, got {effectiveKernelSize}.");
        }
    }

    private static void ValidateSingleChannelDimensionsOrThrow(int bufferLength, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                width <= 0 ? nameof(width) : nameof(height),
                "Image width and height must be positive.");
        }

        var expected = (long)width * height;
        if (expected > int.MaxValue || bufferLength != (int)expected)
        {
            throw new ArgumentException(
                $"Luminance buffer length ({bufferLength}) does not match width * height ({width} * {height}).");
        }
    }

    private static bool TryValidateRuntimeBufferAndParameters(
        int bufferLength,
        int width,
        int height,
        int channels,
        LaplacianSharpenParameters parameters,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = "Image width and height must be positive.";
            return false;
        }

        if (channels is not (1 or 3))
        {
            error = $"{FailureCodeChannelsUnsupported}: Only 1-channel and 3-channel images are supported, but received {channels} channels.";
            return false;
        }

        var expected = (long)width * height * channels;
        if (expected > int.MaxValue || bufferLength != (int)expected)
        {
            error = $"Image buffer length ({bufferLength}) does not match width * height * channels ({width} * {height} * {channels}).";
            return false;
        }

        if (parameters.RawKernelSize < MinKernelSize ||
            parameters.RawKernelSize > MaxKernelSize ||
            parameters.EffectiveKernelSize != NormalizeKernelSize(parameters.RawKernelSize))
        {
            error = $"KernelSize parameters are invalid (Raw={parameters.RawKernelSize}, Effective={parameters.EffectiveKernelSize}).";
            return false;
        }

        if (!double.IsFinite(parameters.Scale) ||
            parameters.Scale < MinScale ||
            parameters.Scale > MaxScale)
        {
            error = $"Scale must be a finite number in [{MinScale:0.0}, {MaxScale:0.0}].";
            return false;
        }

        if (!double.IsFinite(parameters.SharpenStrength) ||
            parameters.SharpenStrength < MinSharpenStrength ||
            parameters.SharpenStrength > MaxSharpenStrength)
        {
            error = $"SharpenStrength must be a finite number in [{MinSharpenStrength:0.0}, {MaxSharpenStrength:0.0}].";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            TryConvertExactIntegralDouble(asDouble, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;
}
