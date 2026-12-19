// ThresholdCore.cs
// 全局阈值分割算子纯托管参数校验、动态位深量程门禁、契约准入矩阵与参考分割核心（零 OpenCV P/Invoke 依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ThresholdBaseKind
{
    Binary = 0,
    BinaryInv = 1,
    Trunc = 2,
    ToZero = 3,
    ToZeroInv = 4
}

internal enum ThresholdAutoMode
{
    None = 0,
    Otsu = 8,
    Triangle = 16
}

internal readonly record struct ThresholdSettings(
    double Threshold,
    double MaxValue,
    ThresholdBaseKind BaseKind,
    ThresholdAutoMode AutoMode,
    bool UseOtsu,
    int ExplicitTypeCode,
    int EffectiveTypeCode,
    string CanonicalBaseKindName,
    string ContractMode)
{
    public bool IsOtsu => AutoMode == ThresholdAutoMode.Otsu;

    public bool IsTriangle => AutoMode == ThresholdAutoMode.Triangle;
}

internal readonly record struct ThresholdAppliedResult<T>(
    T[] Output,
    double ActualThreshold)
    where T : unmanaged;

internal static class ThresholdCore
{
    public const double DefaultThreshold = 127.0;
    public const double DefaultMaxValue = 255.0;
    public const int DefaultTypeCode = 0;
    public const bool DefaultUseOtsu = false;

    public const int OtsuFlag = (int)ThresholdAutoMode.Otsu;
    public const int TriangleFlag = (int)ThresholdAutoMode.Triangle;
    public const int AutomaticMask = OtsuFlag | TriangleFlag;

    public const string ModeFixed = "Fixed";
    public const string ModeOtsu = "Otsu";
    public const string ModeTriangle = "Triangle";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string OutputDepthPolicyValue = "PreserveAdmittedGrayDepth";
    public const string ColorConversionNone = "None";
    public const string ColorConversionBgrToGray = "BGR_TO_GRAY";
    public const string ColorConversionBgraToGray = "BGRA_TO_GRAY";

    public const string UseOtsuCompatibilityReasonCode = "THRESHOLD_USE_OTSU_COMPATIBILITY_ALIAS";

    public const string FailureCodeModeDepthUnsupported = "IMAGE_MODE_DEPTH_UNSUPPORTED";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeDynamicRangeUndefined = "IMAGE_DYNAMIC_RANGE_UNDEFINED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const string NonFiniteInputDiagnostic = "Input contains NaN or Infinity.";
    public const string NonFiniteGrayConversionDiagnostic = "Grayscale conversion produced NaN or Infinity.";
    public const string NonFiniteOutputDiagnostic = "Threshold execution produced a non-finite threshold or output pixel.";

    private const NumberStyles StrictFloatNumberStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowExponent;

    private static readonly (string OptionText, int Code)[] DeclaredOptionMappings =
    [
        ("0|Binary (正向二值化)", 0),
        ("1|Binary Inv (反向二值化)", 1),
        ("2|Trunc (截断至阈值)", 2),
        ("3|To Zero (低于阈值归零)", 3),
        ("4|To Zero Inv (高于阈值归零)", 4),
        ("8|Otsu (大津最大类间方差)", 8),
        ("16|Triangle (三角法自动阈值)", 16)
    ];

    public static ValidationResult ValidateParameters(Operator? @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out ThresholdSettings settings,
        out string error)
    {
        settings = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Threshold", DefaultThreshold, out var threshold))
        {
            error = "Threshold must be finite; its legal range is validated against the input Mat depth at runtime.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "MaxValue", DefaultMaxValue, out var maxValue))
        {
            error = "MaxValue must be finite; its legal range is validated against the input Mat depth at runtime.";
            return false;
        }

        var rawType = FindRawParameterValue(@operator, "Type", out var hasType);
        int explicitTypeCode;
        if (!hasType)
        {
            explicitTypeCode = DefaultTypeCode;
        }
        else if (!TryParseRawTypeCode(rawType, out explicitTypeCode, out error))
        {
            return false;
        }

        var rawUseOtsu = FindRawParameterValue(@operator, "UseOtsu", out var hasUseOtsu);
        bool useOtsu;
        if (!hasUseOtsu)
        {
            useOtsu = DefaultUseOtsu;
        }
        else if (!TryParseStrictBool(rawUseOtsu, DefaultUseOtsu, out useOtsu))
        {
            error = "Parameter 'UseOtsu' must be a valid boolean ('true' or 'false').";
            return false;
        }

        if (!TryResolveThresholdMode(
                explicitTypeCode,
                useOtsu,
                out var baseKind,
                out var autoMode,
                out var effectiveTypeCode,
                out var contractMode,
                out error))
        {
            return false;
        }

        settings = new ThresholdSettings(
            threshold,
            maxValue,
            baseKind,
            autoMode,
            useOtsu,
            explicitTypeCode,
            effectiveTypeCode,
            GetCanonicalBaseKindName(baseKind),
            contractMode);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveRuntimeContractMode(
        Operator @operator,
        out int effectiveTypeCode,
        out string contractMode,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        effectiveTypeCode = DefaultTypeCode;
        contractMode = string.Empty;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        var rawType = FindRawParameterValue(@operator, "Type", out var hasType);
        int explicitTypeCode;
        if (!hasType)
        {
            explicitTypeCode = DefaultTypeCode;
        }
        else if (!TryParseRawTypeCode(rawType, out explicitTypeCode, out error))
        {
            return false;
        }

        var rawUseOtsu = FindRawParameterValue(@operator, "UseOtsu", out var hasUseOtsu);
        bool useOtsu;
        if (!hasUseOtsu)
        {
            useOtsu = DefaultUseOtsu;
        }
        else if (!TryParseStrictBool(rawUseOtsu, DefaultUseOtsu, out useOtsu))
        {
            error = "Parameter 'UseOtsu' must be a valid boolean ('true' or 'false').";
            return false;
        }

        return TryResolveThresholdMode(
            explicitTypeCode,
            useOtsu,
            out _,
            out _,
            out effectiveTypeCode,
            out contractMode,
            out error);
    }

    /// <summary>
    /// 当算子中的 Type / UseOtsu 使用了可读枚举名（如 "BinaryInv"、"Otsu"、"0|Binary (...)"）或 JsonElement 等表示时，
    /// 在不修改调用方原始 Operator 实例的前提下构建与 ImageInputRuntimeContractEvaluator 兼容的只读代理实例，
    /// 确保 OperatorBase 前置图像契约评估器按真实解析出的模式（Fixed/Otsu/Triangle）执行精确变体校验。
    /// </summary>
    public static Operator CreateEvaluatorCompatibleOperatorOrSelf(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryValidateNoDuplicateParameters(@operator, out _))
        {
            return @operator;
        }

        var rawType = FindRawParameterValue(@operator, "Type", out var hasType);
        var rawUseOtsu = FindRawParameterValue(@operator, "UseOtsu", out var hasUseOtsu);
        var hasTrimmedTypeOrUseOtsuName = @operator.Parameters.Any(p =>
            p is not null &&
            (p.Name.Trim().Equals("Type", StringComparison.OrdinalIgnoreCase) ||
             p.Name.Trim().Equals("UseOtsu", StringComparison.OrdinalIgnoreCase)) &&
            p.Name.Length != p.Name.Trim().Length);

        var typeAlreadyEvaluatorNative =
            !hasType ||
            rawType is null or int or (long and >= int.MinValue and <= int.MaxValue);
        var useOtsuAlreadyEvaluatorNative = !hasUseOtsu || rawUseOtsu is null or bool;
        if (!hasTrimmedTypeOrUseOtsuName && typeAlreadyEvaluatorNative && useOtsuAlreadyEvaluatorNative)
        {
            return @operator;
        }

        var normalizedType = DefaultTypeCode;
        if (hasType && !TryParseRawTypeCode(rawType, out normalizedType, out _))
        {
            return @operator;
        }

        var normalizedUseOtsu = DefaultUseOtsu;
        if (hasUseOtsu && !TryParseStrictBool(rawUseOtsu, DefaultUseOtsu, out normalizedUseOtsu))
        {
            return @operator;
        }

        var safeName = string.IsNullOrWhiteSpace(@operator.Name) ? "Threshold" : @operator.Name;
        var proxy = new Operator(
            @operator.Id,
            safeName,
            @operator.Type,
            @operator.Position.X,
            @operator.Position.Y);

        for (var i = 0; i < @operator.Parameters.Count; i++)
        {
            var param = @operator.Parameters[i];
            if (param is null)
            {
                continue;
            }

            if (param.Name.Trim().Equals("Type", StringComparison.OrdinalIgnoreCase))
            {
                var replacement = new Parameter(
                    param.Id,
                    "Type",
                    param.DisplayName,
                    param.Description,
                    "int",
                    defaultValue: param.DefaultValue,
                    minValue: param.MinValue,
                    maxValue: param.MaxValue,
                    isRequired: param.IsRequired,
                    options: param.Options);
                replacement.SetValue(normalizedType);
                proxy.AddParameter(replacement);
            }
            else if (param.Name.Trim().Equals("UseOtsu", StringComparison.OrdinalIgnoreCase))
            {
                var replacement = new Parameter(
                    param.Id,
                    "UseOtsu",
                    param.DisplayName,
                    param.Description,
                    "bool",
                    defaultValue: param.DefaultValue,
                    minValue: param.MinValue,
                    maxValue: param.MaxValue,
                    isRequired: param.IsRequired,
                    options: param.Options);
                replacement.SetValue(normalizedUseOtsu);
                proxy.AddParameter(replacement);
            }
            else
            {
                proxy.AddParameter(param);
            }
        }

        return proxy;
    }

    public static bool TryParseRawDoubleValue(object? raw, double defaultValue, out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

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
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case uint u32:
                value = u32;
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
            case long i64:
                value = i64;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s:
                return TryParseStrictDoubleString(s, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictDoubleString(je.GetString(), out value);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryParseRawBoolValue(object? raw, bool defaultValue, out bool value) =>
        TryParseStrictBool(raw, defaultValue, out value);

    public static bool TryParseRawTypeCode(
        object? raw,
        out int typeCode,
        out string error)
    {
        typeCode = DefaultTypeCode;
        error = string.Empty;

        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            typeCode = DefaultTypeCode;
            return true;
        }

        switch (raw)
        {
            case bool:
                error = "Parameter 'Type' cannot be a boolean value.";
                return false;
            case int i:
                typeCode = i;
                return true;
            case short s16:
                typeCode = s16;
                return true;
            case ushort u16:
                typeCode = u16;
                return true;
            case byte u8:
                typeCode = u8;
                return true;
            case sbyte s8:
                typeCode = s8;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                typeCode = (int)u32;
                return true;
            case long i64 when i64 is >= int.MinValue and <= int.MaxValue:
                typeCode = (int)i64;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                typeCode = (int)u64;
                return true;
            case double d when TryConvertExactIntegralDouble(d, out var di):
                typeCode = di;
                return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi):
                typeCode = fi;
                return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                typeCode = (int)dec;
                return true;
            case Enum enumVal when enumVal.GetType().Name is "ThresholdTypes" or nameof(ThresholdBaseKind) or nameof(ThresholdAutoMode):
                typeCode = Convert.ToInt32(enumVal, CultureInfo.InvariantCulture);
                return true;
            case string str:
                return TryParseTypeString(str, out typeCode, out error);
            case JsonElement je:
                return TryParseTypeJsonElement(je, out typeCode, out error);
            default:
                error = $"Parameter 'Type' has an unsupported value type '{raw.GetType().Name}'.";
                return false;
        }
    }

    public static bool TryResolveThresholdMode(
        int typeValue,
        bool useOtsu,
        out ThresholdBaseKind baseKind,
        out ThresholdAutoMode autoMode,
        out int effectiveTypeCode,
        out string contractMode,
        out string error)
    {
        baseKind = ThresholdBaseKind.Binary;
        autoMode = ThresholdAutoMode.None;
        effectiveTypeCode = DefaultTypeCode;
        contractMode = ModeFixed;
        error = string.Empty;

        if (typeValue < 0)
        {
            error = $"Unsupported threshold type value: {typeValue}.";
            return false;
        }

        var explicitAutomatic = typeValue & AutomaticMask;
        if (explicitAutomatic == AutomaticMask)
        {
            error = "Threshold type cannot combine Otsu and Triangle.";
            return false;
        }

        if (useOtsu && explicitAutomatic == TriangleFlag)
        {
            error = "UseOtsu cannot be combined with Triangle threshold type.";
            return false;
        }

        var baseType = typeValue & ~AutomaticMask;
        if (baseType is < (int)ThresholdBaseKind.Binary or > (int)ThresholdBaseKind.ToZeroInv)
        {
            error = $"Unsupported threshold type value: {typeValue}.";
            return false;
        }

        var automaticType = explicitAutomatic;
        if (useOtsu)
        {
            automaticType |= OtsuFlag;
        }

        if (automaticType == AutomaticMask)
        {
            error = "Threshold type cannot combine Otsu and Triangle.";
            return false;
        }

        if (automaticType != 0 &&
            baseType is not ((int)ThresholdBaseKind.Binary or (int)ThresholdBaseKind.BinaryInv))
        {
            error = "Otsu and Triangle require Binary or BinaryInv as the base threshold type.";
            return false;
        }

        baseKind = (ThresholdBaseKind)baseType;
        autoMode = (ThresholdAutoMode)automaticType;
        effectiveTypeCode = baseType | automaticType;
        contractMode = autoMode switch
        {
            ThresholdAutoMode.Otsu => ModeOtsu,
            ThresholdAutoMode.Triangle => ModeTriangle,
            _ => ModeFixed
        };
        return true;
    }

    public static string GetCanonicalBaseKindName(ThresholdBaseKind baseKind) =>
        baseKind switch
        {
            ThresholdBaseKind.Binary => "Binary",
            ThresholdBaseKind.BinaryInv => "BinaryInv",
            ThresholdBaseKind.Trunc => "Trunc",
            ThresholdBaseKind.ToZero => "ToZero",
            ThresholdBaseKind.ToZeroInv => "ToZeroInv",
            _ => baseKind.ToString()
        };

    public static bool TryValidateContractLayout(
        string depthName,
        int channels,
        string resolvedMode,
        out string failureCode,
        out string diagnostic)
    {
        failureCode = string.Empty;
        diagnostic = string.Empty;

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            diagnostic = $"Thresholding supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv16S or DepthCv32F or DepthCv64F))
        {
            failureCode = FailureCodeDepthUnsupported;
            diagnostic = $"Thresholding does not support input depth '{depthName}'.";
            return false;
        }

        switch (resolvedMode)
        {
            case ModeFixed:
                if (channels is 3 or 4 && depthName is DepthCv16S or DepthCv64F)
                {
                    failureCode = FailureCodeModeDepthUnsupported;
                    diagnostic = "The installed gray-conversion path does not admit these depth/channel combinations.";
                    return false;
                }

                return true;

            case ModeOtsu:
                if (depthName is not (DepthCv8U or DepthCv16U))
                {
                    failureCode = FailureCodeModeDepthUnsupported;
                    diagnostic = "Otsu is verified only for CV_8U and CV_16U.";
                    return false;
                }

                return true;

            case ModeTriangle:
                if (depthName != DepthCv8U)
                {
                    failureCode = FailureCodeModeDepthUnsupported;
                    diagnostic = "Triangle is verified only for CV_8U.";
                    return false;
                }

                return true;

            default:
                failureCode = "IMAGE_MODE_UNRESOLVED";
                diagnostic = $"No authoritative variant exists for resolved mode '{resolvedMode}'.";
                return false;
        }
    }

    public static bool TryValidateDynamicRange(
        string depthName,
        string resolvedMode,
        double threshold,
        double maxValue,
        out string diagnostic)
    {
        if (!IsValueInDepthDomain(threshold, depthName) || !IsValueInDepthDomain(maxValue, depthName))
        {
            var modeLabel = string.IsNullOrWhiteSpace(resolvedMode) ? ModeFixed : resolvedMode;
            diagnostic = string.Create(
                CultureInfo.InvariantCulture,
                $"Threshold={threshold}; MaxValue={maxValue}; AllowedDomain={DescribeDepthDomain(depthName)}; Mode={modeLabel}.");
            return false;
        }

        diagnostic = string.Empty;
        return true;
    }

    public static bool IsValueInDepthDomain(double value, string depthName)
    {
        if (!double.IsFinite(value))
        {
            return false;
        }

        return depthName switch
        {
            DepthCv8U => value is >= byte.MinValue and <= byte.MaxValue,
            DepthCv16U => value is >= ushort.MinValue and <= ushort.MaxValue,
            DepthCv16S => value is >= short.MinValue and <= short.MaxValue,
            DepthCv32F => value is >= -float.MaxValue and <= float.MaxValue && float.IsFinite((float)value),
            DepthCv64F => true,
            _ => false
        };
    }

    public static string DescribeDepthDomain(string depthName) =>
        depthName switch
        {
            DepthCv8U => "[0,255]",
            DepthCv16U => "[0,65535]",
            DepthCv16S => "[-32768,32767]",
            DepthCv32F => "[-3.4028235E+38,3.4028235E+38]",
            DepthCv64F => "AnyFiniteValue",
            _ => "Unsupported"
        };

    public static string ResolveColorConversionTag(int inputChannels) =>
        inputChannels switch
        {
            3 => ColorConversionBgrToGray,
            4 => ColorConversionBgraToGray,
            _ => ColorConversionNone
        };

    public static Dictionary<string, object> BuildOutputMetadata(
        double actualThreshold,
        string inputMatType,
        string outputMatType,
        int inputChannels,
        bool isOtsu)
    {
        var metadata = new Dictionary<string, object>
        {
            ["ActualThreshold"] = actualThreshold,
            ["InputMatType"] = inputMatType,
            ["OutputMatType"] = outputMatType,
            ["OutputDepthPolicy"] = OutputDepthPolicyValue,
            ["ColorConversion"] = ResolveColorConversionTag(inputChannels)
        };

        if (isOtsu)
        {
            metadata["OtsuThreshold"] = actualThreshold;
        }

        return metadata;
    }

    public static bool TryValidateFiniteFloat32(
        ReadOnlySpan<float> samples,
        out string error)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (!float.IsFinite(samples[i]))
            {
                error = $"{FailureCodeNonFiniteInput}: {NonFiniteInputDiagnostic}";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static bool TryValidateFiniteFloat64(
        ReadOnlySpan<double> samples,
        out string error)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (!double.IsFinite(samples[i]))
            {
                error = $"{FailureCodeNonFiniteInput}: {NonFiniteInputDiagnostic}";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 纯托管 8 位无符号图像大津最大类间方差（Otsu）阈值求解，严格对齐 OpenCV getThreshVal_Otsu_8u。
    /// </summary>
    public static double ComputeOtsuThreshold8U(ReadOnlySpan<byte> gray)
    {
        if (gray.IsEmpty)
        {
            return 0.0;
        }

        Span<int> hist = stackalloc int[256];
        hist.Clear();
        for (var i = 0; i < gray.Length; i++)
        {
            hist[gray[i]]++;
        }

        return ComputeOtsuFromHistogram(hist, gray.Length);
    }

    /// <summary>
    /// 纯托管 16 位无符号图像大津最大类间方差（Otsu）阈值求解，严格对齐 OpenCV getThreshVal_Otsu_16u。
    /// </summary>
    public static double ComputeOtsuThreshold16U(ReadOnlySpan<ushort> gray)
    {
        if (gray.IsEmpty)
        {
            return 0.0;
        }

        var hist = new int[ushort.MaxValue + 1];
        for (var i = 0; i < gray.Length; i++)
        {
            hist[gray[i]]++;
        }

        return ComputeOtsuFromHistogram(hist, gray.Length);
    }

    /// <summary>
    /// 纯托管 8 位无符号图像三角法（Triangle）自动阈值求解，严格对齐 OpenCV getThreshVal_Triangle_8u。
    /// </summary>
    public static double ComputeTriangleThreshold8U(ReadOnlySpan<byte> gray)
    {
        if (gray.IsEmpty)
        {
            return 0.0;
        }

        Span<int> hist = stackalloc int[256];
        hist.Clear();
        for (var i = 0; i < gray.Length; i++)
        {
            hist[gray[i]]++;
        }

        var leftBound = 0;
        for (var i = 0; i < 256; i++)
        {
            if (hist[i] > 0)
            {
                leftBound = i;
                break;
            }
        }

        if (leftBound > 0)
        {
            leftBound--;
        }

        var rightBound = 0;
        for (var i = 255; i > 0; i--)
        {
            if (hist[i] > 0)
            {
                rightBound = i;
                break;
            }
        }

        if (rightBound < 255)
        {
            rightBound++;
        }

        var maxVal = 0;
        var maxInd = 0;
        for (var i = 0; i < 256; i++)
        {
            if (hist[i] > maxVal)
            {
                maxVal = hist[i];
                maxInd = i;
            }
        }

        if (rightBound - leftBound <= 1)
        {
            return leftBound;
        }

        var isFlipped = false;
        if ((maxInd - leftBound) < (rightBound - maxInd))
        {
            isFlipped = true;
            var left = 0;
            var right = 255;
            while (left < right)
            {
                (hist[left], hist[right]) = (hist[right], hist[left]);
                left++;
                right--;
            }

            leftBound = 255 - rightBound;
            maxInd = 255 - maxInd;
        }

        if (maxInd <= leftBound)
        {
            return isFlipped ? (255 - leftBound) : leftBound;
        }

        double nx = maxVal;
        double ny = leftBound - maxInd;
        var norm = Math.Sqrt((nx * nx) + (ny * ny));
        if (!double.IsFinite(norm) || norm <= 0.0)
        {
            return isFlipped ? (255 - leftBound) : leftBound;
        }

        nx /= norm;
        ny /= norm;
        var baseOffset = nx * leftBound;

        var thresh = leftBound;
        var maxDist = 0.0;
        for (var i = leftBound + 1; i <= maxInd; i++)
        {
            var tempDist = (nx * i) + (ny * hist[i]) - baseOffset;
            if (tempDist > maxDist)
            {
                maxDist = tempDist;
                thresh = i;
            }
        }

        thresh--;
        if (isFlipped)
        {
            thresh = 255 - thresh;
        }

        return thresh;
    }

    public static bool TryApply8U(
        ReadOnlySpan<byte> gray,
        ThresholdSettings settings,
        out ThresholdAppliedResult<byte> result,
        out string error)
    {
        result = default;
        if (!TryValidateContractLayout(DepthCv8U, 1, settings.ContractMode, out var code, out var diag))
        {
            error = $"{code}: {diag}";
            return false;
        }

        if (!TryValidateDynamicRange(DepthCv8U, settings.ContractMode, settings.Threshold, settings.MaxValue, out var rangeDiag))
        {
            error = $"{FailureCodeDynamicRangeUndefined}: {rangeDiag}";
            return false;
        }

        var actualThreshold = settings.AutoMode switch
        {
            ThresholdAutoMode.Otsu => ComputeOtsuThreshold8U(gray),
            ThresholdAutoMode.Triangle => ComputeTriangleThreshold8U(gray),
            _ => settings.Threshold
        };

        var ithresh = (int)Math.Floor(actualThreshold);
        var imax = SaturateToByte(settings.MaxValue);
        var truncVal = SaturateToByte(ithresh);
        var dst = new byte[gray.Length];

        for (var i = 0; i < gray.Length; i++)
        {
            var srcVal = gray[i];
            dst[i] = settings.BaseKind switch
            {
                ThresholdBaseKind.Binary => srcVal > ithresh ? imax : (byte)0,
                ThresholdBaseKind.BinaryInv => srcVal > ithresh ? (byte)0 : imax,
                ThresholdBaseKind.Trunc => srcVal > ithresh ? truncVal : srcVal,
                ThresholdBaseKind.ToZero => srcVal > ithresh ? srcVal : (byte)0,
                ThresholdBaseKind.ToZeroInv => srcVal > ithresh ? (byte)0 : srcVal,
                _ => (byte)0
            };
        }

        result = new ThresholdAppliedResult<byte>(dst, actualThreshold);
        error = string.Empty;
        return true;
    }

    public static bool TryApply16U(
        ReadOnlySpan<ushort> gray,
        ThresholdSettings settings,
        out ThresholdAppliedResult<ushort> result,
        out string error)
    {
        result = default;
        if (!TryValidateContractLayout(DepthCv16U, 1, settings.ContractMode, out var code, out var diag))
        {
            error = $"{code}: {diag}";
            return false;
        }

        if (!TryValidateDynamicRange(DepthCv16U, settings.ContractMode, settings.Threshold, settings.MaxValue, out var rangeDiag))
        {
            error = $"{FailureCodeDynamicRangeUndefined}: {rangeDiag}";
            return false;
        }

        var actualThreshold = settings.AutoMode switch
        {
            ThresholdAutoMode.Otsu => ComputeOtsuThreshold16U(gray),
            _ => settings.Threshold
        };

        var ithresh = (int)Math.Floor(actualThreshold);
        var imax = SaturateToUInt16(settings.MaxValue);
        var truncVal = SaturateToUInt16(ithresh);
        var dst = new ushort[gray.Length];

        for (var i = 0; i < gray.Length; i++)
        {
            var srcVal = gray[i];
            dst[i] = settings.BaseKind switch
            {
                ThresholdBaseKind.Binary => srcVal > ithresh ? imax : (ushort)0,
                ThresholdBaseKind.BinaryInv => srcVal > ithresh ? (ushort)0 : imax,
                ThresholdBaseKind.Trunc => srcVal > ithresh ? truncVal : srcVal,
                ThresholdBaseKind.ToZero => srcVal > ithresh ? srcVal : (ushort)0,
                ThresholdBaseKind.ToZeroInv => srcVal > ithresh ? (ushort)0 : srcVal,
                _ => (ushort)0
            };
        }

        result = new ThresholdAppliedResult<ushort>(dst, actualThreshold);
        error = string.Empty;
        return true;
    }

    public static bool TryApply16S(
        ReadOnlySpan<short> gray,
        ThresholdSettings settings,
        out ThresholdAppliedResult<short> result,
        out string error)
    {
        result = default;
        if (!TryValidateContractLayout(DepthCv16S, 1, settings.ContractMode, out var code, out var diag))
        {
            error = $"{code}: {diag}";
            return false;
        }

        if (!TryValidateDynamicRange(DepthCv16S, settings.ContractMode, settings.Threshold, settings.MaxValue, out var rangeDiag))
        {
            error = $"{FailureCodeDynamicRangeUndefined}: {rangeDiag}";
            return false;
        }

        var ithresh = (int)Math.Floor(settings.Threshold);
        var imax = SaturateToInt16(settings.MaxValue);
        var truncVal = SaturateToInt16(ithresh);
        var dst = new short[gray.Length];

        for (var i = 0; i < gray.Length; i++)
        {
            var srcVal = gray[i];
            dst[i] = settings.BaseKind switch
            {
                ThresholdBaseKind.Binary => srcVal > ithresh ? imax : (short)0,
                ThresholdBaseKind.BinaryInv => srcVal > ithresh ? (short)0 : imax,
                ThresholdBaseKind.Trunc => srcVal > ithresh ? truncVal : srcVal,
                ThresholdBaseKind.ToZero => srcVal > ithresh ? srcVal : (short)0,
                ThresholdBaseKind.ToZeroInv => srcVal > ithresh ? (short)0 : srcVal,
                _ => (short)0
            };
        }

        result = new ThresholdAppliedResult<short>(dst, settings.Threshold);
        error = string.Empty;
        return true;
    }

    public static bool TryApply32F(
        ReadOnlySpan<float> gray,
        ThresholdSettings settings,
        out ThresholdAppliedResult<float> result,
        out string error)
    {
        result = default;
        if (!TryValidateContractLayout(DepthCv32F, 1, settings.ContractMode, out var code, out var diag))
        {
            error = $"{code}: {diag}";
            return false;
        }

        if (!TryValidateDynamicRange(DepthCv32F, settings.ContractMode, settings.Threshold, settings.MaxValue, out var rangeDiag))
        {
            error = $"{FailureCodeDynamicRangeUndefined}: {rangeDiag}";
            return false;
        }

        if (!TryValidateFiniteFloat32(gray, out error))
        {
            return false;
        }

        var threshF = (float)settings.Threshold;
        var maxValF = (float)settings.MaxValue;
        var dst = new float[gray.Length];

        for (var i = 0; i < gray.Length; i++)
        {
            var srcVal = gray[i];
            var outVal = settings.BaseKind switch
            {
                ThresholdBaseKind.Binary => srcVal > threshF ? maxValF : 0.0f,
                ThresholdBaseKind.BinaryInv => srcVal > threshF ? 0.0f : maxValF,
                ThresholdBaseKind.Trunc => srcVal > threshF ? threshF : srcVal,
                ThresholdBaseKind.ToZero => srcVal > threshF ? srcVal : 0.0f,
                ThresholdBaseKind.ToZeroInv => srcVal > threshF ? 0.0f : srcVal,
                _ => 0.0f
            };

            if (!float.IsFinite(outVal))
            {
                error = $"{FailureCodeNonFiniteOutput}: {NonFiniteOutputDiagnostic}";
                return false;
            }

            dst[i] = outVal;
        }

        result = new ThresholdAppliedResult<float>(dst, threshF);
        error = string.Empty;
        return true;
    }

    public static bool TryApply64F(
        ReadOnlySpan<double> gray,
        ThresholdSettings settings,
        out ThresholdAppliedResult<double> result,
        out string error)
    {
        result = default;
        if (!TryValidateContractLayout(DepthCv64F, 1, settings.ContractMode, out var code, out var diag))
        {
            error = $"{code}: {diag}";
            return false;
        }

        if (!TryValidateDynamicRange(DepthCv64F, settings.ContractMode, settings.Threshold, settings.MaxValue, out var rangeDiag))
        {
            error = $"{FailureCodeDynamicRangeUndefined}: {rangeDiag}";
            return false;
        }

        if (!TryValidateFiniteFloat64(gray, out error))
        {
            return false;
        }

        var threshD = settings.Threshold;
        var maxValD = settings.MaxValue;
        var dst = new double[gray.Length];

        for (var i = 0; i < gray.Length; i++)
        {
            var srcVal = gray[i];
            var outVal = settings.BaseKind switch
            {
                ThresholdBaseKind.Binary => srcVal > threshD ? maxValD : 0.0,
                ThresholdBaseKind.BinaryInv => srcVal > threshD ? 0.0 : maxValD,
                ThresholdBaseKind.Trunc => srcVal > threshD ? threshD : srcVal,
                ThresholdBaseKind.ToZero => srcVal > threshD ? srcVal : 0.0,
                ThresholdBaseKind.ToZeroInv => srcVal > threshD ? 0.0 : srcVal,
                _ => 0.0
            };

            if (!double.IsFinite(outVal))
            {
                error = $"{FailureCodeNonFiniteOutput}: {NonFiniteOutputDiagnostic}";
                return false;
            }

            dst[i] = outVal;
        }

        result = new ThresholdAppliedResult<double>(dst, threshD);
        error = string.Empty;
        return true;
    }

    private static double ComputeOtsuFromHistogram(ReadOnlySpan<int> hist, int totalCount)
    {
        if (totalCount <= 0)
        {
            return 0.0;
        }

        var scale = 1.0 / totalCount;
        var mu = 0.0;
        for (var i = 0; i < hist.Length; i++)
        {
            if (hist[i] != 0)
            {
                mu += i * (double)hist[i];
            }
        }

        mu *= scale;

        const double fltEpsilon = 1.1920928955078125e-7; // IEEE-754 FLT_EPSILON
        var mu1 = 0.0;
        var q1 = 0.0;
        var maxSigma = 0.0;
        var maxVal = 0.0;

        for (var i = 0; i < hist.Length; i++)
        {
            var pI = hist[i] * scale;
            mu1 *= q1;
            q1 += pI;
            var q2 = 1.0 - q1;

            if (Math.Min(q1, q2) < fltEpsilon || Math.Max(q1, q2) > (1.0 - fltEpsilon))
            {
                continue;
            }

            mu1 = (mu1 + (i * pI)) / q1;
            var mu2 = (mu - (q1 * mu1)) / q2;
            var diff = mu1 - mu2;
            var sigma = q1 * q2 * diff * diff;
            if (sigma > maxSigma)
            {
                maxSigma = sigma;
                maxVal = i;
            }
        }

        return maxVal;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        error = string.Empty;
        if (@operator.Parameters is null || @operator.Parameters.Count <= 1)
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < @operator.Parameters.Count; i++)
        {
            var param = @operator.Parameters[i];
            if (param is null || string.IsNullOrWhiteSpace(param.Name))
            {
                continue;
            }

            var trimmedName = param.Name.Trim();
            if (!seen.Add(trimmedName))
            {
                error = $"Duplicate parameter '{trimmedName}' (case-insensitive) is not allowed.";
                return false;
            }
        }

        return true;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName, out bool found)
    {
        if (@operator.Parameters != null)
        {
            for (var i = 0; i < @operator.Parameters.Count; i++)
            {
                var param = @operator.Parameters[i];
                if (param != null && param.Name.Trim().Equals(paramName, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    return param.Value;
                }
            }
        }

        found = false;
        return null;
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName, out var found);
        if (!found)
        {
            value = defaultValue;
            return true;
        }

        return TryParseRawDoubleValue(raw, defaultValue, out value);
    }

    private static bool TryParseStrictDoubleString(string? text, out double value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = double.NaN;
            return false;
        }

        if (!double.TryParse(text.Trim(), StrictFloatNumberStyles, CultureInfo.InvariantCulture, out value))
        {
            value = double.NaN;
            return false;
        }

        return double.IsFinite(value);
    }

    private static bool TryParseStrictBool(object? raw, bool defaultValue, out bool value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseBoolString(je.GetString(), out value);
            case string s:
                return TryParseBoolString(s, out value);
            default:
                value = false;
                return false;
        }
    }

    private static bool TryParseBoolString(string? text, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        return false;
    }

    private static bool TryParseTypeJsonElement(JsonElement element, out int typeCode, out string error)
    {
        typeCode = DefaultTypeCode;
        error = string.Empty;

        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                if (element.TryGetInt32(out var ji))
                {
                    typeCode = ji;
                    return true;
                }

                if (element.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi))
                {
                    typeCode = jdi;
                    return true;
                }

                error = $"Unsupported threshold type value: {element.GetRawText()}.";
                return false;

            case JsonValueKind.String:
                return TryParseTypeString(element.GetString(), out typeCode, out error);

            case JsonValueKind.True:
            case JsonValueKind.False:
                error = "Parameter 'Type' cannot be a boolean value.";
                return false;

            default:
                error = $"Parameter 'Type' has an unsupported JSON kind '{element.ValueKind}'.";
                return false;
        }
    }

    private static bool TryParseTypeString(string? raw, out int typeCode, out string error)
    {
        typeCode = DefaultTypeCode;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Parameter 'Type' cannot be empty or whitespace.";
            return false;
        }

        var trimmed = raw.Trim();

        for (var i = 0; i < DeclaredOptionMappings.Length; i++)
        {
            if (trimmed.Equals(DeclaredOptionMappings[i].OptionText, StringComparison.OrdinalIgnoreCase))
            {
                typeCode = DeclaredOptionMappings[i].Code;
                return true;
            }
        }

        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedInt))
        {
            typeCode = parsedInt;
            return true;
        }

        if (TryParseSingleThresholdToken(trimmed, out var singleCode, out _))
        {
            typeCode = singleCode;
            return true;
        }

        if (trimmed.Contains('|', StringComparison.Ordinal))
        {
            var parts = trimmed.Split('|');
            if (parts.Length < 2)
            {
                error = $"Unsupported threshold type value: '{trimmed}'.";
                return false;
            }

            var combinedMask = 0;
            var seenBaseCount = 0;
            var seenAutoMask = 0;
            for (var i = 0; i < parts.Length; i++)
            {
                var token = parts[i].Trim();
                if (token.Length == 0 || !TryParseAtomicThresholdFlag(token, out var flagCode, out var isBaseToken))
                {
                    error = $"Unsupported threshold type value: '{trimmed}'.";
                    return false;
                }

                if (isBaseToken)
                {
                    seenBaseCount++;
                    if (seenBaseCount > 1)
                    {
                        error = "Threshold type cannot combine multiple base threshold modes.";
                        return false;
                    }
                }
                else
                {
                    if ((seenAutoMask & flagCode) != 0)
                    {
                        error = $"Duplicate automatic threshold flag in '{trimmed}'.";
                        return false;
                    }

                    seenAutoMask |= flagCode;
                }

                combinedMask |= flagCode;
            }

            typeCode = combinedMask;
            return true;
        }

        error = $"Unsupported threshold type value: '{trimmed}'.";
        return false;
    }

    private static bool TryParseAtomicThresholdFlag(string token, out int flagCode, out bool isBaseToken)
    {
        if (TryParseSingleThresholdToken(token, out flagCode, out isBaseToken))
        {
            return true;
        }

        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var numericFlag))
        {
            switch (numericFlag)
            {
                case 0:
                case 1:
                case 2:
                case 3:
                case 4:
                    flagCode = numericFlag;
                    isBaseToken = true;
                    return true;
                case 8:
                case 16:
                    flagCode = numericFlag;
                    isBaseToken = false;
                    return true;
            }
        }

        flagCode = 0;
        isBaseToken = false;
        return false;
    }

    private static bool TryParseSingleThresholdToken(string token, out int flagCode, out bool isBaseToken)
    {
        if (token.Equals("Binary", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_BINARY", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdBaseKind.Binary;
            isBaseToken = true;
            return true;
        }

        if (token.Equals("BinaryInv", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("Binary_Inv", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("Binary Inv", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_BINARY_INV", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdBaseKind.BinaryInv;
            isBaseToken = true;
            return true;
        }

        if (token.Equals("Trunc", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_TRUNC", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdBaseKind.Trunc;
            isBaseToken = true;
            return true;
        }

        if (token.Equals("ToZero", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("To_Zero", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("To Zero", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_TOZERO", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdBaseKind.ToZero;
            isBaseToken = true;
            return true;
        }

        if (token.Equals("ToZeroInv", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("To_Zero_Inv", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("To Zero Inv", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_TOZERO_INV", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdBaseKind.ToZeroInv;
            isBaseToken = true;
            return true;
        }

        if (token.Equals("Otsu", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_OTSU", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdAutoMode.Otsu;
            isBaseToken = false;
            return true;
        }

        if (token.Equals("Triangle", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("THRESH_TRIANGLE", StringComparison.OrdinalIgnoreCase))
        {
            flagCode = (int)ThresholdAutoMode.Triangle;
            isBaseToken = false;
            return true;
        }

        flagCode = 0;
        isBaseToken = false;
        return false;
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

    private static byte SaturateToByte(double value)
    {
        var rounded = Math.Round(value, MidpointRounding.ToEven);
        return (byte)Math.Clamp(rounded, byte.MinValue, byte.MaxValue);
    }

    private static ushort SaturateToUInt16(double value)
    {
        var rounded = Math.Round(value, MidpointRounding.ToEven);
        return (ushort)Math.Clamp(rounded, ushort.MinValue, ushort.MaxValue);
    }

    private static short SaturateToInt16(double value)
    {
        var rounded = Math.Round(value, MidpointRounding.ToEven);
        return (short)Math.Clamp(rounded, short.MinValue, short.MaxValue);
    }
}
