using System.IO;
using System.Net.Sockets;
using System.Text;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using Microsoft.Extensions.Logging;
using S7.Net;

namespace ClearVision.PlcComm.Siemens;

/// <summary>
/// 西门子 S7 客户端（基于 MIT 开源 S7NetPlus 实现）
/// 支持 S7-200 / S7-200 Smart / S7-300 / S7-400 / S7-1200 / S7-1500
/// 原生支持西门子 S7 STRING[n] 2 字节头 [MaxLen, CurLen, ASCII...] 保护编解码。
/// </summary>
public class SiemensS7Client : PlcBaseClient
{
    public const int MaxS7StringLength = 254;
    private const int S7StringHeaderBytes = 2;

    private readonly S7AddressParser _addressParser = new();
    private readonly SiemensCpuType _cpuType;
    private readonly int _rack;
    private readonly int _slot;
    private Plc? _plc;

    public SiemensS7Client(
        string ipAddress,
        SiemensCpuType cpuType = SiemensCpuType.S71200,
        int rack = 0,
        int slot = 1,
        ILogger? logger = null)
        : base(logger)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            throw new ArgumentException("IP 地址不能为空", nameof(ipAddress));
        if (rack is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(rack), rack, "S7 Rack must be between 0 and 15.");
        if (slot is < 0 or > 31)
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "S7 Slot must be between 0 and 31.");

        IpAddress = ipAddress.Trim();
        Port = DefaultPort;
        _cpuType = cpuType;
        _rack = rack;
        _slot = slot;
        ByteTransform = BigEndianTransform.Instance;
    }

    public override int DefaultPort => 102;
    public SiemensCpuType CpuType => _cpuType;
    public int Rack => _rack;
    public int Slot => _slot;

    protected override bool UsesManagedTcpTransport => false;

    public override bool IsConnected => !IsDisposed && Volatile.Read(ref _plc)?.IsConnected == true;

    protected override bool HasActiveConnectionResources() => Volatile.Read(ref _plc) != null;

    /// <summary>
    /// 编码西门子 S7 STRING[maxLength] 二进制载荷：[MaxLen, CurLen, ASCII...]
    /// </summary>
    public static byte[] EncodeS7String(string value, byte maxLength)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (maxLength is < 1 or > MaxS7StringLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxLength),
                maxLength,
                $"S7 STRING MaxLen 必须在 1..{MaxS7StringLength} 之间。");
        }

        var ascii = Encoding.ASCII.GetBytes(value);
        if (value.Any(static ch => ch > 0x7F))
        {
            throw new ArgumentException("S7 STRING 仅支持 ASCII 字符（检测到非 ASCII 字符，已拒绝写入以防静默替换为 '?'）。", nameof(value));
        }

        if (ascii.Length > maxLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                $"字符串字节长度 ({ascii.Length}) 超出 S7 STRING[{maxLength}] 容量上限。");
        }

        var buffer = new byte[S7StringHeaderBytes + ascii.Length];
        buffer[0] = maxLength;
        buffer[1] = (byte)ascii.Length;
        Array.Copy(ascii, 0, buffer, S7StringHeaderBytes, ascii.Length);
        return buffer;
    }

    /// <summary>
    /// 解码西门子 S7 STRING[n] 二进制载荷：[MaxLen, CurLen, ASCII...]
    /// </summary>
    public static string DecodeS7String(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < S7StringHeaderBytes)
            return string.Empty;

        var maxLen = buffer[0];
        var curLen = buffer[1];
        var effectiveLen = Math.Min(Math.Min((int)curLen, (int)maxLen), buffer.Length - S7StringHeaderBytes);
        if (effectiveLen <= 0)
            return string.Empty;

        var text = Encoding.ASCII.GetString(buffer.Slice(S7StringHeaderBytes, effectiveLen));
        var nullIndex = text.IndexOf('\0');
        return nullIndex >= 0 ? text[..nullIndex] : text;
    }

    protected override OperateResult ValidateTypedAccess<T>(string address, bool isWrite)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        var isBitAddress = parsed.Content.DataType == PlcDataType.Bit;
        if (isBitAddress && typeof(T) != typeof(bool))
        {
            return OperateResult.Failure(
                $"S7 位地址 '{address}' 仅支持 bool 类型访问，拒绝 {typeof(T).Name} 以防破坏相邻位。");
        }

        if (!isBitAddress && isWrite && typeof(T) == typeof(bool))
        {
            return OperateResult.Failure(
                $"S7 非位地址 '{address}' 不支持直接写入 bool，请使用带位偏移的位地址（如 DB1.DBX0.0 或 M0.0）。");
        }

        return OperateResult.Success();
    }

    protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var effectivePort = Port > 0 ? Port : DefaultPort;
        var plc = new Plc(MapCpuType(_cpuType), IpAddress, effectivePort, (short)_rack, (short)_slot)
        {
            ReadTimeout = NormalizeS7Timeout(ReadTimeout),
            WriteTimeout = NormalizeS7Timeout(WriteTimeout)
        };

        try
        {
            await plc.OpenAsync(ct);
            if (IsDisposed)
            {
                try { plc.Close(); } catch { }
                return false;
            }

            Volatile.Write(ref _plc, plc);
            if (IsDisposed)
            {
                var racePlc = Interlocked.Exchange(ref _plc, null);
                if (racePlc != null)
                {
                    try { racePlc.Close(); } catch { }
                }

                return false;
            }

            return plc.IsConnected;
        }
        catch
        {
            try { plc.Close(); } catch { }
            throw;
        }
    }

    protected override Task DisconnectCoreAsync()
    {
        var plc = Interlocked.Exchange(ref _plc, null);
        if (plc != null)
        {
            try { plc.Close(); } catch { }
        }

        return Task.CompletedTask;
    }

    protected override void ForcePhysicalClose()
    {
        var plc = Interlocked.Exchange(ref _plc, null);
        if (plc != null)
        {
            try { plc.Close(); } catch { }
        }
    }

    protected override ushort GetReadLengthForType<T>(string address)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return 1;

        if (parsed.Content.DataType == PlcDataType.Bit)
            return 1;

        var (targetBytes, _) = GetTypeInfo<T>();
        var elementBytes = GetElementByteSize(parsed.Content.DataType);
        return (ushort)((targetBytes + elementBytes - 1) / elementBytes);
    }

    /// <summary>
    /// 按西门子 S7 STRING[n] 2 字节头格式读取字符串（读取 2 + length 字节并依据 [MaxLen, CurLen] 解码）。
    /// </summary>
    public override Task<OperateResult<string>> ReadStringAsync(
        string address,
        ushort length,
        CancellationToken ct = default)
    {
        return ExecuteWithReconnectAsync(async () =>
        {
            var parsed = _addressParser.Parse(address);
            if (!parsed.IsSuccess || parsed.Content == null)
                return OperateResult<string>.Failure(parsed.ErrorCode, parsed.Message);

            if (parsed.Content.DataType == PlcDataType.Bit)
                return OperateResult<string>.Failure($"S7 位地址 '{address}' 不支持字符串读取。");

            if (length is 0 or > MaxS7StringLength)
                return OperateResult<string>.Failure($"S7 STRING 读取长度必须在 1..{MaxS7StringLength} 之间，当前为 {length}。");

            var totalBytes = S7StringHeaderBytes + length;
            if (parsed.Content.StartAddress + totalBytes - 1 > S7AddressParser.MaxByteOffset)
            {
                return OperateResult<string>.Failure(
                    $"S7 STRING 读取范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}。");
            }

            var readResult = await ReadBytesProtocolAsync(address, (ushort)totalBytes, ct);
            if (!readResult.IsSuccess || readResult.Content == null)
                return OperateResult<string>.Failure(readResult.ErrorCode, readResult.Message);

            if (readResult.Content.Length < S7StringHeaderBytes)
                return OperateResult<string>.Failure("S7 STRING 响应长度不足 2 字节头。");

            return OperateResult<string>.Success(DecodeS7String(readResult.Content));
        }, "ReadString", ct);
    }

    /// <summary>
    /// 按西门子 S7 STRING[n] 2 字节头格式写入字符串：
    /// 先读取 PLC 现有 2 字节头以保留 MaxLen 并校验写入长度不越界，防止覆盖 PLC 字符串头或后续变量内存。
    /// </summary>
    public override Task<OperateResult> WriteStringAsync(
        string address,
        string value,
        CancellationToken ct = default)
    {
        return ExecuteWithReconnectAsync(async () =>
        {
            if (string.IsNullOrEmpty(value))
                return OperateResult.Failure("Write value cannot be empty.");

            var parsed = _addressParser.Parse(address);
            if (!parsed.IsSuccess || parsed.Content == null)
                return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

            if (parsed.Content.DataType == PlcDataType.Bit)
                return OperateResult.Failure($"S7 位地址 '{address}' 不支持字符串写入。");

            if (value.Any(static ch => ch > 0x7F))
                return OperateResult.Failure("S7 STRING 仅支持 ASCII 字符（检测到非 ASCII 字符，已拒绝写入以防静默替换为 '?'）。");

            var ascii = Encoding.ASCII.GetBytes(value);
            if (ascii.Length > MaxS7StringLength)
                return OperateResult.Failure($"S7 STRING 写入长度不能超过 {MaxS7StringLength} 字节，当前为 {ascii.Length} 字节。");

            if (parsed.Content.StartAddress + S7StringHeaderBytes - 1 > S7AddressParser.MaxByteOffset)
                return OperateResult.Failure($"S7 STRING 地址偏移超出最大范围 {S7AddressParser.MaxByteOffset}。");

            var headerResult = await ReadBytesProtocolAsync(address, S7StringHeaderBytes, ct);
            if (!headerResult.IsSuccess || headerResult.Content == null || headerResult.Content.Length < S7StringHeaderBytes)
            {
                return OperateResult.Failure(
                    headerResult.ErrorCode,
                    string.IsNullOrWhiteSpace(headerResult.Message)
                        ? "读取 PLC S7 STRING 2 字节头失败。"
                        : $"读取 PLC S7 STRING 头失败: {headerResult.Message}");
            }

            var existingMaxLen = headerResult.Content[0];
            if (existingMaxLen > MaxS7StringLength)
            {
                return OperateResult.Failure(
                    $"目标地址 '{address}' 的 S7 STRING MaxLen 头无效 ({existingMaxLen})，已中止写入以保护 PLC 内存。");
            }

            if (existingMaxLen > 0 && ascii.Length > existingMaxLen)
            {
                return OperateResult.Failure(
                    $"写入字符串长度 ({ascii.Length}) 超出 PLC 已声明的 S7 STRING[{existingMaxLen}] 最大容量，已中止写入。");
            }

            var effectiveMaxLen = existingMaxLen > 0 ? existingMaxLen : (byte)ascii.Length;
            var payload = EncodeS7String(value, effectiveMaxLen);
            if (parsed.Content.StartAddress + payload.Length - 1 > S7AddressParser.MaxByteOffset)
            {
                return OperateResult.Failure(
                    $"S7 STRING 写入范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}。");
            }

            return await WriteBytesProtocolAsync(address, payload, ct);
        }, "WriteString", ct);
    }

    /// <summary>
    /// 显式指定 S7 STRING[maxLength] 容量的字符串写入（直接编码 [maxLength, CurLen, ASCII...] 写入）。
    /// </summary>
    public Task<OperateResult> WriteS7StringAsync(
        string address,
        string value,
        byte maxLength,
        CancellationToken ct = default)
    {
        return ExecuteWithReconnectAsync(async () =>
        {
            if (value == null)
                return OperateResult.Failure("Write value cannot be null.");
            if (maxLength is < 1 or > MaxS7StringLength)
                return OperateResult.Failure($"S7 STRING MaxLen 必须在 1..{MaxS7StringLength} 之间。");

            var parsed = _addressParser.Parse(address);
            if (!parsed.IsSuccess || parsed.Content == null)
                return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

            if (parsed.Content.DataType == PlcDataType.Bit)
                return OperateResult.Failure($"S7 位地址 '{address}' 不支持字符串写入。");

            if (value.Any(static ch => ch > 0x7F))
                return OperateResult.Failure("S7 STRING 仅支持 ASCII 字符（检测到非 ASCII 字符，已拒绝写入以防静默替换为 '?'）。");

            var asciiLen = Encoding.ASCII.GetByteCount(value);
            if (asciiLen > maxLength)
            {
                return OperateResult.Failure(
                    $"写入字符串长度 ({asciiLen}) 超出指定的 S7 STRING[{maxLength}] 容量上限。");
            }

            var payload = EncodeS7String(value, maxLength);
            if (parsed.Content.StartAddress + payload.Length - 1 > S7AddressParser.MaxByteOffset)
            {
                return OperateResult.Failure(
                    $"S7 STRING 写入范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}。");
            }

            return await WriteBytesProtocolAsync(address, payload, ct);
        }, "WriteString", ct);
    }

    protected override async Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult<byte[]>.Failure(parsed.ErrorCode, parsed.Message);

        if (length == 0)
            return OperateResult<byte[]>.Failure("Read length must be greater than zero.");

        ct.ThrowIfCancellationRequested();
        var plcAddress = parsed.Content;
        if (plcAddress.DataType == PlcDataType.Bit)
        {
            return length <= 1
                ? await ReadSingleBoolAsync(address, ct)
                : await ReadBoolArrayAsync(address, length, ct);
        }

        if (!TryGetByteCount(plcAddress.DataType, length, plcAddress.StartAddress, out var byteCount, out var countError))
            return OperateResult<byte[]>.Failure(countError);

        return await ReadBytesProtocolAsync(address, byteCount, ct);
    }

    protected override async Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        if (value == null || value.Length == 0)
            return OperateResult.Failure("Write value cannot be empty.");

        ct.ThrowIfCancellationRequested();
        var plcAddress = parsed.Content;
        if (plcAddress.DataType == PlcDataType.Bit)
        {
            if (value.Length == 1)
                return await WriteBoolProtocolAsync(address, value[0] != 0, ct);

            // 先预校验所有目标位地址，防止中途越界造成部分写入脏状态
            var targets = new string[value.Length];
            for (var i = 0; i < value.Length; i++)
            {
                var bitIndex = plcAddress.BitOffset + i;
                var byteAddress = plcAddress.StartAddress + (bitIndex / 8);
                var bitOffset = bitIndex % 8;
                var targetAddress = FormatBitAddress(plcAddress, byteAddress, bitOffset);
                var targetParsed = _addressParser.Parse(targetAddress);
                if (!targetParsed.IsSuccess || targetParsed.Content == null)
                {
                    return OperateResult.Failure(
                        targetParsed.ErrorCode,
                        targetParsed.Message ?? $"Invalid target bit address: {targetAddress}");
                }

                targets[i] = targetAddress;
            }

            for (var i = 0; i < value.Length; i++)
            {
                var bitResult = await WriteBoolProtocolAsync(targets[i], value[i] != 0, ct);
                if (!bitResult.IsSuccess)
                    return bitResult;
            }

            return OperateResult.Success();
        }

        if ((long)plcAddress.StartAddress + value.Length - 1 > S7AddressParser.MaxByteOffset)
        {
            return OperateResult.Failure(
                $"S7 写入范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}（起始 {plcAddress.StartAddress}，字节数 {value.Length}）。");
        }

        return await WriteBytesProtocolAsync(address, value, ct);
    }

    protected virtual async Task<OperateResult<byte[]>> ReadBytesProtocolAsync(
        string address,
        ushort byteCount,
        CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult<byte[]>.Failure(parsed.ErrorCode, parsed.Message);

        if (byteCount == 0)
            return OperateResult<byte[]>.Failure("Read byte count must be greater than zero.");

        if ((long)parsed.Content.StartAddress + byteCount - 1 > S7AddressParser.MaxByteOffset)
        {
            return OperateResult<byte[]>.Failure(
                $"S7 读取范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}（起始 {parsed.Content.StartAddress}，字节数 {byteCount}）。");
        }

        var plc = RequireConnectedPlc();
        var (dataType, db) = MapS7Area(parsed.Content);

        using var timeoutCts = CreateOperationTimeoutCts(ReadTimeout, ct);
        try
        {
            var bytes = await plc.ReadBytesAsync(dataType, db, parsed.Content.StartAddress, byteCount, timeoutCts.Token);
            return OperateResult<byte[]>.Success(bytes);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"S7 读取超时 ({NormalizeOperationTimeoutMs(ReadTimeout)}ms)");
        }
        catch (PlcException ex) when (IsTransportError(ex))
        {
            throw new IOException($"S7 传输错误 ({ex.ErrorCode}): {ex.Message}", ex);
        }
        catch (PlcException ex)
        {
            return OperateResult<byte[]>.Failure((int)ex.ErrorCode, ex.Message);
        }
    }

    protected virtual async Task<OperateResult<bool>> ReadBoolProtocolAsync(string address, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult<bool>.Failure(parsed.ErrorCode, parsed.Message);

        if (parsed.Content.BitOffset is < 0 or > 7)
            return OperateResult<bool>.Failure($"地址 '{address}' 不是有效的 S7 位地址（缺少 0..7 位偏移）。");

        var bytesResult = await ReadBytesProtocolAsync(address, 1, ct);
        if (!bytesResult.IsSuccess || bytesResult.Content == null || bytesResult.Content.Length == 0)
            return OperateResult<bool>.Failure(bytesResult.ErrorCode, bytesResult.Message);

        var bitValue = (bytesResult.Content[0] & (1 << parsed.Content.BitOffset)) != 0;
        return OperateResult<bool>.Success(bitValue);
    }

    protected virtual async Task<OperateResult<bool[]>> ReadBoolProtocolAsync(
        string address,
        ushort length,
        CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult<bool[]>.Failure(parsed.ErrorCode, parsed.Message);

        if (length == 0)
            return OperateResult<bool[]>.Failure("Read length must be greater than zero.");

        var startBit = parsed.Content.BitOffset;
        if (startBit is < 0 or > 7)
            return OperateResult<bool[]>.Failure($"地址 '{address}' 不是有效的 S7 位地址（缺少 0..7 位偏移）。");

        var byteCountLong = ((long)startBit + length + 7) / 8;
        if (byteCountLong <= 0 || byteCountLong > ushort.MaxValue ||
            parsed.Content.StartAddress + byteCountLong - 1 > S7AddressParser.MaxByteOffset)
        {
            return OperateResult<bool[]>.Failure(
                $"S7 位读取范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}（起始 {parsed.Content.StartAddress}.{startBit}，位数 {length}）。");
        }

        var byteCount = (ushort)byteCountLong;
        var bytesResult = await ReadBytesProtocolAsync(address, byteCount, ct);
        if (!bytesResult.IsSuccess || bytesResult.Content == null)
            return OperateResult<bool[]>.Failure(bytesResult.ErrorCode, bytesResult.Message);

        if (bytesResult.Content.Length < byteCount)
            throw new IOException($"S7 位读取响应字节不足: 预期 {byteCount} 字节，实际 {bytesResult.Content.Length} 字节");

        var values = new bool[length];
        for (var i = 0; i < length; i++)
        {
            var absoluteBit = startBit + i;
            var byteIndex = absoluteBit / 8;
            var bitOffset = absoluteBit % 8;
            values[i] = (bytesResult.Content[byteIndex] & (1 << bitOffset)) != 0;
        }

        return OperateResult<bool[]>.Success(values);
    }

    protected virtual async Task<OperateResult> WriteBoolProtocolAsync(
        string address,
        bool value,
        CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        if (parsed.Content.BitOffset is < 0 or > 7)
            return OperateResult.Failure($"地址 '{address}' 不是有效的 S7 位地址（缺少 0..7 位偏移）。");

        var plc = RequireConnectedPlc();
        var (dataType, db) = MapS7Area(parsed.Content);

        using var timeoutCts = CreateOperationTimeoutCts(WriteTimeout, ct);
        try
        {
            await plc.WriteBitAsync(dataType, db, parsed.Content.StartAddress, parsed.Content.BitOffset, value, timeoutCts.Token);
            return OperateResult.Success();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"S7 位写入超时 ({NormalizeOperationTimeoutMs(WriteTimeout)}ms)");
        }
        catch (PlcException ex) when (IsTransportError(ex))
        {
            throw new IOException($"S7 传输错误 ({ex.ErrorCode}): {ex.Message}", ex);
        }
        catch (PlcException ex)
        {
            return OperateResult.Failure((int)ex.ErrorCode, ex.Message);
        }
    }

    protected virtual async Task<OperateResult> WriteBytesProtocolAsync(
        string address,
        byte[] value,
        CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        if (value == null || value.Length == 0)
            return OperateResult.Failure("Write value cannot be empty.");

        if ((long)parsed.Content.StartAddress + value.Length - 1 > S7AddressParser.MaxByteOffset)
        {
            return OperateResult.Failure(
                $"S7 写入范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}（起始 {parsed.Content.StartAddress}，字节数 {value.Length}）。");
        }

        var plc = RequireConnectedPlc();
        var (dataType, db) = MapS7Area(parsed.Content);

        using var timeoutCts = CreateOperationTimeoutCts(WriteTimeout, ct);
        try
        {
            await plc.WriteBytesAsync(dataType, db, parsed.Content.StartAddress, value, timeoutCts.Token);
            return OperateResult.Success();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"S7 写入超时 ({NormalizeOperationTimeoutMs(WriteTimeout)}ms)");
        }
        catch (PlcException ex) when (IsTransportError(ex))
        {
            throw new IOException($"S7 传输错误 ({ex.ErrorCode}): {ex.Message}", ex);
        }
        catch (PlcException ex)
        {
            return OperateResult.Failure((int)ex.ErrorCode, ex.Message);
        }
    }

    private Plc RequireConnectedPlc()
    {
        var plc = Volatile.Read(ref _plc);
        if (plc == null || !plc.IsConnected)
            throw new IOException("S7 PLC 未连接");

        plc.ReadTimeout = NormalizeS7Timeout(ReadTimeout);
        plc.WriteTimeout = NormalizeS7Timeout(WriteTimeout);
        return plc;
    }

    private static int NormalizeS7Timeout(int timeoutMs) =>
        timeoutMs > 0 ? timeoutMs : DefaultIoTimeoutMs;

    private async Task<OperateResult<byte[]>> ReadSingleBoolAsync(string address, CancellationToken ct)
    {
        var result = await ReadBoolProtocolAsync(address, ct);
        return result.IsSuccess
            ? OperateResult<byte[]>.Success(new[] { result.Content ? (byte)1 : (byte)0 })
            : OperateResult<byte[]>.Failure(result.ErrorCode, result.Message);
    }

    private async Task<OperateResult<byte[]>> ReadBoolArrayAsync(string address, ushort length, CancellationToken ct)
    {
        var result = await ReadBoolProtocolAsync(address, length, ct);
        return result.IsSuccess
            ? OperateResult<byte[]>.Success((result.Content ?? Array.Empty<bool>()).Select(value => value ? (byte)1 : (byte)0).ToArray())
            : OperateResult<byte[]>.Failure(result.ErrorCode, result.Message);
    }

    private static (DataType dataType, int db) MapS7Area(PlcAddress address)
    {
        return address.AreaType.ToUpperInvariant() switch
        {
            "DB" => (DataType.DataBlock, address.DbNumber),
            // S7-200 / S7-200 Smart 的 V 区在 S7Comm 协议层统一映射到 DB1 (0x84)
            "V" => (DataType.DataBlock, 1),
            "M" => (DataType.Memory, 0),
            "I" or "E" => (DataType.Input, 0),
            "Q" or "A" => (DataType.Output, 0),
            "T" => (DataType.Timer, 0),
            "C" => (DataType.Counter, 0),
            _ => throw new NotSupportedException($"Unsupported S7 area: {address.AreaType}")
        };
    }

    private static string FormatBitAddress(PlcAddress template, int byteAddress, int bitOffset)
    {
        return template.AreaType.Equals("DB", StringComparison.OrdinalIgnoreCase)
            ? $"DB{template.DbNumber}.DBX{byteAddress}.{bitOffset}"
            : $"{template.AreaType.ToUpperInvariant()}{byteAddress}.{bitOffset}";
    }

    public static bool IsTransportError(PlcException ex) =>
        ex.ErrorCode is ErrorCode.ConnectionError or
            ErrorCode.SendData or
            ErrorCode.ReadData or
            ErrorCode.WrongNumberReceivedBytes or
            ErrorCode.IPAddressNotAvailable ||
        ex.InnerException is IOException or SocketException;

    public static ushort GetElementByteSize(PlcDataType dataType) =>
        dataType switch
        {
            PlcDataType.Bit or PlcDataType.Byte => 1,
            PlcDataType.Word or PlcDataType.Int16 => 2,
            PlcDataType.DWord or PlcDataType.Int32 or PlcDataType.Float => 4,
            PlcDataType.LWord or PlcDataType.Double => 8,
            _ => 2
        };

    internal static bool TryGetByteCount(
        PlcDataType dataType,
        ushort count,
        int startAddress,
        out ushort byteCount,
        out string error)
    {
        var typeSize = GetElementByteSize(dataType);
        var totalBytes = (long)typeSize * count;
        if (totalBytes <= 0 || totalBytes > ushort.MaxValue)
        {
            byteCount = 0;
            error = $"S7 读取字节总数溢出（单元素 {typeSize} 字节 × 数量 {count} = {totalBytes} 字节）。";
            return false;
        }

        if (startAddress + totalBytes - 1 > S7AddressParser.MaxByteOffset)
        {
            byteCount = 0;
            error = $"S7 读取范围超出最大字节偏移 {S7AddressParser.MaxByteOffset}（起始 {startAddress}，字节数 {totalBytes}）。";
            return false;
        }

        byteCount = (ushort)totalBytes;
        error = string.Empty;
        return true;
    }

    private static S7.Net.CpuType MapCpuType(SiemensCpuType cpuType)
    {
        return cpuType switch
        {
            SiemensCpuType.S7200 => S7.Net.CpuType.S7200,
            SiemensCpuType.S7200Smart => S7.Net.CpuType.S7200Smart,
            SiemensCpuType.S7300 => S7.Net.CpuType.S7300,
            SiemensCpuType.S7400 => S7.Net.CpuType.S7400,
            SiemensCpuType.S71200 => S7.Net.CpuType.S71200,
            SiemensCpuType.S71500 => S7.Net.CpuType.S71500,
            _ => S7.Net.CpuType.S71200
        };
    }
}
