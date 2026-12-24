using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Core.Interfaces;

/// <summary>
/// Coordinates communication runtime invalidation and shutdown across PLC,
/// Modbus, Serial, and TCP transports when profiles change or the host exits.
/// </summary>
public interface ICommunicationLifecycleCoordinator : IAsyncDisposable
{
    /// <summary>
    /// Invalidates stale connections after communication profiles have been saved.
    /// Does not block on long-running active leases.
    /// </summary>
    Task OnProfilesUpdatedAsync(
        ExecutionResourceProfilesConfig updatedProfiles,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the combined runtime connection state snapshot for PLC and Modbus pools.
    /// Keys follow normalized pool keys (e.g. "S7:host:port:cpu:rack:slot", "MC:host:port", "FINS:host:port", "MODBUS:host:port").
    /// </summary>
    IReadOnlyDictionary<string, bool> GetPlcConnectionStateSnapshot();
}
