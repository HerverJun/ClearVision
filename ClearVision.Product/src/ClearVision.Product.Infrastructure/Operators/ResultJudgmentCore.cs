using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum ResultJudgmentCondition
{
    Equal,
    NotEqual,
    GreaterThan,
    LessThan,
    GreaterOrEqual,
    LessOrEqual,
    Range
}

public sealed record ResultJudgmentParameters(
    string FieldName,
    ResultJudgmentCondition Condition,
    string ConditionName,
    string ExpectValue,
    string ExpectValueMin,
    string ExpectValueMax,
    double? ExpectNumeric,
    double? ExpectMinNumeric,
    double? ExpectMaxNumeric,
    double MinConfidence,
    double NumericAbsTolerance,
    double NumericRelTolerance);

public sealed record ResultJudgmentEvaluationResult(
    bool IsOk,
    string Condition,
    string Details,
    string ActualValueText)
{
    public Dictionary<string, object> ToOutputDictionary()
    {
        return new Dictionary<string, object>
        {
            ["JudgmentResult"] = IsOk ? "OK" : "NG",
            ["IsOk"] = IsOk,
            ["ConditionResult"] = IsOk,
            ["JudgmentValue"] = IsOk ? "1" : "0",
            ["Details"] = Details,
            ["Condition"] = Condition,
            ["ActualValue"] = ActualValueText
        };
    }
}

public static class ResultJudgmentCore
{
    public const string DefaultFieldName = "Value";
    public const double DefaultMinConfidence = 0.0;
    public const double DefaultNumericAbsTolerance = 1e-4;
    public const double DefaultNumericRelTolerance = 1e-6;
    public const double MaxNumericAbsTolerance = 1_000_000.0;

    private static readonly HashSet<string> KnownParameterNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "FieldName",
        "Condition",
        "ExpectValue",
        "ExpectValueMin",
        "ExpectValueMax",
        "MinConfidence",
        "NumericAbsTolerance",
        "NumericRelTolerance"
    };

    public static bool TryResolveParameters(
        Operator? @operator,
        out ResultJudgmentParameters parameters,
        out string errorMessage)
    {
        parameters = default!;
        if (@operator == null)
        {
            errorMessage = "Operator instance is null.";
            return false;
        }

        var paramMap = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        if (@operator.Parameters != null)
        {
            foreach (var param in @operator.Parameters)
            {
                if (param == null || string.IsNullOrWhiteSpace(param.Name))
                {
                    errorMessage = "Parameter name must not be empty.";
                    return false;
                }

                if (!KnownParameterNames.Contains(param.Name))
                {
                    errorMessage = $"Unknown parameter: {param.Name}";
                    return false;
                }

                if (!paramMap.TryAdd(param.Name, param))
                {
                    errorMessage = $"Duplicate parameter: {param.Name}";
                    return false;
                }
            }
        }

        var fieldName = DefaultFieldName;
        if (paramMap.TryGetValue("FieldName", out var fieldNameParam))
        {
            if (!TryExtractString(fieldNameParam.Value, out var rawFieldName))
            {
                errorMessage = "FieldName must be a string.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(rawFieldName))
            {
                fieldName = rawFieldName;
            }
        }

        var conditionRaw = "Equal";
        if (paramMap.TryGetValue("Condition", out var conditionParam))
        {
            if (!TryExtractString(conditionParam.Value, out var parsedConditionRaw))
            {
                errorMessage = "Condition must be a string.";
                return false;
            }

            conditionRaw = parsedConditionRaw;
        }

        if (!TryParseCondition(conditionRaw, out var condition))
        {
            errorMessage = $"Unsupported condition: {conditionRaw}";
            return false;
        }

        var minConfidence = DefaultMinConfidence;
        if (paramMap.TryGetValue("MinConfidence", out var minConfParam))
        {
            if (!TryParseDoubleInvariant(minConfParam.Value, out minConfidence))
            {
                errorMessage = "MinConfidence must be a finite number.";
                return false;
            }
        }

        if (minConfidence is < 0.0 or > 1.0)
        {
            errorMessage = "MinConfidence must be within [0, 1].";
            return false;
        }

        var absTol = DefaultNumericAbsTolerance;
        if (paramMap.TryGetValue("NumericAbsTolerance", out var absTolParam))
        {
            if (!TryParseDoubleInvariant(absTolParam.Value, out absTol))
            {
                errorMessage = "NumericAbsTolerance must be a finite number.";
                return false;
            }
        }

        if (absTol < 0.0 || absTol > MaxNumericAbsTolerance)
        {
            errorMessage = "NumericAbsTolerance must be within [0, 1000000].";
            return false;
        }

        var relTol = DefaultNumericRelTolerance;
        if (paramMap.TryGetValue("NumericRelTolerance", out var relTolParam))
        {
            if (!TryParseDoubleInvariant(relTolParam.Value, out relTol))
            {
                errorMessage = "NumericRelTolerance must be a finite number.";
                return false;
            }
        }

        if (relTol < 0.0 || relTol > 1.0)
        {
            errorMessage = "NumericRelTolerance must be within [0, 1].";
            return false;
        }

        var expectValue = string.Empty;
        var expectValueMin = string.Empty;
        var expectValueMax = string.Empty;
        double? expectNumeric = null;
        double? expectMinNumeric = null;
        double? expectMaxNumeric = null;

        if (condition == ResultJudgmentCondition.Range)
        {
            // Physically isolate ExpectValue in Range mode.
            if (!paramMap.TryGetValue("ExpectValueMin", out var minParam) ||
                !TryParseDoubleInvariant(minParam.Value, out var minVal))
            {
                errorMessage = "ExpectValueMin must be a finite number in Range mode.";
                return false;
            }

            if (!paramMap.TryGetValue("ExpectValueMax", out var maxParam) ||
                !TryParseDoubleInvariant(maxParam.Value, out var maxVal))
            {
                errorMessage = "ExpectValueMax must be a finite number in Range mode.";
                return false;
            }

            if (minVal > maxVal)
            {
                errorMessage = "ExpectValueMin must be less than or equal to ExpectValueMax.";
                return false;
            }

            expectValueMin = TryExtractString(minParam.Value, out var minStr) ? minStr : minVal.ToString(CultureInfo.InvariantCulture);
            expectValueMax = TryExtractString(maxParam.Value, out var maxStr) ? maxStr : maxVal.ToString(CultureInfo.InvariantCulture);
            expectMinNumeric = minVal;
            expectMaxNumeric = maxVal;
        }
        else
        {
            // Physically isolate ExpectValueMin and ExpectValueMax in non-Range modes.
            if (paramMap.TryGetValue("ExpectValue", out var expectParam))
            {
                if (!TryExtractString(expectParam.Value, out expectValue))
                {
                    errorMessage = "ExpectValue must be a scalar value.";
                    return false;
                }

                if (condition is ResultJudgmentCondition.GreaterThan
                    or ResultJudgmentCondition.LessThan
                    or ResultJudgmentCondition.GreaterOrEqual
                    or ResultJudgmentCondition.LessOrEqual)
                {
                    if (!TryParseDoubleInvariant(expectParam.Value, out var parsedExpect))
                    {
                        errorMessage = $"ExpectValue must be a finite number for condition {condition}.";
                        return false;
                    }

                    expectNumeric = parsedExpect;
                }
                else if (TryParseDoubleInvariant(expectParam.Value, out var parsedEqualNumeric))
                {
                    expectNumeric = parsedEqualNumeric;
                }
            }
            else if (condition is ResultJudgmentCondition.GreaterThan
                     or ResultJudgmentCondition.LessThan
                     or ResultJudgmentCondition.GreaterOrEqual
                     or ResultJudgmentCondition.LessOrEqual)
            {
                errorMessage = $"ExpectValue must be a finite number for condition {condition}.";
                return false;
            }
        }

        parameters = new ResultJudgmentParameters(
            FieldName: fieldName,
            Condition: condition,
            ConditionName: condition.ToString(),
            ExpectValue: expectValue,
            ExpectValueMin: expectValueMin,
            ExpectValueMax: expectValueMax,
            ExpectNumeric: expectNumeric,
            ExpectMinNumeric: expectMinNumeric,
            ExpectMaxNumeric: expectMaxNumeric,
            MinConfidence: minConfidence,
            NumericAbsTolerance: absTol,
            NumericRelTolerance: relTol);

        errorMessage = string.Empty;
        return true;
    }

    public static ResultJudgmentEvaluationResult Evaluate(
        ResultJudgmentParameters parameters,
        Dictionary<string, object>? inputs)
    {
        var actualValue = ResolveActualValue(inputs, parameters.FieldName);
        var actualValueText = FormatActualValue(actualValue);

        var (hasConfidenceInput, confidenceInput) = TryGetInputValue(inputs, "Confidence");
        if (hasConfidenceInput && confidenceInput != null)
        {
            if (IsNonFiniteFloatingPoint(confidenceInput) || IsNonFiniteNumericText(confidenceInput))
            {
                return new ResultJudgmentEvaluationResult(
                    IsOk: false,
                    Condition: "MinConfidenceGate",
                    Details: "Confidence is missing or invalid",
                    ActualValueText: actualValueText);
            }
        }

        if (parameters.MinConfidence > 0.0)
        {
            if (!TryParseDoubleInvariant(confidenceInput, out var confidence))
            {
                return new ResultJudgmentEvaluationResult(
                    IsOk: false,
                    Condition: "MinConfidenceGate",
                    Details: "Confidence is missing or invalid",
                    ActualValueText: actualValueText);
            }

            if (confidence < parameters.MinConfidence)
            {
                return new ResultJudgmentEvaluationResult(
                    IsOk: false,
                    Condition: "MinConfidenceGate",
                    Details: "Confidence below MinConfidence",
                    ActualValueText: actualValueText);
            }
        }
        else if (TryParseDoubleInvariant(confidenceInput, out var optionalConfidence) &&
                 optionalConfidence < parameters.MinConfidence)
        {
            return new ResultJudgmentEvaluationResult(
                IsOk: false,
                Condition: "MinConfidenceGate",
                Details: "Confidence below MinConfidence",
                ActualValueText: actualValueText);
        }

        var (isOk, details) = EvaluateCondition(actualValue, parameters);
        return new ResultJudgmentEvaluationResult(isOk, parameters.ConditionName, details, actualValueText);
    }

    public static (bool IsOk, string Details) EvaluateCondition(
        object? actualValue,
        ResultJudgmentParameters parameters)
    {
        actualValue = NormalizeInputValue(actualValue);
        if (actualValue == null)
        {
            return (false, "Actual value is missing.");
        }

        if (IsNonFiniteFloatingPoint(actualValue) || IsNonFiniteNumericText(actualValue))
        {
            return (false, "Actual value must be finite.");
        }

        var actualText = FormatActualValue(actualValue);
        var actualIsNumeric = TryParseDoubleInvariant(actualValue, out var actualNum);
        var expectIsNumeric = parameters.ExpectNumeric.HasValue;
        var expectNum = parameters.ExpectNumeric.GetValueOrDefault();

        switch (parameters.Condition)
        {
            case ResultJudgmentCondition.Equal:
                if (TryParseBoolean(actualValue, out var actualBooleanEqual) &&
                    TryParseBoolean(parameters.ExpectValue, out var expectedBooleanEqual))
                {
                    var ok = actualBooleanEqual == expectedBooleanEqual;
                    return (ok, $"{actualBooleanEqual} == {expectedBooleanEqual} => {ok}");
                }

                if (actualIsNumeric && expectIsNumeric)
                {
                    var ok = NearlyEqual(actualNum, expectNum, parameters.NumericAbsTolerance, parameters.NumericRelTolerance);
                    return (ok, $"{actualNum} == {expectNum} => {ok}");
                }

                return (string.Equals(actualText, parameters.ExpectValue, StringComparison.Ordinal), $"{actualText} == {parameters.ExpectValue}");

            case ResultJudgmentCondition.NotEqual:
                if (TryParseBoolean(actualValue, out var actualBooleanNotEqual) &&
                    TryParseBoolean(parameters.ExpectValue, out var expectedBooleanNotEqual))
                {
                    var ok = actualBooleanNotEqual != expectedBooleanNotEqual;
                    return (ok, $"{actualBooleanNotEqual} != {expectedBooleanNotEqual} => {ok}");
                }

                if (actualIsNumeric && expectIsNumeric)
                {
                    var ok = !NearlyEqual(actualNum, expectNum, parameters.NumericAbsTolerance, parameters.NumericRelTolerance);
                    return (ok, $"{actualNum} != {expectNum} => {ok}");
                }

                return (!string.Equals(actualText, parameters.ExpectValue, StringComparison.Ordinal), $"{actualText} != {parameters.ExpectValue}");

            case ResultJudgmentCondition.GreaterThan:
                return (actualIsNumeric && expectIsNumeric && actualNum > expectNum, $"{actualNum} > {expectNum}");

            case ResultJudgmentCondition.LessThan:
                return (actualIsNumeric && expectIsNumeric && actualNum < expectNum, $"{actualNum} < {expectNum}");

            case ResultJudgmentCondition.GreaterOrEqual:
                return (
                    actualIsNumeric && expectIsNumeric &&
                    (actualNum > expectNum || NearlyEqual(actualNum, expectNum, parameters.NumericAbsTolerance, parameters.NumericRelTolerance)),
                    $"{actualNum} >= {expectNum}");

            case ResultJudgmentCondition.LessOrEqual:
                return (
                    actualIsNumeric && expectIsNumeric &&
                    (actualNum < expectNum || NearlyEqual(actualNum, expectNum, parameters.NumericAbsTolerance, parameters.NumericRelTolerance)),
                    $"{actualNum} <= {expectNum}");

            case ResultJudgmentCondition.Range:
                if (!actualIsNumeric || !parameters.ExpectMinNumeric.HasValue || !parameters.ExpectMaxNumeric.HasValue)
                {
                    return (false, "Range requires numeric actual/min/max.");
                }

                var expectMin = parameters.ExpectMinNumeric.Value;
                var expectMax = parameters.ExpectMaxNumeric.Value;
                if (expectMin > expectMax)
                {
                    return (false, "ExpectValueMin must be less than or equal to ExpectValueMax.");
                }

                var inRange = actualNum > expectMin || NearlyEqual(actualNum, expectMin, parameters.NumericAbsTolerance, parameters.NumericRelTolerance);
                inRange &= actualNum < expectMax || NearlyEqual(actualNum, expectMax, parameters.NumericAbsTolerance, parameters.NumericRelTolerance);
                return (inRange, $"{expectMin} <= {actualNum} <= {expectMax}");

            default:
                return (false, $"Unsupported condition: {parameters.ConditionName}");
        }
    }

    public static bool NearlyEqual(double a, double b, double absTol, double relTol)
    {
        if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(absTol) || !double.IsFinite(relTol))
        {
            return false;
        }

        if (absTol < 0.0 || relTol < 0.0)
        {
            return false;
        }

        if (a == b)
        {
            return true;
        }

        var absA = Math.Abs(a);
        var absB = Math.Abs(b);
        var scale = Math.Max(absA, absB);
        var tol = Math.Max(absTol, scale * relTol);

        if ((a > 0.0 && b < 0.0) || (a < 0.0 && b > 0.0))
        {
            if (absA > tol || absB > tol)
            {
                return false;
            }

            // Both magnitudes are <= tol, so half-sum comparison cannot overflow double.
            return (absA * 0.5) + (absB * 0.5) <= tol * 0.5;
        }

        return Math.Abs(a - b) <= tol;
    }

    public static object? ResolveActualValue(Dictionary<string, object>? inputs, string fieldName)
    {
        if (inputs == null || inputs.Count == 0)
        {
            return null;
        }

        var (foundByField, byField) = TryGetInputValue(inputs, fieldName);
        if (foundByField && byField != null)
        {
            return byField;
        }

        var (foundByDefault, byDefault) = TryGetInputValue(inputs, DefaultFieldName);
        return foundByDefault ? byDefault : null;
    }

    public static object? NormalizeInputValue(object? raw)
    {
        if (raw is System.Text.Json.Nodes.JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<bool>(out var b))
            {
                return b;
            }

            if (jsonValue.TryGetValue<long>(out var l))
            {
                return l;
            }

            if (jsonValue.TryGetValue<ulong>(out var ul))
            {
                return ul;
            }

            if (jsonValue.TryGetValue<double>(out var d))
            {
                return d;
            }

            if (jsonValue.TryGetValue<string>(out var s))
            {
                return s;
            }

            if (jsonValue.TryGetValue<JsonElement>(out var innerElement))
            {
                raw = innerElement;
            }
            else
            {
                return jsonValue.ToJsonString();
            }
        }

        if (raw is not JsonElement element)
        {
            return raw;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var l)
                ? l
                : (element.TryGetUInt64(out var ul)
                    ? ul
                    : (element.TryGetDouble(out var d) ? d : element.GetRawText())),
            JsonValueKind.Null => null,
            JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        };
    }

    public static bool TryParseCondition(string? raw, out ResultJudgmentCondition condition)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            condition = default;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "equal":
                condition = ResultJudgmentCondition.Equal;
                return true;
            case "notequal":
                condition = ResultJudgmentCondition.NotEqual;
                return true;
            case "greaterthan":
                condition = ResultJudgmentCondition.GreaterThan;
                return true;
            case "lessthan":
                condition = ResultJudgmentCondition.LessThan;
                return true;
            case "greaterorequal":
                condition = ResultJudgmentCondition.GreaterOrEqual;
                return true;
            case "lessorequal":
                condition = ResultJudgmentCondition.LessOrEqual;
                return true;
            case "range":
                condition = ResultJudgmentCondition.Range;
                return true;
            default:
                condition = default;
                return false;
        }
    }

    public static bool TryParseDoubleInvariant(object? raw, out double value)
    {
        if (raw is JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    if (element.TryGetDouble(out value) && double.IsFinite(value))
                    {
                        return true;
                    }

                    value = 0;
                    return false;
                case JsonValueKind.String:
                    return TryParseDoubleString(element.GetString(), out value);
                default:
                    value = 0;
                    return false;
            }
        }

        switch (raw)
        {
            case null:
            case bool:
                value = 0;
                return false;
            case double d:
                value = d;
                return double.IsFinite(value);
            case float f:
                value = f;
                return double.IsFinite(value);
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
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
                return TryParseDoubleString(str, out value);
            default:
                value = 0;
                return false;
        }
    }

    public static bool TryParseBoolean(object? raw, out bool value)
    {
        raw = NormalizeInputValue(raw);
        switch (raw)
        {
            case bool boolean:
                value = boolean;
                return true;
            case byte number when number is 0 or 1:
                value = number == 1;
                return true;
            case int number when number is 0 or 1:
                value = number == 1;
                return true;
            case long number when number is 0 or 1:
                value = number == 1;
                return true;
        }

        var text = raw?.ToString()?.Trim();
        if (bool.TryParse(text, out value))
        {
            return true;
        }

        if (string.Equals(text, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(text, "0", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(text, "no", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }

    private static bool TryParseDoubleString(string? text, out double value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0;
            return false;
        }

        return double.TryParse(
                   text,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out value) &&
               double.IsFinite(value);
    }

    private static bool IsNonFiniteFloatingPoint(object? raw)
    {
        return raw switch
        {
            double d => !double.IsFinite(d),
            float f => !float.IsFinite(f),
            _ => false
        };
    }

    private static bool IsNonFiniteNumericText(object? raw)
    {
        if (raw is not string s || string.IsNullOrWhiteSpace(s))
        {
            return false;
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
               !double.IsFinite(parsed);
    }

    private static (bool Found, object? Value) TryGetInputValue(Dictionary<string, object>? inputs, string key)
    {
        if (inputs == null || inputs.Count == 0 || string.IsNullOrEmpty(key))
        {
            return (false, null);
        }

        object? caseInsensitiveMatch = null;
        var hasCaseInsensitiveMatch = false;

        foreach (var pair in inputs)
        {
            if (string.Equals(pair.Key, key, StringComparison.Ordinal))
            {
                return (true, NormalizeInputValue(pair.Value));
            }

            if (!hasCaseInsensitiveMatch && string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                caseInsensitiveMatch = pair.Value;
                hasCaseInsensitiveMatch = true;
            }
        }

        return hasCaseInsensitiveMatch
            ? (true, NormalizeInputValue(caseInsensitiveMatch))
            : (false, null);
    }

    private static bool TryExtractString(object? raw, out string value)
    {
        if (raw == null)
        {
            value = string.Empty;
            return true;
        }

        if (raw is JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    value = element.GetString() ?? string.Empty;
                    return true;
                case JsonValueKind.True:
                    value = "true";
                    return true;
                case JsonValueKind.False:
                    value = "false";
                    return true;
                case JsonValueKind.Number:
                    value = element.GetRawText();
                    return true;
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    value = string.Empty;
                    return true;
                default:
                    value = string.Empty;
                    return false;
            }
        }

        if (raw is string s)
        {
            value = s;
            return true;
        }

        if (raw is bool b)
        {
            value = b ? "true" : "false";
            return true;
        }

        if (raw is IFormattable formattable)
        {
            value = formattable.ToString(null, CultureInfo.InvariantCulture);
            return true;
        }

        value = raw.ToString() ?? string.Empty;
        return true;
    }

    private static string FormatActualValue(object? actualValue)
    {
        return actualValue switch
        {
            null => string.Empty,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => actualValue.ToString() ?? string.Empty
        };
    }
}
