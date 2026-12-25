using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 为 Agent V2 提供只读、脱敏的全局已配置设备目录（相机 / PLC / TCP）及相机绑定校验。
/// 严禁向 LLM 上下文暴露物理序列号、生产内网 IP/端口或本地敏感设备路径。
/// </summary>
public sealed class AgentV2DeviceCatalogProvider
{
    private readonly ICommunicationProfileService? _communicationProfileService;
    private readonly ICameraManager? _cameraManager;

    public AgentV2DeviceCatalogProvider(
        ICommunicationProfileService? communicationProfileService = null,
        ICameraManager? cameraManager = null)
    {
        _communicationProfileService = communicationProfileService;
        _cameraManager = cameraManager;
    }

    public async Task<AgentV2DeviceCatalogSnapshot> GetConfiguredDevicesAsync(
        string? deviceType = "all",
        CancellationToken cancellationToken = default)
    {
        var normalizedType = string.IsNullOrWhiteSpace(deviceType)
            ? "all"
            : deviceType.Trim().ToLowerInvariant();

        if (normalizedType is not ("all" or "camera" or "plc" or "tcp"))
        {
            return new AgentV2DeviceCatalogSnapshot(
                Success: false,
                DeviceType: normalizedType,
                Cameras: Array.Empty<AgentV2CameraSummary>(),
                PlcProfiles: Array.Empty<AgentV2PlcProfileSummary>(),
                TcpProfiles: Array.Empty<AgentV2TcpProfileSummary>(),
                Message: $"不支持的设备类型 '{deviceType?.Trim()}'，仅支持 all、camera、plc、tcp。");
        }

        var includeCameras = normalizedType is "all" or "camera";
        var includePlc = normalizedType is "all" or "plc";
        var includeTcp = normalizedType is "all" or "tcp";

        var cameras = includeCameras && _cameraManager != null
            ? BuildCameraSummaries(_cameraManager.GetBindings())
            : Array.Empty<AgentV2CameraSummary>();

        IReadOnlyList<AgentV2PlcProfileSummary> plcProfiles = Array.Empty<AgentV2PlcProfileSummary>();
        IReadOnlyList<AgentV2TcpProfileSummary> tcpProfiles = Array.Empty<AgentV2TcpProfileSummary>();
        string? message = null;

        if ((includePlc || includeTcp) && _communicationProfileService != null)
        {
            var snapshot = await _communicationProfileService.GetProfilesAsync(cancellationToken);
            if (!snapshot.IsHealthy)
            {
                var errorDetail = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                    ? "通讯配置当前不可用。"
                    : snapshot.ErrorMessage;
                if (normalizedType is "plc" or "tcp")
                {
                    return new AgentV2DeviceCatalogSnapshot(
                        Success: false,
                        DeviceType: normalizedType,
                        Cameras: Array.Empty<AgentV2CameraSummary>(),
                        PlcProfiles: Array.Empty<AgentV2PlcProfileSummary>(),
                        TcpProfiles: Array.Empty<AgentV2TcpProfileSummary>(),
                        Message: errorDetail);
                }

                message = $"通讯配置读取异常：{errorDetail}";
            }
            else
            {
                if (includePlc)
                {
                    plcProfiles = BuildPlcSummaries(snapshot.PlcProfiles);
                }

                if (includeTcp)
                {
                    tcpProfiles = BuildTcpSummaries(snapshot.TcpProfiles);
                }
            }
        }

        if (message == null && cameras.Count == 0 && plcProfiles.Count == 0 && tcpProfiles.Count == 0)
        {
            message = "当前未查询到已启用的设备配置，请先前往「全局设置」添加并启用后再编排。";
        }

        return new AgentV2DeviceCatalogSnapshot(
            Success: true,
            DeviceType: normalizedType,
            Cameras: cameras,
            PlcProfiles: plcProfiles,
            TcpProfiles: tcpProfiles,
            Message: message);
    }

    /// <summary>
    /// 供流程建图期校验相机节点绑定的 CameraId 是否有效且已启用。
    /// 若未注入 ICameraManager（如纯离线视觉单测），默认放行。
    /// </summary>
    public (bool Valid, string? Error) ValidateCameraBinding(string? cameraId)
    {
        if (_cameraManager == null)
        {
            return (true, null);
        }

        var bindings = _cameraManager.GetBindings() ?? new List<CameraBindingConfig>();
        var enabledIds = bindings
            .Where(b => b != null && b.IsEnabled && !string.IsNullOrWhiteSpace(b.Id))
            .Select(b => b.Id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        string FormatAvailableHint() => enabledIds.Count > 0
            ? $"当前可用已启用相机 ID: [{string.Join(", ", enabledIds)}]。"
            : "当前没有已启用的相机绑定，请先前往「全局设置 -> 相机配置」添加并启用相机。";

        if (string.IsNullOrWhiteSpace(cameraId))
        {
            return (false, $"相机绑定 CameraId 不能为空。{FormatAvailableHint()}");
        }

        var trimmedId = cameraId.Trim();
        var matched = bindings.FirstOrDefault(b =>
            b != null &&
            !string.IsNullOrWhiteSpace(b.Id) &&
            string.Equals(b.Id.Trim(), trimmedId, StringComparison.OrdinalIgnoreCase));

        if (matched == null)
        {
            return (false, $"未找到已配置的相机绑定 '{trimmedId}'。{FormatAvailableHint()}");
        }

        if (!matched.IsEnabled)
        {
            return (false, $"相机绑定 '{matched.Id.Trim()}' 已禁用，无法在流程中使用。{FormatAvailableHint()}");
        }

        return (true, null);
    }

    public static string ResolveRecommendedPlcOperatorType(string? protocol)
    {
        if (!ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(protocol, out var normalized))
        {
            return string.Empty;
        }

        return normalized switch
        {
            ExecutionPlcProtocols.SiemensS7 => nameof(OperatorType.SiemensS7Communication),
            ExecutionPlcProtocols.MitsubishiMc => nameof(OperatorType.MitsubishiMcCommunication),
            ExecutionPlcProtocols.OmronFins => nameof(OperatorType.OmronFinsCommunication),
            ExecutionPlcProtocols.ModbusTcp => nameof(OperatorType.ModbusCommunication),
            _ => string.Empty
        };
    }

    private static IReadOnlyList<AgentV2CameraSummary> BuildCameraSummaries(IEnumerable<CameraBindingConfig>? bindings)
    {
        if (bindings == null)
        {
            return Array.Empty<AgentV2CameraSummary>();
        }

        var result = new List<AgentV2CameraSummary>();
        foreach (var binding in bindings)
        {
            if (binding == null || !binding.IsEnabled)
            {
                continue;
            }

            var cameraId = (binding.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(cameraId))
            {
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(binding.DisplayName)
                ? cameraId
                : binding.DisplayName.Trim();
            var description = binding.Description?.Trim() ?? string.Empty;
            var triggerMode = CameraTriggerModeExtensions.ToConfigValue(
                CameraTriggerModeExtensions.Normalize(binding.TriggerMode));
            var pixelFormat = CameraPixelFormatExtensions.ToConfigValue(
                CameraPixelFormatExtensions.Normalize(binding.PixelFormat));
            var isConfigured = !string.IsNullOrWhiteSpace(binding.SerialNumber);

            result.Add(new AgentV2CameraSummary(
                CameraId: cameraId,
                DisplayName: displayName,
                Description: description,
                TriggerMode: triggerMode,
                PixelFormat: pixelFormat,
                IsConfigured: isConfigured));
        }

        return result;
    }

    private static IReadOnlyList<AgentV2PlcProfileSummary> BuildPlcSummaries(IEnumerable<PlcExecutionResourceProfile>? profiles)
    {
        if (profiles == null)
        {
            return Array.Empty<AgentV2PlcProfileSummary>();
        }

        var result = new List<AgentV2PlcProfileSummary>();
        foreach (var profile in profiles)
        {
            if (profile == null || !profile.Enabled)
            {
                continue;
            }

            var profileId = (profile.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId))
            {
                continue;
            }

            var protocol = ServerExecutionResourceProfileResolver.TryNormalizePlcProtocol(profile.Protocol, out var normalizedProtocol)
                ? normalizedProtocol
                : (profile.Protocol ?? string.Empty).Trim().ToUpperInvariant();
            var isLoopbackVirtual = LoopbackHostGuard.IsLoopback(profile.Host);
            var allowSandboxLiveTest = profile.AllowSandboxLiveTest && isLoopbackVirtual;

            var bindings = (profile.Bindings ?? new List<PlcExecutionResourceBinding>())
                .Where(b => b != null && !string.IsNullOrWhiteSpace(b.Address))
                .Select(b => new AgentV2PlcBindingSummary(
                    Address: b.Address.Trim(),
                    Name: b.Name?.Trim() ?? string.Empty,
                    Description: b.Description?.Trim() ?? string.Empty,
                    DataType: PlcExecutionResourceBinding.NormalizeDataType(b.DataType),
                    CanRead: b.CanRead,
                    CanWrite: b.CanWrite,
                    MaxElementCount: b.MaxElementCount > 0 ? b.MaxElementCount : 1,
                    AllowedFunctionCodes: (b.AllowedFunctionCodes ?? new List<string>())
                        .Where(fc => !string.IsNullOrWhiteSpace(fc))
                        .Select(fc => fc.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray()))
                .ToArray();

            result.Add(new AgentV2PlcProfileSummary(
                ProfileId: profileId,
                Name: string.IsNullOrWhiteSpace(profile.Name) ? profileId : profile.Name.Trim(),
                Description: profile.Description?.Trim() ?? string.Empty,
                Protocol: protocol,
                ByteOrder: PlcExecutionResourceProfile.NormalizeByteOrder(profile.ByteOrder),
                RecommendedOperatorType: ResolveRecommendedPlcOperatorType(protocol),
                IsLoopbackVirtual: isLoopbackVirtual,
                AllowSandboxLiveTest: allowSandboxLiveTest,
                Bindings: bindings));
        }

        return result;
    }

    private static IReadOnlyList<AgentV2TcpProfileSummary> BuildTcpSummaries(IEnumerable<TcpCommunicationProfile>? profiles)
    {
        if (profiles == null)
        {
            return Array.Empty<AgentV2TcpProfileSummary>();
        }

        var result = new List<AgentV2TcpProfileSummary>();
        foreach (var profile in profiles)
        {
            if (profile == null || !profile.Enabled)
            {
                continue;
            }

            var profileId = (profile.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId))
            {
                continue;
            }

            var mode = TcpCommunicationProfile.NormalizeMode(profile.Mode);
            var encoding = TcpCommunicationProfile.NormalizeEncoding(profile.Encoding);
            var frameMode = TcpCommunicationProfile.NormalizeFrameMode(profile.FrameMode);
            var delimiter = string.Equals(frameMode, TcpCommunicationProfile.FrameModeDelimiter, StringComparison.Ordinal)
                ? (profile.Delimiter ?? string.Empty)
                : null;

            var normalizedOps = (profile.AllowedOperations ?? new List<string>())
                .Where(op => !string.IsNullOrWhiteSpace(op))
                .Select(op => TcpCommunicationProfile.TryNormalizeOperation(op, out var norm) ? norm : op.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var allowedOperations = normalizedOps.Length > 0
                ? normalizedOps
                : TcpCommunicationProfile.ValidOperations.ToArray();

            var isLoopbackVirtual = LoopbackHostGuard.IsLoopback(profile.GetEffectiveHost());
            var allowSandboxLiveTest = profile.AllowSandboxLiveTest && isLoopbackVirtual;

            result.Add(new AgentV2TcpProfileSummary(
                ProfileId: profileId,
                Name: string.IsNullOrWhiteSpace(profile.Name) ? profileId : profile.Name.Trim(),
                Description: profile.Description?.Trim() ?? string.Empty,
                Mode: mode,
                Encoding: encoding,
                FrameMode: frameMode,
                Delimiter: delimiter,
                StripDelimiter: profile.StripDelimiter,
                AllowedOperations: allowedOperations,
                SampleResponse: profile.SampleResponse?.Trim() ?? string.Empty,
                IsLoopbackVirtual: isLoopbackVirtual,
                AllowSandboxLiveTest: allowSandboxLiveTest));
        }

        return result;
    }
}

public sealed record AgentV2DeviceCatalogSnapshot(
    bool Success,
    string DeviceType,
    IReadOnlyList<AgentV2CameraSummary> Cameras,
    IReadOnlyList<AgentV2PlcProfileSummary> PlcProfiles,
    IReadOnlyList<AgentV2TcpProfileSummary> TcpProfiles,
    string? Message = null);

public sealed record AgentV2CameraSummary(
    string CameraId,
    string DisplayName,
    string Description,
    string TriggerMode,
    string PixelFormat,
    bool IsConfigured);

public sealed record AgentV2PlcBindingSummary(
    string Address,
    string Name,
    string Description,
    string DataType,
    bool CanRead,
    bool CanWrite,
    int MaxElementCount,
    IReadOnlyList<string> AllowedFunctionCodes);

public sealed record AgentV2PlcProfileSummary(
    string ProfileId,
    string Name,
    string Description,
    string Protocol,
    string ByteOrder,
    string RecommendedOperatorType,
    bool IsLoopbackVirtual,
    bool AllowSandboxLiveTest,
    IReadOnlyList<AgentV2PlcBindingSummary> Bindings);

public sealed record AgentV2TcpProfileSummary(
    string ProfileId,
    string Name,
    string Description,
    string Mode,
    string Encoding,
    string FrameMode,
    string? Delimiter,
    bool StripDelimiter,
    IReadOnlyList<string> AllowedOperations,
    string SampleResponse,
    bool IsLoopbackVirtual,
    bool AllowSandboxLiveTest);
