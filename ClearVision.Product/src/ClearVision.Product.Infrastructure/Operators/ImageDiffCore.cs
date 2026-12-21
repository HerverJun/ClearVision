// ImageDiffCore.cs
// 图像差异率分析算子纯托管参数校验、双端口规范化、双图配对几何/格式门禁、防溢出差异率计算与双端口 28 变体图像契约（零 OpenCV 原生依赖）
// 作者：蘅芜君

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageDiffDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2,
    Cv64F = 3
}

internal readonly record struct ImageDiffImageSpec(
    int Width,
    int Height,
    string DepthName,
    int Channels);

internal readonly record struct ImageDiffPairPlan(
    ImageDiffDepth Depth,
    int Channels,
    int Width,
    int Height,
    long TotalPixelCount);

internal readonly record struct ImageDiffParameters(double Tolerance = 0.0);

internal static class ImageDiffCore
{
    public const string BaseImagePortName = "BaseImage";
    public const string CompareImagePortName = "CompareImage";
    public const string ToleranceParamName = "Tolerance";

    public const double DefaultTolerance = 0.0;
    public const int MaxImageDimension = 32_768;
    public const long MaxTotalPixels = 100_000_000L;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public static readonly string[] AllStandardDepths =
        ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];

    public static readonly string[] AdmittedDepths =
        [DepthCv8U, DepthCv16U, DepthCv32F, DepthCv64F];

    public static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S"];

    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";
    public const string FailureCodeFormatMismatch = "IMAGE_FORMAT_MISMATCH";
    public const string FailureCodeSizeMismatch = "IMAGE_SIZE_MISMATCH";
    public const string FailureCodeInvalidImage = "IMAGE_INVALID";
    public const string FailureCodePixelBudgetExceeded = "IMAGE_PIXEL_BUDGET_EXCEEDED";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out ImageDiffParameters parameters,
        out string error)
    {
        parameters = new ImageDiffParameters(DefaultTolerance);
        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        object? rawTolerance = null;
        var hasTolerance = false;

        foreach (var param in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(param.Name))
            {
                error = "算子参数列表包含空参数名。";
                return false;
            }

            if (!seenNames.Add(param.Name))
            {
                error = $"算子参数列表中存在大小写重复冲突的参数名 '{param.Name}'。";
                return false;
            }

            if (string.Equals(param.Name, ToleranceParamName, StringComparison.OrdinalIgnoreCase))
            {
                hasTolerance = true;
                rawTolerance = param.Value;
            }
        }

        if (!hasTolerance || IsNullPayload(rawTolerance))
        {
            error = string.Empty;
            return true;
        }

        if (!TryParseStrictFiniteDouble(rawTolerance, out var tolerance) || tolerance < 0.0)
        {
            error = $"差异死区阈值({ToleranceParamName})必须为大于或等于 0.0 的有限数值。";
            return false;
        }

        parameters = new ImageDiffParameters(NormalizeZero(tolerance));
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out bool hadNonCanonicalPortKey,
        out string error)
    {
        hadNonCanonicalPortKey = false;
        error = string.Empty;

        if (inputs is null)
        {
            error = "基准图像不能为空";
            return false;
        }

        if (!TryResolveAndNormalizeSinglePort(
                inputs,
                BaseImagePortName,
                "基准图像不能为空",
                out var baseNormalized,
                out error))
        {
            return false;
        }

        if (!TryResolveAndNormalizeSinglePort(
                inputs,
                CompareImagePortName,
                "对比图像不能为空",
                out var compareNormalized,
                out error))
        {
            return false;
        }

        hadNonCanonicalPortKey = baseNormalized || compareNormalized;
        return true;
    }

    public static bool TryValidateImageSpec(
        ImageDiffImageSpec spec,
        string portName,
        out ImageDiffDepth depth,
        out string failureCode,
        out string error)
    {
        depth = ImageDiffDepth.Cv8U;

        if (spec.Width < 1 || spec.Height < 1)
        {
            failureCode = FailureCodeInvalidImage;
            error = $"{FailureCodeInvalidImage}: 端口 '{portName}' 图像尺寸非法 ({spec.Width}x{spec.Height})，宽高必须 >= 1。";
            return false;
        }

        if (spec.Width > MaxImageDimension || spec.Height > MaxImageDimension)
        {
            failureCode = FailureCodePixelBudgetExceeded;
            error = $"{FailureCodePixelBudgetExceeded}: 端口 '{portName}' 图像单边尺寸 ({spec.Width}x{spec.Height}) 超过上限 {MaxImageDimension}。";
            return false;
        }

        var totalPixels = (long)spec.Width * spec.Height;
        if (totalPixels > MaxTotalPixels)
        {
            failureCode = FailureCodePixelBudgetExceeded;
            error = $"{FailureCodePixelBudgetExceeded}: 端口 '{portName}' 图像总像素数 ({totalPixels}) 超过上限 {MaxTotalPixels}。";
            return false;
        }

        // 优先校验通道数，确保所有 C2 变体统一返回 IMAGE_CHANNELS_UNSUPPORTED
        if (spec.Channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: 端口 '{portName}' 仅支持 1、3 或 4 通道图像，收到 {spec.Channels} 通道 (Depth={spec.DepthName})。";
            return false;
        }

        switch (spec.DepthName)
        {
            case DepthCv8U:
                depth = ImageDiffDepth.Cv8U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv16U:
                depth = ImageDiffDepth.Cv16U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv32F:
                depth = ImageDiffDepth.Cv32F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv64F:
                depth = ImageDiffDepth.Cv64F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: 端口 '{portName}' 仅支持 CV_8U、CV_16U、CV_32F 和 CV_64F 位深，收到 '{spec.DepthName}'。";
                return false;
        }
    }

    public static bool TryValidateImagePair(
        ImageDiffImageSpec baseSpec,
        ImageDiffImageSpec compareSpec,
        out ImageDiffPairPlan plan,
        out string error)
    {
        plan = default;

        if (!TryValidateImageSpec(baseSpec, BaseImagePortName, out var baseDepth, out _, out error) ||
            !TryValidateImageSpec(compareSpec, CompareImagePortName, out var compareDepth, out _, out error))
        {
            return false;
        }

        if (baseSpec.Width != compareSpec.Width || baseSpec.Height != compareSpec.Height)
        {
            error = $"{FailureCodeSizeMismatch}: 基准图 ({baseSpec.Width}x{baseSpec.Height}) 与对比图 ({compareSpec.Width}x{compareSpec.Height}) 空间尺寸不一致。";
            return false;
        }

        if (baseDepth != compareDepth || baseSpec.Channels != compareSpec.Channels)
        {
            error = $"{FailureCodeFormatMismatch}: 基准图 ({baseSpec.DepthName}C{baseSpec.Channels}) 与对比图 ({compareSpec.DepthName}C{compareSpec.Channels}) 位深或通道数不一致。";
            return false;
        }

        var totalPixels = (long)baseSpec.Width * baseSpec.Height;
        plan = new ImageDiffPairPlan(baseDepth, baseSpec.Channels, baseSpec.Width, baseSpec.Height, totalPixels);
        error = string.Empty;
        return true;
    }

    public static bool IsFloatingDepth(ImageDiffDepth depth) =>
        depth is ImageDiffDepth.Cv32F or ImageDiffDepth.Cv64F;

    public static double ComputeDiffRate(long nonZeroPixelCount, long totalPixelCount)
    {
        if (totalPixelCount <= 0 || nonZeroPixelCount <= 0)
        {
            return 0.0;
        }

        var rate = (double)nonZeroPixelCount / totalPixelCount;
        if (!double.IsFinite(rate))
        {
            return 0.0;
        }

        return Math.Clamp(rate, 0.0, 1.0);
    }

    /// <summary>
    /// 纯托管逐像素全通道最大绝对差计数函数，用于核验多通道微差（含蓝通道 1 灰阶、BGRA Alpha 通道及浮点亚灰阶差异）。
    /// </summary>
    public static long CountChangedPixelsInterleaved<T>(
        ReadOnlySpan<T> baseSamples,
        ReadOnlySpan<T> compareSamples,
        int width,
        int height,
        int channels,
        double tolerance = 0.0) where T : struct, INumber<T>
    {
        if (width < 1 || height < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "图像宽高必须大于 0。");
        }

        if (channels is not (1 or 3 or 4))
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "图像通道数必须为 1、3 或 4。");
        }

        if (!double.IsFinite(tolerance) || tolerance < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerance), "容差阈值必须为非负有限数值。");
        }

        var totalPixels = (long)width * height;
        var expectedLength = totalPixels * channels;
        if (baseSamples.Length != expectedLength || compareSamples.Length != expectedLength)
        {
            throw new ArgumentException($"输入缓冲区长度 ({baseSamples.Length}, {compareSamples.Length}) 与 {width}*{height}*{channels} ({expectedLength}) 不一致。");
        }

        long changedCount = 0;
        for (long p = 0; p < totalPixels; p++)
        {
            var baseIndex = (int)(p * channels);
            var changed = false;
            for (var c = 0; c < channels; c++)
            {
                var diff = Math.Abs(double.CreateChecked(baseSamples[baseIndex + c]) - double.CreateChecked(compareSamples[baseIndex + c]));
                if (!double.IsFinite(diff) || diff > tolerance)
                {
                    changed = true;
                    break;
                }
            }

            if (changed)
            {
                changedCount++;
            }
        }

        return changedCount;
    }

    private static bool TryResolveAndNormalizeSinglePort(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        string missingErrorMessage,
        out bool normalized,
        out string error)
    {
        normalized = false;
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is null || IsNullPayload(matchedValue))
        {
            error = missingErrorMessage;
            return false;
        }

        if (!string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = matchedValue!;
            normalized = true;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryParseStrictFiniteDouble(object? rawValue, out double result)
    {
        result = default;
        switch (rawValue)
        {
            case null:
            case bool:
                return false;

            case double d when double.IsFinite(d):
                result = d;
                return true;

            case float f when float.IsFinite(f):
                result = f;
                return true;

            case decimal dec:
                result = (double)dec;
                return double.IsFinite(result);

            case sbyte sb:
                result = sb;
                return true;

            case byte b:
                result = b;
                return true;

            case short s:
                result = s;
                return true;

            case ushort us:
                result = us;
                return true;

            case int i:
                result = i;
                return true;

            case uint ui:
                result = ui;
                return true;

            case long l:
                result = l;
                return true;

            case ulong ul:
                result = ul;
                return true;

            case string str:
                return TryParseStrictDoubleString(str, out result);

            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.Number => je.TryGetDouble(out var jd) && double.IsFinite(jd) && AssignDouble(jd, out result),
                    JsonValueKind.String => TryParseStrictDoubleString(je.GetString(), out result),
                    _ => false
                };

            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleString(string? rawString, out double result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(rawString))
        {
            return false;
        }

        var trimmed = rawString.Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
               double.IsFinite(result);
    }

    private static bool AssignDouble(double source, out double target)
    {
        target = source;
        return true;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class ImageDiffImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] DefaultPorts =
        [ImageDiffCore.BaseImagePortName, ImageDiffCore.CompareImagePortName];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        _ = operatorType;
        _ = lifecycle;

        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var contracts = new List<ImageInputContract>(ports.Count);

        foreach (var port in ports)
        {
            var isBasePort = string.Equals(port, ImageDiffCore.BaseImagePortName, StringComparison.Ordinal);
            var variants = new List<ImageContractVariant>(28);

            variants.AddRange(ImageContractVariantFactory.Allowed(
                "Default",
                ImageDiffCore.AdmittedDepths,
                ImageDiffCore.AdmittedChannels,
                isBasePort
                    ? "BaseImage supports CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels for exact element-wise absolute difference."
                    : "CompareImage must match BaseImage spatial size, bit depth, and channel count across CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels.",
                (_, _) => ImageContractVerification.VerifiedSupport,
                "No implicit depth or channel conversion; BaseImage and CompareImage must share identical MatType and spatial dimensions.",
                "Output DiffImage preserves exact input depth, channel count, and spatial dimensions.",
                "Native numeric domain preserved; floating-point CV_32F and CV_64F inputs and outputs enforce finite-range gates.",
                evidence,
                failureCode: ImageDiffCore.FailureCodeNonFiniteInput,
                inputValuePolicy: depth => depth is ImageDiffCore.DepthCv32F or ImageDiffCore.DepthCv64F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));

            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default",
                ImageDiffCore.AllStandardDepths,
                ImageDiffCore.RejectedChannels,
                "Two-channel images are unsupported by ImageDiff (supported: 1, 3, 4 channels).",
                ImageDiffCore.FailureCodeChannelsUnsupported,
                evidence));

            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default",
                ImageDiffCore.RejectedDepths,
                ImageDiffCore.AdmittedChannels,
                "Signed integer depths CV_8S, CV_16S, and CV_32S are unsupported by ImageDiff.",
                ImageDiffCore.FailureCodeDepthUnsupported,
                evidence));

            contracts.Add(new ImageInputContract(
                port,
                ImageDiffCore.AdmittedDepths,
                ImageDiffCore.AdmittedChannels,
                ImageDiffCore.AdmittedDepths,
                "Exact support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown).",
                "No implicit depth or channel conversion; BaseImage and CompareImage must have identical dimensions, bit depth, and channel count.",
                "Output DiffImage preserves exact source bit depth and channel count; DiffRate checks every channel including alpha via per-pixel maximum absolute difference.",
                "Native numeric domain preserved; CV_32F and CV_64F inputs reject NaN/Infinity and outputs enforce finite-range checks against overflow.",
                variants,
                "RejectNonFiniteFor32FAnd64F",
                ImageDiffCore.FailureCodeDepthUnsupported,
                OperatorImageContractResolver.ContractVersion));
        }

        return contracts;
    }
}
