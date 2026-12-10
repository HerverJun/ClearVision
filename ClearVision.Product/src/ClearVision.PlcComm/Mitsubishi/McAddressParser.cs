using System.Globalization;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;

namespace ClearVision.PlcComm.Mitsubishi;

public class McAddressParser : IAddressParser
{
    private const int MaxMcAddress = 0xFFFFFF;

    private sealed record DeviceInfo(byte Code, int NumberBase, PlcDataType DataType);

    private static readonly Dictionary<string, DeviceInfo> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["D"] = new(0xA8, 10, PlcDataType.Word),
        ["W"] = new(0xB4, 16, PlcDataType.Word),
        ["R"] = new(0xAF, 10, PlcDataType.Word),
        ["ZR"] = new(0xB0, 10, PlcDataType.Word),
        ["SD"] = new(0xA9, 10, PlcDataType.Word),
        ["SW"] = new(0xB5, 16, PlcDataType.Word),
        ["TN"] = new(0xC2, 10, PlcDataType.Word),
        ["CN"] = new(0xC5, 10, PlcDataType.Word),
        ["Z"] = new(0xCC, 10, PlcDataType.Word),

        ["M"] = new(0x90, 10, PlcDataType.Bit),
        ["L"] = new(0x92, 10, PlcDataType.Bit),
        ["B"] = new(0xA0, 16, PlcDataType.Bit),
        ["X"] = new(0x9C, 16, PlcDataType.Bit),
        ["Y"] = new(0x9D, 16, PlcDataType.Bit),
        ["F"] = new(0x93, 10, PlcDataType.Bit),
        ["V"] = new(0x94, 10, PlcDataType.Bit),
        ["S"] = new(0x98, 10, PlcDataType.Bit),
        ["SM"] = new(0x91, 10, PlcDataType.Bit),
        ["SB"] = new(0xA1, 16, PlcDataType.Bit),
        ["TS"] = new(0xC1, 10, PlcDataType.Bit),
        ["TC"] = new(0xC0, 10, PlcDataType.Bit),
        ["CS"] = new(0xC4, 10, PlcDataType.Bit),
        ["CC"] = new(0xC3, 10, PlcDataType.Bit),
        ["DX"] = new(0xA2, 16, PlcDataType.Bit),
        ["DY"] = new(0xA3, 16, PlcDataType.Bit)
    };

    // 按长度降序匹配已知软元件前缀，避免贪婪正则将十六进制地址字符（A-F）误吞入前缀
    private static readonly string[] OrderedPrefixes = Devices.Keys
        .OrderByDescending(key => key.Length)
        .ThenBy(key => key, StringComparer.Ordinal)
        .ToArray();

    public OperateResult<PlcAddress> Parse(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return OperateResult<PlcAddress>.Failure("Address cannot be empty.");
        }

        var normalized = address.Trim().ToUpperInvariant();
        if (!TryMatchPrefix(normalized, out var prefix, out var numberText))
        {
            return OperateResult<PlcAddress>.Failure($"Invalid or unsupported MC address format: {normalized}");
        }

        if (string.IsNullOrEmpty(numberText))
        {
            return OperateResult<PlcAddress>.Failure($"MC address is missing number part: {normalized}");
        }

        var device = Devices[prefix];
        if (!TryParseAddress(numberText, device.NumberBase, out var startAddress))
        {
            return OperateResult<PlcAddress>.Failure($"Invalid MC address number for {prefix}: {numberText}");
        }

        if (startAddress < 0 || startAddress > MaxMcAddress)
        {
            return OperateResult<PlcAddress>.Failure(
                $"MC address {normalized} exceeds valid range 0..0x{MaxMcAddress:X}.");
        }

        return OperateResult<PlcAddress>.Success(new PlcAddress
        {
            AreaType = prefix,
            StartAddress = startAddress,
            BitOffset = -1,
            DataType = device.DataType,
            DeviceCode = device.Code
        });
    }

    public bool TryParse(string address, out PlcAddress result)
    {
        var parseResult = Parse(address);
        if (parseResult.IsSuccess && parseResult.Content != null)
        {
            result = parseResult.Content;
            return true;
        }

        result = new PlcAddress();
        return false;
    }

    public string ToAddressString(PlcAddress address)
    {
        var prefix = address.AreaType.ToUpperInvariant();
        if (!Devices.TryGetValue(prefix, out var device))
        {
            return address.ToString();
        }

        var number = device.NumberBase == 16
            ? address.StartAddress.ToString("X", CultureInfo.InvariantCulture)
            : address.StartAddress.ToString(CultureInfo.InvariantCulture);
        return prefix + number;
    }

    public bool IsValidAddress(string address)
    {
        return Parse(address).IsSuccess;
    }

    public static byte GetDeviceCode(string prefix)
    {
        return Devices.TryGetValue(prefix.ToUpperInvariant(), out var device) ? device.Code : (byte)0;
    }

    private static bool TryMatchPrefix(string normalized, out string prefix, out string numberText)
    {
        foreach (var candidate in OrderedPrefixes)
        {
            if (!normalized.StartsWith(candidate, StringComparison.Ordinal))
            {
                continue;
            }

            var remainder = normalized[candidate.Length..];
            if (remainder.Length == 0)
            {
                continue;
            }

            var device = Devices[candidate];
            if (IsValidNumberCharacters(remainder, device.NumberBase))
            {
                prefix = candidate;
                numberText = remainder;
                return true;
            }
        }

        prefix = string.Empty;
        numberText = string.Empty;
        return false;
    }

    private static bool IsValidNumberCharacters(string text, int numberBase)
    {
        foreach (var ch in text)
        {
            var valid = numberBase == 16
                ? ch is (>= '0' and <= '9') or (>= 'A' and <= 'F')
                : ch is >= '0' and <= '9';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseAddress(string value, int numberBase, out int address)
    {
        var style = numberBase == 16 ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        return int.TryParse(value, style, CultureInfo.InvariantCulture, out address) && address >= 0;
    }
}
