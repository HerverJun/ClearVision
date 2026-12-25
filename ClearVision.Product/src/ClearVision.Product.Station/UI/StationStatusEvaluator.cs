using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station.UI;

internal readonly record struct DeviceStatusSnapshot(string StatusText, AntdUI.TState State, string DetailText);

/// <summary>
/// Evaluates live Camera, PLC, Package and Outcome display models for MainForm cards,
/// keeping MainForm concise and focused on coordination.
/// </summary>
internal static class StationStatusEvaluator
{
    public static DeviceStatusSnapshot EvaluateCameraStatus(RuntimePackage? package, ICameraManager cameraManager)
    {
        if (package?.Flow == null)
        {
            return new("未评估", AntdUI.TState.Default, "加载运行包后显示相机连接状态");
        }

        var imageOp = package.Flow.Operators.FirstOrDefault(op => op.Type == OperatorType.ImageAcquisition);
        if (imageOp == null)
        {
            return new("未使用", AntdUI.TState.Default, "当前流程未包含图像采集算子");
        }

        var sourceType = StationUiCapabilityResolver.GetImageAcquisitionSourceType(imageOp);
        if (sourceType.Equals("File", StringComparison.OrdinalIgnoreCase))
        {
            return new("文件模式", AntdUI.TState.Primary, "当前流程使用图片文件输入");
        }

        var bindings = cameraManager.GetBindings() ?? [];
        var bindingId = StationUiCapabilityResolver.GetParameterString(imageOp, "CameraId", string.Empty);
        var boundCamera = bindings.FirstOrDefault(binding =>
            string.Equals(binding.Id, bindingId, StringComparison.OrdinalIgnoreCase));
        var camera = !string.IsNullOrWhiteSpace(boundCamera?.SerialNumber)
            ? cameraManager.GetCamera(boundCamera.SerialNumber)
            : null;

        if (camera?.IsConnected == true)
        {
            return new("已连接", AntdUI.TState.Success, $"绑定：{boundCamera?.DisplayName ?? bindingId}");
        }

        if (string.IsNullOrWhiteSpace(bindingId))
        {
            return new("未配置", AntdUI.TState.Warn, "流程为相机模式，但尚未指定相机绑定");
        }

        return new("未连接", AntdUI.TState.Error, $"绑定：{boundCamera?.DisplayName ?? bindingId}");
    }

    public static DeviceStatusSnapshot EvaluatePlcStatus(
        RuntimePackage? package,
        IExecutionResourceProfileResolver? profileResolver,
        ICommunicationLifecycleCoordinator? lifecycleCoordinator)
    {
        if (package?.Flow == null)
        {
            return new("未评估", AntdUI.TState.Default, "加载运行包后显示 PLC 连接情况");
        }

        var plcOperators = StationUiCapabilityResolver.EnumerateEnabledPlcOperators(package.Flow);
        if (plcOperators.Count == 0)
        {
            return new("未使用", AntdUI.TState.Default, "当前流程未包含启用的 PLC 算子");
        }

        var snapshot = GetCombinedPlcConnectionStates(lifecycleCoordinator);
        var referencedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unresolvedCount = 0;

        foreach (var op in plcOperators)
        {
            var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);
            var key = TryBuildPlcConnectionKey(op, resolvedType, profileResolver);
            if (string.IsNullOrWhiteSpace(key))
            {
                unresolvedCount += 1;
            }
            else
            {
                referencedKeys.Add(key);
            }
        }

        if (referencedKeys.Count == 0)
        {
            return new("未配置", AntdUI.TState.Warn, $"含 {plcOperators.Count} 个 PLC 算子，Profile 未配置");
        }

        var onlineCount = 0;
        var offlineCount = 0;
        var pendingCount = 0;
        foreach (var key in referencedKeys)
        {
            if (!snapshot.TryGetValue(key, out var isConnected))
            {
                pendingCount += 1;
            }
            else if (isConnected)
            {
                onlineCount += 1;
            }
            else
            {
                offlineCount += 1;
            }
        }

        if (offlineCount > 0)
        {
            var detail = $"在线 {onlineCount} / 异常 {offlineCount}" +
                (pendingCount > 0 ? $" / 待连 {pendingCount}" : string.Empty);
            return new("异常", AntdUI.TState.Error, detail);
        }

        if (onlineCount == 0)
        {
            var detail = $"引用 {referencedKeys.Count} 个端点，待建立连接" +
                (unresolvedCount > 0 ? $"（{unresolvedCount} 个未绑定）" : string.Empty);
            return new("待连接", AntdUI.TState.Warn, detail);
        }

        if (pendingCount > 0 || unresolvedCount > 0)
        {
            var detail = $"在线 {onlineCount} / 待连 {pendingCount}" +
                (unresolvedCount > 0 ? $" / 未配置 {unresolvedCount}" : string.Empty);
            return new("部分就绪", AntdUI.TState.Processing, detail);
        }

        return new("已连接", AntdUI.TState.Success, $"在线 {onlineCount} / 总计 {referencedKeys.Count}");
    }

    public static (string Name, Color NameColor, string Detail) EvaluatePackageSummary(RuntimePackage? package)
    {
        if (package?.Flow == null)
        {
            return (
                "未加载运行包",
                StationTheme.TextSecondary,
                "加载本地包或从 Studio 下发后自动启用匹配功能。");
        }

        var flow = package.Flow;
        var flowName = string.IsNullOrWhiteSpace(flow.Name) ? "未命名流程" : flow.Name.Trim();
        var flowHash = package.Manifest.FlowHash ?? string.Empty;
        var shortFlowHash = flowHash[..Math.Min(10, flowHash.Length)];
        var detail = $"流程：{flowName} · 算子 {flow.Operators.Count} / 连线 {flow.Connections.Count}" +
            $"{Environment.NewLine}Hash：{shortFlowHash}";

        return (package.Manifest.PackageName, StationTheme.TextPrimary, detail);
    }

    public static string FormatCanonicalOutcome(RuntimeNormalizedResult result)
    {
        var outcome = new InspectionOutcome(
            result.ExecutionOutcome,
            result.DecisionOutcome,
            result.DecisionSource,
            result.ReasonCode,
            result.DiagnosticMessage,
            result.HasJudgmentSignal);
        return InspectionOutcomeClassifier.Classify(outcome) switch
        {
            CanonicalInspectionOutcomeKind.Ok => "OK",
            CanonicalInspectionOutcomeKind.Ng => "NG",
            CanonicalInspectionOutcomeKind.Undetermined => "未判定",
            CanonicalInspectionOutcomeKind.NotApplicable => "不适用",
            CanonicalInspectionOutcomeKind.Invalid => "判定无效",
            CanonicalInspectionOutcomeKind.Failed => "执行失败",
            CanonicalInspectionOutcomeKind.Cancelled => "已取消",
            CanonicalInspectionOutcomeKind.TimedOut => "执行超时",
            CanonicalInspectionOutcomeKind.Skipped => "未检测",
            _ => "判定无效"
        };
    }

    public static Color ResolveVerdictColor(string verdictText)
    {
        return verdictText switch
        {
            "OK" => StationTheme.Ok,
            "NG" or "执行失败" or "执行超时" or "故障" => StationTheme.Ng,
            "判定无效" or "未判定" or "停止中" => StationTheme.Warn,
            "运行中" or "就绪" => StationTheme.Info,
            _ => StationTheme.TextSecondary
        };
    }

    private static Dictionary<string, bool> GetCombinedPlcConnectionStates(ICommunicationLifecycleCoordinator? lifecycleCoordinator)
    {
        var states = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (lifecycleCoordinator != null)
        {
            foreach (var pair in lifecycleCoordinator.GetPlcConnectionStateSnapshot())
            {
                states[pair.Key] = pair.Value;
            }

            return states;
        }

        foreach (var pair in PlcCommunicationOperatorBase.GetConnectionStateSnapshot())
        {
            states[pair.Key] = pair.Value;
        }

        foreach (var pair in ModbusCommunicationOperator.GetConnectionStateSnapshot())
        {
            var key = pair.Key.StartsWith("MODBUS:", StringComparison.OrdinalIgnoreCase)
                ? pair.Key
                : $"MODBUS:{pair.Key}";
            states[key] = pair.Value;
        }

        return states;
    }

    private static string? TryBuildPlcConnectionKey(
        OperatorDto plcOperator,
        OperatorType type,
        IExecutionResourceProfileResolver? profileResolver)
    {
        if (profileResolver == null)
        {
            return null;
        }

        var profileId = StationUiCapabilityResolver.GetParameterString(plcOperator, "ProfileId", string.Empty);
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return null;
        }

        var resolution = profileResolver.ResolvePlcEndpoint(profileId);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return null;
        }

        var endpoint = resolution.Resource;
        if (string.IsNullOrWhiteSpace(endpoint.Host) || endpoint.Port is < 1 or > 65535)
        {
            return null;
        }

        var expectedProtocol = type switch
        {
            OperatorType.SiemensS7Communication => ExecutionPlcProtocols.SiemensS7,
            OperatorType.MitsubishiMcCommunication => ExecutionPlcProtocols.MitsubishiMc,
            OperatorType.OmronFinsCommunication => ExecutionPlcProtocols.OmronFins,
            OperatorType.ModbusCommunication => ExecutionPlcProtocols.ModbusTcp,
            _ => null
        };
        if (expectedProtocol == null ||
            !string.Equals(endpoint.Protocol, expectedProtocol, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return expectedProtocol switch
        {
            ExecutionPlcProtocols.SiemensS7 =>
                $"S7:{endpoint.Host}:{endpoint.Port}:{NormalizeS7CpuType(endpoint.CpuType)}:{endpoint.Rack}:{endpoint.Slot}",
            ExecutionPlcProtocols.MitsubishiMc => $"MC:{endpoint.Host}:{endpoint.Port}",
            ExecutionPlcProtocols.OmronFins => $"FINS:{endpoint.Host}:{endpoint.Port}",
            ExecutionPlcProtocols.ModbusTcp => $"MODBUS:{endpoint.Host}:{endpoint.Port}",
            _ => null
        };
    }

    private static string NormalizeS7CpuType(string? value)
    {
        var normalized = StationUiCapabilityResolver.NormalizeOptionValue(value, "S71200")
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
        return normalized switch
        {
            "S7200" => "S7200",
            "S7200SMART" => "S7200Smart",
            "S7300" => "S7300",
            "S7400" => "S7400",
            "S71500" => "S71500",
            _ => "S71200"
        };
    }
}
