// AdaptiveThresholdCore.cs
// 自适应阈值分割算子纯托管参数校验、保精度一维可分离局部均值/高斯阈值核心与权威图像位深契约提供器（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum AdaptiveThresholdKernelMethod
{
    Gaussian = 0,
    Mean = 1
}

internal enum AdaptiveThresholdPolarity
{
    Binary = 0,
    BinaryInv = 1
}

internal readonly record struct AdaptiveThresholdParameters(
    double MaxValue,
    AdaptiveThresholdKernelMethod AdaptiveMethod,
    string CanonicalAdaptiveMethod,
    AdaptiveThresholdPolarity ThresholdType,
    string CanonicalThresholdType,
    int BlockSize,
    double C);

internal static class AdaptiveThresholdCore
{
    public const double DefaultMaxValue = 255.0;
    public const double MinMaxValue = 0.0;
    public const double MaxMaxValue = 255.0;

    public const string DefaultAdaptiveMethodName = "Gaussian";
    public const string DefaultThresholdTypeName = "Binary";

    public const int DefaultBlockSize = 11;
    public const int MinBlockSize = 3;
    public const int MaxBlockSize = 255;

    public const double DefaultC = 2.0;
    public const double MinC = -65535.0;
    public const double MaxC = 65535.0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const double DoubleMachineEpsilon = 2.2204460492503131e-16; // IEEE-754 binary64 2^-52

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out AdaptiveThresholdParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!seenNames.Add(param.Name))
            {
                error = $"Duplicate parameter '{param.Name}' with differing casing is not allowed.";
                return false;
            }
        }

        if (!TryReadStrictDoubleParam(@operator, "MaxValue", DefaultMaxValue, out var maxValue) ||
            maxValue < MinMaxValue ||
            maxValue > MaxMaxValue)
        {
            error = $"MaxValue must be a finite number in [{MinMaxValue:0.0}, {MaxMaxValue:0.0}].";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "AdaptiveMethod", DefaultAdaptiveMethodName, out var rawMethod) ||
            !TryParseAdaptiveMethod(rawMethod, out var kernelMethod, out var canonicalMethod))
        {
            error = $"Unsupported AdaptiveMethod '{rawMethod}'. Expected 'Gaussian' or 'Mean'.";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "ThresholdType", DefaultThresholdTypeName, out var rawThresholdType) ||
            !TryParseThresholdType(rawThresholdType, out var polarity, out var canonicalThresholdType))
        {
            error = $"Unsupported ThresholdType '{rawThresholdType}'. Expected 'Binary' or 'BinaryInv'.";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "BlockSize", DefaultBlockSize, out var blockSize) ||
            blockSize < MinBlockSize ||
            blockSize > MaxBlockSize)
        {
            error = $"BlockSize must be an odd integer between {MinBlockSize} and {MaxBlockSize}.";
            return false;
        }

        if ((blockSize & 1) == 0)
        {
            error = $"BlockSize must be an odd integer in [{MinBlockSize}, {MaxBlockSize}], but received even value {blockSize}.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "C", DefaultC, out var c) ||
            c < MinC ||
            c > MaxC)
        {
            error = $"C must be a finite number in [{MinC:0.0}, {MaxC:0.0}].";
            return false;
        }

        parameters = new AdaptiveThresholdParameters(
            maxValue,
            kernelMethod,
            canonicalMethod,
            polarity,
            canonicalThresholdType,
            blockSize,
            c);
        error = string.Empty;
        return true;
    }

    public static bool TryParseAdaptiveMethod(
        string? raw,
        out AdaptiveThresholdKernelMethod method,
        out string canonical)
    {
        method = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("Gaussian", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Gaussian|高斯加权均值", StringComparison.OrdinalIgnoreCase))
        {
            method = AdaptiveThresholdKernelMethod.Gaussian;
            canonical = "Gaussian";
            return true;
        }

        if (trimmed.Equals("Mean", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Mean|局部算术均值", StringComparison.OrdinalIgnoreCase))
        {
            method = AdaptiveThresholdKernelMethod.Mean;
            canonical = "Mean";
            return true;
        }

        return false;
    }

    public static bool TryParseThresholdType(
        string? raw,
        out AdaptiveThresholdPolarity polarity,
        out string canonical)
    {
        polarity = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("Binary", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Binary|正向二值化", StringComparison.OrdinalIgnoreCase))
        {
            polarity = AdaptiveThresholdPolarity.Binary;
            canonical = "Binary";
            return true;
        }

        if (trimmed.Equals("BinaryInv", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("BinaryInv|反向二值化", StringComparison.OrdinalIgnoreCase))
        {
            polarity = AdaptiveThresholdPolarity.BinaryInv;
            canonical = "BinaryInv";
            return true;
        }

        return false;
    }

    public static bool IsSupportedImageLayout(
        string depthName,
        int channels,
        out string failureCode,
        out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: AdaptiveThreshold supports CV_8U, CV_16U, and CV_32F inputs, but received '{depthName}'.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: AdaptiveThreshold supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 与 OpenCV getGaussianKernel 标准公式严格对齐：
    /// sigma = 0.3 * ((blockSize - 1) * 0.5 - 1) + 0.8
    /// </summary>
    public static double ComputeGaussianSigma(int blockSize)
    {
        ValidateOddBlockSizeOrThrow(blockSize);
        return (0.3 * (((blockSize - 1) * 0.5) - 1.0)) + 0.8;
    }

    /// <summary>
    /// 构建一维对称归一化高斯卷积核，权重和精确归一至 1.0。
    /// </summary>
    public static double[] CreateGaussianKernel1D(int blockSize)
    {
        ValidateOddBlockSizeOrThrow(blockSize);

        var sigma = ComputeGaussianSigma(blockSize);
        var radius = blockSize / 2;
        var invTwoSigmaSq = -0.5 / (sigma * sigma);
        var kernel = new double[blockSize];
        var rawSum = 0.0;

        for (var r = 0; r <= radius; r++)
        {
            var offset = radius - r;
            var weight = Math.Exp(offset * offset * invTwoSigmaSq);
            kernel[r] = weight;
            kernel[blockSize - 1 - r] = weight;
            rawSum += (r == radius) ? weight : (2.0 * weight);
        }

        var normalizedSum = 0.0;
        for (var r = 0; r < radius; r++)
        {
            var normalized = kernel[r] / rawSum;
            kernel[r] = normalized;
            kernel[blockSize - 1 - r] = normalized;
            normalizedSum += 2.0 * normalized;
        }

        // 中心抽头吸收双精度除法尾差，保证对称性与严格单位直流增益（sum == 1.0）
        kernel[radius] = Math.Max(0.0, 1.0 - normalizedSum);
        return kernel;
    }

    /// <summary>
    /// 将 8 位基准 MaxValue (0..255) 按源位深标称量程精确还原前景值（与 OperatorImageDepthHelper.ResolveScaledMaxValue 一致）：
    /// CV_8U -> [0, 255]，CV_16U -> [0, 65535]，CV_32F -> [0.0, 1.0]。
    /// </summary>
    public static double ResolveForegroundScalarForDepth(string depthName, double maxValue8Bit)
    {
        var clamped = Math.Clamp(maxValue8Bit, MinMaxValue, MaxMaxValue);
        return depthName switch
        {
            DepthCv8U => Math.Round(clamped),
            DepthCv16U => Math.Round(clamped / 255.0 * ushort.MaxValue),
            DepthCv32F => clamped / 255.0,
            _ => throw new ArgumentOutOfRangeException(nameof(depthName), $"Unsupported depth '{depthName}'.")
        };
    }

    public static byte ResolveForegroundByte(double maxValue8Bit) =>
        (byte)Math.Round(Math.Clamp(maxValue8Bit, MinMaxValue, MaxMaxValue));

    public static ushort ResolveForegroundUInt16(double maxValue8Bit) =>
        (ushort)Math.Round(Math.Clamp(maxValue8Bit, MinMaxValue, MaxMaxValue) / 255.0 * ushort.MaxValue);

    public static float ResolveForegroundFloat32(double maxValue8Bit) =>
        (float)(Math.Clamp(maxValue8Bit, MinMaxValue, MaxMaxValue) / 255.0);

    public static double ComputeComparisonTolerance(int blockSize, double pixelValue, double localMean) =>
        8.0 * blockSize * DoubleMachineEpsilon * Math.Max(Math.Abs(pixelValue), Math.Abs(localMean));

    /// <summary>
    /// 纯托管一维可分离 BORDER_REPLICATE 边界局部盒式均值（Mean）或高斯均值（Gaussian）计算。
    /// </summary>
    public static double[] ComputeLocalMeanMap(
        ReadOnlySpan<double> gray,
        int width,
        int height,
        int blockSize,
        AdaptiveThresholdKernelMethod method)
    {
        ValidateImageDimensionsOrThrow(gray.Length, width, height);
        ValidateOddBlockSizeOrThrow(blockSize);

        var totalPixels = width * height;
        var horizontal = new double[totalPixels];
        var localMean = new double[totalPixels];
        var radius = blockSize / 2;

        if (method == AdaptiveThresholdKernelMethod.Mean)
        {
            var invBlock = 1.0 / blockSize;

            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var acc = 0.0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var sx = ClampReplicateIndex(x + k, width);
                        acc += gray[rowOffset + sx];
                    }

                    horizontal[rowOffset + x] = acc * invBlock;
                }
            }

            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var acc = 0.0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var sy = ClampReplicateIndex(y + k, height);
                        acc += horizontal[(sy * width) + x];
                    }

                    localMean[rowOffset + x] = acc * invBlock;
                }
            }
        }
        else
        {
            var kernel = CreateGaussianKernel1D(blockSize);

            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var acc = 0.0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var sx = ClampReplicateIndex(x + k, width);
                        acc += kernel[k + radius] * gray[rowOffset + sx];
                    }

                    horizontal[rowOffset + x] = acc;
                }
            }

            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var acc = 0.0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var sy = ClampReplicateIndex(y + k, height);
                        acc += kernel[k + radius] * horizontal[(sy * width) + x];
                    }

                    localMean[rowOffset + x] = acc;
                }
            }
        }

        return localMean;
    }

    public static bool TryApplyByte(
        ReadOnlySpan<byte> gray,
        int width,
        int height,
        AdaptiveThresholdParameters parameters,
        out byte[] output,
        out string error)
    {
        output = [];
        if (!TryValidateRuntimeDimensionsAndParameters(gray.Length, width, height, parameters, out error))
        {
            return false;
        }

        var total = width * height;
        var work = new double[total];
        for (var i = 0; i < total; i++)
        {
            work[i] = gray[i];
        }

        var localMean = ComputeLocalMeanMap(work, width, height, parameters.BlockSize, parameters.AdaptiveMethod);
        var fg = ResolveForegroundByte(parameters.MaxValue);
        var dst = new byte[total];

        for (var i = 0; i < total; i++)
        {
            var isForeground = EvaluatePixelPolarity(
                work[i],
                localMean[i],
                parameters.C,
                parameters.BlockSize,
                parameters.ThresholdType);
            dst[i] = isForeground ? fg : (byte)0;
        }

        output = dst;
        error = string.Empty;
        return true;
    }

    public static bool TryApplyUInt16(
        ReadOnlySpan<ushort> gray,
        int width,
        int height,
        AdaptiveThresholdParameters parameters,
        out ushort[] output,
        out string error)
    {
        output = [];
        if (!TryValidateRuntimeDimensionsAndParameters(gray.Length, width, height, parameters, out error))
        {
            return false;
        }

        var total = width * height;
        var work = new double[total];
        for (var i = 0; i < total; i++)
        {
            work[i] = gray[i];
        }

        var localMean = ComputeLocalMeanMap(work, width, height, parameters.BlockSize, parameters.AdaptiveMethod);
        var fg = ResolveForegroundUInt16(parameters.MaxValue);
        var dst = new ushort[total];

        for (var i = 0; i < total; i++)
        {
            var isForeground = EvaluatePixelPolarity(
                work[i],
                localMean[i],
                parameters.C,
                parameters.BlockSize,
                parameters.ThresholdType);
            dst[i] = isForeground ? fg : (ushort)0;
        }

        output = dst;
        error = string.Empty;
        return true;
    }

    public static bool TryApplyFloat32(
        ReadOnlySpan<float> gray,
        int width,
        int height,
        AdaptiveThresholdParameters parameters,
        out float[] output,
        out string error)
    {
        output = [];
        if (!TryValidateRuntimeDimensionsAndParameters(gray.Length, width, height, parameters, out error))
        {
            return false;
        }

        var total = width * height;
        var work = new double[total];
        for (var i = 0; i < total; i++)
        {
            var v = gray[i];
            if (!float.IsFinite(v))
            {
                error = $"{FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity at pixel index {i}.";
                return false;
            }

            work[i] = v;
        }

        var localMean = ComputeLocalMeanMap(work, width, height, parameters.BlockSize, parameters.AdaptiveMethod);
        var fg = ResolveForegroundFloat32(parameters.MaxValue);
        var dst = new float[total];

        for (var i = 0; i < total; i++)
        {
            if (!double.IsFinite(localMean[i]))
            {
                error = $"{FailureCodeNonFiniteOutput}: Local adaptive mean overflowed to a non-finite value at pixel index {i}.";
                return false;
            }

            var isForeground = EvaluatePixelPolarity(
                work[i],
                localMean[i],
                parameters.C,
                parameters.BlockSize,
                parameters.ThresholdType);
            dst[i] = isForeground ? fg : 0.0f;
        }

        output = dst;
        error = string.Empty;
        return true;
    }

    public static bool EvaluatePixelPolarity(
        double pixelValue,
        double localMean,
        double c,
        int blockSize,
        AdaptiveThresholdPolarity polarity)
    {
        var tol = ComputeComparisonTolerance(blockSize, pixelValue, localMean);
        var diff = pixelValue - (localMean - c);
        return polarity == AdaptiveThresholdPolarity.Binary
            ? diff > tol
            : diff <= tol;
    }

    public static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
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
            case long l:
                value = l;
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

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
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
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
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

    public static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s)
        {
            value = s.Trim();
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString()?.Trim() ?? string.Empty;
            return true;
        }

        value = raw.ToString() ?? string.Empty;
        return false;
    }

    private static int ClampReplicateIndex(int index, int length)
    {
        if (index < 0)
        {
            return 0;
        }

        if (index >= length)
        {
            return length - 1;
        }

        return index;
    }

    private static void ValidateOddBlockSizeOrThrow(int blockSize)
    {
        if (blockSize < MinBlockSize || blockSize > MaxBlockSize || (blockSize & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockSize),
                $"BlockSize must be an odd integer in [{MinBlockSize}, {MaxBlockSize}], got {blockSize}.");
        }
    }

    private static void ValidateImageDimensionsOrThrow(int bufferLength, int width, int height)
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
                $"Gray buffer length ({bufferLength}) does not match width * height ({width} * {height}).");
        }
    }

    private static bool TryValidateRuntimeDimensionsAndParameters(
        int bufferLength,
        int width,
        int height,
        AdaptiveThresholdParameters parameters,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = "Image width and height must be positive.";
            return false;
        }

        var expected = (long)width * height;
        if (expected > int.MaxValue || bufferLength != (int)expected)
        {
            error = $"Gray buffer length ({bufferLength}) does not match width * height ({width} * {height}).";
            return false;
        }

        if (!double.IsFinite(parameters.MaxValue) ||
            parameters.MaxValue < MinMaxValue ||
            parameters.MaxValue > MaxMaxValue)
        {
            error = $"MaxValue must be a finite number in [{MinMaxValue:0.0}, {MaxMaxValue:0.0}].";
            return false;
        }

        if (parameters.BlockSize < MinBlockSize ||
            parameters.BlockSize > MaxBlockSize ||
            (parameters.BlockSize & 1) == 0)
        {
            error = $"BlockSize must be an odd integer in [{MinBlockSize}, {MaxBlockSize}].";
            return false;
        }

        if (!double.IsFinite(parameters.C) ||
            parameters.C < MinC ||
            parameters.C > MaxC)
        {
            error = $"C must be a finite number in [{MinC:0.0}, {MaxC:0.0}].";
            return false;
        }

        if (!Enum.IsDefined(parameters.AdaptiveMethod))
        {
            error = $"Unsupported AdaptiveMethod '{parameters.AdaptiveMethod}'.";
            return false;
        }

        if (!Enum.IsDefined(parameters.ThresholdType))
        {
            error = $"Unsupported ThresholdType '{parameters.ThresholdType}'.";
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

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;
}

public sealed class AdaptiveThresholdImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [AdaptiveThresholdCore.DepthCv8U, AdaptiveThresholdCore.DepthCv16U, AdaptiveThresholdCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var isSingleChannel = ch == 1;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs preserve native grayscale precision in double-precision local Mean/Gaussian adaptive thresholding without 8-bit quantization.",
                    ImageContractAdmission.Allowed,
                    isSingleChannel
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isSingleChannel
                        ? "Single-channel grayscale consumed at native depth and evaluated in double-precision local window filtering."
                        : "C3/C4 convert via BGR2GRAY/BGRA2GRAY preserving source bit depth, then evaluate local threshold in double-precision floating point without byte truncation.",
                    "Single-channel binary mask preserving admitted input depth (CV_8UC1, CV_16UC1, or CV_32FC1) with scaled foreground value.",
                    "Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units); C applies directly in native intensity units without per-frame dynamic range stretching.",
                    depth == AdaptiveThresholdCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == AdaptiveThresholdCore.DepthCv32F
                        ? AdaptiveThresholdCore.FailureCodeNonFiniteInput
                        : AdaptiveThresholdCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; AdaptiveThreshold requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                AdaptiveThresholdCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths do not have a verified foreground scaling contract for AdaptiveThreshold.",
                    AdaptiveThresholdCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            AllowedDepths,
            "Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "C3/C4 convert to grayscale at source bit depth via BGR2GRAY/BGRA2GRAY; local Mean/Gaussian threshold evaluation runs in continuous double precision without 8-bit quantization or per-frame dynamic range stretching.",
            "Single-channel binary output preserving source bit depth (CV_8UC1, CV_16UC1, or CV_32FC1) with foreground scaled from 8-bit nominal MaxValue.",
            "Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units) where C subtracts directly in native intensity units.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            AdaptiveThresholdCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before local filtering.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
