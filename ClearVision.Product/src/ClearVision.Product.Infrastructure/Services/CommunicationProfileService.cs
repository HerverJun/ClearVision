using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ClearVision.PlcComm;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
using NModbus;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Unified communication profile service shared across Desktop and Station hosts.
/// Owns reading, validating, persisting, cache/connection invalidation, selectable dropdown options,
/// and live PLC connectivity probing (S7 / MC / FINS / Modbus TCP).
/// </summary>
public sealed class CommunicationProfileService : ICommunicationProfileService
{
    private readonly IConfigurationService _configurationService;
    private readonly ICommunicationLifecycleCoordinator _lifecycleCoordinator;
    private readonly ILogger<CommunicationProfileService> _logger;
    private readonly Func<PlcExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>> _plcProbe;

    public CommunicationProfileService(
        IConfigurationService configurationService,
        ICommunicationLifecycleCoordinator lifecycleCoordinator,
        ILogger<CommunicationProfileService> logger)
        : this(configurationService, lifecycleCoordinator, logger, null)
    {
    }

    internal CommunicationProfileService(
        IConfigurationService configurationService,
        ICommunicationLifecycleCoordinator lifecycleCoordinator,
        ILogger<CommunicationProfileService> logger,
        Func<PlcExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? plcProbe)
    {
        _configurationService = configurationService ?? throw new ArgumentNullException(nameof(configurationService));
        _lifecycleCoordinator = lifecycleCoordinator ?? throw new ArgumentNullException(nameof(lifecycleCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _plcProbe = plcProbe ?? ProbePlcDefaultAsync;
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

    public async Task<PlcProfileConnectionTestResult> TestPlcConnectionAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var normalizedId = (profileId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedId))
        {
            return new PlcProfileConnectionTestResult(false, string.Empty, string.Empty, "ProfileId 不能为空。", 0);
        }

        var snapshot = await GetProfilesAsync(cancellationToken);
        if (!snapshot.IsHealthy)
        {
            return new PlcProfileConnectionTestResult(false, normalizedId, string.Empty, snapshot.ErrorMessage ?? "无法读取已保存的配置。", sw.ElapsedMilliseconds);
        }

        var profile = snapshot.PlcProfiles.FirstOrDefault(p =>
            string.Equals(p.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
        {
            return new PlcProfileConnectionTestResult(false, normalizedId, string.Empty, $"未找到已保存的 PLC Profile '{normalizedId}'，请先保存配置。", sw.ElapsedMilliseconds);
        }

        if (!profile.Enabled)
        {
            return new PlcProfileConnectionTestResult(false, profile.Id, profile.Protocol, $"PLC Profile '{profile.Id}' 已禁用。", sw.ElapsedMilliseconds);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            var (success, message) = await _plcProbe(profile, timeoutCts.Token);
            sw.Stop();
            return new PlcProfileConnectionTestResult(success, profile.Id, profile.Protocol, message, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new PlcProfileConnectionTestResult(false, profile.Id, profile.Protocol, "PLC 连接测试超时（8s）。", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new PlcProfileConnectionTestResult(false, profile.Id, profile.Protocol, $"PLC 连接测试失败：{ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<(bool Success, string Message)> ProbePlcDefaultAsync(
        PlcExecutionResourceProfile profile,
        CancellationToken cancellationToken)
    {
        if (!ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(profile.Protocol, out var protocol))
        {
            return (false, $"不支持的协议：{profile.Protocol}");
        }

        if (protocol == ExecutionPlcProtocols.ModbusTcp)
        {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(profile.Host, profile.Port, cancellationToken);
            var factory = new ModbusFactory();
            using var master = factory.CreateMaster(tcpClient);
            master.Transport.ReadTimeout = 3000;
            master.Transport.WriteTimeout = 3000;

            var firstReadBinding = profile.Bindings.FirstOrDefault(b =>
                b.CanRead && b.AllowedFunctionCodes.Any(fc => !ServerExecutionResourceProfileResolver.IsModbusWrite(fc)));
            if (firstReadBinding != null &&
                ushort.TryParse(firstReadBinding.Address, out var startAddress))
            {
                var unitId = (byte)Math.Clamp(profile.UnitId, 0, 255);
                if (firstReadBinding.AllowedFunctionCodes.Any(fc => fc.Equals("ReadCoils", StringComparison.OrdinalIgnoreCase)))
                {
                    await master.ReadCoilsAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                }
                else if (firstReadBinding.AllowedFunctionCodes.Any(fc => fc.Equals("ReadDiscreteInputs", StringComparison.OrdinalIgnoreCase)))
                {
                    await master.ReadInputsAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                }
                else if (firstReadBinding.AllowedFunctionCodes.Any(fc => fc.Equals("ReadInputRegisters", StringComparison.OrdinalIgnoreCase)))
                {
                    await master.ReadInputRegistersAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                }
                else if (firstReadBinding.AllowedFunctionCodes.Any(fc => fc.Equals("ReadHolding", StringComparison.OrdinalIgnoreCase)))
                {
                    await master.ReadHoldingRegistersAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                }
            }

            return (true, $"Modbus TCP 连接正常（{profile.Host}:{profile.Port}, UnitId={profile.UnitId}）。");
        }

        var trimmedHost = (profile.Host ?? string.Empty).Trim();
        var hostForUri = IPAddress.TryParse(trimmedHost, out var parsedIp) &&
                         parsedIp.AddressFamily == AddressFamily.InterNetworkV6 &&
                         !trimmedHost.StartsWith('[')
            ? $"[{trimmedHost}]"
            : trimmedHost;

        var connStr = protocol switch
        {
            ExecutionPlcProtocols.SiemensS7 =>
                $"S7://{hostForUri}:{profile.Port}?cpu={Uri.EscapeDataString(profile.CpuType)}&rack={profile.Rack}&slot={profile.Slot}",
            ExecutionPlcProtocols.MitsubishiMc => $"MC://{hostForUri}:{profile.Port}",
            ExecutionPlcProtocols.OmronFins => $"FINS://{hostForUri}:{profile.Port}",
            _ => throw new NotSupportedException($"Unsupported protocol {protocol}")
        };

        using var client = PlcClientFactory.CreateFromConnectionString(connStr, _logger);
        client.ConnectTimeout = 5000;
        client.ReadTimeout = 3000;
        client.WriteTimeout = 3000;
        var connected = await client.ConnectAsync(cancellationToken);
        if (!connected)
        {
            return (false, $"{protocol} 握手连接失败（{profile.Host}:{profile.Port}）。");
        }

        try
        {
            var probeAddress = !string.IsNullOrWhiteSpace(profile.HeartbeatAddress)
                ? profile.HeartbeatAddress
                : profile.Bindings.FirstOrDefault(b => b.CanRead)?.Address;

            if (!string.IsNullOrWhiteSpace(probeAddress))
            {
                var read = await client.ReadAsync(probeAddress, 1, cancellationToken);
                if (!read.IsSuccess)
                {
                    return (false, $"{protocol} 已建连但探测读取 {probeAddress} 失败：{read.Message}");
                }
            }

            return (true, $"{protocol} 连接成功（{profile.Host}:{profile.Port}）。");
        }
        finally
        {
            try
            {
                await client.DisconnectAsync();
            }
            catch
            {
                // Ignore disconnect cleanup error after probe completes.
            }
        }
    }

    private static List<PlcExecutionResourceProfile> ClonePlcProfiles(IEnumerable<PlcExecutionResourceProfile> source)
    {
        var list = new List<PlcExecutionResourceProfile>();
        foreach (var profile in source)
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
            list.Add(clone);
        }

        return list;
    }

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
