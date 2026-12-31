using System.Globalization;
using System.Net;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Single authoritative validator for PLC, TCP, and Serial communication profiles
/// shared by Desktop endpoints and Station hardware settings.
/// </summary>
public static class CommunicationProfileValidator
{
    private static readonly HashSet<string> SupportedPlcProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        ExecutionPlcProtocols.SiemensS7,
        ExecutionPlcProtocols.MitsubishiMc,
        ExecutionPlcProtocols.OmronFins,
        ExecutionPlcProtocols.ModbusTcp
    };

    private static readonly HashSet<string> SupportedModbusFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ReadCoils",
        "ReadDiscreteInputs",
        "ReadHolding",
        "ReadInputRegisters",
        "WriteSingle",
        "WriteMultiple"
    };

    private static readonly HashSet<string> SupportedPlcDataTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bit",
        "Bool",
        "Byte",
        "Word",
        "Int16",
        "DWord",
        "Int32",
        "Float",
        "LWord",
        "Int64",
        "Double",
        "String"
    };

    private static readonly HashSet<string> SupportedByteOrders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Default",
        "ABCD",
        "BADC",
        "CDAB",
        "DCBA"
    };

    private static readonly HashSet<string> SupportedStopBits = new(StringComparer.OrdinalIgnoreCase)
    {
        "One",
        "OnePointFive",
        "Two"
    };

    private static readonly HashSet<string> SupportedParities = new(StringComparer.OrdinalIgnoreCase)
    {
        "None",
        "Odd",
        "Even"
    };

    public static List<AppConfigValidationError> ValidateAll(
        IReadOnlyList<PlcExecutionResourceProfile> plcProfiles,
        IReadOnlyList<TcpCommunicationProfile> tcpProfiles,
        IReadOnlyList<SerialExecutionResourceProfile> serialProfiles)
    {
        var errors = new List<AppConfigValidationError>();
        ValidatePlcProfiles(plcProfiles, errors);
        ValidateTcpProfiles(tcpProfiles, errors);
        ValidateSerialProfiles(serialProfiles, errors);
        return errors;
    }

    public static void ValidatePlcProfiles(
        IReadOnlyList<PlcExecutionResourceProfile> plcProfiles,
        ICollection<AppConfigValidationError> errors)
    {
        var plcIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < plcProfiles.Count; i++)
        {
            var profile = plcProfiles[i];
            var path = $"plcProfiles[{i}]";

            var id = (profile.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", "PLC ProfileId 不能为空。"));
            }
            else if (!plcIds.Add(id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", $"PLC ProfileId '{id}' 重复。"));
            }

            if (!ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(profile.Protocol, out var protocol) ||
                !SupportedPlcProtocols.Contains(protocol))
            {
                errors.Add(new AppConfigValidationError($"{path}.protocol", "协议必须为 MODBUS_TCP、S7、MC 或 FINS。"));
                continue;
            }

            var host = (profile.Host ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(host) ||
                (!IPAddress.TryParse(host, out _) &&
                 !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) &&
                 Uri.CheckHostName(host) != UriHostNameType.Dns))
            {
                errors.Add(new AppConfigValidationError($"{path}.host", "PLC 主机地址必须是有效 IP 或主机名。"));
            }

            if (profile.AllowSandboxLiveTest && !LoopbackHostGuard.IsLoopback(host))
            {
                errors.Add(new AppConfigValidationError(
                    $"{path}.allowSandboxLiveTest",
                    "仅本机回环地址 (127.0.0.1 / localhost / ::1) 允许开启 AI 沙盒虚拟联调。"));
            }

            if (profile.Port is < 1 or > 65535)
            {
                errors.Add(new AppConfigValidationError($"{path}.port", "PLC 端口必须在 1-65535 之间。"));
            }

            var byteOrder = PlcExecutionResourceProfile.NormalizeByteOrder(profile.ByteOrder);
            if (!SupportedByteOrders.Contains(byteOrder))
            {
                errors.Add(new AppConfigValidationError($"{path}.byteOrder", "字节序必须为 Default、ABCD、BADC、CDAB 或 DCBA。"));
            }

            if (profile.HeartbeatIntervalMs != 0 && profile.HeartbeatIntervalMs is < 1000 or > 600000)
            {
                errors.Add(new AppConfigValidationError($"{path}.heartbeatIntervalMs", "心跳间隔必须为 0（关闭）或 1000-600000 ms。"));
            }

            var mcAddressMode = McAddressMode.Default;
            if (protocol == ExecutionPlcProtocols.MitsubishiMc &&
                !McAddressParser.TryParseAddressMode(profile.McAddressMode, out mcAddressMode))
            {
                errors.Add(new AppConfigValidationError($"{path}.mcAddressMode", "MC 地址模式必须为 Default 或 IqF_Octal。"));
            }

            if (!string.IsNullOrWhiteSpace(profile.HeartbeatAddress))
            {
                if (protocol == ExecutionPlcProtocols.ModbusTcp)
                {
                    if (!int.TryParse(profile.HeartbeatAddress.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hbReg) ||
                        hbReg is < 0 or > ushort.MaxValue)
                    {
                        errors.Add(new AppConfigValidationError($"{path}.heartbeatAddress", "Modbus 心跳地址必须为 0-65535 的整数。"));
                    }
                    else if (profile.Bindings.Count > 0 &&
                             !profile.Bindings.Any(b =>
                                 b.CanRead &&
                                 int.TryParse((b.Address ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bReg) &&
                                 bReg == hbReg &&
                                 b.AllowedFunctionCodes.Any(fc =>
                                     ServerExecutionResourceProfileResolver.TryNormalizeModbusFunction(fc, out var normFc) &&
                                     !ServerExecutionResourceProfileResolver.IsModbusWrite(normFc))))
                    {
                        errors.Add(new AppConfigValidationError(
                            $"{path}.heartbeatAddress",
                            $"Modbus 心跳地址 '{hbReg}' 必须匹配一条已授权的只读/可读地址绑定。"));
                    }
                }
                else if (!IsValidPlcAddress(protocol, profile.HeartbeatAddress, mcAddressMode, out var hbError))
                {
                    errors.Add(new AppConfigValidationError($"{path}.heartbeatAddress", $"心跳地址无效：{hbError}"));
                }
            }

            if (protocol == ExecutionPlcProtocols.SiemensS7)
            {
                if (!ServerExecutionResourceProfileResolver.TryNormalizeS7CpuType(profile.CpuType, out _))
                {
                    errors.Add(new AppConfigValidationError($"{path}.cpuType", "不支持的 S7 CPU 类型。"));
                }

                if (profile.Rack is < 0 or > 15)
                {
                    errors.Add(new AppConfigValidationError($"{path}.rack", "S7 Rack 必须在 0-15 之间。"));
                }

                if (profile.Slot is < 0 or > 31)
                {
                    errors.Add(new AppConfigValidationError($"{path}.slot", "S7 Slot 必须在 0-31 之间。"));
                }
            }

            if (protocol == ExecutionPlcProtocols.ModbusTcp && profile.UnitId is < 0 or > 255)
            {
                errors.Add(new AppConfigValidationError($"{path}.unitId", "Modbus UnitId 必须在 0-255 之间。"));
            }

            if (profile.Enabled && profile.Bindings.Count == 0)
            {
                errors.Add(new AppConfigValidationError($"{path}.bindings", "已启用的 PLC Profile 至少需要一条地址白名单绑定。"));
            }

            var bindingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var modbusWriteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < profile.Bindings.Count; j++)
            {
                var binding = profile.Bindings[j];
                var bPath = $"{path}.bindings[{j}]";
                var addr = (binding.Address ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(addr))
                {
                    errors.Add(new AppConfigValidationError($"{bPath}.address", "绑定地址不能为空。"));
                    continue;
                }

                if (!binding.CanRead && !binding.CanWrite)
                {
                    errors.Add(new AppConfigValidationError($"{bPath}.canRead", "地址绑定至少需要勾选“可读”或“可写”之一。"));
                }

                var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(binding.DataType);
                if (!SupportedPlcDataTypes.Contains(normalizedType))
                {
                    errors.Add(new AppConfigValidationError($"{bPath}.dataType", $"不支持的数据类型 '{binding.DataType}'。"));
                }

                if (protocol == ExecutionPlcProtocols.ModbusTcp)
                {
                    var isValidReg = int.TryParse(addr, NumberStyles.None, CultureInfo.InvariantCulture, out var reg) &&
                                     reg is >= 0 and <= ushort.MaxValue;
                    if (!isValidReg)
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.address", "Modbus 寄存器地址必须为 0-65535 的整数。"));
                    }

                    var hasValidFunctions = binding.AllowedFunctionCodes.Count > 0 &&
                                            binding.AllowedFunctionCodes.All(fc => SupportedModbusFunctions.Contains(fc));
                    if (!hasValidFunctions)
                    {
                        errors.Add(new AppConfigValidationError(
                            $"{bPath}.allowedFunctionCodes",
                            "Modbus 绑定必须指定合法功能码（ReadCoils/ReadDiscreteInputs/ReadHolding/ReadInputRegisters/WriteSingle/WriteMultiple）。"));
                    }
                    else
                    {
                        if (isValidReg)
                        {
                            foreach (var space in ServerExecutionResourceProfileResolver.GetModbusBindingAddressSpaces(binding))
                            {
                                if (!bindingKeys.Add($"{space}:{reg}"))
                                {
                                    errors.Add(new AppConfigValidationError(
                                        $"{bPath}.address",
                                        $"Modbus {space} 地址 '{reg}' 重复。"));
                                    break;
                                }
                            }

                            foreach (var rawFc in binding.AllowedFunctionCodes)
                            {
                                if (ServerExecutionResourceProfileResolver.TryNormalizeModbusFunction(rawFc, out var normFc) &&
                                    ServerExecutionResourceProfileResolver.IsModbusWrite(normFc) &&
                                    !modbusWriteKeys.Add($"{normFc}:{reg}"))
                                {
                                    errors.Add(new AppConfigValidationError(
                                        $"{bPath}.allowedFunctionCodes",
                                        $"Modbus 地址 '{reg}' 上的写功能码 '{normFc}' 在多个绑定间存在歧义，请拆分地址或仅在一处授权该写功能码。"));
                                }
                            }
                        }

                        var hasReadFc = binding.AllowedFunctionCodes.Any(fc => !ServerExecutionResourceProfileResolver.IsModbusWrite(fc));
                        var hasWriteFc = binding.AllowedFunctionCodes.Any(ServerExecutionResourceProfileResolver.IsModbusWrite);
                        if (hasWriteFc && !binding.CanWrite)
                        {
                            errors.Add(new AppConfigValidationError($"{bPath}.canWrite", "已勾选写功能码，但未启用“可写”权限。"));
                        }

                        if (binding.CanWrite && !hasWriteFc)
                        {
                            errors.Add(new AppConfigValidationError($"{bPath}.allowedFunctionCodes", "已启用“可写”权限，但未勾选任何写功能码（WriteSingle/WriteMultiple）。"));
                        }

                        if (hasReadFc && !binding.CanRead)
                        {
                            errors.Add(new AppConfigValidationError($"{bPath}.canRead", "已勾选读功能码，但未启用“可读”权限。"));
                        }

                        if (binding.CanRead && !hasReadFc)
                        {
                            errors.Add(new AppConfigValidationError($"{bPath}.allowedFunctionCodes", "已启用“可读”权限，但未勾选任何读功能码（ReadCoils/ReadDiscreteInputs/ReadHolding/ReadInputRegisters）。"));
                        }

                        var hasBitOnlyFunction = binding.AllowedFunctionCodes.Any(fc =>
                            ServerExecutionResourceProfileResolver.TryNormalizeModbusFunction(fc, out var normFc) &&
                            normFc is "ReadCoils" or "ReadDiscreteInputs");
                        if (hasBitOnlyFunction && normalizedType is not ("Bool" or "Bit"))
                        {
                            errors.Add(new AppConfigValidationError(
                                $"{bPath}.dataType",
                                $"Modbus 位功能码（ReadCoils/ReadDiscreteInputs）仅支持 Bool/Bit 数据类型，当前为 '{binding.DataType}'。"));
                        }
                    }

                    if (binding.MaxElementCount is < 1 or > 65535)
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.maxElementCount", "Modbus 最大元素数必须在 1-65535 之间。"));
                    }
                }
                else
                {
                    if (!IsValidPlcAddress(protocol, addr, mcAddressMode, out var addrError))
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.address", $"PLC 地址 '{addr}' 格式无效：{addrError}"));
                    }
                    else if (!bindingKeys.Add(addr))
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.address", $"PLC 绑定地址 '{addr}' 重复。"));
                    }

                    if (binding.MaxElementCount is < 1 or > 999)
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.maxElementCount", "最大元素数必须在 1-999 之间。"));
                    }
                }
            }
        }
    }

    public static void ValidateTcpProfiles(
        IReadOnlyList<TcpCommunicationProfile> tcpProfiles,
        ICollection<AppConfigValidationError> errors)
    {
        var validation = TcpCommunicationConfigValidator.Validate(tcpProfiles);
        foreach (var issue in validation.Errors)
        {
            var path = issue.Index.HasValue
                ? $"tcpProfiles[{issue.Index.Value}].{issue.Field}"
                : $"tcpProfiles.{issue.ProfileId}.{issue.Field}";
            errors.Add(new AppConfigValidationError(path, issue.Message));
        }
    }

    public static void ValidateSerialProfiles(
        IReadOnlyList<SerialExecutionResourceProfile> serialProfiles,
        ICollection<AppConfigValidationError> errors)
    {
        var serialIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < serialProfiles.Count; i++)
        {
            var profile = serialProfiles[i];
            var path = $"serialProfiles[{i}]";

            var id = (profile.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", "串口 ProfileId 不能为空。"));
            }
            else if (!serialIds.Add(id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", $"串口 ProfileId '{id}' 重复。"));
            }

            if (string.IsNullOrWhiteSpace(profile.PortName))
            {
                errors.Add(new AppConfigValidationError($"{path}.portName", "串口号不能为空。"));
            }

            if (profile.BaudRate <= 0)
            {
                errors.Add(new AppConfigValidationError($"{path}.baudRate", "波特率必须大于 0。"));
            }

            if (profile.DataBits is < 5 or > 8)
            {
                errors.Add(new AppConfigValidationError($"{path}.dataBits", "数据位必须在 5-8 之间。"));
            }

            if (!SupportedStopBits.Contains((profile.StopBits ?? string.Empty).Trim()))
            {
                errors.Add(new AppConfigValidationError($"{path}.stopBits", "停止位必须为 One、OnePointFive 或 Two。"));
            }

            if (!SupportedParities.Contains((profile.Parity ?? string.Empty).Trim()))
            {
                errors.Add(new AppConfigValidationError($"{path}.parity", "校验位必须为 None、Odd 或 Even。"));
            }
        }
    }

    public static List<AppConfigValidationError> ValidatePlcDraftForConnectionTest(PlcExecutionResourceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var temp = new PlcExecutionResourceProfile
        {
            Id = string.IsNullOrWhiteSpace(profile.Id) ? "draft" : profile.Id,
            Name = profile.Name,
            Enabled = false, // 草稿试连允许尚未配置 Bindings 的新 Profile 先测连接
            Protocol = profile.Protocol,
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
            Bindings = profile.Bindings ?? new List<PlcExecutionResourceBinding>()
        };

        var errors = new List<AppConfigValidationError>();
        ValidatePlcProfiles([temp], errors);
        return errors;
    }

    private static readonly S7AddressParser S7Parser = new();
    private static readonly McAddressParser McParser = new();
    private static readonly FinsAddressParser FinsParser = new();

    private static bool IsValidPlcAddress(string protocol, string address, McAddressMode mcAddressMode, out string error)
    {
        var parsed = protocol switch
        {
            ExecutionPlcProtocols.SiemensS7 => S7Parser.Parse(address),
            ExecutionPlcProtocols.MitsubishiMc => McParser.Parse(address, mcAddressMode),
            ExecutionPlcProtocols.OmronFins => FinsParser.Parse(address),
            _ => ClearVision.PlcComm.Core.OperateResult<ClearVision.PlcComm.Core.PlcAddress>.Failure("未知协议")
        };
        error = parsed.Message;
        return parsed.IsSuccess;
    }
}
