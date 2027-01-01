using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// 保护停机 PLC/Modbus 报警信号输出实现：
/// 复用 PlcCommunicationOperatorBase 与 ModbusCommunicationOperator 的 KeyedConnectionPool 连接池租约锁，
/// 不新建裸连接，写失败时返回 Attempted=true, Succeeded=false 与诊断信息，绝不抛未捕获异常阻塞停机。
/// </summary>
public sealed class PlcProtectionStopOutputWriter : IProtectionStopOutputWriter
{
    private const int DefaultWriteTimeoutMs = 5000;

    private readonly IExecutionResourceProfileResolver _profileResolver;
    private readonly IConfigurationService? _configurationService;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PlcProtectionStopOutputWriter> _logger;
    private readonly Func<string, IOperatorExecutor>? _executorFactoryOverride;
    private readonly int _writeTimeoutMs;

    public PlcProtectionStopOutputWriter(
        IExecutionResourceProfileResolver profileResolver,
        ILogger<PlcProtectionStopOutputWriter> logger,
        IConfigurationService? configurationService = null,
        ILoggerFactory? loggerFactory = null)
        : this(profileResolver, logger, configurationService, loggerFactory, null, DefaultWriteTimeoutMs)
    {
    }

    internal PlcProtectionStopOutputWriter(
        IExecutionResourceProfileResolver profileResolver,
        ILogger<PlcProtectionStopOutputWriter> logger,
        IConfigurationService? configurationService,
        ILoggerFactory? loggerFactory,
        Func<string, IOperatorExecutor>? executorFactoryOverride,
        int writeTimeoutMs = DefaultWriteTimeoutMs)
    {
        _profileResolver = profileResolver ?? throw new ArgumentNullException(nameof(profileResolver));
        _logger = logger ?? NullLogger<PlcProtectionStopOutputWriter>.Instance;
        _configurationService = configurationService;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _executorFactoryOverride = executorFactoryOverride;
        _writeTimeoutMs = Math.Max(10, writeTimeoutMs);
    }

    public async Task<ProtectionStopOutputResult> TryWriteProtectionStopAsync(
        ProtectionStopOutputRequest request,
        CancellationToken cancellationToken = default)
    {
        var hasProfileId = !string.IsNullOrWhiteSpace(request?.PlcProfileId);
        var hasAddress = !string.IsNullOrWhiteSpace(request?.PlcAddress);
        if (request == null || (!hasProfileId && !hasAddress))
        {
            return new ProtectionStopOutputResult(
                Attempted: false,
                Succeeded: true,
                Message: "仅软件已停机，未配置保护停机 PLC 输出。",
                Status: ProtectionStopOutputStatuses.NotConfigured);
        }

        if (!hasProfileId || !hasAddress)
        {
            return Fail(
                "保护停机 PLC 输出配置不完整（缺少设备连接或报警输出地址），未能下发 PLC 停机请求；仅软件已停机，请人工确认设备状态。",
                request.PlcProfileId?.Trim() ?? string.Empty,
                request.PlcAddress?.Trim() ?? string.Empty,
                request.StopReasonCode);
        }

        var profileId = request.PlcProfileId!.Trim();
        var address = request.PlcAddress!.Trim();
        var value = string.IsNullOrWhiteSpace(request.PlcValue) ? "1" : request.PlcValue.Trim();

        try
        {
            var endpointResolution = _profileResolver.ResolvePlcEndpoint(profileId);
            if (!endpointResolution.Resolved || endpointResolution.Resource == null)
            {
                return Fail(
                    $"{endpointResolution.Code}: {endpointResolution.Message}",
                    profileId,
                    address,
                    request.StopReasonCode);
            }

            var protocol = endpointResolution.Resource.Protocol;
            Operator op;
            if (string.Equals(protocol, ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase))
            {
                if (!ushort.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out var registerAddress))
                {
                    return Fail(
                        $"Modbus 保护停机报警地址 '{address}' 无效，必须为 0-65535 的整数。",
                        profileId,
                        address,
                        request.StopReasonCode);
                }

                var functionCode = ResolveModbusWriteFunctionCode(profileId, registerAddress);
                op = CreateModbusWriteOperator(profileId, registerAddress, functionCode, value, _writeTimeoutMs);
            }
            else if (protocol is ExecutionPlcProtocols.SiemensS7 or ExecutionPlcProtocols.MitsubishiMc or ExecutionPlcProtocols.OmronFins)
            {
                op = CreatePlcWriteOperator(protocol, profileId, address, value);
            }
            else
            {
                return Fail(
                    $"不支持的保护停机输出 PLC 协议: '{protocol}'。",
                    profileId,
                    address,
                    request.StopReasonCode);
            }

            var executor = CreateExecutor(protocol);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_writeTimeoutMs);

            var execution = await executor.ExecuteAsync(op, null, timeoutCts.Token);
            if (!execution.IsSuccess)
            {
                var errorDetail = execution.ErrorMessage ?? "PLC 保护停机写入返回失败。";
                return IsUncertainTransportError(errorDetail)
                    ? UnknownOutcome(
                        $"保护停机 PLC 写入通讯状态不明确（实际设备停机状态未知，请立即现场确认）：{errorDetail}",
                        profileId,
                        address,
                        request.StopReasonCode)
                    : Fail(
                        $"仅软件已停机，PLC 停机输出写入失败（实际设备未确认停机，请人工确认）：{errorDetail}",
                        profileId,
                        address,
                        request.StopReasonCode);
            }

            _logger.LogInformation(
                "[ProtectionStopOutput] 保护停机报警写入成功: Profile={ProfileId}, Protocol={Protocol}, Address={Address}, Value={Value}, Reason={Reason}",
                profileId,
                protocol,
                address,
                value,
                request.StopReasonCode);

            return new ProtectionStopOutputResult(
                Attempted: true,
                Succeeded: true,
                Message: $"软件已停止，并已向 {protocol} ({profileId} @ {address} = {value}) 发送停机请求（实际设备停机状态请以现场联锁为准）。",
                Status: ProtectionStopOutputStatuses.Succeeded);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return UnknownOutcome(
                "保护停机 PLC 写入被取消，实际设备停机状态未知，请立即现场确认。",
                profileId,
                address,
                request.StopReasonCode);
        }
        catch (OperationCanceledException)
        {
            return UnknownOutcome(
                $"保护停机 PLC 写入超时 ({_writeTimeoutMs}ms)，实际设备停机状态未知，请立即现场确认。",
                profileId,
                address,
                request.StopReasonCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "[ProtectionStopOutput] 保护停机 PLC 写入异常（设备停机状态未知）: Profile={ProfileId}, Address={Address}, Reason={Reason}",
                profileId,
                address,
                request.StopReasonCode);
            return new ProtectionStopOutputResult(
                Attempted: true,
                Succeeded: false,
                Message: $"保护停机 PLC 写入异常（实际设备停机状态未知，请立即现场确认）: {ex.Message}",
                Status: ProtectionStopOutputStatuses.Unknown);
        }
    }

    private ProtectionStopOutputResult Fail(string message, string profileId, string address, string reasonCode)
    {
        _logger.LogError(
            "[ProtectionStopOutput] 保护停机 PLC 写入失败: Profile={ProfileId}, Address={Address}, Reason={Reason}, Error={Error}",
            profileId,
            address,
            reasonCode,
            message);
        return new ProtectionStopOutputResult(
            Attempted: true,
            Succeeded: false,
            Message: message,
            Status: ProtectionStopOutputStatuses.Failed);
    }

    private ProtectionStopOutputResult UnknownOutcome(string message, string profileId, string address, string reasonCode)
    {
        _logger.LogError(
            "[ProtectionStopOutput] 保护停机 PLC 写入结果未知: Profile={ProfileId}, Address={Address}, Reason={Reason}, Detail={Detail}",
            profileId,
            address,
            reasonCode,
            message);
        return new ProtectionStopOutputResult(
            Attempted: true,
            Succeeded: false,
            Message: message,
            Status: ProtectionStopOutputStatuses.Unknown);
    }

    private static bool IsUncertainTransportError(string message)
    {
        return message.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("超时", StringComparison.Ordinal) ||
               message.Contains("disconnect", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("断开", StringComparison.Ordinal) ||
               message.Contains("socket", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("connection reset", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("broken pipe", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("cancelled", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("canceled", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("取消", StringComparison.Ordinal);
    }

    private IOperatorExecutor CreateExecutor(string protocol)
    {
        if (_executorFactoryOverride != null)
        {
            return _executorFactoryOverride(protocol);
        }

        return protocol switch
        {
            ExecutionPlcProtocols.SiemensS7 => new SiemensS7CommunicationOperator(
                _loggerFactory.CreateLogger<SiemensS7CommunicationOperator>(),
                _profileResolver),
            ExecutionPlcProtocols.MitsubishiMc => new MitsubishiMcCommunicationOperator(
                _loggerFactory.CreateLogger<MitsubishiMcCommunicationOperator>(),
                _profileResolver,
                _configurationService),
            ExecutionPlcProtocols.OmronFins => new OmronFinsCommunicationOperator(
                _loggerFactory.CreateLogger<OmronFinsCommunicationOperator>(),
                _profileResolver),
            ExecutionPlcProtocols.ModbusTcp => new ModbusCommunicationOperator(
                _loggerFactory.CreateLogger<ModbusCommunicationOperator>(),
                _profileResolver),
            _ => throw new NotSupportedException($"Unsupported protocol: {protocol}")
        };
    }

    private string ResolveModbusWriteFunctionCode(string profileId, ushort registerAddress)
    {
        var addrText = registerAddress.ToString(CultureInfo.InvariantCulture);

        var singleResolution = _profileResolver.ResolvePlc(
            profileId,
            new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, addrText, "WriteSingle", 1));
        if (singleResolution.Resolved && singleResolution.Resource != null)
        {
            var dataType = singleResolution.Resource.DataType;
            if (dataType is not ("DWord" or "Int32" or "Float" or "LWord" or "Int64" or "Double" or "String"))
            {
                return "WriteSingle";
            }
        }

        var multiResolution = _profileResolver.ResolvePlc(
            profileId,
            new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, addrText, "WriteMultiple", 1));
        if (multiResolution.Resolved)
        {
            return "WriteMultiple";
        }

        return singleResolution.Resolved ? "WriteSingle" : "WriteSingle";
    }

    private static Operator CreatePlcWriteOperator(string protocol, string profileId, string address, string value)
    {
        var operatorType = protocol switch
        {
            ExecutionPlcProtocols.SiemensS7 => OperatorType.SiemensS7Communication,
            ExecutionPlcProtocols.MitsubishiMc => OperatorType.MitsubishiMcCommunication,
            ExecutionPlcProtocols.OmronFins => OperatorType.OmronFinsCommunication,
            _ => throw new NotSupportedException($"Unsupported PLC protocol: {protocol}")
        };

        var op = new Operator("ProtectionStopWrite", operatorType, 0, 0);
        op.AddParameter(CreateParam("ProfileId", profileId, "string"));
        op.AddParameter(CreateParam("Address", address, "string"));
        op.AddParameter(CreateParam("Operation", "Write", "enum"));
        op.AddParameter(CreateParam("WriteValue", value, "string"));
        return op;
    }

    private static Operator CreateModbusWriteOperator(string profileId, ushort registerAddress, string functionCode, string value, int writeTimeoutMs)
    {
        var op = new Operator("ProtectionStopModbusWrite", OperatorType.ModbusCommunication, 0, 0);
        op.AddParameter(CreateParam("ProfileId", profileId, "string"));
        op.AddParameter(CreateParam("RegisterAddress", (int)registerAddress, "int"));
        op.AddParameter(CreateParam("FunctionCode", functionCode, "enum"));
        op.AddParameter(CreateParam("WriteValue", value, "string"));
        op.AddParameter(CreateParam("TimeoutMs", writeTimeoutMs, "int"));
        return op;
    }

    private static Parameter CreateParam(string name, object? value, string dataType) =>
        new(Guid.NewGuid(), name, name, string.Empty, dataType, value);
}
