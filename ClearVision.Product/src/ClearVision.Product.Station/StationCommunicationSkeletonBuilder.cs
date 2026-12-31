using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station;

public sealed record StationCommunicationSkeletonResult(
    int AddedCameras,
    int AddedPlcProfiles,
    int AddedPlcBindings,
    int AddedTcpProfiles,
    int AddedSerialProfiles)
{
    public int TotalAdded =>
        AddedCameras + AddedPlcProfiles + AddedPlcBindings + AddedTcpProfiles + AddedSerialProfiles;

    public string ToSummaryMessage()
    {
        if (TotalAdded == 0)
        {
            return "当前硬件与通讯配置已覆盖运行包全部设备需求，无需新增骨架。";
        }

        return $"已从运行包补全通讯骨架：相机 +{AddedCameras}、PLC +{AddedPlcProfiles}、点位 +{AddedPlcBindings}、TCP +{AddedTcpProfiles}、串口 +{AddedSerialProfiles}（请核对物理地址/串口号后点击保存）。";
    }
}

public static class StationCommunicationSkeletonBuilder
{
    public static readonly (string Label, string Codes)[] ModbusFunctionCodePresets =
    [
        ("03 读保持寄存器 (ReadHolding)", "ReadHolding"),
        ("01 读线圈 (ReadCoils)", "ReadCoils"),
        ("02 读离散输入 (ReadDiscreteInputs)", "ReadDiscreteInputs"),
        ("04 读输入寄存器 (ReadInputRegisters)", "ReadInputRegisters"),
        ("05/06/15/16 写线圈与寄存器", "WriteSingleCoil, WriteSingleRegister, WriteMultipleCoils, WriteMultipleRegisters"),
        ("常用读写 (03+06+16)", "ReadHolding, WriteSingleRegister, WriteMultipleRegisters")
    ];

    public static StationCommunicationSkeletonResult MergeMissingSkeleton(
        RuntimeStationProfileRequirements requirements,
        IList<CameraBindingConfig> cameras,
        IList<PlcExecutionResourceProfile> plcProfiles,
        IList<TcpCommunicationProfile> tcpProfiles,
        IList<SerialExecutionResourceProfile> serialProfiles)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(plcProfiles);
        ArgumentNullException.ThrowIfNull(tcpProfiles);
        ArgumentNullException.ThrowIfNull(serialProfiles);

        var addedCameras = MergeMissingCameras(requirements.RequiredCameras, cameras);
        var (addedPlcs, addedBindings) = MergeMissingPlcProfiles(requirements.RequiredPlcProfiles, plcProfiles);
        var addedTcps = MergeMissingTcpProfiles(requirements.RequiredTcpProfiles, tcpProfiles);
        var addedSerials = MergeMissingSerialProfiles(requirements.RequiredSerialProfiles, serialProfiles);

        return new StationCommunicationSkeletonResult(
            addedCameras,
            addedPlcs,
            addedBindings,
            addedTcps,
            addedSerials);
    }

    private static int MergeMissingCameras(
        IEnumerable<RuntimeRequiredCamera>? requiredCameras,
        IList<CameraBindingConfig> cameras)
    {
        var added = 0;
        foreach (var req in requiredCameras ?? [])
        {
            var id = (req.CameraId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id) ||
                cameras.Any(c => string.Equals((c.Id ?? string.Empty).Trim(), id, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var nodeHint = req.NodeNames is { Count: > 0 } ? string.Join("、", req.NodeNames) : string.Empty;
            cameras.Add(new CameraBindingConfig
            {
                Id = id,
                DisplayName = id,
                Description = string.IsNullOrWhiteSpace(nodeHint) ? "从运行包自动生成" : $"节点：{nodeHint}",
                IsEnabled = true
            });
            added++;
        }

        return added;
    }

    private static (int AddedProfiles, int AddedBindings) MergeMissingPlcProfiles(
        IEnumerable<RuntimeRequiredPlcProfile>? requiredPlcs,
        IList<PlcExecutionResourceProfile> plcProfiles)
    {
        var addedProfiles = 0;
        var addedBindings = 0;

        foreach (var req in requiredPlcs ?? [])
        {
            var profileId = (req.ProfileId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId))
            {
                continue;
            }

            var protocol = string.IsNullOrWhiteSpace(req.Protocol)
                ? ExecutionPlcProtocols.ModbusTcp
                : req.Protocol.Trim();
            var profile = plcProfiles.FirstOrDefault(p =>
                string.Equals((p.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase));

            if (profile == null)
            {
                profile = new PlcExecutionResourceProfile
                {
                    Id = profileId,
                    Name = profileId,
                    Enabled = true,
                    Protocol = protocol,
                    Host = "127.0.0.1",
                    Port = GetDefaultPlcPort(protocol),
                    CpuType = "S71200",
                    Rack = 0,
                    Slot = 1,
                    UnitId = 1,
                    ByteOrder = "Default",
                    Bindings = []
                };
                plcProfiles.Add(profile);
                addedProfiles++;
            }

            profile.Bindings ??= [];
            var isModbus = string.Equals(profile.Protocol, ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase);

            foreach (var reqBinding in req.RequiredBindings ?? [])
            {
                var address = (reqBinding.Address ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(address))
                {
                    continue;
                }

                var existing = profile.Bindings.FirstOrDefault(b =>
                    string.Equals((b.Address ?? string.Empty).Trim(), address, StringComparison.OrdinalIgnoreCase));
                var needRead = reqBinding.NeedRead || string.Equals(reqBinding.Operation, "Read", StringComparison.OrdinalIgnoreCase) || string.Equals(reqBinding.Operation, "ReadWrite", StringComparison.OrdinalIgnoreCase);
                var needWrite = reqBinding.NeedWrite || string.Equals(reqBinding.Operation, "Write", StringComparison.OrdinalIgnoreCase) || string.Equals(reqBinding.Operation, "ReadWrite", StringComparison.OrdinalIgnoreCase);

                if (existing == null)
                {
                    var fnCodes = isModbus && !string.IsNullOrWhiteSpace(reqBinding.FunctionCode)
                        ? new List<string> { reqBinding.FunctionCode.Trim() }
                        : isModbus
                            ? new List<string> { needWrite ? "WriteSingleRegister" : "ReadHolding" }
                            : new List<string>();

                    profile.Bindings.Add(new PlcExecutionResourceBinding
                    {
                        Address = address,
                        Description = "从运行包自动生成",
                        DataType = "Word",
                        CanRead = needRead || !needWrite,
                        CanWrite = needWrite,
                        MaxElementCount = Math.Max(1, Math.Max(reqBinding.MaxReadElementCount, reqBinding.MaxWriteElementCount)),
                        AllowedFunctionCodes = fnCodes
                    });
                    addedBindings++;
                }
                else
                {
                    existing.CanRead |= needRead;
                    existing.CanWrite |= needWrite;
                    var minElements = Math.Max(reqBinding.MaxReadElementCount, reqBinding.MaxWriteElementCount);
                    if (minElements > existing.MaxElementCount)
                    {
                        existing.MaxElementCount = minElements;
                    }
                }
            }
        }

        return (addedProfiles, addedBindings);
    }

    private static int MergeMissingTcpProfiles(
        IEnumerable<RuntimeRequiredTcpProfile>? requiredTcps,
        IList<TcpCommunicationProfile> tcpProfiles)
    {
        var added = 0;
        foreach (var req in requiredTcps ?? [])
        {
            var profileId = (req.ProfileId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId) ||
                tcpProfiles.Any(t => string.Equals((t.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            tcpProfiles.Add(new TcpCommunicationProfile
            {
                Id = profileId,
                Name = profileId,
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "127.0.0.1",
                RemotePort = 9000,
                LocalHost = "127.0.0.1",
                LocalPort = 9001,
                Encoding = TcpCommunicationProfile.EncodingUtf8,
                FrameMode = TcpCommunicationProfile.FrameModeLine,
                LineEnding = TcpCommunicationProfile.LineEndingCrlf,
                StripDelimiter = true,
                TimeoutMs = TcpCommunicationProfile.DefaultTimeoutMs,
                KeepAlive = true,
                Reconnect = true,
                Description = "从运行包自动生成"
            });
            added++;
        }

        return added;
    }

    private static int MergeMissingSerialProfiles(
        IEnumerable<RuntimeRequiredSerialProfile>? requiredSerials,
        IList<SerialExecutionResourceProfile> serialProfiles)
    {
        var added = 0;
        foreach (var req in requiredSerials ?? [])
        {
            var profileId = (req.ProfileId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(profileId) ||
                serialProfiles.Any(s => string.Equals((s.Id ?? string.Empty).Trim(), profileId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            serialProfiles.Add(new SerialExecutionResourceProfile
            {
                Id = profileId,
                Name = profileId,
                Enabled = true,
                PortName = "COM1",
                BaudRate = req.BaudRate is > 0 ? req.BaudRate.Value : 9600,
                DataBits = 8,
                StopBits = "One",
                Parity = "None"
            });
            added++;
        }

        return added;
    }

    private static int GetDefaultPlcPort(string? protocol) =>
        (protocol ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            ExecutionPlcProtocols.SiemensS7 => 102,
            ExecutionPlcProtocols.MitsubishiMc => 5002,
            ExecutionPlcProtocols.OmronFins => 9600,
            _ => 502
        };
}

internal sealed class PlcBindingRow
{
    private static readonly string[] SupportedDataTypes =
        ["Bit", "Bool", "Byte", "Word", "Int16", "DWord", "Int32", "Float", "LWord", "Int64", "Double", "String"];

    public string Address { get; set; } = string.Empty;
    [System.ComponentModel.Browsable(false)]
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string DataType { get; set; } = "Word";
    public bool CanRead { get; set; } = true;
    public bool CanWrite { get; set; }
    public int MaxElementCount { get; set; } = 1;
    public string AllowedFunctionCodesText { get; set; } = string.Empty;

    public static PlcBindingRow FromEntity(PlcExecutionResourceBinding binding)
    {
        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(binding.DataType);
        if (!SupportedDataTypes.Contains(normalizedType, StringComparer.OrdinalIgnoreCase)) normalizedType = "Word";

        return new PlcBindingRow
        {
            Address = binding.Address,
            Name = binding.Name ?? string.Empty,
            Description = binding.Description ?? string.Empty,
            DataType = SupportedDataTypes.First(t => t.Equals(normalizedType, StringComparison.OrdinalIgnoreCase)),
            CanRead = binding.CanRead,
            CanWrite = binding.CanWrite,
            MaxElementCount = Math.Max(1, binding.MaxElementCount),
            AllowedFunctionCodesText = string.Join(", ", binding.AllowedFunctionCodes ?? [])
        };
    }

    public PlcExecutionResourceBinding ToEntity() => new()
    {
        Address = (Address ?? string.Empty).Trim(),
        Name = (Name ?? string.Empty).Trim(),
        Description = (Description ?? string.Empty).Trim(),
        DataType = PlcExecutionResourceBinding.NormalizeDataType(DataType),
        CanRead = CanRead,
        CanWrite = CanWrite,
        MaxElementCount = Math.Max(1, MaxElementCount),
        AllowedFunctionCodes = (AllowedFunctionCodesText ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList()
    };
}
