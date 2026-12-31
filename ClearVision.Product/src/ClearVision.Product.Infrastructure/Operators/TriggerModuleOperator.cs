// TriggerModuleOperator.cs
// 触发模块算子
// 管理软件触发、定时触发与外部触发流程
using System.Collections.Concurrent;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 触发模块算子（流程内节点级节流与电平门控）。
/// <para>
/// 适用场景：在流程执行到本节点时，按 <c>Software</c>（每次触发）、<c>Timer</c>（最小时间间隔节流）或
/// <c>ExternalSignal</c>（上游 PLC/IO 布尔信号评估）输出布尔端口 <c>Triggered</c>，通常配合条件分支控制下游存图、统计或输出频率。
/// </para>
/// <para>
/// 适用边界：本算子仅执行节点级被动状态评估，不会在后台主动唤醒工作流，也不控制工业相机硬件采图或物理等待触发；
/// 相机硬件触发/软触发/串口光电触发请在相机绑定设置与 <see cref="ImageAcquisitionOperator"/> 中配置。
/// </para>
/// </summary>
[OperatorMeta(
    DisplayName = "触发模块",
    Description = "生成软件、定时或外部触发信号。",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "trigger",
    Keywords = new[] { "trigger", "start", "timer", "external signal" },
    Version = "1.0.2"
)]
[OperatorGenerationDependency(typeof(FlowTimingCore))]
[AlgorithmInfo(
    Name = "基于实例状态隔离的软件、定时间隔与外部电平触发状态机",
    CoreApi = "ExecutionStateKey 状态隔离 + UTC 时间戳间隔门控 + OperatorValueConverter.TryParseIndustrialBoolean",
    ImplementationStrategy = "按算子实例维护上次触发 UTC 时刻与累计触发计数：Software 模式每次调用恒触发；Timer 模式首次调用立即触发，后续根据 AutoRepeat 与距上次触发间隔是否达到 Interval 毫秒决定是否再次触发；ExternalSignal 模式强制校验并解析上游工业布尔信号，空闲超 30 分钟的状态自动回收。",
    TimeComplexity = "单次评估 O(1)；每 5 分钟惰性清理过期实例状态 O(M)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1) 每算子实例",
    SuitableUseCases = new[] { "在轮询工作流中以固定最小时间间隔（Timer）节流控制采样、存图或状态上报频率。", "接收上游 PLC/IO 布尔读数作为外部触发源（ExternalSignal）并累计有效触发次数与 UTC 时间戳。" },
    UnsuitableUseCases = new[] { "独立于流程调用之外主动后台唤醒工作流（本算子需在流程执行到该节点时被动评估触发状态，不自带后台定时线程）。", "未触发时自动短路跳过下游（需配合条件分支消费 Triggered 端口实现跳过）。" },
    KnownLimitations = new[] { "ExternalSignal 模式下必须连接并提供可解析为工业布尔值的 Signal 输入，否则直接返回执行失败。", "输出 Triggered=false 时算子本身仍返回 Success，下游若需阻断执行必须显式根据 Triggered 信号做分支判断。" }
)]
[InputPort("Signal", "外部信号", PortDataType.Boolean, IsRequired = false, Description = "外部触发信号输入（支持布尔、1/0、OK/NG 等工业布尔值）；在 ExternalSignal 模式下为必填项。")]
[OutputPort("Triggered", "已触发", PortDataType.Boolean, Description = "本次节点评估是否满足当前触发模式条件并产生有效触发脉冲。")]
[OutputPort("Timestamp", "触发时间戳", PortDataType.String, Description = "本次节点执行评估时刻的 ISO-8601 UTC 标准时间戳字符串。")]
[OutputPort("TriggerCount", "累计触发次数", PortDataType.Integer, Description = "当前算子实例在会话有效期内累计判定为 Triggered=true 的总次数。")]
[OperatorParam("TriggerMode", "Trigger Mode", "enum", DefaultValue = "Software", Options = new[] { "Software|软件触发", "Timer|定时触发", "ExternalSignal|外部信号" }, Description = "触发源模式：Software 每次必触发，Timer 按最小时间间隔触发，ExternalSignal 依上游 Signal 真假触发。")]
[OperatorParam("Interval", "Interval (ms)", "int", DefaultValue = 1000, Min = 1, Max = 3600000, Description = "Timer 定时触发模式下两次有效触发之间的最小时间间隔（毫秒，范围 1~3600000）。")]
[OperatorParam("AutoRepeat", "Auto Repeat", "bool", DefaultValue = true, Description = "Timer 模式下首次触发后是否允许周期性重复触发；设为 false 时仅在首次调用触发一次。")]
public class TriggerModuleOperator : OperatorBase
{
    private static readonly TimeSpan StateTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);
    private const int MaxStates = 10_000;

    private readonly ConcurrentDictionary<ExecutionStateKey, TriggerModuleState> _states = new();
    private readonly object _cleanupSync = new();
    private long _lastCleanupTimestamp;

    public override OperatorType OperatorType => OperatorType.TriggerModule;

    public TriggerModuleOperator(ILogger<TriggerModuleOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!FlowTimingCore.NormalizeInputPortInPlace(inputs, "Signal", out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        var rawMode = GetStringParam(@operator, "TriggerMode", "Software");
        if (!FlowTimingCore.TryParseTriggerMode(rawMode, out var mode, out var modeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(modeError));
        }

        var intervalMs = FlowTimingCore.DefaultTriggerIntervalMs;
        if (mode == TriggerModuleMode.Timer &&
            !FlowTimingCore.TryValidateTriggerInterval(@operator, out intervalMs, out var intervalError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(intervalError));
        }

        var autoRepeat = GetBoolParam(@operator, "AutoRepeat", true);

        var signalValue = false;
        if (mode == TriggerModuleMode.ExternalSignal && !TryGetSignalInput(inputs, out signalValue))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Signal input is required in ExternalSignal mode."));
        }

        var now = DateTime.UtcNow;
        var nowTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        var triggered = false;
        var count = 0;
        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);

        while (true)
        {
            var state = _states.GetOrAdd(stateKey, _ => new TriggerModuleState(nowTimestamp));
            lock (state.SyncRoot)
            {
                if (state.IsEvicted)
                {
                    continue;
                }

                triggered = mode switch
                {
                    TriggerModuleMode.Software => true,
                    TriggerModuleMode.Timer => ShouldTriggerByMonotonicTimer(
                        state.TriggerCount,
                        state.LastTriggerTimestamp,
                        nowTimestamp,
                        intervalMs,
                        autoRepeat),
                    TriggerModuleMode.ExternalSignal => signalValue,
                    _ => throw new InvalidOperationException($"Unsupported trigger mode: {mode}")
                };

                if (triggered)
                {
                    if (state.TriggerCount == int.MaxValue)
                    {
                        return Task.FromResult(OperatorExecutionOutput.Failure("TriggerCount overflowed Int32.MaxValue."));
                    }

                    state.LastTriggerTimestamp = nowTimestamp;
                    state.TriggerCount++;
                }

                count = state.TriggerCount;
                state.UpdateLastAccessedTimestamp(nowTimestamp);
                break;
            }
        }

        TryCleanupStaleStates(nowTimestamp, force: _states.Count > MaxStates);

        var output = new Dictionary<string, object>
        {
            { "Triggered", triggered },
            { "Timestamp", now.ToString("O") },
            { "TriggerCount", count },
            { "StateScope", "Project/Session/Flow/Run/Operator" },
            { "StateKey", stateKey.ToString() }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var rawMode = GetStringParam(@operator, "TriggerMode", "Software");
        if (!FlowTimingCore.TryParseTriggerMode(rawMode, out var mode, out var modeError))
        {
            return ValidationResult.Invalid(modeError);
        }

        if (mode == TriggerModuleMode.Timer &&
            !FlowTimingCore.TryValidateTriggerInterval(@operator, out _, out var intervalError))
        {
            return ValidationResult.Invalid(intervalError);
        }

        return ValidationResult.Valid();
    }

    private static bool ShouldTriggerByMonotonicTimer(
        int triggerCount,
        long lastTriggerTimestamp,
        long nowTimestamp,
        int intervalMs,
        bool autoRepeat)
    {
        if (triggerCount == 0)
        {
            return true;
        }

        if (!autoRepeat)
        {
            return false;
        }

        return System.Diagnostics.Stopwatch.GetElapsedTime(lastTriggerTimestamp, nowTimestamp).TotalMilliseconds >= intervalMs;
    }

    private void TryCleanupStaleStates(long nowTimestamp, bool force)
    {
        var lastCleanup = Interlocked.Read(ref _lastCleanupTimestamp);
        if (!force && lastCleanup != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastCleanup, nowTimestamp) < CleanupInterval)
        {
            return;
        }

        lock (_cleanupSync)
        {
            lastCleanup = Interlocked.Read(ref _lastCleanupTimestamp);
            if (!force && lastCleanup != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastCleanup, nowTimestamp) < CleanupInterval)
            {
                return;
            }

            foreach (var entry in _states)
            {
                var state = entry.Value;
                if (System.Diagnostics.Stopwatch.GetElapsedTime(state.ReadLastAccessedTimestamp(), nowTimestamp) <= StateTtl)
                {
                    continue;
                }

                var shouldRemove = false;
                lock (state.SyncRoot)
                {
                    if (!state.IsEvicted &&
                        System.Diagnostics.Stopwatch.GetElapsedTime(state.ReadLastAccessedTimestamp(), nowTimestamp) > StateTtl)
                    {
                        state.IsEvicted = true;
                        shouldRemove = true;
                    }
                }

                if (shouldRemove)
                {
                    _states.TryRemove(KeyValuePair.Create(entry.Key, state));
                }
            }

            // 仍超出容量上限时按最久未访问快照淘汰，避免高基数 StateKey 无界增长
            if (_states.Count > MaxStates)
            {
                var excess = _states.Count - MaxStates;
                var oldest = _states
                    .Select(e => (Entry: e, LastAccessed: e.Value.ReadLastAccessedTimestamp()))
                    .OrderBy(x => x.LastAccessed)
                    .Take(excess)
                    .ToArray();

                foreach (var candidate in oldest)
                {
                    var state = candidate.Entry.Value;
                    var shouldRemove = false;
                    lock (state.SyncRoot)
                    {
                        if (!state.IsEvicted)
                        {
                            state.IsEvicted = true;
                            shouldRemove = true;
                        }
                    }

                    if (shouldRemove)
                    {
                        _states.TryRemove(KeyValuePair.Create(candidate.Entry.Key, state));
                    }
                }
            }

            Interlocked.Exchange(ref _lastCleanupTimestamp, nowTimestamp);
        }
    }

    private static bool TryGetSignalInput(Dictionary<string, object>? inputs, out bool signal)
    {
        signal = false;

        if (inputs == null)
        {
            return false;
        }

        if (inputs.TryGetValue("Signal", out var signalObj) && TryConvertToBool(signalObj, out signal))
        {
            return true;
        }

        return false;
    }

    private static bool TryConvertToBool(object? raw, out bool value)
    {
        return OperatorValueConverter.TryParseIndustrialBoolean(raw, out value);
    }

    private sealed class TriggerModuleState
    {
        private long _lastAccessedTimestamp;

        public TriggerModuleState(long initialTimestamp)
        {
            _lastAccessedTimestamp = initialTimestamp;
        }

        public object SyncRoot { get; } = new();
        public long LastTriggerTimestamp { get; set; }
        public int TriggerCount { get; set; }
        public bool IsEvicted { get; set; }

        public long ReadLastAccessedTimestamp() => Interlocked.Read(ref _lastAccessedTimestamp);

        public void UpdateLastAccessedTimestamp(long timestamp) => Interlocked.Exchange(ref _lastAccessedTimestamp, timestamp);
    }
}

