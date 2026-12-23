using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "变量递增",
    Description = "递增单次运行变量或项目全局 Int64 变量",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "counter",
    Version = "1.1.0")]
[OperatorGenerationDependency(typeof(VariableOperatorCore))]
[AlgorithmInfo(
    Name = "单次运行与项目全局 Int64 计数器原子递增及阈值重置",
    CoreApi = "IVariableContext.Increment / IProjectVariableSession.IncrementAtomic",
    ImplementationStrategy = "按 Scope 路由至单次运行变量表或项目全局变量会话（要求变量类型为 Int64），在递增前检查当前值是否触发大于/小于/等于阈值重置条件：触发时置为 ResetValue + Delta，否则原子累加 Delta。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "统计产线累计检测件数、OK/NG 分类计数或连续 NG 报警计数。", "配合重置阈值构建按批次容量自动回卷的循环序号发生器。" },
    UnsuitableUseCases = new[] { "浮点型累加器（本算子仅支持 64 位整数步进与阈值比较）。", "对非 Int64 类型的项目全局变量执行自增操作。" },
    KnownLimitations = new[] { "触发重置条件时，当次输出的新值 NewValue 为 ResetValue + Delta（而非单纯等于 ResetValue）。", "Project 作用域必须在有效的项目变量执行会话中运行，且目标变量需预先定义为 Int64 类型。" }
)]
[OutputPort("VariableName", "变量名", PortDataType.String, Description = "实际执行递增操作的目标变量名称。")]
[OutputPort("PreviousValue", "前值", PortDataType.Integer, Description = "本次递增或重置发生之前的变量原始 64 位整数值（未初始化运行变量默认为 0）。")]
[OutputPort("NewValue", "新值", PortDataType.Integer, Description = "本次递增或触发重置并加上增量后写入的 64 位整数新值。")]
[OutputPort("Delta", "增量", PortDataType.Integer, Description = "本次实际应用的步进增量值（正数递增，负数递减）。")]
[OutputPort("WasReset", "是否已重置", PortDataType.Boolean, Description = "本次递增前旧值是否命中了 ResetCondition 阈值条件并触发了重置。")]
[OperatorParam("Scope", "作用域", "enum", DefaultValue = "Run", Options = new[] { "Run|单次运行", "Project|项目全局" }, Description = "计数器所属生命周期作用域：Run 仅在当前执行上下文有效，Project 跨运行周期在项目级会话中原子持久更新。")]
[OperatorParam("VariableId", "变量ID", "string", Description = "Project 作用域变量的稳定 ID", DefaultValue = "")]
[OperatorParam("VariableName", "变量名", "string", Description = "计数器变量名称", DefaultValue = "counter")]
[OperatorParam("Delta", "增量", "int", Description = "每次递增的值，可为负数", DefaultValue = 1)]
[OperatorParam("ResetCondition", "重置条件", "enum", Description = "满足条件时重置计数器", DefaultValue = "None", Options = new[] { "None|不重置", "GreaterThan|大于阈值", "LessThan|小于阈值", "Equal|等于阈值" })]
[OperatorParam("ResetThreshold", "重置阈值", "int", DefaultValue = 100, Description = "触发计数器重置的比较阈值；在非 None 重置条件下与递增前的当前值进行比较。")]
[OperatorParam("ResetValue", "重置后值", "int", Description = "重置后的起始值", DefaultValue = 0)]
public class VariableIncrementOperator : OperatorBase
{
    private readonly IVariableContext _variableContext;
    private readonly IProjectVariableExecutionContextAccessor _projectVariableContextAccessor;

    public override OperatorType OperatorType => OperatorType.VariableIncrement;

    public VariableIncrementOperator(
        ILogger<VariableIncrementOperator> logger,
        IVariableContext variableContext,
        IProjectVariableExecutionContextAccessor? projectVariableContextAccessor = null) : base(logger)
    {
        _variableContext = variableContext;
        _projectVariableContextAccessor = projectVariableContextAccessor ?? new ProjectVariableExecutionContextAccessor();
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!VariableOperatorCore.TryValidateIncrementParameters(
                @operator,
                out var scope,
                out var variableIdText,
                out var variableName,
                out var delta,
                out _,
                out var normalizedResetCondition,
                out var resetThreshold,
                out var resetValue,
                out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        if (scope == VariableOperatorCore.ScopeProject)
        {
            return Task.FromResult(IncrementProjectVariable(
                @operator.Id,
                variableIdText,
                variableName,
                delta,
                normalizedResetCondition,
                resetThreshold,
                resetValue));
        }

        var currentValue = _variableContext.GetValue<long>(variableName, 0L);
        if (!TryApplyIncrement(
                currentValue,
                delta,
                normalizedResetCondition,
                resetThreshold,
                resetValue,
                value => _variableContext.SetValue(variableName, value),
                () => _variableContext.Increment(variableName, delta),
                out var newValue,
                out var wasReset,
                out var incrementError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(incrementError));
        }

        return Task.FromResult(BuildSuccess(variableName, currentValue, newValue, delta, wasReset));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!VariableOperatorCore.TryValidateIncrementParameters(
                @operator,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _,
                out var error))
        {
            return ValidationResult.Invalid(error);
        }

        return ValidationResult.Valid();
    }

    private OperatorExecutionOutput IncrementProjectVariable(
        Guid operatorId,
        string variableIdText,
        string variableName,
        long delta,
        string resetCondition,
        long resetThreshold,
        long resetValue)
    {
        var context = _projectVariableContextAccessor.Current;
        if (context == null)
        {
            return OperatorExecutionOutput.Failure("Project variable session is not available.");
        }

        if (!context.AllowWrites)
        {
            return OperatorExecutionOutput.Failure(
                "GV042: VariableIncrement with Scope='Project' is not allowed inside a ForEach SubGraph; use Scope='Local' or perform project variable writes at the top level.");
        }

        ProjectGlobalVariableDefinition definition;
        if (Guid.TryParse(variableIdText, out var variableId) &&
            context.Session.TryGetDefinition(variableId, out definition!))
        {
        }
        else if (!string.IsNullOrWhiteSpace(variableName) &&
            context.Session.TryGetDefinitionByName(variableName, out definition!))
        {
        }
        else
        {
            return OperatorExecutionOutput.Failure($"Project variable '{variableIdText}'/'{variableName}' does not exist.");
        }

        if (definition.ValueType != ProjectGlobalVariableValueType.Int64)
        {
            return OperatorExecutionOutput.Failure($"Project variable '{definition.Name}' must be Int64 for increment.");
        }

        try
        {
            var increment = context.Session.IncrementAtomic(
                definition.Id,
                delta,
                ProjectVariableUpdatedBy.VariableIncrement,
                context.RunId,
                operatorId,
                resetCondition,
                resetThreshold,
                resetValue);
            return BuildSuccess(
                definition.Name,
                increment.PreviousValue,
                increment.NewValue,
                delta,
                increment.WasReset);
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure(ex.Message);
        }
    }

    private static bool TryApplyIncrement(
        long currentValue,
        long delta,
        string resetCondition,
        long resetThreshold,
        long resetValue,
        Action<long> setValue,
        Func<long> increment,
        out long newValue,
        out bool wasReset,
        out string error)
    {
        newValue = 0L;
        wasReset = false;
        error = string.Empty;

        var shouldReset = ShouldReset(currentValue, resetCondition, resetThreshold);
        if (shouldReset)
        {
            if (!VariableOperatorCore.TryAddInt64Checked(resetValue, delta, out newValue))
            {
                error = $"ResetValue ({resetValue}) + Delta ({delta}) overflows Int64 range.";
                return false;
            }

            setValue(newValue);
            wasReset = true;
            return true;
        }

        try
        {
            newValue = increment();
            return true;
        }
        catch (OverflowException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool ShouldReset(long currentValue, string resetCondition, long resetThreshold)
    {
        return resetCondition.Trim().ToLowerInvariant() switch
        {
            "greaterthan" => currentValue > resetThreshold,
            "lessthan" => currentValue < resetThreshold,
            "equal" => currentValue == resetThreshold,
            _ => false
        };
    }

    private OperatorExecutionOutput BuildSuccess(string variableName, long previousValue, long newValue, long delta, bool wasReset)
    {
        Logger.LogDebug("[VariableIncrement] {VariableName}: {PreviousValue} + {Delta} = {NewValue}",
            variableName, previousValue, delta, newValue);

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["VariableName"] = variableName,
            ["PreviousValue"] = previousValue,
            ["NewValue"] = newValue,
            ["Delta"] = delta,
            ["WasReset"] = wasReset,
            ["CycleCount"] = _variableContext.CycleCount
        });
    }
}
