using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct RobotPoseFormatParameters(
    string TemplateMode,
    string CustomTemplate,
    int Precision,
    string FailureReplyTemplate,
    string RequestRawText,
    string SeqDelimiter,
    int SeqTokenIndex,
    string PoseMode = RobotPoseFormatCore.DefaultPoseMode,
    bool RequireSeq = true,
    double? FixedZ = null,
    double? FixedRx = null,
    double? FixedRy = null,
    double? FixedRz = null);

public readonly record struct RobotPoseFormatResult(
    string FormattedText,
    string Seq,
    bool IsSuccess);

/// <summary>
/// 通用工业机器人 6D 位姿格式化纯托管核心（零外部依赖）。
/// 支持 CSV / JSON / Custom 报文模板、固定小数精度、Seq 透传或从原始触发报文提取，
/// 并确保定位失败时输出安全 NG 报文且透传 Seq 防止旧帧复用。
/// </summary>
public static class RobotPoseFormatCore
{
    public const string IsSuccessPortName = "IsSuccess";
    public const string SeqPortName = "Seq";
    public const string RequestRawTextPortName = "RequestRawText";
    public const string XPortName = "X";
    public const string YPortName = "Y";
    public const string ZPortName = "Z";
    public const string RxPortName = "Rx";
    public const string RyPortName = "Ry";
    public const string RzPortName = "Rz";

    public const string DefaultTemplateMode = "CSV";
    public const string DefaultPoseMode = "Pose6D";
    public const string Planar2DPoseMode = "Planar2D";
    public const string DefaultCustomTemplate = "{Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz}";
    public const int DefaultPrecision = 3;
    public const int MinPrecision = 0;
    public const int MaxPrecision = 6;
    public const string DefaultFailureReplyTemplate = "{Seq},NG,0,0,0,0,0,0";
    public const string DefaultSeqDelimiter = ",";
    public const int DefaultSeqTokenIndex = 1;

    public static readonly string[] DeclaredInputNames =
    [
        IsSuccessPortName,
        SeqPortName,
        RequestRawTextPortName,
        XPortName,
        YPortName,
        ZPortName,
        RxPortName,
        RyPortName,
        RzPortName
    ];

    private static readonly string[] ValidTemplateModes = ["CSV", "JSON", "Custom"];
    private static readonly string[] ValidPoseModes = [DefaultPoseMode, Planar2DPoseMode];

    private static readonly Regex TemplatePlaceholderPattern = new(
        @"\{(?<key>Seq|Status|IsSuccess|X|Y|Z|Rx|Ry|Rz)(?::(?<format>[^}]+))?\}",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputNames, out error);
    }

    public static bool TryParseParameters(Operator? @operator, out RobotPoseFormatParameters parameters, out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var rawMode = NormalizeEnumOption(GetStringParameter(@operator, "TemplateMode", DefaultTemplateMode));
        var matchedMode = ValidTemplateModes.FirstOrDefault(
            m => string.Equals(m, rawMode, StringComparison.OrdinalIgnoreCase));
        if (matchedMode is null)
        {
            error = $"TemplateMode 必须是以下之一: {string.Join(", ", ValidTemplateModes)}";
            return false;
        }

        var rawPoseMode = NormalizeEnumOption(GetStringParameter(@operator, "PoseMode", DefaultPoseMode));
        var matchedPoseMode = ValidPoseModes.FirstOrDefault(
            m => string.Equals(m, rawPoseMode, StringComparison.OrdinalIgnoreCase));
        if (matchedPoseMode is null)
        {
            error = $"PoseMode 必须是以下之一: {string.Join(", ", ValidPoseModes)}";
            return false;
        }

        if (!TryGetBoolParameter(@operator, "RequireSeq", defaultValue: true, out var requireSeq))
        {
            error = "RequireSeq 必须是布尔值。";
            return false;
        }

        if (!TryGetOptionalDoubleParameter(@operator, "FixedZ", out var fixedZ, out error) ||
            !TryGetOptionalDoubleParameter(@operator, "FixedRx", out var fixedRx, out error) ||
            !TryGetOptionalDoubleParameter(@operator, "FixedRy", out var fixedRy, out error) ||
            !TryGetOptionalDoubleParameter(@operator, "FixedRz", out var fixedRz, out error))
        {
            return false;
        }

        var customTemplate = GetStringParameter(@operator, "CustomTemplate", DefaultCustomTemplate);
        if (matchedMode == "Custom" && string.IsNullOrWhiteSpace(customTemplate))
        {
            error = "TemplateMode 为 Custom 时，CustomTemplate 不能为空。";
            return false;
        }

        if (!TryGetIntParameter(@operator, "Precision", DefaultPrecision, out var precision) ||
            precision < MinPrecision || precision > MaxPrecision)
        {
            error = $"Precision 必须是 {MinPrecision}..{MaxPrecision} 之间的整数。";
            return false;
        }

        var failureTemplate = GetStringParameter(@operator, "FailureReplyTemplate", DefaultFailureReplyTemplate);
        if (string.IsNullOrWhiteSpace(failureTemplate))
        {
            error = "FailureReplyTemplate 不能为空，必须配置定位失败安全应答报文模板。";
            return false;
        }

        var requestRawText = GetStringParameter(@operator, "RequestRawText", string.Empty);
        var seqDelimiter = GetStringParameter(@operator, "SeqDelimiter", DefaultSeqDelimiter);
        if (string.IsNullOrEmpty(seqDelimiter))
        {
            seqDelimiter = DefaultSeqDelimiter;
        }

        if (!TryGetIntParameter(@operator, "SeqTokenIndex", DefaultSeqTokenIndex, out var seqTokenIndex) ||
            seqTokenIndex < 0 || seqTokenIndex > 64)
        {
            error = "SeqTokenIndex 必须是 0..64 之间的整数。";
            return false;
        }

        parameters = new RobotPoseFormatParameters(
            matchedMode,
            customTemplate,
            precision,
            failureTemplate,
            requestRawText,
            seqDelimiter,
            seqTokenIndex,
            matchedPoseMode,
            requireSeq,
            fixedZ,
            fixedRx,
            fixedRy,
            fixedRz);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryFormat(
        in RobotPoseFormatParameters parameters,
        IReadOnlyDictionary<string, object>? inputs,
        out RobotPoseFormatResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (inputs is null)
        {
            error = "RobotPoseFormat 算子需要输入上下文。";
            return false;
        }

        if (!TryResolveSeq(parameters, inputs, out var seq, out error))
        {
            return false;
        }

        var isSuccess = false;
        if (inputs.TryGetValue(IsSuccessPortName, out var rawIsSuccess) && rawIsSuccess is not null)
        {
            if (!OperatorValueConverter.TryParseIndustrialBoolean(rawIsSuccess, out isSuccess))
            {
                error = "输入端口 IsSuccess 无法解析为布尔值。";
                return false;
            }
        }

        if (!isSuccess)
        {
            if (!TryRenderTemplate(
                    parameters.FailureReplyTemplate,
                    seq,
                    status: "NG",
                    isSuccess: false,
                    0, 0, 0, 0, 0, 0,
                    parameters.Precision,
                    out var failureText,
                    out error))
            {
                return false;
            }

            result = new RobotPoseFormatResult(failureText, seq, false);
            return true;
        }

        if (!TryResolveValidatedAxes(
                parameters,
                inputs,
                out var x,
                out var y,
                out var z,
                out var rx,
                out var ry,
                out var rz,
                out error))
        {
            return false;
        }

        string formattedText;
        switch (parameters.TemplateMode)
        {
            case "CSV":
                if (!TryRenderTemplate(
                        "{Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz}",
                        seq,
                        status: "OK",
                        isSuccess: true,
                        x, y, z, rx, ry, rz,
                        parameters.Precision,
                        out formattedText,
                        out error))
                {
                    return false;
                }
                break;

            case "JSON":
                var payload = new
                {
                    seq,
                    status = "OK",
                    isSuccess = true,
                    x = Math.Round(x, parameters.Precision, MidpointRounding.AwayFromZero),
                    y = Math.Round(y, parameters.Precision, MidpointRounding.AwayFromZero),
                    z = Math.Round(z, parameters.Precision, MidpointRounding.AwayFromZero),
                    rx = Math.Round(rx, parameters.Precision, MidpointRounding.AwayFromZero),
                    ry = Math.Round(ry, parameters.Precision, MidpointRounding.AwayFromZero),
                    rz = Math.Round(rz, parameters.Precision, MidpointRounding.AwayFromZero)
                };
                formattedText = JsonSerializer.Serialize(payload);
                break;

            case "Custom":
                if (!TryRenderTemplate(
                        parameters.CustomTemplate,
                        seq,
                        status: "OK",
                        isSuccess: true,
                        x, y, z, rx, ry, rz,
                        parameters.Precision,
                        out formattedText,
                        out error))
                {
                    return false;
                }
                break;

            default:
                error = $"不支持的 TemplateMode: {parameters.TemplateMode}";
                return false;
        }

        result = new RobotPoseFormatResult(formattedText, seq, true);
        return true;
    }

    private static bool TryResolveSeq(
        in RobotPoseFormatParameters parameters,
        IReadOnlyDictionary<string, object> inputs,
        out string seq,
        out string error)
    {
        seq = string.Empty;
        error = string.Empty;

        if (inputs.TryGetValue(SeqPortName, out var rawSeq) && rawSeq is not null)
        {
            var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawSeq);
            var text = unwrapped switch
            {
                null => string.Empty,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
                _ => unwrapped.ToString() ?? string.Empty
            };

            text = text.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                seq = text;
                return true;
            }
        }

        var rawRequest = string.Empty;
        if (inputs.TryGetValue(RequestRawTextPortName, out var rawRequestObj) && rawRequestObj is not null)
        {
            rawRequest = OperatorScalarInputHelper.UnwrapJsonScalar(rawRequestObj)?.ToString() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(rawRequest))
        {
            rawRequest = parameters.RequestRawText;
        }

        if (string.IsNullOrWhiteSpace(rawRequest))
        {
            if (parameters.RequireSeq)
            {
                error = "缺少有效请求序号 Seq，已阻止输出无序号机器人引导报文（请连接 Seq 或 RequestRawText，或仅在无序号协议下关闭 RequireSeq）。";
                return false;
            }

            return true;
        }

        var trimmedRequest = rawRequest.Trim('\r', '\n', ' ', '\t');
        var tokens = trimmedRequest.Split(parameters.SeqDelimiter, StringSplitOptions.None);
        if (parameters.SeqTokenIndex < 0 || parameters.SeqTokenIndex >= tokens.Length)
        {
            error = $"无法从请求报文 '{trimmedRequest}' 按分隔符 '{parameters.SeqDelimiter}' 提取索引 {parameters.SeqTokenIndex} 的 Seq（共 {tokens.Length} 段）。";
            return false;
        }

        seq = tokens[parameters.SeqTokenIndex].Trim();
        if (parameters.RequireSeq && string.IsNullOrEmpty(seq))
        {
            error = $"从请求报文 '{trimmedRequest}' 索引 {parameters.SeqTokenIndex} 提取的 Seq 为空，已阻止输出无序号机器人引导报文。";
            return false;
        }

        return true;
    }

    private static bool TryResolveValidatedAxes(
        in RobotPoseFormatParameters parameters, IReadOnlyDictionary<string, object> inputs,
        out double x, out double y, out double z, out double rx, out double ry, out double rz, out string error)
    {
        x = y = z = rx = ry = rz = 0.0;
        error = string.Empty;
        if (!TryReadAxisInput(inputs, XPortName, out var hasX, out x, out error) ||
            !TryReadAxisInput(inputs, YPortName, out var hasY, out y, out error) ||
            !TryReadAxisInput(inputs, ZPortName, out var hasZ, out z, out error) ||
            !TryReadAxisInput(inputs, RxPortName, out var hasRx, out rx, out error) ||
            !TryReadAxisInput(inputs, RyPortName, out var hasRy, out ry, out error) ||
            !TryReadAxisInput(inputs, RzPortName, out var hasRz, out rz, out error))
            return false;

        var isPlanar2D = string.Equals(parameters.PoseMode, Planar2DPoseMode, StringComparison.OrdinalIgnoreCase);
        var referencedAxes = ResolveOutputAxisSet(parameters);
        var missing = new List<string>();
        if (!hasX) missing.Add(XPortName);
        if (!hasY) missing.Add(YPortName);

        if (!isPlanar2D)
        {
            if (!hasZ) missing.Add(ZPortName);
            if (!hasRx) missing.Add(RxPortName);
            if (!hasRy) missing.Add(RyPortName);
            if (!hasRz) missing.Add(RzPortName);
            if (missing.Count > 0)
            {
                error = $"Pose6D 引导模式下缺少必需位姿输入端口: {string.Join(", ", missing)}，已阻止输出默认零坐标 OK 报文（若为平面固定轴引导请切换 PoseMode=Planar2D 并显式配置固定轴值）。";
                return false;
            }
            return true;
        }

        ResolvePlanarOptionalAxis(ZPortName, hasZ, ref z, parameters.FixedZ, referencedAxes, missing);
        ResolvePlanarOptionalAxis(RxPortName, hasRx, ref rx, parameters.FixedRx, referencedAxes, missing);
        ResolvePlanarOptionalAxis(RyPortName, hasRy, ref ry, parameters.FixedRy, referencedAxes, missing);
        ResolvePlanarOptionalAxis(RzPortName, hasRz, ref rz, parameters.FixedRz, referencedAxes, missing);
        if (missing.Count > 0)
        {
            error = $"Planar2D 引导模式下缺少必需定位轴或固定轴配置: {string.Join(", ", missing)}，已阻止生成含未定义零值的 OK 报文。";
            return false;
        }
        return true;
    }

    private static void ResolvePlanarOptionalAxis(
        string portName, bool hasInput, ref double value, double? fixedValue,
        HashSet<string> referencedAxes, List<string> missingInputs)
    {
        if (hasInput) return;
        if (fixedValue.HasValue) { value = fixedValue.Value; return; }
        if (referencedAxes.Contains(portName)) missingInputs.Add($"{portName}(未连线且未配置 Fixed{portName})");
    }

    private static HashSet<string> ResolveOutputAxisSet(in RobotPoseFormatParameters parameters)
    {
        if (!string.Equals(parameters.TemplateMode, "Custom", StringComparison.OrdinalIgnoreCase))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { XPortName, YPortName, ZPortName, RxPortName, RyPortName, RzPortName };

        var axes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { XPortName, YPortName };
        foreach (Match match in TemplatePlaceholderPattern.Matches(parameters.CustomTemplate))
        {
            var key = match.Groups["key"].Value;
            if (key.Equals(ZPortName, StringComparison.OrdinalIgnoreCase) ||
                key.Equals(RxPortName, StringComparison.OrdinalIgnoreCase) ||
                key.Equals(RyPortName, StringComparison.OrdinalIgnoreCase) ||
                key.Equals(RzPortName, StringComparison.OrdinalIgnoreCase))
                axes.Add(key);
        }
        return axes;
    }

    private static bool TryReadAxisInput(
        IReadOnlyDictionary<string, object> inputs, string portName,
        out bool hasInput, out double value, out string error)
    {
        hasInput = false;
        value = 0.0;
        error = string.Empty;
        if (!inputs.TryGetValue(portName, out var raw) || raw is null) return true;
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
        if (unwrapped is null || (unwrapped is string s && string.IsNullOrWhiteSpace(s))) return true;
        if (!Calibration.Pose3DRotationMath.TryConvertFiniteDouble(unwrapped, out value))
        {
            error = $"输入端口 '{portName}' 必须是有限数值。";
            return false;
        }
        hasInput = true;
        return true;
    }

    private static bool TryRenderTemplate(
        string template, string seq, string status, bool isSuccess,
        double x, double y, double z, double rx, double ry, double rz,
        int precision, out string rendered, out string error)
    {
        error = string.Empty;
        var defaultFormat = $"F{precision}";
        string? formatError = null;
        rendered = TemplatePlaceholderPattern.Replace(template, match =>
        {
            if (formatError is not null) return match.Value;
            var key = match.Groups["key"].Value.ToLowerInvariant();
            var customFormat = match.Groups["format"].Success ? match.Groups["format"].Value : null;
            switch (key)
            {
                case "seq": return seq;
                case "status": return status;
                case "issuccess": return isSuccess ? "true" : "false";
                case "x" or "y" or "z" or "rx" or "ry" or "rz":
                    var val = key switch { "x" => x, "y" => y, "z" => z, "rx" => rx, "ry" => ry, _ => rz };
                    var fmt = string.IsNullOrEmpty(customFormat) ? defaultFormat : customFormat;
                    try { return val.ToString(fmt, CultureInfo.InvariantCulture); }
                    catch (FormatException ex) { formatError = $"无效的格式说明符 '{fmt}': {ex.Message}"; return match.Value; }
                default: return match.Value;
            }
        });
        if (formatError is not null) { rendered = string.Empty; error = formatError; return false; }
        return true;
    }

    private static string NormalizeEnumOption(string raw)
    {
        var trimmed = raw.Trim();
        var sep = trimmed.IndexOf('|', StringComparison.Ordinal);
        return sep >= 0 ? trimmed[..sep].Trim() : trimmed;
    }

    private static object? FindUnwrappedParameterValue(Operator @operator, string name)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return parameter is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(parameter.GetValue());
    }

    private static bool TryGetBoolParameter(Operator @operator, string name, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = FindUnwrappedParameterValue(@operator, name);
        if (raw is null || (raw is string text && string.IsNullOrWhiteSpace(text))) return true;
        return OperatorValueConverter.TryParseIndustrialBoolean(raw, out value);
    }

    private static bool TryGetOptionalDoubleParameter(Operator @operator, string name, out double? value, out string error)
    {
        value = null;
        error = string.Empty;
        var raw = FindUnwrappedParameterValue(@operator, name);
        if (raw is null || (raw is string text && string.IsNullOrWhiteSpace(text))) return true;
        if (!Calibration.Pose3DRotationMath.TryConvertFiniteDouble(raw, out var parsed))
        {
            error = $"参数 '{name}' 必须是有限数值或留空。";
            return false;
        }
        value = parsed;
        return true;
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }

    private static bool TryGetIntParameter(Operator @operator, string name, int defaultValue, out int value)
    {
        value = defaultValue;
        var raw = FindUnwrappedParameterValue(@operator, name);
        switch (raw)
        {
            case null: return true;
            case int i: value = i; return true;
            case long l when l >= int.MinValue && l <= int.MaxValue: value = (int)l; return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed): value = parsed; return true;
            default: return false;
        }
    }
}
