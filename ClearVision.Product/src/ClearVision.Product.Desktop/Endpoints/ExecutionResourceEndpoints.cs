using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

public static class ExecutionResourceEndpoints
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
        "ReadHolding",
        "WriteSingle",
        "WriteMultiple"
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

    public static IEndpointRouteBuilder MapExecutionResourceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/execution-resources", async (IConfigurationService configService) =>
        {
            var read = await configService.ReadAsync();
            if (!read.IsHealthy || read.Config == null)
            {
                return AppConfigEndpointResults.ReadFailure(read, config => new
                {
                    executionResources = BuildPublicDto(config.ExecutionResources),
                    revision = config.Revision
                });
            }

            var config = read.Config;
            config.Normalize();
            return Results.Ok(new
            {
                success = true,
                executionResources = BuildPublicDto(config.ExecutionResources),
                revision = config.Revision
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPut("/api/settings/execution-resources", async (
            ExecutionResourceProfilesUpdateRequest? request,
            IConfigurationService configService,
            HttpContext context) =>
        {
            if (!IsAdmin(context))
            {
                return Results.Json(new { error = "AdminRequired" }, statusCode: StatusCodes.Status403Forbidden);
            }

            request ??= new ExecutionResourceProfilesUpdateRequest();
            if (!request.ExpectedRevision.HasValue)
            {
                return AppConfigEndpointResults.ExpectedRevisionFailure();
            }

            var incomingPlc = ClonePlcProfiles(request.PlcProfiles);
            var incomingSerial = CloneSerialProfiles(request.SerialProfiles);
            var validationErrors = ValidateProfiles(incomingPlc, incomingSerial);
            if (validationErrors.Count > 0)
            {
                return Results.Json(new
                {
                    success = false,
                    errorCode = "APP_CONFIG_VALIDATION_FAILED",
                    message = "执行资源 Profile 校验失败。",
                    errors = validationErrors
                }, statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            var mutation = await configService.MutateAsync(
                request.ExpectedRevision.Value,
                candidate =>
                {
                    candidate.ExecutionResources ??= new ExecutionResourceProfilesConfig();
                    // 仅更新 PLC 与串口执行资源，不触碰含连接串的 DatabaseProfiles
                    candidate.ExecutionResources.PlcProfiles = ClonePlcProfiles(incomingPlc);
                    candidate.ExecutionResources.SerialProfiles = CloneSerialProfiles(incomingSerial);
                },
                candidate => ValidateProfiles(
                    candidate.ExecutionResources.PlcProfiles,
                    candidate.ExecutionResources.SerialProfiles).ToArray(),
                context.RequestAborted);

            if (!mutation.IsSuccess)
            {
                return AppConfigEndpointResults.MutationFailure(mutation);
            }

            if (!mutation.IsNoOp)
            {
                ModbusCommunicationOperator.ClearConnectionPool();
                SerialCommunicationOperator.ClearSharedPortPool();
                await PlcCommunicationOperatorBase.ResetRuntimeConfigurationAsync();
            }

            return Results.Ok(new
            {
                success = true,
                message = mutation.IsNoOp ? "执行资源 Profile 未发生变化。" : "执行资源 Profile 已保存。",
                executionResources = BuildPublicDto(mutation.Config!.ExecutionResources),
                revision = mutation.ActualRevision,
                noOp = mutation.IsNoOp,
                errors = Array.Empty<AppConfigValidationError>()
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        return app;
    }

    private static object BuildPublicDto(ExecutionResourceProfilesConfig? resources)
    {
        var normalized = resources ?? new ExecutionResourceProfilesConfig();
        normalized.Normalize();
        return new
        {
            plcProfiles = ClonePlcProfiles(normalized.PlcProfiles),
            serialProfiles = CloneSerialProfiles(normalized.SerialProfiles)
        };
    }

    private static List<PlcExecutionResourceProfile> ClonePlcProfiles(IEnumerable<PlcExecutionResourceProfile>? source)
    {
        var list = new List<PlcExecutionResourceProfile>();
        if (source == null)
        {
            return list;
        }

        foreach (var profile in source)
        {
            if (profile == null)
            {
                continue;
            }

            var cloned = new PlcExecutionResourceProfile
            {
                Id = profile.Id,
                Enabled = profile.Enabled,
                Protocol = NormalizeProtocol(profile.Protocol),
                Host = profile.Host,
                Port = profile.Port,
                CpuType = profile.CpuType,
                Rack = profile.Rack,
                Slot = profile.Slot,
                UnitId = profile.UnitId,
                Bindings = (profile.Bindings ?? new List<PlcExecutionResourceBinding>())
                    .Where(b => b != null)
                    .Select(b => new PlcExecutionResourceBinding
                    {
                        Address = b.Address,
                        DataType = b.DataType,
                        CanRead = b.CanRead,
                        CanWrite = b.CanWrite,
                        MaxElementCount = b.MaxElementCount,
                        AllowedFunctionCodes = b.AllowedFunctionCodes?.ToList() ?? new List<string>()
                    })
                    .ToList()
            };
            cloned.Normalize();
            list.Add(cloned);
        }

        return list;
    }

    private static List<SerialExecutionResourceProfile> CloneSerialProfiles(IEnumerable<SerialExecutionResourceProfile>? source)
    {
        var list = new List<SerialExecutionResourceProfile>();
        if (source == null)
        {
            return list;
        }

        foreach (var profile in source)
        {
            if (profile == null)
            {
                continue;
            }

            var cloned = new SerialExecutionResourceProfile
            {
                Id = profile.Id,
                Enabled = profile.Enabled,
                PortName = profile.PortName,
                BaudRate = profile.BaudRate,
                DataBits = profile.DataBits,
                StopBits = profile.StopBits,
                Parity = profile.Parity
            };
            cloned.Normalize();
            list.Add(cloned);
        }

        return list;
    }

    private static List<AppConfigValidationError> ValidateProfiles(
        IReadOnlyList<PlcExecutionResourceProfile> plcProfiles,
        IReadOnlyList<SerialExecutionResourceProfile> serialProfiles)
    {
        var errors = new List<AppConfigValidationError>();

        var plcIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < plcProfiles.Count; i++)
        {
            var profile = plcProfiles[i];
            var path = $"executionResources.plcProfiles[{i}]";

            if (string.IsNullOrWhiteSpace(profile.Id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", "PLC ProfileId 不能为空。"));
            }
            else if (IsReservedCompatibilityPlcProfileId(profile.Id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", $"PLC ProfileId '{profile.Id}' 为系统保留兼容标识，请使用其他自定义 ID。"));
            }
            else if (!plcIds.Add(profile.Id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", $"PLC ProfileId '{profile.Id}' 重复。"));
            }

            if (!SupportedPlcProtocols.Contains(profile.Protocol))
            {
                errors.Add(new AppConfigValidationError($"{path}.protocol", "协议必须为 MODBUS_TCP、S7、MC 或 FINS。"));
            }

            if (string.IsNullOrWhiteSpace(profile.Host))
            {
                errors.Add(new AppConfigValidationError($"{path}.host", "PLC 主机地址不能为空。"));
            }

            if (profile.Port is < 1 or > 65535)
            {
                errors.Add(new AppConfigValidationError($"{path}.port", "PLC 端口必须在 1-65535 之间。"));
            }

            if (profile.Protocol.Equals(ExecutionPlcProtocols.SiemensS7, StringComparison.OrdinalIgnoreCase))
            {
                if (!IsSupportedS7Cpu(profile.CpuType))
                {
                    errors.Add(new AppConfigValidationError($"{path}.cpuType", "不支持的 S7 CPU 类型。"));
                }

                if (profile.Rack is < 0 or > 15)
                {
                    errors.Add(new AppConfigValidationError($"{path}.rack", "S7 Rack 必须在 0-15 之间。"));
                }

                if (profile.Slot is < 0 or > 15)
                {
                    errors.Add(new AppConfigValidationError($"{path}.slot", "S7 Slot 必须在 0-15 之间。"));
                }
            }

            if (profile.Protocol.Equals(ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase) &&
                profile.UnitId is < 1 or > 255)
            {
                errors.Add(new AppConfigValidationError($"{path}.unitId", "Modbus UnitId 必须在 1-255 之间。"));
            }

            if (profile.Enabled && profile.Bindings.Count == 0)
            {
                errors.Add(new AppConfigValidationError($"{path}.bindings", "已启用的 PLC Profile 至少需要一条地址白名单绑定。"));
            }

            var bindingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < profile.Bindings.Count; j++)
            {
                var binding = profile.Bindings[j];
                var bPath = $"{path}.bindings[{j}]";
                if (string.IsNullOrWhiteSpace(binding.Address))
                {
                    errors.Add(new AppConfigValidationError($"{bPath}.address", "绑定地址不能为空。"));
                    continue;
                }

                if (profile.Protocol.Equals(ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(binding.Address, NumberStyles.None, CultureInfo.InvariantCulture, out var reg) ||
                        reg is < 0 or > ushort.MaxValue)
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.address", "Modbus 寄存器地址必须为 0-65535 的整数。"));
                    }
                    else if (!bindingKeys.Add(reg.ToString(CultureInfo.InvariantCulture)))
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.address", $"Modbus 寄存器地址 '{reg}' 重复。"));
                    }

                    if (binding.AllowedFunctionCodes.Count == 0 ||
                        binding.AllowedFunctionCodes.Any(fc => !SupportedModbusFunctions.Contains(fc)))
                    {
                        errors.Add(new AppConfigValidationError($"{bPath}.allowedFunctionCodes", "Modbus 绑定必须指定合法功能码（ReadCoils/ReadHolding/WriteSingle/WriteMultiple）。"));
                    }
                }
                else if (!bindingKeys.Add(binding.Address))
                {
                    errors.Add(new AppConfigValidationError($"{bPath}.address", $"PLC 绑定地址 '{binding.Address}' 重复。"));
                }

                if (binding.MaxElementCount is < 1 or > 999)
                {
                    errors.Add(new AppConfigValidationError($"{bPath}.maxElementCount", "最大元素数必须在 1-999 之间。"));
                }
            }
        }

        var serialIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < serialProfiles.Count; i++)
        {
            var profile = serialProfiles[i];
            var path = $"executionResources.serialProfiles[{i}]";

            if (string.IsNullOrWhiteSpace(profile.Id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", "串口 ProfileId 不能为空。"));
            }
            else if (!serialIds.Add(profile.Id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", $"串口 ProfileId '{profile.Id}' 重复。"));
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

            if (!SupportedStopBits.Contains(profile.StopBits))
            {
                errors.Add(new AppConfigValidationError($"{path}.stopBits", "停止位必须为 One、OnePointFive 或 Two。"));
            }

            if (!SupportedParities.Contains(profile.Parity))
            {
                errors.Add(new AppConfigValidationError($"{path}.parity", "校验位必须为 None、Odd 或 Even。"));
            }
        }

        return errors;
    }

    private static string NormalizeProtocol(string? value) =>
        (value ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "S7" or "SIEMENSS7" => ExecutionPlcProtocols.SiemensS7,
            "MC" or "MITSUBISHIMC" => ExecutionPlcProtocols.MitsubishiMc,
            "FINS" or "OMRONFINS" => ExecutionPlcProtocols.OmronFins,
            "MODBUS" or "MODBUSTCP" or "MODBUS_TCP" => ExecutionPlcProtocols.ModbusTcp,
            var other => other
        };

    private static bool IsSupportedS7Cpu(string? value) =>
        (value ?? string.Empty)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant()
            is "S7200" or "S7200SMART" or "S7300" or "S7400" or "S71200" or "S71500";

    private static bool IsReservedCompatibilityPlcProfileId(string id) =>
        id.Equals(ExecutionResourceCompatibilityProfileIds.CommunicationS7, StringComparison.OrdinalIgnoreCase) ||
        id.Equals(ExecutionResourceCompatibilityProfileIds.CommunicationMc, StringComparison.OrdinalIgnoreCase) ||
        id.Equals(ExecutionResourceCompatibilityProfileIds.CommunicationFins, StringComparison.OrdinalIgnoreCase);

    private static bool IsAdmin(HttpContext context) => ClearVisionPermissionPolicies.IsAdmin(context);

    public sealed class ExecutionResourceProfilesUpdateRequest
    {
        public long? ExpectedRevision { get; set; }
        public List<PlcExecutionResourceProfile>? PlcProfiles { get; set; }
        public List<SerialExecutionResourceProfile>? SerialProfiles { get; set; }
    }
}
