using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using ClearVision.PlcComm;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
using NModbus;

namespace ClearVision.Product.Infrastructure.Services;

public sealed record PlcDraftConnectionTestResult(
    bool Success,
    string ProfileId,
    string Protocol,
    string Message,
    long DurationMs,
    bool VerifiedProtocol = true,
    string? Warning = null);

public sealed record SerialDraftConnectionTestResult(
    bool Success,
    string ProfileId,
    string PortName,
    string Message,
    long DurationMs);

/// <summary>
/// Unified communication profile service shared across Desktop and Station hosts.
/// Owns reading, validating, persisting, cache/connection invalidation, selectable dropdown options,
/// and live PLC/Serial connectivity probing (S7 / MC / FINS / Modbus TCP / Serial).
/// </summary>
public sealed class CommunicationProfileService : ICommunicationProfileService
{
    public const string UnverifiedProtocolWarning =
        "仅 TCP 端口连通，未执行 PLC 协议读探测，请配置心跳地址或可读点位";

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

    public async Task<PlcProfileConnectionTestResult> TestPlcConnectionAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        var detailed = await TestPlcDetailedAsync(profileId, draftProfile: null, cancellationToken);
        return new PlcProfileConnectionTestResult(
            detailed.Success,
            detailed.ProfileId,
            detailed.Protocol,
            detailed.Message,
            detailed.DurationMs);
    }

    public async Task<PlcDraftConnectionTestResult> TestPlcDetailedAsync(
        string profileId,
        PlcExecutionResourceProfile? draftProfile = null,
        CancellationToken cancellationToken = default)
    {
        if (draftProfile != null)
        {
            var effectiveDraft = CloneSinglePlcProfile(draftProfile);
            if (string.IsNullOrWhiteSpace(effectiveDraft.Id) && !string.IsNullOrWhiteSpace(profileId))
            {
                effectiveDraft.Id = profileId.Trim();
            }

            return await TestPlcDraftAsync(effectiveDraft, cancellationToken);
        }

        var sw = Stopwatch.StartNew();
        var normalizedId = (profileId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedId))
        {
            return new PlcDraftConnectionTestResult(false, string.Empty, string.Empty, "ProfileId 不能为空。", 0, VerifiedProtocol: false);
        }

        var snapshot = await GetProfilesAsync(cancellationToken);
        if (!snapshot.IsHealthy)
        {
            return new PlcDraftConnectionTestResult(
                false,
                normalizedId,
                string.Empty,
                snapshot.ErrorMessage ?? "无法读取已保存的配置。",
                sw.ElapsedMilliseconds,
                VerifiedProtocol: false);
        }

        var profile = snapshot.PlcProfiles.FirstOrDefault(p =>
            string.Equals(p.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
        {
            return new PlcDraftConnectionTestResult(
                false,
                normalizedId,
                string.Empty,
                $"未找到已保存的 PLC Profile '{normalizedId}'，请先保存配置。",
                sw.ElapsedMilliseconds,
                VerifiedProtocol: false);
        }

        if (!profile.Enabled)
        {
            return new PlcDraftConnectionTestResult(
                false,
                profile.Id,
                profile.Protocol,
                $"PLC Profile '{profile.Id}' 已禁用。",
                sw.ElapsedMilliseconds,
                VerifiedProtocol: false);
        }

        return await RunPlcProbeAsync(profile, sw, cancellationToken);
    }

    public async Task<PlcDraftConnectionTestResult> TestPlcDraftAsync(
        PlcExecutionResourceProfile draftProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftProfile);
        var sw = Stopwatch.StartNew();

        var validationErrors = CommunicationProfileValidator.ValidatePlcDraftForConnectionTest(draftProfile);
        if (validationErrors.Count > 0)
        {
            var effectiveProtocol = ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(draftProfile.Protocol, out var p)
                ? p
                : (draftProfile.Protocol ?? string.Empty).Trim();
            return new PlcDraftConnectionTestResult(
                false,
                string.IsNullOrWhiteSpace(draftProfile.Id) ? "draft" : draftProfile.Id.Trim(),
                effectiveProtocol,
                string.Join("；", validationErrors.Select(e => e.Message)),
                sw.ElapsedMilliseconds,
                VerifiedProtocol: false);
        }

        var cloned = CloneSinglePlcProfile(draftProfile);
        if (string.IsNullOrWhiteSpace(cloned.Id))
        {
            cloned.Id = "draft";
        }

        return await RunPlcProbeAsync(cloned, sw, cancellationToken);
    }

    public async Task<SerialDraftConnectionTestResult> TestSerialDraftAsync(
        SerialExecutionResourceProfile draftProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftProfile);
        var sw = Stopwatch.StartNew();

        var tempProfile = new SerialExecutionResourceProfile
        {
            Id = string.IsNullOrWhiteSpace(draftProfile.Id) ? "draft" : draftProfile.Id.Trim(),
            Name = draftProfile.Name,
            Enabled = true,
            PortName = (draftProfile.PortName ?? string.Empty).Trim(),
            BaudRate = draftProfile.BaudRate,
            DataBits = draftProfile.DataBits,
            StopBits = draftProfile.StopBits,
            Parity = draftProfile.Parity
        };

        var errors = new List<AppConfigValidationError>();
        CommunicationProfileValidator.ValidateSerialProfiles([tempProfile], errors);
        if (errors.Count > 0)
        {
            return new SerialDraftConnectionTestResult(
                false,
                tempProfile.Id,
                tempProfile.PortName,
                string.Join("；", errors.Select(e => e.Message)),
                sw.ElapsedMilliseconds);
        }

        tempProfile.Normalize();

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            var (success, message) = await _serialProbe(tempProfile, timeoutCts.Token);
            sw.Stop();
            return new SerialDraftConnectionTestResult(
                success,
                tempProfile.Id,
                tempProfile.PortName,
                message,
                sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new SerialDraftConnectionTestResult(
                false,
                tempProfile.Id,
                tempProfile.PortName,
                $"串口 {tempProfile.PortName} 打开测试超时（5s）。",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new SerialDraftConnectionTestResult(
                false,
                tempProfile.Id,
                tempProfile.PortName,
                $"串口 {tempProfile.PortName} 打开测试失败：{ex.Message}",
                sw.ElapsedMilliseconds);
        }
    }

    private async Task<PlcDraftConnectionTestResult> RunPlcProbeAsync(
        PlcExecutionResourceProfile profile,
        Stopwatch sw,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            var outcome = await _plcProbe(profile, timeoutCts.Token);
            sw.Stop();
            return new PlcDraftConnectionTestResult(
                outcome.Success,
                profile.Id,
                profile.Protocol,
                outcome.Message,
                sw.ElapsedMilliseconds,
                outcome.VerifiedProtocol,
                outcome.Warning);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new PlcDraftConnectionTestResult(
                false,
                profile.Id,
                profile.Protocol,
                "PLC 连接测试超时（8s）。",
                sw.ElapsedMilliseconds,
                VerifiedProtocol: false);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new PlcDraftConnectionTestResult(
                false,
                profile.Id,
                profile.Protocol,
                $"PLC 连接测试失败：{ex.Message}",
                sw.ElapsedMilliseconds,
                VerifiedProtocol: false);
        }
    }

    private async Task<PlcProbeOutcome> ProbePlcDefaultDetailedAsync(
        PlcExecutionResourceProfile profile,
        CancellationToken cancellationToken)
    {
        if (!ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(profile.Protocol, out var protocol))
        {
            return new PlcProbeOutcome(false, $"不支持的协议：{profile.Protocol}", VerifiedProtocol: false);
        }

        if (protocol == ExecutionPlcProtocols.ModbusTcp)
        {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(profile.Host, profile.Port, cancellationToken);
            var factory = new ModbusFactory();
            using var master = factory.CreateMaster(tcpClient);
            master.Transport.ReadTimeout = 3000;
            master.Transport.WriteTimeout = 3000;

            var unitId = (byte)Math.Clamp(profile.UnitId, 0, 255);
            if (TryResolveModbusProbeTarget(profile, out var startAddress, out var readFc))
            {
                switch (readFc)
                {
                    case "ReadCoils":
                        await master.ReadCoilsAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                        break;
                    case "ReadDiscreteInputs":
                        await master.ReadInputsAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                        break;
                    case "ReadInputRegisters":
                        await master.ReadInputRegistersAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                        break;
                    default:
                        await master.ReadHoldingRegistersAsync(unitId, startAddress, 1).WaitAsync(cancellationToken);
                        break;
                }

                return new PlcProbeOutcome(
                    true,
                    $"Modbus TCP 连接正常（{profile.Host}:{profile.Port}, UnitId={profile.UnitId}，已探测 {readFc}@{startAddress}）。",
                    VerifiedProtocol: true);
            }

            return new PlcProbeOutcome(
                true,
                $"{UnverifiedProtocolWarning}（{profile.Host}:{profile.Port}, UnitId={profile.UnitId}）。",
                VerifiedProtocol: false,
                Warning: UnverifiedProtocolWarning);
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
            ExecutionPlcProtocols.MitsubishiMc =>
                $"MC://{hostForUri}:{profile.Port}?mcAddressMode={Uri.EscapeDataString(PlcExecutionResourceProfile.NormalizeMcAddressMode(profile.McAddressMode))}",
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
            return new PlcProbeOutcome(false, $"{protocol} 握手连接失败（{profile.Host}:{profile.Port}）。", VerifiedProtocol: false);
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
                    return new PlcProbeOutcome(
                        false,
                        $"{protocol} 已建连但探测读取 {probeAddress} 失败：{read.Message}",
                        VerifiedProtocol: false);
                }

                return new PlcProbeOutcome(
                    true,
                    $"{protocol} 连接成功（{profile.Host}:{profile.Port}，已探测 {probeAddress}）。",
                    VerifiedProtocol: true);
            }

            if (protocol == ExecutionPlcProtocols.MitsubishiMc)
            {
                return new PlcProbeOutcome(
                    true,
                    $"{UnverifiedProtocolWarning}（{profile.Host}:{profile.Port}）。",
                    VerifiedProtocol: false,
                    Warning: UnverifiedProtocolWarning);
            }

            return new PlcProbeOutcome(
                true,
                $"{protocol} 协议握手成功（{profile.Host}:{profile.Port}）。",
                VerifiedProtocol: true);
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

    private static bool TryResolveModbusProbeTarget(
        PlcExecutionResourceProfile profile,
        out ushort startAddress,
        out string readFunctionCode)
    {
        if (!string.IsNullOrWhiteSpace(profile.HeartbeatAddress) &&
            ushort.TryParse(profile.HeartbeatAddress.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedHeartbeat))
        {
            startAddress = parsedHeartbeat;
            var matchedBinding = profile.Bindings.FirstOrDefault(b =>
                b.CanRead &&
                ushort.TryParse((b.Address ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bReg) &&
                bReg == parsedHeartbeat &&
                b.AllowedFunctionCodes.Any(fc =>
                    ServerExecutionResourceProfileResolver.TryNormalizeModbusFunction(fc, out var normFc) &&
                    !ServerExecutionResourceProfileResolver.IsModbusWrite(normFc)));

            if (matchedBinding != null)
            {
                readFunctionCode = SelectModbusReadFunction(matchedBinding.AllowedFunctionCodes);
                return true;
            }

            readFunctionCode = "ReadHolding";
            return true;
        }

        var firstReadBinding = profile.Bindings.FirstOrDefault(b =>
            b.CanRead &&
            ushort.TryParse((b.Address ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
            b.AllowedFunctionCodes.Any(fc =>
                ServerExecutionResourceProfileResolver.TryNormalizeModbusFunction(fc, out var normFc) &&
                !ServerExecutionResourceProfileResolver.IsModbusWrite(normFc)));

        if (firstReadBinding != null &&
            ushort.TryParse(firstReadBinding.Address.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out startAddress))
        {
            readFunctionCode = SelectModbusReadFunction(firstReadBinding.AllowedFunctionCodes);
            return true;
        }

        startAddress = 0;
        readFunctionCode = string.Empty;
        return false;
    }

    private static string SelectModbusReadFunction(IEnumerable<string> functionCodes)
    {
        foreach (var fc in functionCodes)
        {
            if (ServerExecutionResourceProfileResolver.TryNormalizeModbusFunction(fc, out var normFc) &&
                !ServerExecutionResourceProfileResolver.IsModbusWrite(normFc))
            {
                return normFc;
            }
        }

        return "ReadHolding";
    }

    private static async Task<(bool Success, string Message)> ProbeSerialDefaultAsync(
        SerialExecutionResourceProfile profile,
        CancellationToken cancellationToken)
    {
        var parity = Enum.Parse<Parity>(profile.Parity, ignoreCase: true);
        var stopBits = Enum.Parse<StopBits>(profile.StopBits, ignoreCase: true);

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var port = new SerialPort(profile.PortName, profile.BaudRate, parity, profile.DataBits, stopBits)
            {
                ReadTimeout = 1000,
                WriteTimeout = 1000
            };
            port.Open();
            port.Close();
        }, cancellationToken);

        return (true, $"串口 {profile.PortName}（{profile.BaudRate}, {profile.DataBits}-{profile.Parity}-{profile.StopBits}）试打开成功。");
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

    internal sealed record PlcProbeOutcome(
        bool Success,
        string Message,
        bool VerifiedProtocol,
        string? Warning = null);
}
