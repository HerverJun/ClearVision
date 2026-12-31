// PlcClientFactory.cs
// PLC 客户端工厂

using System.Collections.Specialized;
using System.Globalization;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using ClearVision.PlcComm.Siemens;
using Microsoft.Extensions.Logging;

namespace ClearVision.PlcComm;

/// <summary>
/// PLC 客户端工厂
/// 用于根据配置创建对应的 PLC 客户端实例
/// </summary>
public static class PlcClientFactory
{
    private static readonly HashSet<string> AllowedS7QueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "cpu",
        "rack",
        "slot",
        "byteOrder",
        "heartbeatAddress"
    };

    private static readonly HashSet<string> AllowedMcQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "byteOrder",
        "heartbeatAddress",
        "mcAddressMode"
    };

    private static readonly HashSet<string> AllowedFinsQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "byteOrder",
        "heartbeatAddress",
        "localNode",
        "remoteNode"
    };

    /// <summary>
    /// 获取西门子各系列 CPU 的默认机架槽位（默认 Rack=0）。
    /// S7-1200 / S7-1500 / S7-200 / S7-200 Smart 默认 Slot=1（S7-200/Smart 使用 TSAP 寻址）；
    /// S7-300 固定为 Slot=2；
    /// S7-400 默认 Slot=3（双宽电源占 0-1 槽时的常规 CPU 槽位；若实际硬件组态 CPU 在 2 号槽或 H 冗余站，请显式指定 slot 参数）。
    /// </summary>
    public static int GetDefaultSlot(SiemensCpuType cpuType) =>
        cpuType switch
        {
            SiemensCpuType.S7300 => 2,
            SiemensCpuType.S7400 => 3,
            _ => 1
        };

    public static IPlcClient CreateSiemensS7(
        string ipAddress,
        SiemensCpuType cpuType = SiemensCpuType.S71200,
        int rack = 0,
        int? slot = null,
        ILogger? logger = null,
        IByteTransform? byteTransform = null)
    {
        ValidateIpAddress(ipAddress);
        var effectiveSlot = slot ?? GetDefaultSlot(cpuType);
        ValidateRackAndSlot(rack, effectiveSlot);
        var client = new SiemensS7Client(ipAddress.Trim(), cpuType, rack, effectiveSlot, logger);
        if (byteTransform != null)
            client.ByteTransform = byteTransform;
        return client;
    }

    public static IPlcClient CreateMitsubishiMc(
        string ipAddress,
        ILogger? logger = null,
        IByteTransform? byteTransform = null) =>
        CreateMitsubishiMc(ipAddress, logger, byteTransform, McAddressMode.Default);

    public static IPlcClient CreateMitsubishiMc(
        string ipAddress,
        ILogger? logger,
        IByteTransform? byteTransform,
        McAddressMode addressMode)
    {
        ValidateIpAddress(ipAddress);
        var client = new MitsubishiMcClient(ipAddress.Trim(), logger, addressMode);
        if (byteTransform != null)
            client.ByteTransform = byteTransform;
        return client;
    }

    public static IPlcClient CreateOmronFins(
        string ipAddress,
        ILogger? logger = null,
        IByteTransform? byteTransform = null) =>
        CreateOmronFins(ipAddress, logger, byteTransform, localNode: 0, remoteNode: 0);

    public static IPlcClient CreateOmronFins(
        string ipAddress,
        ILogger? logger,
        IByteTransform? byteTransform,
        byte localNode,
        byte remoteNode)
    {
        ValidateIpAddress(ipAddress);
        var client = new OmronFinsClient(ipAddress.Trim(), logger, localNode, remoteNode);
        if (byteTransform != null)
            client.ByteTransform = byteTransform;
        return client;
    }

    /// <summary>
    /// 按名称解析自定义字节序转换器；Default/空字符串返回 null 表示保留协议默认字节序。
    /// </summary>
    public static IByteTransform? ResolveByteTransform(string? byteOrder)
    {
        var normalized = (byteOrder ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "" or "DEFAULT" => null,
            "ABCD" or "BIGENDIAN" => BigEndianTransform.Instance,
            "DCBA" or "LITTLEENDIAN" => LittleEndianTransform.Instance,
            "CDAB" => WordSwappedBigEndianTransform.Instance,
            "BADC" => WordSwappedLittleEndianTransform.Instance,
            _ => throw new ArgumentException(
                $"不支持的字节序: '{byteOrder}'。仅支持 Default、ABCD、BADC、CDAB、DCBA。",
                nameof(byteOrder))
        };
    }

    /// <summary>
    /// 为已创建的 PLC 客户端应用自定义字节序（Default/空时保持默认）。
    /// </summary>
    public static IPlcClient ApplyByteOrder(this IPlcClient client, string? byteOrder)
    {
        ArgumentNullException.ThrowIfNull(client);
        var custom = ResolveByteTransform(byteOrder);
        if (custom != null)
        {
            client.ByteTransform = custom;
        }

        return client;
    }

    /// <summary>
    /// 从连接字符串创建客户端
    /// 格式: S7://192.168.0.1:102?cpu=S7-1200&rack=0&slot=1
    ///       S7://[::1]:102?cpu=S7-300
    ///       MC://192.168.3.1:5002?byteOrder=DCBA
    ///       FINS://192.168.250.1:9600?byteOrder=CDAB
    /// </summary>
    public static IPlcClient CreateFromConnectionString(string connectionString, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("连接字符串不能为空", nameof(connectionString));

        if (!Uri.TryCreate(connectionString.Trim(), UriKind.Absolute, out var uri))
        {
            throw new ArgumentException(
                $"无效的 PLC 连接字符串: '{connectionString}'。示例: S7://192.168.0.1:102?cpu=S7-1200&rack=0&slot=1",
                nameof(connectionString));
        }

        // 使用 DnsSafeHost 自动去除 IPv6 字面量方括号（如 [::1] -> ::1）
        var host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException(
                $"PLC 连接字符串缺少主机地址: '{connectionString}'",
                nameof(connectionString));
        }

        if (uri.Port == 0 || uri.Port > 65535)
        {
            throw new ArgumentException(
                $"PLC 连接字符串端口无效 ({uri.Port})，有效范围为 1-65535。",
                nameof(connectionString));
        }

        var protocol = uri.Scheme.ToUpperInvariant();
        var queryParams = System.Web.HttpUtility.ParseQueryString(uri.Query);

        return protocol switch
        {
            "S7" => CreateS7FromUri(uri, host, queryParams, logger),
            "MC" => CreateMcFromUri(uri, host, queryParams, logger),
            "FINS" => CreateFinsFromUri(uri, host, queryParams, logger),
            _ => throw new NotSupportedException($"不支持的协议类型: {protocol}")
        };
    }

    private static IPlcClient CreateS7FromUri(
        Uri uri,
        string host,
        NameValueCollection queryParams,
        ILogger? logger)
    {
        ValidateQueryKeys(queryParams, AllowedS7QueryKeys, "S7");

        var cpuRaw = queryParams["cpu"];
        var cpuType = ParseSiemensCpuType(cpuRaw);

        var rackRaw = queryParams["rack"];
        var rack = 0;
        if (!string.IsNullOrWhiteSpace(rackRaw) &&
            !int.TryParse(rackRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out rack))
        {
            throw new ArgumentException($"S7连接字符串参数 rack 无效: '{rackRaw}'，必须为整数");
        }

        var slotRaw = queryParams["slot"];
        var slot = GetDefaultSlot(cpuType);
        if (!string.IsNullOrWhiteSpace(slotRaw) &&
            !int.TryParse(slotRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
        {
            throw new ArgumentException($"S7连接字符串参数 slot 无效: '{slotRaw}'，必须为整数");
        }

        ValidateRackAndSlot(rack, slot);

        var customTransform = ResolveByteTransform(queryParams["byteOrder"]);
        var client = new SiemensS7Client(host, cpuType, rack, slot, logger);
        if (uri.Port > 0)
            client.Port = uri.Port;
        if (customTransform != null)
            client.ByteTransform = customTransform;
        ApplyOptionalHeartbeat(client, queryParams);

        return client;
    }

    private static IPlcClient CreateMcFromUri(
        Uri uri,
        string host,
        NameValueCollection queryParams,
        ILogger? logger)
    {
        ValidateQueryKeys(queryParams, AllowedMcQueryKeys, "MC");
        var customTransform = ResolveByteTransform(queryParams["byteOrder"]);
        var addressMode = McAddressParser.ParseAddressMode(queryParams["mcAddressMode"]);
        var client = new MitsubishiMcClient(host, logger, addressMode);
        if (uri.Port > 0)
            client.Port = uri.Port;
        if (customTransform != null)
            client.ByteTransform = customTransform;
        ApplyOptionalHeartbeat(client, queryParams);

        return client;
    }

    private static IPlcClient CreateFinsFromUri(
        Uri uri,
        string host,
        NameValueCollection queryParams,
        ILogger? logger)
    {
        ValidateQueryKeys(queryParams, AllowedFinsQueryKeys, "FINS");
        var customTransform = ResolveByteTransform(queryParams["byteOrder"]);
        var localNode = ParseFinsNode(queryParams["localNode"], "localNode");
        var remoteNode = ParseFinsNode(queryParams["remoteNode"], "remoteNode");
        var client = new OmronFinsClient(host, logger, localNode, remoteNode);
        if (uri.Port > 0)
            client.Port = uri.Port;
        if (customTransform != null)
            client.ByteTransform = customTransform;
        ApplyOptionalHeartbeat(client, queryParams);

        return client;
    }

    private static byte ParseFinsNode(string? raw, string paramName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed is < 0 or > 254)
        {
            throw new ArgumentException($"FINS 连接字符串参数 {paramName} 无效: '{raw}'，必须为 0（自动）或 1-254。");
        }

        return (byte)parsed;
    }

    private static void ApplyOptionalHeartbeat(IPlcClient client, NameValueCollection queryParams)
    {
        var heartbeat = queryParams["heartbeatAddress"];
        if (!string.IsNullOrWhiteSpace(heartbeat))
        {
            client.HeartbeatAddress = heartbeat.Trim();
        }
    }

    private static void ValidateQueryKeys(
        NameValueCollection queryParams,
        HashSet<string> allowedKeys,
        string protocol)
    {
        foreach (string? key in queryParams.AllKeys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException($"{protocol} 连接字符串包含非法无名查询参数。");
            }

            if (!allowedKeys.Contains(key))
            {
                throw new ArgumentException(
                    $"{protocol} 连接字符串包含不支持的查询参数: '{key}'。");
            }
        }
    }

    private static SiemensCpuType ParseSiemensCpuType(string? cpuRaw)
    {
        if (string.IsNullOrWhiteSpace(cpuRaw))
        {
            return SiemensCpuType.S71200;
        }

        var normalized = cpuRaw.Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

        return normalized switch
        {
            "S7200" => SiemensCpuType.S7200,
            "S7200SMART" => SiemensCpuType.S7200Smart,
            "S7300" => SiemensCpuType.S7300,
            "S7400" => SiemensCpuType.S7400,
            "S71200" => SiemensCpuType.S71200,
            "S71500" => SiemensCpuType.S71500,
            _ => throw new ArgumentException($"不支持的西门子 CPU 类型: '{cpuRaw}'")
        };
    }

    private static void ValidateIpAddress(string ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            throw new ArgumentException("IP 地址不能为空", nameof(ipAddress));
    }

    private static void ValidateRackAndSlot(int rack, int slot)
    {
        if (rack is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(rack), rack, "S7 Rack 必须在 0-15 之间");

        if (slot is < 0 or > 31)
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "S7 Slot 必须在 0-31 之间");
    }
}
