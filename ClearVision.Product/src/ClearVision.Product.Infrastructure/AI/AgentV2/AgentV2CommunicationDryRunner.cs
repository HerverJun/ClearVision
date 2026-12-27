using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ClearVision.PlcComm;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

public sealed record AgentV2CommunicationSimulationRecord(
    string NodeAlias,
    string NodeName,
    string OperatorType,
    string Mode,              // "DryRun" | "VirtualLive" | "SkippedBranch" | "Blocked"
    string Direction,         // "Read" | "Write" | "ReadWrite" | "Trigger"
    string ProfileId,
    string Protocol,
    string Target,            // 如 "10 (检测总结果)" / "DB1.DBW100" / "Client"
    string Operation,         // 如 WriteSingle / Write / SendAndReceive / Read
    bool IsSuccess,
    string? ResolvedValue = null,
    string? EncodedPreview = null,
    string? ResponsePreview = null,
    string? ErrorMessage = null,
    string? Note = null);

public sealed record AgentV2CommunicationSimulationOutcome(
    AgentV2CommunicationSimulationRecord Record,
    Dictionary<string, object>? Outputs);

/// <summary>
/// Vision Agent V2 通信/触发算子协议级 Dry-Run 仿真、Mock 注入与回环虚拟联调准入引擎（零真实网络 IO）。
/// </summary>
public sealed class AgentV2CommunicationDryRunner
{
    private const int ModbusDefaultTimeoutMs = 5000, ModbusMinTimeoutMs = 100, ModbusMaxTimeoutMs = 60000;
    private const int ModbusMaxReadRegisters = 125, ModbusMaxReadCoils = 2000;
    private const int ModbusMaxWriteRegisters = 123, ModbusMaxWriteCoils = 1968;

    private static readonly S7AddressParser S7Parser = new();
    private static readonly McAddressParser McParser = new();
    private static readonly FinsAddressParser FinsParser = new();

    private static readonly string[] CommonPlcForbiddenParams = ["IpAddress", "Port", "UseGlobalFallback", "DataType"];
    private static readonly string[] S7ForbiddenParams = ["IpAddress", "Port", "UseGlobalFallback", "CpuType", "Rack", "Slot", "DataType"];
    private static readonly string[] ModbusForbiddenParams = ["IpAddress", "Port", "SlaveId"];
    private static readonly string[] TcpForbiddenParams = ["IpAddress", "Port"];
    private static readonly string[] WriteInputPriorityKeys = ["JudgmentValue", "Value", "Data"];
    private static readonly string[] ValidTcpOperations = ["SendAndReceive", "SendOnly", "ReceiveOnly"];
    private static readonly string[] ValidTcpDataFormats = ["Text", "Hex"];
    private static readonly string[] ValidTcpEncodings = ["Profile", "UTF8", "ASCII", "GBK"];
    private static readonly string[] ValidTcpReceiveEndModes = ["Profile", "Raw", "Line", "Delimiter", "FixedLength"];

    static AgentV2CommunicationDryRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly IExecutionResourceProfileResolver _profileResolver;

    public AgentV2CommunicationDryRunner(IExecutionResourceProfileResolver? profileResolver = null)
    {
        _profileResolver = profileResolver ?? DenyAllExecutionResourceProfileResolver.Instance;
    }

    public static bool IsSupportedCommunicationOrTrigger(OperatorType opType) =>
        OperatorTypeAliasResolver.Resolve(opType) is
            OperatorType.ModbusCommunication or
            OperatorType.SiemensS7Communication or
            OperatorType.MitsubishiMcCommunication or
            OperatorType.OmronFinsCommunication or
            OperatorType.TcpCommunication or
            OperatorType.TriggerModule;

    public static bool IsReadLikeCommunicationOrTrigger(Operator op)
    {
        if (op is null) return false;
        if (HasDuplicateCaseInsensitiveParameter(op, out _)) return false;
        var resolved = OperatorTypeAliasResolver.Resolve(op.Type);
        return resolved switch
        {
            OperatorType.TriggerModule => true,
            OperatorType.SiemensS7Communication or OperatorType.MitsubishiMcCommunication or OperatorType.OmronFinsCommunication =>
                PlcOperatorParameterContract.IsRead(GetStringParam(op, "Operation", "Read")),
            OperatorType.ModbusCommunication => NormalizeModbusFunctionCode(GetStringParam(op, "FunctionCode", "ReadHolding"))
                is "ReadCoils" or "ReadDiscreteInputs" or "ReadHolding" or "ReadInputRegisters",
            OperatorType.TcpCommunication =>
                string.Equals(OperatorEnumOptionHelper.StripLabel(GetStringParam(op, "Operation", "SendAndReceive")).Trim(), "ReceiveOnly", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    public bool CanRunVirtualLive(Operator op, bool liveTestRequested, out string? denyReason)
    {
        denyReason = null;
        if (op is null) { denyReason = "算子实例不能为空。"; return false; }
        if (HasDuplicateCaseInsensitiveParameter(op, out var dupParam))
        {
            denyReason = $"算子参数存在大小写重复冲突 '{dupParam}'，禁止执行沙盒虚拟联调。";
            return false;
        }

        var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);
        if (!IsSupportedCommunicationOrTrigger(resolvedType))
        {
            denyReason = $"算子类型 '{resolvedType}' 不支持沙盒虚拟联调。";
            return false;
        }

        if (resolvedType == OperatorType.TriggerModule)
        {
            denyReason = "TriggerModule 为本地触发节点，仅执行本地模拟。";
            return false;
        }

        if (!liveTestRequested) return false;

        if (resolvedType == OperatorType.TcpCommunication)
            return CanRunVirtualLiveTcp(op, out denyReason);

        if (resolvedType == OperatorType.ModbusCommunication)
            return CanRunVirtualLiveModbus(op, out denyReason);

        return CanRunVirtualLivePlc(op, resolvedType, out denyReason);
    }

    public AgentV2CommunicationSimulationOutcome Simulate(
        Operator op,
        string nodeAlias,
        Dictionary<string, object>? inputs,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs = null,
        string? noteOverride = null)
    {
        ArgumentNullException.ThrowIfNull(op);
        var alias = string.IsNullOrWhiteSpace(nodeAlias) ? op.Id.ToString("N")[..8] : nodeAlias.Trim();
        var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);

        return resolvedType switch
        {
            OperatorType.SiemensS7Communication or OperatorType.MitsubishiMcCommunication or OperatorType.OmronFinsCommunication =>
                SimulatePlc(op, resolvedType, alias, inputs, mockIoInputs, noteOverride),
            OperatorType.ModbusCommunication =>
                SimulateModbus(op, alias, inputs, mockIoInputs, noteOverride),
            OperatorType.TcpCommunication =>
                SimulateTcp(op, alias, inputs, mockIoInputs, noteOverride),
            OperatorType.TriggerModule =>
                SimulateTrigger(op, alias, inputs, mockIoInputs, noteOverride),
            _ => FailOutcome(alias, op.Name, resolvedType.ToString(), "Blocked", "Read", string.Empty, string.Empty,
                string.Empty, string.Empty, $"不支持的通信/触发算子类型: {resolvedType}。", noteOverride)
        };
    }

    // ─── 虚拟回环准入判别实现 ──────────────────────────────────

    private bool CanRunVirtualLivePlc(Operator op, OperatorType resolvedType, out string? denyReason)
    {
        var spec = GetPlcSpec(resolvedType);
        var forbidden = FindForbiddenParam(op, spec.ForbiddenParams);
        if (forbidden != null)
        {
            denyReason = $"禁止裸目标参数 '{forbidden}'，无法执行沙盒虚拟联调。";
            return false;
        }

        if (!TryParsePlcParameters(op, out var parsed, out var paramError))
        {
            denyReason = paramError;
            return false;
        }

        var resolution = _profileResolver.ResolvePlc(
            parsed.ProfileId,
            new PlcExecutionResourceRequest(spec.ProtocolName, parsed.Address, parsed.Operation, parsed.IsRead ? parsed.Length : 1));
        return ValidatePlcVirtualLiveResolution(resolution, out denyReason);
    }

    private bool CanRunVirtualLiveModbus(Operator op, out string? denyReason)
    {
        if (!TryParseModbusBaseParameters(op, inputs: null, requireWriteValue: false, out var parsed, out var error))
        {
            denyReason = error;
            return false;
        }

        var resolution = _profileResolver.ResolvePlc(
            parsed.ProfileId,
            new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, parsed.Address.ToString(CultureInfo.InvariantCulture), parsed.FunctionCode, parsed.AuthCount));
        return ValidatePlcVirtualLiveResolution(resolution, out denyReason);
    }

    private static bool HasDuplicateCaseInsensitiveParameter(Operator op, out string duplicateName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in op.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seen.Add(param.Name))
            {
                duplicateName = param.Name;
                return true;
            }
        }

        duplicateName = string.Empty;
        return false;
    }

    private static bool ValidatePlcVirtualLiveResolution(
        ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> resolution,
        out string? denyReason)
    {
        if (!resolution.Resolved || resolution.Resource is null)
        {
            denyReason = $"PLC Profile 鉴权未通过 ({resolution.Code}): {resolution.Message}";
            return false;
        }

        var res = resolution.Resource;
        if (!res.AllowSandboxLiveTest)
        {
            denyReason = $"PLC Profile '{res.ProfileId}' 未勾选允许沙盒虚拟联调。";
            return false;
        }

        if (!LoopbackHostGuard.IsLoopback(res.Host))
        {
            denyReason = $"PLC Profile '{res.ProfileId}' 目标地址 '{res.Host}' 非本机回环地址，禁止沙盒真实联调。";
            return false;
        }

        denyReason = null;
        return true;
    }

    private bool CanRunVirtualLiveTcp(Operator op, out string? denyReason)
    {
        if (!TryParseTcpParameters(op, out var parsed, out var error))
        {
            denyReason = error;
            return false;
        }

        var resolution = _profileResolver.ResolveTcp(parsed.ProfileId, parsed.Operation);
        if (!resolution.Resolved || resolution.Resource is null)
        {
            denyReason = $"TCP Profile 鉴权未通过 ({resolution.Code}): {resolution.Message}";
            return false;
        }

        var profile = resolution.Resource.Profile;
        if (!profile.AllowSandboxLiveTest)
        {
            denyReason = $"TCP Profile '{profile.Id}' 未勾选允许沙盒虚拟联调。";
            return false;
        }

        var effectiveHost = profile.GetEffectiveHost();
        if (!LoopbackHostGuard.IsLoopback(effectiveHost))
        {
            denyReason = $"TCP Profile '{profile.Id}' 目标地址 '{effectiveHost}' 非本机回环地址，禁止沙盒真实联调。";
            return false;
        }

        denyReason = null;
        return true;
    }

    // ─── S7 / MC / FINS Dry-Run ──────────────────────────────

    private AgentV2CommunicationSimulationOutcome SimulatePlc(
        Operator op,
        OperatorType resolvedType,
        string alias,
        Dictionary<string, object>? inputs,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs,
        string? noteOverride)
    {
        var spec = GetPlcSpec(resolvedType);
        var opTypeName = resolvedType.ToString();
        var rawProfileId = GetStringParam(op, "ProfileId", string.Empty).Trim();
        var rawAddress = GetStringParam(op, "Address", string.Empty).Trim();
        var rawOp = GetStringParam(op, "Operation", "Read");
        var normalizedDirection = PlcOperatorParameterContract.IsWrite(rawOp) ? "Write" : "Read";

        if (!TryCopyAndNormalizeInputs(inputs, ["Data"], out var safeInputs, out var portError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", normalizedDirection, rawProfileId, spec.ProtocolName, rawAddress, rawOp, $"PLC_INPUT_PORT_CONFLICT: {portError}", noteOverride);

        var forbidden = FindForbiddenParam(op, spec.ForbiddenParams);
        if (forbidden != null)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", normalizedDirection, rawProfileId, spec.ProtocolName, rawAddress, rawOp,
                $"PLC_RAW_TARGET_FORBIDDEN: {forbidden} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.", noteOverride);

        if (!TryParsePlcParameters(op, out var parsed, out var paramError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", normalizedDirection, rawProfileId, spec.ProtocolName, rawAddress, rawOp, paramError, noteOverride);

        var direction = parsed.IsRead ? "Read" : "Write";
        var resolution = _profileResolver.ResolvePlc(
            parsed.ProfileId,
            new PlcExecutionResourceRequest(spec.ProtocolName, parsed.Address, parsed.Operation, parsed.IsRead ? parsed.Length : 1));
        if (!resolution.Resolved || resolution.Resource is null)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", direction, parsed.ProfileId, spec.ProtocolName, parsed.Address, parsed.Operation,
                $"{resolution.Code}: {resolution.Message}", noteOverride);

        var res = resolution.Resource;
        var dataType = PlcExecutionResourceBinding.NormalizeDataType(res.DataType);
        var target = FormatPlcTarget(res.Address, res.BindingName);

        IByteTransform byteTransform;
        try { byteTransform = PlcClientFactory.ResolveByteTransform(res.ByteOrder) ?? spec.DefaultByteTransform; }
        catch (Exception ex) { return FailOutcome(alias, op.Name, opTypeName, "DryRun", direction, res.ProfileId, res.Protocol, target, res.Operation, $"PLC_BYTE_ORDER_INVALID: {ex.Message}", noteOverride); }
        var byteOrderLabel = ResolvePlcByteOrderLabel(byteTransform);

        if (parsed.IsRead)
            return SimulatePlcRead(op, alias, opTypeName, spec, res, dataType, target, parsed.Length, mockIoInputs, noteOverride);

        return SimulatePlcWrite(op, alias, opTypeName, spec, res, dataType, target, byteTransform, byteOrderLabel, safeInputs, noteOverride);
    }

    private AgentV2CommunicationSimulationOutcome SimulatePlcWrite(
        Operator op, string alias, string opTypeName, PlcProtocolSpec spec, ResolvedPlcExecutionResource res,
        string dataType, string target, IByteTransform byteTransform, string byteOrderLabel,
        Dictionary<string, object>? inputs, string? noteOverride)
    {
        var rawWriteValue = ResolveWriteValue(op, inputs);
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawWriteValue);
        if (unwrapped is null || (unwrapped is string s && OperatorParameterValueSemantics.IsMissing(s)))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation, "PLC_WRITE_VALUE_REQUIRED: 写入值不能为空。", noteOverride);

        var isBitAddress = spec.IsBitAddress(res.Address);
        if (isBitAddress && dataType is not ("Bit" or "Bool"))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                $"PLC_DATA_TYPE_MISMATCH: 位地址 '{res.Address}' 仅支持 Bit/Bool 写入，拒绝 {dataType}。", noteOverride);
        if (!isBitAddress && !spec.AllowsSingleByteWriteOnNonBitAddress && dataType is "Bit" or "Bool" or "Byte")
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                $"PLC_DATA_TYPE_MISMATCH: 字地址 '{res.Address}' 不支持直接写入单字节类型 {dataType}，请使用 Word/Int16 或位地址。", noteOverride);
        if (!isBitAddress && spec.AllowsSingleByteWriteOnNonBitAddress && dataType is "Bit" or "Bool")
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                $"PLC_DATA_TYPE_MISMATCH: 非位地址 '{res.Address}' 不支持直接写入 {dataType}，请使用带位偏移的地址。", noteOverride);

        string displayVal;
        byte[] encodedBytes;
        if (dataType == "String")
        {
            displayVal = PlcOperatorParameterContract.FormatScalarToString(unwrapped);
            if (OperatorParameterValueSemantics.IsMissing(displayVal))
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation, "PLC_WRITE_VALUE_REQUIRED: 写入值不能为空。", noteOverride);

            var asciiLen = Encoding.ASCII.GetByteCount(displayVal);
            if (spec.UsesS7StringHeader && asciiLen > SiemensS7Client.MaxS7StringLength)
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    $"PLC_WRITE_VALUE_INVALID: S7 STRING 写入长度不能超过 {SiemensS7Client.MaxS7StringLength} 字节，实际 {asciiLen} 字节。", noteOverride);

            var requiredUnits = spec.UsesS7StringHeader ? asciiLen : Math.Max(1, (asciiLen + 1) / 2);
            if (requiredUnits > res.MaxElementCount)
                return FailOutcome(alias, op.Name, opTypeName, "Blocked", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: 写入字符串需要 {requiredUnits} 个元素，超出 Profile 授权上限 {res.MaxElementCount}。", noteOverride);

            encodedBytes = Encoding.ASCII.GetBytes(displayVal);
        }
        else
        {
            try { encodedBytes = PlcOperatorParameterContract.EncodeValue(byteTransform, unwrapped, dataType); }
            catch (Exception ex)
            {
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    $"PLC_WRITE_VALUE_INVALID: {ex.Message}", noteOverride);
            }

            var requiredWriteUnits = spec.ResolveReadUnits(res.Address, dataType, 1);
            if (requiredWriteUnits > res.MaxElementCount || (!isBitAddress && encodedBytes.Length == 0))
                return FailOutcome(alias, op.Name, opTypeName, "Blocked", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: 写入 '{res.Address}' ({dataType}) 需要 {requiredWriteUnits} 个元素，超出 Profile 授权上限 {res.MaxElementCount}。", noteOverride);

            displayVal = PlcOperatorParameterContract.FormatScalarToString(unwrapped);
        }

        var encodedPreview = $"HEX: {FormatHexBytes(encodedBytes)} ({dataType}/{byteOrderLabel})";
        var outputs = new Dictionary<string, object>
        {
            ["Response"] = displayVal,
            ["Value"] = displayVal,
            ["DataType"] = dataType,
            ["Status"] = true,
            ["DryRun"] = true
        };
        return new(
            new(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                IsSuccess: true, ResolvedValue: displayVal, EncodedPreview: encodedPreview, Note: noteOverride),
            outputs);
    }

    private AgentV2CommunicationSimulationOutcome SimulatePlcRead(
        Operator op, string alias, string opTypeName, PlcProtocolSpec spec, ResolvedPlcExecutionResource res,
        string dataType, string target, int length,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs, string? noteOverride)
    {
        var isBitAddress = spec.IsBitAddress(res.Address);
        ushort protocolReadUnits;
        if (dataType == "String")
        {
            if (isBitAddress)
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                    $"PLC_DATA_TYPE_MISMATCH: 位地址 '{res.Address}' 不支持 String 读取。", noteOverride);
            if (spec.UsesS7StringHeader && length > SiemensS7Client.MaxS7StringLength)
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                    $"PLC_LENGTH_INVALID: S7 STRING 读取长度不能超过 {SiemensS7Client.MaxS7StringLength} 字节，实际值: {length}。", noteOverride);
            protocolReadUnits = (ushort)length;
        }
        else
        {
            if (isBitAddress && dataType is not ("Bit" or "Bool"))
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                    $"PLC_DATA_TYPE_MISMATCH: 位地址 '{res.Address}' 仅支持 Bit/Bool 类型读取，当前配置类型为 {dataType}。", noteOverride);
            protocolReadUnits = spec.ResolveReadUnits(res.Address, dataType, length);
        }

        if (protocolReadUnits > res.MaxElementCount)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: 读取 '{res.Address}' ({dataType} × {length}) 需要 {protocolReadUnits} 个协议元素，超出 Profile 授权上限 {res.MaxElementCount}。", noteOverride);

        if (!TryResolveTypedReadValue(op, alias, dataType, length, mockIoInputs, out var typedVal, out var usedMock, out var mockError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation, mockError, noteOverride);

        var responseText = PlcOperatorParameterContract.FormatResponseValue(typedVal);
        var outputs = new Dictionary<string, object>
        {
            ["Response"] = responseText,
            ["Value"] = typedVal,
            ["DataType"] = dataType,
            ["Status"] = true,
            ["DryRun"] = true
        };
        return new(
            new(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                IsSuccess: true, ResponsePreview: responseText, Note: noteOverride ?? (usedMock ? "使用模拟输入值" : null)),
            outputs);
    }

    // ─── Modbus TCP Dry-Run ──────────────────────────────────

    private AgentV2CommunicationSimulationOutcome SimulateModbus(
        Operator op, string alias, Dictionary<string, object>? inputs,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs, string? noteOverride)
    {
        const string opTypeName = nameof(OperatorType.ModbusCommunication);
        var rawProfileId = GetStringParam(op, "ProfileId", string.Empty).Trim();
        var rawFc = GetStringParam(op, "FunctionCode", "ReadHolding");
        var normFc = NormalizeModbusFunctionCode(rawFc);
        var rawAddrText = GetStringParam(op, "RegisterAddress", "0").Trim();
        var fallbackDir = normFc is "WriteSingle" or "WriteMultiple" ? "Write" : "Read";

        if (!TryCopyAndNormalizeInputs(inputs, ["Data"], out var safeInputs, out var portError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", fallbackDir, rawProfileId, ExecutionPlcProtocols.ModbusTcp, rawAddrText, rawFc, portError, noteOverride);

        var forbidden = FindForbiddenParam(op, ModbusForbiddenParams);
        if (forbidden != null)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", fallbackDir, rawProfileId, ExecutionPlcProtocols.ModbusTcp, rawAddrText, rawFc,
                $"PLC_RAW_TARGET_FORBIDDEN: {forbidden} cannot grant execution authority; use ProfileId and an allow-listed RegisterAddress/FunctionCode binding.", noteOverride);

        if (!TryParseModbusBaseParameters(op, safeInputs, requireWriteValue: true, out var parsed, out var paramError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", fallbackDir, rawProfileId, ExecutionPlcProtocols.ModbusTcp, rawAddrText, normFc.Length > 0 ? normFc : rawFc, paramError, noteOverride);

        var direction = parsed.IsWrite ? "Write" : "Read";
        var addrStr = parsed.Address.ToString(CultureInfo.InvariantCulture);
        var resolution = _profileResolver.ResolvePlc(
            parsed.ProfileId,
            new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, addrStr, parsed.FunctionCode, parsed.AuthCount));
        if (!resolution.Resolved || resolution.Resource is null)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", direction, parsed.ProfileId, ExecutionPlcProtocols.ModbusTcp, addrStr, parsed.FunctionCode,
                $"{resolution.Code}: {resolution.Message}", noteOverride);

        var res = resolution.Resource;
        var startAddress = ushort.Parse(res.Address, CultureInfo.InvariantCulture);
        var dataType = PlcExecutionResourceBinding.NormalizeDataType(res.DataType);
        var target = FormatPlcTarget(res.Address, res.BindingName);
        var byteOrderLabel = NormalizeModbusByteOrderLabel(res.ByteOrder);
        var byteTransform = ResolveModbusByteTransform(res.ByteOrder);

        return parsed.IsWrite
            ? SimulateModbusWrite(op, alias, opTypeName, res, startAddress, dataType, target, byteTransform, byteOrderLabel, parsed.WriteInput!, noteOverride)
            : SimulateModbusRead(op, alias, opTypeName, res, startAddress, dataType, target, parsed.RequestedCount, parsed.IsBitRead, mockIoInputs, noteOverride);
    }

    private AgentV2CommunicationSimulationOutcome SimulateModbusWrite(
        Operator op, string alias, string opTypeName, ResolvedPlcExecutionResource res, ushort startAddress,
        string dataType, string target, IByteTransform byteTransform, string byteOrderLabel,
        object writeInput, string? noteOverride)
    {
        var isSingle = res.Operation == "WriteSingle";
        if (isSingle && dataType is not ("Bool" or "Bit" or "Byte" or "Word" or "Int16"))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                $"MODBUS_INVALID_WRITE_DATA: FunctionCode 'WriteSingle' cannot write multi-register DataType '{dataType}'; use 'WriteMultiple'.", noteOverride);

        if (dataType == "String")
        {
            if (writeInput is not string text || string.IsNullOrEmpty(text))
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    "MODBUS_INVALID_WRITE_DATA: String DataType requires non-empty text.", noteOverride);
            var ascii = Encoding.ASCII.GetBytes(text);
            var padded = new byte[(ascii.Length + 1) / 2 * 2];
            Buffer.BlockCopy(ascii, 0, padded, 0, ascii.Length);
            var strRegs = BytesToRegisters(padded);
            if (!ValidateModbusWriteBounds(startAddress, strRegs.Length, strRegs.Length, ModbusMaxWriteRegisters, res.MaxElementCount, "registers", out var boundErr))
                return FailOutcome(alias, op.Name, opTypeName, boundErr.StartsWith("RESOURCE_", StringComparison.Ordinal) ? "Blocked" : "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation, boundErr, noteOverride);

            var summary = $"Write succeeded: {strRegs.Length} registers";
            var preview = FormatModbusRegistersPreview(startAddress, strRegs, dataType, byteOrderLabel);
            return new(
                new(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    IsSuccess: true, ResolvedValue: text, EncodedPreview: preview, Note: noteOverride),
                new Dictionary<string, object> { ["Response"] = summary, ["Value"] = text, ["Status"] = true, ["DryRun"] = true });
        }

        List<object> items;
        if (isSingle) items = [writeInput];
        else if (!TrySplitModbusWriteElements(writeInput, out items, out var splitError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation, splitError, noteOverride);

        if (dataType is "Bool" or "Bit")
        {
            if (!isSingle && !ValidateModbusWriteBounds(startAddress, items.Count, items.Count, ModbusMaxWriteCoils, res.MaxElementCount, "coils", out var coilBoundErr))
                return FailOutcome(alias, op.Name, opTypeName, coilBoundErr.StartsWith("RESOURCE_", StringComparison.Ordinal) ? "Blocked" : "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation, coilBoundErr, noteOverride);

            var coils = new bool[items.Count];
            for (var i = 0; i < items.Count; i++)
            {
                try { coils[i] = PlcOperatorParameterContract.EncodeValue(byteTransform, items[i], "Bool")[0] != 0; }
                catch (Exception ex)
                {
                    return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                        $"MODBUS_INVALID_WRITE_DATA: {ex.Message}", noteOverride);
                }
            }

            object coilVal = coils.Length == 1 ? coils[0] : coils;
            var coilSummary = isSingle ? $"Write succeeded: {coils[0]}" : $"Write succeeded: {coils.Length} coils";
            var coilPreview = $"Coils[{startAddress}]: {string.Join(" ", coils.Select(c => c ? "1" : "0"))} ({dataType})";
            return new(
                new(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    IsSuccess: true, ResolvedValue: PlcOperatorParameterContract.FormatResponseValue(coilVal), EncodedPreview: coilPreview, Note: noteOverride),
                new Dictionary<string, object> { ["Response"] = coilSummary, ["Value"] = coilVal, ["Status"] = true, ["DryRun"] = true });
        }

        var allRegs = new List<ushort>(items.Count * PlcOperatorParameterContract.GetMinimumWordCountForDataType(dataType));
        var typed = new object[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            try
            {
                var bytes = PlcOperatorParameterContract.EncodeValue(byteTransform, items[i], dataType);
                if (dataType == "Byte")
                {
                    allRegs.Add(bytes[0]);
                    typed[i] = bytes[0];
                }
                else
                {
                    allRegs.AddRange(BytesToRegisters(bytes));
                    typed[i] = PlcOperatorParameterContract.DecodeBytes(byteTransform, bytes, dataType);
                }
            }
            catch (Exception ex)
            {
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                    $"MODBUS_INVALID_WRITE_DATA: {ex.Message}", noteOverride);
            }
        }

        if (!isSingle && !ValidateModbusWriteBounds(startAddress, items.Count, allRegs.Count, ModbusMaxWriteRegisters, res.MaxElementCount, "registers", out var regBoundErr))
            return FailOutcome(alias, op.Name, opTypeName, regBoundErr.StartsWith("RESOURCE_", StringComparison.Ordinal) ? "Blocked" : "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation, regBoundErr, noteOverride);

        var regArray = allRegs.ToArray();
        object typedResult = typed.Length == 1 ? typed[0] : typed;
        var resolvedStr = PlcOperatorParameterContract.FormatResponseValue(typedResult);
        var regSummary = isSingle ? $"Write succeeded: {Convert.ToString(typed[0], CultureInfo.InvariantCulture)}" : $"Write succeeded: {regArray.Length} registers";
        var regPreview = FormatModbusRegistersPreview(startAddress, regArray, dataType, byteOrderLabel);
        return new(
            new(alias, op.Name, opTypeName, "DryRun", "Write", res.ProfileId, res.Protocol, target, res.Operation,
                IsSuccess: true, ResolvedValue: resolvedStr, EncodedPreview: regPreview, Note: noteOverride),
            new Dictionary<string, object> { ["Response"] = regSummary, ["Value"] = typedResult, ["Status"] = true, ["DryRun"] = true });
    }

    private AgentV2CommunicationSimulationOutcome SimulateModbusRead(
        Operator op, string alias, string opTypeName, ResolvedPlcExecutionResource res, ushort startAddress,
        string dataType, string target, int requestedCount, bool isBitRead,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs, string? noteOverride)
    {
        var totalPoints = isBitRead ? (long)requestedCount : (long)requestedCount * PlcOperatorParameterContract.GetMinimumWordCountForDataType(dataType);
        var maxLimit = isBitRead ? ModbusMaxReadCoils : ModbusMaxReadRegisters;
        if (totalPoints < 1 || totalPoints > maxLimit)
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                $"MODBUS_REGISTER_COUNT_OUT_OF_RANGE: Reading {requestedCount} element(s) of {dataType} requires {totalPoints} point(s), exceeding limit {maxLimit}.", noteOverride);
        if (startAddress + totalPoints > 65536)
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                $"MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE: Address {startAddress} + {totalPoints} exceeds 65535.", noteOverride);

        var effectiveType = isBitRead ? "Bool" : dataType;
        if (!TryResolveTypedReadValue(op, alias, effectiveType, requestedCount, mockIoInputs, out var typedVal, out var usedMock, out var mockError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation, mockError, noteOverride);

        var responseText = FormatModbusReadResponse(typedVal);
        return new(
            new(alias, op.Name, opTypeName, "DryRun", "Read", res.ProfileId, res.Protocol, target, res.Operation,
                IsSuccess: true, ResponsePreview: responseText, Note: noteOverride ?? (usedMock ? "使用模拟输入值" : null)),
            new Dictionary<string, object> { ["Response"] = responseText, ["Value"] = typedVal, ["Status"] = true, ["DryRun"] = true });
    }

    // ─── TCP Dry-Run ─────────────────────────────────────────

    private AgentV2CommunicationSimulationOutcome SimulateTcp(
        Operator op, string alias, Dictionary<string, object>? inputs,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs, string? noteOverride)
    {
        const string opTypeName = nameof(OperatorType.TcpCommunication);
        var rawProfileId = GetStringParam(op, "ProfileId", string.Empty).Trim();
        var rawOp = OperatorEnumOptionHelper.StripLabel(GetStringParam(op, "Operation", "SendAndReceive")).Trim();
        var fallbackDir = ResolveTcpDirection(rawOp);

        if (!TryCopyAndNormalizeInputs(inputs, ["Data"], out var safeInputs, out var portError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", fallbackDir, rawProfileId, "TCP", string.Empty, rawOp, portError, noteOverride);

        if (FindForbiddenParam(op, TcpForbiddenParams) != null)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", fallbackDir, rawProfileId, "TCP", string.Empty, rawOp,
                "TCP_RAW_ENDPOINT_FORBIDDEN: 禁止在节点参数中直填 IpAddress/Port，请改用服务端 ProfileId。", noteOverride);

        if (!TryParseTcpParameters(op, out var parsed, out var paramError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", fallbackDir, rawProfileId, "TCP", string.Empty, rawOp, paramError, noteOverride);

        var direction = ResolveTcpDirection(parsed.Operation);
        var resolution = _profileResolver.ResolveTcp(parsed.ProfileId, parsed.Operation);
        if (!resolution.Resolved || resolution.Resource is null)
            return FailOutcome(alias, op.Name, opTypeName, "Blocked", direction, parsed.ProfileId, "TCP", string.Empty, parsed.Operation,
                $"{resolution.Code}: {resolution.Message}", noteOverride);

        var profile = resolution.Resource.Profile;
        var target = TcpCommunicationProfile.NormalizeMode(profile.Mode);
        var isHex = parsed.DataFormat == "Hex";
        string? resolvedValue = null;
        string? encodedPreview = null;

        if (parsed.Operation != "ReceiveOnly")
        {
            var payload = ResolveTcpPayload(safeInputs, parsed.SendData, isHex);
            resolvedValue = payload;
            if (isHex)
            {
                if (!TryParseHexBytes(payload, out var hexBytes, out var hexError))
                    return FailOutcome(alias, op.Name, opTypeName, "DryRun", direction, profile.Id, "TCP", target, parsed.Operation, hexError, noteOverride);
                encodedPreview = hexBytes.Length > 0 ? $"HEX: {FormatHexBytes(hexBytes)} ({hexBytes.Length}B)" : "HEX: (empty, 0B)";
            }
            else
            {
                var encodingName = parsed.Encoding == "Profile"
                    ? (string.Equals(profile.Encoding, TcpCommunicationProfile.EncodingHex, StringComparison.OrdinalIgnoreCase) ? TcpCommunicationProfile.EncodingUtf8 : TcpCommunicationProfile.NormalizeEncoding(profile.Encoding))
                    : parsed.Encoding;
                var textEncoding = ResolveTcpTextEncoding(encodingName);
                var lineEnding = ResolveTcpProfileLineEnding(profile);
                var appendedLineEnding = !string.IsNullOrEmpty(lineEnding) && !payload.EndsWith(lineEnding, StringComparison.Ordinal);
                var wireText = appendedLineEnding ? payload + lineEnding : payload;
                var wireBytes = textEncoding.GetBytes(wireText);
                var suffix = appendedLineEnding ? $" (+{profile.LineEnding})" : string.Empty;
                encodedPreview = $"TEXT({encodingName}, {wireBytes.Length}B): \"{EscapeForPreview(wireText)}\"{suffix}";
            }
        }

        string response;
        string? responsePreview;
        int bytesReceived;
        var usedMock = false;
        if (parsed.Operation == "SendOnly")
        {
            response = string.Empty;
            responsePreview = null;
            bytesReceived = 0;
        }
        else
        {
            var fallbackResp = parsed.Operation == "ReceiveOnly" ? "DRY_RUN_MSG" : "DRY_RUN_ACK";
            if (TryFindMockIoInput(op, alias, mockIoInputs, out var mockElement))
            {
                response = FormatMockJsonAsString(mockElement);
                usedMock = true;
            }
            else if (!string.IsNullOrWhiteSpace(profile.SampleResponse))
            {
                response = profile.SampleResponse;
            }
            else
            {
                response = fallbackResp;
            }

            responsePreview = response;
            bytesReceived = Encoding.UTF8.GetByteCount(response);
        }

        return new(
            new(alias, op.Name, opTypeName, "DryRun", direction, profile.Id, "TCP", target, parsed.Operation,
                IsSuccess: true, ResolvedValue: resolvedValue, EncodedPreview: encodedPreview, ResponsePreview: responsePreview,
                Note: noteOverride ?? (usedMock ? "使用模拟输入响应" : null)),
            new Dictionary<string, object> { ["Response"] = response, ["IsSuccess"] = true, ["BytesReceived"] = bytesReceived, ["DryRun"] = true });
    }

    // ─── TriggerModule Dry-Run ───────────────────────────────

    private AgentV2CommunicationSimulationOutcome SimulateTrigger(
        Operator op, string alias, Dictionary<string, object>? inputs,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs, string? noteOverride)
    {
        const string opTypeName = nameof(OperatorType.TriggerModule);
        var rawMode = OperatorEnumOptionHelper.StripLabel(GetStringParam(op, "TriggerMode", "Software"));
        if (!FlowTimingCore.TryParseTriggerMode(rawMode, out var mode, out var modeError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Trigger", string.Empty, "Trigger", rawMode, "Trigger", modeError, noteOverride);

        if (mode == TriggerModuleMode.Timer && !FlowTimingCore.TryValidateTriggerInterval(op, out _, out var intervalError))
            return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Trigger", string.Empty, "Trigger", mode.ToString(), "Trigger", intervalError, noteOverride);

        var triggered = true;
        var usedMock = false;
        if (TryFindMockIoInput(op, alias, mockIoInputs, out var mockElement))
        {
            if (!OperatorValueConverter.TryParseIndustrialBoolean(mockElement, out triggered))
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Trigger", string.Empty, "Trigger", mode.ToString(), "Trigger",
                    $"TriggerModule 模拟输入无法解析为布尔值: {mockElement.GetRawText()}。", noteOverride);
            usedMock = true;
        }
        else if (mode == TriggerModuleMode.ExternalSignal && inputs != null &&
                 TryGetInputCaseInsensitive(inputs, "Signal", out var signalRaw))
        {
            if (!OperatorValueConverter.TryParseIndustrialBoolean(signalRaw, out var parsedSignal))
                return FailOutcome(alias, op.Name, opTypeName, "DryRun", "Trigger", string.Empty, "Trigger", mode.ToString(), "Trigger",
                    $"TRIGGER_INVALID_SIGNAL: ExternalSignal 模式下上游 Signal 无法解析为工业布尔值: '{signalRaw}'。", noteOverride);
            triggered = parsedSignal;
        }

        var timestamp = DateTime.UtcNow.ToString("O");
        return new(
            new(alias, op.Name, opTypeName, "DryRun", "Trigger", string.Empty, "Trigger", mode.ToString(), "Trigger",
                IsSuccess: true, ResponsePreview: triggered.ToString(), Note: noteOverride ?? (usedMock ? "使用模拟触发信号" : null)),
            new Dictionary<string, object>
            {
                ["Triggered"] = triggered,
                ["Timestamp"] = timestamp,
                ["TriggerCount"] = triggered ? 1 : 0,
                ["DryRun"] = true
            });
    }

    // ─── 参数解析与编解码辅助方法 ─────────────────────────────

    private static bool TryParsePlcParameters(Operator op, out ParsedPlcParams parsed, out string error)
    {
        parsed = default;
        var profileId = GetStringParam(op, "ProfileId", string.Empty).Trim();
        var address = GetStringParam(op, "Address", string.Empty).Trim();
        var operationRaw = GetStringParam(op, "Operation", "Read");
        if (!PlcOperatorParameterContract.TryNormalizeOperation(operationRaw, out var operation))
        { error = "PLC_OPERATION_INVALID: Operation must be Read or Write."; return false; }
        if (OperatorParameterValueSemantics.IsMissing(address))
        { error = "PLC_ADDRESS_REQUIRED: PLC地址不能为空。"; return false; }

        var isRead = operation == "Read";
        var length = 1;
        if (isRead)
        {
            if (!TryGetStrictIntParam(op, "Length", 1, PlcOperatorParameterContract.MinReadLength, PlcOperatorParameterContract.MaxReadLength, out length, out var lenErr))
            { error = $"PLC_LENGTH_INVALID: {lenErr}"; return false; }
            var pollingModeRaw = GetStringParam(op, "PollingMode", "None");
            if (!PlcOperatorParameterContract.TryNormalizePollingMode(pollingModeRaw, out var pollingMode))
            { error = "PLC_POLLING_MODE_INVALID: PollingMode must be None or WaitForValue."; return false; }
            if (pollingMode == "WaitForValue")
            {
                if (!PlcOperatorParameterContract.TryNormalizePollingCondition(GetStringParam(op, "PollingCondition", "Equal"), out _))
                { error = $"PLC_POLLING_CONDITION_INVALID: PollingCondition must be one of: {string.Join(", ", PlcOperatorParameterContract.SupportedPollingConditions)}."; return false; }
                if (!TryGetStrictIntParam(op, "PollingTimeout", 30000, PlcOperatorParameterContract.MinPollingTimeoutMs, PlcOperatorParameterContract.MaxPollingTimeoutMs, out _, out var tErr))
                { error = $"PLC_POLLING_TIMEOUT_INVALID: {tErr}"; return false; }
                if (!TryGetStrictIntParam(op, "PollingInterval", 50, PlcOperatorParameterContract.MinPollingIntervalMs, PlcOperatorParameterContract.MaxPollingIntervalMs, out _, out var iErr))
                { error = $"PLC_POLLING_INTERVAL_INVALID: {iErr}"; return false; }
            }
        }

        parsed = new(profileId, address, operation, length);
        error = string.Empty;
        return true;
    }

    private static bool TryParseModbusBaseParameters(
        Operator op, Dictionary<string, object>? inputs, bool requireWriteValue, out ParsedModbusParams parsed, out string error)
    {
        parsed = default;
        var protocol = OperatorEnumOptionHelper.StripLabel(GetStringParam(op, "Protocol", "TCP"));
        if (!protocol.Equals("TCP", StringComparison.OrdinalIgnoreCase))
        {
            error = protocol.Equals("RTU", StringComparison.OrdinalIgnoreCase)
                ? "MODBUS_RTU_UNSUPPORTED: Modbus RTU is not supported by this package operator."
                : "MODBUS_PROTOCOL_UNSUPPORTED: ModbusCommunication only supports TCP.";
            return false;
        }

        var forbidden = FindForbiddenParam(op, ModbusForbiddenParams);
        if (forbidden != null)
        {
            error = $"PLC_RAW_TARGET_FORBIDDEN: {forbidden} cannot grant execution authority; use ProfileId and an allow-listed RegisterAddress/FunctionCode binding.";
            return false;
        }

        var rawFc = GetStringParam(op, "FunctionCode", "ReadHolding");
        var fc = NormalizeModbusFunctionCode(rawFc);
        if (fc.Length == 0) { error = $"MODBUS_FUNCTION_CODE_INVALID: Unsupported FunctionCode '{rawFc}'."; return false; }
        if (!TryGetStrictIntParam(op, "RegisterAddress", 0, 0, ushort.MaxValue, out var address, out var addrErr))
        { error = $"MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE: {addrErr}"; return false; }
        if (!TryGetStrictIntParam(op, "TimeoutMs", ModbusDefaultTimeoutMs, ModbusMinTimeoutMs, ModbusMaxTimeoutMs, out _, out var timeoutErr))
        { error = $"MODBUS_TIMEOUT_OUT_OF_RANGE: {timeoutErr}"; return false; }

        var isWrite = fc is "WriteSingle" or "WriteMultiple";
        var isBitRead = fc is "ReadCoils" or "ReadDiscreteInputs";
        var requestedCount = 1;
        object? writeInput = isWrite ? ResolveWriteValue(op, inputs) : null;
        int authCount;
        if (isWrite)
        {
            if (writeInput is null && requireWriteValue)
            { error = "MODBUS_WRITE_VALUE_REQUIRED: WriteValue or upstream JudgmentValue/Value/Data is required."; return false; }
            authCount = writeInput is null || fc == "WriteSingle" ? 1 : EstimateModbusWriteElementCount(writeInput);
            if (authCount < 1) { error = "MODBUS_WRITE_VALUE_REQUIRED: WriteMultiple requires at least one value."; return false; }
        }
        else
        {
            var maxCount = isBitRead ? ModbusMaxReadCoils : ModbusMaxReadRegisters;
            if (!TryGetStrictIntParam(op, "RegisterCount", 1, 1, maxCount, out requestedCount, out var cntErr))
            { error = $"MODBUS_REGISTER_COUNT_OUT_OF_RANGE: {cntErr}"; return false; }
            authCount = requestedCount;
        }

        parsed = new(GetStringParam(op, "ProfileId", string.Empty).Trim(), fc, address, requestedCount, authCount, isWrite, isBitRead, writeInput);
        error = string.Empty;
        return true;
    }

    private static bool TryParseTcpParameters(Operator op, out ParsedTcpParams parsed, out string error)
    {
        parsed = default;
        if (FindForbiddenParam(op, TcpForbiddenParams) != null)
        { error = "TCP_RAW_ENDPOINT_FORBIDDEN: 禁止在节点参数中直填 IpAddress/Port，请改用服务端 ProfileId。"; return false; }

        var profileId = GetStringParam(op, "ProfileId", string.Empty).Trim();
        if (OperatorParameterValueSemantics.IsMissing(profileId))
        { error = "TCP_PROFILE_REQUIRED: TCP 通信必须指定服务端 ProfileId。"; return false; }

        if (!TryReadEnumParam(op, "Operation", "SendAndReceive", ValidTcpOperations, out var operation, out error) ||
            !TryReadEnumParam(op, "DataFormat", "Text", ValidTcpDataFormats, out var dataFormat, out error) ||
            !TryReadEnumParam(op, "Encoding", "Profile", ValidTcpEncodings, out var encoding, out error) ||
            !TryReadEnumParam(op, "ReceiveEndMode", "Profile", ValidTcpReceiveEndModes, out var receiveEndMode, out error) ||
            !TryGetStrictIntParam(op, "FixedLength", 0, 0, TcpCommunicationProfile.MaxFrameBytes, out var fixedLength, out error) ||
            !TryGetStrictIntParam(op, "TimeoutMs", 0, 0, TcpCommunicationProfile.MaxTimeoutMs, out _, out error))
            return false;

        var rawDelimiter = GetStringParam(op, "Delimiter", "\\r\\n");
        if (operation != "SendOnly" && receiveEndMode == "Delimiter")
        {
            if (string.IsNullOrEmpty(rawDelimiter) || OperatorParameterValueSemantics.IsPendingSentinel(rawDelimiter) ||
                string.IsNullOrEmpty(UnescapeControlSequences(rawDelimiter)))
            { error = "自定义分隔符模式下必须指定非空结束分隔符 Delimiter。"; return false; }
        }
        if (operation != "SendOnly" && receiveEndMode == "FixedLength" && fixedLength < 1)
        { error = $"固定字节长度模式下 FixedLength 必须在 1-{TcpCommunicationProfile.MaxFrameBytes} 之间（当前值：{fixedLength}）。"; return false; }

        var sendData = GetStringParam(op, "SendData", string.Empty);
        parsed = new(profileId, operation, OperatorParameterValueSemantics.IsPendingSentinel(sendData) ? string.Empty : sendData, dataFormat, encoding, receiveEndMode);
        error = string.Empty;
        return true;
    }

    private static bool TryResolveTypedReadValue(
        Operator op, string alias, string dataType, int count,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs,
        out object typedValue, out bool usedMock, out string error)
    {
        error = string.Empty;
        if (TryFindMockIoInput(op, alias, mockIoInputs, out var mockElement))
        {
            usedMock = true;
            return TryCoerceMockReadValue(mockElement, dataType, out typedValue, out error);
        }

        usedMock = false;
        var scalar = GetSafeDefaultReadScalar(dataType);
        typedValue = count > 1 && dataType != "String" ? CreateRepeatedTypedArray(scalar, count) : scalar;
        return true;
    }

    private static bool TryCoerceMockReadValue(JsonElement element, string dataType, out object typedValue, out string error)
    {
        typedValue = string.Empty;
        error = string.Empty;
        if (dataType == "String")
        {
            typedValue = FormatMockJsonAsString(element);
            return true;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var items = new List<object>();
            foreach (var item in element.EnumerateArray())
            {
                if (!TryCoerceMockScalar(item, dataType, out var coerced, out error)) return false;
                items.Add(coerced);
            }
            if (items.Count == 0) { error = $"MOCK_IO_INVALID: {dataType} 模拟输入数组不能为空。"; return false; }
            typedValue = items.Count == 1 ? items[0] : ConvertListToTypedArray(items, items[0].GetType());
            return true;
        }

        return TryCoerceMockScalar(element, dataType, out typedValue, out error);
    }

    private static bool TryCoerceMockScalar(JsonElement element, string dataType, out object typedValue, out string error)
    {
        typedValue = string.Empty;
        error = string.Empty;
        try
        {
            var encoded = PlcOperatorParameterContract.EncodeValue(BigEndianTransform.Instance, element, dataType);
            typedValue = PlcOperatorParameterContract.DecodeBytes(BigEndianTransform.Instance, encoded, dataType);
            return true;
        }
        catch (Exception ex)
        {
            error = $"MOCK_IO_INVALID: 无法将模拟输入 '{element.GetRawText()}' 转换为 {dataType}: {ex.Message}";
            return false;
        }
    }

    private static object GetSafeDefaultReadScalar(string dataType) => dataType switch
    {
        "Bit" or "Bool" => true,
        "Byte" => (byte)1,
        "Word" => (ushort)1,
        "Int16" => (short)1,
        "DWord" => (uint)1,
        "Int32" => 1,
        "LWord" => (ulong)1,
        "Int64" => 1L,
        "Float" => 1.0f,
        "Double" => 1.0d,
        "String" => "MOCK_OK",
        _ => (ushort)1
    };

    private static Array CreateRepeatedTypedArray(object scalar, int count)
    {
        var arr = Array.CreateInstance(scalar.GetType(), count);
        for (var i = 0; i < count; i++) arr.SetValue(scalar, i);
        return arr;
    }

    private static Array ConvertListToTypedArray(List<object> items, Type elemType)
    {
        var arr = Array.CreateInstance(elemType, items.Count);
        for (var i = 0; i < items.Count; i++) arr.SetValue(items[i], i);
        return arr;
    }

    private static bool TryFindMockIoInput(
        Operator op, string alias, IReadOnlyDictionary<string, JsonElement>? mockIoInputs, out JsonElement element)
    {
        element = default;
        if (mockIoInputs is null || mockIoInputs.Count == 0) return false;
        string[] keys = [alias, op.Name, op.Id.ToString(), op.Id.ToString("N")];
        foreach (var candidate in keys)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (mockIoInputs.TryGetValue(candidate, out var direct) && direct.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            { element = direct; return true; }
            foreach (var kv in mockIoInputs)
            {
                if (string.Equals(kv.Key, candidate, StringComparison.OrdinalIgnoreCase) &&
                    kv.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                { element = kv.Value; return true; }
            }
        }
        return false;
    }

    private static object? ResolveWriteValue(Operator op, Dictionary<string, object>? inputs)
    {
        if (inputs is { Count: > 0 })
        {
            foreach (var key in WriteInputPriorityKeys)
            {
                if (!TryGetInputCaseInsensitive(inputs, key, out var raw) || raw is null) continue;
                var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
                if (unwrapped is null || (unwrapped is string s && string.IsNullOrWhiteSpace(s))) continue;
                return unwrapped;
            }
        }

        var param = FindParameter(op, "WriteValue");
        var rawStatic = param?.GetValue() ?? param?.Value;
        var staticVal = rawStatic is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(rawStatic);
        return staticVal is string text && OperatorParameterValueSemantics.IsMissing(text) ? null : staticVal;
    }

    private static bool TryCopyAndNormalizeInputs(
        Dictionary<string, object>? inputs, ReadOnlySpan<string> declaredPorts,
        out Dictionary<string, object>? normalized, out string error)
    {
        if (inputs is null || inputs.Count == 0) { normalized = null; error = string.Empty; return true; }
        normalized = new Dictionary<string, object>(inputs);
        return OperatorScalarInputHelper.TryNormalizeInputPorts(normalized, declaredPorts, out error);
    }

    private static bool TryGetInputCaseInsensitive(Dictionary<string, object> inputs, string key, out object? value)
    {
        if (inputs.TryGetValue(key, out value)) return true;
        foreach (var kv in inputs)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) { value = kv.Value; return true; }
        value = null;
        return false;
    }

    private static Parameter? FindParameter(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string? FindForbiddenParam(Operator op, string[] forbidden) =>
        op.Parameters.FirstOrDefault(p => forbidden.Contains(p.Name, StringComparer.OrdinalIgnoreCase))?.Name;

    private static string GetStringParam(Operator op, string name, string defaultValue)
    {
        var raw = FindParameter(op, name);
        var val = raw is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(raw.GetValue() ?? raw.Value);
        return val is null ? defaultValue : Convert.ToString(val, CultureInfo.InvariantCulture) ?? defaultValue;
    }

    private static bool TryGetStrictIntParam(Operator op, string name, int defaultValue, int min, int max, out int value, out string error)
    {
        var param = FindParameter(op, name);
        var unwrapped = param is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(param.GetValue() ?? param.Value);
        if (unwrapped is null || (unwrapped is string s && string.IsNullOrWhiteSpace(s)))
        { value = defaultValue; error = string.Empty; return true; }
        return PlcOperatorParameterContract.TryParseStrictInt(unwrapped, name, min, max, out value, out error);
    }

    private static bool TryReadEnumParam(Operator op, string name, string defaultValue, string[] allowed, out string value, out string error)
    {
        value = defaultValue;
        error = string.Empty;
        var param = FindParameter(op, name);
        var raw = param is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(param.GetValue() ?? param.Value);
        if (raw is null) return true;
        if (raw is not string rawText)
        { error = $"参数 '{name}' 必须为有效枚举字符串（允许值：{string.Join(", ", allowed)}）。"; return false; }

        var candidate = OperatorEnumOptionHelper.StripLabel(rawText).Trim();
        foreach (var item in allowed)
            if (string.Equals(candidate, item, StringComparison.OrdinalIgnoreCase)) { value = item; return true; }
        error = $"参数 '{name}' 的值 '{rawText}' 不受支持（允许值：{string.Join(", ", allowed)}）。";
        return false;
    }

    private static PlcProtocolSpec GetPlcSpec(OperatorType opType) => opType switch
    {
        OperatorType.SiemensS7Communication => new(
            ExecutionPlcProtocols.SiemensS7, S7ForbiddenParams, BigEndianTransform.Instance, true, true,
            static addr => S7Parser.Parse(addr) is { IsSuccess: true, Content.DataType: PlcDataType.Bit },
            static (addr, dt, count) =>
            {
                var parsed = S7Parser.Parse(addr);
                if (!parsed.IsSuccess || parsed.Content is null || parsed.Content.DataType == PlcDataType.Bit)
                    return checked((ushort)Math.Max(1, count));
                var elemBytes = SiemensS7Client.GetElementByteSize(parsed.Content.DataType);
                var reqBytes = checked(PlcOperatorParameterContract.GetRequiredByteCountForDataType(dt) * Math.Max(1, count));
                return checked((ushort)Math.Max(1, (reqBytes + elemBytes - 1) / elemBytes));
            }),
        OperatorType.MitsubishiMcCommunication => new(
            ExecutionPlcProtocols.MitsubishiMc, CommonPlcForbiddenParams, LittleEndianTransform.Instance, false, false,
            static addr => McParser.Parse(addr) is { IsSuccess: true, Content.DataType: PlcDataType.Bit },
            static (addr, dt, count) => McParser.Parse(addr) is { IsSuccess: true, Content.DataType: PlcDataType.Bit }
                ? checked((ushort)Math.Max(1, count))
                : checked((ushort)(Math.Max(1, count) * PlcOperatorParameterContract.GetMinimumWordCountForDataType(dt)))),
        _ => new(
            ExecutionPlcProtocols.OmronFins, CommonPlcForbiddenParams, WordSwappedBigEndianTransform.Instance, false, false,
            static addr => FinsParser.Parse(addr) is { IsSuccess: true, Content.DataType: PlcDataType.Bit },
            static (addr, dt, count) => FinsParser.Parse(addr) is { IsSuccess: true, Content.DataType: PlcDataType.Bit }
                ? checked((ushort)Math.Max(1, count))
                : checked((ushort)(Math.Max(1, count) * PlcOperatorParameterContract.GetMinimumWordCountForDataType(dt))))
    };

    private static string ResolvePlcByteOrderLabel(IByteTransform transform) => transform switch
    {
        BigEndianTransform => "BigEndian",
        LittleEndianTransform => "LittleEndian",
        WordSwappedBigEndianTransform => "CDAB",
        WordSwappedLittleEndianTransform => "BADC",
        _ => transform.GetType().Name
    };

    private static string NormalizeModbusFunctionCode(string? rawFc) =>
        OperatorEnumOptionHelper.StripLabel(rawFc).Trim().ToUpperInvariant() switch
        {
            "READCOILS" => "ReadCoils",
            "READDISCRETEINPUTS" => "ReadDiscreteInputs",
            "READHOLDING" => "ReadHolding",
            "READINPUTREGISTERS" => "ReadInputRegisters",
            "WRITESINGLE" => "WriteSingle",
            "WRITEMULTIPLE" => "WriteMultiple",
            _ => string.Empty
        };

    private static string NormalizeModbusByteOrderLabel(string? byteOrder) => (byteOrder ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "BADC" => "BADC",
        "CDAB" => "CDAB",
        "DCBA" or "LITTLEENDIAN" => "DCBA",
        _ => "ABCD"
    };

    private static IByteTransform ResolveModbusByteTransform(string? byteOrder) => NormalizeModbusByteOrderLabel(byteOrder) switch
    {
        "BADC" => WordSwappedLittleEndianTransform.Instance,
        "CDAB" => WordSwappedBigEndianTransform.Instance,
        "DCBA" => LittleEndianTransform.Instance,
        _ => BigEndianTransform.Instance
    };

    private static int EstimateModbusWriteElementCount(object writeInput) => writeInput switch
    {
        string s => string.IsNullOrWhiteSpace(s) ? 0 : s.Split(',', StringSplitOptions.TrimEntries).Length,
        JsonElement je when je.ValueKind == JsonValueKind.Array => je.GetArrayLength(),
        IEnumerable list => list.Cast<object?>().Count(),
        _ => 1
    };

    private static bool TrySplitModbusWriteElements(object writeInput, out List<object> items, out string error)
    {
        items = new List<object>();
        error = string.Empty;
        if (writeInput is string text)
        {
            if (string.IsNullOrWhiteSpace(text)) { error = "MODBUS_WRITE_VALUE_REQUIRED: WriteValue cannot be empty."; return false; }
            foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
            {
                if (string.IsNullOrEmpty(part)) { error = "MODBUS_INVALID_WRITE_DATA: WriteValue contains an empty comma-separated element."; return false; }
                items.Add(part);
            }
            return items.Count > 0;
        }
        if (writeInput is JsonElement je && je.ValueKind == JsonValueKind.Array)
        {
            foreach (var elem in je.EnumerateArray())
            {
                var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(elem);
                if (unwrapped is null) { error = "MODBUS_INVALID_WRITE_DATA: Write array contains a null element."; return false; }
                items.Add(unwrapped);
            }
            if (items.Count == 0) { error = "MODBUS_WRITE_VALUE_REQUIRED: Write array cannot be empty."; return false; }
            return true;
        }
        if (writeInput is IEnumerable enumerable)
        {
            foreach (var rawItem in enumerable)
            {
                var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawItem);
                if (unwrapped is null) { error = "MODBUS_INVALID_WRITE_DATA: Write array contains a null element."; return false; }
                items.Add(unwrapped);
            }
            if (items.Count == 0) { error = "MODBUS_WRITE_VALUE_REQUIRED: Write array cannot be empty."; return false; }
            return true;
        }
        items.Add(writeInput);
        return true;
    }

    private static bool ValidateModbusWriteBounds(ushort start, int elemCount, int wireCount, int protocolMax, int profileMax, string unit, out string error)
    {
        if (elemCount > profileMax) { error = $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: Requested {elemCount} element(s), exceeding MaxElementCount {profileMax}."; return false; }
        if (wireCount > protocolMax) { error = $"MODBUS_WRITE_LIMIT_EXCEEDED: WriteMultiple supports at most {protocolMax} {unit} per request (requested {wireCount})."; return false; }
        if (start + wireCount > 65536) { error = $"MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE: Address {start} + {wireCount} exceeds 65535."; return false; }
        error = string.Empty;
        return true;
    }

    private static ushort[] BytesToRegisters(byte[] bytes)
    {
        var regs = new ushort[bytes.Length / 2];
        for (var i = 0; i < regs.Length; i++) regs[i] = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i * 2, 2));
        return regs;
    }

    private static string FormatModbusRegistersPreview(ushort startAddress, ushort[] regs, string dataType, string byteOrderLabel) =>
        $"Regs[{startAddress}]: {string.Join(" ", regs.Select(r => $"0x{r:X4}"))} ({dataType}/{byteOrderLabel})";

    private static string FormatModbusReadResponse(object value) => value is Array arr
        ? string.Join(", ", arr.Cast<object?>().Select(v => v is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : v?.ToString() ?? string.Empty))
        : PlcOperatorParameterContract.FormatResponseValue(value);

    private static string ResolveTcpDirection(string operation) => operation.ToUpperInvariant() switch
    {
        "SENDONLY" => "Write",
        "RECEIVEONLY" => "Read",
        _ => "ReadWrite"
    };

    private static string ResolveTcpPayload(Dictionary<string, object>? inputs, string sendData, bool isHex)
    {
        if (inputs != null && inputs.TryGetValue("Data", out var rawInput))
        {
            var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawInput);
            if (unwrapped is not null)
                return unwrapped is string text ? text : JsonSerializer.Serialize(unwrapped);
        }
        return isHex ? sendData : UnescapeControlSequences(sendData);
    }

    private static bool TryParseHexBytes(string value, out byte[] bytes, out string error)
    {
        bytes = Array.Empty<byte>();
        var compact = new string((value ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        if (compact.Length == 0) { error = string.Empty; return true; }
        if (compact.Length % 2 != 0) { error = "HEX 内容必须是偶数位。"; return false; }
        try { bytes = Convert.FromHexString(compact); error = string.Empty; return true; }
        catch (FormatException) { error = "HEX 内容包含非法字符。"; return false; }
    }

    private static Encoding ResolveTcpTextEncoding(string encodingName) => TcpCommunicationProfile.NormalizeEncoding(encodingName) switch
    {
        TcpCommunicationProfile.EncodingAscii => Encoding.ASCII,
        TcpCommunicationProfile.EncodingGbk => Encoding.GetEncoding(936),
        _ => Encoding.UTF8
    };

    private static string ResolveTcpProfileLineEnding(TcpCommunicationProfile profile) =>
        profile.FrameMode == TcpCommunicationProfile.FrameModeLine
            ? profile.LineEnding switch
            {
                TcpCommunicationProfile.LineEndingCr => "\r",
                TcpCommunicationProfile.LineEndingLf => "\n",
                TcpCommunicationProfile.LineEndingCrlf => "\r\n",
                _ => string.Empty
            }
            : string.Empty;

    private static string UnescapeControlSequences(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains('\\', StringComparison.Ordinal)) return input;
        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] == '\\' && i + 1 < input.Length)
            {
                var rep = input[i + 1] switch { 'r' => '\r', 'n' => '\n', 't' => '\t', '\\' => '\\', _ => '\0' };
                if (rep != '\0') { sb.Append(rep); i++; continue; }
            }
            sb.Append(input[i]);
        }
        return sb.ToString();
    }

    private static string EscapeForPreview(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);

    private static string FormatHexBytes(byte[] bytes) =>
        bytes.Length == 0 ? string.Empty : string.Join(' ', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    private static string FormatPlcTarget(string address, string bindingName) =>
        string.IsNullOrWhiteSpace(bindingName) ? address : $"{address} ({bindingName.Trim()})";

    private static string FormatMockJsonAsString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => element.GetRawText(),
        _ => element.GetRawText()
    };

    private static AgentV2CommunicationSimulationOutcome FailOutcome(
        string alias, string nodeName, string opType, string mode, string direction,
        string profileId, string protocol, string target, string operation, string error, string? noteOverride) =>
        new(new(alias, nodeName, opType, mode, direction, profileId, protocol, target, operation,
                IsSuccess: false, ErrorMessage: error, Note: noteOverride), null);

    private sealed record PlcProtocolSpec(
        string ProtocolName,
        string[] ForbiddenParams,
        IByteTransform DefaultByteTransform,
        bool UsesS7StringHeader,
        bool AllowsSingleByteWriteOnNonBitAddress,
        Func<string, bool> IsBitAddress,
        Func<string, string, int, ushort> ResolveReadUnits);

    private readonly record struct ParsedPlcParams(string ProfileId, string Address, string Operation, int Length)
    {
        public bool IsRead => Operation == "Read";
    }

    private readonly record struct ParsedModbusParams(
        string ProfileId, string FunctionCode, int Address, int RequestedCount, int AuthCount, bool IsWrite, bool IsBitRead, object? WriteInput);

    private readonly record struct ParsedTcpParams(
        string ProfileId, string Operation, string SendData, string DataFormat, string Encoding, string ReceiveEndMode);
}
