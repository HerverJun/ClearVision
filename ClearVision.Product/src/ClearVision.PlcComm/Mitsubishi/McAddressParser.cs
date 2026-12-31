using System.Globalization;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;

namespace ClearVision.PlcComm.Mitsubishi;

public enum McAddressMode
{
    /// <summary>
    /// 默认模式（MELSEC Q / L / iQ-R）：X/Y 使用 16 进制地址。
    /// </summary>
    Default = 0,

    /// <summary>
    /// 三菱 iQ-F / FX 系列模式（FX3U / FX5U）：X/Y 使用 8 进制地址（拒绝 X8/X9 等非八进制编号）。
    /// </summary>
    IqF_Octal = 1
}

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

    public McAddressParser(McAddressMode addressMode = McAddressMode.Default)
    {
        AddressMode = addressMode;
    }

    public McAddressMode AddressMode { get; }

    public static McAddressMode ParseAddressMode(string? rawMode)
    {
        var normalized = (rawMode ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "" or "DEFAULT" => McAddressMode.Default,
            "IQF_OCTAL" or "IQF-OCTAL" or "IQFOCTAL" or "OCTAL" => McAddressMode.IqF_Octal,
            _ => throw new ArgumentException(
                $"不支持的 MC 地址模式: '{rawMode}'。仅支持 Default 或 IqF_Octal。",
                nameof(rawMode))
        };
    }

    public static bool TryParseAddressMode(string? rawMode, out McAddressMode mode)
    {
        var normalized = (rawMode ?? string.Empty).Trim().ToUpperInvariant();
        switch (normalized)
        {
            case "":
            case "DEFAULT":
                mode = McAddressMode.Default;
                return true;
            case "IQF_OCTAL":
            case "IQF-OCTAL":
            case "IQFOCTAL":
            case "OCTAL":
                mode = McAddressMode.IqF_Octal;
                return true;
            default:
                mode = McAddressMode.Default;
                return false;
        }
    }

    public OperateResult<PlcAddress> Parse(string address) => Parse(address, AddressMode);

    public OperateResult<PlcAddress> Parse(string address, McAddressMode addressMode)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return OperateResult<PlcAddress>.Failure("Address cannot be empty.");
        }

        var normalized = address.Trim().ToUpperInvariant();
        if (!TryMatchPrefix(normalized, addressMode, out var prefix, out var numberText, out var octalError))
        {
            return OperateResult<PlcAddress>.Failure(
                octalError ?? $"Invalid or unsupported MC address format: {normalized}");
        }

        if (string.IsNullOrEmpty(numberText))
        {
            return OperateResult<PlcAddress>.Failure($"MC address is missing number part: {normalized}");
        }

        var device = Devices[prefix];
        var numberBase = GetEffectiveNumberBase(prefix, device.NumberBase, addressMode);
        if (!TryParseAddress(numberText, numberBase, out var startAddress))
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

    public bool TryParse(string address, out PlcAddress result) => TryParse(address, AddressMode, out result);

    public bool TryParse(string address, McAddressMode addressMode, out PlcAddress result)
    {
        var parseResult = Parse(address, addressMode);
        if (parseResult.IsSuccess && parseResult.Content != null)
        {
            result = parseResult.Content;
            return true;
        }

        result = new PlcAddress();
        return false;
    }

    public string ToAddressString(PlcAddress address) => ToAddressString(address, AddressMode);

    public string ToAddressString(PlcAddress address, McAddressMode addressMode)
    {
        var prefix = address.AreaType.ToUpperInvariant();
        if (!Devices.TryGetValue(prefix, out var device))
        {
            return address.ToString();
        }

        var numberBase = GetEffectiveNumberBase(prefix, device.NumberBase, addressMode);
        var number = numberBase switch
        {
            16 => address.StartAddress.ToString("X", CultureInfo.InvariantCulture),
            8 => Convert.ToString(address.StartAddress, 8).ToUpperInvariant(),
            _ => address.StartAddress.ToString(CultureInfo.InvariantCulture)
        };
        return prefix + number;
    }

    public bool IsValidAddress(string address) => IsValidAddress(address, AddressMode);

    public bool IsValidAddress(string address, McAddressMode addressMode) => Parse(address, addressMode).IsSuccess;

    private static int GetEffectiveNumberBase(string prefix, int defaultBase, McAddressMode addressMode) =>
        addressMode == McAddressMode.IqF_Octal && prefix is "X" or "Y"
            ? 8
            : defaultBase;

    private static bool TryMatchPrefix(
        string normalized,
        McAddressMode addressMode,
        out string prefix,
        out string numberText,
        out string? octalError)
    {
        octalError = null;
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
            var numberBase = GetEffectiveNumberBase(candidate, device.NumberBase, addressMode);
            if (IsValidNumberCharacters(remainder, numberBase))
            {
                prefix = candidate;
                numberText = remainder;
                return true;
            }

            if (numberBase == 8 && IsValidNumberCharacters(remainder, 16))
            {
                octalError =
                    $"Invalid MC address '{normalized}' in IqF_Octal mode: {candidate} uses octal numbering (0-7 only; X8/X9 and hex digits are invalid).";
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
            var valid = numberBase switch
            {
                16 => ch is (>= '0' and <= '9') or (>= 'A' and <= 'F'),
                8 => ch is >= '0' and <= '7',
                _ => ch is >= '0' and <= '9'
            };
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseAddress(string value, int numberBase, out int address)
    {
        if (numberBase == 8)
        {
            long acc = 0;
            foreach (var ch in value)
            {
                if (ch is < '0' or > '7')
                {
                    address = 0;
                    return false;
                }

                acc = (acc << 3) + (ch - '0');
                if (acc > MaxMcAddress)
                {
                    address = 0;
                    return false;
                }
            }

            address = (int)acc;
            return true;
        }

        var style = numberBase == 16 ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        return int.TryParse(value, style, CultureInfo.InvariantCulture, out address) && address >= 0;
    }
}
