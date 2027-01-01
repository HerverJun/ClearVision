using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Net;
using ClearVision.Product.Core.Continuous;

namespace ClearVision.Product.Core.Entities;

public class AppConfig
{
    public long Revision { get; set; }

    public GeneralConfig General { get; set; } = new();

    public ExecutionResourceProfilesConfig ExecutionResources { get; set; } = new();

    public StorageConfig Storage { get; set; } = new();

    public RuntimeConfig Runtime { get; set; } = new();

    public FeatureConfig Features { get; set; } = new();

    public List<CameraBindingConfig> Cameras { get; set; } = new();

    public SecurityConfig Security { get; set; } = new();

    public string ActiveCameraId { get; set; } = string.Empty;

    public void Normalize()
    {
        General ??= new GeneralConfig();
        General.Normalize();
        ExecutionResources ??= new ExecutionResourceProfilesConfig();
        ExecutionResources.Normalize();
        Storage ??= new StorageConfig();
        Runtime ??= new RuntimeConfig();
        Runtime.Normalize();
        Features ??= new FeatureConfig();
        Features.Normalize();
        Cameras ??= new List<CameraBindingConfig>();
        foreach (var camera in Cameras)
        {
            camera.Normalize();
        }
        Security ??= new SecurityConfig();
        ActiveCameraId ??= string.Empty;
    }
}

public class GeneralConfig
{
    public const string ThemeDark = "dark";
    public const string ThemeLight = "light";

    public string SoftwareTitle { get; set; } = "ClearVision 检测站";

    public string Theme { get; set; } = ThemeDark;

    public bool AutoStart { get; set; }

    public void Normalize()
    {
        Theme = NormalizeTheme(Theme);
    }

    public static string NormalizeTheme(string? theme)
    {
        var candidate = (theme ?? string.Empty).Trim().ToLowerInvariant();
        return candidate switch
        {
            ThemeLight => ThemeLight,
            ThemeDark => ThemeDark,
            _ => ThemeDark
        };
    }
}

public class FeatureConfig
{
    public ContinuousInspectionFeatureConfig ContinuousInspection { get; set; } = new();

    public void Normalize()
    {
        ContinuousInspection ??= new ContinuousInspectionFeatureConfig();
        ContinuousInspection.Normalize();
    }
}

public class ContinuousInspectionFeatureConfig
{
    public bool Enabled { get; set; }

    public bool EmergencyRollback { get; set; }

    public Dictionary<string, ContinuousInspectionConfig> HardwareProfiles { get; set; } =
        ContinuousInspectionConfigTemplates.CreateDefaults().ToDictionary(
            item => item.Key,
            item => item.Value,
            StringComparer.OrdinalIgnoreCase);

    public void Normalize()
    {
        HardwareProfiles ??= new Dictionary<string, ContinuousInspectionConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in ContinuousInspectionConfigTemplates.CreateDefaults())
        {
            HardwareProfiles.TryAdd(template.Key, template.Value);
        }

        foreach (var profile in HardwareProfiles.Values)
        {
            profile.Normalize();
        }
    }
}

public class TcpCommunicationProfile
{
    public const string ModeClient = "Client";
    public const string ModeServer = "Server";
    public const string EncodingUtf8 = "UTF8";
    public const string EncodingAscii = "ASCII";
    public const string EncodingGbk = "GBK";
    public const string EncodingHex = "HEX";
    public const string FrameModeRaw = "Raw";
    public const string FrameModeLine = "Line";
    public const string FrameModeDelimiter = "Delimiter";
    public const string FrameModeFixedLength = "FixedLength";
    public const string OperationSendAndReceive = "SendAndReceive";
    public const string OperationSendOnly = "SendOnly";
    public const string OperationReceiveOnly = "ReceiveOnly";
    public static readonly string[] ValidOperations =
    [
        OperationSendAndReceive,
        OperationSendOnly,
        OperationReceiveOnly
    ];
    public const string LineEndingNone = "None";
    public const string LineEndingCr = "CR";
    public const string LineEndingLf = "LF";
    public const string LineEndingCrlf = "CRLF";
    public const int DefaultTimeoutMs = 5000;
    public const int MinTimeoutMs = 100;
    public const int MaxTimeoutMs = 600000;
    public const int MaxFrameBytes = 1024 * 1024;

    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = "TCP Profile";

    public bool Enabled { get; set; } = true;

    public string Mode { get; set; } = ModeClient;

    public string RemoteHost { get; set; } = string.Empty;

    public int RemotePort { get; set; }

    public string LocalHost { get; set; } = IPAddress.Loopback.ToString();

    public int LocalPort { get; set; }

    public string Encoding { get; set; } = EncodingUtf8;

    public string FrameMode { get; set; } = FrameModeRaw;

    public string Delimiter { get; set; } = "\\r\\n";

    public bool StripDelimiter { get; set; } = true;

    public int FixedLength { get; set; }

    public string LineEnding { get; set; } = LineEndingNone;

    public int TimeoutMs { get; set; } = DefaultTimeoutMs;

    public bool KeepAlive { get; set; } = true;

    public bool Reconnect { get; set; } = true;

    public bool ConnectOnStartup { get; set; }

    public List<string> AllowedOperations { get; set; } = new();

    public string SampleResponse { get; set; } = string.Empty;

    public bool AllowSandboxLiveTest { get; set; }

    public string Description { get; set; } = string.Empty;

    public void Normalize()
    {
        Id = (Id ?? string.Empty).Trim();
        Name = (Name ?? string.Empty).Trim();
        Mode = NormalizeMode(Mode);
        RemoteHost = (RemoteHost ?? string.Empty).Trim();
        LocalHost = (LocalHost ?? string.Empty).Trim();
        Encoding = NormalizeEncoding(Encoding);
        FrameMode = NormalizeFrameMode(FrameMode);
        Delimiter = Delimiter ?? string.Empty;
        LineEnding = NormalizeLineEnding(LineEnding);
        AllowedOperations = (AllowedOperations ?? new List<string>())
            .Where(op => !string.IsNullOrWhiteSpace(op))
            .Select(op => TryNormalizeOperation(op, out var normalized) ? normalized : op.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        SampleResponse = SampleResponse?.Trim() ?? string.Empty;
        Description = Description?.Trim() ?? string.Empty;
    }

    public TcpCommunicationProfile CloneNormalized()
    {
        var clone = new TcpCommunicationProfile
        {
            Id = Id,
            Name = Name,
            Enabled = Enabled,
            Mode = Mode,
            RemoteHost = RemoteHost,
            RemotePort = RemotePort,
            LocalHost = LocalHost,
            LocalPort = LocalPort,
            Encoding = Encoding,
            FrameMode = FrameMode,
            Delimiter = Delimiter,
            StripDelimiter = StripDelimiter,
            FixedLength = FixedLength,
            LineEnding = LineEnding,
            TimeoutMs = TimeoutMs,
            KeepAlive = KeepAlive,
            Reconnect = Reconnect,
            ConnectOnStartup = ConnectOnStartup,
            AllowedOperations = new List<string>(AllowedOperations ?? new List<string>()),
            SampleResponse = SampleResponse,
            AllowSandboxLiveTest = AllowSandboxLiveTest,
            Description = Description
        };
        clone.Normalize();
        return clone;
    }

    public string GetEffectiveHost() =>
        NormalizeMode(Mode) == ModeServer ? LocalHost : RemoteHost;

    public bool IsOperationAllowed(string? operation)
    {
        if (!TryNormalizeOperation(operation, out var normalized))
        {
            return false;
        }

        if (AllowedOperations == null || AllowedOperations.Count == 0)
        {
            return true;
        }

        return AllowedOperations.Any(op =>
            string.Equals(op?.Trim(), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryNormalizeOperation(string? operation, out string normalized)
    {
        var candidate = (operation ?? string.Empty).Trim();
        foreach (var valid in ValidOperations)
        {
            if (string.Equals(candidate, valid, StringComparison.OrdinalIgnoreCase))
            {
                normalized = valid;
                return true;
            }
        }

        normalized = string.Empty;
        return false;
    }

    public bool EndpointEquals(TcpCommunicationProfile? other)
    {
        if (other == null)
        {
            return false;
        }

        var normalizedMode = NormalizeMode(Mode);
        if (!string.Equals(normalizedMode, NormalizeMode(other.Mode), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var endpointMatches = normalizedMode == ModeServer
            ? string.Equals(LocalHost, other.LocalHost, StringComparison.OrdinalIgnoreCase) &&
              LocalPort == other.LocalPort
            : string.Equals(RemoteHost, other.RemoteHost, StringComparison.OrdinalIgnoreCase) &&
              RemotePort == other.RemotePort &&
              Reconnect == other.Reconnect;

        var opsA = (AllowedOperations ?? new List<string>()).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
        var opsB = (other.AllowedOperations ?? new List<string>()).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);

        return endpointMatches &&
               string.Equals(Encoding, other.Encoding, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(FrameMode, other.FrameMode, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Delimiter, other.Delimiter, StringComparison.Ordinal) &&
               StripDelimiter == other.StripDelimiter &&
               FixedLength == other.FixedLength &&
               string.Equals(LineEnding, other.LineEnding, StringComparison.OrdinalIgnoreCase) &&
               TimeoutMs == other.TimeoutMs &&
               KeepAlive == other.KeepAlive &&
               ConnectOnStartup == other.ConnectOnStartup &&
               AllowSandboxLiveTest == other.AllowSandboxLiveTest &&
               opsA.SequenceEqual(opsB, StringComparer.OrdinalIgnoreCase) &&
               Enabled == other.Enabled;
    }

    public static string NormalizeMode(string? mode)
    {
        return string.Equals(mode?.Trim(), ModeServer, StringComparison.OrdinalIgnoreCase)
            ? ModeServer
            : ModeClient;
    }

    public static string NormalizeEncoding(string? encoding)
    {
        var candidate = (encoding ?? string.Empty).Trim().Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase);
        return candidate.ToUpperInvariant() switch
        {
            EncodingAscii => EncodingAscii,
            EncodingGbk => EncodingGbk,
            EncodingHex => EncodingHex,
            _ => EncodingUtf8
        };
    }

    public static string NormalizeFrameMode(string? frameMode)
    {
        var candidate = (frameMode ?? string.Empty).Trim().Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase);
        return candidate.ToUpperInvariant() switch
        {
            "LINE" => FrameModeLine,
            "DELIMITER" => FrameModeDelimiter,
            "FIXEDLENGTH" => FrameModeFixedLength,
            _ => FrameModeRaw
        };
    }

    public static string NormalizeLineEnding(string? lineEnding)
    {
        return (lineEnding ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            LineEndingCr => LineEndingCr,
            LineEndingLf => LineEndingLf,
            LineEndingCrlf => LineEndingCrlf,
            _ => LineEndingNone
        };
    }
}

public static class TcpCommunicationConfigValidator
{
    public static TcpCommunicationValidationResult Validate(IEnumerable<TcpCommunicationProfile>? profiles)
    {
        var list = (profiles ?? Array.Empty<TcpCommunicationProfile>()).ToList();
        var issues = new List<TcpCommunicationValidationIssue>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < list.Count; index++)
        {
            var profile = list[index];
            if (profile == null)
            {
                issues.Add(new TcpCommunicationValidationIssue(string.Empty, "profile", "id", index, "TCP Profile 不能为空。"));
                continue;
            }

            ValidateProfile(profile, index, issues);
            var trimmedId = (profile.Id ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(trimmedId) && !seenIds.Add(trimmedId))
            {
                issues.Add(new TcpCommunicationValidationIssue(
                    trimmedId,
                    "profile",
                    "id",
                    index,
                    $"Profile Id '{trimmedId}' 不能重复。"));
            }
        }

        return new TcpCommunicationValidationResult(issues.Count == 0, issues);
    }

    public static TcpCommunicationValidationResult ValidateProfileForOperation(TcpCommunicationProfile? profile)
    {
        if (profile == null)
        {
            return new TcpCommunicationValidationResult(
                false,
                [new TcpCommunicationValidationIssue(string.Empty, "profile", "id", null, "TCP Profile 不存在。")]);
        }

        var issues = new List<TcpCommunicationValidationIssue>();
        ValidateProfile(profile, null, issues);
        if (!profile.Enabled)
        {
            issues.Add(new TcpCommunicationValidationIssue(
                profile.Id,
                "profile",
                "enabled",
                null,
                "TCP Profile 已禁用。"));
        }

        return new TcpCommunicationValidationResult(issues.Count == 0, issues);
    }

    private static void ValidateProfile(
        TcpCommunicationProfile profile,
        int? index,
        ICollection<TcpCommunicationValidationIssue> issues)
    {
        var id = (profile.Id ?? string.Empty).Trim();
        var name = (profile.Name ?? string.Empty).Trim();
        var mode = TcpCommunicationProfile.NormalizeMode(profile.Mode);
        var frameMode = TcpCommunicationProfile.NormalizeFrameMode(profile.FrameMode);

        if (string.IsNullOrWhiteSpace(id))
        {
            issues.Add(new TcpCommunicationValidationIssue(id, "profile", "id", index, "Profile Id 不能为空。"));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            issues.Add(new TcpCommunicationValidationIssue(id, "profile", "name", index, "Profile 名称不能为空。"));
        }

        if (mode == TcpCommunicationProfile.ModeClient)
        {
            ValidateHost(id, "connection", "remoteHost", index, profile.RemoteHost, "远端主机", issues);
            ValidatePort(id, "connection", "remotePort", index, profile.RemotePort, "远端端口", issues);
        }
        else
        {
            ValidateHost(id, "connection", "localHost", index, profile.LocalHost, "本地监听 IP", issues);
            ValidatePort(id, "connection", "localPort", index, profile.LocalPort, "本地监听端口", issues);
        }

        if (frameMode == TcpCommunicationProfile.FrameModeDelimiter)
        {
            if (string.IsNullOrEmpty(profile.Delimiter))
            {
                issues.Add(new TcpCommunicationValidationIssue(
                    id,
                    "frame",
                    "delimiter",
                    index,
                    "Delimiter 分帧模式下必须指定非空分隔符。"));
            }
            else if (TcpCommunicationProfile.NormalizeEncoding(profile.Encoding) == TcpCommunicationProfile.EncodingHex)
            {
                var compact = new string(profile.Delimiter.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
                var validHex = compact.Length > 0 && compact.Length % 2 == 0;
                if (validHex)
                {
                    try { _ = Convert.FromHexString(compact); }
                    catch (FormatException) { validHex = false; }
                }

                if (!validHex)
                {
                    issues.Add(new TcpCommunicationValidationIssue(
                        id,
                        "frame",
                        "delimiter",
                        index,
                        "HEX 编码的 Delimiter 分帧模式下分隔符必须为非空偶数位十六进制字节串。"));
                }
            }
        }

        if (frameMode == TcpCommunicationProfile.FrameModeFixedLength &&
            profile.FixedLength is < 1 or > TcpCommunicationProfile.MaxFrameBytes)
        {
            issues.Add(new TcpCommunicationValidationIssue(
                id,
                "frame",
                "fixedLength",
                index,
                $"FixedLength 长度必须在 1-{TcpCommunicationProfile.MaxFrameBytes} 字节之间。"));
        }

        if (profile.AllowedOperations is { Count: > 0 })
        {
            foreach (var op in profile.AllowedOperations)
            {
                if (!TcpCommunicationProfile.TryNormalizeOperation(op, out _))
                {
                    issues.Add(new TcpCommunicationValidationIssue(
                        id,
                        "security",
                        "allowedOperations",
                        index,
                        $"不受支持的 TCP 操作权限 '{op}'（允许值：SendAndReceive / SendOnly / ReceiveOnly）。"));
                }
            }
        }

        if (profile.AllowSandboxLiveTest)
        {
            var effectiveHost = mode == TcpCommunicationProfile.ModeServer
                ? profile.LocalHost
                : profile.RemoteHost;
            if (!ClearVision.Product.Core.Services.LoopbackHostGuard.IsLoopback(effectiveHost))
            {
                issues.Add(new TcpCommunicationValidationIssue(
                    id,
                    "security",
                    "allowSandboxLiveTest",
                    index,
                    "仅本机回环地址 (127.0.0.1 / localhost / ::1) 允许开启 AI 沙盒虚拟联调。"));
            }
        }

        if (profile.TimeoutMs is < TcpCommunicationProfile.MinTimeoutMs or > TcpCommunicationProfile.MaxTimeoutMs)
        {
            issues.Add(new TcpCommunicationValidationIssue(
                id,
                "connection",
                "timeoutMs",
                index,
                $"超时时间必须在 {TcpCommunicationProfile.MinTimeoutMs}-{TcpCommunicationProfile.MaxTimeoutMs} ms 之间。"));
        }
    }

    private static void ValidateHost(
        string profileId,
        string section,
        string field,
        int? index,
        string? value,
        string label,
        ICollection<TcpCommunicationValidationIssue> issues)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            issues.Add(new TcpCommunicationValidationIssue(profileId, section, field, index, $"{label}不能为空。"));
            return;
        }

        if (IPAddress.TryParse(trimmed, out _) ||
            string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Uri.CheckHostName(trimmed) == UriHostNameType.Dns)
        {
            return;
        }

        issues.Add(new TcpCommunicationValidationIssue(
            profileId,
            section,
            field,
            index,
            $"{label} 必须是有效 IP 地址或主机名。"));
    }

    private static void ValidatePort(
        string profileId,
        string section,
        string field,
        int? index,
        int value,
        string label,
        ICollection<TcpCommunicationValidationIssue> issues)
    {
        if (value is < 1 or > 65535)
        {
            issues.Add(new TcpCommunicationValidationIssue(
                profileId,
                section,
                field,
                index,
                $"{label} 必须在 1-65535 之间。"));
        }
    }
}

public sealed record TcpCommunicationValidationResult(
    bool IsValid,
    IReadOnlyList<TcpCommunicationValidationIssue> Errors);

public sealed record TcpCommunicationValidationIssue(
    string ProfileId,
    string Section,
    string Field,
    int? Index,
    string Message);

/// <summary>
/// Single authoritative container for all server-owned device and communication profiles.
/// </summary>
public sealed class ExecutionResourceProfilesConfig
{
    public List<DatabaseExecutionResourceProfile> DatabaseProfiles { get; set; } = new();

    public List<SerialExecutionResourceProfile> SerialProfiles { get; set; } = new();

    public List<PlcExecutionResourceProfile> PlcProfiles { get; set; } = new();

    public List<TcpCommunicationProfile> TcpProfiles { get; set; } = new();

    public void Normalize()
    {
        DatabaseProfiles = (DatabaseProfiles ?? new List<DatabaseExecutionResourceProfile>())
            .OfType<DatabaseExecutionResourceProfile>()
            .ToList();
        foreach (var profile in DatabaseProfiles)
        {
            profile.Normalize();
        }

        SerialProfiles = (SerialProfiles ?? new List<SerialExecutionResourceProfile>())
            .OfType<SerialExecutionResourceProfile>()
            .ToList();
        foreach (var profile in SerialProfiles)
        {
            profile.Normalize();
        }

        PlcProfiles = (PlcProfiles ?? new List<PlcExecutionResourceProfile>())
            .OfType<PlcExecutionResourceProfile>()
            .ToList();
        foreach (var profile in PlcProfiles)
        {
            profile.Normalize();
        }

        TcpProfiles = (TcpProfiles ?? new List<TcpCommunicationProfile>())
            .OfType<TcpCommunicationProfile>()
            .ToList();
        foreach (var profile in TcpProfiles)
        {
            profile.Normalize();
        }
    }

    public TcpCommunicationProfile? FindTcpProfile(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmed = id.Trim();
        return TcpProfiles.FirstOrDefault(profile =>
            string.Equals(profile.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class DatabaseExecutionResourceProfile
{
    public string Id { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public string DbType { get; set; } = string.Empty;

    public string ConnectionString { get; set; } = string.Empty;

    public List<string> AllowedTableNames { get; set; } = new();

    public void Normalize()
    {
        Id = (Id ?? string.Empty).Trim();
        DbType = (DbType ?? string.Empty).Trim();
        ConnectionString = (ConnectionString ?? string.Empty).Trim();
        AllowedTableNames = (AllowedTableNames ?? new List<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public sealed class SerialExecutionResourceProfile
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string PortName { get; set; } = string.Empty;

    public int BaudRate { get; set; } = 9600;

    public int DataBits { get; set; } = 8;

    public string StopBits { get; set; } = "One";

    public string Parity { get; set; } = "None";

    public void Normalize()
    {
        Id = (Id ?? string.Empty).Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? Id : Name.Trim();
        PortName = (PortName ?? string.Empty).Trim();
        StopBits = NormalizeStopBits(StopBits);
        Parity = NormalizeParity(Parity);
    }

    private static string NormalizeStopBits(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "ONE" or "1" => "One",
            "ONEPOINTFIVE" or "1.5" => "OnePointFive",
            "TWO" or "2" => "Two",
            _ => trimmed
        };
    }

    private static string NormalizeParity(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "NONE" => "None",
            "ODD" => "Odd",
            "EVEN" => "Even",
            _ => trimmed
        };
    }
}

public sealed class PlcExecutionResourceProfile
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string Protocol { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }

    public string CpuType { get; set; } = "S71200";

    public int Rack { get; set; }

    public int Slot { get; set; } = 1;

    public int UnitId { get; set; } = 1;

    public string ByteOrder { get; set; } = "Default";

    public string McAddressMode { get; set; } = "Default";

    public string HeartbeatAddress { get; set; } = string.Empty;

    public int HeartbeatIntervalMs { get; set; }

    public string Description { get; set; } = string.Empty;

    public bool AllowSandboxLiveTest { get; set; }

    public List<PlcExecutionResourceBinding> Bindings { get; set; } = new();

    public void Normalize()
    {
        Id = (Id ?? string.Empty).Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? Id : Name.Trim();
        Protocol = (Protocol ?? string.Empty).Trim();
        Host = (Host ?? string.Empty).Trim();
        CpuType = (CpuType ?? string.Empty).Trim();
        ByteOrder = NormalizeByteOrder(ByteOrder);
        McAddressMode = NormalizeMcAddressMode(McAddressMode);
        HeartbeatAddress = (HeartbeatAddress ?? string.Empty).Trim();
        Description = Description?.Trim() ?? string.Empty;
        if (HeartbeatIntervalMs < 0)
        {
            HeartbeatIntervalMs = 0;
        }

        Bindings = (Bindings ?? new List<PlcExecutionResourceBinding>())
            .OfType<PlcExecutionResourceBinding>()
            .ToList();
        foreach (var binding in Bindings)
        {
            binding.Normalize();
        }
    }

    public static string NormalizeByteOrder(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim().ToUpperInvariant();
        return trimmed switch
        {
            "" or "DEFAULT" => "Default",
            "ABCD" or "BIGENDIAN" => "ABCD",
            "BADC" => "BADC",
            "CDAB" => "CDAB",
            "DCBA" or "LITTLEENDIAN" => "DCBA",
            _ => trimmed
        };
    }

    public static string NormalizeMcAddressMode(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim().ToUpperInvariant();
        return trimmed switch
        {
            "IQF_OCTAL" or "IQF-OCTAL" or "IQFOCTAL" or "OCTAL" => "IqF_Octal",
            _ => "Default"
        };
    }
}

public sealed class PlcExecutionResourceBinding
{
    public string Address { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string DataType { get; set; } = "Word";

    public bool CanRead { get; set; } = true;

    public bool CanWrite { get; set; }

    public int MaxElementCount { get; set; } = 1;

    public List<string> AllowedFunctionCodes { get; set; } = new();

    public void Normalize()
    {
        Address = (Address ?? string.Empty).Trim();
        Name = Name?.Trim() ?? string.Empty;
        Description = Description?.Trim() ?? string.Empty;
        DataType = NormalizeDataType(DataType);
        AllowedFunctionCodes = (AllowedFunctionCodes ?? new List<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string NormalizeDataType(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Word";
        }

        return trimmed.ToUpperInvariant() switch
        {
            "BOOLEAN" or "BOOL" => "Bool",
            "BIT" => "Bit",
            "BYTE" => "Byte",
            "WORD" or "USHORT" or "UINT16" => "Word",
            "INT16" or "SHORT" => "Int16",
            "DWORD" or "UINT" or "UINT32" => "DWord",
            "INT32" or "INT" => "Int32",
            "FLOAT" or "REAL" or "SINGLE" => "Float",
            "LWORD" or "ULONG" or "UINT64" => "LWord",
            "INT64" or "LONG" => "Int64",
            "DOUBLE" or "LREAL" => "Double",
            "STRING" => "String",
            _ => trimmed
        };
    }
}

public class StorageConfig
{
    public string ImageSavePath { get; set; } = @"D:\VisionData\Images";

    public string SavePolicy { get; set; } = "NgOnly";

    public int RetentionDays { get; set; } = 30;

    public int MinFreeSpaceGb { get; set; } = 5;
}

public class RuntimeConfig
{
    public const int DefaultMissingMaterialTimeoutSeconds = 120;
    public const int DefaultConsecutiveFailureStopThreshold = 5;

    public bool AutoRun { get; set; }

    public Guid? AutoRunProjectId { get; set; }

    public string? AutoRunCameraId { get; set; }

    public int StopOnConsecutiveNg { get; set; }

    public int MissingMaterialTimeoutSeconds { get; set; } = DefaultMissingMaterialTimeoutSeconds;

    public bool ApplyProtectionRules { get; set; } = true;

    public int ConsecutiveFailureStopThreshold { get; set; } = DefaultConsecutiveFailureStopThreshold;

    public string? ProtectionStopPlcProfileId { get; set; }

    public string? ProtectionStopPlcAddress { get; set; }

    public string? ProtectionStopPlcValue { get; set; }

    public RuntimePreviewPilotConfig RuntimePreviewPilot { get; set; } = new();

    public void Normalize()
    {
        if (MissingMaterialTimeoutSeconds < 0)
        {
            MissingMaterialTimeoutSeconds = DefaultMissingMaterialTimeoutSeconds;
        }

        if (AutoRunProjectId == Guid.Empty)
        {
            AutoRunProjectId = null;
        }

        AutoRunCameraId = NormalizeOptional(AutoRunCameraId);
        ProtectionStopPlcProfileId = NormalizeOptional(ProtectionStopPlcProfileId);
        ProtectionStopPlcAddress = NormalizeOptional(ProtectionStopPlcAddress);
        ProtectionStopPlcValue = NormalizeOptional(ProtectionStopPlcValue);

        RuntimePreviewPilot ??= new RuntimePreviewPilotConfig();
        RuntimePreviewPilot.Normalize();
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class RuntimePreviewPilotConfig
{
    public const string ModeMetadataOnly = "metadata_only";
    public const int DefaultMaxPreviewArtifacts = 8;
    public const int DefaultMaxMetadataBytes = 16 * 1024;

    public bool Enabled { get; set; }

    public string Mode { get; set; } = ModeMetadataOnly;

    public List<string> AllowedCameraBindingIds { get; set; } = new();

    public List<string> AllowedModelIds { get; set; } = new();

    public List<string> AllowedTemplateIds { get; set; } = new();

    public List<string> AllowedFlowIds { get; set; } = new();

    public List<string> AllowedResourceRoots { get; set; } = new();

    public int MaxPreviewArtifacts { get; set; } = DefaultMaxPreviewArtifacts;

    public int MaxMetadataBytes { get; set; } = DefaultMaxMetadataBytes;

    public bool FallbackToOffline { get; set; } = true;

    public bool DenyExternalPath { get; set; } = true;

    public bool DenyImageBytes { get; set; } = true;

    public void Normalize()
    {
        Mode = NormalizeMode(Mode);
        AllowedCameraBindingIds = NormalizeAllowlist(AllowedCameraBindingIds);
        AllowedModelIds = NormalizeAllowlist(AllowedModelIds);
        AllowedTemplateIds = NormalizeAllowlist(AllowedTemplateIds);
        AllowedFlowIds = NormalizeAllowlist(AllowedFlowIds);
        AllowedResourceRoots = NormalizeAllowlist(AllowedResourceRoots);
        MaxPreviewArtifacts = MaxPreviewArtifacts <= 0
            ? DefaultMaxPreviewArtifacts
            : Math.Min(MaxPreviewArtifacts, 50);
        MaxMetadataBytes = MaxMetadataBytes <= 0
            ? DefaultMaxMetadataBytes
            : Math.Min(MaxMetadataBytes, 512 * 1024);
    }

    public RuntimePreviewPilotConfig CloneNormalized()
    {
        var clone = new RuntimePreviewPilotConfig
        {
            Enabled = Enabled,
            Mode = Mode,
            AllowedCameraBindingIds = AllowedCameraBindingIds.ToList(),
            AllowedModelIds = AllowedModelIds.ToList(),
            AllowedTemplateIds = AllowedTemplateIds.ToList(),
            AllowedFlowIds = AllowedFlowIds.ToList(),
            AllowedResourceRoots = AllowedResourceRoots.ToList(),
            MaxPreviewArtifacts = MaxPreviewArtifacts,
            MaxMetadataBytes = MaxMetadataBytes,
            FallbackToOffline = FallbackToOffline,
            DenyExternalPath = DenyExternalPath,
            DenyImageBytes = DenyImageBytes
        };
        clone.Normalize();
        return clone;
    }

    public static string NormalizeMode(string? mode)
    {
        return string.Equals(mode?.Trim(), ModeMetadataOnly, StringComparison.OrdinalIgnoreCase)
            ? ModeMetadataOnly
            : ModeMetadataOnly;
    }

    public static List<string> NormalizeAllowlist(IEnumerable<string>? values)
    {
        if (values == null)
        {
            return new List<string>();
        }

        return values
            .Select(NormalizeResourceKey)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToList()!;
    }

    public static string? NormalizeResourceKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (IsWildcard(trimmed) || LooksUnsafeResourceKey(trimmed))
        {
            return null;
        }

        return trimmed.ToLowerInvariant();
    }

    public static bool IsAllowedToken(string? value)
    {
        return NormalizeResourceKey(value) != null;
    }

    public static bool LooksUnsafeResourceKey(string value)
    {
        return value.Contains("..", StringComparison.Ordinal) ||
               value.Contains("*", StringComparison.Ordinal) ||
               value.Contains(":\\", StringComparison.Ordinal) ||
               value.Contains(":/", StringComparison.Ordinal) ||
               value.Contains("\\", StringComparison.Ordinal) ||
               value.Contains("/", StringComparison.Ordinal) ||
               value.Contains("base64", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("token", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("api-key", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("http", StringComparison.OrdinalIgnoreCase) ||
               RuntimePreviewPilotConfigRegexes.IpAddressLikeRegex.IsMatch(value);
    }

    private static bool IsWildcard(string value)
    {
        return value == "*" ||
               value.Equals("all", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("any", StringComparison.OrdinalIgnoreCase);
    }
}

file static class RuntimePreviewPilotConfigRegexes
{
    public static readonly Regex IpAddressLikeRegex = new(
        @"^(?:\d{1,3}\.){3}\d{1,3}(?::\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
}

public static class RuntimePreviewPilotConfigValidator
{
    public static IReadOnlyList<string> Validate(RuntimePreviewPilotConfig? config)
    {
        if (config == null)
        {
            return ["RuntimePreviewPilot config is required."];
        }

        var failures = new List<string>();
        if (!string.Equals(config.Mode, RuntimePreviewPilotConfig.ModeMetadataOnly, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("RuntimePreviewPilot:Mode must be metadata_only.");
        }

        ValidateAllowlist(config.AllowedCameraBindingIds, "AllowedCameraBindingIds", failures);
        ValidateAllowlist(config.AllowedModelIds, "AllowedModelIds", failures);
        ValidateAllowlist(config.AllowedTemplateIds, "AllowedTemplateIds", failures);
        ValidateAllowlist(config.AllowedFlowIds, "AllowedFlowIds", failures);
        ValidateAllowlist(config.AllowedResourceRoots, "AllowedResourceRoots", failures);

        if (config.MaxPreviewArtifacts < 1)
        {
            failures.Add("RuntimePreviewPilot:MaxPreviewArtifacts must be positive.");
        }

        if (config.MaxMetadataBytes < 1)
        {
            failures.Add("RuntimePreviewPilot:MaxMetadataBytes must be positive.");
        }

        if (!config.DenyExternalPath)
        {
            failures.Add("RuntimePreviewPilot:DenyExternalPath must remain true for v0.8.");
        }

        if (!config.DenyImageBytes)
        {
            failures.Add("RuntimePreviewPilot:DenyImageBytes must remain true for v0.8.");
        }

        return failures;
    }

    private static void ValidateAllowlist(
        IEnumerable<string>? values,
        string fieldName,
        ICollection<string> failures)
    {
        foreach (var value in values ?? [])
        {
            if (!RuntimePreviewPilotConfig.IsAllowedToken(value))
            {
                failures.Add($"RuntimePreviewPilot:{fieldName} contains an unsafe or wildcard resource token.");
            }
        }
    }
}

public class SecurityConfig
{
    public int PasswordMinLength { get; set; } = 6;

    public int SessionTimeoutMinutes { get; set; } = 30;

    public int LoginFailureLockoutCount { get; set; } = 5;
}

public class CameraBindingConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string DisplayName { get; set; } = "Camera";

    public string Description { get; set; } = string.Empty;

    public string SerialNumber { get; set; } = string.Empty;

    public string IpAddress { get; set; } = string.Empty;

    public string Manufacturer { get; set; } = "Huaray";

    public string ModelName { get; set; } = string.Empty;

    public string InterfaceType { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public double ExposureTimeUs { get; set; } = 5000.0;

    public double GainDb { get; set; } = 1.0;

    public string PixelFormat { get; set; } = ClearVision.Product.Core.Cameras.CameraPixelFormatExtensions.DefaultPixelFormat;

    public string TriggerMode { get; set; } = "Software";

    public string HardwareTriggerSource { get; set; } = "Line0";

    public string SoftwareTriggerSource { get; set; } = "Manual";

    public int EnterPhotoelectricDebounceMs { get; set; } = 200;

    public int EnterPhotoelectricTimeoutMs { get; set; } = 30000;

    public bool IgnoreEnterTriggerWhileBusy { get; set; } = true;

    public string EnterPhotoelectricDeviceId { get; set; } = string.Empty;

    public string SerialPhotoelectricPortName { get; set; } = string.Empty;

    public int SerialPhotoelectricBaudRate { get; set; } = 9600;

    public int SerialPhotoelectricDebounceMs { get; set; } = 200;

    public int SerialPhotoelectricTimeoutMs { get; set; } = 30000;

    public bool IgnoreSerialPhotoelectricTriggerWhileBusy { get; set; } = true;

    public int TargetFrameRateFps { get; set; } = ClearVision.Product.Core.Cameras.CameraTriggerModeExtensions.DefaultTargetFrameRateFps;

    public ContinuousInspectionConfig ContinuousInspection { get; set; } = new();

    public void Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N")[..8] : Id.Trim();
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? "Camera" : DisplayName.Trim();
        Description = Description?.Trim() ?? string.Empty;
        SerialNumber = SerialNumber?.Trim() ?? string.Empty;
        IpAddress = IpAddress?.Trim() ?? string.Empty;
        Manufacturer = string.IsNullOrWhiteSpace(Manufacturer) ? "Huaray" : Manufacturer.Trim();
        ModelName = ModelName?.Trim() ?? string.Empty;
        InterfaceType = InterfaceType?.Trim() ?? string.Empty;
        PixelFormat = ClearVision.Product.Core.Cameras.CameraPixelFormatExtensions.ToConfigValue(
            ClearVision.Product.Core.Cameras.CameraPixelFormatExtensions.Normalize(PixelFormat));
        TriggerMode = ClearVision.Product.Core.Cameras.CameraTriggerModeExtensions.ToConfigValue(
            ClearVision.Product.Core.Cameras.CameraTriggerModeExtensions.Normalize(TriggerMode));
        HardwareTriggerSource = ClearVision.Product.Core.Cameras.CameraHardwareTriggerSourceExtensions.Normalize(HardwareTriggerSource);
        SoftwareTriggerSource = ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.ToConfigValue(
            ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.Normalize(SoftwareTriggerSource));
        EnterPhotoelectricDebounceMs = ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.NormalizeEnterPhotoelectricDebounceMs(EnterPhotoelectricDebounceMs);
        EnterPhotoelectricTimeoutMs = ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.NormalizeEnterPhotoelectricTimeoutMs(EnterPhotoelectricTimeoutMs);
        EnterPhotoelectricDeviceId = EnterPhotoelectricDeviceId?.Trim() ?? string.Empty;
        SerialPhotoelectricPortName = SerialPhotoelectricPortName?.Trim() ?? string.Empty;
        SerialPhotoelectricBaudRate = ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.NormalizeSerialPhotoelectricBaudRate(SerialPhotoelectricBaudRate);
        SerialPhotoelectricDebounceMs = ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.NormalizeSerialPhotoelectricDebounceMs(SerialPhotoelectricDebounceMs);
        SerialPhotoelectricTimeoutMs = ClearVision.Product.Core.Cameras.CameraSoftwareTriggerSourceExtensions.NormalizeSerialPhotoelectricTimeoutMs(SerialPhotoelectricTimeoutMs);
        TargetFrameRateFps = ClearVision.Product.Core.Cameras.CameraTriggerModeExtensions.NormalizeTargetFrameRate(TargetFrameRateFps);
        ContinuousInspection ??= new ContinuousInspectionConfig();
        ContinuousInspection.Normalize();
    }
}
