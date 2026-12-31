using System.Globalization;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 字符串格式化纯托管核心（零外部依赖）。
/// </summary>
public static class StringFormatCore
{
    public const string Arg1PortName = "Arg1";
    public const string Arg2PortName = "Arg2";
    public const string Arg3PortName = "Arg3";
    public const string Arg4PortName = "Arg4";

    public const string ModeParamName = "Mode";
    public const string TemplateParamName = "Template";
    public const string SeparatorParamName = "Separator";
    public const string DateFormatParamName = "DateFormat";

    public const string DefaultMode = "Template";
    public const string DefaultTemplate = "Result is {0} and {1}";
    public const string DefaultSeparator = "";
    public const string DefaultDateFormat = "yyyy-MM-dd HH:mm:ss";

    public static readonly string[] DeclaredInputNames = [Arg1PortName, Arg2PortName, Arg3PortName, Arg4PortName];
    private static readonly string[] ValidModes = ["Template", "Join", "Date"];

    private static readonly Regex TemplatePlaceholderPattern = new(
        @"\{(?<key>0|1|2|3|Arg1|Arg2|Arg3|Arg4)(?::(?<format>[^}]+))?\}",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// 仅对声明的输入端口（Arg1~Arg4）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未声明扩展键（如 FlowExecutionService 注入的 Template/Mode/Separator 等参数），绝不误拒或混入输出。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputNames, out error);
    }

    public static bool TryParseParameters(Operator? @operator, out StringFormatParameters parameters, out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var mode = GetStringParameter(@operator, ModeParamName, DefaultMode).Trim();
        if (!ValidModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            error = $"Mode 必须是以下之一: {string.Join(", ", ValidModes)}";
            return false;
        }

        var template = GetStringParameter(@operator, TemplateParamName, DefaultTemplate);
        var separator = GetStringParameter(@operator, SeparatorParamName, DefaultSeparator);
        var dateFormat = GetStringParameter(@operator, DateFormatParamName, DefaultDateFormat);

        if (string.Equals(mode, "Date", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dateFormat))
        {
            try
            {
                _ = DateTime.UnixEpoch.ToString(dateFormat, CultureInfo.InvariantCulture);
            }
            catch (FormatException ex)
            {
                error = $"无效的 DateFormat '{dateFormat}': {ex.Message}";
                return false;
            }
        }

        parameters = new StringFormatParameters(mode.ToLowerInvariant(), template, separator, dateFormat);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryFormat(
        in StringFormatParameters parameters,
        IReadOnlyDictionary<string, object> inputs,
        DateTime now,
        out string result,
        out string error)
    {
        result = string.Empty;
        error = string.Empty;

        switch (parameters.NormalizedMode)
        {
            case "template":
                return TryFormatTemplate(parameters.Template, inputs, out result, out error);

            case "join":
                result = string.Join(parameters.Separator, GetDeclaredInputValues(inputs));
                return true;

            case "date":
                try
                {
                    result = now.ToString(parameters.DateFormat, CultureInfo.InvariantCulture);
                    return true;
                }
                catch (FormatException ex)
                {
                    error = $"无效的 DateFormat '{parameters.DateFormat}': {ex.Message}";
                    return false;
                }

            default:
                error = $"不支持的模式: {parameters.NormalizedMode}";
                return false;
        }
    }

    public static string FormatTemplate(string template, IReadOnlyDictionary<string, object> inputs)
    {
        if (!TryFormatTemplate(template, inputs, out var result, out var error))
        {
            throw new FormatException(error);
        }

        return result;
    }

    public static bool TryFormatTemplate(
        string template,
        IReadOnlyDictionary<string, object> inputs,
        out string result,
        out string error)
    {
        error = string.Empty;
        if (string.IsNullOrEmpty(template))
        {
            result = string.Concat(GetDeclaredInputValues(inputs));
            return true;
        }

        string? formatError = null;

        // 单次扫描替换，防止输入值自身包含 "{1}"/"{Arg2}" 时发生二次替换注入
        result = TemplatePlaceholderPattern.Replace(template, match =>
        {
            if (formatError is not null)
            {
                return match.Value;
            }

            var portName = match.Groups["key"].Value switch
            {
                "0" or "Arg1" => Arg1PortName,
                "1" or "Arg2" => Arg2PortName,
                "2" or "Arg3" => Arg3PortName,
                "3" or "Arg4" => Arg4PortName,
                _ => string.Empty
            };

            if (portName.Length == 0 || !inputs.TryGetValue(portName, out var value))
            {
                return match.Value;
            }

            var formatGroup = match.Groups["format"];
            var format = formatGroup.Success ? formatGroup.Value : null;
            if (!TryFormatValueInvariant(value, format, out var formatted, out var err))
            {
                formatError = err;
                return match.Value;
            }

            return formatted;
        });

        if (formatError is not null)
        {
            result = string.Empty;
            error = formatError;
            return false;
        }

        return true;
    }

    public static IEnumerable<string> GetDeclaredInputValues(IReadOnlyDictionary<string, object> inputs)
    {
        foreach (var inputName in DeclaredInputNames)
        {
            if (inputs.TryGetValue(inputName, out var value))
            {
                yield return FormatValueInvariant(value);
            }
        }
    }

    public static string FormatValueInvariant(object? value) =>
        TryFormatValueInvariant(value, null, out var formatted, out _) ? formatted : string.Empty;

    private static bool TryFormatValueInvariant(object? value, string? format, out string formatted, out string error)
    {
        error = string.Empty;
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(value);
        switch (unwrapped)
        {
            case null:
                formatted = string.Empty;
                return true;
            case IFormattable formattable:
                try
                {
                    formatted = formattable.ToString(string.IsNullOrEmpty(format) ? null : format, CultureInfo.InvariantCulture) ?? string.Empty;
                    return true;
                }
                catch (FormatException ex)
                {
                    formatted = string.Empty;
                    error = $"无效的格式说明符 '{format}': {ex.Message}";
                    return false;
                }
            default:
                formatted = unwrapped.ToString() ?? string.Empty;
                return true;
        }
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }
}

public readonly record struct StringFormatParameters(
    string NormalizedMode,
    string Template,
    string Separator,
    string DateFormat);
