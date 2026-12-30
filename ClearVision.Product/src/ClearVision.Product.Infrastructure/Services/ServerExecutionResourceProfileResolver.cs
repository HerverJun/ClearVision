using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Resolves execution targets exclusively from the unified AppConfig.ExecutionResources profiles.
/// </summary>
public sealed class ServerExecutionResourceProfileResolver : IExecutionResourceProfileResolver
{
    private readonly IConfigurationService? _configurationService;

    public ServerExecutionResourceProfileResolver(IConfigurationService? configurationService)
    {
        _configurationService = configurationService;
    }

    public ExecutionResourceProfileResolution<ResolvedDatabaseExecutionResource> ResolveDatabase(
        string profileId,
        string requestedTableName)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_DATABASE_PROFILE_REQUIRED",
                "Database execution requires a server database profile id.");
        }

        if (!TryGetConfiguration(out var config))
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_CONFIGURATION_UNAVAILABLE",
                "Authoritative database resource configuration is unavailable.");
        }

        var normalizedId = profileId.Trim();
        var matches = config.ExecutionResources.DatabaseProfiles
            .Where(profile => string.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (matches.Length == 0)
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_DATABASE_PROFILE_NOT_FOUND",
                "The requested server database profile does not exist.");
        }

        if (matches.Length > 1)
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_DATABASE_PROFILE_AMBIGUOUS",
                "The requested server database profile id is ambiguous.");
        }

        var profile = matches[0];
        if (!profile.Enabled)
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_DATABASE_PROFILE_DISABLED",
                "The requested server database profile is disabled.");
        }

        if (string.IsNullOrWhiteSpace(profile.ConnectionString) ||
            !IsSupportedDatabaseType(profile.DbType) ||
            profile.AllowedTableNames.Count == 0)
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_DATABASE_PROFILE_INVALID",
                "The requested server database profile is incomplete.");
        }

        var authorizedTableName = profile.AllowedTableNames.FirstOrDefault(tableName =>
            string.Equals(tableName, requestedTableName, StringComparison.OrdinalIgnoreCase));
        if (authorizedTableName == null)
        {
            return Reject<ResolvedDatabaseExecutionResource>(
                "RESOURCE_DATABASE_TABLE_NOT_AUTHORIZED",
                "The referenced server database profile does not authorize the requested table.");
        }

        return ExecutionResourceProfileResolution<ResolvedDatabaseExecutionResource>.Allow(
            new ResolvedDatabaseExecutionResource(
                profile.Id,
                profile.DbType,
                profile.ConnectionString,
                authorizedTableName));
    }

    public ExecutionResourceProfileResolution<ResolvedSerialExecutionResource> ResolveSerial(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return Reject<ResolvedSerialExecutionResource>(
                "RESOURCE_SERIAL_PROFILE_REQUIRED",
                "Serial execution requires a server serial profile id.");
        }

        if (!TryGetConfiguration(out var config))
        {
            return Reject<ResolvedSerialExecutionResource>(
                "RESOURCE_CONFIGURATION_UNAVAILABLE",
                "Authoritative serial resource configuration is unavailable.");
        }

        var normalizedId = profileId.Trim();
        var matches = config.ExecutionResources.SerialProfiles
            .Where(profile => string.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (matches.Length == 0)
        {
            return Reject<ResolvedSerialExecutionResource>(
                "RESOURCE_SERIAL_PROFILE_NOT_FOUND",
                "The requested server serial profile does not exist.");
        }

        if (matches.Length > 1)
        {
            return Reject<ResolvedSerialExecutionResource>(
                "RESOURCE_SERIAL_PROFILE_AMBIGUOUS",
                "The requested server serial profile id is ambiguous.");
        }

        var profile = matches[0];
        if (!profile.Enabled)
        {
            return Reject<ResolvedSerialExecutionResource>(
                "RESOURCE_SERIAL_PROFILE_DISABLED",
                "The requested server serial profile is disabled.");
        }

        if (!IsValidSerialProfile(profile))
        {
            return Reject<ResolvedSerialExecutionResource>(
                "RESOURCE_SERIAL_PROFILE_INVALID",
                "The requested server serial profile is incomplete.");
        }

        return ExecutionResourceProfileResolution<ResolvedSerialExecutionResource>.Allow(
            new ResolvedSerialExecutionResource(
                profile.Id,
                string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name,
                profile.PortName,
                profile.BaudRate,
                profile.DataBits,
                profile.StopBits,
                profile.Parity));
    }

    public ExecutionResourceProfileResolution<ResolvedTcpExecutionResource> ResolveTcp(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_TCP_PROFILE_REQUIRED",
                "TCP execution requires a server TCP profile id.");
        }

        if (!TryGetConfiguration(out var config))
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_CONFIGURATION_UNAVAILABLE",
                "Authoritative TCP resource configuration is unavailable.");
        }

        var normalizedId = profileId.Trim();
        var matches = config.ExecutionResources.TcpProfiles
            .Where(profile => string.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (matches.Length == 0)
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_TCP_PROFILE_NOT_FOUND",
                "The requested server TCP profile does not exist.");
        }

        if (matches.Length > 1)
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_TCP_PROFILE_AMBIGUOUS",
                "The requested server TCP profile id is ambiguous.");
        }

        var profile = matches[0];
        if (!profile.Enabled)
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_TCP_PROFILE_DISABLED",
                "The requested server TCP profile is disabled.");
        }

        var validation = TcpCommunicationConfigValidator.ValidateProfileForOperation(profile);
        if (!validation.IsValid)
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_TCP_PROFILE_INVALID",
                validation.Errors.FirstOrDefault()?.Message ?? "The requested server TCP profile is invalid.");
        }

        return ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Allow(
            new ResolvedTcpExecutionResource(profile.Id, profile.CloneNormalized()));
    }

    public ExecutionResourceProfileResolution<ResolvedTcpExecutionResource> ResolveTcp(
        string profileId,
        string? requestedOperation)
    {
        var resolution = ResolveTcp(profileId);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return resolution;
        }

        if (!string.IsNullOrWhiteSpace(requestedOperation) &&
            !resolution.Resource.Profile.IsOperationAllowed(requestedOperation))
        {
            return Reject<ResolvedTcpExecutionResource>(
                "RESOURCE_TCP_OPERATION_NOT_AUTHORIZED",
                $"The requested TCP operation '{requestedOperation.Trim()}' is not authorized by the server profile.");
        }

        return resolution;
    }

    public ExecutionResourceProfileResolution<ResolvedPlcEndpoint> ResolvePlcEndpoint(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_PLC_PROFILE_REQUIRED",
                "PLC execution requires a server PLC profile id.");
        }

        if (!TryGetConfiguration(out var config))
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_CONFIGURATION_UNAVAILABLE",
                "Authoritative PLC resource configuration is unavailable.");
        }

        var normalizedId = profileId.Trim();
        var matches = config.ExecutionResources.PlcProfiles
            .Where(profile => string.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (matches.Length == 0)
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_PLC_PROFILE_NOT_FOUND",
                "The requested server PLC profile does not exist.");
        }

        if (matches.Length > 1)
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_PLC_PROFILE_AMBIGUOUS",
                "The requested server PLC profile id is ambiguous.");
        }

        var profile = matches[0];
        if (!profile.Enabled)
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_PLC_PROFILE_DISABLED",
                "The requested server PLC profile is disabled.");
        }

        if (!TryNormalizePlcProtocol(profile.Protocol, out var protocol))
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_PLC_PROTOCOL_INVALID",
                "PLC profile has an unsupported protocol.");
        }

        if (string.IsNullOrWhiteSpace(profile.Host) || profile.Port is < 1 or > 65535)
        {
            return Reject<ResolvedPlcEndpoint>(
                "RESOURCE_PLC_PROFILE_INVALID",
                "PLC profile host or port is invalid.");
        }

        TryNormalizeS7CpuType(profile.CpuType, out var cpuType);
        return ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Allow(
            new ResolvedPlcEndpoint(
                profile.Id,
                string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name,
                protocol,
                profile.Host,
                profile.Port,
                protocol == ExecutionPlcProtocols.SiemensS7 ? cpuType : string.Empty,
                protocol == ExecutionPlcProtocols.SiemensS7 ? profile.Rack : 0,
                protocol == ExecutionPlcProtocols.SiemensS7 ? profile.Slot : 0,
                protocol == ExecutionPlcProtocols.ModbusTcp ? profile.UnitId : 0,
                PlcExecutionResourceProfile.NormalizeByteOrder(profile.ByteOrder),
                profile.HeartbeatAddress,
                profile.HeartbeatIntervalMs));
    }

    public ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> ResolvePlc(
        string profileId,
        PlcExecutionResourceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROFILE_REQUIRED",
                "PLC execution requires a server PLC profile id.");
        }

        if (!TryNormalizePlcProtocol(request.Protocol, out var requestedProtocol))
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROTOCOL_INVALID",
                "PLC execution requires a supported server protocol binding.");
        }

        if (request.ElementCount < 1)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_COUNT_NOT_AUTHORIZED",
                "The requested PLC element count is not authorized.");
        }

        if (!TryGetConfiguration(out var config))
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_CONFIGURATION_UNAVAILABLE",
                "Authoritative PLC resource configuration is unavailable.");
        }

        var normalizedProfileId = profileId.Trim();
        var matches = config.ExecutionResources.PlcProfiles
            .Where(profile => string.Equals(profile.Id, normalizedProfileId, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();

        if (matches.Length == 0)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROFILE_NOT_FOUND",
                "The requested server PLC profile does not exist.");
        }

        if (matches.Length > 1)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROFILE_AMBIGUOUS",
                "The requested server PLC profile id is ambiguous.");
        }

        return ResolveProfile(matches[0], requestedProtocol, request);
    }

    private bool TryGetConfiguration(out AppConfig config)
    {
        config = null!;
        try
        {
            if (_configurationService == null)
            {
                return false;
            }

            config = _configurationService.GetCurrent();
            config.Normalize();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> ResolveProfile(
        PlcExecutionResourceProfile profile,
        string requestedProtocol,
        PlcExecutionResourceRequest request)
    {
        if (!profile.Enabled)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROFILE_DISABLED",
                "The requested server PLC profile is disabled.");
        }

        if (!TryNormalizePlcProtocol(profile.Protocol, out var profileProtocol) ||
            !string.Equals(profileProtocol, requestedProtocol, StringComparison.Ordinal))
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROTOCOL_MISMATCH",
                "The requested PLC protocol does not match the server profile.");
        }

        if (string.IsNullOrWhiteSpace(profile.Host) ||
            profile.Port is < 1 or > 65535 ||
            profile.Bindings.Count == 0)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROFILE_INVALID",
                "The requested server PLC profile is incomplete.");
        }

        var cpuType = string.Empty;
        if (profileProtocol == ExecutionPlcProtocols.SiemensS7)
        {
            if (!TryNormalizeS7CpuType(profile.CpuType, out cpuType) ||
                profile.Rack is < 0 or > 15 ||
                profile.Slot is < 0 or > 31)
            {
                return Reject<ResolvedPlcExecutionResource>(
                    "RESOURCE_PLC_PROFILE_INVALID",
                    "The requested server S7 profile is incomplete.");
            }
        }

        if (profileProtocol == ExecutionPlcProtocols.ModbusTcp && profile.UnitId is < 0 or > 255)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_PROFILE_INVALID",
                "The requested server Modbus TCP profile UnitId must be 0-255.");
        }

        var bindingResolution = ResolveBinding(profile.Bindings, profileProtocol, request);
        if (!bindingResolution.Resolved || bindingResolution.Resource == null)
        {
            return bindingResolution;
        }

        var binding = bindingResolution.Resource;
        return ExecutionResourceProfileResolution<ResolvedPlcExecutionResource>.Allow(
            new ResolvedPlcExecutionResource(
                profile.Id,
                profileProtocol,
                profile.Host,
                profile.Port,
                profileProtocol == ExecutionPlcProtocols.SiemensS7 ? cpuType : string.Empty,
                profileProtocol == ExecutionPlcProtocols.SiemensS7 ? profile.Rack : 0,
                profileProtocol == ExecutionPlcProtocols.SiemensS7 ? profile.Slot : 0,
                profileProtocol == ExecutionPlcProtocols.ModbusTcp ? profile.UnitId : 0,
                binding.Address,
                binding.Operation,
                PlcExecutionResourceBinding.NormalizeDataType(binding.DataType),
                binding.MaxElementCount,
                PlcExecutionResourceProfile.NormalizeByteOrder(profile.ByteOrder),
                profile.HeartbeatAddress,
                profile.HeartbeatIntervalMs,
                profile.AllowSandboxLiveTest,
                binding.BindingName,
                binding.BindingDescription));
    }

    private static ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> ResolveBinding(
        IReadOnlyList<PlcExecutionResourceBinding> bindings,
        string protocol,
        PlcExecutionResourceRequest request)
    {
        var matches = bindings
            .Where(binding => BindingAddressMatches(binding.Address, request.Address, protocol))
            .ToArray();
        if (matches.Length == 0)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_ADDRESS_NOT_AUTHORIZED",
                "The requested PLC address is not authorized by the server profile.");
        }

        if (protocol == ExecutionPlcProtocols.ModbusTcp && matches.Length > 1)
        {
            if (!TryNormalizeModbusFunction(request.Operation, out var requestedFc))
            {
                return Reject<ResolvedPlcExecutionResource>(
                    "RESOURCE_PLC_OPERATION_NOT_AUTHORIZED",
                    "The requested Modbus operation is not authorized by the server profile.");
            }

            matches = matches
                .Where(binding => binding.AllowedFunctionCodes.Any(fc =>
                    string.Equals(StripEnumLabel(fc).Trim(), requestedFc, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (matches.Length == 0)
            {
                return Reject<ResolvedPlcExecutionResource>(
                    "RESOURCE_PLC_OPERATION_NOT_AUTHORIZED",
                    "The requested Modbus operation is not authorized by the server profile.");
            }
        }

        if (matches.Length > 1)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_ADDRESS_AMBIGUOUS",
                "The requested PLC address is ambiguous in the server profile.");
        }

        var binding = matches[0];
        if (binding.MaxElementCount < 1 || request.ElementCount > binding.MaxElementCount)
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_COUNT_NOT_AUTHORIZED",
                "The requested PLC element count is not authorized.");
        }

        string operation;
        if (protocol == ExecutionPlcProtocols.ModbusTcp)
        {
            if (!TryNormalizeModbusFunction(request.Operation, out operation) ||
                !binding.AllowedFunctionCodes.Contains(operation, StringComparer.OrdinalIgnoreCase) ||
                (IsModbusWrite(operation) ? !binding.CanWrite : !binding.CanRead))
            {
                return Reject<ResolvedPlcExecutionResource>(
                    "RESOURCE_PLC_OPERATION_NOT_AUTHORIZED",
                    "The requested Modbus operation is not authorized by the server profile.");
            }
        }
        else if (!TryNormalizeReadWriteOperation(request.Operation, out operation) ||
                 (operation == "Read" ? !binding.CanRead : !binding.CanWrite))
        {
            return Reject<ResolvedPlcExecutionResource>(
                "RESOURCE_PLC_OPERATION_NOT_AUTHORIZED",
                "The requested PLC operation is not authorized by the server profile.");
        }

        var canonicalAddress = protocol == ExecutionPlcProtocols.ModbusTcp
            ? int.Parse(binding.Address, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            : binding.Address;

        return ExecutionResourceProfileResolution<ResolvedPlcExecutionResource>.Allow(
            new ResolvedPlcExecutionResource(
                string.Empty,
                protocol,
                string.Empty,
                0,
                string.Empty,
                0,
                0,
                0,
                canonicalAddress,
                operation,
                PlcExecutionResourceBinding.NormalizeDataType(binding.DataType),
                binding.MaxElementCount,
                BindingName: binding.Name ?? string.Empty,
                BindingDescription: binding.Description ?? string.Empty));
    }

    private static bool BindingAddressMatches(string configuredAddress, string requestedAddress, string protocol)
    {
        if (protocol != ExecutionPlcProtocols.ModbusTcp)
        {
            return string.Equals(configuredAddress?.Trim(), requestedAddress?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return int.TryParse(configuredAddress?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var configured) &&
               int.TryParse(requestedAddress?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var requested) &&
               configured is >= 0 and <= ushort.MaxValue &&
               requested is >= 0 and <= ushort.MaxValue &&
               configured == requested;
    }

    internal static bool TryNormalizePlcProtocol(string? value, out string protocol)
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

    internal static string StripEnumLabel(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var separatorIndex = value.IndexOf('|', StringComparison.Ordinal);
        return separatorIndex >= 0 ? value[..separatorIndex] : value;
    }

    internal static IReadOnlyList<string> GetModbusBindingAddressSpaces(PlcExecutionResourceBinding binding)
    {
        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(binding.DataType);
        var isCoilType = normalizedType is "Bit" or "Bool";
        var spaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawFc in binding.AllowedFunctionCodes)
        {
            if (!TryNormalizeModbusFunction(rawFc, out var fc))
            {
                continue;
            }

            var space = fc switch
            {
                "ReadCoils" => "Coil",
                "ReadDiscreteInputs" => "DiscreteInput",
                "ReadInputRegisters" => "InputRegister",
                "ReadHolding" => "HoldingRegister",
                "WriteSingle" or "WriteMultiple" => isCoilType ? "Coil" : "HoldingRegister",
                _ => string.Empty
            };
            if (space.Length > 0)
            {
                spaces.Add(space);
            }
        }

        return spaces.ToArray();
    }

    internal static bool TryNormalizeReadWriteOperation(string? value, out string operation)
    {
        operation = StripEnumLabel(value).Trim().ToUpperInvariant() switch
        {
            "READ" => "Read",
            "WRITE" => "Write",
            _ => string.Empty
        };
        return operation.Length > 0;
    }

    internal static bool TryNormalizeModbusFunction(string? value, out string functionCode)
    {
        functionCode = StripEnumLabel(value).Trim().ToUpperInvariant() switch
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

    internal static bool IsModbusWrite(string functionCode) =>
        functionCode.Equals("WriteSingle", StringComparison.OrdinalIgnoreCase) ||
        functionCode.Equals("WriteMultiple", StringComparison.OrdinalIgnoreCase);

    internal static bool TryNormalizeS7CpuType(string? value, out string cpuType)
    {
        cpuType = (value ?? string.Empty)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant() switch
        {
            "S7200" => "S7200",
            "S7200SMART" => "S7200Smart",
            "S7300" => "S7300",
            "S7400" => "S7400",
            "S71200" => "S71200",
            "S71500" => "S71500",
            _ => string.Empty
        };
        return cpuType.Length > 0;
    }

    private static bool IsSupportedDatabaseType(string value) =>
        value.Equals("SQLite", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("SQLServer", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("MySQL", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidSerialProfile(SerialExecutionResourceProfile profile) =>
        !string.IsNullOrWhiteSpace(profile.PortName) &&
        profile.BaudRate > 0 &&
        profile.DataBits is >= 5 and <= 8 &&
        profile.StopBits is not null &&
        (profile.StopBits.Equals("One", StringComparison.OrdinalIgnoreCase) ||
         profile.StopBits.Equals("OnePointFive", StringComparison.OrdinalIgnoreCase) ||
         profile.StopBits.Equals("Two", StringComparison.OrdinalIgnoreCase)) &&
        profile.Parity is not null &&
        (profile.Parity.Equals("None", StringComparison.OrdinalIgnoreCase) ||
         profile.Parity.Equals("Odd", StringComparison.OrdinalIgnoreCase) ||
         profile.Parity.Equals("Even", StringComparison.OrdinalIgnoreCase));

    private static ExecutionResourceProfileResolution<TResource> Reject<TResource>(string code, string message)
        where TResource : class =>
        ExecutionResourceProfileResolution<TResource>.Reject(code, message);
}
