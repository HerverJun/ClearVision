using System.Globalization;
using System.Net;
using System.Text;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI.Runtime;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Production resource broker preflight. Validates server-issued resource
/// fingerprints and rejects unsafe paths or unbound device/network targets
/// before an operator executor is selected.
/// </summary>
public sealed class ServerExecutionResourceAuthority : IExecutionResourceAuthority
{
    private static readonly HashSet<OperatorType> CalibrationWriters =
    [
        OperatorType.CameraCalibration,
        OperatorType.FisheyeCalibration,
        OperatorType.StereoCalibration,
        OperatorType.NPointCalibration,
        OperatorType.TranslationRotationCalibration,
        OperatorType.HandEyeCalibration
    ];

    private static readonly string[] AnomalyTrainingCatalogTypes =
    [
        "anomaly_detection",
        "anomaly_feature_bank",
        "feature_bank"
    ];

    private const ExecutionSideEffect GovernedDraftCapabilities =
        ExecutionSideEffect.FileWrite |
        ExecutionSideEffect.NetworkRead |
        ExecutionSideEffect.NetworkWrite |
        ExecutionSideEffect.DeviceRead |
        ExecutionSideEffect.DeviceWrite;

    private const ExecutionSideEffect WriteCapabilities =
        ExecutionSideEffect.FileWrite |
        ExecutionSideEffect.NetworkWrite |
        ExecutionSideEffect.DeviceWrite;

    private readonly IConfigurationService? _configurationService;
    private readonly IExecutionResourceProfileResolver _resourceProfileResolver;

    public ServerExecutionResourceAuthority(IConfigurationService? configurationService)
        : this(configurationService, new ServerExecutionResourceProfileResolver(configurationService))
    {
    }

    public ServerExecutionResourceAuthority(
        IConfigurationService? configurationService,
        IExecutionResourceProfileResolver resourceProfileResolver)
    {
        _configurationService = configurationService;
        _resourceProfileResolver = resourceProfileResolver ??
            throw new ArgumentNullException(nameof(resourceProfileResolver));
    }

    public ExecutionResourceAuthorityResult Validate(ExecutionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var isDraftPreviewNetworkRead =
            snapshot.Source == ExecutionSnapshotSource.Draft &&
            snapshot.RunMode is ExecutionRunMode.Preview or ExecutionRunMode.Debug &&
            snapshot.ExternalCapabilities == ExecutionSideEffect.None &&
            (snapshot.CapabilityManifest.Capabilities & ExecutionSideEffect.NetworkRead) != ExecutionSideEffect.None &&
            (snapshot.CapabilityManifest.Capabilities & WriteCapabilities) == ExecutionSideEffect.None;

        if (snapshot.Source == ExecutionSnapshotSource.SandboxDraft &&
            snapshot.ExternalCapabilities == ExecutionSideEffect.None)
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        if (snapshot.Source == ExecutionSnapshotSource.Draft &&
            snapshot.ExternalCapabilities == ExecutionSideEffect.None &&
            (snapshot.CapabilityManifest.Capabilities & GovernedDraftCapabilities) == ExecutionSideEffect.None)
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        var flow = snapshot.CreateExecutionFlow();
        if (!isDraftPreviewNetworkRead)
        {
            var manifestCheck = ValidateManifest(snapshot, flow);
            if (!manifestCheck.Allowed)
            {
                return manifestCheck;
            }
        }

        AppConfig config;
        try
        {
            if (_configurationService == null)
            {
                return ExecutionResourceAuthorityResult.Reject(
                    "RESOURCE_CONFIGURATION_UNAVAILABLE",
                    "Authoritative resource configuration is unavailable.");
            }

            config = _configurationService.GetCurrent();
            config.Normalize();
        }
        catch
        {
            return ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_CONFIGURATION_UNAVAILABLE",
                "Authoritative resource configuration is unavailable.");
        }

        if (snapshot.ExternalCapabilities.HasFlag(ExecutionSideEffect.DeviceRead))
        {
            var cameraResult = ValidateExternalCamera(snapshot, config);
            if (!cameraResult.Allowed)
            {
                return cameraResult;
            }
        }

        var approvedRoots = BuildApprovedRoots(snapshot, config);
        var allowInteractiveLocalReadPaths = snapshot.Source == ExecutionSnapshotSource.PersistedProject;
        foreach (var @operator in NestedExecutionFlowCatalog.EnumerateEnabledOperators(flow))
        {
            var resolvedType = OperatorTypeAliasResolver.Resolve(@operator.Type);
            if (resolvedType is OperatorType.HttpRequest or
                OperatorType.SiemensS7Communication or
                OperatorType.MitsubishiMcCommunication or
                OperatorType.OmronFinsCommunication or
                OperatorType.ModbusCommunication or
                OperatorType.TcpCommunication or
                OperatorType.SerialCommunication)
            {
                if (HasDuplicateCaseInsensitiveParameter(@operator, out var duplicateParam))
                {
                    return ExecutionResourceAuthorityResult.Reject(
                        "RESOURCE_DUPLICATE_PARAMETER_CONFLICT",
                        $"Communication operator '{@operator.Name}' ({resolvedType}) contains duplicate case-insensitive parameter '{duplicateParam}'.");
                }
            }

            var result = ValidateOperator(
                @operator,
                config,
                approvedRoots,
                _resourceProfileResolver,
                isDraftPreviewNetworkRead,
                allowInteractiveLocalReadPaths);
            if (!result.Allowed)
            {
                return result;
            }
        }

        return ExecutionResourceAuthorityResult.Allow();
    }

    private static ExecutionResourceAuthorityResult ValidateManifest(ExecutionSnapshot snapshot, OperatorFlow flow)
    {
        var authorityName = snapshot.Source switch
        {
            ExecutionSnapshotSource.RuntimePackage => "RuntimePackage",
            ExecutionSnapshotSource.Draft => "Draft",
            _ => "StoredProject"
        };
        var seed = snapshot.ResourceBindings
            .Where(pair =>
                !pair.Key.StartsWith("Resource:", StringComparison.Ordinal) &&
                !pair.Key.StartsWith("ExternalResource:", StringComparison.Ordinal) &&
                !pair.Key.Equals("ResourceManifestHash", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        ExecutionExternalResourceManifest? externalResources = null;
        if (snapshot.ExternalCapabilities.HasFlag(ExecutionSideEffect.DeviceRead))
        {
            if (!snapshot.ResourceBindings.TryGetValue("CameraBindingId", out var cameraBindingId) ||
                string.IsNullOrWhiteSpace(cameraBindingId))
            {
                return ExecutionResourceAuthorityResult.Reject(
                    "RESOURCE_EXTERNAL_CAMERA_BINDING_REQUIRED",
                    "External camera acquisition requires a server-issued CameraBindingId.");
            }

            externalResources = new ExecutionExternalResourceManifest(cameraBindingId);
        }

        var expected = ExecutionResourceBindingManifest.Build(
            flow,
            authorityName,
            seed,
            externalResources);
        var actualResourceBindings = snapshot.ResourceBindings
            .Where(pair =>
                pair.Key.StartsWith("Resource:", StringComparison.Ordinal) ||
                pair.Key.StartsWith("ExternalResource:", StringComparison.Ordinal) ||
                pair.Key.Equals("ResourceManifestHash", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var expectedResourceBindings = expected
            .Where(pair =>
                pair.Key.StartsWith("Resource:", StringComparison.Ordinal) ||
                pair.Key.StartsWith("ExternalResource:", StringComparison.Ordinal) ||
                pair.Key.Equals("ResourceManifestHash", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        if (actualResourceBindings.Count != expectedResourceBindings.Count ||
            expectedResourceBindings.Any(pair =>
                !actualResourceBindings.TryGetValue(pair.Key, out var value) ||
                !string.Equals(pair.Value, value, StringComparison.Ordinal)))
        {
            return ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_BINDING_MANIFEST_INVALID",
                "Execution resources are missing a matching server-issued manifest.");
        }

        return ExecutionResourceAuthorityResult.Allow();
    }

    private static ExecutionResourceAuthorityResult ValidateExternalCamera(
        ExecutionSnapshot snapshot,
        AppConfig config)
    {
        var bindingId = snapshot.ResourceBindings["CameraBindingId"];
        var binding = config.Cameras.FirstOrDefault(item =>
            item.IsEnabled && string.Equals(item.Id, bindingId, StringComparison.OrdinalIgnoreCase));
        return binding != null && !string.IsNullOrWhiteSpace(binding.SerialNumber)
            ? ExecutionResourceAuthorityResult.Allow()
            : ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_EXTERNAL_CAMERA_BINDING_INVALID",
                "CameraBindingId must reference an enabled server camera binding.");
    }

    private static ExecutionResourceAuthorityResult ValidateOperator(
        Operator @operator,
        AppConfig config,
        IReadOnlyList<string> approvedRoots,
        IExecutionResourceProfileResolver resourceProfileResolver,
        bool skipLocalPathValidation,
        bool allowInteractiveLocalReadPaths)
    {
        if (@operator.Type == OperatorType.ModbusRtuCommunication ||
            (@operator.Type == OperatorType.ModbusCommunication &&
             ExecutionResourceBindingManifest.UsesModbusRtuAuthority(@operator)))
        {
            return ExecutionResourceAuthorityResult.Reject(
                "MODBUS_RTU_UNSUPPORTED",
                "Modbus RTU is a retired compatibility type and is not supported by this package operator.");
        }

        if (!skipLocalPathValidation)
        {
            foreach (var pathField in ExecutionResourceBindingManifest.AuthorityFieldNames(@operator)
                         .Where(ExecutionResourceBindingManifest.IsPathFieldName))
            {
                if (@operator.Type == OperatorType.ImageAcquisition &&
                    string.Equals(pathField, "FilePath", StringComparison.OrdinalIgnoreCase) &&
                    IsCameraSourceType(@operator))
                {
                    continue;
                }

                var path = Read(@operator, pathField);
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                var requiresApprovedRoot =
                    !allowInteractiveLocalReadPaths ||
                    ExecutionResourceBindingManifest.IsWritePathField(@operator, pathField);
                var valid = requiresApprovedRoot
                    ? CanonicalPathSafety.TryValidateWithinRoots(
                        path,
                        approvedRoots,
                        out _,
                        out var code,
                        out var message)
                    : CanonicalPathSafety.TryValidateLocalInteractivePath(
                        path,
                        out _,
                        out code,
                        out message);
                if (!valid)
                {
                    return ExecutionResourceAuthorityResult.Reject(code, $"{@operator.Type}.{pathField}: {message}");
                }
            }
        }

        if (CalibrationWriters.Contains(@operator.Type))
        {
            var calibrationAssetId = Read(@operator, "CalibrationAssetId");
            if (string.IsNullOrWhiteSpace(calibrationAssetId))
            {
                return ExecutionResourceAuthorityResult.Reject(
                    "RESOURCE_CALIBRATION_ASSET_REQUIRED",
                    "Calibration writes must target a project calibration asset.");
            }
        }

        return @operator.Type switch
        {
            OperatorType.ImageAcquisition => ValidateImageAcquisition(@operator, config),
            OperatorType.AnomalyDetection => ValidateAnomalyDetection(@operator, approvedRoots, skipLocalPathValidation),
            OperatorType.HttpRequest => ValidateHttp(@operator),
            OperatorType.DatabaseWrite => ValidateDatabase(@operator, resourceProfileResolver),
            OperatorType.SerialCommunication => ValidateSerial(@operator, resourceProfileResolver),
            OperatorType.TcpCommunication => ValidateTcp(@operator, resourceProfileResolver),
            OperatorType.ModbusCommunication or
            OperatorType.SiemensS7Communication or
            OperatorType.MitsubishiMcCommunication or
            OperatorType.OmronFinsCommunication => ValidatePlc(@operator, resourceProfileResolver),
            _ => ExecutionResourceAuthorityResult.Allow()
        };
    }

    private static ExecutionResourceAuthorityResult ValidateAnomalyDetection(
        Operator @operator,
        IReadOnlyList<string> approvedRoots,
        bool skipLocalPathValidation)
    {
        if (skipLocalPathValidation)
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        var rawMode = Read(@operator, "Mode");
        var separator = rawMode.IndexOf('|', StringComparison.Ordinal);
        var normalizedMode = separator > 0 ? rawMode[..separator].Trim() : rawMode;
        if (!string.Equals(normalizedMode, "train", StringComparison.OrdinalIgnoreCase))
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        // Explicit SaveFeatureBankPath / FeatureBankPath are already validated as write paths in the loop above.
        if (!string.IsNullOrWhiteSpace(Read(@operator, "SaveFeatureBankPath")) ||
            !string.IsNullOrWhiteSpace(Read(@operator, "FeatureBankPath")))
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        var modelId = Read(@operator, "ModelId");
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        var catalogPath = Read(@operator, "ModelCatalogPath");
        if (!ModelCatalog.TryResolve(
                modelId,
                catalogPath,
                AnomalyTrainingCatalogTypes,
                out var resolved,
                out var resolveError) ||
            resolved == null)
        {
            return ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_PATH_INVALID",
                $"{@operator.Type}.ModelId: {resolveError ?? "Unable to resolve training destination from model catalog."}");
        }

        if (!CanonicalPathSafety.TryValidateWithinRoots(
                resolved.ArtifactPath,
                approvedRoots,
                out _,
                out var code,
                out var message))
        {
            return ExecutionResourceAuthorityResult.Reject(code, $"{@operator.Type}.ModelId: {message}");
        }

        return ExecutionResourceAuthorityResult.Allow();
    }

    private static ExecutionResourceAuthorityResult ValidateImageAcquisition(Operator @operator, AppConfig config)
    {
        if (!IsCameraSourceType(@operator))
        {
            return ExecutionResourceAuthorityResult.Allow();
        }

        var bindingId = Read(@operator, "CameraId");
        var binding = config.Cameras.FirstOrDefault(item =>
            item.IsEnabled && string.Equals(item.Id, bindingId, StringComparison.OrdinalIgnoreCase));
        return binding != null && !string.IsNullOrWhiteSpace(binding.SerialNumber)
            ? ExecutionResourceAuthorityResult.Allow()
            : ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_CAMERA_BINDING_REQUIRED",
                "CameraId must reference an enabled server camera binding.");
    }

    private static bool IsCameraSourceType(Operator @operator)
    {
        var raw = Read(@operator, "SourceType");
        var separator = raw.IndexOf('|', StringComparison.Ordinal);
        if (separator > 0)
        {
            raw = raw[..separator].Trim();
        }

        return string.Equals(raw, "Camera", StringComparison.OrdinalIgnoreCase);
    }

    private static ExecutionResourceAuthorityResult ValidateTcp(
        Operator @operator,
        IExecutionResourceProfileResolver resourceProfileResolver)
    {
        var profileId = Read(@operator, "ProfileId");
        var rawOperation = Read(@operator, "Operation");
        string operation;
        if (string.IsNullOrWhiteSpace(rawOperation))
        {
            operation = TcpCommunicationProfile.OperationSendAndReceive;
        }
        else
        {
            var sep = rawOperation.IndexOf('|', StringComparison.Ordinal);
            operation = sep > 0 ? rawOperation[..sep].Trim() : rawOperation;
        }

        return ToAuthority(resourceProfileResolver.ResolveTcp(profileId, operation));
    }

    private static ExecutionResourceAuthorityResult ValidateDatabase(
        Operator @operator,
        IExecutionResourceProfileResolver resourceProfileResolver)
    {
        var profileId = Read(@operator, "ProfileId");
        var tableName = Read(@operator, "TableName");
        return ToAuthority(resourceProfileResolver.ResolveDatabase(profileId, tableName));
    }

    private static ExecutionResourceAuthorityResult ValidateSerial(
        Operator @operator,
        IExecutionResourceProfileResolver resourceProfileResolver)
    {
        var profileId = Read(@operator, "ProfileId");
        return ToAuthority(resourceProfileResolver.ResolveSerial(profileId));
    }

    private static ExecutionResourceAuthorityResult ValidatePlc(
        Operator @operator,
        IExecutionResourceProfileResolver resourceProfileResolver)
    {
        var profileId = Read(@operator, "ProfileId");
        var protocol = @operator.Type switch
        {
            OperatorType.SiemensS7Communication => ExecutionPlcProtocols.SiemensS7,
            OperatorType.MitsubishiMcCommunication => ExecutionPlcProtocols.MitsubishiMc,
            OperatorType.OmronFinsCommunication => ExecutionPlcProtocols.OmronFins,
            _ => ExecutionPlcProtocols.ModbusTcp
        };
        var isModbus = @operator.Type == OperatorType.ModbusCommunication;
        var address = isModbus ? Read(@operator, "RegisterAddress") : Read(@operator, "Address");
        var operation = ServerExecutionResourceProfileResolver.StripEnumLabel(
            isModbus ? Read(@operator, "FunctionCode") : Read(@operator, "Operation")).Trim();
        var countName = isModbus ? "RegisterCount" : "Length";
        _ = int.TryParse(Read(@operator, countName), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count);

        var isSingleElementWrite =
            operation.Equals("Write", StringComparison.OrdinalIgnoreCase) ||
            operation.Equals("WriteSingle", StringComparison.OrdinalIgnoreCase);

        if (isModbus && operation.Equals("WriteMultiple", StringComparison.OrdinalIgnoreCase))
        {
            // 先按 1 元素解析绑定以获知真实 DataType 与 MaxElementCount（避免将含逗号的 String 载荷误拆）
            var resolution = resourceProfileResolver.ResolvePlc(
                profileId,
                new PlcExecutionResourceRequest(protocol, address, operation, 1));
            if (!resolution.Resolved || resolution.Resource == null)
            {
                return ExecutionResourceAuthorityResult.Reject(resolution.Code, resolution.Message);
            }

            var writeValue = Read(@operator, "WriteValue");
            var requiredWireUnits = ComputeModbusWriteMultipleWireUnits(resolution.Resource.DataType, writeValue);
            if (requiredWireUnits > resolution.Resource.MaxElementCount)
            {
                return ExecutionResourceAuthorityResult.Reject(
                    "RESOURCE_PLC_COUNT_NOT_AUTHORIZED",
                    "The requested PLC element count is not authorized.");
            }

            return ExecutionResourceAuthorityResult.Allow();
        }

        count = isSingleElementWrite ? 1 : Math.Max(1, count);
        return ToAuthority(resourceProfileResolver.ResolvePlc(
            profileId,
            new PlcExecutionResourceRequest(protocol, address, operation, count)));
    }

    private static int ComputeModbusWriteMultipleWireUnits(string dataType, string writeValue)
    {
        if (string.IsNullOrWhiteSpace(writeValue))
        {
            return 1;
        }

        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(dataType);
        if (normalizedType == "String")
        {
            return Math.Max(1, (Encoding.ASCII.GetByteCount(writeValue) + 1) / 2);
        }

        var elementCount = Math.Max(1, writeValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length);
        if (normalizedType is "Bool" or "Bit")
        {
            return elementCount;
        }

        var registersPerElement = normalizedType switch
        {
            "DWord" or "Int32" or "Float" => 2,
            "LWord" or "Int64" or "Double" => 4,
            _ => 1
        };
        return checked(elementCount * registersPerElement);
    }

    private static ExecutionResourceAuthorityResult ToAuthority<TResource>(
        ExecutionResourceProfileResolution<TResource> resolution)
        where TResource : class =>
        resolution.Resolved && resolution.Resource != null
            ? ExecutionResourceAuthorityResult.Allow()
            : ExecutionResourceAuthorityResult.Reject(resolution.Code, resolution.Message);

    private static ExecutionResourceAuthorityResult ValidateHttp(Operator @operator)
    {
        var value = Read(@operator, "Url");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Port is < 1 or > 65535)
        {
            return ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_HTTP_DESTINATION_INVALID",
                "HTTP destination requires an absolute http/https URI with a valid host and port.");
        }

        if (IPAddress.TryParse(uri.DnsSafeHost, out var address) && IsForbiddenAddress(address))
        {
            return ExecutionResourceAuthorityResult.Reject(
                "RESOURCE_HTTP_CIDR_FORBIDDEN",
                "HTTP destination cannot use loopback, link-local, multicast, or unspecified CIDRs.");
        }

        return ExecutionResourceAuthorityResult.Allow();
    }

    internal static bool IsForbiddenAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.None) || address.Equals(IPAddress.IPv6None) || address.IsIPv6Multicast)
        {
            return true;
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var ipv4 = address.GetAddressBytes();
            return ipv4[0] == 0 || ipv4[0] == 127 || ipv4[0] >= 224 || (ipv4[0] == 169 && ipv4[1] == 254);
        }

        var bytes = address.GetAddressBytes();
        var isUniqueLocal = (bytes[0] & 0xFE) == 0xFC;
        var isNat64WellKnown = bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B &&
                               bytes[4] == 0 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] == 0 &&
                               bytes[8] == 0 && bytes[9] == 0 && bytes[10] == 0 && bytes[11] == 0;
        var isTeredo = bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00;
        var is6To4 = bytes[0] == 0x20 && bytes[1] == 0x02;
        return address.IsIPv6LinkLocal ||
               address.IsIPv6SiteLocal ||
               isUniqueLocal ||
               isNat64WellKnown ||
               isTeredo ||
               is6To4 ||
               bytes.All(value => value == 0);
    }

    private static IReadOnlyList<string> BuildApprovedRoots(ExecutionSnapshot snapshot, AppConfig config)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(config.Storage.ImageSavePath))
        {
            roots.Add(config.Storage.ImageSavePath);
        }

        roots.Add(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory,
            "App_Data",
            "ProjectAssets",
            snapshot.ProjectId.ToString("N")));
        if (snapshot.ResourceBindings.TryGetValue("PackageRoot", out var packageRoot) &&
            !string.IsNullOrWhiteSpace(packageRoot))
        {
            roots.Add(packageRoot);
        }

        return roots;
    }

    private static bool HasDuplicateCaseInsensitiveParameter(Operator @operator, out string duplicateName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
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

    private static string Read(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))?.GetValue()?.ToString()?.Trim() ?? string.Empty;
}
