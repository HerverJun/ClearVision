namespace ClearVision.Product.Runtime.Abstractions;

public sealed record ProtectionStopOutputBinding(
    string? PlcProfileId,
    string? PlcAddress,
    string? PlcValue);

public sealed record ProtectionStopOutputRequest(
    string? PlcProfileId,
    string? PlcAddress,
    string? PlcValue,
    string StopReasonCode,
    string? StopReasonMessage = null,
    Guid? ProjectId = null,
    string? StationId = null);

public static class ProtectionStopOutputStatuses
{
    public const string NotConfigured = "NotConfigured";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Unknown = "Unknown";
}

public sealed record ProtectionStopOutputResult(
    bool Attempted,
    bool Succeeded,
    string? Message = null,
    string? Status = null)
{
    public string EffectiveStatus =>
        !string.IsNullOrWhiteSpace(Status)
            ? Status!
            : !Attempted
                ? ProtectionStopOutputStatuses.NotConfigured
                : Succeeded
                    ? ProtectionStopOutputStatuses.Succeeded
                    : ProtectionStopOutputStatuses.Failed;
}

/// <summary>
/// 跨端保护停机 PLC/Modbus 输出写入抽象，复用已有连接池租约锁执行单次停机/报警信号输出。
/// </summary>
public interface IProtectionStopOutputWriter
{
    Task<ProtectionStopOutputResult> TryWriteProtectionStopAsync(
        ProtectionStopOutputRequest request,
        CancellationToken cancellationToken = default);
}
