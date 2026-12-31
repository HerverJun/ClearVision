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
    int SeqTokenIndex);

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

        var rawMode = GetStringParameter(@operator, "TemplateMode", DefaultTemplateMode).Trim();
        var matchedMode = ValidTemplateModes.FirstOrDefault(
            m => string.Equals(m, rawMode, StringComparison.OrdinalIgnoreCase));
        if (matchedMode is null)
        {
            error = $"TemplateMode 必须是以下之一: {string.Join(", ", ValidTemplateModes)}";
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
            seqTokenIndex);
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

        if (!TryReadAxis(inputs, XPortName, out var x, out error) ||
            !TryReadAxis(inputs, YPortName, out var y, out error) ||
            !TryReadAxis(inputs, ZPortName, out var z, out error) ||
            !TryReadAxis(inputs, RxPortName, out var rx, out error) ||
            !TryReadAxis(inputs, RyPortName, out var ry, out error) ||
            !TryReadAxis(inputs, RzPortName, out var rz, out error))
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
        return true;
    }

    private static bool TryReadAxis(
        IReadOnlyDictionary<string, object> inputs,
        string portName,
        out double value,
        out string error)
    {
        value = 0.0;
        error = string.Empty;

        if (!inputs.TryGetValue(portName, out var raw) || raw is null)
        {
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
        if (unwrapped is null)
        {
            return true;
        }

        if (!Calibration.Pose3DRotationMath.TryConvertFiniteDouble(unwrapped, out value))
        {
            error = $"输入端口 '{portName}' 必须是有限数值。";
            return false;
        }

        return true;
    }

    private static bool TryRenderTemplate(
        string template,
        string seq,
        string status,
        bool isSuccess,
        double x,
        double y,
        double z,
        double rx,
        double ry,
        double rz,
        int precision,
        out string rendered,
        out string error)
    {
        error = string.Empty;
        var defaultFormat = $"F{precision}";
        string? formatError = null;

        rendered = TemplatePlaceholderPattern.Replace(template, match =>
        {
            if (formatError is not null)
            {
                return match.Value;
            }

            var key = match.Groups["key"].Value.ToLowerInvariant();
            var customFormat = match.Groups["format"].Success ? match.Groups["format"].Value : null;

            switch (key)
            {
                case "seq":
                    return seq;
                case "status":
                    return status;
                case "issuccess":
                    return isSuccess ? "true" : "false";
                case "x" or "y" or "z" or "rx" or "ry" or "rz":
                    var val = key switch
                    {
                        "x" => x,
                        "y" => y,
                        "z" => z,
                        "rx" => rx,
                        "ry" => ry,
                        _ => rz
                    };
                    var fmt = string.IsNullOrEmpty(customFormat) ? defaultFormat : customFormat;
                    try
                    {
                        return val.ToString(fmt, CultureInfo.InvariantCulture);
                    }
                    catch (FormatException ex)
                    {
                        formatError = $"无效的格式说明符 '{fmt}': {ex.Message}";
                        return match.Value;
                    }
                default:
                    return match.Value;
            }
        });

        if (formatError is not null)
        {
            rendered = string.Empty;
            error = formatError;
            return false;
        }

        return true;
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }

    private static bool TryGetIntParameter(Operator @operator, string name, int defaultValue, out int value)
    {
        value = defaultValue;
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            return true;
        }

        var raw = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.GetValue());
        switch (raw)
        {
            case null:
                return true;
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            default:
                return false;
        }
    }
}
