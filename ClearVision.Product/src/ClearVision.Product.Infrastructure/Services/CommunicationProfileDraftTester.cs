using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using ClearVision.PlcComm;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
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

public sealed partial class CommunicationProfileService
{
    public const string UnverifiedProtocolWarning =
        "仅 TCP 端口连通，未执行 PLC 协议读探测，请配置心跳地址或可读点位";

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

    internal sealed record PlcProbeOutcome(
        bool Success,
        string Message,
        bool VerifiedProtocol,
        string? Warning = null);
}
