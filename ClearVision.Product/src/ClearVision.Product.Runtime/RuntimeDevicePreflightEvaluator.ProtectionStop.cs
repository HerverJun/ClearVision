using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Runtime;

public static partial class RuntimeDevicePreflightEvaluator
{
    public static bool HasConfiguredProtectionStopPlc(RuntimeProfile? runtimeProfile, AppConfig? localConfig)
    {
        var (profileId, address) = ResolveEffectiveProtectionStopPlc(runtimeProfile, localConfig);
        return !string.IsNullOrWhiteSpace(profileId) || !string.IsNullOrWhiteSpace(address);
    }

    public static RuntimeDevicePreflightResult EvaluateProtectionStopPlc(
        RuntimeProfile? runtimeProfile,
        AppConfig localConfig)
    {
        ArgumentNullException.ThrowIfNull(localConfig);
        var issues = new List<RuntimeDevicePreflightIssue>();
        EvaluateProtectionStopPlcCore(runtimeProfile, localConfig, issues);
        return issues.Count == 0
            ? RuntimeDevicePreflightResult.Ready
            : new RuntimeDevicePreflightResult(false, issues);
    }

    private static (string? ProfileId, string? Address) ResolveEffectiveProtectionStopPlc(
        RuntimeProfile? runtimeProfile,
        AppConfig? localConfig)
    {
        var profileId = FirstNonEmptyValue(
            runtimeProfile?.ProtectionStopPlcProfileId,
            localConfig?.Runtime?.ProtectionStopPlcProfileId);
        var address = FirstNonEmptyValue(
            runtimeProfile?.ProtectionStopPlcAddress,
            localConfig?.Runtime?.ProtectionStopPlcAddress);
        return (profileId, address);
    }

    private static void EvaluateProtectionStopPlcCore(
        RuntimeProfile? runtimeProfile,
        AppConfig localConfig,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var (profileId, address) = ResolveEffectiveProtectionStopPlc(runtimeProfile, localConfig);
        if (string.IsNullOrWhiteSpace(profileId) && string.IsNullOrWhiteSpace(address))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(address))
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "ProtectionStopPLC",
                profileId ?? address ?? "(incomplete)",
                "PROTECTION_STOP_PLC_CONFIG_INCOMPLETE",
                "保护停机 PLC 输出配置不完整：必须同时指定 PLC 设备连接与报警写入地址。"));
            return;
        }

        var configuredProfiles = (localConfig.ExecutionResources?.PlcProfiles ?? [])
            .OfType<PlcExecutionResourceProfile>()
            .ToList();
        var matches = configuredProfiles
            .Where(profile => string.Equals((profile.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();

        if (matches.Length == 0)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "ProtectionStopPLC",
                profileId,
                "PROTECTION_STOP_PLC_PROFILE_NOT_FOUND",
                $"保护停机 PLC 输出引用的本地 PLC Profile '{profileId}' 不存在。"));
            return;
        }

        if (matches.Length > 1)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "ProtectionStopPLC",
                profileId,
                "PROTECTION_STOP_PLC_PROFILE_AMBIGUOUS",
                $"保护停机 PLC 输出引用的本地 PLC Profile '{profileId}' 存在重复配置。"));
            return;
        }

        var profile = matches[0];
        if (!profile.Enabled)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "ProtectionStopPLC",
                profileId,
                "PROTECTION_STOP_PLC_PROFILE_DISABLED",
                $"保护停机 PLC 输出引用的 PLC Profile '{profileId}' 已被禁用。"));
            return;
        }

        if (!TryNormalizePlcProtocol(profile.Protocol, out var protocol) ||
            protocol is not (ExecutionPlcProtocols.SiemensS7 or ExecutionPlcProtocols.MitsubishiMc or ExecutionPlcProtocols.OmronFins or ExecutionPlcProtocols.ModbusTcp))
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "ProtectionStopPLC",
                profileId,
                "PROTECTION_STOP_PLC_PROTOCOL_UNSUPPORTED",
                $"保护停机 PLC 输出不支持协议 '{profile.Protocol}'（仅支持 S7 / MC / FINS / ModbusTCP）。"));
            return;
        }

        var configuredBindings = (profile.Bindings ?? [])
            .OfType<PlcExecutionResourceBinding>()
            .ToList();
        var bindingIssues = new List<RuntimeDevicePreflightIssue>();

        if (string.Equals(protocol, ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase))
        {
            if (!ushort.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "ProtectionStopPLC",
                    $"{profileId}:{address}",
                    "PROTECTION_STOP_PLC_ADDRESS_INVALID",
                    $"保护停机 Modbus 输出地址 '{address}' 无效，必须为 0-65535 的 0 基寄存器偏移整数。"));
                return;
            }

            var matchingBindings = configuredBindings
                .Where(b => BindingAddressMatches(b.Address, address, protocol))
                .Take(2)
                .ToArray();
            var chosenFc = ResolveExpectedProtectionModbusFunctionCode(matchingBindings);
            EvaluatePlcBinding(
                profileId,
                protocol,
                new RuntimeRequiredPlcBinding
                {
                    Address = address,
                    Operation = chosenFc,
                    FunctionCode = chosenFc,
                    NeedRead = false,
                    NeedWrite = true,
                    MaxWriteElementCount = 1
                },
                configuredBindings,
                bindingIssues);
        }
        else
        {
            EvaluatePlcBinding(
                profileId,
                protocol,
                new RuntimeRequiredPlcBinding
                {
                    Address = address,
                    Operation = "Write",
                    FunctionCode = "Write",
                    NeedRead = false,
                    NeedWrite = true,
                    MaxWriteElementCount = 1
                },
                configuredBindings,
                bindingIssues);
        }

        foreach (var issue in bindingIssues)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "ProtectionStopPLC",
                issue.ResourceId,
                $"PROTECTION_STOP_{issue.Code}",
                $"保护停机 PLC 输出不可写：{issue.Message}"));
        }
    }

    private static string ResolveExpectedProtectionModbusFunctionCode(PlcExecutionResourceBinding[] matches)
    {
        if (matches.Length != 1)
        {
            return "WriteSingle";
        }

        var binding = matches[0];
        var allowed = binding.AllowedFunctionCodes ?? [];
        var allowsSingle = allowed.Any(code =>
            TryNormalizeModbusFunction(code, out var norm) &&
            string.Equals(norm, "WriteSingle", StringComparison.OrdinalIgnoreCase));
        var allowsMulti = allowed.Any(code =>
            TryNormalizeModbusFunction(code, out var norm) &&
            string.Equals(norm, "WriteMultiple", StringComparison.OrdinalIgnoreCase));
        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(binding.DataType);
        var isSingleWord = normalizedType is not ("DWord" or "Int32" or "Float" or "LWord" or "Int64" or "Double" or "String");

        if (allowsSingle && isSingleWord)
        {
            return "WriteSingle";
        }

        if (allowsMulti)
        {
            return "WriteMultiple";
        }

        return "WriteSingle";
    }

    private static string? FirstNonEmptyValue(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim()
        : !string.IsNullOrWhiteSpace(second) ? second.Trim()
        : null;
}
