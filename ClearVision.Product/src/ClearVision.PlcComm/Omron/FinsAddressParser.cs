using System.Globalization;
using System.Text.RegularExpressions;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;

namespace ClearVision.PlcComm.Omron;

public class FinsAddressParser : IAddressParser
{
    public const ushort CounterAddressOffset = 0x8000;

    private static readonly Dictionary<string, (byte wordCode, byte bitCode)> AreaCodes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["CIO"] = (0xB0, 0x30),
            ["WR"] = (0xB1, 0x31),
            ["HR"] = (0xB2, 0x32),
            ["AR"] = (0xB3, 0x33),
            ["DM"] = (0x82, 0x02),
            ["D"] = (0x82, 0x02),
            ["TIM"] = (0x89, 0x09),
            ["CNT"] = (0x89, 0x09)
        };

    private static readonly Dictionary<string, int> MaxAddresses =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["CIO"] = 6143,
            ["WR"] = 511,
            ["HR"] = 511,
            ["AR"] = 959,
            ["DM"] = 32767,
            ["TIM"] = 4095,
            ["CNT"] = 4095,
            ["EM"] = 32767
        };

    private const byte EmWordBase = 0xA0;
    private const byte EmBitBase = 0x20;

    // 支持 EM0..EM15 / E0..E15（十进制）以及 EMA..EMF / EA..EF（欧姆龙十六进制 Bank 写法）
    private static readonly Regex AddressRegex = new(
        @"^(?:(?<prefix>EM|E)(?<bank>[0-9A-F]+)(?:\s+|\.)(?<address>\d+)|(?<prefix>CIO|WR|HR|AR|DM|D|TIM|CNT)\s*(?<address>\d+))(?:\.(?<bit>\d+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public OperateResult<PlcAddress> Parse(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return OperateResult<PlcAddress>.Failure("Address cannot be empty.");
        }

        address = address.Trim().ToUpperInvariant();
        var match = AddressRegex.Match(address);
        if (!match.Success)
        {
            return OperateResult<PlcAddress>.Failure($"Invalid FINS address format: {address}");
        }

        var prefix = match.Groups["prefix"].Value;
        var addressText = match.Groups["address"].Value;
        var bankText = match.Groups["bank"].Value;
        var hasBitOffset = match.Groups["bit"].Success;
        var bitOffset = -1;

        if (hasBitOffset)
        {
            if (!int.TryParse(match.Groups["bit"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out bitOffset) ||
                bitOffset is < 0 or > 15)
            {
                return OperateResult<PlcAddress>.Failure("Bit offset must be between 0 and 15.");
            }
        }

        if (!int.TryParse(addressText, NumberStyles.None, CultureInfo.InvariantCulture, out var startAddress))
        {
            return OperateResult<PlcAddress>.Failure($"Invalid FINS address number: {addressText}");
        }

        var normalizedPrefix = prefix.Equals("D", StringComparison.OrdinalIgnoreCase) ? "DM" : prefix;
        byte wordCode;
        byte bitCode;
        var bank = 0;

        if (normalizedPrefix is "EM" or "E")
        {
            normalizedPrefix = "EM";
            if (!TryParseEmBank(bankText, out bank))
            {
                return OperateResult<PlcAddress>.Failure("EM bank must be between 0 and 15 (or hex 0..F).");
            }

            wordCode = (byte)(EmWordBase + bank);
            bitCode = (byte)(EmBitBase + bank);
        }
        else if (AreaCodes.TryGetValue(normalizedPrefix, out var codes))
        {
            wordCode = codes.wordCode;
            bitCode = codes.bitCode;
        }
        else
        {
            return OperateResult<PlcAddress>.Failure($"Unsupported FINS memory area: {prefix}");
        }

        var rangeValidation = ValidateAddressRange(normalizedPrefix, startAddress);
        if (!string.IsNullOrEmpty(rangeValidation))
        {
            return OperateResult<PlcAddress>.Failure(rangeValidation);
        }

        return OperateResult<PlcAddress>.Success(new PlcAddress
        {
            AreaType = normalizedPrefix,
            DbNumber = bank,
            StartAddress = startAddress,
            BitOffset = bitOffset,
            DataType = hasBitOffset ? PlcDataType.Bit : PlcDataType.Word,
            DeviceCode = hasBitOffset ? bitCode : wordCode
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
        var bitSuffix = address.BitOffset >= 0 ? "." + address.BitOffset.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return address.AreaType.ToUpperInvariant() switch
        {
            "EM" => $"EM{address.DbNumber}.{address.StartAddress}{bitSuffix}",
            _ => $"{address.AreaType.ToUpperInvariant()}{address.StartAddress}{bitSuffix}"
        };
    }

    public bool IsValidAddress(string address)
    {
        return Parse(address).IsSuccess;
    }

    /// <summary>
    /// 获取实际写入 FINS 协议帧的 16 位起始字地址（CNT 计数器须加 0x8000 偏移以区分 TIM）。
    /// </summary>
    public static ushort GetProtocolStartAddress(PlcAddress address)
    {
        var baseAddress = checked((ushort)address.StartAddress);
        return address.AreaType.Equals("CNT", StringComparison.OrdinalIgnoreCase)
            ? checked((ushort)(baseAddress + CounterAddressOffset))
            : baseAddress;
    }

    public static byte GetAreaCode(string prefix, bool isBitAccess, int bank = 0)
    {
        prefix = prefix.ToUpperInvariant();
        if (prefix is "EM" or "E")
        {
            if (bank is < 0 or > 15)
            {
                throw new ArgumentOutOfRangeException(nameof(bank), bank, "EM bank must be between 0 and 15.");
            }

            return isBitAccess ? (byte)(EmBitBase + bank) : (byte)(EmWordBase + bank);
        }

        if (prefix == "D")
        {
            prefix = "DM";
        }

        return AreaCodes.TryGetValue(prefix, out var codes)
            ? isBitAccess ? codes.bitCode : codes.wordCode
            : (byte)0;
    }

    private static bool TryParseEmBank(string bankText, out int bank)
    {
        bank = 0;
        if (string.IsNullOrWhiteSpace(bankText))
        {
            return false;
        }

        // 单字符 A..F 视为十六进制 Bank 10..15
        if (bankText.Length == 1 && bankText[0] is >= 'A' and <= 'F')
        {
            bank = 10 + (bankText[0] - 'A');
            return true;
        }

        // 其余按十进制 0..15 解析
        return int.TryParse(bankText, NumberStyles.None, CultureInfo.InvariantCulture, out bank) &&
               bank is >= 0 and <= 15;
    }

    private static string? ValidateAddressRange(string prefix, int address)
    {
        return MaxAddresses.TryGetValue(prefix, out var maxAddress) && address > maxAddress
            ? $"{prefix} address exceeds maximum {maxAddress}."
            : null;
    }
}
