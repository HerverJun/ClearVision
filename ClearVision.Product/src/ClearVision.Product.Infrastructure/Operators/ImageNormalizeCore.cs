// ImageNormalizeCore.cs
// 图像归一化算子纯托管参数校验、契约路由与数值核心（零 OpenCV P/Invoke 依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageNormalizeMethod
{
    MinMax = 0,
    ZScore = 1,
    Histogram = 2
}

internal enum ImageNormalizeColorMode
{
    LumaOnly = 0,
    PerChannel = 1
}

internal readonly record struct ImageNormalizeParameters(
    ImageNormalizeMethod Method,
    string NormalizedMethod,
    double Alpha,
    double Beta,
    ImageNormalizeColorMode ColorMode,
    string NormalizedColorMode);

internal readonly record struct ImageNormalizeExecutionPlan(
    ImageNormalizeMethod Method,
    string NormalizedMethod,
    ImageNormalizeColorMode ColorMode,
    string EffectiveColorMode,
    string ContractMode,
    string InputDepth,
    string OutputDepth,
    int InputChannels,
    int OutputChannels,
    bool PreserveAlpha,
    bool RequiresFiniteCheck,
    bool RequiresFloat32RepresentableCheck);

internal readonly record struct ImageNormalizeZScoreResult(
    float[] Data,
    double Mean,
    double PopulationStdDev,
    bool SigmaDegenerate);

internal static class ImageNormalizeCore
{
    public const string DefaultMethod = "MinMax";
    public const string ZScoreMethod = "ZScore";
    public const string HistogramMethod = "Histogram";

    public const string DefaultColorMode = "LumaOnly";
    public const string PerChannelColorMode = "PerChannel";
    public const string GrayColorMode = "Gray";

    public const double DefaultAlpha = 0.0;
    public const double DefaultBeta = 255.0;
    public const double MinRangeBound = -10000.0;
    public const double MaxRangeBound = 10000.0;
    public const double SigmaEpsilon = 1e-6;
    public const double DefaultRangeTolerance = 1e-9;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string NonFiniteFailureCode = "IMAGE_NORMALIZE_NONFINITE_INPUT";
    public const string NonFiniteOutputFailureCode = "IMAGE_NORMALIZE_NONFINITE_OUTPUT";
    public const string ModeUnsupportedFailureCode = "IMAGE_MODE_UNSUPPORTED";
    public const string ModeDepthUnsupportedFailureCode = "IMAGE_MODE_DEPTH_UNSUPPORTED";
    public const string DepthUnsupportedFailureCode = "IMAGE_DEPTH_UNSUPPORTED";
    public const string ChannelsUnsupportedFailureCode = "IMAGE_CHANNELS_UNSUPPORTED";

    public const string NonFiniteDiagnostic = "Input contains NaN or Infinity.";
    public const string NonFiniteOutputDiagnostic = "Normalized output contains NaN or Infinity.";
    public const string Float32OverflowDiagnostic = "Finite CV_64F input contains values outside the representable CV_32F range.";

    private const int ByteHistogramBins = 256;
    private const NumberStyles StrictFloatNumberStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowExponent;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryParseParameters(
        Operator @operator,
        out ImageNormalizeParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "Method", DefaultMethod, out var rawMethod) ||
            !TryNormalizeMethod(rawMethod, out var method, out var normalizedMethod))
        {
            error = "Method must be MinMax, ZScore or Histogram.";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "ColorMode", DefaultColorMode, out var rawColorMode) ||
            !TryNormalizeColorMode(rawColorMode, out var colorMode, out var normalizedColorMode))
        {
            error = "ColorMode must be LumaOnly or PerChannel.";
            return false;
        }

        var alpha = DefaultAlpha;
        var beta = DefaultBeta;

        // 物理隔离：仅在 Method == MinMax 时读取并严格校验 Alpha / Beta；
        // 当 Method 为 ZScore 或 Histogram 时，隐藏/忽略态的 Alpha / Beta 绝不参与解析或阻断执行。
        if (method == ImageNormalizeMethod.MinMax)
        {
            if (!TryReadStrictDoubleParam(@operator, "Alpha", DefaultAlpha, out alpha) ||
                alpha < MinRangeBound ||
                alpha > MaxRangeBound)
            {
                error = $"Alpha must be a finite number between {MinRangeBound:F0} and {MaxRangeBound:F0}.";
                return false;
            }

            if (!TryReadStrictDoubleParam(@operator, "Beta", DefaultBeta, out beta) ||
                beta < MinRangeBound ||
                beta > MaxRangeBound)
            {
                error = $"Beta must be a finite number between {MinRangeBound:F0} and {MaxRangeBound:F0}.";
                return false;
            }

            if (alpha >= beta)
            {
                error = "Alpha must be strictly less than Beta for MinMax normalization.";
                return false;
            }
        }

        parameters = new ImageNormalizeParameters(
            method,
            normalizedMethod,
            alpha,
            beta,
            colorMode,
            normalizedColorMode);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveRuntimeContractMode(
        Operator @operator,
        int inputChannels,
        out string mode,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            mode = string.Empty;
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "Method", DefaultMethod, out var rawMethod) ||
            !TryNormalizeMethod(rawMethod, out _, out var normalizedMethod) ||
            !TryReadStrictStringParam(@operator, "ColorMode", DefaultColorMode, out var rawColorMode) ||
            !TryNormalizeColorMode(rawColorMode, out _, out var normalizedColorMode))
        {
            mode = string.Empty;
            error = "Method or ColorMode is invalid.";
            return false;
        }

        mode = inputChannels == 1 ? $"{normalizedMethod}:Gray" : $"{normalizedMethod}:{normalizedColorMode}";
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeMethod(
        string? rawMethod,
        out ImageNormalizeMethod method,
        out string normalizedMethod)
    {
        if (!TryExtractEnumToken(rawMethod, out var token))
        {
            method = ImageNormalizeMethod.MinMax;
            normalizedMethod = string.Empty;
            return false;
        }

        if (token.Equals(DefaultMethod, StringComparison.OrdinalIgnoreCase))
        {
            method = ImageNormalizeMethod.MinMax;
            normalizedMethod = DefaultMethod;
            return true;
        }

        if (token.Equals(ZScoreMethod, StringComparison.OrdinalIgnoreCase))
        {
            method = ImageNormalizeMethod.ZScore;
            normalizedMethod = ZScoreMethod;
            return true;
        }

        if (token.Equals(HistogramMethod, StringComparison.OrdinalIgnoreCase))
        {
            method = ImageNormalizeMethod.Histogram;
            normalizedMethod = HistogramMethod;
            return true;
        }

        method = ImageNormalizeMethod.MinMax;
        normalizedMethod = string.Empty;
        return false;
    }

    public static bool TryNormalizeColorMode(
        string? rawColorMode,
        out ImageNormalizeColorMode colorMode,
        out string normalizedColorMode)
    {
        if (!TryExtractEnumToken(rawColorMode, out var token))
        {
            colorMode = ImageNormalizeColorMode.LumaOnly;
            normalizedColorMode = string.Empty;
            return false;
        }

        if (token.Equals(DefaultColorMode, StringComparison.OrdinalIgnoreCase))
        {
            colorMode = ImageNormalizeColorMode.LumaOnly;
            normalizedColorMode = DefaultColorMode;
            return true;
        }

        if (token.Equals(PerChannelColorMode, StringComparison.OrdinalIgnoreCase))
        {
            colorMode = ImageNormalizeColorMode.PerChannel;
            normalizedColorMode = PerChannelColorMode;
            return true;
        }

        colorMode = ImageNormalizeColorMode.LumaOnly;
        normalizedColorMode = string.Empty;
        return false;
    }

    public static string ResolveEffectiveColorMode(ImageNormalizeColorMode colorMode, int inputChannels) =>
        inputChannels == 1
            ? GrayColorMode
            : colorMode == ImageNormalizeColorMode.PerChannel
                ? PerChannelColorMode
                : DefaultColorMode;

    public static string ResolveContractMode(ImageNormalizeParameters parameters, int inputChannels) =>
        inputChannels == 1
            ? $"{parameters.NormalizedMethod}:{GrayColorMode}"
            : $"{parameters.NormalizedMethod}:{parameters.NormalizedColorMode}";

    public static bool TryBuildExecutionPlan(
        ImageNormalizeParameters parameters,
        string inputDepth,
        int inputChannels,
        out ImageNormalizeExecutionPlan plan,
        out string error)
    {
        plan = default;

        if (inputChannels is not (1 or 3 or 4))
        {
            error = $"{ChannelsUnsupportedFailureCode}: Only 1-channel, 3-channel, and 4-channel images are supported.";
            return false;
        }

        if (inputDepth is not (DepthCv8U or DepthCv16U or DepthCv32F or DepthCv64F))
        {
            error = $"{DepthUnsupportedFailureCode}: Unsupported image depth '{inputDepth}'. Supported depths are CV_8U, CV_16U, CV_32F, and CV_64F.";
            return false;
        }

        var contractMode = ResolveContractMode(parameters, inputChannels);
        var effectiveColorMode = ResolveEffectiveColorMode(parameters.ColorMode, inputChannels);

        if (inputChannels is 3 or 4 &&
            parameters.Method == ImageNormalizeMethod.ZScore &&
            parameters.ColorMode == ImageNormalizeColorMode.LumaOnly)
        {
            error = $"{ModeUnsupportedFailureCode}: OperatorType={OperatorType.ImageNormalize}; InputPort=Image; " +
                    $"Mode={contractMode}; Admission=Rejected; Verification=VerifiedRejection; " +
                    "Diagnostic=Color ZScore requires ColorMode=PerChannel.";
            return false;
        }

        if (inputChannels is 3 or 4 &&
            parameters.ColorMode == ImageNormalizeColorMode.LumaOnly &&
            inputDepth == DepthCv64F)
        {
            error = $"{ModeDepthUnsupportedFailureCode}: OperatorType={OperatorType.ImageNormalize}; InputPort=Image; " +
                    $"Mode={contractMode}; Admission=Rejected; Verification=VerifiedRejection; " +
                    "Diagnostic=The installed BGR<->YUV conversion path does not admit CV_64F.";
            return false;
        }

        var outputDepth = parameters.Method switch
        {
            ImageNormalizeMethod.MinMax => inputDepth,
            ImageNormalizeMethod.ZScore => DepthCv32F,
            ImageNormalizeMethod.Histogram => DepthCv8U,
            _ => inputDepth
        };

        var preserveAlpha = inputChannels == 4 && parameters.ColorMode == ImageNormalizeColorMode.LumaOnly;
        var requiresFiniteCheck = inputDepth is DepthCv32F or DepthCv64F;
        var requiresFloat32RepresentableCheck = parameters.Method == ImageNormalizeMethod.ZScore && inputDepth == DepthCv64F;

        plan = new ImageNormalizeExecutionPlan(
            parameters.Method,
            parameters.NormalizedMethod,
            parameters.ColorMode,
            effectiveColorMode,
            contractMode,
            inputDepth,
            outputDepth,
            inputChannels,
            inputChannels,
            preserveAlpha,
            requiresFiniteCheck,
            requiresFloat32RepresentableCheck);
        error = string.Empty;
        return true;
    }

    public static (double Alpha, double Beta) ResolveTargetRange(string inputDepth, double alpha, double beta)
    {
        if (Math.Abs(alpha - DefaultAlpha) > DefaultRangeTolerance ||
            Math.Abs(beta - DefaultBeta) > DefaultRangeTolerance)
        {
            return (alpha, beta);
        }

        return inputDepth switch
        {
            DepthCv16U => (0.0, ushort.MaxValue),
            DepthCv32F or DepthCv64F => (0.0, 1.0),
            _ => (alpha, beta)
        };
    }

    public static string FormatNonFiniteInputError(
        string contractMode,
        string diagnostic,
        string? inputMatType = null)
    {
        var matTypeSegment = string.IsNullOrWhiteSpace(inputMatType)
            ? string.Empty
            : $"InputMatType={inputMatType}; ";
        return $"{NonFiniteFailureCode}: OperatorType={OperatorType.ImageNormalize}; InputPort=Image; " +
               $"{matTypeSegment}Mode={contractMode}; Diagnostic={diagnostic}";
    }

    public static string FormatNonFiniteOutputError(
        string contractMode,
        string? outputMatType = null)
    {
        var matTypeSegment = string.IsNullOrWhiteSpace(outputMatType)
            ? string.Empty
            : $"OutputMatType={outputMatType}; ";
        return $"{NonFiniteOutputFailureCode}: OperatorType={OperatorType.ImageNormalize}; InputPort=Image; " +
               $"{matTypeSegment}Mode={contractMode}; Diagnostic={NonFiniteOutputDiagnostic}";
    }

    public static bool TryValidateFloatingValues32F(
        ReadOnlySpan<float> data,
        string contractMode,
        out string error,
        string? inputMatType = null)
    {
        for (var i = 0; i < data.Length; i++)
        {
            if (!float.IsFinite(data[i]))
            {
                error = FormatNonFiniteInputError(contractMode, NonFiniteDiagnostic, inputMatType);
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static bool TryValidateFloatingValues64F(
        ReadOnlySpan<double> data,
        bool requireFloat32Representable,
        string contractMode,
        out string error,
        string? inputMatType = null)
    {
        const double maxFloat = float.MaxValue;
        const double minFloat = -float.MaxValue;
        var hasOutOfFloat32Range = false;

        for (var i = 0; i < data.Length; i++)
        {
            var v = data[i];
            if (!double.IsFinite(v))
            {
                error = FormatNonFiniteInputError(contractMode, NonFiniteDiagnostic, inputMatType);
                return false;
            }

            if (requireFloat32Representable && (v < minFloat || v > maxFloat))
            {
                hasOutOfFloat32Range = true;
            }
        }

        if (hasOutOfFloat32Range)
        {
            error = FormatNonFiniteInputError(contractMode, Float32OverflowDiagnostic, inputMatType);
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static byte[] NormalizeMinMax8U(ReadOnlySpan<byte> src, double alpha, double beta)
    {
        if (src.IsEmpty)
        {
            return [];
        }

        var dst = new byte[src.Length];
        NormalizeMinMax8U(src, dst, alpha, beta);
        return dst;
    }

    public static void NormalizeMinMax8U(ReadOnlySpan<byte> src, Span<byte> dst, double alpha, double beta)
    {
        if (dst.Length < src.Length)
        {
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dst));
        }

        if (src.IsEmpty)
        {
            return;
        }

        var (resolvedAlpha, resolvedBeta) = ResolveTargetRange(DepthCv8U, alpha, beta);
        var dmin = Math.Min(resolvedAlpha, resolvedBeta);
        var dmax = Math.Max(resolvedAlpha, resolvedBeta);

        var smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            var v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        if (smax <= smin)
        {
            dst[..src.Length].Fill(SaturateToByte(dmin));
            return;
        }

        var targetSpan = dmax - dmin;
        double sourceSpan = smax - smin;
        Span<byte> lut = stackalloc byte[ByteHistogramBins];
        for (var v = smin; v <= smax; v++)
        {
            var mapped = Math.Clamp(dmin + (((v - smin) * targetSpan) / sourceSpan), dmin, dmax);
            lut[v] = SaturateToByte(mapped);
            if (v == byte.MaxValue)
            {
                break;
            }
        }

        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = lut[src[i]];
        }
    }

    public static ushort[] NormalizeMinMax16U(ReadOnlySpan<ushort> src, double alpha, double beta)
    {
        if (src.IsEmpty)
        {
            return [];
        }

        var dst = new ushort[src.Length];
        NormalizeMinMax16U(src, dst, alpha, beta);
        return dst;
    }

    public static void NormalizeMinMax16U(ReadOnlySpan<ushort> src, Span<ushort> dst, double alpha, double beta)
    {
        if (dst.Length < src.Length)
        {
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dst));
        }

        if (src.IsEmpty)
        {
            return;
        }

        var (resolvedAlpha, resolvedBeta) = ResolveTargetRange(DepthCv16U, alpha, beta);
        var dmin = Math.Min(resolvedAlpha, resolvedBeta);
        var dmax = Math.Max(resolvedAlpha, resolvedBeta);

        var smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            var v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        if (smax <= smin)
        {
            dst[..src.Length].Fill(SaturateToUInt16(dmin));
            return;
        }

        var targetSpan = dmax - dmin;
        double sourceSpan = smax - smin;
        for (var i = 0; i < src.Length; i++)
        {
            var mapped = Math.Clamp(dmin + (((src[i] - smin) * targetSpan) / sourceSpan), dmin, dmax);
            dst[i] = SaturateToUInt16(mapped);
        }
    }

    public static bool TryNormalizeMinMax32F(
        ReadOnlySpan<float> src,
        double alpha,
        double beta,
        string contractMode,
        out float[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues32F(src, contractMode, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        if (src.IsEmpty)
        {
            dst = [];
            return true;
        }

        var (resolvedAlpha, resolvedBeta) = ResolveTargetRange(DepthCv32F, alpha, beta);
        var dmin = Math.Min(resolvedAlpha, resolvedBeta);
        var dmax = Math.Max(resolvedAlpha, resolvedBeta);

        double smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            double v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        dst = new float[src.Length];
        if (smax <= smin)
        {
            Array.Fill(dst, (float)dmin);
            return true;
        }

        var scale = (dmax - dmin) / (smax - smin);
        for (var i = 0; i < src.Length; i++)
        {
            var mapped = Math.Clamp(dmin + ((src[i] - smin) * scale), dmin, dmax);
            dst[i] = (float)mapped;
        }

        return true;
    }

    public static bool TryNormalizeMinMax64F(
        ReadOnlySpan<double> src,
        double alpha,
        double beta,
        string contractMode,
        out double[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues64F(src, requireFloat32Representable: false, contractMode, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        if (src.IsEmpty)
        {
            dst = [];
            return true;
        }

        var (resolvedAlpha, resolvedBeta) = ResolveTargetRange(DepthCv64F, alpha, beta);
        var dmin = Math.Min(resolvedAlpha, resolvedBeta);
        var dmax = Math.Max(resolvedAlpha, resolvedBeta);

        var smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            var v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        dst = new double[src.Length];
        if (smax <= smin)
        {
            Array.Fill(dst, dmin);
            return true;
        }

        var range = smax - smin;
        if (range <= 0.0)
        {
            Array.Fill(dst, dmin);
            return true;
        }

        var targetSpan = dmax - dmin;
        if (double.IsFinite(range))
        {
            var scale = double.IsFinite(targetSpan) ? targetSpan / range : double.PositiveInfinity;
            if (double.IsNormal(scale) && double.IsFinite(range * scale))
            {
                for (var i = 0; i < src.Length; i++)
                {
                    var mapped = dmin + ((src[i] - smin) * scale);
                    dst[i] = Math.Clamp(mapped, dmin, dmax);
                }
            }
            else
            {
                // 防止次正规/极小极差（如 1e-310）求倒数 targetSpan / range 上溢为 +Infinity（导致 0 * Infinity = NaN），
                // 或超大源极差配极小目标跨度时 scale 下溢损失精度
                for (var i = 0; i < src.Length; i++)
                {
                    var t = Math.Clamp((src[i] - smin) / range, 0.0, 1.0);
                    var mapped = double.IsFinite(targetSpan)
                        ? dmin + (t * targetSpan)
                        : ((1.0 - t) * dmin) + (t * dmax);
                    dst[i] = Math.Clamp(mapped, dmin, dmax);
                }
            }
        }
        else
        {
            // 防止 [-double.MaxValue, +double.MaxValue] 量级极差溢出为 +Infinity
            var halfMin = smin * 0.5;
            var halfRange = (smax * 0.5) - halfMin;
            for (var i = 0; i < src.Length; i++)
            {
                var t = Math.Clamp(((src[i] * 0.5) - halfMin) / halfRange, 0.0, 1.0);
                var mapped = double.IsFinite(targetSpan)
                    ? dmin + (t * targetSpan)
                    : ((1.0 - t) * dmin) + (t * dmax);
                dst[i] = Math.Clamp(mapped, dmin, dmax);
            }
        }

        return true;
    }

    public static ImageNormalizeZScoreResult NormalizeZScore8U(ReadOnlySpan<byte> src)
    {
        if (src.IsEmpty)
        {
            return new ImageNormalizeZScoreResult([], 0.0, 0.0, SigmaDegenerate: true);
        }

        var floatSamples = new float[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            floatSamples[i] = src[i];
        }

        return ComputeZScoreFromValidatedFloat32(floatSamples);
    }

    public static ImageNormalizeZScoreResult NormalizeZScore16U(ReadOnlySpan<ushort> src)
    {
        if (src.IsEmpty)
        {
            return new ImageNormalizeZScoreResult([], 0.0, 0.0, SigmaDegenerate: true);
        }

        var floatSamples = new float[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            floatSamples[i] = src[i];
        }

        return ComputeZScoreFromValidatedFloat32(floatSamples);
    }

    public static bool TryNormalizeZScore32F(
        ReadOnlySpan<float> src,
        string contractMode,
        out ImageNormalizeZScoreResult result,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues32F(src, contractMode, out error, inputMatType))
        {
            result = default;
            return false;
        }

        if (src.IsEmpty)
        {
            result = new ImageNormalizeZScoreResult([], 0.0, 0.0, SigmaDegenerate: true);
            return true;
        }

        result = ComputeZScoreFromValidatedFloat32(src);
        return true;
    }

    public static bool TryNormalizeZScore64F(
        ReadOnlySpan<double> src,
        string contractMode,
        out ImageNormalizeZScoreResult result,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues64F(src, requireFloat32Representable: true, contractMode, out error, inputMatType))
        {
            result = default;
            return false;
        }

        if (src.IsEmpty)
        {
            result = new ImageNormalizeZScoreResult([], 0.0, 0.0, SigmaDegenerate: true);
            return true;
        }

        // 按契约先显式窄化至 CV_32F，再在双精度补偿累加域计算均值与总体标准差
        var narrowed = new float[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            narrowed[i] = (float)src[i];
            if (!float.IsFinite(narrowed[i]))
            {
                error = FormatNonFiniteInputError(contractMode, Float32OverflowDiagnostic, inputMatType);
                result = default;
                return false;
            }
        }

        result = ComputeZScoreFromValidatedFloat32(narrowed);
        return true;
    }

    public static byte[] EqualizeHistogram8U(ReadOnlySpan<byte> src)
    {
        if (src.IsEmpty)
        {
            return [];
        }

        var dst = new byte[src.Length];
        EqualizeHistogram8U(src, dst);
        return dst;
    }

    public static void EqualizeHistogram8U(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        if (dst.Length < src.Length)
        {
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dst));
        }

        if (src.IsEmpty)
        {
            return;
        }

        Span<int> hist = stackalloc int[ByteHistogramBins];
        for (var i = 0; i < src.Length; i++)
        {
            hist[src[i]]++;
        }

        var minBin = 0;
        while (minBin < ByteHistogramBins && hist[minBin] == 0)
        {
            minBin++;
        }

        var maxBin = ByteHistogramBins - 1;
        while (maxBin > minBin && hist[maxBin] == 0)
        {
            maxBin--;
        }

        // 平坦常值图退化保护：保持原常值字节不变（与 OpenCV equalizeHist 常值行为严格一致，不坍缩为 0）
        if (minBin >= maxBin)
        {
            src.CopyTo(dst);
            return;
        }

        long totalPixels = src.Length;
        long cdfMin = hist[minBin];
        double denom = totalPixels - cdfMin;

        Span<byte> lut = stackalloc byte[ByteHistogramBins];
        long cdf = 0;
        for (var v = 0; v < ByteHistogramBins; v++)
        {
            cdf += hist[v];
            if (v <= minBin)
            {
                lut[v] = 0;
            }
            else
            {
                lut[v] = SaturateToByte(((cdf - cdfMin) * 255.0) / denom);
            }
        }

        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = lut[src[i]];
        }
    }

    public static byte[] QuantizeChannelForHistogram16U(ReadOnlySpan<ushort> src)
    {
        if (src.IsEmpty)
        {
            return [];
        }

        var smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            var v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        var dst = new byte[src.Length];
        if (smax <= smin)
        {
            // 平坦 16U 常值图按确定性位深缩放保留等效 8 位灰度，不坍缩为全黑 0
            dst.AsSpan().Fill(SaturateToByte(smin * (255.0 / ushort.MaxValue)));
            return dst;
        }

        double sourceSpan = smax - smin;
        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = SaturateToByte(((src[i] - smin) * 255.0) / sourceSpan);
        }

        return dst;
    }

    public static byte[] EqualizeHistogram16UTo8U(ReadOnlySpan<ushort> src)
    {
        var quantized = QuantizeChannelForHistogram16U(src);
        var dst = new byte[quantized.Length];
        EqualizeHistogram8U(quantized, dst);
        return dst;
    }

    public static bool TryQuantizeChannelForHistogram32F(
        ReadOnlySpan<float> src,
        string contractMode,
        out byte[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues32F(src, contractMode, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        if (src.IsEmpty)
        {
            dst = [];
            return true;
        }

        double smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            double v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        dst = new byte[src.Length];
        if (smax <= smin)
        {
            dst.AsSpan().Fill(QuantizeFlatFloatSampleToByte(smin));
            return true;
        }

        var scale = 255.0 / (smax - smin);
        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = SaturateToByte((src[i] - smin) * scale);
        }

        return true;
    }

    public static bool TryEqualizeHistogram32FTo8U(
        ReadOnlySpan<float> src,
        string contractMode,
        out byte[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryQuantizeChannelForHistogram32F(src, contractMode, out var quantized, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        dst = new byte[quantized.Length];
        EqualizeHistogram8U(quantized, dst);
        return true;
    }

    public static bool TryQuantizeChannelForHistogram64F(
        ReadOnlySpan<double> src,
        string contractMode,
        out byte[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues64F(src, requireFloat32Representable: false, contractMode, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        if (src.IsEmpty)
        {
            dst = [];
            return true;
        }

        var smin = src[0];
        var smax = smin;
        for (var i = 1; i < src.Length; i++)
        {
            var v = src[i];
            if (v < smin)
            {
                smin = v;
            }

            if (v > smax)
            {
                smax = v;
            }
        }

        dst = new byte[src.Length];
        if (smax <= smin)
        {
            dst.AsSpan().Fill(QuantizeFlatFloatSampleToByte(smin));
            return true;
        }

        var range = smax - smin;
        if (range <= 0.0)
        {
            dst.AsSpan().Fill(QuantizeFlatFloatSampleToByte(smin));
            return true;
        }

        if (double.IsFinite(range))
        {
            var scale = 255.0 / range;
            if (double.IsNormal(scale) && double.IsFinite(range * scale))
            {
                for (var i = 0; i < src.Length; i++)
                {
                    dst[i] = SaturateToByte((src[i] - smin) * scale);
                }
            }
            else
            {
                // 防止次正规/极小极差（如 1e-310）求倒数 255.0 / range 上溢为 +Infinity 导致中间值全部饱和为 255
                for (var i = 0; i < src.Length; i++)
                {
                    var t = Math.Clamp((src[i] - smin) / range, 0.0, 1.0);
                    dst[i] = SaturateToByte(t * 255.0);
                }
            }
        }
        else
        {
            var halfMin = smin * 0.5;
            var halfRange = (smax * 0.5) - halfMin;
            for (var i = 0; i < src.Length; i++)
            {
                var t = Math.Clamp(((src[i] * 0.5) - halfMin) / halfRange, 0.0, 1.0);
                dst[i] = SaturateToByte(t * 255.0);
            }
        }

        return true;
    }

    public static bool TryEqualizeHistogram64FTo8U(
        ReadOnlySpan<double> src,
        string contractMode,
        out byte[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryQuantizeChannelForHistogram64F(src, contractMode, out var quantized, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        dst = new byte[quantized.Length];
        EqualizeHistogram8U(quantized, dst);
        return true;
    }

    public static byte[] QuantizeAlpha16UTo8U(ReadOnlySpan<ushort> alpha)
    {
        if (alpha.IsEmpty)
        {
            return [];
        }

        var dst = new byte[alpha.Length];
        const double scale = 255.0 / ushort.MaxValue;
        for (var i = 0; i < alpha.Length; i++)
        {
            dst[i] = SaturateToByte(alpha[i] * scale);
        }

        return dst;
    }

    public static bool TryQuantizeAlpha32FTo8U(
        ReadOnlySpan<float> alpha,
        string contractMode,
        out byte[] dst,
        out string error,
        string? inputMatType = null)
    {
        if (!TryValidateFloatingValues32F(alpha, contractMode, out error, inputMatType))
        {
            dst = [];
            return false;
        }

        if (alpha.IsEmpty)
        {
            dst = [];
            return true;
        }

        double minVal = alpha[0];
        var maxVal = minVal;
        for (var i = 1; i < alpha.Length; i++)
        {
            double v = alpha[i];
            if (v < minVal)
            {
                minVal = v;
            }

            if (v > maxVal)
            {
                maxVal = v;
            }
        }

        dst = new byte[alpha.Length];
        if (minVal >= 0.0 && maxVal <= 1.0)
        {
            for (var i = 0; i < alpha.Length; i++)
            {
                dst[i] = SaturateToByte(alpha[i] * 255.0);
            }
        }
        else
        {
            for (var i = 0; i < alpha.Length; i++)
            {
                dst[i] = SaturateToByte(alpha[i]);
            }
        }

        return true;
    }

    public static void QuantizeColorChannels16UTo8U(
        ReadOnlySpan<ushort> blue,
        ReadOnlySpan<ushort> green,
        ReadOnlySpan<ushort> red,
        out byte[] outBlue,
        out byte[] outGreen,
        out byte[] outRed)
    {
        if (blue.Length != green.Length || blue.Length != red.Length)
        {
            throw new ArgumentException("BGR channel lengths must match.");
        }

        var length = blue.Length;
        outBlue = new byte[length];
        outGreen = new byte[length];
        outRed = new byte[length];

        const double scale = 255.0 / ushort.MaxValue;
        for (var i = 0; i < length; i++)
        {
            outBlue[i] = SaturateToByte(blue[i] * scale);
            outGreen[i] = SaturateToByte(green[i] * scale);
            outRed[i] = SaturateToByte(red[i] * scale);
        }
    }

    public static bool TryQuantizeColorChannels32FTo8U(
        ReadOnlySpan<float> blue,
        ReadOnlySpan<float> green,
        ReadOnlySpan<float> red,
        string contractMode,
        out byte[] outBlue,
        out byte[] outGreen,
        out byte[] outRed,
        out string error,
        string? inputMatType = null)
    {
        if (blue.Length != green.Length || blue.Length != red.Length)
        {
            throw new ArgumentException("BGR channel lengths must match.");
        }

        if (!TryValidateFloatingValues32F(blue, contractMode, out error, inputMatType) ||
            !TryValidateFloatingValues32F(green, contractMode, out error, inputMatType) ||
            !TryValidateFloatingValues32F(red, contractMode, out error, inputMatType))
        {
            outBlue = [];
            outGreen = [];
            outRed = [];
            return false;
        }

        var length = blue.Length;
        outBlue = new byte[length];
        outGreen = new byte[length];
        outRed = new byte[length];

        if (length == 0)
        {
            return true;
        }

        double globalMin = blue[0];
        var globalMax = globalMin;
        UpdateMinMax(blue, ref globalMin, ref globalMax);
        UpdateMinMax(green, ref globalMin, ref globalMax);
        UpdateMinMax(red, ref globalMin, ref globalMax);

        if (globalMin >= 0.0 && globalMax <= 1.0)
        {
            for (var i = 0; i < length; i++)
            {
                outBlue[i] = SaturateToByte(blue[i] * 255.0);
                outGreen[i] = SaturateToByte(green[i] * 255.0);
                outRed[i] = SaturateToByte(red[i] * 255.0);
            }

            return true;
        }

        if (globalMin >= 0.0 && globalMax <= 255.0)
        {
            for (var i = 0; i < length; i++)
            {
                outBlue[i] = SaturateToByte(blue[i]);
                outGreen[i] = SaturateToByte(green[i]);
                outRed[i] = SaturateToByte(red[i]);
            }

            return true;
        }

        if (globalMax <= globalMin)
        {
            var flatByte = QuantizeFlatFloatSampleToByte(globalMin);
            Array.Fill(outBlue, flatByte);
            Array.Fill(outGreen, flatByte);
            Array.Fill(outRed, flatByte);
            return true;
        }

        var scale = 255.0 / (globalMax - globalMin);
        for (var i = 0; i < length; i++)
        {
            outBlue[i] = SaturateToByte((blue[i] - globalMin) * scale);
            outGreen[i] = SaturateToByte((green[i] - globalMin) * scale);
            outRed[i] = SaturateToByte((red[i] - globalMin) * scale);
        }

        return true;
    }

    public static byte SaturateToByte(double value)
    {
        if (!double.IsFinite(value) || value <= 0.0)
        {
            return 0;
        }

        if (value >= 255.0)
        {
            return 255;
        }

        return (byte)Math.Round(value, MidpointRounding.ToEven);
    }

    public static ushort SaturateToUInt16(double value)
    {
        if (!double.IsFinite(value) || value <= 0.0)
        {
            return 0;
        }

        if (value >= ushort.MaxValue)
        {
            return ushort.MaxValue;
        }

        return (ushort)Math.Round(value, MidpointRounding.ToEven);
    }

    public static bool TryParseStrictFiniteDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case bool:
                value = double.NaN;
                return false;
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return float.IsFinite(f);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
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
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string str when double.TryParse(str.Trim(), StrictFloatNumberStyles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), StrictFloatNumberStyles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static ImageNormalizeZScoreResult ComputeZScoreFromValidatedFloat32(ReadOnlySpan<float> samples)
    {
        var count = samples.Length;
        var sum = 0.0;
        for (var i = 0; i < count; i++)
        {
            sum += samples[i];
        }

        var mean = sum / count;

        // 双遍补偿方差（Two-pass compensated variance），消除大均值小波动下的灾难性相消与平方溢出
        var sumSq = 0.0;
        var correction = 0.0;
        for (var i = 0; i < count; i++)
        {
            var diff = samples[i] - mean;
            sumSq += diff * diff;
            correction += diff;
        }

        var variance = Math.Max(0.0, (sumSq - ((correction * correction) / count)) / count);
        var sigma = Math.Sqrt(variance);

        var output = new float[count];
        if (sigma <= SigmaEpsilon)
        {
            return new ImageNormalizeZScoreResult(output, mean, sigma, SigmaDegenerate: true);
        }

        var invSigma = 1.0 / sigma;
        for (var i = 0; i < count; i++)
        {
            output[i] = (float)((samples[i] - mean) * invSigma);
        }

        return new ImageNormalizeZScoreResult(output, mean, sigma, SigmaDegenerate: false);
    }

    private static byte QuantizeFlatFloatSampleToByte(double sample)
    {
        if (sample >= 0.0 && sample <= 1.0)
        {
            return SaturateToByte(sample * 255.0);
        }

        if (sample >= 0.0 && sample <= 255.0)
        {
            return SaturateToByte(sample);
        }

        return sample < 0.0 ? (byte)0 : (byte)255;
    }

    private static void UpdateMinMax(ReadOnlySpan<float> channel, ref double minVal, ref double maxVal)
    {
        for (var i = 0; i < channel.Length; i++)
        {
            double v = channel[i];
            if (v < minVal)
            {
                minVal = v;
            }

            if (v > maxVal)
            {
                maxVal = v;
            }
        }
    }

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return true;
        }

        if (pipeIdx == 0 || trimmed.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var label = trimmed[(pipeIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(label))
        {
            return false;
        }

        var candidate = trimmed[..pipeIdx].Trim();
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    private static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value)
    {
        if (!TryFindRawParameterValue(@operator, paramName, out var raw) || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string str:
                value = str.Trim();
                return !string.IsNullOrEmpty(value);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                value = je.GetString()?.Trim() ?? string.Empty;
                return !string.IsNullOrEmpty(value);
            default:
                value = string.Empty;
                return false;
        }
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        if (!TryFindRawParameterValue(@operator, paramName, out var raw) || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictFiniteDouble(raw, out value);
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

    private static bool TryFindRawParameterValue(Operator @operator, string paramName, out object? value)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            value = null;
            return false;
        }

        value = parameter.Value;
        return true;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}
