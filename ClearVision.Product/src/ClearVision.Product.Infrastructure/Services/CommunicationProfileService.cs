using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Unified communication profile service shared across Desktop and Station hosts.
/// Owns reading, validating, persisting, cache/connection invalidation, selectable dropdown options,
/// and live PLC/Serial connectivity probing (S7 / MC / FINS / Modbus TCP / Serial; probing methods in CommunicationProfileDraftTester.cs).
/// </summary>
public sealed partial class CommunicationProfileService : ICommunicationProfileService
{
    private readonly IConfigurationService _configurationService;
    private readonly ICommunicationLifecycleCoordinator _lifecycleCoordinator;
    private readonly ILogger<CommunicationProfileService> _logger;
    private readonly Func<PlcExecutionResourceProfile, CancellationToken, Task<PlcProbeOutcome>> _plcProbe;
    private readonly Func<SerialExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>> _serialProbe;

    public CommunicationProfileService(
        IConfigurationService configurationService,
        ICommunicationLifecycleCoordinator lifecycleCoordinator,
        ILogger<CommunicationProfileService> logger)
        : this(configurationService, lifecycleCoordinator, logger, null, null)
    {
    }

    internal CommunicationProfileService(
        IConfigurationService configurationService,
        ICommunicationLifecycleCoordinator lifecycleCoordinator,
        ILogger<CommunicationProfileService> logger,
        Func<PlcExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? plcProbe)
        : this(configurationService, lifecycleCoordinator, logger, plcProbe, null)
    {
    }

    internal CommunicationProfileService(
        IConfigurationService configurationService,
        ICommunicationLifecycleCoordinator lifecycleCoordinator,
        ILogger<CommunicationProfileService> logger,
        Func<PlcExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? plcProbe,
        Func<SerialExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? serialProbe)
    {
        _configurationService = configurationService ?? throw new ArgumentNullException(nameof(configurationService));
        _lifecycleCoordinator = lifecycleCoordinator ?? throw new ArgumentNullException(nameof(lifecycleCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _plcProbe = plcProbe == null
            ? ProbePlcDefaultDetailedAsync
            : async (profile, ct) =>
            {
                var (success, message) = await plcProbe(profile, ct);
                return new PlcProbeOutcome(success, message, success, null);
            };
        _serialProbe = serialProbe ?? ProbeSerialDefaultAsync;
    }

    public async Task<CommunicationProfilesSnapshot> GetProfilesAsync(CancellationToken cancellationToken = default)
    {
        var read = await _configurationService.ReadAsync(cancellationToken);
        if (!read.IsHealthy || read.Config == null)
        {
            return new CommunicationProfilesSnapshot(
                false,
                read.ErrorCode,
                read.Message,
                read.Config?.Revision ?? 0,
                Array.Empty<PlcExecutionResourceProfile>(),
                Array.Empty<TcpCommunicationProfile>(),
                Array.Empty<SerialExecutionResourceProfile>());
        }

        var config = read.Config;
        config.Normalize();
        return new CommunicationProfilesSnapshot(
            true,
            null,
            null,
            config.Revision,
            ClonePlcProfiles(config.ExecutionResources.PlcProfiles),
            CloneTcpProfiles(config.ExecutionResources.TcpProfiles),
            CloneSerialProfiles(config.ExecutionResources.SerialProfiles));
    }

    public async Task<CommunicationProfilesSaveResult> SaveProfilesAsync(
        long expectedRevision,
        IReadOnlyList<PlcExecutionResourceProfile> plcProfiles,
        IReadOnlyList<TcpCommunicationProfile> tcpProfiles,
        IReadOnlyList<SerialExecutionResourceProfile> serialProfiles,
        CancellationToken cancellationToken = default)
    {
        // Validate BEFORE normalization mutates empty/invalid fields.
        var rawPlc = (plcProfiles ?? Array.Empty<PlcExecutionResourceProfile>()).Where(p => p != null).ToList();
        var rawTcp = (tcpProfiles ?? Array.Empty<TcpCommunicationProfile>()).Where(p => p != null).ToList();
        var rawSerial = (serialProfiles ?? Array.Empty<SerialExecutionResourceProfile>()).Where(p => p != null).ToList();

        var validationErrors = CommunicationProfileValidator.ValidateAll(rawPlc, rawTcp, rawSerial);
        if (validationErrors.Count > 0)
        {
            return new CommunicationProfilesSaveResult(
                false,
                false,
                "APP_CONFIG_VALIDATION_FAILED",
                "通讯 Profile 配置校验失败。",
                expectedRevision,
                validationErrors,
                rawPlc,
                rawTcp,
                rawSerial);
        }

        var clonedPlc = ClonePlcProfiles(rawPlc);
        var clonedTcp = CloneTcpProfiles(rawTcp);
        var clonedSerial = CloneSerialProfiles(rawSerial);

        var mutation = await _configurationService.MutateAsync(
            expectedRevision,
            candidate =>
            {
                candidate.ExecutionResources ??= new ExecutionResourceProfilesConfig();
                candidate.ExecutionResources.PlcProfiles = ClonePlcProfiles(clonedPlc);
                candidate.ExecutionResources.TcpProfiles = CloneTcpProfiles(clonedTcp);
                candidate.ExecutionResources.SerialProfiles = CloneSerialProfiles(clonedSerial);
            },
            candidate => CommunicationProfileValidator.ValidateAll(
                candidate.ExecutionResources.PlcProfiles,
                candidate.ExecutionResources.TcpProfiles,
                candidate.ExecutionResources.SerialProfiles),
            cancellationToken);

        if (!mutation.IsSuccess || mutation.Config == null)
        {
            return new CommunicationProfilesSaveResult(
                false,
                false,
                mutation.ErrorCode,
                mutation.Message ?? "保存通讯 Profile 失败。",
                mutation.ActualRevision ?? expectedRevision,
                mutation.ValidationErrors ?? Array.Empty<AppConfigValidationError>(),
                clonedPlc,
                clonedTcp,
                clonedSerial);
        }

        if (!mutation.IsNoOp)
        {
            await _lifecycleCoordinator.OnProfilesUpdatedAsync(
                mutation.Config.ExecutionResources,
                CancellationToken.None);
        }

        return new CommunicationProfilesSaveResult(
            true,
            mutation.IsNoOp,
            null,
            mutation.IsNoOp ? "通讯 Profile 未发生变化。" : "通讯 Profile 已保存并同步运行态。",
            mutation.ActualRevision ?? expectedRevision,
            Array.Empty<AppConfigValidationError>(),
            ClonePlcProfiles(mutation.Config.ExecutionResources.PlcProfiles),
            CloneTcpProfiles(mutation.Config.ExecutionResources.TcpProfiles),
            CloneSerialProfiles(mutation.Config.ExecutionResources.SerialProfiles));
    }

    public async Task<CommunicationProfileOptionsSnapshot> GetSelectableOptionsAsync(
        CancellationToken cancellationToken = default)
    {
        var snapshot = await GetProfilesAsync(cancellationToken);
        if (!snapshot.IsHealthy)
        {
            return new CommunicationProfileOptionsSnapshot(
                Array.Empty<CommunicationProfileOption>(),
                Array.Empty<CommunicationProfileOption>(),
                Array.Empty<CommunicationProfileOption>());
        }

        var plcOptions = snapshot.PlcProfiles
            .Select(p => new CommunicationProfileOption(
                p.Id,
                string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name,
                p.Protocol,
                $"{p.Host}:{p.Port}",
                p.Enabled,
                Description: p.Description,
                AllowSandboxLiveTest: p.AllowSandboxLiveTest,
                Bindings: p.Bindings
                    .Select(b => new PlcBindingOption(
                        b.Address,
                        b.Name,
                        b.Description,
                        b.DataType,
                        b.CanRead,
                        b.CanWrite,
                        b.MaxElementCount,
                        b.AllowedFunctionCodes.ToArray()))
                    .ToArray()))
            .ToArray();

        var tcpOptions = snapshot.TcpProfiles
            .Select(p => new CommunicationProfileOption(
                p.Id,
                string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name,
                p.Mode,
                p.Mode == TcpCommunicationProfile.ModeServer
                    ? $"{p.LocalHost}:{p.LocalPort}"
                    : $"{p.RemoteHost}:{p.RemotePort}",
                p.Enabled,
                Description: p.Description,
                AllowSandboxLiveTest: p.AllowSandboxLiveTest,
                AllowedOperations: p.AllowedOperations.ToArray()))
            .ToArray();

        var serialOptions = snapshot.SerialProfiles
            .Select(p => new CommunicationProfileOption(
                p.Id,
                string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name,
                "Serial",
                $"{p.PortName} ({p.BaudRate})",
                p.Enabled))
            .ToArray();

        return new CommunicationProfileOptionsSnapshot(plcOptions, tcpOptions, serialOptions);
    }

    private static PlcExecutionResourceProfile CloneSinglePlcProfile(PlcExecutionResourceProfile profile)
    {
        var protocol = ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(profile.Protocol, out var normalizedProtocol)
            ? normalizedProtocol
            : (profile.Protocol ?? string.Empty).Trim().ToUpperInvariant();
        var clone = new PlcExecutionResourceProfile
        {
            Id = profile.Id,
            Name = profile.Name,
            Enabled = profile.Enabled,
            Protocol = protocol,
            Host = profile.Host,
            Port = profile.Port,
            CpuType = profile.CpuType,
            Rack = profile.Rack,
            Slot = profile.Slot,
            UnitId = profile.UnitId,
            ByteOrder = profile.ByteOrder,
            McAddressMode = profile.McAddressMode,
            HeartbeatAddress = profile.HeartbeatAddress,
            HeartbeatIntervalMs = profile.HeartbeatIntervalMs,
            Description = profile.Description,
            AllowSandboxLiveTest = profile.AllowSandboxLiveTest,
            Bindings = (profile.Bindings ?? new List<PlcExecutionResourceBinding>())
                .Where(b => b != null)
                .Select(b => new PlcExecutionResourceBinding
                {
                    Address = b.Address,
                    Name = b.Name,
                    Description = b.Description,
                    DataType = b.DataType,
                    CanRead = b.CanRead,
                    CanWrite = b.CanWrite,
                    MaxElementCount = b.MaxElementCount,
                    AllowedFunctionCodes = b.AllowedFunctionCodes?.ToList() ?? new List<string>()
                })
                .ToList()
        };
        clone.Normalize();
        return clone;
    }

    private static List<PlcExecutionResourceProfile> ClonePlcProfiles(IEnumerable<PlcExecutionResourceProfile> source) =>
        source.Select(CloneSinglePlcProfile).ToList();

    private static List<TcpCommunicationProfile> CloneTcpProfiles(IEnumerable<TcpCommunicationProfile> source) =>
        source.Select(p => p.CloneNormalized()).ToList();

    private static List<SerialExecutionResourceProfile> CloneSerialProfiles(IEnumerable<SerialExecutionResourceProfile> source)
    {
        var list = new List<SerialExecutionResourceProfile>();
        foreach (var profile in source)
        {
            var clone = new SerialExecutionResourceProfile
            {
                Id = profile.Id,
                Name = profile.Name,
                Enabled = profile.Enabled,
                PortName = profile.PortName,
                BaudRate = profile.BaudRate,
                DataBits = profile.DataBits,
                StopBits = profile.StopBits,
                Parity = profile.Parity
            };
            clone.Normalize();
            list.Add(clone);
        }

        return list;
    }
}
