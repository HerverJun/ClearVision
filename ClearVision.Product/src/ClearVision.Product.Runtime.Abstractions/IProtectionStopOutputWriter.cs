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

public sealed record ProtectionStopOutputResult(
    bool Attempted,
    bool Succeeded,
    string? Message = null);

/// <summary>
/// 跨端保护停机 PLC/Modbus 输出写入抽象，复用已有连接池租约锁执行单次停机/报警信号输出。
/// </summary>
public interface IProtectionStopOutputWriter
{
    Task<ProtectionStopOutputResult> TryWriteProtectionStopAsync(
        ProtectionStopOutputRequest request,
        CancellationToken cancellationToken = default);
}
