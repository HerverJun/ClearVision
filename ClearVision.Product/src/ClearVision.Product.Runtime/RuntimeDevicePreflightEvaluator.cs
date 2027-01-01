using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Runtime;

/// <summary>
/// Pure-managed extractor and evaluator for logical camera, PLC and TCP profile
/// requirements declared in a RuntimePackage against local Station AppConfig.
/// </summary>
public static partial class RuntimeDevicePreflightEvaluator
{
    private const int MaxSubGraphDepth = NestedExecutionFlowCatalog.MaximumNestingDepth;

    private static readonly JsonSerializerOptions FallbackSubGraphJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    // 与 S7AddressParser / FinsAddressParser / McAddressParser 100% 同构的地址宽度与位地址规则（无 PlcComm 依赖）
    private static readonly Regex S7DbAddressRegex = new(
        @"^DB\d+\.(?<type>DB[XBWDR])\d+(?:\.\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex S7DbByteAddressRegex = new(
        @"^DB\d+\.\d+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex S7SimpleAddressRegex = new(
        @"^(?<prefix>[MIQEATC])\d+(?<bit>\.\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex S7TypedSimpleAddressRegex = new(
        @"^[MIQEA](?<type>[BWD])\d+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FinsAddressRegex = new(
        @"^(?:(?:EM|E)[0-9A-F]+(?:\s+|\.)\d+|(?:CIO|WR|HR|AR|DM|D|TIM|CNT)\s*\d+)(?<bit>\.\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly (string Prefix, int NumberBase, bool IsBit)[] McDevicePrefixes =
    [
        ("ZR", 10, false), ("SD", 10, false), ("SW", 16, false), ("TN", 10, false), ("CN", 10, false),
        ("SM", 10, true), ("SB", 16, true), ("TS", 10, true), ("TC", 10, true), ("CS", 10, true),
        ("CC", 10, true), ("DX", 16, true), ("DY", 16, true),
        ("D", 10, false), ("W", 16, false), ("R", 10, false), ("Z", 10, false),
        ("M", 10, true), ("L", 10, true), ("B", 16, true), ("X", 16, true), ("Y", 16, true),
        ("F", 10, true), ("V", 10, true), ("S", 10, true)
    ];

    /// <summary>
    /// Extracts logical device and communication requirements from all enabled operators
    /// in the flow, including nested ForEach subgraphs. Contains no secrets or physical endpoints.
    /// </summary>
    public static RuntimeStationProfileRequirements ExtractRequirements(
        OperatorFlowDto flow,
        string? packageId = null,
        string? flowHash = null)
    {
        ArgumentNullException.ThrowIfNull(flow);

        var requirements = new RuntimeStationProfileRequirements
        {
            SchemaVersion = 1,
            PackageId = (packageId ?? string.Empty).Trim(),
            FlowHash = (flowHash ?? string.Empty).Trim()
        };

        var enabledOperators = EnumerateEnabledOperators(flow);
        var cameraMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var plcMap = new Dictionary<(string ProfileId, string Protocol), Dictionary<(string Address, string FunctionCode), RuntimeRequiredPlcBinding>>(
            new ProfileProtocolKeyComparer());
        var tcpMap = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var serialMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var op in enabledOperators)
        {
            var type = OperatorTypeAliasResolver.Resolve(op.Type);
            switch (type)
            {
                case OperatorType.ImageAcquisition:
                    CollectCameraRequirement(op, cameraMap);
                    break;
                case OperatorType.SiemensS7Communication:
                    CollectStandardPlcRequirement(op, ExecutionPlcProtocols.SiemensS7, plcMap);
                    break;
                case OperatorType.MitsubishiMcCommunication:
                    CollectStandardPlcRequirement(op, ExecutionPlcProtocols.MitsubishiMc, plcMap);
                    break;
                case OperatorType.OmronFinsCommunication:
                    CollectStandardPlcRequirement(op, ExecutionPlcProtocols.OmronFins, plcMap);
                    break;
                case OperatorType.ModbusCommunication:
                    CollectModbusRequirement(op, plcMap);
                    break;
                case OperatorType.TcpCommunication:
                    CollectTcpRequirement(op, tcpMap);
                    break;
                case OperatorType.SerialCommunication:
                    CollectSerialRequirement(op, serialMap);
                    break;
            }
        }

        requirements.RequiredCameras = cameraMap
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new RuntimeRequiredCamera
            {
                CameraId = pair.Key,
                NodeNames = pair.Value
                    .Distinct(StringComparer.Ordinal)
                    .ToList()
            })
            .ToList();

        requirements.RequiredPlcProfiles = plcMap
            .OrderBy(pair => pair.Key.ProfileId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Key.Protocol, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new RuntimeRequiredPlcProfile
            {
                ProfileId = pair.Key.ProfileId,
                Protocol = pair.Key.Protocol,
                RequiredBindings = pair.Value.Values
                    .OrderBy(binding => binding.Address, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(binding => binding.FunctionCode, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            })
            .ToList();

        requirements.RequiredTcpProfiles = tcpMap
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new RuntimeRequiredTcpProfile
            {
                ProfileId = pair.Key,
                RequiredOperations = pair.Value
                    .OrderBy(opName => opName, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            })
            .ToList();

        requirements.RequiredSerialProfiles = serialMap
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new RuntimeRequiredSerialProfile
            {
                ProfileId = pair.Key,
                NodeNames = pair.Value
                    .Distinct(StringComparer.Ordinal)
                    .ToList()
            })
            .ToList();

        return requirements;
    }

    /// <summary>
    /// Returns effective device requirements for a loaded RuntimePackage. When an active
    /// RuntimeSiteProfile (or package DefaultSiteProfile) carries parameter overrides,
    /// extracts requirements from the override-applied flow so runtime parameter edits
    /// (such as PLC read length) are reflected accurately in preflight.
    /// </summary>
    public static RuntimeStationProfileRequirements GetOrExtractRequirements(
        RuntimePackage package,
        RuntimeSiteProfile? activeSiteProfile = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        var effectiveProfile = activeSiteProfile ?? package.DefaultSiteProfile;
        if (effectiveProfile?.Overrides is { Count: > 0 })
        {
            try
            {
                var applied = RuntimeParameterOverrideApplier.CloneAndApply(package, effectiveProfile);
                return ExtractRequirements(applied.Flow, package.Manifest?.PackageId, package.Manifest?.FlowHash);
            }
            catch (RuntimePackageException)
            {
                // 若覆盖配置异常，回退至基础流程/持久化需求，避免预检刷新抛异常
            }
        }

        if (package.DeviceRequirements != null)
        {
            return package.DeviceRequirements;
        }

        var sourceFlow = package.PackageFlow ?? package.Flow;
        return ExtractRequirements(sourceFlow, package.Manifest?.PackageId, package.Manifest?.FlowHash);
    }

    /// <summary>
    /// Evaluates a loaded RuntimePackage against local AppConfig, applying active
    /// RuntimeSiteProfile overrides when present and falling back to live extraction
    /// for legacy packages without persisted requirements.
    /// </summary>
    public static RuntimeDevicePreflightResult Evaluate(
        RuntimePackage package,
        AppConfig localConfig,
        RuntimeSiteProfile? activeSiteProfile = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(localConfig);
        var baseResult = Evaluate(GetOrExtractRequirements(package, activeSiteProfile), localConfig);
        var protectionIssues = new List<RuntimeDevicePreflightIssue>();
        EvaluateProtectionStopPlcCore(package.RuntimeProfile, localConfig, protectionIssues);
        if (protectionIssues.Count == 0)
        {
            return baseResult;
        }

        var merged = new List<RuntimeDevicePreflightIssue>(baseResult.Issues.Count + protectionIssues.Count);
        merged.AddRange(baseResult.Issues);
        merged.AddRange(protectionIssues);
        return new RuntimeDevicePreflightResult(false, merged);
    }

    /// <summary>
    /// Evaluates logical device and point requirements against local Station AppConfig.
    /// Does not mutate localConfig.
    /// </summary>
    public static RuntimeDevicePreflightResult Evaluate(
        RuntimeStationProfileRequirements requirements,
        AppConfig localConfig)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(localConfig);

        var issues = new List<RuntimeDevicePreflightIssue>();
        EvaluateCamerasCore(requirements.RequiredCameras, localConfig.Cameras, issues);
        EvaluatePlcCore(requirements.RequiredPlcProfiles, localConfig.ExecutionResources?.PlcProfiles, issues);
        EvaluateTcpCore(requirements.RequiredTcpProfiles, localConfig.ExecutionResources?.TcpProfiles, issues);
        EvaluateSerialCore(requirements.RequiredSerialProfiles, localConfig.ExecutionResources?.SerialProfiles, issues);

        return issues.Count == 0
            ? RuntimeDevicePreflightResult.Ready
            : new RuntimeDevicePreflightResult(false, issues);
    }

    public static RuntimeDevicePreflightResult EvaluateCameras(
        RuntimeStationProfileRequirements requirements,
        IEnumerable<CameraBindingConfig>? localCameras)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        var issues = new List<RuntimeDevicePreflightIssue>();
        EvaluateCamerasCore(requirements.RequiredCameras, localCameras, issues);
        return issues.Count == 0
            ? RuntimeDevicePreflightResult.Ready
            : new RuntimeDevicePreflightResult(false, issues);
    }

    public static RuntimeDevicePreflightResult EvaluatePlc(
        RuntimeStationProfileRequirements requirements,
        AppConfig localConfig)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(localConfig);
        var issues = new List<RuntimeDevicePreflightIssue>();
        EvaluatePlcCore(requirements.RequiredPlcProfiles, localConfig.ExecutionResources?.PlcProfiles, issues);
        return issues.Count == 0
            ? RuntimeDevicePreflightResult.Ready
            : new RuntimeDevicePreflightResult(false, issues);
    }

    public static RuntimeDevicePreflightResult EvaluateSerial(
        RuntimeStationProfileRequirements requirements,
        AppConfig localConfig)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(localConfig);
        var issues = new List<RuntimeDevicePreflightIssue>();
        EvaluateSerialCore(requirements.RequiredSerialProfiles, localConfig.ExecutionResources?.SerialProfiles, issues);
        return issues.Count == 0
            ? RuntimeDevicePreflightResult.Ready
            : new RuntimeDevicePreflightResult(false, issues);
    }

    /// <summary>
    /// Evaluates PLC requirements using an IExecutionResourceProfileResolver when callers
    /// do not hold a direct AppConfig snapshot.
    /// </summary>
    public static RuntimeDevicePreflightResult EvaluatePlcWithResolver(
        RuntimeStationProfileRequirements requirements,
        IExecutionResourceProfileResolver profileResolver)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(profileResolver);

        var issues = new List<RuntimeDevicePreflightIssue>();
        foreach (var requiredProfile in requirements.RequiredPlcProfiles ?? [])
        {
            var profileId = (requiredProfile.ProfileId ?? string.Empty).Trim();
            var expectedProtocol = NormalizePlcProtocolOrOriginal(requiredProfile.Protocol);
            if (string.IsNullOrWhiteSpace(profileId))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    expectedProtocol,
                    "PLC_PROFILE_ID_MISSING",
                    $"流程中的 {expectedProtocol} PLC 算子未指定 ProfileId。"));
                continue;
            }

            var endpointResolution = profileResolver.ResolvePlcEndpoint(profileId);
            if (!endpointResolution.Resolved || endpointResolution.Resource == null)
            {
                issues.Add(MapPlcResolverFailure(profileId, string.Empty, endpointResolution.Code, endpointResolution.Message));
                continue;
            }

            if (TryNormalizePlcProtocol(expectedProtocol, out var normalizedExpected) &&
                TryNormalizePlcProtocol(endpointResolution.Resource.Protocol, out var normalizedActual) &&
                !string.Equals(normalizedActual, normalizedExpected, StringComparison.Ordinal))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    profileId,
                    "PLC_PROTOCOL_MISMATCH",
                    $"PLC Profile '{profileId}' 协议为 {normalizedActual}，但流程要求 {normalizedExpected}。"));
                continue;
            }

            foreach (var binding in requiredProfile.RequiredBindings ?? [])
            {
                var address = (binding.Address ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(address))
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        profileId,
                        "PLC_ADDRESS_MISSING",
                        $"PLC Profile '{profileId}' 存在未配置地址的算子引用。"));
                    continue;
                }

                if (string.Equals(expectedProtocol, ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase))
                {
                    var fc = (binding.FunctionCode ?? string.Empty).Trim();
                    var isWriteFc = TryNormalizeModbusFunction(fc, out var normalizedFc) && IsModbusWrite(normalizedFc);
                    var requestedCount = isWriteFc
                        ? NormalizePositiveElementCount(binding.MaxWriteElementCount)
                        : NormalizePositiveElementCount(binding.MaxReadElementCount);
                    var resolution = profileResolver.ResolvePlc(
                        profileId,
                        new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, address, fc, requestedCount));
                    if (!resolution.Resolved || resolution.Resource == null)
                    {
                        issues.Add(MapPlcResolverFailure(profileId, address, resolution.Code, resolution.Message, fc));
                    }
                    else
                    {
                        ValidateModbusTypeAndRangeLimits(
                            profileId,
                            address,
                            normalizedFc,
                            resolution.Resource.DataType,
                            resolution.Resource.MaxElementCount,
                            requestedCount,
                            binding.MaxWriteStringByteLength,
                            issues);
                    }

                    continue;
                }

                var (needRead, needWrite) = ResolveReadWriteDemand(binding);
                if (needRead)
                {
                    var readCount = NormalizePositiveElementCount(binding.MaxReadElementCount);
                    var readResolution = profileResolver.ResolvePlc(
                        profileId,
                        new PlcExecutionResourceRequest(expectedProtocol, address, "Read", readCount));
                    if (!readResolution.Resolved || readResolution.Resource == null)
                    {
                        issues.Add(MapPlcResolverFailure(profileId, address, readResolution.Code, readResolution.Message, "Read"));
                        if (IsProfileLevelFailureCode(readResolution.Code) ||
                            string.Equals(readResolution.Code, "RESOURCE_PLC_ADDRESS_NOT_AUTHORIZED", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }
                    else
                    {
                        ValidateStandardPlcProtocolUnits(
                            profileId,
                            expectedProtocol,
                            address,
                            readResolution.Resource.DataType,
                            readResolution.Resource.MaxElementCount,
                            readCount,
                            isWrite: false,
                            issues);
                    }
                }

                if (needWrite)
                {
                    var writeCount = NormalizePositiveElementCount(binding.MaxWriteElementCount);
                    var writeResolution = profileResolver.ResolvePlc(
                        profileId,
                        new PlcExecutionResourceRequest(expectedProtocol, address, "Write", writeCount));
                    if (!writeResolution.Resolved || writeResolution.Resource == null)
                    {
                        issues.Add(MapPlcResolverFailure(profileId, address, writeResolution.Code, writeResolution.Message, "Write"));
                    }
                    else
                    {
                        ValidateStandardPlcProtocolUnits(
                            profileId,
                            expectedProtocol,
                            address,
                            writeResolution.Resource.DataType,
                            writeResolution.Resource.MaxElementCount,
                            writeCount,
                            isWrite: true,
                            issues,
                            binding.MaxWriteStringByteLength);
                    }
                }
            }
        }

        return issues.Count == 0
            ? RuntimeDevicePreflightResult.Ready
            : new RuntimeDevicePreflightResult(false, issues);
    }

    public static string FormatCompactSummary(RuntimeDevicePreflightResult result, int maxItems = 2)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsReady || result.Issues.Count == 0)
        {
            return "全部设备与点位预检通过";
        }

        var takeCount = Math.Max(1, maxItems);
        var head = string.Join("；", result.Issues.Take(takeCount).Select(issue => issue.Message));
        return result.Issues.Count > takeCount
            ? $"{head} 等 {result.Issues.Count} 项"
            : head;
    }

    private static void EvaluateCamerasCore(
        IEnumerable<RuntimeRequiredCamera>? requiredCameras,
        IEnumerable<CameraBindingConfig>? localCameras,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var configuredCameras = (localCameras ?? [])
            .OfType<CameraBindingConfig>()
            .ToList();

        foreach (var required in requiredCameras ?? [])
        {
            var cameraId = (required.CameraId ?? string.Empty).Trim();
            var nodeHint = required.NodeNames is { Count: > 0 }
                ? $"（节点：{string.Join("、", required.NodeNames)}）"
                : string.Empty;

            if (string.IsNullOrWhiteSpace(cameraId))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Camera",
                    "(unspecified)",
                    "CAMERA_ID_MISSING",
                    $"相机采图节点未指定 CameraId{nodeHint}。"));
                continue;
            }

            var matches = configuredCameras
                .Where(cam => string.Equals((cam.Id ?? string.Empty).Trim(), cameraId, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();

            if (matches.Length == 0)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Camera",
                    cameraId,
                    "CAMERA_NOT_FOUND",
                    $"缺少本地相机绑定 '{cameraId}'{nodeHint}。"));
                continue;
            }

            if (matches.Length > 1)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Camera",
                    cameraId,
                    "CAMERA_AMBIGUOUS",
                    $"本地相机绑定 '{cameraId}' 存在重复配置。"));
                continue;
            }

            var camera = matches[0];
            if (!camera.IsEnabled)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Camera",
                    cameraId,
                    "CAMERA_DISABLED",
                    $"相机绑定 '{cameraId}' 已被禁用。"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(camera.SerialNumber))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Camera",
                    cameraId,
                    "CAMERA_SERIAL_MISSING",
                    $"相机绑定 '{cameraId}' 尚未绑定物理序列号 (SerialNumber)。"));
            }
        }
    }

    private static void EvaluatePlcCore(
        IEnumerable<RuntimeRequiredPlcProfile>? requiredPlcProfiles,
        IEnumerable<PlcExecutionResourceProfile>? localPlcProfiles,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var configuredProfiles = (localPlcProfiles ?? [])
            .OfType<PlcExecutionResourceProfile>()
            .ToList();

        foreach (var required in requiredPlcProfiles ?? [])
        {
            var profileId = (required.ProfileId ?? string.Empty).Trim();
            var expectedRawProtocol = (required.Protocol ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    string.IsNullOrWhiteSpace(expectedRawProtocol) ? "(unspecified)" : expectedRawProtocol,
                    "PLC_PROFILE_ID_MISSING",
                    "流程中的 PLC 算子未指定 ProfileId。"));
                continue;
            }

            var matches = configuredProfiles
                .Where(profile => string.Equals((profile.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();

            if (matches.Length == 0)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    profileId,
                    "PLC_PROFILE_NOT_FOUND",
                    $"缺少本地 PLC Profile '{profileId}'。"));
                continue;
            }

            if (matches.Length > 1)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    profileId,
                    "PLC_PROFILE_AMBIGUOUS",
                    $"本地 PLC Profile '{profileId}' 存在重复配置。"));
                continue;
            }

            var profile = matches[0];
            if (!profile.Enabled)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    profileId,
                    "PLC_PROFILE_DISABLED",
                    $"PLC Profile '{profileId}' 已被禁用。"));
                continue;
            }

            if (!TryNormalizePlcProtocol(expectedRawProtocol, out var expectedProtocol))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    profileId,
                    "PLC_PROTOCOL_INVALID",
                    $"流程声明了不受支持的 PLC 协议 '{expectedRawProtocol}'。"));
                continue;
            }

            if (!TryNormalizePlcProtocol(profile.Protocol, out var actualProtocol) ||
                !string.Equals(actualProtocol, expectedProtocol, StringComparison.Ordinal))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    profileId,
                    "PLC_PROTOCOL_MISMATCH",
                    $"PLC Profile '{profileId}' 协议为 '{profile.Protocol}'，与流程要求的 '{expectedProtocol}' 不匹配。"));
                continue;
            }

            var configuredBindings = (profile.Bindings ?? [])
                .OfType<PlcExecutionResourceBinding>()
                .ToList();

            foreach (var requiredBinding in required.RequiredBindings ?? [])
            {
                EvaluatePlcBinding(profileId, expectedProtocol, requiredBinding, configuredBindings, issues);
            }
        }
    }

    private static void EvaluatePlcBinding(
        string profileId,
        string protocol,
        RuntimeRequiredPlcBinding requiredBinding,
        IReadOnlyList<PlcExecutionResourceBinding> configuredBindings,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var address = (requiredBinding.Address ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                profileId,
                "PLC_ADDRESS_MISSING",
                $"PLC Profile '{profileId}' 存在未配置点位地址的算子引用。"));
            return;
        }

        var bindingMatches = configuredBindings
            .Where(binding => BindingAddressMatches(binding.Address, address, protocol))
            .Take(2)
            .ToArray();

        var resourceKey = $"{profileId}:{address}";
        if (bindingMatches.Length == 0)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                resourceKey,
                "PLC_ADDRESS_NOT_ALLOWED",
                $"PLC Profile '{profileId}' 白名单缺少点位 '{address}'。"));
            return;
        }

        if (bindingMatches.Length > 1)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                resourceKey,
                "PLC_ADDRESS_AMBIGUOUS",
                $"PLC Profile '{profileId}' 中点位 '{address}' 存在重复定义。"));
            return;
        }

        var configured = bindingMatches[0];
        var (needRead, needWrite) = ResolveReadWriteDemand(requiredBinding);

        if (protocol == ExecutionPlcProtocols.ModbusTcp)
        {
            var rawFc = (requiredBinding.FunctionCode ?? string.Empty).Trim();
            if (!TryNormalizeModbusFunction(rawFc, out var normalizedFc))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    resourceKey,
                    "PLC_FUNCTION_CODE_INVALID",
                    $"Modbus 点位 '{profileId}:{address}' 指定了无效功能码 '{rawFc}'。"));
            }
            else
            {
                var isWriteFc = IsModbusWrite(normalizedFc);
                if (!needRead && !needWrite)
                {
                    needWrite = isWriteFc;
                    needRead = !isWriteFc;
                }

                var allowedCodes = configured.AllowedFunctionCodes ?? [];
                var fcAllowed = allowedCodes.Any(code =>
                    TryNormalizeModbusFunction(code, out var normalizedAllowed)
                        ? string.Equals(normalizedAllowed, normalizedFc, StringComparison.Ordinal)
                        : string.Equals(code?.Trim(), normalizedFc, StringComparison.OrdinalIgnoreCase));
                if (!fcAllowed)
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        resourceKey,
                        "PLC_FUNCTION_CODE_NOT_ALLOWED",
                        $"Modbus 点位 '{profileId}:{address}' 未授权功能码 '{normalizedFc}'。"));
                }
            }
        }

        if (needRead && !configured.CanRead)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                resourceKey,
                "PLC_READ_NOT_ALLOWED",
                $"PLC 点位 '{profileId}:{address}' 未开启读权限 (CanRead)。"));
        }

        if (needWrite && !configured.CanWrite)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                resourceKey,
                "PLC_WRITE_NOT_ALLOWED",
                $"PLC 点位 '{profileId}:{address}' 未开启写权限 (CanWrite)。"));
        }

        if (protocol == ExecutionPlcProtocols.ModbusTcp)
        {
            var rawFc = (requiredBinding.FunctionCode ?? string.Empty).Trim();
            if (TryNormalizeModbusFunction(rawFc, out var normalizedFc))
            {
                var isWriteFc = IsModbusWrite(normalizedFc);
                var requestedCount = isWriteFc
                    ? NormalizePositiveElementCount(requiredBinding.MaxWriteElementCount)
                    : NormalizePositiveElementCount(requiredBinding.MaxReadElementCount);
                if (requestedCount > configured.MaxElementCount)
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        resourceKey,
                        "PLC_ELEMENT_COUNT_EXCEEDED",
                        $"Modbus 点位 '{profileId}:{address}' ({normalizedFc}) 需要 {requestedCount} 个元素，超出本地授权上限 MaxElementCount={configured.MaxElementCount}。"));
                }

                ValidateModbusTypeAndRangeLimits(
                    profileId,
                    address,
                    normalizedFc,
                    configured.DataType,
                    configured.MaxElementCount,
                    requestedCount,
                    requiredBinding.MaxWriteStringByteLength,
                    issues);
            }
        }
        else
        {
            if (needRead)
            {
                var readCount = NormalizePositiveElementCount(requiredBinding.MaxReadElementCount);
                ValidateStandardPlcProtocolUnits(
                    profileId,
                    protocol,
                    address,
                    configured.DataType,
                    configured.MaxElementCount,
                    readCount,
                    isWrite: false,
                    issues);
            }

            if (needWrite)
            {
                var writeCount = NormalizePositiveElementCount(requiredBinding.MaxWriteElementCount);
                ValidateStandardPlcProtocolUnits(
                    profileId,
                    protocol,
                    address,
                    configured.DataType,
                    configured.MaxElementCount,
                    writeCount,
                    isWrite: true,
                    issues,
                    requiredBinding.MaxWriteStringByteLength);
            }
        }
    }

    private static int NormalizePositiveElementCount(int value) => value > 0 ? value : 1;

    private static void ValidateStandardPlcProtocolUnits(
        string profileId,
        string protocol,
        string address,
        string dataType,
        int maxElementCount,
        int requestedElementCount,
        bool isWrite,
        List<RuntimeDevicePreflightIssue> issues,
        int maxWriteStringByteLength = 0)
    {
        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(dataType);
        if (string.Equals(normalizedType, "String", StringComparison.OrdinalIgnoreCase))
        {
            var isS7 = string.Equals(protocol, ExecutionPlcProtocols.SiemensS7, StringComparison.OrdinalIgnoreCase);
            if (!isWrite)
            {
                if (isS7 && requestedElementCount > 254)
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        $"{profileId}:{address}",
                        "PLC_ELEMENT_COUNT_EXCEEDED",
                        $"PLC 点位 '{profileId}:{address}' S7 STRING 读取长度 {requestedElementCount} 超出协议上限 254 字节。"));
                    return;
                }
            }
            else if (maxWriteStringByteLength > 0)
            {
                if (isS7 && maxWriteStringByteLength > 254)
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        $"{profileId}:{address}",
                        "PLC_ELEMENT_COUNT_EXCEEDED",
                        $"PLC 点位 '{profileId}:{address}' S7 STRING 写入长度 {maxWriteStringByteLength} 超出协议上限 254 字节。"));
                    return;
                }

                var requiredStringUnits = isS7
                    ? maxWriteStringByteLength
                    : Math.Max(1, (maxWriteStringByteLength + 1) / 2);
                if (requiredStringUnits > maxElementCount)
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        $"{profileId}:{address}",
                        "PLC_ELEMENT_COUNT_EXCEEDED",
                        $"PLC 点位 '{profileId}:{address}' 写入 {maxWriteStringByteLength} 字节 String 需要 {requiredStringUnits} 个协议单元，超出本地授权上限 MaxElementCount={maxElementCount}。"));
                }
                return;
            }
        }

        var requiredUnits = ResolveStandardPlcProtocolUnits(protocol, address, normalizedType, requestedElementCount);
        var effectiveRequired = Math.Max(requestedElementCount, requiredUnits);
        if (effectiveRequired > maxElementCount)
        {
            var opLabel = isWrite ? "写入" : "读取";
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                $"{profileId}:{address}",
                "PLC_ELEMENT_COUNT_EXCEEDED",
                $"PLC 点位 '{profileId}:{address}' {opLabel} {requestedElementCount} 个 {normalizedType} 元素需要 {effectiveRequired} 个协议单元，超出本地授权上限 MaxElementCount={maxElementCount}。"));
        }
    }

    private static int ResolveStandardPlcProtocolUnits(
        string protocol,
        string address,
        string normalizedDataType,
        int elementCount)
    {
        var count = Math.Max(1, elementCount);
        if (string.Equals(normalizedDataType, "String", StringComparison.OrdinalIgnoreCase))
        {
            // 与 PlcCommunicationOperatorBase.TryResolveAndAuthorizeReadUnits 对齐：String 读取直接使用请求长度，不按数值字宽展开
            return count;
        }

        if (string.Equals(protocol, ExecutionPlcProtocols.SiemensS7, StringComparison.OrdinalIgnoreCase))
        {
            if (!TryResolveS7AddressWidth(address, out var isBit, out var addressElementBytes) || isBit)
            {
                return count;
            }

            var requiredBytes = checked(GetRequiredByteCountForDataType(normalizedDataType) * count);
            return Math.Max(1, (requiredBytes + addressElementBytes - 1) / addressElementBytes);
        }

        if (IsMcOrFinsBitAddress(protocol, address))
        {
            return count;
        }

        return checked(count * GetWordCountForDataType(normalizedDataType));
    }

    private static void ValidateModbusTypeAndRangeLimits(
        string profileId,
        string address,
        string normalizedFunctionCode,
        string dataType,
        int maxElementCount,
        int requestedCount,
        int maxWriteStringByteLength,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(dataType);
        var regsPerElement = GetWordCountForDataType(normalizedType);
        var resourceKey = $"{profileId}:{address}";

        if (string.Equals(normalizedFunctionCode, "WriteSingle", StringComparison.OrdinalIgnoreCase))
        {
            if (regsPerElement > 1 || string.Equals(normalizedType, "String", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    resourceKey,
                    "PLC_ELEMENT_COUNT_EXCEEDED",
                    $"Modbus 点位 '{profileId}:{address}' 的 WriteSingle 不支持多寄存器类型 '{normalizedType}'，请改用 WriteMultiple。"));
            }
            return;
        }

        var hasStartAddress = ushort.TryParse(address, NumberStyles.Integer, CultureInfo.InvariantCulture, out var startAddress);

        if (string.Equals(normalizedFunctionCode, "WriteMultiple", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(normalizedType, "String", StringComparison.OrdinalIgnoreCase))
            {
                if (maxWriteStringByteLength <= 0)
                {
                    return;
                }

                var requiredRegs = Math.Max(1, (maxWriteStringByteLength + 1) / 2);
                if (requiredRegs > maxElementCount)
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        resourceKey,
                        "PLC_ELEMENT_COUNT_EXCEEDED",
                        $"Modbus 点位 '{profileId}:{address}' (WriteMultiple) 写入 {maxWriteStringByteLength} 字节 String 需要 {requiredRegs} 个寄存器，超出本地授权上限 MaxElementCount={maxElementCount}。"));
                    return;
                }

                if (requiredRegs > 123 || (hasStartAddress && startAddress + requiredRegs > 65536))
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "PLC",
                        resourceKey,
                        "PLC_ELEMENT_COUNT_EXCEEDED",
                        $"Modbus 点位 '{profileId}:{address}' (WriteMultiple) 写入 String 需 {requiredRegs} 个寄存器，超出协议上限。"));
                }
                return;
            }

            if (!hasStartAddress)
            {
                return;
            }

            var isBitType = string.Equals(normalizedType, "Bool", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(normalizedType, "Bit", StringComparison.OrdinalIgnoreCase);
            var wireCount = isBitType ? (long)requestedCount : (long)requestedCount * regsPerElement;
            var maxWriteLimit = isBitType ? 1968 : 123;
            if (wireCount > maxWriteLimit || startAddress + wireCount > 65536)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "PLC",
                    resourceKey,
                    "PLC_ELEMENT_COUNT_EXCEEDED",
                    $"Modbus 点位 '{profileId}:{address}' (WriteMultiple) 写入 {requestedCount} 个 {normalizedType} 元素需 {wireCount} 点，超出协议上限。"));
            }
            return;
        }

        if (!hasStartAddress)
        {
            return;
        }

        var isBitOp = string.Equals(normalizedFunctionCode, "ReadCoils", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(normalizedFunctionCode, "ReadDiscreteInputs", StringComparison.OrdinalIgnoreCase);
        var isReadOp = isBitOp ||
                       string.Equals(normalizedFunctionCode, "ReadHolding", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(normalizedFunctionCode, "ReadInputRegisters", StringComparison.OrdinalIgnoreCase);
        if (!isReadOp)
        {
            return;
        }

        var totalPoints = isBitOp ? (long)requestedCount : (long)requestedCount * regsPerElement;
        var maxLimit = isBitOp ? 2000 : 125;
        if (totalPoints > maxLimit || startAddress + totalPoints > 65536)
        {
            issues.Add(new RuntimeDevicePreflightIssue(
                "PLC",
                resourceKey,
                "PLC_ELEMENT_COUNT_EXCEEDED",
                $"Modbus 点位 '{profileId}:{address}' ({normalizedFunctionCode}) 读取 {requestedCount} 个 {normalizedType} 元素需 {totalPoints} 点，超出协议上限。"));
        }
    }

    private static int GetWordCountForDataType(string normalizedDataType) => normalizedDataType switch
    {
        "DWord" or "Int32" or "Float" => 2,
        "LWord" or "Int64" or "Double" => 4,
        _ => 1
    };

    private static int GetRequiredByteCountForDataType(string normalizedDataType) => normalizedDataType switch
    {
        "Bit" or "Bool" or "Byte" => 1,
        "Word" or "Int16" => 2,
        "DWord" or "Int32" or "Float" => 4,
        "LWord" or "Int64" or "Double" => 8,
        _ => 2
    };

    private static bool TryResolveS7AddressWidth(string address, out bool isBit, out int elementByteSize)
    {
        var upper = (address ?? string.Empty).Trim().ToUpperInvariant();
        if (upper.Length == 0)
        {
            isBit = false;
            elementByteSize = 1;
            return false;
        }

        var dbMatch = S7DbAddressRegex.Match(upper);
        if (dbMatch.Success)
        {
            var typeCode = dbMatch.Groups["type"].Value;
            isBit = string.Equals(typeCode, "DBX", StringComparison.Ordinal);
            elementByteSize = typeCode switch
            {
                "DBX" or "DBB" => 1,
                "DBW" => 2,
                "DBD" or "DBR" => 4,
                _ => 2
            };
            return true;
        }

        if (S7DbByteAddressRegex.IsMatch(upper))
        {
            isBit = false;
            elementByteSize = 1;
            return true;
        }

        var simpleMatch = S7SimpleAddressRegex.Match(upper);
        if (simpleMatch.Success)
        {
            var prefix = simpleMatch.Groups["prefix"].Value;
            var hasBit = simpleMatch.Groups["bit"].Success && prefix is not ("T" or "C");
            isBit = hasBit;
            elementByteSize = hasBit ? 1 : 2;
            return true;
        }

        var typedSimpleMatch = S7TypedSimpleAddressRegex.Match(upper);
        if (typedSimpleMatch.Success)
        {
            isBit = false;
            elementByteSize = typedSimpleMatch.Groups["type"].Value switch
            {
                "B" => 1,
                "W" => 2,
                "D" => 4,
                _ => 2
            };
            return true;
        }

        isBit = false;
        elementByteSize = 1;
        return false;
    }

    private static bool IsMcOrFinsBitAddress(string protocol, string address)
    {
        var upper = (address ?? string.Empty).Trim().ToUpperInvariant();
        if (upper.Length == 0)
        {
            return false;
        }

        if (string.Equals(protocol, ExecutionPlcProtocols.OmronFins, StringComparison.OrdinalIgnoreCase))
        {
            var match = FinsAddressRegex.Match(upper);
            return match.Success && match.Groups["bit"].Success;
        }

        if (!string.Equals(protocol, ExecutionPlcProtocols.MitsubishiMc, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var (prefix, numberBase, isBit) in McDevicePrefixes)
        {
            if (!upper.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var remainder = upper[prefix.Length..];
            if (remainder.Length == 0)
            {
                continue;
            }

            var validChars = true;
            foreach (var ch in remainder)
            {
                var ok = numberBase == 16
                    ? ch is (>= '0' and <= '9') or (>= 'A' and <= 'F')
                    : ch is >= '0' and <= '9';
                if (!ok)
                {
                    validChars = false;
                    break;
                }
            }

            if (validChars)
            {
                return isBit;
            }
        }

        return false;
    }

    private static void EvaluateTcpCore(
        IEnumerable<RuntimeRequiredTcpProfile>? requiredTcpProfiles,
        IEnumerable<TcpCommunicationProfile>? localTcpProfiles,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var configuredProfiles = (localTcpProfiles ?? [])
            .OfType<TcpCommunicationProfile>()
            .ToList();

        foreach (var required in requiredTcpProfiles ?? [])
        {
            var profileId = (required.ProfileId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "TCP",
                    "(unspecified)",
                    "TCP_PROFILE_ID_MISSING",
                    "流程中的 TCP 通信算子未指定 ProfileId。"));
                continue;
            }

            var matches = configuredProfiles
                .Where(profile => string.Equals((profile.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();

            if (matches.Length == 0)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "TCP",
                    profileId,
                    "TCP_PROFILE_NOT_FOUND",
                    $"缺少本地 TCP Profile '{profileId}'。"));
                continue;
            }

            if (matches.Length > 1)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "TCP",
                    profileId,
                    "TCP_PROFILE_AMBIGUOUS",
                    $"本地 TCP Profile '{profileId}' 存在重复配置。"));
                continue;
            }

            var profile = matches[0];
            if (!profile.Enabled)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "TCP",
                    profileId,
                    "TCP_PROFILE_DISABLED",
                    $"TCP Profile '{profileId}' 已被禁用。"));
                continue;
            }

            foreach (var operation in required.RequiredOperations ?? [])
            {
                var trimmedOperation = (operation ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(trimmedOperation))
                {
                    continue;
                }

                if (!profile.IsOperationAllowed(trimmedOperation))
                {
                    issues.Add(new RuntimeDevicePreflightIssue(
                        "TCP",
                        $"{profileId}:{trimmedOperation}",
                        "TCP_OPERATION_NOT_ALLOWED",
                        $"TCP Profile '{profileId}' 未授权操作 '{trimmedOperation}'。"));
                }
            }
        }
    }

    private static void EvaluateSerialCore(
        IEnumerable<RuntimeRequiredSerialProfile>? requiredSerialProfiles,
        IEnumerable<SerialExecutionResourceProfile>? localSerialProfiles,
        List<RuntimeDevicePreflightIssue> issues)
    {
        var configuredProfiles = (localSerialProfiles ?? [])
            .OfType<SerialExecutionResourceProfile>()
            .ToList();

        foreach (var required in requiredSerialProfiles ?? [])
        {
            var profileId = (required.ProfileId ?? string.Empty).Trim();
            var nodeHint = required.NodeNames is { Count: > 0 }
                ? $"（节点：{string.Join("、", required.NodeNames)}）"
                : string.Empty;

            if (string.IsNullOrWhiteSpace(profileId))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Serial",
                    "(unspecified)",
                    "SERIAL_PROFILE_ID_MISSING",
                    $"流程中的串口通信算子未指定 ProfileId{nodeHint}。"));
                continue;
            }

            var matches = configuredProfiles
                .Where(profile => string.Equals((profile.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();

            if (matches.Length == 0)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Serial",
                    profileId,
                    "SERIAL_PROFILE_NOT_FOUND",
                    $"缺少本地串口 Profile '{profileId}'{nodeHint}。"));
                continue;
            }

            if (matches.Length > 1)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Serial",
                    profileId,
                    "SERIAL_PROFILE_AMBIGUOUS",
                    $"本地串口 Profile '{profileId}' 存在重复配置。"));
                continue;
            }

            var profile = matches[0];
            if (!profile.Enabled)
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Serial",
                    profileId,
                    "SERIAL_PROFILE_DISABLED",
                    $"串口 Profile '{profileId}' 已被禁用。"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(profile.PortName))
            {
                issues.Add(new RuntimeDevicePreflightIssue(
                    "Serial",
                    profileId,
                    "SERIAL_PORT_MISSING",
                    $"串口 Profile '{profileId}' 尚未配置物理串口号 (PortName)。"));
            }
        }
    }

    private static void CollectCameraRequirement(
        OperatorScanItem op,
        Dictionary<string, List<string>> cameraMap)
    {
        var rawSourceType = op.GetParameterString("SourceType", "sourceType");
        var sourceType = NormalizeOptionValue(rawSourceType, "File");
        if (!string.Equals(sourceType, "Camera", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cameraId = op.GetParameterString("CameraId", "CameraBindingId", "cameraId") ?? string.Empty;
        if (!cameraMap.TryGetValue(cameraId, out var nodeNames))
        {
            nodeNames = [];
            cameraMap[cameraId] = nodeNames;
        }

        nodeNames.Add(op.DisplayName);
    }

    private static void CollectStandardPlcRequirement(
        OperatorScanItem op,
        string protocol,
        Dictionary<(string ProfileId, string Protocol), Dictionary<(string Address, string FunctionCode), RuntimeRequiredPlcBinding>> plcMap)
    {
        var profileId = op.GetParameterString("ProfileId") ?? string.Empty;
        var address = op.GetParameterString("Address") ?? string.Empty;
        var rawOperation = NormalizeOptionValue(op.GetParameterString("Operation"), "Read");
        var normalizedOperation = rawOperation.ToUpperInvariant() switch
        {
            "READ" => "Read",
            "WRITE" => "Write",
            _ => rawOperation
        };

        var needRead = string.Equals(normalizedOperation, "Read", StringComparison.OrdinalIgnoreCase);
        var needWrite = string.Equals(normalizedOperation, "Write", StringComparison.OrdinalIgnoreCase);
        var readElementCount = needRead ? ParsePositiveIntOrDefault(op.GetParameterString("Length"), 1) : 0;
        var writeElementCount = needWrite ? 1 : 0;
        var writeStringByteLength = needWrite && !op.HasConnectedWriteInput
            ? ComputeAsciiByteLength(op.GetRawParameterString("WriteValue"))
            : 0;

        AddPlcBindingRequirement(
            plcMap,
            profileId,
            protocol,
            address,
            normalizedOperation,
            needRead,
            needWrite,
            functionCode: string.Empty,
            readElementCount,
            writeElementCount,
            writeStringByteLength);
    }

    private static void CollectModbusRequirement(
        OperatorScanItem op,
        Dictionary<(string ProfileId, string Protocol), Dictionary<(string Address, string FunctionCode), RuntimeRequiredPlcBinding>> plcMap)
    {
        var rawProtocol = NormalizeOptionValue(op.GetParameterString("Protocol"), string.Empty);
        if (string.Equals(rawProtocol, "RTU", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var profileId = op.GetParameterString("ProfileId") ?? string.Empty;
        var address = NormalizeModbusAddress(op.GetParameterString("RegisterAddress", "Address"));
        var rawFunctionCode = NormalizeOptionValue(op.GetParameterString("FunctionCode"), "ReadHolding");
        var functionCode = TryNormalizeModbusFunction(rawFunctionCode, out var normalizedFc)
            ? normalizedFc
            : rawFunctionCode;

        var needWrite = TryNormalizeModbusFunction(functionCode, out var validFc) && IsModbusWrite(validFc);
        var needRead = TryNormalizeModbusFunction(functionCode, out validFc) && !IsModbusWrite(validFc);
        var operation = needWrite ? "Write" : needRead ? "Read" : rawFunctionCode;
        var readElementCount = needRead ? ParsePositiveIntOrDefault(op.GetParameterString("RegisterCount"), 1) : 0;
        var rawWriteValue = needWrite && !op.HasConnectedWriteInput ? op.GetRawParameterString("WriteValue") : null;
        var writeElementCount = needWrite
            ? (op.HasConnectedWriteInput ? 1 : EstimateModbusWriteElementCount(functionCode, rawWriteValue))
            : 0;
        var writeStringByteLength = needWrite && !op.HasConnectedWriteInput ? ComputeAsciiByteLength(rawWriteValue) : 0;

        AddPlcBindingRequirement(
            plcMap,
            profileId,
            ExecutionPlcProtocols.ModbusTcp,
            address,
            operation,
            needRead,
            needWrite,
            functionCode,
            readElementCount,
            writeElementCount,
            writeStringByteLength);
    }

    private static int ParsePositiveIntOrDefault(string? raw, int fallback)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
        {
            return parsed;
        }

        return fallback;
    }

    private static int EstimateModbusWriteElementCount(string functionCode, string? writeValue)
    {
        if (!string.Equals(functionCode, "WriteMultiple", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(writeValue))
        {
            return 1;
        }

        var parts = writeValue.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return Math.Max(1, parts.Length);
    }

    private static int ComputeAsciiByteLength(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        return Encoding.ASCII.GetByteCount(value);
    }

    private static void CollectTcpRequirement(
        OperatorScanItem op,
        Dictionary<string, HashSet<string>> tcpMap)
    {
        var profileId = op.GetParameterString("ProfileId") ?? string.Empty;
        var rawOperation = NormalizeOptionValue(
            op.GetParameterString("Operation"),
            TcpCommunicationProfile.OperationSendAndReceive);
        var operation = TcpCommunicationProfile.TryNormalizeOperation(rawOperation, out var normalized)
            ? normalized
            : rawOperation;

        if (!tcpMap.TryGetValue(profileId, out var operations))
        {
            operations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            tcpMap[profileId] = operations;
        }

        if (!string.IsNullOrWhiteSpace(operation))
        {
            operations.Add(operation);
        }
    }

    private static void CollectSerialRequirement(
        OperatorScanItem op,
        Dictionary<string, List<string>> serialMap)
    {
        var profileId = op.GetParameterString("ProfileId", "profileId") ?? string.Empty;
        if (!serialMap.TryGetValue(profileId, out var nodeNames))
        {
            nodeNames = [];
            serialMap[profileId] = nodeNames;
        }

        nodeNames.Add(op.DisplayName);
    }

    private static void AddPlcBindingRequirement(
        Dictionary<(string ProfileId, string Protocol), Dictionary<(string Address, string FunctionCode), RuntimeRequiredPlcBinding>> plcMap,
        string profileId,
        string protocol,
        string address,
        string operation,
        bool needRead,
        bool needWrite,
        string functionCode,
        int readElementCount,
        int writeElementCount,
        int writeStringByteLength = 0)
    {
        var profileKey = (profileId, protocol);
        if (!plcMap.TryGetValue(profileKey, out var bindings))
        {
            bindings = new Dictionary<(string Address, string FunctionCode), RuntimeRequiredPlcBinding>(
                new AddressFunctionKeyComparer());
            plcMap[profileKey] = bindings;
        }

        var bindingKey = (address, functionCode);
        if (bindings.TryGetValue(bindingKey, out var existing))
        {
            existing.NeedRead |= needRead;
            existing.NeedWrite |= needWrite;
            existing.Operation = FormatCombinedOperation(existing.NeedRead, existing.NeedWrite, existing.Operation);
            existing.MaxReadElementCount = Math.Max(existing.MaxReadElementCount, readElementCount);
            existing.MaxWriteElementCount = Math.Max(existing.MaxWriteElementCount, writeElementCount);
            existing.MaxWriteStringByteLength = Math.Max(existing.MaxWriteStringByteLength, writeStringByteLength);
        }
        else
        {
            bindings[bindingKey] = new RuntimeRequiredPlcBinding
            {
                Address = address,
                Operation = FormatCombinedOperation(needRead, needWrite, operation),
                NeedRead = needRead,
                NeedWrite = needWrite,
                FunctionCode = functionCode,
                MaxReadElementCount = readElementCount,
                MaxWriteElementCount = writeElementCount,
                MaxWriteStringByteLength = writeStringByteLength
            };
        }
    }

    private static string FormatCombinedOperation(bool needRead, bool needWrite, string fallback)
    {
        if (needRead && needWrite)
        {
            return "ReadWrite";
        }

        if (needRead)
        {
            return "Read";
        }

        if (needWrite)
        {
            return "Write";
        }

        return fallback;
    }

    private static (bool NeedRead, bool NeedWrite) ResolveReadWriteDemand(RuntimeRequiredPlcBinding binding)
    {
        var needRead = binding.NeedRead;
        var needWrite = binding.NeedWrite;
        if (!needRead && !needWrite && !string.IsNullOrWhiteSpace(binding.Operation))
        {
            switch (binding.Operation.Trim().ToUpperInvariant())
            {
                case "READ":
                    needRead = true;
                    break;
                case "WRITE":
                    needWrite = true;
                    break;
                case "READWRITE":
                    needRead = true;
                    needWrite = true;
                    break;
            }
        }

        return (needRead, needWrite);
    }

    private static List<OperatorScanItem> EnumerateEnabledOperators(OperatorFlowDto flow)
    {
        try
        {
            var entityFlow = flow.ToEntity();
            var output = new List<OperatorScanItem>();
            CollectEnabledOperatorsFromEntity(entityFlow, 0, output);
            return output;
        }
        catch
        {
            var fallback = new List<OperatorScanItem>();
            CollectEnabledOperatorsFromDto(flow, 0, fallback);
            return fallback;
        }
    }

    private static void CollectEnabledOperatorsFromEntity(OperatorFlow flow, int depth, List<OperatorScanItem> output)
    {
        if (depth > MaxSubGraphDepth)
        {
            return;
        }

        var enabledIds = flow.Operators
            .Where(o => o.IsEnabled)
            .Select(o => o.Id)
            .ToHashSet();

        foreach (var op in flow.Operators)
        {
            if (!op.IsEnabled)
            {
                continue;
            }

            var hasConnectedWriteInput = HasConnectedWriteInput(flow, op, enabledIds);
            output.Add(OperatorScanItem.FromEntity(op, hasConnectedWriteInput));
            if (OperatorTypeAliasResolver.Resolve(op.Type) == OperatorType.ForEach &&
                NestedExecutionFlowCatalog.TryResolveForEachSubGraph(op, out var subGraph, out _, out _) &&
                subGraph != null)
            {
                CollectEnabledOperatorsFromEntity(subGraph, depth + 1, output);
            }
        }
    }

    private static void CollectEnabledOperatorsFromDto(OperatorFlowDto flow, int depth, List<OperatorScanItem> output)
    {
        if (depth > MaxSubGraphDepth || flow.Operators == null)
        {
            return;
        }

        var enabledIds = flow.Operators
            .Where(o => o != null && o.IsEnabled)
            .Select(o => o.Id)
            .ToHashSet();

        foreach (var op in flow.Operators)
        {
            if (op == null || !op.IsEnabled)
            {
                continue;
            }

            var hasConnectedWriteInput = HasConnectedWriteInput(flow, op, enabledIds);
            output.Add(OperatorScanItem.FromDto(op, hasConnectedWriteInput));
            if (OperatorTypeAliasResolver.Resolve(op.Type) == OperatorType.ForEach &&
                TryParseSubGraphDto(op, out var subGraph) &&
                subGraph != null)
            {
                CollectEnabledOperatorsFromDto(subGraph, depth + 1, output);
            }
        }
    }

    private static bool HasConnectedWriteInput(OperatorFlow flow, Operator op, HashSet<Guid> enabledIds)
    {
        foreach (var conn in flow.Connections)
        {
            if (conn.TargetOperatorId != op.Id || !enabledIds.Contains(conn.SourceOperatorId))
            {
                continue;
            }

            var targetPort = op.InputPorts.FirstOrDefault(p => p.Id == conn.TargetPortId);
            if (targetPort == null || IsDynamicWriteInputPort(targetPort.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasConnectedWriteInput(OperatorFlowDto flow, OperatorDto op, HashSet<Guid> enabledIds)
    {
        if (flow.Connections == null)
        {
            return false;
        }

        foreach (var conn in flow.Connections)
        {
            if (conn == null || conn.TargetOperatorId != op.Id || !enabledIds.Contains(conn.SourceOperatorId))
            {
                continue;
            }

            var targetPort = op.InputPorts?.FirstOrDefault(p => p.Id == conn.TargetPortId);
            if (targetPort == null || IsDynamicWriteInputPort(targetPort.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDynamicWriteInputPort(string? portName) =>
        string.Equals(portName, "Data", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(portName, "Value", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(portName, "JudgmentValue", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseSubGraphDto(OperatorDto forEachOperator, out OperatorFlowDto? subGraph)
    {
        subGraph = null;
        var param = forEachOperator.Parameters?.FirstOrDefault(item =>
            string.Equals(item.Name, "SubGraph", StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value ?? param?.DefaultValue;
        if (raw == null)
        {
            return false;
        }

        try
        {
            if (raw is OperatorFlowDto direct)
            {
                subGraph = direct;
                return true;
            }

            if (raw is string text && !string.IsNullOrWhiteSpace(text))
            {
                subGraph = JsonSerializer.Deserialize<OperatorFlowDto>(text, FallbackSubGraphJsonOptions);
                return subGraph != null;
            }

            if (raw is JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.String)
                {
                    var nested = element.GetString();
                    if (!string.IsNullOrWhiteSpace(nested))
                    {
                        subGraph = JsonSerializer.Deserialize<OperatorFlowDto>(nested, FallbackSubGraphJsonOptions);
                        return subGraph != null;
                    }
                }
                else if (element.ValueKind == JsonValueKind.Object)
                {
                    subGraph = element.Deserialize<OperatorFlowDto>(FallbackSubGraphJsonOptions);
                    return subGraph != null;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static RuntimeDevicePreflightIssue MapPlcResolverFailure(
        string profileId,
        string address,
        string resolverCode,
        string resolverMessage,
        string? operationOrFunctionCode = null)
    {
        var resourceId = string.IsNullOrWhiteSpace(address) ? profileId : $"{profileId}:{address}";
        return (resolverCode ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "RESOURCE_PLC_PROFILE_NOT_FOUND" => new("PLC", profileId, "PLC_PROFILE_NOT_FOUND", $"缺少本地 PLC Profile '{profileId}'。"),
            "RESOURCE_PLC_PROFILE_AMBIGUOUS" => new("PLC", profileId, "PLC_PROFILE_AMBIGUOUS", $"本地 PLC Profile '{profileId}' 存在重复配置。"),
            "RESOURCE_PLC_PROFILE_DISABLED" => new("PLC", profileId, "PLC_PROFILE_DISABLED", $"PLC Profile '{profileId}' 已被禁用。"),
            "RESOURCE_PLC_PROTOCOL_MISMATCH" => new("PLC", profileId, "PLC_PROTOCOL_MISMATCH", $"PLC Profile '{profileId}' 协议不匹配。"),
            "RESOURCE_PLC_PROTOCOL_INVALID" => new("PLC", profileId, "PLC_PROTOCOL_INVALID", $"PLC Profile '{profileId}' 协议无效。"),
            "RESOURCE_PLC_PROFILE_INVALID" => new("PLC", profileId, "PLC_PROFILE_INVALID", $"PLC Profile '{profileId}' 配置不完整。"),
            "RESOURCE_PLC_ADDRESS_NOT_AUTHORIZED" => new("PLC", resourceId, "PLC_ADDRESS_NOT_ALLOWED", $"PLC Profile '{profileId}' 白名单缺少点位 '{address}'。"),
            "RESOURCE_PLC_ADDRESS_AMBIGUOUS" => new("PLC", resourceId, "PLC_ADDRESS_AMBIGUOUS", $"PLC Profile '{profileId}' 中点位 '{address}' 存在重复定义。"),
            "RESOURCE_PLC_OPERATION_NOT_AUTHORIZED" => new(
                "PLC",
                resourceId,
                string.Equals(operationOrFunctionCode, "Read", StringComparison.OrdinalIgnoreCase)
                    ? "PLC_READ_NOT_ALLOWED"
                    : string.Equals(operationOrFunctionCode, "Write", StringComparison.OrdinalIgnoreCase)
                        ? "PLC_WRITE_NOT_ALLOWED"
                        : "PLC_OPERATION_NOT_ALLOWED",
                string.IsNullOrWhiteSpace(operationOrFunctionCode)
                    ? $"PLC 点位 '{profileId}:{address}' 操作权限不足。"
                    : $"PLC 点位 '{profileId}:{address}' 未授权 '{operationOrFunctionCode}' 操作。"),
            _ => new(
                "PLC",
                resourceId,
                string.IsNullOrWhiteSpace(resolverCode) ? "PLC_PREFLIGHT_FAILED" : resolverCode,
                string.IsNullOrWhiteSpace(resolverMessage) ? $"PLC '{resourceId}' 预检失败。" : resolverMessage)
        };
    }

    private static bool IsProfileLevelFailureCode(string? code)
    {
        return (code ?? string.Empty).Trim().ToUpperInvariant() is
            "RESOURCE_CONFIGURATION_UNAVAILABLE" or
            "RESOURCE_PLC_PROFILE_REQUIRED" or
            "RESOURCE_PLC_PROFILE_NOT_FOUND" or
            "RESOURCE_PLC_PROFILE_AMBIGUOUS" or
            "RESOURCE_PLC_PROFILE_DISABLED" or
            "RESOURCE_PLC_PROTOCOL_MISMATCH" or
            "RESOURCE_PLC_PROTOCOL_INVALID" or
            "RESOURCE_PLC_PROFILE_INVALID";
    }

    private static bool BindingAddressMatches(string? configuredAddress, string requestedAddress, string protocol)
    {
        if (protocol != ExecutionPlcProtocols.ModbusTcp)
        {
            return string.Equals(configuredAddress?.Trim(), requestedAddress.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return int.TryParse(configuredAddress?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var configured) &&
               int.TryParse(requestedAddress.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var requested) &&
               configured is >= 0 and <= ushort.MaxValue &&
               requested is >= 0 and <= ushort.MaxValue &&
               configured == requested;
    }

    private static string NormalizeModbusAddress(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) &&
            numeric is >= 0 and <= ushort.MaxValue)
        {
            return numeric.ToString(CultureInfo.InvariantCulture);
        }

        return trimmed;
    }

    private static string NormalizePlcProtocolOrOriginal(string? value) =>
        TryNormalizePlcProtocol(value, out var normalized) ? normalized : (value ?? string.Empty).Trim();

    private static bool TryNormalizePlcProtocol(string? value, out string protocol)
    {
        protocol = (value ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "S7" or "SIEMENSS7" => ExecutionPlcProtocols.SiemensS7,
            "MC" or "MITSUBISHIMC" => ExecutionPlcProtocols.MitsubishiMc,
            "FINS" or "OMRONFINS" => ExecutionPlcProtocols.OmronFins,
            "MODBUS" or "MODBUSTCP" or "MODBUS_TCP" => ExecutionPlcProtocols.ModbusTcp,
            _ => string.Empty
        };
        return protocol.Length > 0;
    }

    private static bool TryNormalizeModbusFunction(string? value, out string functionCode)
    {
        functionCode = (value ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "READCOILS" => "ReadCoils",
            "READDISCRETEINPUTS" => "ReadDiscreteInputs",
            "READHOLDING" => "ReadHolding",
            "READINPUTREGISTERS" => "ReadInputRegisters",
            "WRITESINGLE" => "WriteSingle",
            "WRITEMULTIPLE" => "WriteMultiple",
            _ => string.Empty
        };
        return functionCode.Length > 0;
    }

    private static bool IsModbusWrite(string functionCode) =>
        functionCode.Equals("WriteSingle", StringComparison.OrdinalIgnoreCase) ||
        functionCode.Equals("WriteMultiple", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeOptionValue(string? value, string fallback)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        var separatorIndex = trimmed.IndexOf('|', StringComparison.Ordinal);
        return separatorIndex >= 0 ? trimmed[..separatorIndex].Trim() : trimmed;
    }

    private static string? NormalizeScalar(object? value) =>
        NormalizeScalarCore(value, trimWhitespace: true);

    private static string? NormalizeScalarPreservingWhitespace(object? value) =>
        NormalizeScalarCore(value, trimWhitespace: false);

    private static string? NormalizeScalarCore(object? value, bool trimWhitespace)
    {
        return value switch
        {
            null => null,
            string text when string.IsNullOrWhiteSpace(text) => null,
            string text => trimWhitespace ? text.Trim() : text,
            JsonElement { ValueKind: JsonValueKind.String } element when string.IsNullOrWhiteSpace(element.GetString()) => null,
            JsonElement { ValueKind: JsonValueKind.String } element => trimWhitespace ? element.GetString()?.Trim() : element.GetString(),
            JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } element => element.ToString(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            IFormattable formattable => trimWhitespace
                ? formattable.ToString(null, CultureInfo.InvariantCulture)?.Trim()
                : formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => trimWhitespace ? value.ToString()?.Trim() : value.ToString()
        };
    }

    private readonly struct OperatorScanItem
    {
        private readonly IReadOnlyList<(string Name, object? Value, object? DefaultValue)> _parameters;

        private OperatorScanItem(
            OperatorType type,
            string displayName,
            IReadOnlyList<(string Name, object? Value, object? DefaultValue)> parameters,
            bool hasConnectedWriteInput)
        {
            Type = type;
            DisplayName = displayName;
            _parameters = parameters;
            HasConnectedWriteInput = hasConnectedWriteInput;
        }

        public OperatorType Type { get; }

        public string DisplayName { get; }

        public bool HasConnectedWriteInput { get; }

        public static OperatorScanItem FromEntity(Operator op, bool hasConnectedWriteInput)
        {
            var displayName = string.IsNullOrWhiteSpace(op.Name) ? op.Id.ToString("N") : op.Name.Trim();
            var parameters = op.Parameters
                .Select(p => (p.Name, p.GetValue(), p.DefaultValue))
                .ToArray();
            return new OperatorScanItem(op.Type, displayName, parameters, hasConnectedWriteInput);
        }

        public static OperatorScanItem FromDto(OperatorDto op, bool hasConnectedWriteInput)
        {
            var displayName = string.IsNullOrWhiteSpace(op.Name) ? op.Id.ToString("N") : op.Name.Trim();
            var parameters = (op.Parameters ?? [])
                .Select(p => (p.Name, p.Value, p.DefaultValue))
                .ToArray();
            return new OperatorScanItem(op.Type, displayName, parameters, hasConnectedWriteInput);
        }

        public string? GetParameterString(params string[] candidateNames) =>
            GetParameterStringCore(trimWhitespace: true, candidateNames);

        public string? GetRawParameterString(params string[] candidateNames) =>
            GetParameterStringCore(trimWhitespace: false, candidateNames);

        private string? GetParameterStringCore(bool trimWhitespace, params string[] candidateNames)
        {
            foreach (var name in candidateNames)
            {
                foreach (var param in _parameters)
                {
                    if (!string.Equals(param.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var current = trimWhitespace
                        ? NormalizeScalar(param.Value)
                        : NormalizeScalarPreservingWhitespace(param.Value);
                    if (!string.IsNullOrWhiteSpace(current))
                    {
                        return current;
                    }

                    var fallback = trimWhitespace
                        ? NormalizeScalar(param.DefaultValue)
                        : NormalizeScalarPreservingWhitespace(param.DefaultValue);
                    if (!string.IsNullOrWhiteSpace(fallback))
                    {
                        return fallback;
                    }
                }
            }

            return null;
        }
    }

    private sealed class ProfileProtocolKeyComparer : IEqualityComparer<(string ProfileId, string Protocol)>
    {
        public bool Equals((string ProfileId, string Protocol) x, (string ProfileId, string Protocol) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.ProfileId, y.ProfileId) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Protocol, y.Protocol);

        public int GetHashCode((string ProfileId, string Protocol) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ProfileId ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Protocol ?? string.Empty));
    }

    private sealed class AddressFunctionKeyComparer : IEqualityComparer<(string Address, string FunctionCode)>
    {
        public bool Equals((string Address, string FunctionCode) x, (string Address, string FunctionCode) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Address, y.Address) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.FunctionCode, y.FunctionCode);

        public int GetHashCode((string Address, string FunctionCode) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Address ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FunctionCode ?? string.Empty));
    }
}
