// PlcClientFactory.cs
// PLC 客户端工厂
// 作者：蘅芜君

using System.Globalization;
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
    public static IPlcClient CreateSiemensS7(
        string ipAddress,
        SiemensCpuType cpuType = SiemensCpuType.S71200,
        int rack = 0,
        int slot = 1,
        ILogger? logger = null)
    {
        ValidateRackAndSlot(rack, slot);
        return new SiemensS7Client(ipAddress, cpuType, rack, slot, logger);
    }

    public static IPlcClient CreateMitsubishiMc(
        string ipAddress,
        ILogger? logger = null)
    {
        return new MitsubishiMcClient(ipAddress, logger);
    }

    public static IPlcClient CreateOmronFins(
        string ipAddress,
        ILogger? logger = null)
    {
        return new OmronFinsClient(ipAddress, logger);
    }

    /// <summary>
    /// 从连接字符串创建客户端
    /// 格式: S7://192.168.0.1:102?cpu=S7-1200&rack=0&slot=1
    ///       MC://192.168.3.1:5002
    ///       FINS://192.168.250.1:9600
    /// </summary>
    public static IPlcClient CreateFromConnectionString(string connectionString, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("连接字符串不能为空", nameof(connectionString));

        if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException(
                $"无效的 PLC 连接字符串: '{connectionString}'。示例: S7://192.168.0.1:102?cpu=S7-1200&rack=0&slot=1",
                nameof(connectionString));
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new ArgumentException(
                $"PLC 连接字符串缺少主机地址: '{connectionString}'",
                nameof(connectionString));
        }

        var protocol = uri.Scheme.ToUpperInvariant();
        var queryParams = System.Web.HttpUtility.ParseQueryString(uri.Query);

        return protocol switch
        {
            "S7" => CreateS7FromUri(uri, queryParams, logger),
            "MC" => CreateMcFromUri(uri, logger),
            "FINS" => CreateFinsFromUri(uri, logger),
            _ => throw new NotSupportedException($"不支持的协议类型: {protocol}")
        };
    }

    private static IPlcClient CreateS7FromUri(
        Uri uri,
        System.Collections.Specialized.NameValueCollection queryParams,
        ILogger? logger)
    {
        var ipAddress = uri.Host;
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
        var slot = 1;
        if (!string.IsNullOrWhiteSpace(slotRaw) &&
            !int.TryParse(slotRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
        {
            throw new ArgumentException($"S7连接字符串参数 slot 无效: '{slotRaw}'，必须为整数");
        }

        ValidateRackAndSlot(rack, slot);

        var client = new SiemensS7Client(ipAddress, cpuType, rack, slot, logger);
        if (uri.Port > 0)
            client.Port = uri.Port;

        return client;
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

    private static void ValidateRackAndSlot(int rack, int slot)
    {
        if (rack is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(rack), rack, "S7 Rack 必须在 0-15 之间");

        if (slot is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "S7 Slot 必须在 0-15 之间");
    }

    private static IPlcClient CreateMcFromUri(Uri uri, ILogger? logger)
    {
        var client = new MitsubishiMcClient(uri.Host, logger);
        if (uri.Port > 0)
            client.Port = uri.Port;

        return client;
    }

    private static IPlcClient CreateFinsFromUri(Uri uri, ILogger? logger)
    {
        var client = new OmronFinsClient(uri.Host, logger);
        if (uri.Port > 0)
            client.Port = uri.Port;

        return client;
    }
}
