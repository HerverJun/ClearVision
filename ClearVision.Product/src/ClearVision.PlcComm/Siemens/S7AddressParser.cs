using System.Globalization;
using System.Text.RegularExpressions;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;

namespace ClearVision.PlcComm.Siemens;

public class S7AddressParser : IAddressParser
{
    public const int MaxDbNumber = 65535;
    public const int MaxByteOffset = 65535;

    private static readonly Regex DbAddressRegex = new(
        @"^DB(?<db>\d+)\.(?<type>DB[XBWDR])(?<offset>\d+)(?:\.(?<bit>\d+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DbByteAddressRegex = new(
        @"^DB(?<db>\d+)\.(?<offset>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SimpleAddressRegex = new(
        @"^(?<prefix>[MIQEATCV])(?<offset>\d+)(?:\.(?<bit>\d+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TypedSimpleAddressRegex = new(
        @"^(?<prefix>[MIQEAV])(?<type>[BWD])(?<offset>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public OperateResult<PlcAddress> Parse(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return OperateResult<PlcAddress>.Failure("Address cannot be empty.");

        address = address.Trim().ToUpperInvariant();

        var dbMatch = DbAddressRegex.Match(address);
        if (dbMatch.Success)
            return ParseDbAddress(dbMatch);

        var dbByteMatch = DbByteAddressRegex.Match(address);
        if (dbByteMatch.Success)
            return ParseDbByteAddress(dbByteMatch);

        var simpleMatch = SimpleAddressRegex.Match(address);
        if (simpleMatch.Success)
            return ParseSimpleAddress(simpleMatch);

        var typedSimpleMatch = TypedSimpleAddressRegex.Match(address);
        if (typedSimpleMatch.Success)
            return ParseTypedSimpleAddress(typedSimpleMatch);

        return OperateResult<PlcAddress>.Failure($"Unsupported S7 address format: {address}");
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

    /// <summary>
    /// 将统一 S7 地址还原为保留精确数据宽度前缀的地址串（如 MB10 / MW10 / MD10 / DB1.DBB0 / DB1.DBR4 / DB1.DBX0.1），
    /// 保证 Parse -> ToAddressString -> Parse 无损往返。
    /// </summary>
    public string ToAddressString(PlcAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var area = (address.AreaType ?? string.Empty).Trim().ToUpperInvariant();

        if (area == "DB")
        {
            var suffix = address.DataType switch
            {
                PlcDataType.Bit => "DBX",
                PlcDataType.Byte => "DBB",
                PlcDataType.Word or PlcDataType.Int16 => "DBW",
                PlcDataType.DWord or PlcDataType.Int32 => "DBD",
                PlcDataType.Float => "DBR",
                _ => "DBW"
            };

            return address.BitOffset >= 0
                ? $"DB{address.DbNumber}.{suffix}{address.StartAddress}.{address.BitOffset}"
                : $"DB{address.DbNumber}.{suffix}{address.StartAddress}";
        }

        if (area is "M" or "I" or "Q" or "E" or "A" or "V")
        {
            if (address.BitOffset >= 0 || address.DataType == PlcDataType.Bit)
            {
                var bit = Math.Max(0, address.BitOffset);
                return $"{area}{address.StartAddress}.{bit}";
            }

            var typeLetter = address.DataType switch
            {
                PlcDataType.Byte => "B",
                PlcDataType.Word or PlcDataType.Int16 => "W",
                PlcDataType.DWord or PlcDataType.Int32 or PlcDataType.Float => "D",
                _ => "W"
            };

            return $"{area}{typeLetter}{address.StartAddress}";
        }

        if (area is "T" or "C")
        {
            return $"{area}{address.StartAddress}";
        }

        return address.ToString();
    }

    public bool IsValidAddress(string address) => Parse(address).IsSuccess;

    private static OperateResult<PlcAddress> ParseDbAddress(Match match)
    {
        if (!int.TryParse(match.Groups["db"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var dbNumber) ||
            dbNumber < 1 || dbNumber > MaxDbNumber)
        {
            return OperateResult<PlcAddress>.Failure($"DB number must be between 1 and {MaxDbNumber}.");
        }

        if (!int.TryParse(match.Groups["offset"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
            offset < 0 || offset > MaxByteOffset)
        {
            return OperateResult<PlcAddress>.Failure($"DB byte offset must be between 0 and {MaxByteOffset}.");
        }

        var typeCode = match.Groups["type"].Value.ToUpperInvariant();
        var bitOffset = -1;
        if (match.Groups["bit"].Success)
        {
            if (!int.TryParse(match.Groups["bit"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out bitOffset) ||
                bitOffset is < 0 or > 7)
            {
                return OperateResult<PlcAddress>.Failure("Bit offset must be between 0 and 7.");
            }
        }

        if (typeCode == "DBX" && bitOffset < 0)
            return OperateResult<PlcAddress>.Failure("DBX bit address must include a bit offset, for example DB1.DBX10.3.");

        if (typeCode != "DBX" && bitOffset >= 0)
            return OperateResult<PlcAddress>.Failure("Only DBX addresses can include a bit offset; use DBW or DBD without .bit.");

        return OperateResult<PlcAddress>.Success(new PlcAddress
        {
            AreaType = "DB",
            DbNumber = dbNumber,
            StartAddress = offset,
            BitOffset = bitOffset,
            DataType = typeCode switch
            {
                "DBX" => PlcDataType.Bit,
                "DBB" => PlcDataType.Byte,
                "DBW" => PlcDataType.Word,
                "DBD" => PlcDataType.DWord,
                "DBR" => PlcDataType.Float,
                _ => PlcDataType.Word
            },
            DeviceCode = 0x84
        });
    }

    private static OperateResult<PlcAddress> ParseDbByteAddress(Match match)
    {
        if (!int.TryParse(match.Groups["db"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var dbNumber) ||
            dbNumber < 1 || dbNumber > MaxDbNumber)
        {
            return OperateResult<PlcAddress>.Failure($"DB number must be between 1 and {MaxDbNumber}.");
        }

        if (!int.TryParse(match.Groups["offset"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
            offset < 0 || offset > MaxByteOffset)
        {
            return OperateResult<PlcAddress>.Failure($"DB byte offset must be between 0 and {MaxByteOffset}.");
        }

        return OperateResult<PlcAddress>.Success(new PlcAddress
        {
            AreaType = "DB",
            DbNumber = dbNumber,
            StartAddress = offset,
            BitOffset = -1,
            DataType = PlcDataType.Byte,
            DeviceCode = 0x84
        });
    }

    private static OperateResult<PlcAddress> ParseSimpleAddress(Match match)
    {
        var prefix = match.Groups["prefix"].Value.ToUpperInvariant();
        if (!int.TryParse(match.Groups["offset"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
            offset < 0 || offset > MaxByteOffset)
        {
            return OperateResult<PlcAddress>.Failure($"Address offset must be between 0 and {MaxByteOffset}.");
        }

        if (prefix == "V" && !match.Groups["bit"].Success)
        {
            return OperateResult<PlcAddress>.Failure(
                "S7 V memory address must specify a bit offset (e.g. V0.0) or data width prefix (VB/VW/VD, e.g. VW100).");
        }

        var bitOffset = -1;
        if (match.Groups["bit"].Success)
        {
            if (prefix is "T" or "C")
                return OperateResult<PlcAddress>.Failure("Timers and counters do not support bit offsets.");

            if (!int.TryParse(match.Groups["bit"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out bitOffset) ||
                bitOffset is < 0 or > 7)
            {
                return OperateResult<PlcAddress>.Failure("Bit offset must be between 0 and 7.");
            }
        }

        var address = new PlcAddress
        {
            AreaType = prefix,
            DbNumber = prefix == "V" ? 1 : 0,
            StartAddress = offset,
            BitOffset = bitOffset
        };

        // S7 协议规范区域码：I=0x81, Q=0x82, M=0x83, DB=0x84 (含 S7-200/Smart V 区映射到 DB1), Counter(C)=0x1C, Timer(T)=0x1D
        (address.DeviceCode, address.DataType) = prefix switch
        {
            "M" => ((byte)0x83, bitOffset >= 0 ? PlcDataType.Bit : PlcDataType.Word),
            "I" or "E" => ((byte)0x81, bitOffset >= 0 ? PlcDataType.Bit : PlcDataType.Word),
            "Q" or "A" => ((byte)0x82, bitOffset >= 0 ? PlcDataType.Bit : PlcDataType.Word),
            "V" => ((byte)0x84, PlcDataType.Bit),
            "T" => ((byte)0x1D, PlcDataType.Word),
            "C" => ((byte)0x1C, PlcDataType.Word),
            _ => ((byte)0x00, PlcDataType.Word)
        };

        return OperateResult<PlcAddress>.Success(address);
    }

    private static OperateResult<PlcAddress> ParseTypedSimpleAddress(Match match)
    {
        var prefix = match.Groups["prefix"].Value.ToUpperInvariant();
        var typeCode = match.Groups["type"].Value.ToUpperInvariant();
        if (!int.TryParse(match.Groups["offset"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
            offset < 0 || offset > MaxByteOffset)
        {
            return OperateResult<PlcAddress>.Failure($"Address offset must be between 0 and {MaxByteOffset}.");
        }

        var address = new PlcAddress
        {
            AreaType = prefix,
            DbNumber = prefix == "V" ? 1 : 0,
            StartAddress = offset,
            BitOffset = -1
        };

        (address.DeviceCode, address.DataType) = prefix switch
        {
            "M" => ((byte)0x83, ToSimpleDataType(typeCode)),
            "I" or "E" => ((byte)0x81, ToSimpleDataType(typeCode)),
            "Q" or "A" => ((byte)0x82, ToSimpleDataType(typeCode)),
            "V" => ((byte)0x84, ToSimpleDataType(typeCode)),
            _ => ((byte)0x00, PlcDataType.Word)
        };

        return OperateResult<PlcAddress>.Success(address);
    }

    private static PlcDataType ToSimpleDataType(string typeCode)
    {
        return typeCode switch
        {
            "B" => PlcDataType.Byte,
            "W" => PlcDataType.Word,
            "D" => PlcDataType.DWord,
            _ => PlcDataType.Word
        };
    }
}
