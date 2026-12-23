using System.Globalization;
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

    public const string ModeParamName = "Mode";
    public const string TemplateParamName = "Template";
    public const string SeparatorParamName = "Separator";
    public const string DateFormatParamName = "DateFormat";

    public const string DefaultMode = "Template";
    public const string DefaultTemplate = "Result is {0} and {1}";
    public const string DefaultSeparator = "";
    public const string DefaultDateFormat = "yyyy-MM-dd HH:mm:ss";

    public static readonly string[] DeclaredInputNames = [Arg1PortName, Arg2PortName];
    private static readonly string[] ValidModes = ["Template", "Join", "Date"];

    /// <summary>
    /// 仅对声明的输入端口（Arg1、Arg2）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未声明扩展键（如 FlowExecutionService 注入的 Template/Mode/Separator 等参数），绝不误拒或混入输出。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var renames = new List<(string OldKey, string CanonicalKey, object Value)>();

        foreach (var canonical in DeclaredInputNames)
        {
            string? matchedKey = null;
            object? matchedValue = null;

            foreach (var kvp in inputs)
            {
                if (!string.Equals(kvp.Key, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"输入字典中存在大小写重复冲突的端口键 '{canonical}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                    return false;
                }

                matchedKey = kvp.Key;
                matchedValue = kvp.Value;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonical, StringComparison.Ordinal))
            {
                renames.Add((matchedKey, canonical, matchedValue!));
            }
        }

        foreach (var (oldKey, canonicalKey, value) in renames)
        {
            inputs.Remove(oldKey);
            inputs[canonicalKey] = value;
        }

        return true;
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
                result = FormatTemplate(parameters.Template, inputs);
                return true;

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
        if (string.IsNullOrEmpty(template))
        {
            return string.Concat(GetDeclaredInputValues(inputs));
        }

        var result = template;
        for (var index = 0; index < DeclaredInputNames.Length; index += 1)
        {
            var inputName = DeclaredInputNames[index];
            if (!inputs.TryGetValue(inputName, out var value))
            {
                continue;
            }

            var text = FormatValueInvariant(value);
            result = result.Replace($"{{{index}}}", text, StringComparison.Ordinal);
            result = result.Replace($"{{{inputName}}}", text, StringComparison.Ordinal);
        }

        return result;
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
        value switch
        {
            null => string.Empty,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty
        };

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
