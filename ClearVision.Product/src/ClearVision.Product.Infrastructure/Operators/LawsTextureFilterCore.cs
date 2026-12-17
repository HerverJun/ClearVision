// LawsTextureFilterCore.cs
// Laws 5x5 微纹理滤波纯托管核心逻辑与权威图像位深契约提供器

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum LawsBasisCode : byte
{
    L = 0,
    E = 1,
    S = 2,
    W = 3,
    R = 4
}

internal enum LawsBorderMode
{
    Replicate = 1,
    Reflect = 2,
    Reflect101 = 4
}

internal readonly record struct LawsKernelComboSpec(
    string CanonicalCode,
    LawsBasisCode RowBasis,
    LawsBasisCode ColBasis,
    bool IsZeroMean);

internal readonly record struct LawsTextureFilterParameters(
    LawsKernelComboSpec KernelSpec,
    bool SubtractLocalMean,
    int RequestedLocalMeanWindowSize,
    int EffectiveLocalMeanWindowSize,
    int RequestedEnergyWindowSize,
    int EffectiveEnergyWindowSize,
    LawsBorderMode BorderMode,
    BorderTypes OpenCvBorderType)
{
    public string CanonicalKernelCombo => KernelSpec.CanonicalCode;
}

internal readonly record struct ManagedLawsEvaluationResult(
    float[] Filtered,
    float[] Energy,
    double MeanEnergy,
    double MinEnergy,
    double MaxEnergy);

internal static class LawsTextureFilterCore
{
    public const string DefaultKernelCombo = "E5E5";
    public const bool DefaultSubtractLocalMean = true;
    public const int DefaultLocalMeanWindowSize = 15;
    public const int DefaultEnergyWindowSize = 15;
    public const int MinWindowSize = 3;
    public const int MaxWindowSize = 101;
    public const int MaxLowLevelWindowSize = 1023;
    public const int DefaultBorderTypeCode = 1;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const double ScaleCv8U = 1.0 / 255.0;
    public const double ScaleCv16U = 1.0 / ushort.MaxValue;
    public const double ScaleCv32F = 1.0;

    private const double VisualizationSpanEpsilon = 1e-12;

    private static readonly char[] BasisChars = ['L', 'E', 'S', 'W', 'R'];

    public static IReadOnlyList<string> GetAllCanonicalKernelCombos()
    {
        var combos = new string[BasisChars.Length * BasisChars.Length];
        var index = 0;
        foreach (var row in BasisChars)
        {
            foreach (var col in BasisChars)
            {
                combos[index++] = string.Create(4, (row, col), static (span, pair) =>
                {
                    span[0] = pair.row;
                    span[1] = '5';
                    span[2] = pair.col;
                    span[3] = '5';
                });
            }
        }

        return combos;
    }

    public static bool TryParseKernelCombo(
        string? raw,
        out LawsKernelComboSpec spec,
        out string error)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "KernelCombo is required (expected 4-character Laws 5x5 code such as 'E5E5', 'E5L5', or 'R5R5').";
            return false;
        }

        var trimmed = raw.AsSpan().Trim();
        if (trimmed.Length != 4 || trimmed[1] != '5' || trimmed[3] != '5')
        {
            error = $"KernelCombo '{trimmed}' is invalid. Expected a 4-character 5x5 Laws code matching [L|E|S|W|R]5[L|E|S|W|R]5 (e.g. 'E5L5' or 'R5R5').";
            return false;
        }

        if (!TryParseBasisChar(trimmed[0], out var rowBasis, out var rowChar) ||
            !TryParseBasisChar(trimmed[2], out var colBasis, out var colChar))
        {
            error = $"KernelCombo '{trimmed}' contains an unsupported Laws basis vector. Only {{L5, E5, S5, W5, R5}} are supported.";
            return false;
        }

        var canonical = string.Create(4, (rowChar, colChar), static (span, pair) =>
        {
            span[0] = pair.rowChar;
            span[1] = '5';
            span[2] = pair.colChar;
            span[3] = '5';
        });

        var isZeroMean = !(rowBasis == LawsBasisCode.L && colBasis == LawsBasisCode.L);
        spec = new LawsKernelComboSpec(canonical, rowBasis, colBasis, isZeroMean);
        error = string.Empty;
        return true;
    }

    public static float[] GetBasisVector1D(LawsBasisCode basis) =>
        basis switch
        {
            LawsBasisCode.L => [1f, 4f, 6f, 4f, 1f],    // Level (smoothing, DC sum = 16)
            LawsBasisCode.E => [-1f, -2f, 0f, 2f, 1f],  // Edge (first-derivative, DC sum = 0)
            LawsBasisCode.S => [-1f, 0f, 2f, 0f, -1f],  // Spot (second-derivative, DC sum = 0)
            LawsBasisCode.W => [-1f, 2f, 0f, -2f, 1f],  // Wave (third-derivative, DC sum = 0)
            LawsBasisCode.R => [1f, -4f, 6f, -4f, 1f],  // Ripple (fourth-derivative, DC sum = 0)
            _ => throw new ArgumentOutOfRangeException(nameof(basis), $"Unsupported Laws basis code: {basis}.")
        };

    /// <summary>
    /// 构建 5x5 二维外积核 K[y, x] = v_row[y] * v_col[x]。
    /// 约定："E5L5" 表示第一项 E5 为行/垂直方向向量 kY，第二项 L5 为列/水平方向向量 kX。
    /// </summary>
    public static float[,] CreateKernel2D(LawsKernelComboSpec spec)
    {
        var kY = GetBasisVector1D(spec.RowBasis);
        var kX = GetBasisVector1D(spec.ColBasis);
        var kernel = new float[5, 5];
        for (var y = 0; y < 5; y++)
        {
            var rowVal = kY[y];
            for (var x = 0; x < 5; x++)
            {
                kernel[y, x] = rowVal * kX[x];
            }
        }

        return kernel;
    }

    public static int ComputeKernelSum(float[,] kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        if (kernel.GetLength(0) != 5 || kernel.GetLength(1) != 5)
        {
            throw new ArgumentException("Laws 2D kernel must be 5x5.", nameof(kernel));
        }

        var sum = 0;
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                sum += (int)MathF.Round(kernel[y, x]);
            }
        }

        return sum;
    }

    public static int NormalizeOddWindowSize(int windowSize)
    {
        if (windowSize < MinWindowSize)
        {
            throw new ArgumentOutOfRangeException(nameof(windowSize), $"Window size must be >= {MinWindowSize}.");
        }

        return (windowSize % 2 == 0) ? windowSize + 1 : windowSize;
    }

    public static bool TryParseParameters(
        Operator @operator,
        out LawsTextureFilterParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictStringParam(@operator, "KernelCombo", DefaultKernelCombo, out var rawKernelCombo))
        {
            error = "KernelCombo must be a string value matching [L|E|S|W|R]5[L|E|S|W|R]5.";
            return false;
        }

        if (!TryParseKernelCombo(rawKernelCombo, out var kernelSpec, out error))
        {
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "SubtractLocalMean", DefaultSubtractLocalMean, out var subtractLocalMean))
        {
            error = "SubtractLocalMean must be a valid boolean ('true' or 'false').";
            return false;
        }

        var requestedLocalMeanWindow = DefaultLocalMeanWindowSize;
        var effectiveLocalMeanWindow = DefaultLocalMeanWindowSize;
        if (subtractLocalMean)
        {
            if (!TryReadStrictIntParam(@operator, "LocalMeanWindowSize", DefaultLocalMeanWindowSize, out requestedLocalMeanWindow) ||
                requestedLocalMeanWindow < MinWindowSize ||
                requestedLocalMeanWindow > MaxWindowSize)
            {
                error = $"LocalMeanWindowSize must be an integer between {MinWindowSize} and {MaxWindowSize} when SubtractLocalMean is enabled.";
                return false;
            }

            effectiveLocalMeanWindow = NormalizeOddWindowSize(requestedLocalMeanWindow);
        }

        if (!TryReadStrictIntParam(@operator, "EnergyWindowSize", DefaultEnergyWindowSize, out var requestedEnergyWindow) ||
            requestedEnergyWindow < MinWindowSize ||
            requestedEnergyWindow > MaxWindowSize)
        {
            error = $"EnergyWindowSize must be an integer between {MinWindowSize} and {MaxWindowSize}.";
            return false;
        }

        var effectiveEnergyWindow = NormalizeOddWindowSize(requestedEnergyWindow);

        var rawBorder = FindRawParameterValue(@operator, "BorderType");
        if (!TryParseBorderMode(rawBorder, out var borderMode, out var openCvBorderType, out error))
        {
            return false;
        }

        parameters = new LawsTextureFilterParameters(
            kernelSpec,
            subtractLocalMean,
            requestedLocalMeanWindow,
            effectiveLocalMeanWindow,
            requestedEnergyWindow,
            effectiveEnergyWindow,
            borderMode,
            openCvBorderType);
        error = string.Empty;
        return true;
    }

    public static bool TryParseBorderMode(
        object? raw,
        out LawsBorderMode borderMode,
        out BorderTypes openCvBorderType,
        out string error)
    {
        borderMode = LawsBorderMode.Replicate;
        openCvBorderType = BorderTypes.Replicate;

        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            error = string.Empty;
            return true;
        }

        if (raw is LawsBorderMode modeEnum)
        {
            return TryMapBorderCode((int)modeEnum, out borderMode, out openCvBorderType, out error);
        }

        if (raw is BorderTypes cvBorder)
        {
            return TryMapBorderCode((int)cvBorder, out borderMode, out openCvBorderType, out error);
        }

        if (raw is string str)
        {
            return TryParseBorderString(str, out borderMode, out openCvBorderType, out error);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } jeStr && jeStr.GetString() is { } jsonText)
        {
            return TryParseBorderString(jsonText, out borderMode, out openCvBorderType, out error);
        }

        if (TryConvertRawToStrictInt(raw, out var code))
        {
            return TryMapBorderCode(code, out borderMode, out openCvBorderType, out error);
        }

        error = "BorderType must be 1 (Replicate), 2 (Reflect), or 4 (Default/Reflect101).";
        return false;
    }

    public static bool IsSupportedLowLevelBorderType(BorderTypes borderType, out string error)
    {
        var baseType = borderType & ~BorderTypes.Isolated;
        if (baseType == BorderTypes.Constant ||
            baseType == BorderTypes.Replicate ||
            baseType == BorderTypes.Reflect ||
            baseType == BorderTypes.Reflect101)
        {
            error = string.Empty;
            return true;
        }

        error = $"BorderTypes.{borderType} is not supported by Laws 2D convolution and box filtering (BorderTypes.Wrap and BorderTypes.Transparent are unsupported by OpenCV Filter2D/Blur).";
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
            failureCode = "IMAGE_DEPTH_UNSUPPORTED";
            error = $"{failureCode}: LawsTextureFilter supports only CV_8U, CV_16U, and CV_32F input bit depths (received {depthName}).";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            failureCode = "IMAGE_CHANNELS_UNSUPPORTED";
            error = $"{failureCode}: LawsTextureFilter supports only 1, 3, or 4 channels (received {channels} channels).";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 解析不同位深对齐至与既有 CV_8U 零偏差兼容的标称归一化浮点工作域 [0.0, 1.0] 的固定线性比例因子：
    /// CV_8U [0, 255] -> 1/255，CV_16U [0, 65535] -> 1/65535，CV_32F [0.0, 1.0] -> 1.0。
    /// 严禁每帧动态极值拉伸，确保常值图与固定对比度纹理在 8U/16U/32F 下输出一致的能量量纲。
    /// </summary>
    public static bool TryResolveInputNormalizationScale(
        string depthName,
        out double scale,
        out string error)
    {
        switch (depthName)
        {
            case DepthCv8U:
                scale = ScaleCv8U;
                error = string.Empty;
                return true;
            case DepthCv16U:
                scale = ScaleCv16U;
                error = string.Empty;
                return true;
            case DepthCv32F:
                scale = ScaleCv32F;
                error = string.Empty;
                return true;
            default:
                scale = 0.0;
                error = $"Unsupported bit depth '{depthName}'. Expected CV_8U, CV_16U, or CV_32F.";
                return false;
        }
    }

    /// <summary>
    /// 计算能量可视化线性映射参数 (scale, shift)，在常值无纹理图像（maxEnergy == minEnergy == 0）或非有限输入时防除零并稳定输出全零黑图。
    /// </summary>
    public static (double Scale, double Shift) ComputeEnergyVisualizationTransform(double minEnergy, double maxEnergy)
    {
        if (!double.IsFinite(minEnergy) || !double.IsFinite(maxEnergy))
        {
            return (0.0, 0.0);
        }

        var span = maxEnergy - minEnergy;
        if (span <= VisualizationSpanEpsilon)
        {
            return (0.0, 0.0);
        }

        var scale = 255.0 / span;
        var shift = -minEnergy * scale;
        return (scale, shift);
    }

    public static float[] NormalizeByteSamples(ReadOnlySpan<byte> src)
    {
        var dst = new float[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = (float)(src[i] * ScaleCv8U);
        }

        return dst;
    }

    public static float[] NormalizeUInt16Samples(ReadOnlySpan<ushort> src)
    {
        var dst = new float[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = (float)(src[i] * ScaleCv16U);
        }

        return dst;
    }

    public static bool TryNormalizeFloat32Samples(ReadOnlySpan<float> src, out float[] dst, out string error)
    {
        dst = new float[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            var val = src[i];
            if (!float.IsFinite(val))
            {
                dst = [];
                error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
                return false;
            }

            dst[i] = val;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 纯托管 Laws 5x5 滤波与局部能量参考求值器（与 OpenCV Blur + Filter2D 边界插值语义严格一致），供无原生 OpenCV 环境数学真值校验。
    /// </summary>
    public static ManagedLawsEvaluationResult EvaluateManagedGray(
        ReadOnlySpan<float> normalizedGray,
        int width,
        int height,
        LawsKernelComboSpec kernelSpec,
        bool subtractLocalMean = DefaultSubtractLocalMean,
        int localMeanWindowSize = DefaultLocalMeanWindowSize,
        int energyWindowSize = DefaultEnergyWindowSize,
        LawsBorderMode borderMode = LawsBorderMode.Replicate)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");
        }

        if (normalizedGray.Length != width * height)
        {
            throw new ArgumentException("Input buffer length must equal width * height.", nameof(normalizedGray));
        }

        for (var i = 0; i < normalizedGray.Length; i++)
        {
            if (!float.IsFinite(normalizedGray[i]))
            {
                throw new ArgumentException("Input buffer contains NaN or Infinity.", nameof(normalizedGray));
            }
        }

        ReadOnlySpan<float> workingInput = normalizedGray;
        float[]? demeaned = null;
        if (subtractLocalMean)
        {
            if (localMeanWindowSize < MinWindowSize || localMeanWindowSize > MaxLowLevelWindowSize)
            {
                throw new ArgumentOutOfRangeException(nameof(localMeanWindowSize));
            }

            var meanWin = NormalizeOddWindowSize(localMeanWindowSize);
            var localMean = BoxBlurManaged(normalizedGray, width, height, meanWin, borderMode);
            demeaned = new float[normalizedGray.Length];
            for (var i = 0; i < normalizedGray.Length; i++)
            {
                demeaned[i] = normalizedGray[i] - localMean[i];
            }

            workingInput = demeaned;
        }

        if (energyWindowSize < MinWindowSize || energyWindowSize > MaxLowLevelWindowSize)
        {
            throw new ArgumentOutOfRangeException(nameof(energyWindowSize));
        }

        var energyWin = NormalizeOddWindowSize(energyWindowSize);
        var kernel = CreateKernel2D(kernelSpec);
        var filtered = new float[width * height];
        var squared = new float[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var acc = 0.0f;
                for (var ky = -2; ky <= 2; ky++)
                {
                    var sy = InterpolateBorderIndex(y + ky, height, borderMode);
                    var rowOffset = sy * width;
                    for (var kx = -2; kx <= 2; kx++)
                    {
                        var sx = InterpolateBorderIndex(x + kx, width, borderMode);
                        acc += kernel[ky + 2, kx + 2] * workingInput[rowOffset + sx];
                    }
                }

                if (!float.IsFinite(acc))
                {
                    throw new OverflowException("Laws 5x5 filter response overflowed float32.");
                }

                var idx = (y * width) + x;
                filtered[idx] = acc;
                var sq = acc * acc;
                if (!float.IsFinite(sq))
                {
                    throw new OverflowException("Laws squared texture energy overflowed float32.");
                }

                squared[idx] = sq;
            }
        }

        var energy = BoxBlurManaged(squared, width, height, energyWin, borderMode);
        var sumEnergy = 0.0;
        var minEnergy = double.PositiveInfinity;
        var maxEnergy = double.NegativeInfinity;
        for (var i = 0; i < energy.Length; i++)
        {
            var e = (double)energy[i];
            if (!double.IsFinite(e))
            {
                throw new OverflowException("Smoothed Laws texture energy contains non-finite values.");
            }

            sumEnergy += e;
            if (e < minEnergy) minEnergy = e;
            if (e > maxEnergy) maxEnergy = e;
        }

        var meanEnergy = sumEnergy / energy.Length;
        return new ManagedLawsEvaluationResult(filtered, energy, meanEnergy, minEnergy, maxEnergy);
    }

    public static int InterpolateBorderIndex(int coord, int length, LawsBorderMode borderMode)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        if ((uint)coord < (uint)length)
        {
            return coord;
        }

        if (length == 1)
        {
            return 0;
        }

        switch (borderMode)
        {
            case LawsBorderMode.Replicate:
                return Math.Clamp(coord, 0, length - 1);

            case LawsBorderMode.Reflect:
            {
                var p = coord;
                do
                {
                    p = p < 0 ? (-p - 1) : (length - 1 - (p - length));
                }
                while ((uint)p >= (uint)length);

                return p;
            }

            case LawsBorderMode.Reflect101:
            {
                var p = coord;
                do
                {
                    p = p < 0 ? -p : (length - 1 - (p - length) - 1);
                }
                while ((uint)p >= (uint)length);

                return p;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(borderMode), $"Unsupported border mode: {borderMode}.");
        }
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryConvertRawToStrictInt(raw, out value);
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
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
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js && bool.TryParse(js.Trim(), out var jsp):
                value = jsp;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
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

        value = string.Empty;
        return false;
    }

    private static float[] BoxBlurManaged(
        ReadOnlySpan<float> src,
        int width,
        int height,
        int windowSize,
        LawsBorderMode borderMode)
    {
        var radius = windowSize / 2;
        var invWindow = 1.0 / windowSize;
        var horiz = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var sum = 0.0;
                for (var k = -radius; k <= radius; k++)
                {
                    var sx = InterpolateBorderIndex(x + k, width, borderMode);
                    sum += src[rowOffset + sx];
                }

                horiz[rowOffset + x] = sum * invWindow;
            }
        }

        var dst = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sum = 0.0;
                for (var k = -radius; k <= radius; k++)
                {
                    var sy = InterpolateBorderIndex(y + k, height, borderMode);
                    sum += horiz[(sy * width) + x];
                }

                dst[(y * width) + x] = (float)(sum * invWindow);
            }
        }

        return dst;
    }

    private static bool TryParseBasisChar(char raw, out LawsBasisCode basis, out char canonicalChar)
    {
        switch (raw)
        {
            case 'L' or 'l':
                basis = LawsBasisCode.L;
                canonicalChar = 'L';
                return true;
            case 'E' or 'e':
                basis = LawsBasisCode.E;
                canonicalChar = 'E';
                return true;
            case 'S' or 's':
                basis = LawsBasisCode.S;
                canonicalChar = 'S';
                return true;
            case 'W' or 'w':
                basis = LawsBasisCode.W;
                canonicalChar = 'W';
                return true;
            case 'R' or 'r':
                basis = LawsBasisCode.R;
                canonicalChar = 'R';
                return true;
            default:
                basis = default;
                canonicalChar = default;
                return false;
        }
    }

    private static bool TryParseBorderString(
        string raw,
        out LawsBorderMode borderMode,
        out BorderTypes openCvBorderType,
        out string error)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            borderMode = default;
            openCvBorderType = default;
            error = "BorderType cannot be empty.";
            return false;
        }

        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx > 0)
        {
            trimmed = trimmed[..pipeIdx].Trim();
        }

        if (TryParseStrictIntegralString(trimmed, out var numericCode))
        {
            return TryMapBorderCode(numericCode, out borderMode, out openCvBorderType, out error);
        }

        if (trimmed.Equals("Replicate", StringComparison.OrdinalIgnoreCase))
        {
            borderMode = LawsBorderMode.Replicate;
            openCvBorderType = BorderTypes.Replicate;
            error = string.Empty;
            return true;
        }

        if (trimmed.Equals("Reflect", StringComparison.OrdinalIgnoreCase))
        {
            borderMode = LawsBorderMode.Reflect;
            openCvBorderType = BorderTypes.Reflect;
            error = string.Empty;
            return true;
        }

        if (trimmed.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Reflect101", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Reflect_101", StringComparison.OrdinalIgnoreCase))
        {
            borderMode = LawsBorderMode.Reflect101;
            openCvBorderType = BorderTypes.Reflect101;
            error = string.Empty;
            return true;
        }

        borderMode = default;
        openCvBorderType = default;
        error = $"Unsupported BorderType '{trimmed}'. Supported values are 1 (Replicate), 2 (Reflect), or 4 (Default/Reflect101).";
        return false;
    }

    private static bool TryMapBorderCode(
        int code,
        out LawsBorderMode borderMode,
        out BorderTypes openCvBorderType,
        out string error)
    {
        switch (code)
        {
            case 1:
                borderMode = LawsBorderMode.Replicate;
                openCvBorderType = BorderTypes.Replicate;
                error = string.Empty;
                return true;
            case 2:
                borderMode = LawsBorderMode.Reflect;
                openCvBorderType = BorderTypes.Reflect;
                error = string.Empty;
                return true;
            case 4:
                borderMode = LawsBorderMode.Reflect101;
                openCvBorderType = BorderTypes.Reflect101;
                error = string.Empty;
                return true;
            case 3:
                borderMode = default;
                openCvBorderType = default;
                error = "BorderType 3 (Wrap) is unsupported by OpenCV Filter2D/Blur; use 1 (Replicate), 2 (Reflect), or 4 (Default/Reflect101).";
                return false;
            default:
                borderMode = default;
                openCvBorderType = default;
                error = $"Unsupported BorderType code '{code}'. Supported values are 1 (Replicate), 2 (Reflect), or 4 (Default/Reflect101).";
                return false;
        }
    }

    private static bool TryConvertRawToStrictInt(object raw, out int value)
    {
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
            case string s when TryParseStrictIntegralString(s, out var si):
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
                je.GetString() is { } js && TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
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

public sealed class LawsTextureFilterImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [LawsTextureFilterCore.DepthCv8U, LawsTextureFilterCore.DepthCv16U, LawsTextureFilterCore.DepthCv32F];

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
                var isNativeFloatGray = depth == LawsTextureFilterCore.DepthCv32F && ch == 1;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "8U/16U/32F grayscale, BGR, and BGRA inputs convert to single-channel grayscale and scale linearly by fixed nominal full-scale factor (8U: 1/255, 16U: 1/65535, 32F: 1.0) into CV_32FC1.",
                    ImageContractAdmission.Allowed,
                    isNativeFloatGray
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isNativeFloatGray
                        ? "Native CV_32FC1 input consumed directly (scale factor 1.0) after finite-value verification."
                        : "C3/C4 convert via BGR2GRAY/BGRA2GRAY; fixed linear nominal-domain scaling (CV_8U * 1/255, CV_16U * 1/65535, CV_32F * 1.0) to CV_32FC1 without dynamic stretching.",
                    "FilteredImage and EnergyImage outputs are CV_32FC1 ImageWrappers; MeanEnergy is a finite double scalar.",
                    "Normalized [0.0, 1.0] floating-point luminance working domain across CV_8U [0,255], CV_16U [0,65535], and CV_32F [0.0,1.0].",
                    depth == LawsTextureFilterCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == LawsTextureFilterCore.DepthCv32F
                        ? "IMAGE_NONFINITE_INPUT"
                        : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; LawsTextureFilter requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths do not have a verified nominal grayscale scaling contract for Laws texture energy.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [LawsTextureFilterCore.DepthCv32F],
            "Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "C3/C4 convert to grayscale via BGR2GRAY/BGRA2GRAY followed by fixed linear nominal full-scale scaling (CV_8U * 1/255, CV_16U * 1/65535, CV_32F * 1.0) to CV_32FC1 without per-frame stretching.",
            "FilteredImage (signed response) and EnergyImage (non-negative local squared energy) are CV_32FC1; MeanEnergy is double.",
            "Normalized [0.0, 1.0] floating-point grayscale working domain across CV_8U [0,255], CV_16U [0,65535], and CV_32F [0.0,1.0].",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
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
            "No output; rejected before native OpenCV filtering.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
