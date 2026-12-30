// PlcOperatorParameterContract.cs
// PLC 算子统一参数契约、轮询条件评估与严格类型安全编解码工具

using System.Globalization;
using System.Text;
using ClearVision.PlcComm.Interfaces;
using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class PlcOperatorParameterContract
{
    internal const int MinReadLength = 1;
    internal const int MaxReadLength = 999;
    internal const int MinPollingTimeoutMs = 100;
    internal const int MaxPollingTimeoutMs = 300000;
    internal const int MinPollingIntervalMs = 10;
    internal const int MaxPollingIntervalMs = 5000;

    internal static readonly string[] SupportedOperations = ["Read", "Write"];

    internal static readonly string[] SupportedPollingModes = ["None", "WaitForValue"];

    internal static readonly string[] SupportedPollingConditions =
    [
        "Equal",
        "NotEqual",
        "GreaterThan",
        "LessThan",
        "GreaterOrEqual",
        "LessOrEqual"
    ];

    internal static bool TryNormalizeOperation(string? value, out string normalized) =>
        TryMatchCanonical(SupportedOperations, value, out normalized);

    internal static bool IsSupportedOperation(string? value) =>
        TryNormalizeOperation(value, out _);

    internal static bool IsRead(string? value) =>
        TryNormalizeOperation(value, out var normalized) && normalized == "Read";

    internal static bool IsWrite(string? value) =>
        TryNormalizeOperation(value, out var normalized) && normalized == "Write";

    internal static bool TryNormalizePollingMode(string? value, out string normalized) =>
        TryMatchCanonical(SupportedPollingModes, value, out normalized);

    internal static bool IsSupportedPollingMode(string? value) =>
        TryNormalizePollingMode(value, out _);

    internal static bool IsWaitForValue(string? value) =>
        TryNormalizePollingMode(value, out var normalized) && normalized == "WaitForValue";

    internal static bool TryNormalizePollingCondition(string? value, out string normalized) =>
        TryMatchCanonical(SupportedPollingConditions, value, out normalized);

    internal static bool IsSupportedPollingCondition(string? value) =>
        TryNormalizePollingCondition(value, out _);

    /// <summary>
    /// 评估轮询等待条件：
    /// - 大小写不敏感匹配条件名；
    /// - bool 正确匹配 "1"/"0"/"true"/"false"/"on"/"off"；
    /// - 整型优先使用 decimal 精确比较（零精度损失、无误判容差）；
    /// - 浮点型采用相对+极小绝对容差（不把 0.00005 误判为等于 0）。
    /// </summary>
    internal static bool EvaluatePollingCondition(
        object? currentValue,
        string condition,
        string targetValue)
    {
        if (!TryNormalizePollingCondition(condition, out var normalizedCondition))
            return false;

        var unwrappedCurrent = OperatorScalarInputHelper.UnwrapJsonScalar(currentValue);
        var targetText = targetValue ?? string.Empty;

        // 1. 布尔类型精确语义匹配（true <-> "1"/"true"/"on"，false <-> "0"/"false"/"off"）
        if (unwrappedCurrent is bool currentBool)
        {
            if (!TryParseBoolText(targetText, out var targetBool))
            {
                return normalizedCondition == "NotEqual";
            }

            return normalizedCondition switch
            {
                "Equal" => currentBool == targetBool,
                "NotEqual" => currentBool != targetBool,
                _ => false
            };
        }

        // 2. 整型 / decimal 精确比较（避免 double 丢失 64 位整数精度与硬编码 0.0001 容差误判）
        if (TryConvertToExactDecimal(unwrappedCurrent, out var currentDec) &&
            decimal.TryParse(
                targetText.Trim(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var targetDec))
        {
            return normalizedCondition switch
            {
                "Equal" => currentDec == targetDec,
                "NotEqual" => currentDec != targetDec,
                "GreaterThan" => currentDec > targetDec,
                "LessThan" => currentDec < targetDec,
                "GreaterOrEqual" => currentDec >= targetDec,
                "LessOrEqual" => currentDec <= targetDec,
                _ => false
            };
        }

        // 3. 浮点数值比较（拒绝 NaN/Infinity，仅使用合理相对容差 1e-6 与极小绝对容差 1e-9）
        if (TryConvertToFiniteDouble(unwrappedCurrent, out var currentDouble) &&
            double.TryParse(
                targetText.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var targetDouble) &&
            double.IsFinite(targetDouble))
        {
            var tolerance = Math.Max(1e-9d, 1e-6d * Math.Max(Math.Abs(currentDouble), Math.Abs(targetDouble)));
            var isClose = Math.Abs(currentDouble - targetDouble) <= tolerance;
            return normalizedCondition switch
            {
                "Equal" => isClose,
                "NotEqual" => !isClose,
                "GreaterThan" => currentDouble > targetDouble,
                "LessThan" => currentDouble < targetDouble,
                "GreaterOrEqual" => currentDouble >= targetDouble || isClose,
                "LessOrEqual" => currentDouble <= targetDouble || isClose,
                _ => false
            };
        }

        // 3.5 阻断 NaN / Infinity 穿透到文本回退导致 NotEqual 误判满足
        if (IsNonFiniteValueOrText(unwrappedCurrent) || IsNonFiniteValueOrText(targetText))
        {
            return false;
        }

        // 4. 文本比较回退
        var currentText = FormatResponseValue(unwrappedCurrent);
        return normalizedCondition switch
        {
            "Equal" => currentText.Equals(targetText, StringComparison.OrdinalIgnoreCase),
            "NotEqual" => !currentText.Equals(targetText, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static bool IsNonFiniteValueOrText(object? value)
    {
        return value switch
        {
            double d => !double.IsFinite(d),
            float f => !float.IsFinite(f),
            string s when !string.IsNullOrWhiteSpace(s) &&
                          double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => !double.IsFinite(parsed),
            _ => false
        };
    }

    /// <summary>
    /// 严格解析整型算子参数并执行闭区间校验（拒绝 bool、浮点小数、千分位字符串、非法文本与越界值，绝不静默夹紧）。
    /// </summary>
    internal static bool TryParseStrictInt(
        object? rawValue,
        string parameterName,
        int min,
        int max,
        out int value,
        out string error)
    {
        value = 0;
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawValue);
        if (unwrapped is null)
        {
            error = $"参数 '{parameterName}' 不能为空。";
            return false;
        }

        if (unwrapped is bool)
        {
            error = $"参数 '{parameterName}' 必须为整数，不能接受布尔值。";
            return false;
        }

        long parsedLong;
        switch (unwrapped)
        {
            case int i:
                parsedLong = i;
                break;
            case short s:
                parsedLong = s;
                break;
            case ushort us:
                parsedLong = us;
                break;
            case byte b:
                parsedLong = b;
                break;
            case sbyte sb:
                parsedLong = sb;
                break;
            case uint ui:
                parsedLong = ui;
                break;
            case long l:
                parsedLong = l;
                break;
            case ulong ul:
                if (ul > int.MaxValue)
                {
                    error = $"参数 '{parameterName}' 值 ({ul}) 超出允许范围 [{min}, {max}]。";
                    return false;
                }

                parsedLong = (long)ul;
                break;
            case float f:
                if (!float.IsFinite(f) || Math.Truncate(f) != f || f < int.MinValue || f > int.MaxValue)
                {
                    error = $"参数 '{parameterName}' 必须为有效整数，当前值无效: {f}。";
                    return false;
                }

                parsedLong = (long)f;
                break;
            case double d:
                if (!double.IsFinite(d) || Math.Truncate(d) != d || d < int.MinValue || d > int.MaxValue)
                {
                    error = $"参数 '{parameterName}' 必须为有效整数，当前值无效: {d}。";
                    return false;
                }

                parsedLong = (long)d;
                break;
            case decimal m:
                if (decimal.Truncate(m) != m || m < int.MinValue || m > int.MaxValue)
                {
                    error = $"参数 '{parameterName}' 必须为有效整数，当前值无效: {m}。";
                    return false;
                }

                parsedLong = (long)m;
                break;
            case string text:
                var trimmed = text.Trim();
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedLong))
                {
                    error = $"参数 '{parameterName}' 必须为十进制整数（不允许千分位或小数），实际值: '{text}'。";
                    return false;
                }

                break;
            default:
                error = $"参数 '{parameterName}' 类型 '{unwrapped.GetType().Name}' 无法解析为整数。";
                return false;
        }

        if (parsedLong < min || parsedLong > max)
        {
            error = $"参数 '{parameterName}' 必须在 [{min}, {max}] 范围内，实际值: {parsedLong}。";
            return false;
        }

        value = (int)parsedLong;
        error = string.Empty;
        return true;
    }

    internal static ushort GetMinimumWordCountForDataType(string dataType) =>
        PlcExecutionResourceBinding.NormalizeDataType(dataType) switch
        {
            "DWord" or "Int32" or "Float" => 2,
            "LWord" or "Int64" or "Double" => 4,
            _ => 1
        };

    internal static ushort GetRequiredByteCountForDataType(string dataType) =>
        PlcExecutionResourceBinding.NormalizeDataType(dataType) switch
        {
            "Bit" or "Bool" or "Byte" => 1,
            "Word" or "Int16" => 2,
            "DWord" or "Int32" or "Float" => 4,
            "LWord" or "Int64" or "Double" => 8,
            _ => 2
        };

    /// <summary>
    /// 将 PLC 返回的原始字节解码为强类型标量或数组（elementCount > 1 时完整解码所有元素，绝不静默截断）。
    /// </summary>
    internal static object DecodeBytes(
        IByteTransform transform,
        byte[] data,
        string dataType,
        int elementCount = 1,
        int boolByteStride = 1)
    {
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(data);

        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(dataType);
        if (normalizedType == "String")
            return DecodeAsciiNullTerminated(data);

        var count = Math.Max(1, elementCount);
        var stride = Math.Max(1, boolByteStride);

        if (normalizedType is "Bit" or "Bool")
        {
            if (count == 1)
            {
                if (data.Length == 0)
                    throw new InvalidOperationException($"PLC 返回数据为空，无法解码为 {dataType}");

                return data.Any(b => b != 0);
            }

            var requiredBytes = checked(count * stride);
            EnsureBufferLength(data, requiredBytes, normalizedType, count);
            var bools = new bool[count];
            for (var i = 0; i < count; i++)
            {
                var anyNonZero = false;
                var offset = i * stride;
                for (var b = 0; b < stride; b++)
                {
                    if (data[offset + b] != 0)
                    {
                        anyNonZero = true;
                        break;
                    }
                }

                bools[i] = anyNonZero;
            }

            return bools;
        }

        if (normalizedType == "Byte")
        {
            if (count == 1)
            {
                if (data.Length == 0)
                    throw new InvalidOperationException($"PLC 返回数据为空，无法解码为 {dataType}");

                return data[0];
            }

            var requiredBytes = checked(count * stride);
            EnsureBufferLength(data, requiredBytes, normalizedType, count);
            var bytes = new byte[count];
            for (var i = 0; i < count; i++)
            {
                bytes[i] = data[i * stride];
            }

            return bytes;
        }

        var elementBytes = GetRequiredByteCountForDataType(normalizedType);
        EnsureBufferLength(data, checked(count * elementBytes), normalizedType, count);

        if (count == 1)
        {
            return normalizedType switch
            {
                "Word" => transform.ToUInt16(data, 0),
                "Int16" => transform.ToInt16(data, 0),
                "DWord" => transform.ToUInt32(data, 0),
                "Int32" => transform.ToInt32(data, 0),
                "Float" => transform.ToFloat(data, 0),
                "LWord" => transform.ToUInt64(data, 0),
                "Int64" => transform.ToInt64(data, 0),
                "Double" => transform.ToDouble(data, 0),
                _ => data
            };
        }

        return normalizedType switch
        {
            "Word" => DecodeArray(count, i => transform.ToUInt16(data, i * 2)),
            "Int16" => DecodeArray(count, i => transform.ToInt16(data, i * 2)),
            "DWord" => DecodeArray(count, i => transform.ToUInt32(data, i * 4)),
            "Int32" => DecodeArray(count, i => transform.ToInt32(data, i * 4)),
            "Float" => DecodeArray(count, i => transform.ToFloat(data, i * 4)),
            "LWord" => DecodeArray(count, i => transform.ToUInt64(data, i * 8)),
            "Int64" => DecodeArray(count, i => transform.ToInt64(data, i * 8)),
            "Double" => DecodeArray(count, i => transform.ToDouble(data, i * 8)),
            _ => data
        };
    }

    /// <summary>
    /// 严格类型安全的写入值编码：
    /// - 零异常解包 JsonValue / JsonElement；
    /// - 经 NormalizeDataType 统一处理 "Boolean" -> "Bool"；
    /// - 数值寄存器严格拒绝 bool 值静默转为 1/0；
    /// - Float/Double 严格拒绝 NaN / Infinity；
    /// - 仅使用 NumberStyles.Integer / NumberStyles.Float + InvariantCulture（禁止 AllowThousands / Any）。
    /// </summary>
    internal static byte[] EncodeValue(IByteTransform transform, object? rawValue, string dataType)
    {
        ArgumentNullException.ThrowIfNull(transform);
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawValue);
        if (unwrapped is null)
            throw new ArgumentException("写入值不能为空。");

        var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(dataType);
        return normalizedType switch
        {
            "Bit" or "Bool" => new byte[] { ParseStrictBool(unwrapped) ? (byte)1 : (byte)0 },
            "Byte" => new byte[] { ParseStrictByte(unwrapped) },
            "Word" => transform.GetBytes(ParseStrictUInt16(unwrapped)),
            "Int16" => transform.GetBytes(ParseStrictInt16(unwrapped)),
            "DWord" => transform.GetBytes(ParseStrictUInt32(unwrapped)),
            "Int32" => transform.GetBytes(ParseStrictInt32(unwrapped)),
            "LWord" => transform.GetBytes(ParseStrictUInt64(unwrapped)),
            "Int64" => transform.GetBytes(ParseStrictInt64(unwrapped)),
            "Float" => transform.GetBytes(ParseStrictFiniteFloat(unwrapped)),
            "Double" => transform.GetBytes(ParseStrictFiniteDouble(unwrapped)),
            "String" => EncodeStrictAscii(FormatScalarToString(unwrapped)),
            _ => throw new NotSupportedException($"不支持的数据类型: {dataType}")
        };
    }

    internal static string FormatScalarToString(object? value)
    {
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(value);
        return unwrapped switch
        {
            null => string.Empty,
            string s => s,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => unwrapped.ToString() ?? string.Empty
        };
    }

    internal static string FormatResponseValue(object? value)
    {
        return value switch
        {
            null => string.Empty,
            string text => text,
            byte[] bytes => Convert.ToHexString(bytes),
            Array array => string.Join(",", FormatArrayElements(array)),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty
        };
    }

    internal static string DecodeAsciiNullTerminated(byte[] data)
    {
        var text = Encoding.ASCII.GetString(data);
        var nullIndex = text.IndexOf('\0');
        return nullIndex >= 0 ? text[..nullIndex] : text;
    }

    internal static byte[] EncodeStrictAscii(string text)
    {
        if (text.Any(static ch => ch > 0x7F))
        {
            throw new ArgumentException("PLC STRING 仅支持 ASCII 字符（检测到非 ASCII 字符，已拒绝写入以防静默替换为 '?'）。");
        }

        return Encoding.ASCII.GetBytes(text);
    }

    private static IEnumerable<string> FormatArrayElements(Array array)
    {
        foreach (var item in array)
        {
            yield return item switch
            {
                null => string.Empty,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
                _ => item.ToString() ?? string.Empty
            };
        }
    }

    private static T[] DecodeArray<T>(int count, Func<int, T> selector)
    {
        var result = new T[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = selector(i);
        }

        return result;
    }

    private static void EnsureBufferLength(byte[] data, int requiredBytes, string normalizedType, int count)
    {
        if (data.Length < requiredBytes)
        {
            throw new InvalidOperationException(
                $"PLC 返回数据长度不足：解码 {count} 个 {normalizedType} 需要至少 {requiredBytes} 字节，实际仅 {data.Length} 字节。");
        }
    }

    private static bool ParseStrictBool(object value)
    {
        if (value is bool b)
            return b;

        if (value is string text)
        {
            if (TryParseBoolText(text, out var parsed))
                return parsed;

            throw new FormatException($"无法将文本 '{text}' 解析为布尔值（仅支持 true/false/1/0/on/off）。");
        }

        if (TryConvertToExactDecimal(value, out var dec))
        {
            if (dec == 1m) return true;
            if (dec == 0m) return false;
            throw new ArgumentOutOfRangeException(nameof(value), $"布尔类型仅接受 0 或 1，实际值: {dec}。");
        }

        throw new ArgumentException($"类型 '{value.GetType().Name}' 无法写入布尔类型寄存器。");
    }

    private static byte ParseStrictByte(object value)
    {
        var signed = ParseStrictSignedRange(value, byte.MinValue, byte.MaxValue, "Byte");
        return (byte)signed;
    }

    private static short ParseStrictInt16(object value)
    {
        var signed = ParseStrictSignedRange(value, short.MinValue, short.MaxValue, "Int16");
        return (short)signed;
    }

    private static ushort ParseStrictUInt16(object value)
    {
        var signed = ParseStrictSignedRange(value, ushort.MinValue, ushort.MaxValue, "Word");
        return (ushort)signed;
    }

    private static int ParseStrictInt32(object value)
    {
        var signed = ParseStrictSignedRange(value, int.MinValue, int.MaxValue, "Int32");
        return (int)signed;
    }

    private static uint ParseStrictUInt32(object value)
    {
        var signed = ParseStrictSignedRange(value, uint.MinValue, uint.MaxValue, "DWord");
        return (uint)signed;
    }

    private static long ParseStrictInt64(object value)
    {
        RejectBooleanForNumeric(value, "Int64");
        if (value is string text)
        {
            if (!long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                throw new FormatException($"无法将 '{text}' 解析为 Int64 整数。");
            return parsed;
        }

        if (TryConvertToExactIntegralDecimal(value, "Int64", out var dec))
        {
            if (dec < long.MinValue || dec > long.MaxValue)
                throw new OverflowException($"值 {dec} 超出 Int64 范围。");
            return (long)dec;
        }

        throw new ArgumentException($"类型 '{value.GetType().Name}' 无法写入 Int64 寄存器。");
    }

    private static ulong ParseStrictUInt64(object value)
    {
        RejectBooleanForNumeric(value, "LWord");
        if (value is string text)
        {
            if (!ulong.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                throw new FormatException($"无法将 '{text}' 解析为 LWord (UInt64) 无符号整数。");
            return parsed;
        }

        if (TryConvertToExactIntegralDecimal(value, "LWord", out var dec))
        {
            if (dec < ulong.MinValue || dec > ulong.MaxValue)
                throw new OverflowException($"值 {dec} 超出 LWord (UInt64) 范围。");
            return (ulong)dec;
        }

        throw new ArgumentException($"类型 '{value.GetType().Name}' 无法写入 LWord 寄存器。");
    }

    private static long ParseStrictSignedRange(object value, long min, long max, string typeName)
    {
        RejectBooleanForNumeric(value, typeName);
        if (value is string text)
        {
            if (!long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                throw new FormatException($"无法将 '{text}' 解析为 {typeName} 整数（仅允许十进制整数，不允许千分位或小数）。");

            if (parsed < min || parsed > max)
                throw new OverflowException($"值 {parsed} 超出 {typeName} 有效范围 [{min}, {max}]。");

            return parsed;
        }

        if (TryConvertToExactIntegralDecimal(value, typeName, out var dec))
        {
            if (dec < min || dec > max)
                throw new OverflowException($"值 {dec} 超出 {typeName} 有效范围 [{min}, {max}]。");
            return (long)dec;
        }

        throw new ArgumentException($"类型 '{value.GetType().Name}' 无法写入 {typeName} 寄存器。");
    }

    private static float ParseStrictFiniteFloat(object value)
    {
        RejectBooleanForNumeric(value, "Float");
        double parsed;
        if (value is string text)
        {
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                throw new FormatException($"无法将 '{text}' 解析为 Float 浮点数。");
        }
        else if (!TryConvertNumericObjectToDouble(value, out parsed))
        {
            throw new ArgumentException($"类型 '{value.GetType().Name}' 无法写入 Float 寄存器。");
        }

        if (!double.IsFinite(parsed))
            throw new ArgumentOutOfRangeException(nameof(value), "Float 写入值必须为有限数值，拒绝 NaN/Infinity。");

        var single = (float)parsed;
        if (!float.IsFinite(single))
            throw new OverflowException($"值 {parsed} 超出 Float 有限表示范围。");

        return single;
    }

    private static double ParseStrictFiniteDouble(object value)
    {
        RejectBooleanForNumeric(value, "Double");
        double parsed;
        if (value is string text)
        {
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                throw new FormatException($"无法将 '{text}' 解析为 Double 浮点数。");
        }
        else if (!TryConvertNumericObjectToDouble(value, out parsed))
        {
            throw new ArgumentException($"类型 '{value.GetType().Name}' 无法写入 Double 寄存器。");
        }

        if (!double.IsFinite(parsed))
            throw new ArgumentOutOfRangeException(nameof(value), "Double 写入值必须为有限数值，拒绝 NaN/Infinity。");

        return parsed;
    }

    private static void RejectBooleanForNumeric(object value, string typeName)
    {
        if (value is bool)
        {
            throw new ArgumentException(
                $"拒绝将布尔值隐式转换为数值写入 {typeName} 寄存器；bool 仅允许写入 Bit/Bool 类型。");
        }
    }

    private static bool TryConvertToExactIntegralDecimal(object value, string typeName, out decimal result)
    {
        switch (value)
        {
            case byte b: result = b; return true;
            case sbyte sb: result = sb; return true;
            case short s: result = s; return true;
            case ushort us: result = us; return true;
            case int i: result = i; return true;
            case uint ui: result = ui; return true;
            case long l: result = l; return true;
            case ulong ul: result = ul; return true;
            case decimal m:
                if (decimal.Truncate(m) != m)
                    throw new FormatException($"值 {m} 包含小数部分，无法写入整数寄存器 {typeName}。");
                result = m;
                return true;
            case float f:
                if (!float.IsFinite(f) || Math.Truncate(f) != f)
                    throw new FormatException($"浮点值 {f} 不是有限整数，无法写入整数寄存器 {typeName}。");
                result = (decimal)f;
                return true;
            case double d:
                if (!double.IsFinite(d) || Math.Truncate(d) != d)
                    throw new FormatException($"浮点值 {d} 不是有限整数，无法写入整数寄存器 {typeName}。");
                result = (decimal)d;
                return true;
            default:
                result = 0m;
                return false;
        }
    }

    private static bool TryConvertNumericObjectToDouble(object value, out double result)
    {
        switch (value)
        {
            case byte b: result = b; return true;
            case sbyte sb: result = sb; return true;
            case short s: result = s; return true;
            case ushort us: result = us; return true;
            case int i: result = i; return true;
            case uint ui: result = ui; return true;
            case long l: result = l; return true;
            case ulong ul: result = ul; return true;
            case float f: result = f; return true;
            case double d: result = d; return true;
            case decimal m: result = (double)m; return true;
            default:
                result = 0d;
                return false;
        }
    }

    private static bool TryConvertToExactDecimal(object? value, out decimal result)
    {
        switch (value)
        {
            case byte b: result = b; return true;
            case sbyte sb: result = sb; return true;
            case short s: result = s; return true;
            case ushort us: result = us; return true;
            case int i: result = i; return true;
            case uint ui: result = ui; return true;
            case long l: result = l; return true;
            case ulong ul: result = ul; return true;
            case decimal m: result = m; return true;
            default:
                result = 0m;
                return false;
        }
    }

    private static bool TryConvertToFiniteDouble(object? value, out double result)
    {
        if (value is null or bool)
        {
            result = 0d;
            return false;
        }

        if (value is string s)
        {
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
                   double.IsFinite(result);
        }

        return TryConvertNumericObjectToDouble(value, out result) && double.IsFinite(result);
    }

    private static bool TryParseBoolText(string? text, out bool result)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Equals("1", StringComparison.Ordinal) ||
            trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }

        if (trimmed.Equals("0", StringComparison.Ordinal) ||
            trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }

    private static bool TryMatchCanonical(string[] supportedValues, string? value, out string normalized)
    {
        var token = OperatorEnumOptionHelper.StripLabel(value);
        if (token.Length > 0)
        {
            foreach (var candidate in supportedValues)
            {
                if (candidate.Equals(token, StringComparison.OrdinalIgnoreCase))
                {
                    normalized = candidate;
                    return true;
                }
            }
        }

        normalized = string.Empty;
        return false;
    }
}
