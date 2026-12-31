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

    public PlcProtectionStopOutputWriter(
        IExecutionResourceProfileResolver profileResolver,
        ILogger<PlcProtectionStopOutputWriter> logger,
        IConfigurationService? configurationService = null,
        ILoggerFactory? loggerFactory = null)
        : this(profileResolver, logger, configurationService, loggerFactory, null)
    {
    }

    internal PlcProtectionStopOutputWriter(
        IExecutionResourceProfileResolver profileResolver,
        ILogger<PlcProtectionStopOutputWriter> logger,
        IConfigurationService? configurationService,
        ILoggerFactory? loggerFactory,
        Func<string, IOperatorExecutor>? executorFactoryOverride)
    {
        _profileResolver = profileResolver ?? throw new ArgumentNullException(nameof(profileResolver));
        _logger = logger ?? NullLogger<PlcProtectionStopOutputWriter>.Instance;
        _configurationService = configurationService;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _executorFactoryOverride = executorFactoryOverride;
    }

    public async Task<ProtectionStopOutputResult> TryWriteProtectionStopAsync(
        ProtectionStopOutputRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.PlcProfileId) ||
            string.IsNullOrWhiteSpace(request.PlcAddress) ||
            string.IsNullOrWhiteSpace(request.PlcValue))
        {
            return new ProtectionStopOutputResult(
                Attempted: false,
                Succeeded: true,
                Message: "未配置保护停机 PLC 输出。");
        }

        var profileId = request.PlcProfileId.Trim();
        var address = request.PlcAddress.Trim();
        var value = request.PlcValue.Trim();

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
                op = CreateModbusWriteOperator(profileId, registerAddress, functionCode, value);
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
            timeoutCts.CancelAfter(DefaultWriteTimeoutMs);

            var execution = await executor.ExecuteAsync(op, null, timeoutCts.Token);
            if (!execution.IsSuccess)
            {
                return Fail(
                    execution.ErrorMessage ?? "PLC 保护停机写入返回失败。",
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
                Message: $"保护停机报警信号已写入 {protocol} ({profileId} @ {address} = {value})。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Fail("保护停机 PLC 写入被取消。", profileId, address, request.StopReasonCode);
        }
        catch (OperationCanceledException)
        {
            return Fail($"保护停机 PLC 写入超时 ({DefaultWriteTimeoutMs}ms)。", profileId, address, request.StopReasonCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[ProtectionStopOutput] 保护停机 PLC 写入异常: Profile={ProfileId}, Address={Address}, Reason={Reason}",
                profileId,
                address,
                request.StopReasonCode);
            return new ProtectionStopOutputResult(
                Attempted: true,
                Succeeded: false,
                Message: $"保护停机 PLC 写入异常: {ex.Message}");
        }
    }

    private ProtectionStopOutputResult Fail(string message, string profileId, string address, string reasonCode)
    {
        _logger.LogWarning(
            "[ProtectionStopOutput] 保护停机 PLC 写入失败: Profile={ProfileId}, Address={Address}, Reason={Reason}, Error={Error}",
            profileId,
            address,
            reasonCode,
            message);
        return new ProtectionStopOutputResult(Attempted: true, Succeeded: false, Message: message);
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

    private static Operator CreateModbusWriteOperator(string profileId, ushort registerAddress, string functionCode, string value)
    {
        var op = new Operator("ProtectionStopModbusWrite", OperatorType.ModbusCommunication, 0, 0);
        op.AddParameter(CreateParam("ProfileId", profileId, "string"));
        op.AddParameter(CreateParam("RegisterAddress", (int)registerAddress, "int"));
        op.AddParameter(CreateParam("FunctionCode", functionCode, "enum"));
        op.AddParameter(CreateParam("WriteValue", value, "string"));
        op.AddParameter(CreateParam("TimeoutMs", DefaultWriteTimeoutMs, "int"));
        return op;
    }

    private static Parameter CreateParam(string name, object? value, string dataType) =>
        new(Guid.NewGuid(), name, name, string.Empty, dataType, value);
}
