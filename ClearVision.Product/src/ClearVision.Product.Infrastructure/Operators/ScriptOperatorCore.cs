using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 脚本算子纯托管核心（零 OpenCvSharp / 零 DataTable.Compute 依赖）。
/// </summary>
public static class ScriptOperatorCore
{
    public const string UnsupportedLanguageCode = "SCRIPT_LANGUAGE_UNSUPPORTED";
    public const string InvalidLanguageCode = "SCRIPT_LANGUAGE_INVALID";
    public const string InvalidAssignmentCode = "SCRIPT_ASSIGNMENT_INVALID";
    public const string UnresolvedVariableCode = "SCRIPT_VARIABLE_UNRESOLVED";
    public const string UnsupportedFunctionCode = "SCRIPT_FUNCTION_UNSUPPORTED";
    public const string InvalidExpressionCode = "SCRIPT_EXPRESSION_INVALID";

    public const string ScriptLanguageParamName = "ScriptLanguage";
    public const string CodeParamName = "Code";
    public const string TimeoutParamName = "Timeout";

    public const string SupportedLanguage = "CSharpExpression";
    public const int DefaultTimeoutMs = 5000;
    public const int MinTimeoutMs = 1;
    public const int MaxTimeoutMs = 120000;

    /// <summary>
    /// 表达式解析与求值的最大嵌套深度（防止深层括号/一元链触发 StackOverflowException）。
    /// </summary>
    public const int MaxExpressionDepth = 64;

    /// <summary>
    /// 单次脚本允许的最大语句条数。
    /// </summary>
    public const int MaxStatements = 256;

    /// <summary>
    /// 单条表达式允许的最大词法单元数量。
    /// </summary>
    public const int MaxTokensPerExpression = 1024;

    public const string Input1PortName = "Input1";
    public const string Input2PortName = "Input2";
    public const string Input3PortName = "Input3";
    public const string Input4PortName = "Input4";
    public const string Output1PortName = "Output1";
    public const string Output2PortName = "Output2";

    private static readonly string[] DeclaredInputPorts =
    [
        Input1PortName,
        Input2PortName,
        Input3PortName,
        Input4PortName
    ];

    private static readonly Regex AssignmentTargetPattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> NonFiniteLiterals = new(
        ["NaN", "Infinity"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 已解析的脚本算子参数。
    /// </summary>
    public readonly record struct ScriptParameters(string ScriptLanguage, string Code, int TimeoutMs);

    /// <summary>
    /// 仅对声明的输入端口（Input1~Input4）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入），绝不克隆输入字典。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        foreach (var canonicalName in DeclaredInputPorts)
        {
            string? matchedKey = null;
            object? matchedValue = null;

            foreach (var kvp in inputs)
            {
                if (!string.Equals(kvp.Key, canonicalName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                    return false;
                }

                matchedKey = kvp.Key;
                matchedValue = kvp.Value;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonicalName, StringComparison.Ordinal))
            {
                inputs.Remove(matchedKey);
                inputs[canonicalName] = matchedValue!;
            }
        }

        return true;
    }

    /// <summary>
    /// 校验并解析算子参数（严格整数解析 Timeout，拒绝越界/非整数/bool/浮点/千分位，不做静默夹紧）。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out ScriptParameters parameters,
        out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var languageParam = FindParameter(@operator, ScriptLanguageParamName);
        var language = languageParam is null
            ? SupportedLanguage
            : languageParam.GetValue() as string ?? Convert.ToString(languageParam.GetValue(), CultureInfo.InvariantCulture) ?? string.Empty;

        if (!TryValidateLanguage(language, out var languageError))
        {
            error = languageError;
            return false;
        }

        var codeParam = FindParameter(@operator, CodeParamName);
        var rawCode = codeParam?.GetValue();
        var code = rawCode is null
            ? string.Empty
            : (rawCode as string ?? Convert.ToString(rawCode, CultureInfo.InvariantCulture) ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(code))
        {
            error = "Code cannot be empty";
            return false;
        }

        if (!TryParseTimeout(FindParameter(@operator, TimeoutParamName), out var timeoutMs, out var timeoutError))
        {
            error = timeoutError;
            return false;
        }

        parameters = new ScriptParameters(language, code, timeoutMs);
        return true;
    }

    /// <summary>
    /// 校验语言模式，仅精确支持 CSharpExpression。
    /// </summary>
    public static bool TryValidateLanguage(string language, out string error)
    {
        if (string.Equals(language, SupportedLanguage, StringComparison.Ordinal))
        {
            error = string.Empty;
            return true;
        }

        error = string.Equals(language, "CSharpScript", StringComparison.OrdinalIgnoreCase)
            ? $"{UnsupportedLanguageCode}: CSharpScript is not supported; use CSharpExpression."
            : $"{InvalidLanguageCode}: ScriptLanguage must be exactly CSharpExpression.";
        return false;
    }

    /// <summary>
    /// 静态校验算子参数与全部表达式语法/标识符/深度约束（不因 Input 默认值触发除零误杀）。
    /// </summary>
    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        if (!TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return ValidationResult.Invalid(paramError);
        }

        if (!TryExecuteInternal(
                parameters,
                inputs: null,
                defaultNumericValue: 1d,
                isValidation: true,
                out _,
                out var executionError,
                CancellationToken.None))
        {
            return ValidationResult.Invalid(executionError);
        }

        return ValidationResult.Valid();
    }

    /// <summary>
    /// 在隔离的变量上下文中执行脚本（仅绑定 Input1~Input4 及脚本局部赋值变量）。
    /// </summary>
    public static bool TryExecute(
        ScriptParameters parameters,
        Dictionary<string, object>? inputs,
        out Dictionary<string, object> outputs,
        out string error,
        CancellationToken cancellationToken)
    {
        return TryExecuteInternal(
            parameters,
            inputs,
            defaultNumericValue: 0d,
            isValidation: false,
            out outputs,
            out error,
            cancellationToken);
    }

    private static bool TryExecuteInternal(
        ScriptParameters parameters,
        Dictionary<string, object>? inputs,
        double defaultNumericValue,
        bool isValidation,
        out Dictionary<string, object> outputs,
        out string error,
        CancellationToken cancellationToken)
    {
        outputs = new Dictionary<string, object>();
        error = string.Empty;

        var statements = SplitStatements(parameters.Code);
        if (statements.Count == 0)
        {
            error = $"{InvalidExpressionCode}: Code does not contain an expression.";
            return false;
        }

        if (statements.Count > MaxStatements)
        {
            error = $"{InvalidExpressionCode}: Statement count ({statements.Count}) exceeds maximum allowed ({MaxStatements}).";
            return false;
        }

        if (!TryBuildContext(inputs, defaultNumericValue, isValidation, out var context, out error))
        {
            return false;
        }

        object? output1 = null;
        object? output2 = null;

        foreach (var raw in statements)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var statement = NormalizeStatement(raw);
            if (string.IsNullOrWhiteSpace(statement))
            {
                continue;
            }

            var assignment = ParseAssignment(statement);
            if (!assignment.IsValid)
            {
                error = $"{InvalidAssignmentCode}: Assignment targets must be identifiers and assignments must include an expression.";
                return false;
            }

            if (!TryEvaluateExpression(
                    assignment.Expression,
                    context,
                    isValidation,
                    out var value,
                    out error,
                    cancellationToken))
            {
                return false;
            }

            if (!TryValidateFiniteOutput(value, out error))
            {
                return false;
            }

            if (assignment.HasAssignment)
            {
                if (assignment.Target.Equals(Output1PortName, StringComparison.OrdinalIgnoreCase))
                {
                    output1 = value;
                }
                else if (assignment.Target.Equals(Output2PortName, StringComparison.OrdinalIgnoreCase))
                {
                    output2 = value;
                }
                else
                {
                    context[assignment.Target] = value!;
                }
            }
            else
            {
                output1 = value;
            }
        }

        if (!TryValidateFiniteOutput(output1, out error) || !TryValidateFiniteOutput(output2, out error))
        {
            return false;
        }

        outputs = new Dictionary<string, object>
        {
            [Output1PortName] = output1 ?? string.Empty,
            [Output2PortName] = output2 ?? string.Empty
        };

        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string name)
    {
        return @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParseTimeout(Parameter? param, out int timeoutMs, out string error)
    {
        timeoutMs = DefaultTimeoutMs;
        error = string.Empty;

        if (param is null)
        {
            return true;
        }

        var raw = UnwrapJsonElement(param.GetValue());
        if (raw is null || raw is bool)
        {
            error = $"参数 '{TimeoutParamName}' 必须是 [{MinTimeoutMs}, {MaxTimeoutMs}] 范围内的整数。";
            return false;
        }

        switch (raw)
        {
            case int i:
                timeoutMs = i;
                break;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                timeoutMs = (int)l;
                break;
            case short s:
                timeoutMs = s;
                break;
            case byte b:
                timeoutMs = b;
                break;
            case sbyte sb:
                timeoutMs = sb;
                break;
            case ushort us:
                timeoutMs = us;
                break;
            case uint ui when ui <= int.MaxValue:
                timeoutMs = (int)ui;
                break;
            case ulong ul when ul <= int.MaxValue:
                timeoutMs = (int)ul;
                break;
            case string str when int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                timeoutMs = parsed;
                break;
            default:
                error = $"参数 '{TimeoutParamName}' 必须是 [{MinTimeoutMs}, {MaxTimeoutMs}] 范围内的有效整数（拒绝浮点、布尔、千分位或非法字符串）。";
                return false;
        }

        if (timeoutMs < MinTimeoutMs || timeoutMs > MaxTimeoutMs)
        {
            error = $"参数 '{TimeoutParamName}' 必须在 [{MinTimeoutMs}, {MaxTimeoutMs}] 范围内（当前值：{timeoutMs}）。";
            return false;
        }

        return true;
    }

    /// <summary>
    /// 仅读取已声明的 Input1~Input4 端口构建隔离上下文，禁止脚本访问框架注入的参数键。
    /// </summary>
    private static object? UnwrapJsonElement(object? raw)
    {
        if (raw is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<JsonElement>(out var wrappedElement))
            {
                raw = wrappedElement;
            }
            else if (jsonValue.TryGetValue<bool>(out var jb))
            {
                return jb;
            }
            else if (jsonValue.TryGetValue<double>(out var jd))
            {
                return jd;
            }
            else if (jsonValue.TryGetValue<float>(out var jf))
            {
                return jf;
            }
            else if (jsonValue.TryGetValue<decimal>(out var jm))
            {
                return jm;
            }
            else if (jsonValue.TryGetValue<int>(out var ji))
            {
                return ji;
            }
            else if (jsonValue.TryGetValue<long>(out var jl))
            {
                return jl;
            }
            else if (jsonValue.TryGetValue<uint>(out var jui))
            {
                return jui;
            }
            else if (jsonValue.TryGetValue<ulong>(out var jul))
            {
                return jul;
            }
            else if (jsonValue.TryGetValue<short>(out var jsh))
            {
                return jsh;
            }
            else if (jsonValue.TryGetValue<ushort>(out var jush))
            {
                return jush;
            }
            else if (jsonValue.TryGetValue<byte>(out var jby))
            {
                return jby;
            }
            else if (jsonValue.TryGetValue<sbyte>(out var jsb))
            {
                return jsb;
            }
            else if (jsonValue.TryGetValue<string>(out var js))
            {
                return js;
            }
            else
            {
                return raw;
            }
        }

        if (raw is not JsonElement je)
        {
            return raw;
        }

        return je.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => je.GetString(),
            JsonValueKind.Number when je.TryGetInt64(out var l) => l is >= int.MinValue and <= int.MaxValue ? (int)l : l,
            JsonValueKind.Number when je.TryGetDouble(out var d) => d,
            _ => raw
        };
    }

    private sealed class ValidationAnyValue
    {
        public static readonly ValidationAnyValue Instance = new();
        private ValidationAnyValue() { }
    }

    private sealed class ValidationNumericValue
    {
        public static readonly ValidationNumericValue Instance = new();
        private ValidationNumericValue() { }
    }

    private static bool IsValidationBoolean(object? value) =>
        value is bool or ValidationAnyValue;

    private static bool IsValidationNumeric(object? value) =>
        value is ValidationAnyValue or ValidationNumericValue || TryConvertStrictDouble(value, out _);

    private static bool TryBuildContext(
        Dictionary<string, object>? inputs,
        double defaultNumericValue,
        bool isValidation,
        out Dictionary<string, object> context,
        out string error)
    {
        context = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        foreach (var portName in DeclaredInputPorts)
        {
            var rawValue = inputs is not null && inputs.TryGetValue(portName, out var candidate)
                ? UnwrapJsonElement(candidate)
                : null;

            if (rawValue is not null)
            {
                if (rawValue is double d && !double.IsFinite(d))
                {
                    error = $"{InvalidExpressionCode}: Input '{portName}' contains non-finite value ({d}).";
                    return false;
                }

                if (rawValue is float f && !float.IsFinite(f))
                {
                    error = $"{InvalidExpressionCode}: Input '{portName}' contains non-finite value ({f}).";
                    return false;
                }

                context[portName] = rawValue;
            }
            else
            {
                context[portName] = isValidation ? ValidationAnyValue.Instance : defaultNumericValue;
            }
        }

        return true;
    }

    private static bool TryValidateFiniteOutput(object? value, out string error)
    {
        error = string.Empty;
        if (value is double d && !double.IsFinite(d))
        {
            error = $"{InvalidExpressionCode}: Computed result is not finite ({d}).";
            return false;
        }

        if (value is float f && !float.IsFinite(f))
        {
            error = $"{InvalidExpressionCode}: Computed result is not finite ({f}).";
            return false;
        }

        return true;
    }

    private static List<string> SplitStatements(string code)
    {
        var statements = new List<string>();
        var start = 0;
        char quote = '\0';

        for (var i = 0; i < code.Length; i++)
        {
            var ch = code[i];
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
                continue;
            }

            if (ch is ';' or '\n' or '\r')
            {
                var segment = code[start..i].Trim();
                if (!string.IsNullOrWhiteSpace(segment))
                {
                    statements.Add(segment);
                }

                start = i + 1;
            }
        }

        if (start < code.Length)
        {
            var tail = code[start..].Trim();
            if (!string.IsNullOrWhiteSpace(tail))
            {
                statements.Add(tail);
            }
        }

        return statements;
    }

    private static string NormalizeStatement(string statement)
    {
        var trimmed = statement.Trim();
        if (trimmed.StartsWith("return ", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed[7..].Trim();
        }

        return trimmed;
    }

    private static AssignmentParseResult ParseAssignment(string statement)
    {
        var assignmentIndex = FindAssignmentIndex(statement);
        if (assignmentIndex < 0)
        {
            return new AssignmentParseResult(false, true, string.Empty, statement);
        }

        var target = statement[..assignmentIndex].Trim();
        var expression = statement[(assignmentIndex + 1)..].Trim();
        var isValid = AssignmentTargetPattern.IsMatch(target) && !string.IsNullOrWhiteSpace(expression);
        return new AssignmentParseResult(true, isValid, target, expression);
    }

    private static int FindAssignmentIndex(string statement)
    {
        char quote = '\0';
        for (var index = 0; index < statement.Length; index++)
        {
            var ch = statement[index];
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
                continue;
            }

            if (ch != '=')
            {
                continue;
            }

            var previous = index > 0 ? statement[index - 1] : '\0';
            var next = index + 1 < statement.Length ? statement[index + 1] : '\0';
            if (previous is '<' or '>' or '!' or '=' || next == '=')
            {
                continue;
            }

            return index;
        }

        return -1;
    }

    private static bool TryEvaluateExpression(
        string expression,
        IReadOnlyDictionary<string, object> context,
        bool isValidation,
        out object? value,
        out string error,
        CancellationToken cancellationToken)
    {
        value = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(expression))
        {
            error = $"{InvalidExpressionCode}: Expression cannot be empty.";
            return false;
        }

        if (!TryTokenize(expression, out var tokens, out error, cancellationToken))
        {
            return false;
        }

        var evaluator = new ExpressionEvaluator(tokens, context, isValidation, cancellationToken);
        return evaluator.TryEvaluate(out value, out error);
    }

    private static bool TryTokenize(
        string text,
        out List<Token> tokens,
        out string error,
        CancellationToken cancellationToken)
    {
        tokens = new List<Token>();
        error = string.Empty;

        var i = 0;
        while (i < text.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ch = text[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (tokens.Count >= MaxTokensPerExpression)
            {
                error = $"{InvalidExpressionCode}: Expression exceeds maximum token count ({MaxTokensPerExpression}).";
                return false;
            }

            if (ch is '\'' or '"')
            {
                var quote = ch;
                var start = i + 1;
                i++;
                while (i < text.Length && text[i] != quote)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    i++;
                }

                if (i >= text.Length)
                {
                    error = $"{InvalidExpressionCode}: Unterminated string literal.";
                    return false;
                }

                tokens.Add(new Token(TokenKind.String, text[start..i], 0d));
                i++;
                continue;
            }

            if (char.IsDigit(ch) || (ch == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                var start = i;
                var hasDot = false;
                while (i < text.Length)
                {
                    var c = text[i];
                    if (char.IsDigit(c))
                    {
                        i++;
                    }
                    else if (c == '.' && !hasDot)
                    {
                        hasDot = true;
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (i < text.Length && text[i] is 'e' or 'E')
                {
                    i++;
                    if (i < text.Length && text[i] is '+' or '-')
                    {
                        i++;
                    }

                    var expStart = i;
                    while (i < text.Length && char.IsDigit(text[i]))
                    {
                        i++;
                    }

                    if (i == expStart)
                    {
                        error = $"{InvalidExpressionCode}: Invalid numeric literal '{text[start..i]}'.";
                        return false;
                    }
                }

                var rawNum = text[start..i];
                if (!double.TryParse(rawNum, NumberStyles.Float, CultureInfo.InvariantCulture, out var numericValue) ||
                    !double.IsFinite(numericValue))
                {
                    error = $"{InvalidExpressionCode}: Invalid or non-finite numeric literal '{rawNum}'.";
                    return false;
                }

                tokens.Add(new Token(TokenKind.Number, rawNum, numericValue));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                var ident = text[start..i];
                tokens.Add(new Token(TokenKind.Identifier, ident, 0d));
                continue;
            }

            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            switch (ch)
            {
                case '+':
                    tokens.Add(new Token(TokenKind.Plus, "+", 0d));
                    i++;
                    break;
                case '-':
                    tokens.Add(new Token(TokenKind.Minus, "-", 0d));
                    i++;
                    break;
                case '*':
                    tokens.Add(new Token(TokenKind.Star, "*", 0d));
                    i++;
                    break;
                case '/':
                    tokens.Add(new Token(TokenKind.Slash, "/", 0d));
                    i++;
                    break;
                case '%':
                    tokens.Add(new Token(TokenKind.Percent, "%", 0d));
                    i++;
                    break;
                case '(':
                    tokens.Add(new Token(TokenKind.LParen, "(", 0d));
                    i++;
                    break;
                case ')':
                    tokens.Add(new Token(TokenKind.RParen, ")", 0d));
                    i++;
                    break;
                case '.':
                    tokens.Add(new Token(TokenKind.Dot, ".", 0d));
                    i++;
                    break;
                case '=' when next == '=':
                    tokens.Add(new Token(TokenKind.Equal, "==", 0d));
                    i += 2;
                    break;
                case '=':
                    tokens.Add(new Token(TokenKind.Equal, "=", 0d));
                    i++;
                    break;
                case '!' when next == '=':
                    tokens.Add(new Token(TokenKind.NotEqual, "!=", 0d));
                    i += 2;
                    break;
                case '!':
                    tokens.Add(new Token(TokenKind.Not, "!", 0d));
                    i++;
                    break;
                case '<' when next == '>':
                    tokens.Add(new Token(TokenKind.NotEqual, "<>", 0d));
                    i += 2;
                    break;
                case '<' when next == '=':
                    tokens.Add(new Token(TokenKind.LessOrEqual, "<=", 0d));
                    i += 2;
                    break;
                case '<':
                    tokens.Add(new Token(TokenKind.Less, "<", 0d));
                    i++;
                    break;
                case '>' when next == '=':
                    tokens.Add(new Token(TokenKind.GreaterOrEqual, ">=", 0d));
                    i += 2;
                    break;
                case '>':
                    tokens.Add(new Token(TokenKind.Greater, ">", 0d));
                    i++;
                    break;
                case '&' when next == '&':
                    tokens.Add(new Token(TokenKind.And, "&&", 0d));
                    i += 2;
                    break;
                case '|' when next == '|':
                    tokens.Add(new Token(TokenKind.Or, "||", 0d));
                    i += 2;
                    break;
                default:
                    error = $"{InvalidExpressionCode}: Unexpected character '{ch}' in expression.";
                    return false;
            }
        }

        tokens.Add(new Token(TokenKind.End, string.Empty, 0d));
        return true;
    }

    private static bool TryConvertStrictDouble(object? raw, out double value)
    {
        value = 0d;
        if (raw is null || raw is bool)
        {
            return false;
        }

        switch (raw)
        {
            case double d:
                if (!double.IsFinite(d)) return false;
                value = d;
                return true;
            case float f:
                if (!float.IsFinite(f)) return false;
                value = f;
                return true;
            case decimal m:
                var md = (double)m;
                if (!double.IsFinite(md)) return false;
                value = md;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case int i:
                value = i;
                return true;
            case uint ui:
                value = ui;
                return true;
            case long l:
                value = l;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case string str:
                var trimmed = str.Trim();
                if (trimmed.Length == 0 ||
                    !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
                    !double.IsFinite(parsed))
                {
                    return false;
                }

                value = parsed;
                return true;
            default:
                return false;
        }
    }

    private sealed class ExpressionEvaluator
    {
        private readonly List<Token> _tokens;
        private readonly IReadOnlyDictionary<string, object> _context;
        private readonly bool _isValidation;
        private readonly CancellationToken _cancellationToken;
        private int _pos;
        private int _depth;

        public ExpressionEvaluator(
            List<Token> tokens,
            IReadOnlyDictionary<string, object> context,
            bool isValidation,
            CancellationToken cancellationToken)
        {
            _tokens = tokens;
            _context = context;
            _isValidation = isValidation;
            _cancellationToken = cancellationToken;
        }

        private Token Current => _pos < _tokens.Count ? _tokens[_pos] : _tokens[^1];

        public bool TryEvaluate(out object? value, out string error)
        {
            value = null;
            if (!TryParseOr(out value, out error))
            {
                return false;
            }

            if (Current.Kind != TokenKind.End)
            {
                error = $"{InvalidExpressionCode}: Unexpected token '{Current.Text}' in expression.";
                return false;
            }

            return true;
        }

        private bool TryEnterDepth(out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _depth++;
            if (_depth > MaxExpressionDepth)
            {
                error = $"{InvalidExpressionCode}: Expression nesting depth exceeds maximum allowed ({MaxExpressionDepth}).";
                return false;
            }

            error = string.Empty;
            return true;
        }

        private void ExitDepth()
        {
            _depth--;
        }

        private bool TryParseOr(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseAnd(out value, out error)) return false;

            while (IsOrOperator(Current))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _pos++;
                if (!TryParseAnd(out var right, out error)) return false;

                if (_isValidation && (value is ValidationAnyValue || right is ValidationAnyValue))
                {
                    if (!IsValidationBoolean(value) || !IsValidationBoolean(right))
                    {
                        error = $"{InvalidExpressionCode}: Logical 'or' requires boolean operands.";
                        return false;
                    }

                    value = true;
                    continue;
                }

                if (value is not bool leftBool || right is not bool rightBool)
                {
                    error = $"{InvalidExpressionCode}: Logical 'or' requires boolean operands.";
                    return false;
                }

                value = leftBool || rightBool;
            }

            return true;
        }

        private bool TryParseAnd(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseNot(out value, out error)) return false;

            while (IsAndOperator(Current))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _pos++;
                if (!TryParseNot(out var right, out error)) return false;

                if (_isValidation && (value is ValidationAnyValue || right is ValidationAnyValue))
                {
                    if (!IsValidationBoolean(value) || !IsValidationBoolean(right))
                    {
                        error = $"{InvalidExpressionCode}: Logical 'and' requires boolean operands.";
                        return false;
                    }

                    value = true;
                    continue;
                }

                if (value is not bool leftBool || right is not bool rightBool)
                {
                    error = $"{InvalidExpressionCode}: Logical 'and' requires boolean operands.";
                    return false;
                }

                value = leftBool && rightBool;
            }

            return true;
        }

        private bool TryParseNot(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (IsNotOperator(Current))
            {
                if (!TryEnterDepth(out error))
                {
                    value = null;
                    return false;
                }

                try
                {
                    _pos++;
                    if (!TryParseNot(out var operand, out error))
                    {
                        value = null;
                        return false;
                    }

                    if (_isValidation && operand is ValidationAnyValue)
                    {
                        value = true;
                        return true;
                    }

                    if (operand is not bool b)
                    {
                        value = null;
                        error = $"{InvalidExpressionCode}: Logical 'not' requires a boolean operand.";
                        return false;
                    }

                    value = !b;
                    return true;
                }
                finally
                {
                    ExitDepth();
                }
            }

            return TryParseComparison(out value, out error);
        }

        private bool TryParseComparison(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseAdditive(out value, out error)) return false;

            while (Current.Kind is TokenKind.Equal or TokenKind.NotEqual or
                   TokenKind.Less or TokenKind.LessOrEqual or
                   TokenKind.Greater or TokenKind.GreaterOrEqual)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var op = Current.Kind;
                _pos++;
                if (!TryParseAdditive(out var right, out error)) return false;

                if (!TryCompare(value, right, op, _isValidation, out var cmpResult, out error))
                {
                    return false;
                }

                value = cmpResult;
            }

            return true;
        }

        private bool TryParseAdditive(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseMultiplicative(out value, out error)) return false;

            while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var op = Current.Kind;
                _pos++;
                if (!TryParseMultiplicative(out var right, out error)) return false;

                if (_isValidation && (value is ValidationAnyValue or ValidationNumericValue || right is ValidationAnyValue or ValidationNumericValue))
                {
                    if (!IsValidationNumeric(value) || !IsValidationNumeric(right))
                    {
                        error = $"{InvalidExpressionCode}: Arithmetic operator '{(op == TokenKind.Plus ? "+" : "-")}' requires finite numeric operands.";
                        return false;
                    }

                    value = ValidationNumericValue.Instance;
                    continue;
                }

                if (!TryConvertStrictDouble(value, out var leftNum) ||
                    !TryConvertStrictDouble(right, out var rightNum))
                {
                    error = $"{InvalidExpressionCode}: Arithmetic operator '{(op == TokenKind.Plus ? "+" : "-")}' requires finite numeric operands.";
                    return false;
                }

                var result = op == TokenKind.Plus ? leftNum + rightNum : leftNum - rightNum;
                if (!double.IsFinite(result))
                {
                    error = $"{InvalidExpressionCode}: Arithmetic overflow or non-finite result.";
                    return false;
                }

                value = result;
            }

            return true;
        }

        private bool TryParseMultiplicative(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseUnary(out value, out error)) return false;

            while (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var op = Current.Kind;
                _pos++;
                if (!TryParseUnary(out var right, out error)) return false;

                if (_isValidation && (value is ValidationAnyValue or ValidationNumericValue || right is ValidationAnyValue or ValidationNumericValue))
                {
                    if (!IsValidationNumeric(value) || !IsValidationNumeric(right))
                    {
                        error = $"{InvalidExpressionCode}: Arithmetic operator requires finite numeric operands.";
                        return false;
                    }

                    if (op is TokenKind.Slash or TokenKind.Percent &&
                        right is not (ValidationAnyValue or ValidationNumericValue) &&
                        TryConvertStrictDouble(right, out var concreteDivisor) &&
                        concreteDivisor == 0.0)
                    {
                        error = op == TokenKind.Slash
                            ? $"{InvalidExpressionCode}: Division by zero is not allowed."
                            : $"{InvalidExpressionCode}: Modulo by zero is not allowed.";
                        return false;
                    }

                    value = ValidationNumericValue.Instance;
                    continue;
                }

                if (!TryConvertStrictDouble(value, out var leftNum) ||
                    !TryConvertStrictDouble(right, out var rightNum))
                {
                    error = $"{InvalidExpressionCode}: Arithmetic operator requires finite numeric operands.";
                    return false;
                }

                double result;
                if (op == TokenKind.Star)
                {
                    result = leftNum * rightNum;
                }
                else if (op == TokenKind.Slash)
                {
                    if (rightNum == 0.0)
                    {
                        error = $"{InvalidExpressionCode}: Division by zero is not allowed.";
                        return false;
                    }

                    result = leftNum / rightNum;
                }
                else
                {
                    if (rightNum == 0.0)
                    {
                        error = $"{InvalidExpressionCode}: Modulo by zero is not allowed.";
                        return false;
                    }

                    result = leftNum % rightNum;
                }

                if (!double.IsFinite(result))
                {
                    error = $"{InvalidExpressionCode}: Arithmetic overflow or non-finite result.";
                    return false;
                }

                value = result;
            }

            return true;
        }

        private bool TryParseUnary(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                if (!TryEnterDepth(out error))
                {
                    value = null;
                    return false;
                }

                try
                {
                    var op = Current.Kind;
                    _pos++;
                    if (!TryParseUnary(out var operand, out error))
                    {
                        value = null;
                        return false;
                    }

                    if (_isValidation && operand is ValidationAnyValue or ValidationNumericValue)
                    {
                        value = ValidationNumericValue.Instance;
                        return true;
                    }

                    if (!TryConvertStrictDouble(operand, out var num))
                    {
                        value = null;
                        error = $"{InvalidExpressionCode}: Unary '{(op == TokenKind.Plus ? "+" : "-")}' requires a finite numeric operand.";
                        return false;
                    }

                    var result = op == TokenKind.Minus ? -num : num;
                    if (!double.IsFinite(result))
                    {
                        value = null;
                        error = $"{InvalidExpressionCode}: Unary numeric result is not finite.";
                        return false;
                    }

                    value = result;
                    return true;
                }
                finally
                {
                    ExitDepth();
                }
            }

            return TryParsePrimary(out value, out error);
        }

        private bool TryParsePrimary(out object? value, out string error)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            value = null;
            error = string.Empty;
            var token = Current;
            switch (token.Kind)
            {
                case TokenKind.Number:
                    _pos++;
                    value = token.NumericValue;
                    return true;

                case TokenKind.String:
                    _pos++;
                    value = token.Text;
                    return true;

                case TokenKind.LParen:
                    if (!TryEnterDepth(out error)) return false;
                    try
                    {
                        _pos++;
                        if (!TryParseOr(out value, out error)) return false;
                        if (Current.Kind != TokenKind.RParen)
                        {
                            error = $"{InvalidExpressionCode}: Missing closing parenthesis ')'.";
                            return false;
                        }

                        _pos++;
                        return true;
                    }
                    finally
                    {
                        ExitDepth();
                    }

                case TokenKind.Identifier:
                    return TryParseIdentifier(token.Text, out value, out error);

                default:
                    error = $"{InvalidExpressionCode}: Expression syntax or operand types are invalid.";
                    return false;
            }
        }

        private bool TryParseIdentifier(string ident, out object? value, out string error)
        {
            value = null;
            error = string.Empty;
            _pos++;

            // 识别并拦截带点号成员调用（例如 Math.Sqrt(Input1)）
            var fullIdent = ident;
            while (Current.Kind == TokenKind.Dot)
            {
                _pos++;
                if (Current.Kind != TokenKind.Identifier)
                {
                    error = $"{InvalidExpressionCode}: Expected identifier after '.'.";
                    return false;
                }

                fullIdent = $"{fullIdent}.{Current.Text}";
                _pos++;
            }

            if (Current.Kind == TokenKind.LParen)
            {
                error = $"{UnsupportedFunctionCode}: Function calls are not supported by CSharpExpression.";
                return false;
            }

            if (fullIdent.Contains('.', StringComparison.Ordinal))
            {
                error = $"{UnresolvedVariableCode}: Variable '{fullIdent}' is not defined.";
                return false;
            }

            if (string.Equals(ident, "true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (string.Equals(ident, "false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            if (string.Equals(ident, "null", StringComparison.OrdinalIgnoreCase))
            {
                value = null;
                return true;
            }

            if (NonFiniteLiterals.Contains(ident))
            {
                error = $"{InvalidExpressionCode}: Non-finite literal '{ident}' is not allowed.";
                return false;
            }

            if (_context.TryGetValue(ident, out var contextValue))
            {
                value = contextValue;
                return true;
            }

            error = $"{UnresolvedVariableCode}: Variable '{ident}' is not defined.";
            return false;
        }

        private static bool IsOrOperator(Token token)
        {
            return token.Kind == TokenKind.Or ||
                   (token.Kind == TokenKind.Identifier && string.Equals(token.Text, "or", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsAndOperator(Token token)
        {
            return token.Kind == TokenKind.And ||
                   (token.Kind == TokenKind.Identifier && string.Equals(token.Text, "and", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsNotOperator(Token token)
        {
            return token.Kind == TokenKind.Not ||
                   (token.Kind == TokenKind.Identifier && string.Equals(token.Text, "not", StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryCompare(object? left, object? right, TokenKind op, bool isValidation, out bool result, out string error)
        {
            result = false;
            error = string.Empty;

            if (op is TokenKind.Equal or TokenKind.NotEqual)
            {
                if (isValidation && (left is ValidationAnyValue or ValidationNumericValue || right is ValidationAnyValue or ValidationNumericValue))
                {
                    if (left is ValidationNumericValue && right is not null && !IsValidationNumeric(right))
                    {
                        error = $"{InvalidExpressionCode}: Equality comparison operand types are incompatible.";
                        return false;
                    }

                    if (right is ValidationNumericValue && left is not null && !IsValidationNumeric(left))
                    {
                        error = $"{InvalidExpressionCode}: Equality comparison operand types are incompatible.";
                        return false;
                    }

                    result = true;
                    return true;
                }

                bool equal;
                if (left is null || right is null)
                {
                    equal = left is null && right is null;
                }
                else if (left is bool lb && right is bool rb)
                {
                    equal = lb == rb;
                }
                else if (left is string ls && right is string rs)
                {
                    equal = string.Equals(ls, rs, StringComparison.Ordinal);
                }
                else if (TryConvertStrictDouble(left, out var ln) && TryConvertStrictDouble(right, out var rn))
                {
                    equal = ln == rn;
                }
                else
                {
                    error = $"{InvalidExpressionCode}: Equality comparison operand types are incompatible.";
                    return false;
                }

                result = op == TokenKind.Equal ? equal : !equal;
                return true;
            }

            if (isValidation && (left is ValidationAnyValue or ValidationNumericValue || right is ValidationAnyValue or ValidationNumericValue))
            {
                if (!IsValidationNumeric(left) || !IsValidationNumeric(right))
                {
                    error = $"{InvalidExpressionCode}: Relational comparison requires finite numeric operands.";
                    return false;
                }

                result = true;
                return true;
            }

            if (!TryConvertStrictDouble(left, out var leftNum) || !TryConvertStrictDouble(right, out var rightNum))
            {
                error = $"{InvalidExpressionCode}: Relational comparison requires finite numeric operands.";
                return false;
            }

            result = op switch
            {
                TokenKind.Less => leftNum < rightNum,
                TokenKind.LessOrEqual => leftNum <= rightNum,
                TokenKind.Greater => leftNum > rightNum,
                TokenKind.GreaterOrEqual => leftNum >= rightNum,
                _ => false
            };
            return true;
        }
    }

    private enum TokenKind
    {
        End,
        Number,
        String,
        Identifier,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
        LParen,
        RParen,
        Dot,
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
        And,
        Or,
        Not
    }

    private readonly record struct Token(TokenKind Kind, string Text, double NumericValue);

    private readonly record struct AssignmentParseResult(
        bool HasAssignment,
        bool IsValid,
        string Target,
        string Expression);
}
