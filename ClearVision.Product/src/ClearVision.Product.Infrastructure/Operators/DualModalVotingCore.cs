using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using DetectionResult = ClearVision.Product.Core.Services.DetectionResult;

namespace ClearVision.Product.Infrastructure.Operators;

public enum DualModalVotingStrategy
{
    WeightedAverage,
    Unanimous,
    Majority,
    PrioritizeDeepLearning,
    PrioritizeTraditional
}

public readonly record struct DualModalVotingParameters(
    DualModalVotingStrategy Strategy,
    double DlWeight,
    double TraditionalWeight,
    double ConfidenceThreshold,
    string OkOutputValue,
    string NgOutputValue);

public readonly record struct DualModalVotingNormalizedInputs(
    object? DlResult,
    object? TraditionalResult);

public readonly record struct DualModalVotingDecision(
    bool IsOk,
    double Confidence,
    string JudgmentValue,
    DualModalVotingStrategy Strategy,
    string Details);

public static class DualModalVotingCore
{
    public const string DlResultPortName = "DLResult";
    public const string TraditionalResultPortName = "TraditionalResult";

    public static readonly IReadOnlyList<string> ValidStrategies =
    [
        nameof(DualModalVotingStrategy.WeightedAverage),
        nameof(DualModalVotingStrategy.Unanimous),
        nameof(DualModalVotingStrategy.Majority),
        nameof(DualModalVotingStrategy.PrioritizeDeepLearning),
        nameof(DualModalVotingStrategy.PrioritizeTraditional)
    ];

    private static readonly HashSet<string> KnownParameterNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "VotingStrategy",
        "DLWeight",
        "TraditionalWeight",
        "ConfidenceThreshold",
        "OkOutputValue",
        "NgOutputValue"
    };

    private static readonly string[] KnownInputPorts =
    [
        DlResultPortName,
        TraditionalResultPortName
    ];

    public static bool TryResolveParameters(
        Operator @operator,
        out DualModalVotingParameters parameters,
        out string errorMessage)
    {
        parameters = default;
        if (@operator == null)
        {
            errorMessage = "Operator definition is null.";
            return false;
        }

        var rawParameters = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        if (@operator.Parameters != null)
        {
            foreach (var parameter in @operator.Parameters)
            {
                if (parameter == null || string.IsNullOrWhiteSpace(parameter.Name))
                {
                    errorMessage = "Operator contains a parameter with an empty name.";
                    return false;
                }

                if (!KnownParameterNames.Contains(parameter.Name))
                {
                    errorMessage = $"Unknown parameter '{parameter.Name}'.";
                    return false;
                }

                if (!rawParameters.TryAdd(parameter.Name, parameter))
                {
                    errorMessage = $"Duplicate parameter '{parameter.Name}' (case-insensitive conflict).";
                    return false;
                }
            }
        }

        var strategy = DualModalVotingStrategy.WeightedAverage;
        if (rawParameters.TryGetValue("VotingStrategy", out var strategyParam))
        {
            if (!TryParseStrategy(strategyParam.Value, out strategy, out errorMessage))
            {
                return false;
            }
        }

        var okOutputValue = "1";
        if (rawParameters.TryGetValue("OkOutputValue", out var okParam))
        {
            if (!TryParseOutputString(okParam.Value, "OkOutputValue", out okOutputValue, out errorMessage))
            {
                return false;
            }
        }

        var ngOutputValue = "0";
        if (rawParameters.TryGetValue("NgOutputValue", out var ngParam))
        {
            if (!TryParseOutputString(ngParam.Value, "NgOutputValue", out ngOutputValue, out errorMessage))
            {
                return false;
            }
        }

        double dlWeight = 0.0;
        double traditionalWeight = 0.0;
        double confidenceThreshold = 0.0;

        if (strategy == DualModalVotingStrategy.WeightedAverage)
        {
            confidenceThreshold = 0.5;
            if (rawParameters.TryGetValue("ConfidenceThreshold", out var thresholdParam))
            {
                if (!TryParseFiniteUnitDouble(thresholdParam.Value, "ConfidenceThreshold", out confidenceThreshold, out errorMessage))
                {
                    return false;
                }
            }

            dlWeight = 0.6;
            if (rawParameters.TryGetValue("DLWeight", out var dlWeightParam))
            {
                if (!TryParseFiniteUnitDouble(dlWeightParam.Value, "DLWeight", out dlWeight, out errorMessage))
                {
                    return false;
                }
            }

            traditionalWeight = 0.4;
            if (rawParameters.TryGetValue("TraditionalWeight", out var traditionalWeightParam))
            {
                if (!TryParseFiniteUnitDouble(traditionalWeightParam.Value, "TraditionalWeight", out traditionalWeight, out errorMessage))
                {
                    return false;
                }
            }

            var weightSum = dlWeight + traditionalWeight;
            if (weightSum <= 1e-12)
            {
                errorMessage = "WeightedAverage requires DLWeight + TraditionalWeight > 0.";
                return false;
            }

            if (Math.Abs(weightSum - 1.0) > 0.01)
            {
                errorMessage =
                    $"In WeightedAverage mode, DLWeight ({dlWeight.ToString(CultureInfo.InvariantCulture)}) + TraditionalWeight ({traditionalWeight.ToString(CultureInfo.InvariantCulture)}) must be approximately 1.0 (current={weightSum.ToString("F2", CultureInfo.InvariantCulture)}).";
                return false;
            }
        }

        parameters = new DualModalVotingParameters(
            strategy,
            dlWeight,
            traditionalWeight,
            confidenceThreshold,
            okOutputValue,
            ngOutputValue);
        errorMessage = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputs(
        IReadOnlyDictionary<string, object>? inputs,
        out DualModalVotingNormalizedInputs normalizedInputs,
        out string errorMessage)
    {
        normalizedInputs = default;
        if (inputs == null)
        {
            errorMessage = string.Empty;
            return true;
        }

        object? dlResult = null;
        object? traditionalResult = null;
        var seenPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in inputs)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            if (pair.Key.Equals(DlResultPortName, StringComparison.OrdinalIgnoreCase))
            {
                if (!seenPorts.Add(DlResultPortName))
                {
                    errorMessage = $"Duplicate input port '{pair.Key}' (case-insensitive conflict).";
                    return false;
                }

                dlResult = pair.Value;
                continue;
            }

            if (pair.Key.Equals(TraditionalResultPortName, StringComparison.OrdinalIgnoreCase))
            {
                if (!seenPorts.Add(TraditionalResultPortName))
                {
                    errorMessage = $"Duplicate input port '{pair.Key}' (case-insensitive conflict).";
                    return false;
                }

                traditionalResult = pair.Value;
                continue;
            }

            // Preserve FlowExecutionService-injected parameter and runtime context entries.
        }

        normalizedInputs = new DualModalVotingNormalizedInputs(dlResult, traditionalResult);
        errorMessage = string.Empty;
        return true;
    }

    public static bool TryExecute(
        DualModalVotingParameters parameters,
        DualModalVotingNormalizedInputs inputs,
        out DualModalVotingDecision decision,
        out string errorMessage)
    {
        decision = default;

        if (!TryExtractDetectionResult(inputs.DlResult, DlResultPortName, out var dlResult, out errorMessage))
        {
            return false;
        }

        if (!TryExtractDetectionResult(inputs.TraditionalResult, TraditionalResultPortName, out var traditionalResult, out errorMessage))
        {
            return false;
        }

        if (dlResult == null && traditionalResult == null)
        {
            errorMessage = "No valid detection result input was received.";
            return false;
        }

        dlResult ??= DetectionResult.Failed("Deep learning result was not received.");
        traditionalResult ??= DetectionResult.Failed("Traditional result was not received.");

        var dlOkProbability = ToOkProbability(dlResult);
        var traditionalOkProbability = ToOkProbability(traditionalResult);

        bool isOk;
        double confidence;
        string details;

        switch (parameters.Strategy)
        {
            case DualModalVotingStrategy.WeightedAverage:
            {
                var totalWeight = parameters.DlWeight + parameters.TraditionalWeight;
                if (!double.IsFinite(totalWeight) || totalWeight <= 1e-12)
                {
                    errorMessage = "WeightedAverage requires DLWeight + TraditionalWeight > 0.";
                    return false;
                }

                var weightedOkProbability =
                    (dlOkProbability * parameters.DlWeight + traditionalOkProbability * parameters.TraditionalWeight) / totalWeight;
                if (!double.IsFinite(weightedOkProbability))
                {
                    errorMessage = "WeightedAverage produced a non-finite OK probability.";
                    return false;
                }

                isOk = weightedOkProbability >= parameters.ConfidenceThreshold;
                confidence = ToOutputConfidence(isOk, weightedOkProbability);
                details =
                    $"WeightedAverage: DLOkProb={dlOkProbability:F2}*{parameters.DlWeight} + TraditionalOkProb={traditionalOkProbability:F2}*{parameters.TraditionalWeight} -> OkProb={weightedOkProbability:F2}, DecisionConf={confidence:F2}";
                break;
            }

            case DualModalVotingStrategy.Unanimous:
            {
                isOk = dlResult.IsOk && traditionalResult.IsOk;
                var unanimousOkProbability = Math.Min(dlOkProbability, traditionalOkProbability);
                confidence = ToOutputConfidence(isOk, unanimousOkProbability);
                details =
                    $"Unanimous: DL={dlResult.IsOk}/{GetLabelConfidence(dlResult):F2}, Traditional={traditionalResult.IsOk}/{GetLabelConfidence(traditionalResult):F2}, DecisionConf={confidence:F2}";
                break;
            }

            case DualModalVotingStrategy.Majority:
            {
                if (dlResult.IsOk == traditionalResult.IsOk)
                {
                    isOk = dlResult.IsOk;
                    var majorityOkProbability = (dlOkProbability + traditionalOkProbability) / 2.0;
                    confidence = ToOutputConfidence(isOk, majorityOkProbability);
                }
                else if (GetLabelConfidence(dlResult) >= GetLabelConfidence(traditionalResult))
                {
                    isOk = dlResult.IsOk;
                    confidence = GetLabelConfidence(dlResult);
                }
                else
                {
                    isOk = traditionalResult.IsOk;
                    confidence = GetLabelConfidence(traditionalResult);
                }

                details = $"Majority: IsOk={isOk}, DecisionConf={confidence:F2}";
                break;
            }

            case DualModalVotingStrategy.PrioritizeDeepLearning:
                isOk = dlResult.IsOk;
                confidence = GetLabelConfidence(dlResult);
                details = $"PrioritizeDeepLearning: IsOk={isOk}, DecisionConf={confidence:F2}";
                break;

            case DualModalVotingStrategy.PrioritizeTraditional:
                isOk = traditionalResult.IsOk;
                confidence = GetLabelConfidence(traditionalResult);
                details = $"PrioritizeTraditional: IsOk={isOk}, DecisionConf={confidence:F2}";
                break;

            default:
                errorMessage = $"Unsupported voting strategy: {parameters.Strategy}";
                return false;
        }

        if (!double.IsFinite(confidence))
        {
            errorMessage = "DualModalVoting produced a non-finite confidence value.";
            return false;
        }

        confidence = Math.Clamp(confidence, 0.0, 1.0);
        decision = new DualModalVotingDecision(
            isOk,
            confidence,
            isOk ? parameters.OkOutputValue : parameters.NgOutputValue,
            parameters.Strategy,
            details);
        errorMessage = string.Empty;
        return true;
    }

    private static bool TryExtractDetectionResult(
        object? value,
        string portName,
        out DetectionResult? result,
        out string errorMessage)
    {
        result = null;
        errorMessage = string.Empty;

        if (value == null)
        {
            return true;
        }

        // Guard against DetectionResult carrying NaN / +/-Infinity before DetectionResultAdapter clamps it.
        if (value is DetectionResult rawResult && rawResult.IsSuccess && !double.IsFinite(rawResult.Confidence))
        {
            errorMessage = $"Input port '{portName}' contains a non-finite confidence value ({rawResult.Confidence}).";
            return false;
        }

        if (HasNonFiniteConfidence(value, out var rawConfidenceText))
        {
            errorMessage = $"Input port '{portName}' contains a non-finite confidence value ({rawConfidenceText}).";
            return false;
        }

        if (!DetectionResultAdapter.TryCreateDecision(value, out var canonicalDecision))
        {
            return true;
        }

        if (!double.IsFinite(canonicalDecision.Confidence))
        {
            errorMessage = $"Input port '{portName}' produced a non-finite confidence value ({canonicalDecision.Confidence}).";
            return false;
        }

        result = DetectionResult.Success(canonicalDecision.IsOk, Math.Clamp(canonicalDecision.Confidence, 0.0, 1.0));
        return true;
    }

    private static bool HasNonFiniteConfidence(object payload, out string rawConfidenceText, int depth = 0)
    {
        rawConfidenceText = string.Empty;
        if (depth > 8)
        {
            return false;
        }

        if (payload is ClearVision.Product.Core.ValueObjects.DetectionResult boxResult)
        {
            if (!float.IsFinite(boxResult.Confidence))
            {
                rawConfidenceText = boxResult.Confidence.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            return false;
        }

        if (payload is DetectionList detectionList)
        {
            foreach (var item in detectionList.Detections)
            {
                if (item != null && !float.IsFinite(item.Confidence))
                {
                    rawConfidenceText = item.Confidence.ToString(CultureInfo.InvariantCulture);
                    return true;
                }
            }

            return false;
        }

        if (payload is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Key is string key &&
                    (key.Equals("Confidence", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("Score", StringComparison.OrdinalIgnoreCase)))
                {
                    if (IsNonFiniteNumericValue(entry.Value, out rawConfidenceText))
                    {
                        return true;
                    }
                }
                else if (entry.Value is not null and not string &&
                         HasNonFiniteConfidence(entry.Value, out rawConfidenceText, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        if (payload is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.Equals("Confidence", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Equals("Score", StringComparison.OrdinalIgnoreCase))
                    {
                        if (IsNonFiniteNumericValue(property.Value, out rawConfidenceText))
                        {
                            return true;
                        }
                    }
                    else if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
                             HasNonFiniteConfidence(property.Value, out rawConfidenceText, depth + 1))
                    {
                        return true;
                    }
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
                        HasNonFiniteConfidence(item, out rawConfidenceText, depth + 1))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        if (payload is IEnumerable enumerable and not string)
        {
            foreach (var item in enumerable)
            {
                if (item is not null and not string &&
                    HasNonFiniteConfidence(item, out rawConfidenceText, depth + 1))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNonFiniteNumericValue(object? value, out string rawText)
    {
        rawText = string.Empty;
        switch (value)
        {
            case double d when !double.IsFinite(d):
                rawText = d.ToString(CultureInfo.InvariantCulture);
                return true;
            case float f when !float.IsFinite(f):
                rawText = f.ToString(CultureInfo.InvariantCulture);
                return true;
            case string s:
            {
                var trimmed = s.Trim();
                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                    !double.IsFinite(parsed))
                {
                    rawText = trimmed;
                    return true;
                }

                return false;
            }
            case JsonElement je when je.ValueKind == JsonValueKind.String:
            {
                var trimmed = je.GetString()?.Trim();
                if (!string.IsNullOrEmpty(trimmed) &&
                    double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                    !double.IsFinite(parsed))
                {
                    rawText = trimmed;
                    return true;
                }

                return false;
            }
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                if (!je.TryGetDouble(out var jd) || !double.IsFinite(jd))
                {
                    rawText = je.GetRawText();
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static bool TryParseStrategy(object? value, out DualModalVotingStrategy strategy, out string errorMessage)
    {
        strategy = default;
        string? raw = null;

        switch (value)
        {
            case string s:
                raw = s;
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                raw = je.GetString();
                break;
            default:
                errorMessage = $"VotingStrategy must be one of: {string.Join(", ", ValidStrategies)}";
                return false;
        }

        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            errorMessage = $"VotingStrategy must be one of: {string.Join(", ", ValidStrategies)}";
            return false;
        }

        if (trimmed.Equals(nameof(DualModalVotingStrategy.WeightedAverage), StringComparison.OrdinalIgnoreCase))
        {
            strategy = DualModalVotingStrategy.WeightedAverage;
            errorMessage = string.Empty;
            return true;
        }

        if (trimmed.Equals(nameof(DualModalVotingStrategy.Unanimous), StringComparison.OrdinalIgnoreCase))
        {
            strategy = DualModalVotingStrategy.Unanimous;
            errorMessage = string.Empty;
            return true;
        }

        if (trimmed.Equals(nameof(DualModalVotingStrategy.Majority), StringComparison.OrdinalIgnoreCase))
        {
            strategy = DualModalVotingStrategy.Majority;
            errorMessage = string.Empty;
            return true;
        }

        if (trimmed.Equals(nameof(DualModalVotingStrategy.PrioritizeDeepLearning), StringComparison.OrdinalIgnoreCase))
        {
            strategy = DualModalVotingStrategy.PrioritizeDeepLearning;
            errorMessage = string.Empty;
            return true;
        }

        if (trimmed.Equals(nameof(DualModalVotingStrategy.PrioritizeTraditional), StringComparison.OrdinalIgnoreCase))
        {
            strategy = DualModalVotingStrategy.PrioritizeTraditional;
            errorMessage = string.Empty;
            return true;
        }

        errorMessage = $"VotingStrategy must be one of: {string.Join(", ", ValidStrategies)}";
        return false;
    }

    private static bool TryParseOutputString(object? value, string name, out string result, out string errorMessage)
    {
        result = string.Empty;
        switch (value)
        {
            case null:
                errorMessage = $"{name} cannot be null.";
                return false;
            case string s:
                result = s;
                errorMessage = string.Empty;
                return true;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.String)
                {
                    result = je.GetString() ?? string.Empty;
                    errorMessage = string.Empty;
                    return true;
                }

                if (je.ValueKind == JsonValueKind.Number)
                {
                    result = je.GetRawText();
                    errorMessage = string.Empty;
                    return true;
                }

                errorMessage = $"{name} must be a string or number.";
                return false;
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal:
                result = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                errorMessage = string.Empty;
                return true;
            case float f when float.IsFinite(f):
                result = f.ToString(CultureInfo.InvariantCulture);
                errorMessage = string.Empty;
                return true;
            case double d when double.IsFinite(d):
                result = d.ToString(CultureInfo.InvariantCulture);
                errorMessage = string.Empty;
                return true;
            default:
                errorMessage = $"{name} must be a string or finite number.";
                return false;
        }
    }

    private static bool TryParseFiniteUnitDouble(object? value, string name, out double result, out string errorMessage)
    {
        if (!TryParseStrictFiniteDouble(value, out result))
        {
            errorMessage = $"{name} must be a finite number in [0.0, 1.0].";
            return false;
        }

        if (result < 0.0 || result > 1.0)
        {
            errorMessage = $"{name} must be between 0.0 and 1.0 (actual={result.ToString(CultureInfo.InvariantCulture)}).";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool TryParseStrictFiniteDouble(object? value, out double parsed)
    {
        switch (value)
        {
            case null:
            case bool:
                parsed = 0;
                return false;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number)
                {
                    return je.TryGetDouble(out parsed) && double.IsFinite(parsed);
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return TryParseStrictFiniteDoubleString(je.GetString(), out parsed);
                }

                parsed = 0;
                return false;
            case byte number:
                parsed = number;
                return true;
            case sbyte number:
                parsed = number;
                return true;
            case short number:
                parsed = number;
                return true;
            case ushort number:
                parsed = number;
                return true;
            case int number:
                parsed = number;
                return true;
            case uint number:
                parsed = number;
                return true;
            case long number:
                parsed = number;
                return true;
            case ulong number:
                parsed = number;
                return true;
            case float number:
                parsed = number;
                return double.IsFinite(parsed);
            case double number:
                parsed = number;
                return double.IsFinite(parsed);
            case decimal number:
                parsed = (double)number;
                return double.IsFinite(parsed);
            case string text:
                return TryParseStrictFiniteDoubleString(text, out parsed);
            default:
                parsed = 0;
                return false;
        }
    }

    private static bool TryParseStrictFiniteDoubleString(string? text, out double parsed)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            parsed = 0;
            return false;
        }

        return double.TryParse(
            text.Trim(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out parsed) && double.IsFinite(parsed);
    }

    private static double ToOkProbability(DetectionResult result)
    {
        if (!result.IsSuccess)
        {
            return 0.5;
        }

        var labelConfidence = GetLabelConfidence(result);
        return result.IsOk ? labelConfidence : 1.0 - labelConfidence;
    }

    private static double GetLabelConfidence(DetectionResult result)
    {
        if (!result.IsSuccess || !double.IsFinite(result.Confidence))
        {
            return 0.0;
        }

        return Math.Clamp(result.Confidence, 0.0, 1.0);
    }

    private static double ToOutputConfidence(bool isOk, double okProbability)
    {
        if (!double.IsFinite(okProbability))
        {
            return double.NaN;
        }

        var normalizedOkProbability = Math.Clamp(okProbability, 0.0, 1.0);
        return isOk ? normalizedOkProbability : 1.0 - normalizedOkProbability;
    }
}
