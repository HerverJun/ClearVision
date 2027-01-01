using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Outcomes;

namespace ClearVision.Product.Core.Services;

public sealed record RuntimeProtectionOptions(
    bool ApplyProtectionRules = true,
    int StopOnConsecutiveNg = 0,
    int MissingMaterialTimeoutSeconds = RuntimeConfig.DefaultMissingMaterialTimeoutSeconds,
    int ConsecutiveFailureStopThreshold = RuntimeConfig.DefaultConsecutiveFailureStopThreshold)
{
    public static RuntimeProtectionOptions FromRuntimeConfig(RuntimeConfig? config)
    {
        if (config == null)
        {
            return new RuntimeProtectionOptions();
        }

        return new RuntimeProtectionOptions(
            config.ApplyProtectionRules,
            Math.Max(0, config.StopOnConsecutiveNg),
            Math.Max(0, config.MissingMaterialTimeoutSeconds),
            Math.Max(0, config.ConsecutiveFailureStopThreshold));
    }
}

public sealed class RuntimeProtectionTracker
{
    public int ConsecutiveNgCount { get; set; }

    public int ConsecutiveFailureCount { get; set; }

    public DateTimeOffset? MissingMaterialWaitStartedAtUtc { get; set; }

    public double? MissingMaterialElapsedSeconds { get; set; }

    public void ResetMissingMaterialWait()
    {
        MissingMaterialWaitStartedAtUtc = null;
        MissingMaterialElapsedSeconds = null;
    }

    public void ResetAll()
    {
        ConsecutiveNgCount = 0;
        ConsecutiveFailureCount = 0;
        ResetMissingMaterialWait();
    }
}

public sealed record RuntimeProtectionDecision(
    bool ShouldStop,
    RuntimeStatus TargetStatus,
    string? StopReasonCode,
    string? StopReasonMessage,
    string? RecoveryAction,
    int ConsecutiveNgCount,
    int ConsecutiveFailureCount,
    double? MissingMaterialElapsedSeconds,
    string? ProtectionStopOutputStatus = null,
    string? ProtectionStopOutputMessage = null)
{
    public static RuntimeProtectionDecision Continue(RuntimeProtectionTracker tracker) =>
        new(
            ShouldStop: false,
            TargetStatus: RuntimeStatus.Running,
            StopReasonCode: null,
            StopReasonMessage: null,
            RecoveryAction: null,
            ConsecutiveNgCount: tracker.ConsecutiveNgCount,
            ConsecutiveFailureCount: tracker.ConsecutiveFailureCount,
            MissingMaterialElapsedSeconds: tracker.MissingMaterialElapsedSeconds);
}

/// <summary>
/// 跨端统一的纯托管运行保护评估器（Studio InspectionWorker / ContinuousInspectionWorker 与 Station RuntimeHost 共享）。
/// </summary>
public static class RuntimeProtectionEvaluator
{
    public static RuntimeProtectionDecision EvaluateOutcome(
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        InspectionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tracker);

        tracker.ResetMissingMaterialWait();

        if (outcome.Execution is ExecutionOutcome.Failed or ExecutionOutcome.TimedOut)
        {
            return EvaluateFailure(
                options,
                tracker,
                errorMessage: outcome.Message ?? "检测流程执行失败");
        }

        if (outcome.Execution is ExecutionOutcome.Cancelled or ExecutionOutcome.Skipped)
        {
            tracker.ConsecutiveFailureCount = 0;
            return RuntimeProtectionDecision.Continue(tracker);
        }

        tracker.ConsecutiveFailureCount = 0;

        if (outcome.Decision == DecisionOutcome.Ok)
        {
            tracker.ConsecutiveNgCount = 0;
            return RuntimeProtectionDecision.Continue(tracker);
        }

        if (outcome.Decision == DecisionOutcome.Ng)
        {
            tracker.ConsecutiveNgCount++;
            if (options.ApplyProtectionRules &&
                options.StopOnConsecutiveNg > 0 &&
                tracker.ConsecutiveNgCount >= options.StopOnConsecutiveNg)
            {
                return new RuntimeProtectionDecision(
                    ShouldStop: true,
                    TargetStatus: RuntimeStatus.Stopped,
                    StopReasonCode: RuntimeStopReasonCodes.ProtectionConsecutiveNg,
                    StopReasonMessage: $"连续 NG 达到阈值（{tracker.ConsecutiveNgCount}/{options.StopOnConsecutiveNg}），已触发保护停机。",
                    RecoveryAction: "确认连续 NG 工件并清理产线后复位重启。",
                    ConsecutiveNgCount: tracker.ConsecutiveNgCount,
                    ConsecutiveFailureCount: tracker.ConsecutiveFailureCount,
                    MissingMaterialElapsedSeconds: null);
            }
        }

        return RuntimeProtectionDecision.Continue(tracker);
    }

    public static RuntimeProtectionDecision EvaluateMissingMaterialWait(
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tracker);

        tracker.MissingMaterialWaitStartedAtUtc ??= nowUtc;
        var elapsedSeconds = Math.Max(0d, (nowUtc - tracker.MissingMaterialWaitStartedAtUtc.Value).TotalSeconds);
        tracker.MissingMaterialElapsedSeconds = elapsedSeconds;

        if (options.ApplyProtectionRules &&
            options.MissingMaterialTimeoutSeconds > 0 &&
            elapsedSeconds >= options.MissingMaterialTimeoutSeconds)
        {
            return new RuntimeProtectionDecision(
                ShouldStop: true,
                TargetStatus: RuntimeStatus.Stopped,
                StopReasonCode: RuntimeStopReasonCodes.ProtectionMissingMaterial,
                StopReasonMessage: $"等料超时（已等待 {elapsedSeconds:F0} 秒，阈值 {options.MissingMaterialTimeoutSeconds} 秒），已触发缺料保护停机。",
                RecoveryAction: "检查来料感应器、触发信号及供料通道后复位重启。",
                ConsecutiveNgCount: tracker.ConsecutiveNgCount,
                ConsecutiveFailureCount: tracker.ConsecutiveFailureCount,
                MissingMaterialElapsedSeconds: elapsedSeconds);
        }

        return RuntimeProtectionDecision.Continue(tracker);
    }

    public static RuntimeProtectionDecision EvaluateFailure(
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        string? errorMessage = null,
        bool isCameraStreamLost = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tracker);

        tracker.ConsecutiveFailureCount++;
        var detail = string.IsNullOrWhiteSpace(errorMessage)
            ? "设备或流程执行异常"
            : errorMessage.Trim();

        if (options.ApplyProtectionRules &&
            options.ConsecutiveFailureStopThreshold > 0 &&
            tracker.ConsecutiveFailureCount >= options.ConsecutiveFailureStopThreshold)
        {
            return new RuntimeProtectionDecision(
                ShouldStop: true,
                TargetStatus: RuntimeStatus.Faulted,
                StopReasonCode: isCameraStreamLost
                    ? RuntimeStopReasonCodes.CameraStreamLost
                    : RuntimeStopReasonCodes.ProtectionConsecutiveFailure,
                StopReasonMessage: isCameraStreamLost
                    ? $"相机采集流连续中断达到 {tracker.ConsecutiveFailureCount} 次，已触发故障停机：{detail}"
                    : $"连续硬件或执行异常达到熔断阈值（{tracker.ConsecutiveFailureCount}/{options.ConsecutiveFailureStopThreshold}）：{detail}",
                RecoveryAction: isCameraStreamLost
                    ? "检查相机网线、供电及连接状态后重新启动。"
                    : "排查异常算子或设备连接状态，确认故障解除后重新启动。",
                ConsecutiveNgCount: tracker.ConsecutiveNgCount,
                ConsecutiveFailureCount: tracker.ConsecutiveFailureCount,
                MissingMaterialElapsedSeconds: tracker.MissingMaterialElapsedSeconds);
        }

        return RuntimeProtectionDecision.Continue(tracker);
    }
}
