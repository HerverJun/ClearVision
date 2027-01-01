using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Coordinates profile invalidation and graceful shutdown across all communication transports.
/// </summary>
public sealed class CommunicationLifecycleCoordinator : ICommunicationLifecycleCoordinator
{
    private readonly ITcpDeviceManager _tcpDeviceManager;
    private readonly ILogger<CommunicationLifecycleCoordinator> _logger;

    public CommunicationLifecycleCoordinator(
        ITcpDeviceManager tcpDeviceManager,
        ILogger<CommunicationLifecycleCoordinator> logger)
    {
        _tcpDeviceManager = tcpDeviceManager ?? throw new ArgumentNullException(nameof(tcpDeviceManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task OnProfilesUpdatedAsync(
        ExecutionResourceProfilesConfig updatedProfiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updatedProfiles);

        // Non-blocking invalidation for PLC/Modbus/Serial pools so HTTP save never hangs on active leases.
        PlcCommunicationOperatorBase.InvalidateConnectionPool();
        ModbusCommunicationOperator.ClearConnectionPool();
        SerialCommunicationOperator.ClearSharedPortPool();

        try
        {
            await _tcpDeviceManager.ReconcileProfilesAsync(
                (IReadOnlyList<TcpCommunicationProfile>?)updatedProfiles.TcpProfiles ?? Array.Empty<TcpCommunicationProfile>(),
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TCP profile runtime reconciliation encountered an error.");
        }
    }

    public IReadOnlyDictionary<string, bool> GetPlcConnectionStateSnapshot()
    {
        var combined = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in PlcCommunicationOperatorBase.GetConnectionStateSnapshot())
        {
            combined[pair.Key] = pair.Value;
        }

        foreach (var pair in ModbusCommunicationOperator.GetConnectionStateSnapshot())
        {
            combined[pair.Key] = pair.Value;
        }

        return combined;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            PlcCommunicationOperatorBase.StopHeartbeat();
            PlcCommunicationOperatorBase.InvalidateConnectionPool();
            ModbusCommunicationOperator.StopHeartbeat();
            ModbusCommunicationOperator.ClearConnectionPool();
            SerialCommunicationOperator.ClearSharedPortPool();
            await _tcpDeviceManager.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Communication lifecycle coordinator shutdown encountered an error.");
        }
    }
}

/// <summary>
/// Starts TCP profiles configured with ConnectOnStartup when the host starts.
/// </summary>
public sealed class TcpStartupHostedService : IHostedService
{
    private readonly ITcpDeviceManager _tcpDeviceManager;
    private readonly ILogger<TcpStartupHostedService> _logger;

    public TcpStartupHostedService(
        ITcpDeviceManager tcpDeviceManager,
        ILogger<TcpStartupHostedService> logger)
    {
        _tcpDeviceManager = tcpDeviceManager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await _tcpDeviceManager.StartAutoConnectProfilesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Auto-starting TCP profiles failed.");
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        PlcCommunicationOperatorBase.StopHeartbeat();
        PlcCommunicationOperatorBase.InvalidateConnectionPool();
        ModbusCommunicationOperator.StopHeartbeat();
        ModbusCommunicationOperator.ClearConnectionPool();
        SerialCommunicationOperator.ClearSharedPortPool();
        return Task.CompletedTask;
    }
}
