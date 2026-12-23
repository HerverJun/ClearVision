// DelayOperator.cs
// 延时算子
// 按配置阻塞或延迟流程执行指定时间
// 作者：蘅芜君
using System.Diagnostics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "延时",
    Description = "等待指定时间后继续执行，常用于通信前等待下位机就绪",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "timer",
    Keywords = new[] { "延时", "等待", "暂停", "定时", "休眠", "Delay", "Wait", "Sleep", "Timer" },
    Version = "1.0.1"
)]
[OperatorGenerationDependency(typeof(FlowTimingCore))]
[AlgorithmInfo(
    Name = "基于 Task.Delay 的协作式异步非阻塞延时与数据流透传",
    CoreApi = "System.Threading.Tasks.Task.Delay(ms, cancellationToken) + Stopwatch + PreserveFlowValue",
    ImplementationStrategy = "校验延时毫秒数在 [0, 60000] 合法区间并归一化 Input 端口后，使用绑定取消令牌的异步计时器挂起当前分支而不阻塞线程池工作线程，唤醒后以单调时钟 Stopwatch 测算实际经过毫秒数并安全透传可选上游输入。",
    TimeComplexity = "O(1) CPU 开销，挂起等待墙钟时间约为配置的 Milliseconds",
    TypicalLatency = "配置的 Milliseconds + 操作系统定时器调度抖动（通常 1~15 ms）",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "触发光源、气缸动作或 PLC 写寄存器后等待机械稳定或下位机状态就绪。", "在串行轮询或外部请求之间插入受控节流间隔。" },
    UnsuitableUseCases = new[] { "要求微秒级硬实时精确定时的硬件同步触发（受操作系统时钟切片与 GC 抖动影响）。", "超过 60 秒的超长挂起等待（应改用外部事件触发或 PLC 轮询等待模式）。" },
    KnownLimitations = new[] { "单次最大延时上限为 60000 ms（60 秒），超出范围将直接校验失败。", "未连接 Input 输入或输入为 null 时，Output 端口将输出空字符串而非 null。" }
)]
[InputPort("Input", "透传输入", PortDataType.Any, IsRequired = false, Description = "可选的上游透传载荷；传入图像包装对象时自动维护引用计数并在延时结束后原样输出。")]
[OutputPort("Output", "透传输出", PortDataType.Any, Description = "延时结束后原样透传的 Input 数据；未连线或输入为 null 时输出空字符串。")]
[OutputPort("ElapsedMs", "实际耗时(ms)", PortDataType.Integer, Description = "本次异步等待从开始到唤醒的实际单调耗时（毫秒）。")]
[OperatorParam("Milliseconds", "延时毫秒", "int", DefaultValue = 200, Min = 0, Max = 60000, Description = "流程在此节点异步暂停等待的时长（单位毫秒，有效范围 0~60000）。")]
public class DelayOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.Delay;

    public DelayOperator(ILogger<DelayOperator> logger) : base(logger) { }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!FlowTimingCore.NormalizeInputPortInPlace(inputs, "Input", out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (!FlowTimingCore.TryValidateDelayMilliseconds(@operator, out var ms, out var msError))
        {
            return OperatorExecutionOutput.Failure(msError);
        }

        var startTimestamp = Stopwatch.GetTimestamp();
        await Task.Delay(ms, cancellationToken);
        var elapsed = FlowTimingCore.ComputeElapsedMilliseconds(Stopwatch.GetElapsedTime(startTimestamp));

        object? input = null;
        if (inputs != null && inputs.TryGetValue("Input", out var v))
        {
            input = v;
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Output"] = input != null ? PreserveFlowValue(input) : string.Empty,
            ["ElapsedMs"] = elapsed
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!FlowTimingCore.TryValidateDelayMilliseconds(@operator, out _, out var msError))
        {
            return ValidationResult.Invalid(msError);
        }

        return ValidationResult.Valid();
    }
}
