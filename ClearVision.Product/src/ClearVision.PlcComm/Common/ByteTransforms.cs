// ByteTransforms.cs
// 工业 PLC 字节序转换实现（ABCD / DCBA / CDAB / BADC）
// 作者：蘅芜君

using System.Buffers.Binary;
using System.Text;
using ClearVision.PlcComm.Interfaces;

namespace ClearVision.PlcComm.Common;

internal static class ByteTransformHelpers
{
    internal static bool ToBoolSafe(byte[]? buffer, int index)
    {
        if (buffer == null || (uint)index >= (uint)buffer.Length)
        {
            return false;
        }

        return buffer[index] != 0;
    }

    internal static string ToStringSafe(byte[]? buffer, int index, int length, Encoding? encoding)
    {
        if (buffer == null || encoding == null || index < 0 || length <= 0 || index > buffer.Length - length)
        {
            return string.Empty;
        }

        var decoded = encoding.GetString(buffer, index, length);
        var nullIndex = decoded.IndexOf('\0');
        return nullIndex >= 0 ? decoded[..nullIndex] : decoded;
    }

    internal static byte[] GetStringBytesSafe(string? value, int length, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        if (length == 0)
        {
            return Array.Empty<byte>();
        }

        var bytes = encoding.GetBytes(value ?? string.Empty);
        var result = new byte[length];
        var copyLength = Math.Min(bytes.Length, length);
        Array.Copy(bytes, 0, result, 0, copyLength);
        return result;
    }

    internal static void ValidateRange(byte[]? buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (index < 0 || count < 0 || index > buffer.Length - count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                $"Buffer length {buffer.Length} is insufficient for index {index} and count {count}.");
        }
    }
}

/// <summary>
/// 大端字节序转换（ABCD，用于西门子 S7）
/// </summary>
public class BigEndianTransform : IByteTransform
{
    public static readonly BigEndianTransform Instance = new();

    public short ToInt16(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 2);
        return BinaryPrimitives.ReadInt16BigEndian(buffer.AsSpan(index, 2));
    }

    public ushort ToUInt16(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(index, 2));
    }

    public int ToInt32(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        return BinaryPrimitives.ReadInt32BigEndian(buffer.AsSpan(index, 4));
    }

    public uint ToUInt32(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        return BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(index, 4));
    }

    public long ToInt64(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        return BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(index, 8));
    }

    public ulong ToUInt64(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        return BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(index, 8));
    }

    public float ToFloat(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        return BinaryPrimitives.ReadSingleBigEndian(buffer.AsSpan(index, 4));
    }

    public double ToDouble(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        return BinaryPrimitives.ReadDoubleBigEndian(buffer.AsSpan(index, 8));
    }

    public bool ToBool(byte[] buffer, int index) => ByteTransformHelpers.ToBoolSafe(buffer, index);

    public string ToString(byte[] buffer, int index, int length, Encoding encoding) =>
        ByteTransformHelpers.ToStringSafe(buffer, index, length, encoding);

    public byte[] GetBytes(short value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteInt16BigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(ushort value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(int value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(uint value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(long value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(ulong value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(float value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(double value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(bool value) => new byte[] { (byte)(value ? 1 : 0) };

    public byte[] GetBytes(string value, int length, Encoding encoding) =>
        ByteTransformHelpers.GetStringBytesSafe(value, length, encoding);
}

/// <summary>
/// 小端字节序转换（DCBA，用于三菱 MC）
/// </summary>
public class LittleEndianTransform : IByteTransform
{
    public static readonly LittleEndianTransform Instance = new();

    public short ToInt16(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 2);
        return BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(index, 2));
    }

    public ushort ToUInt16(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 2);
        return BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(index, 2));
    }

    public int ToInt32(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        return BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(index, 4));
    }

    public uint ToUInt32(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        return BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(index, 4));
    }

    public long ToInt64(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        return BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(index, 8));
    }

    public ulong ToUInt64(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        return BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(index, 8));
    }

    public float ToFloat(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        return BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(index, 4));
    }

    public double ToDouble(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        return BinaryPrimitives.ReadDoubleLittleEndian(buffer.AsSpan(index, 8));
    }

    public bool ToBool(byte[] buffer, int index) => ByteTransformHelpers.ToBoolSafe(buffer, index);

    public string ToString(byte[] buffer, int index, int length, Encoding encoding) =>
        ByteTransformHelpers.ToStringSafe(buffer, index, length, encoding);

    public byte[] GetBytes(short value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(ushort value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(int value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(uint value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(long value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(ulong value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(float value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(double value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(buffer, value);
        return buffer;
    }

    public byte[] GetBytes(bool value) => new byte[] { (byte)(value ? 1 : 0) };

    public byte[] GetBytes(string value, int length, Encoding encoding) =>
        ByteTransformHelpers.GetStringBytesSafe(value, length, encoding);
}

/// <summary>
/// 字反转大端字节序转换（CDAB：字内大端、低字在前，用于欧姆龙 FINS CS/CJ/CP/NJ/NX）
/// </summary>
public class WordSwappedBigEndianTransform : IByteTransform
{
    public static readonly WordSwappedBigEndianTransform Instance = new();

    public short ToInt16(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 2);
        return BinaryPrimitives.ReadInt16BigEndian(buffer.AsSpan(index, 2));
    }

    public ushort ToUInt16(byte[] buffer, int index)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(index, 2));
    }

    public int ToInt32(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[4];
        ReorderWords4(buffer, index, reordered);
        return BinaryPrimitives.ReadInt32BigEndian(reordered);
    }

    public uint ToUInt32(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[4];
        ReorderWords4(buffer, index, reordered);
        return BinaryPrimitives.ReadUInt32BigEndian(reordered);
    }

    public long ToInt64(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[8];
        ReorderWords8(buffer, index, reordered);
        return BinaryPrimitives.ReadInt64BigEndian(reordered);
    }

    public ulong ToUInt64(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[8];
        ReorderWords8(buffer, index, reordered);
        return BinaryPrimitives.ReadUInt64BigEndian(reordered);
    }

    public float ToFloat(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[4];
        ReorderWords4(buffer, index, reordered);
        return BinaryPrimitives.ReadSingleBigEndian(reordered);
    }

    public double ToDouble(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[8];
        ReorderWords8(buffer, index, reordered);
        return BinaryPrimitives.ReadDoubleBigEndian(reordered);
    }

    public bool ToBool(byte[] buffer, int index) => ByteTransformHelpers.ToBoolSafe(buffer, index);

    public string ToString(byte[] buffer, int index, int length, Encoding encoding) =>
        ByteTransformHelpers.ToStringSafe(buffer, index, length, encoding);

    public byte[] GetBytes(short value) => BigEndianTransform.Instance.GetBytes(value);

    public byte[] GetBytes(ushort value) => BigEndianTransform.Instance.GetBytes(value);

    public byte[] GetBytes(int value)
    {
        Span<byte> raw = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(raw, value);
        return SwapWords4(raw);
    }

    public byte[] GetBytes(uint value)
    {
        Span<byte> raw = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(raw, value);
        return SwapWords4(raw);
    }

    public byte[] GetBytes(long value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(raw, value);
        return SwapWords8(raw);
    }

    public byte[] GetBytes(ulong value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(raw, value);
        return SwapWords8(raw);
    }

    public byte[] GetBytes(float value)
    {
        Span<byte> raw = stackalloc byte[4];
        BinaryPrimitives.WriteSingleBigEndian(raw, value);
        return SwapWords4(raw);
    }

    public byte[] GetBytes(double value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(raw, value);
        return SwapWords8(raw);
    }

    public byte[] GetBytes(bool value) => new byte[] { (byte)(value ? 1 : 0) };

    public byte[] GetBytes(string value, int length, Encoding encoding) =>
        ByteTransformHelpers.GetStringBytesSafe(value, length, encoding);

    private static void ReorderWords4(byte[] buffer, int index, Span<byte> destination)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 4);
        destination[0] = buffer[index + 2];
        destination[1] = buffer[index + 3];
        destination[2] = buffer[index];
        destination[3] = buffer[index + 1];
    }

    private static void ReorderWords8(byte[] buffer, int index, Span<byte> destination)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, 8);
        destination[0] = buffer[index + 6];
        destination[1] = buffer[index + 7];
        destination[2] = buffer[index + 4];
        destination[3] = buffer[index + 5];
        destination[4] = buffer[index + 2];
        destination[5] = buffer[index + 3];
        destination[6] = buffer[index];
        destination[7] = buffer[index + 1];
    }

    private static byte[] SwapWords4(ReadOnlySpan<byte> raw) =>
        new[] { raw[2], raw[3], raw[0], raw[1] };

    private static byte[] SwapWords8(ReadOnlySpan<byte> raw) =>
        new[] { raw[6], raw[7], raw[4], raw[5], raw[2], raw[3], raw[0], raw[1] };
}

/// <summary>
/// 字节反转大端（字内小端、高字在前：BADC）
/// </summary>
public class WordSwappedLittleEndianTransform : IByteTransform
{
    public static readonly WordSwappedLittleEndianTransform Instance = new();

    public short ToInt16(byte[] buffer, int index) => LittleEndianTransform.Instance.ToInt16(buffer, index);

    public ushort ToUInt16(byte[] buffer, int index) => LittleEndianTransform.Instance.ToUInt16(buffer, index);

    public int ToInt32(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[4];
        SwapBytesInWords(buffer, index, 4, reordered);
        return BinaryPrimitives.ReadInt32BigEndian(reordered);
    }

    public uint ToUInt32(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[4];
        SwapBytesInWords(buffer, index, 4, reordered);
        return BinaryPrimitives.ReadUInt32BigEndian(reordered);
    }

    public long ToInt64(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[8];
        SwapBytesInWords(buffer, index, 8, reordered);
        return BinaryPrimitives.ReadInt64BigEndian(reordered);
    }

    public ulong ToUInt64(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[8];
        SwapBytesInWords(buffer, index, 8, reordered);
        return BinaryPrimitives.ReadUInt64BigEndian(reordered);
    }

    public float ToFloat(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[4];
        SwapBytesInWords(buffer, index, 4, reordered);
        return BinaryPrimitives.ReadSingleBigEndian(reordered);
    }

    public double ToDouble(byte[] buffer, int index)
    {
        Span<byte> reordered = stackalloc byte[8];
        SwapBytesInWords(buffer, index, 8, reordered);
        return BinaryPrimitives.ReadDoubleBigEndian(reordered);
    }

    public bool ToBool(byte[] buffer, int index) => ByteTransformHelpers.ToBoolSafe(buffer, index);

    public string ToString(byte[] buffer, int index, int length, Encoding encoding) =>
        ByteTransformHelpers.ToStringSafe(buffer, index, length, encoding);

    public byte[] GetBytes(short value) => LittleEndianTransform.Instance.GetBytes(value);

    public byte[] GetBytes(ushort value) => LittleEndianTransform.Instance.GetBytes(value);

    public byte[] GetBytes(int value)
    {
        Span<byte> raw = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(raw, value);
        return SwapBytesInWords(raw);
    }

    public byte[] GetBytes(uint value)
    {
        Span<byte> raw = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(raw, value);
        return SwapBytesInWords(raw);
    }

    public byte[] GetBytes(long value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(raw, value);
        return SwapBytesInWords(raw);
    }

    public byte[] GetBytes(ulong value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(raw, value);
        return SwapBytesInWords(raw);
    }

    public byte[] GetBytes(float value)
    {
        Span<byte> raw = stackalloc byte[4];
        BinaryPrimitives.WriteSingleBigEndian(raw, value);
        return SwapBytesInWords(raw);
    }

    public byte[] GetBytes(double value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(raw, value);
        return SwapBytesInWords(raw);
    }

    public byte[] GetBytes(bool value) => new byte[] { (byte)(value ? 1 : 0) };

    public byte[] GetBytes(string value, int length, Encoding encoding) =>
        ByteTransformHelpers.GetStringBytesSafe(value, length, encoding);

    private static void SwapBytesInWords(byte[] buffer, int index, int count, Span<byte> destination)
    {
        ByteTransformHelpers.ValidateRange(buffer, index, count);
        for (var i = 0; i < count; i += 2)
        {
            destination[i] = buffer[index + i + 1];
            destination[i + 1] = buffer[index + i];
        }
    }

    private static byte[] SwapBytesInWords(ReadOnlySpan<byte> raw)
    {
        var result = new byte[raw.Length];
        for (var i = 0; i < raw.Length; i += 2)
        {
            result[i] = raw[i + 1];
            result[i + 1] = raw[i];
        }

        return result;
    }
}
