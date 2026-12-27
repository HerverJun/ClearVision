// ConditionalBranchOperator.cs
// 条件分支算子 - 流程控制（True// 功能实现False分支）

using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 条件分支算子 - 流程控制（True/False分支）
/// </summary>
/// <remarks>
/// 注意：此算子需要FlowExecutionService支持条件分支路由
/// 输出数据会通过True或False端口传递，供后续算子使用
/// </remarks>
[OperatorMeta(
    DisplayName = "条件分支",
    Description = "根据数值/字符串/布尔条件执行 True/False 两路分支，常用于 OK/NG 判定路由",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "branch",
    Keywords = new[] { "条件", "分支", "判断", "如果", "否则", "IF", "Branch", "Condition", "Switch" },
    Version = "1.1.0"
)]
[OperatorGenerationDependency(typeof(ConditionalBranchCore))]
[AlgorithmInfo(
    Name = "多模态字段路径寻址与二路互斥分支短路路由",
    CoreApi = "TryResolveFieldPath 点号/下标寻址 + EvaluateCondition 19 类谓词求值 + True/False 互斥输出",
    ImplementationStrategy = "支持从输入对象、字典或 JSON 中按点号与数组下标路径提取实际值与动态比较值，针对数值容差、区间、分隔列表、子串、正则、工业布尔及空值执行求值，并将原始输入引用安全地透传至命中的 True 或 False 分支（另一侧置 null 以驱动下游短路跳过）。",
    TimeComplexity = "常规比较 O(D + L)，列表匹配 O(M)，正则匹配取决于模式复杂度",
    TypicalLatency = "< 0.15 ms",
    SpaceComplexity = "O(1)（列表切分时 O(M)）",
    SuitableUseCases = new[] { "依据上游 OK/NG 结果、尺寸范围、类别白名单或通信状态码将工作流路由至合格或异常处理分支。", "不增加前置提取节点，直接按点号/数组路径提取上游字典或 JSON 子字段完成分支判断并透传原对象。" },
    UnsuitableUseCases = new[] { "超过两路的多路 Switch-Case 分发（需级联多个条件分支算子）。", "不依赖分支短路、仅需汇总多个子项合规统计指标的纯业务判定（应使用结果判定算子）。" },
    KnownLimitations = new[] { "当 FailOnEvaluationError=false（默认）时，类型不匹配等求值错误不会中断算子，而是返回 EvaluationSuccess=false 并走 False 分支。", "未命中的分支端口在输出字典中值为 null，依赖 FlowExecutionService 识别 True/False 端口语义跳过未激活下游。" }
)]
[InputPort("Value", "判断值", PortDataType.Any, IsRequired = true, Description = "待判定的上游主输入数据（标量、字典、JSON、对象或图像），判定完成后将原值透传至命中的分支端口。")]
[OutputPort("True", "True分支", PortDataType.Any, Description = "条件判定为 true 时透传原始 Value（图像自动增加引用计数）；条件为 false 时置为 null。")]
[OutputPort("False", "False分支", PortDataType.Any, Description = "条件判定为 false（或求值失败且未启用报错中断）时透传原始 Value；条件为 true 时置为 null。")]
[OutputPort("EvaluationSuccess", "Evaluation Success", PortDataType.Boolean, Description = "条件表达式本身是否无类型或语法错误地完成了有效求值。")]
[OutputPort("EvaluationError", "Evaluation Error", PortDataType.String, Description = "条件求值发生类型不兼容或正则错误时的诊断文本；正常求值时为空字符串。")]
[OperatorParam("Condition", "条件", "enum", DefaultValue = "GreaterThan", Options = new[] { "GreaterThan|大于", "GreaterThanOrEqual|大于等于", "LessThan|小于", "LessThanOrEqual|小于等于", "Equal|等于", "NotEqual|不等于", "InRange|范围内", "Between|介于", "NotInRange|范围外", "InList|列表内", "NotInList|列表外", "Contains|包含", "StartsWith|开头是", "EndsWith|结尾是", "Matches|正则匹配", "IsTrue|为真/OK", "IsFalse|为假/NG", "IsEmpty|为空", "IsNotEmpty|非空" }, Description = "分支路由判定条件，涵盖数值大小与区间、集合归属、字符串前后缀/包含/正则以及布尔/空值检查。")]
[OperatorParam("CompareValue", "比较值", "string", DefaultValue = "0", Description = "未连线动态 Compare 端口时使用的静态基准值、正则模式、分隔列表或形如 min~max 的区间文本。")]
[OperatorParam("CompareListDelimiter", "Compare List Delimiter", "string", Description = "列表条件使用的主分隔符。", DefaultValue = ",")]
[OperatorParam("CompareListDelimiters", "Additional Compare List Delimiters", "string", Description = "列表条件使用的附加分隔符，多个值用 | 分隔。", DefaultValue = "")]
[OperatorParam("FieldName", "字段名", "string", DefaultValue = "", Description = "可选的实际值提取路径（如 Score 或 Items[0].Label），用于从复合 Value 输入中定位待比较子字段。")]
[OutputPort("ActualSource", "Actual Source", PortDataType.String, Description = "本次参与比较的实际值来源标识（Value、Field 或字段未命中回退时的 ValueFallback）。")]
[InputPort("Compare", "Compare Value", PortDataType.Any, IsRequired = false, Description = "可选的动态比较基准输入；连线且非 null 时优先于静态参数 CompareValue。")]
[OperatorParam("CompareFieldName", "Compare Field Name", "string", Description = "从 Compare 输入或当前 Value 中读取比较值的字段路径。", DefaultValue = "")]
[OperatorParam("FailOnMissingField", "Fail On Missing Field", "bool", Description = "启用后，FieldName 字段缺失时执行失败。", DefaultValue = false)]
[OperatorParam("FailOnEvaluationError", "Fail On Evaluation Error", "bool", Description = "启用后，条件计算错误时执行失败。", DefaultValue = false)]
[OperatorParam("NumericTolerance", "Numeric Tolerance", "double", Description = "数值比较允许的绝对误差。", DefaultValue = 0.0, Min = 0.0)]
[OperatorParam("IgnoreCase", "Ignore Case", "bool", Description = "启用后，字符串比较和正则匹配忽略大小写。", DefaultValue = false)]
[OperatorParam("RangeMin", "Range Min", "double", Description = "范围判断的默认下限。", DefaultValue = 0.0)]
[OperatorParam("RangeMax", "Range Max", "double", Description = "范围判断的默认上限。", DefaultValue = 1.0)]
public class ConditionalBranchOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ConditionalBranch;

    public ConditionalBranchOperator(ILogger<ConditionalBranchOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!ConditionalBranchCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(normalizeError));
        }

        if (!ConditionalBranchCore.TryValidateAndParseParameters(@operator, out var config, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        // 获取参数（与 ConditionalBranchCore 保持一致的大小写不敏感匹配）
        var condition = config.Condition;
        var normalizedCondition = ConditionalBranchCore.NormalizeCondition(condition);
        if (inputs == null || !inputs.TryGetValue(ConditionalBranchCore.ValuePortName, out var value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供判断值"));
        }

        if (value == null && normalizedCondition is not ("isempty" or "isnotempty"))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供判断值"));
        }

        var compareValueStr = GetCaseInsensitiveStringParam(@operator, "CompareValue", "0");
        var compareListDelimiter = config.CompareListDelimiter;
        var compareListDelimiters = config.CompareListDelimiters;
        var fieldName = GetCaseInsensitiveStringParam(@operator, "FieldName", "");
        var compareFieldName = GetCaseInsensitiveStringParam(@operator, "CompareFieldName", "");
        var failOnMissingField = GetCaseInsensitiveBoolParam(@operator, "FailOnMissingField", false);
        var failOnEvaluationError = GetCaseInsensitiveBoolParam(@operator, "FailOnEvaluationError", false);
        var numericTolerance = config.NumericTolerance;
        var ignoreCase = GetCaseInsensitiveBoolParam(@operator, "IgnoreCase", false);
        var rangeMin = config.RangeMin;
        var rangeMax = config.RangeMax;

        // 如果指定了字段名，尝试从字典中获取字段值
        object? actualValue = value;
        var actualSource = "Value";
        if (!string.IsNullOrWhiteSpace(fieldName))
        {
            if (TryResolveFieldPath(value, fieldName, out var resolvedFieldValue))
            {
                actualValue = resolvedFieldValue;
                actualSource = "Field";
            }
            else if (failOnMissingField)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"Field '{fieldName}' was not found."));
            }
            else
            {
                actualSource = "ValueFallback";
            }
        }

        // 执行条件判断
        object? compareValue = compareValueStr;
        var compareSource = "Static";
        if (inputs.TryGetValue(ConditionalBranchCore.ComparePortName, out var compareInput) && compareInput != null)
        {
            compareValue = compareInput;
            compareSource = "Input";
            if (!string.IsNullOrWhiteSpace(compareFieldName))
            {
                if (!TryResolveFieldPath(compareInput, compareFieldName, out compareValue))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"Compare input field '{compareFieldName}' was not found."));
                }

                compareSource = "InputField";
            }
        }
        else if (!string.IsNullOrWhiteSpace(compareFieldName))
        {
            if (!TryResolveFieldPath(value, compareFieldName, out compareValue))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"Compare field '{compareFieldName}' was not found."));
            }

            compareSource = "Field";
        }

        var rangeSource = "Parameters";
        if (IsRangeCondition(condition))
        {
            if (TryResolveRangeBounds(compareValue, out var dynamicRangeMin, out var dynamicRangeMax))
            {
                rangeMin = dynamicRangeMin;
                rangeMax = dynamicRangeMax;
                rangeSource = "CompareValue";
            }

            if (rangeMin > rangeMax)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("RangeMin must be less than or equal to RangeMax."));
            }
        }

        var evaluation = EvaluateCondition(actualValue, condition, compareValue, numericTolerance, ignoreCase, compareListDelimiter, compareListDelimiters, rangeMin, rangeMax);
        if (!evaluation.Success && failOnEvaluationError)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(evaluation.Error));
        }

        bool result = evaluation.Result;

        // 准备输出数据
        var outputData = new Dictionary<string, object>
        {
            { "Condition", condition },
            { "CompareValue", FormatScalar(compareValue) },
            { "ActualValue", actualValue is ImageWrapper ? "[ImageWrapper]" : (actualValue ?? "null") },
            { "Result", result },
            { "EvaluationSuccess", evaluation.Success },
            { "EvaluationError", evaluation.Error },
            { "FieldName", fieldName },
            { "ActualSource", actualSource },
            { "CompareFieldName", compareFieldName },
            { "CompareSource", compareSource },
            { "CompareListDelimiter", compareListDelimiter },
            { "CompareListDelimiters", compareListDelimiters },
            { "NumericTolerance", numericTolerance },
            { "IgnoreCase", ignoreCase },
            { "RangeMin", rangeMin },
            { "RangeMax", rangeMax },
            { "RangeSource", rangeSource }
        };

        // 根据结果将原始值输出到对应的端口
        // True端口：条件成立时的输出
        // False端口：条件不成立时的输出
        if (result)
        {
            outputData["True"] = PreserveOutputValue(value)!;
            outputData["False"] = null!;
        }
        else
        {
            outputData["True"] = null!;
            outputData["False"] = PreserveOutputValue(value)!;
        }

        return Task.FromResult(OperatorExecutionOutput.Success(outputData));
    }

    private static object? PreserveOutputValue(object? value)
    {
        if (value is ImageWrapper wrapper)
            return wrapper.AddRef();
        return value;
    }

    private static BranchEvaluationResult EvaluateCondition(
        object? actualValue,
        string condition,
        object? compareValue,
        double numericTolerance,
        bool ignoreCase,
        string compareListDelimiter,
        string compareListDelimiters,
        double rangeMin,
        double rangeMax)
    {
        // 尝试将值转换为数字进行比较
        var normalizedCondition = NormalizeCondition(condition);
        var actualStr = FormatScalar(actualValue);
        var compareStr = FormatScalar(compareValue);
        double actualNum = 0;
        double compareNum = 0;
        var actualIsNumeric = TryConvertToDouble(actualValue, out actualNum);
        var compareIsNumeric = TryConvertToDouble(compareValue, out compareNum);
        var isNumeric = actualIsNumeric && compareIsNumeric;
        var stringComparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        // 字符串值
        if ((normalizedCondition is "greaterthan" or "greaterthanorequal" or "lessthan" or "lessthanorequal") && !isNumeric)
        {
            return BranchEvaluationResult.Fail($"Condition '{condition}' requires numeric ActualValue and CompareValue.");
        }

        if ((normalizedCondition is "inrange" or "between" or "notinrange") && !actualIsNumeric)
        {
            return BranchEvaluationResult.Fail($"Condition '{condition}' requires numeric ActualValue.");
        }

        if ((normalizedCondition is "inlist" or "notinlist") && !HasCompareListValues(compareValue, compareListDelimiter, compareListDelimiters))
        {
            return BranchEvaluationResult.Fail($"Condition '{condition}' requires at least one compare list value.");
        }

        var regexMatched = false;
        if (normalizedCondition == "matches" &&
            !TryRegexMatch(actualStr, compareStr, ignoreCase, out regexMatched, out var regexError))
        {
            return BranchEvaluationResult.Fail(regexError);
        }

        var trueValue = false;
        if (normalizedCondition == "istrue" && !TryConvertToBool(actualValue, out trueValue))
        {
            return BranchEvaluationResult.Fail($"Condition '{condition}' requires a boolean/OK/NG ActualValue.");
        }

        var falseValue = false;
        if (normalizedCondition == "isfalse" && !TryConvertToBool(actualValue, out falseValue))
        {
            return BranchEvaluationResult.Fail($"Condition '{condition}' requires a boolean/OK/NG ActualValue.");
        }

        return normalizedCondition switch
        {
            "greaterthan" => BranchEvaluationResult.Ok(actualNum > compareNum),
            "greaterthanorequal" => BranchEvaluationResult.Ok(actualNum >= compareNum),
            "lessthan" => BranchEvaluationResult.Ok(actualNum < compareNum),
            "lessthanorequal" => BranchEvaluationResult.Ok(actualNum <= compareNum),
            "equal" => BranchEvaluationResult.Ok(isNumeric ? Math.Abs(actualNum - compareNum) <= numericTolerance : string.Equals(actualStr, compareStr, stringComparison)),
            "notequal" => BranchEvaluationResult.Ok(isNumeric ? Math.Abs(actualNum - compareNum) > numericTolerance : !string.Equals(actualStr, compareStr, stringComparison)),
            "inrange" or "between" => BranchEvaluationResult.Ok(actualNum >= rangeMin - numericTolerance && actualNum <= rangeMax + numericTolerance),
            "notinrange" => BranchEvaluationResult.Ok(actualNum < rangeMin - numericTolerance || actualNum > rangeMax + numericTolerance),
            "inlist" => BranchEvaluationResult.Ok(IsInCompareList(actualStr, actualNum, actualIsNumeric, compareValue, compareListDelimiter, compareListDelimiters, numericTolerance, stringComparison)),
            "notinlist" => BranchEvaluationResult.Ok(!IsInCompareList(actualStr, actualNum, actualIsNumeric, compareValue, compareListDelimiter, compareListDelimiters, numericTolerance, stringComparison)),
            "contains" => BranchEvaluationResult.Ok(actualStr.Contains(compareStr, stringComparison)),
            "startswith" => BranchEvaluationResult.Ok(actualStr.StartsWith(compareStr, stringComparison)),
            "endswith" => BranchEvaluationResult.Ok(actualStr.EndsWith(compareStr, stringComparison)),
            "matches" => BranchEvaluationResult.Ok(regexMatched),
            "istrue" => BranchEvaluationResult.Ok(trueValue),
            "isfalse" => BranchEvaluationResult.Ok(!falseValue),
            "isempty" => BranchEvaluationResult.Ok(IsEmpty(actualValue)),
            "isnotempty" => BranchEvaluationResult.Ok(!IsEmpty(actualValue)),
            _ => BranchEvaluationResult.Fail($"Unsupported condition '{condition}'.")
        };
    }

    private static bool TryResolveFieldPath(object? source, string path, out object? value)
    {
        value = source;
        var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (var segment in segments)
        {
            if (!TryApplyPathSegment(value, segment, out value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryApplyPathSegment(object? source, string segment, out object? value)
    {
        value = source;
        if (string.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        var cursor = 0;
        if (segment[0] != '[')
        {
            var firstBracketIndex = segment.IndexOf('[', StringComparison.Ordinal);
            if (firstBracketIndex < 0)
            {
                return TryGetMemberValue(source, segment, out value);
            }

            var memberName = segment[..firstBracketIndex].Trim();
            if (memberName.Length == 0 || !TryGetMemberValue(source, memberName, out value))
            {
                return false;
            }

            cursor = firstBracketIndex;
        }

        while (cursor < segment.Length)
        {
            if (segment[cursor] != '[')
            {
                return false;
            }

            var closeBracketIndex = segment.IndexOf(']', cursor + 1);
            if (closeBracketIndex <= cursor + 1)
            {
                return false;
            }

            var indexText = segment[(cursor + 1)..closeBracketIndex].Trim();
            if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
                value == null ||
                !TryGetIndexedValue(value, index, out value))
            {
                return false;
            }

            cursor = closeBracketIndex + 1;
        }

        return true;
    }

    private static bool HasCompareListValues(
        object? compareValue,
        string compareListDelimiter,
        string compareListDelimiters)
    {
        return SplitCompareList(compareValue, compareListDelimiter, compareListDelimiters).Count > 0;
    }

    private static bool IsInCompareList(
        string actualText,
        double actualNumber,
        bool actualIsNumeric,
        object? compareValue,
        string compareListDelimiter,
        string compareListDelimiters,
        double numericTolerance,
        StringComparison stringComparison)
    {
        foreach (var item in SplitCompareList(compareValue, compareListDelimiter, compareListDelimiters))
        {
            if (actualIsNumeric && TryConvertToDouble(item, out var itemNumber))
            {
                if (Math.Abs(actualNumber - itemNumber) <= numericTolerance)
                {
                    return true;
                }

                continue;
            }

            if (string.Equals(actualText, FormatScalar(item), stringComparison))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<object?> SplitCompareList(
        object? compareValue,
        string compareListDelimiter,
        string compareListDelimiters)
    {
        if (compareValue is JsonValue jsonValue &&
            ConditionalBranchCore.TryUnwrapJsonValue(jsonValue, out var unwrapped))
        {
            compareValue = unwrapped;
        }

        if (compareValue == null)
        {
            return Array.Empty<object?>();
        }

        if (compareValue is string text)
        {
            if (TryParseJsonValue(text, out var parsedJsonList) &&
                parsedJsonList is System.Collections.IEnumerable jsonEnumerable and not string and not System.Collections.IDictionary)
            {
                var values = new List<object?>();
                foreach (var item in jsonEnumerable)
                {
                    values.Add(item);
                }

                return values;
            }

            var delimiters = BuildCompareListDelimiters(compareListDelimiter, compareListDelimiters);
            if (delimiters.Length == 0)
            {
                return string.IsNullOrWhiteSpace(text)
                    ? Array.Empty<object?>()
                    : new object?[] { text.Trim() };
            }

            return text
                .Split(delimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Cast<object?>()
                .ToArray();
        }

        if (compareValue is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
        {
            return jsonArray.EnumerateArray().Cast<object?>().ToArray();
        }

        if (compareValue is System.Collections.IEnumerable enumerable)
        {
            var values = new List<object?>();
            foreach (var item in enumerable)
            {
                values.Add(item);
            }

            return values;
        }

        return new[] { compareValue };
    }

    private static string[] BuildCompareListDelimiters(
        string compareListDelimiter,
        string compareListDelimiters)
    {
        return ConditionalBranchCore.BuildCompareListDelimiters(compareListDelimiter, compareListDelimiters);
    }

    private static bool TryGetMemberValue(object? source, string memberName, out object? value)
    {
        value = null;
        if (source == null || string.IsNullOrWhiteSpace(memberName))
        {
            return false;
        }

        if (source is string text && TryParseJsonValue(text, out var parsedJson))
        {
            return TryGetMemberValue(parsedJson, memberName, out value);
        }

        if (source is IReadOnlyDictionary<string, object> readOnlyDictionary)
        {
            foreach (var item in readOnlyDictionary)
            {
                if (item.Key.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                {
                    value = item.Value;
                    return true;
                }
            }

            return false;
        }

        if (source is IDictionary<string, object> dictionary)
        {
            foreach (var item in dictionary)
            {
                if (item.Key.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                {
                    value = item.Value;
                    return true;
                }
            }

            return false;
        }

        if (source is System.Collections.IDictionary nonGenericDictionary)
        {
            foreach (System.Collections.DictionaryEntry entry in nonGenericDictionary)
            {
                if (entry.Key?.ToString()?.Equals(memberName, StringComparison.OrdinalIgnoreCase) == true)
                {
                    value = entry.Value;
                    return true;
                }
            }

            return false;
        }

        if (source is JsonElement jsonElement)
        {
            return TryGetJsonElementMember(jsonElement, memberName, out value);
        }

        if (int.TryParse(memberName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
            TryGetIndexedValue(source, index, out value))
        {
            return true;
        }

        var property = source.GetType()
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .FirstOrDefault(p =>
                p.GetIndexParameters().Length == 0 &&
                p.CanRead &&
                string.Equals(p.Name, memberName, StringComparison.OrdinalIgnoreCase));
        if (property == null)
        {
            return false;
        }

        value = property.GetValue(source);
        return true;
    }

    private static string GetCaseInsensitiveStringParam(Operator @operator, string name, string defaultValue)
    {
        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value is null)
        {
            return defaultValue;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(param.Value);
        if (unwrapped is null)
        {
            return defaultValue;
        }

        return unwrapped switch
        {
            string s => s,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? defaultValue,
            _ => Convert.ToString(unwrapped, CultureInfo.InvariantCulture) ?? defaultValue
        };
    }

    private static bool GetCaseInsensitiveBoolParam(Operator @operator, string name, bool defaultValue)
    {
        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value is null)
        {
            return defaultValue;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(param.Value);
        if (unwrapped is bool b)
        {
            return b;
        }

        return bool.TryParse(unwrapped?.ToString()?.Trim(), out var parsed) ? parsed : defaultValue;
    }

    private static bool TryGetIndexedValue(object source, int index, out object? value)
    {
        value = null;
        if (index < 0)
        {
            return false;
        }

        if (source is System.Collections.IList list)
        {
            if (index >= list.Count)
            {
                return false;
            }

            value = list[index];
            return true;
        }

        if (source is Array array)
        {
            if (index >= array.Length)
            {
                return false;
            }

            value = array.GetValue(index);
            return true;
        }

        if (source is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
        {
            if (index >= jsonArray.GetArrayLength())
            {
                return false;
            }

            value = OperatorValueConverter.ConvertJsonElement(jsonArray.EnumerateArray().ElementAt(index));
            return true;
        }

        if (source is System.Collections.IEnumerable enumerable and not string and not System.Collections.IDictionary)
        {
            var currentIndex = 0;
            foreach (var item in enumerable)
            {
                if (currentIndex == index)
                {
                    value = item;
                    return true;
                }

                currentIndex++;
            }
        }

        return false;
    }

    private static bool TryGetJsonElementMember(JsonElement element, string memberName, out object? value)
    {
        value = null;
        if (element.ValueKind == JsonValueKind.Array &&
            int.TryParse(memberName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            if (index < 0 || index >= element.GetArrayLength())
            {
                return false;
            }

            value = OperatorValueConverter.ConvertJsonElement(element.EnumerateArray().ElementAt(index));
            return true;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            value = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number when property.Value.TryGetInt64(out var longValue) => longValue,
                JsonValueKind.Number when property.Value.TryGetDouble(out var doubleValue) => doubleValue,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => property.Value
            };
            return true;
        }

        return false;
    }

    private static bool TryParseJsonValue(string text, out object? value)
    {
        value = null;
        var trimmed = text.Trim();
        if (trimmed.Length < 2 ||
            (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            value = OperatorValueConverter.ConvertJsonElement(document.RootElement);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }


    private static string NormalizeCondition(string condition)
    {
        return ConditionalBranchCore.NormalizeCondition(condition);
    }

    private static bool IsRangeCondition(string condition)
    {
        return ConditionalBranchCore.IsRangeCondition(condition);
    }

    private static bool TryResolveRangeBounds(object? raw, out double min, out double max)
    {
        min = 0;
        max = 0;
        if (raw is JsonValue jsonValue &&
            ConditionalBranchCore.TryUnwrapJsonValue(jsonValue, out var unwrapped))
        {
            raw = unwrapped;
        }

        if (raw == null)
        {
            return false;
        }

        if (raw is string text)
        {
            if (TryParseRangeText(text, out min, out max))
            {
                return true;
            }

            return TryParseJsonValue(text, out var parsedJsonRange) &&
                   TryResolveRangeBounds(parsedJsonRange, out min, out max);
        }

        if (raw is System.Collections.IList list && list.Count >= 2)
        {
            return TryConvertToDouble(list[0], out min) &&
                   TryConvertToDouble(list[1], out max);
        }

        var rangeFieldPairs = new[]
        {
            ("Min", "Max"),
            ("Minimum", "Maximum"),
            ("Lower", "Upper"),
            ("Low", "High"),
            ("RangeMin", "RangeMax"),
            ("LowerBound", "UpperBound")
        };
        foreach (var (minField, maxField) in rangeFieldPairs)
        {
            if (TryGetMemberValue(raw, minField, out var minValue) &&
                TryGetMemberValue(raw, maxField, out var maxValue) &&
                TryConvertToDouble(minValue, out min) &&
                TryConvertToDouble(maxValue, out max))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParseRangeText(string text, out double min, out double max)
    {
        min = 0;
        max = 0;
        var parts = text.Split(new[] { ',', ';', '|', '~' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2 &&
               TryConvertToDouble(parts[0], out min) &&
               TryConvertToDouble(parts[1], out max);
    }

    private static bool TryConvertToDouble(object? raw, out double value)
    {
        return ConditionalBranchCore.TryConvertToDouble(raw, out value);
    }

    private static bool TryConvertToBool(object? raw, out bool value)
    {
        return ConditionalBranchCore.TryConvertToBool(raw, out value);
    }

    private static bool IsEmpty(object? value)
    {
        return ConditionalBranchCore.IsEmpty(value);
    }

    private static bool TryRegexMatch(string actual, string pattern, bool ignoreCase, out bool matched, out string error)
    {
        matched = false;
        error = string.Empty;
        if (string.IsNullOrEmpty(pattern))
        {
            error = "Condition 'Matches' requires a non-empty regex pattern.";
            return false;
        }

        try
        {
            var options = ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None;
            matched = Regex.IsMatch(actual, pattern, options, TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException ex)
        {
            error = $"Condition 'Matches' regex is invalid: {ex.Message}";
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            error = "Condition 'Matches' regex timed out.";
            return false;
        }
    }

    private static string FormatScalar(object? value)
    {
        return ConditionalBranchCore.FormatScalar(value);
    }

    private sealed record BranchEvaluationResult(bool Success, bool Result, string Error)
    {
        public static BranchEvaluationResult Ok(bool result)
        {
            return new BranchEvaluationResult(true, result, string.Empty);
        }

        public static BranchEvaluationResult Fail(string error)
        {
            return new BranchEvaluationResult(false, false, error);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ConditionalBranchCore.TryValidateAndParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
