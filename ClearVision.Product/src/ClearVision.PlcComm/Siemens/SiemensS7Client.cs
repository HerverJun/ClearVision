using System.IO;
using System.Net.Sockets;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using Microsoft.Extensions.Logging;
using S7.Net;

namespace ClearVision.PlcComm.Siemens;

/// <summary>
/// 西门子 S7 客户端（基于 MIT 开源 S7NetPlus 实现）
/// 支持 S7-200 / S7-200 Smart / S7-300 / S7-400 / S7-1200 / S7-1500
/// </summary>
public class SiemensS7Client : PlcBaseClient
{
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
        if (rack is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(rack), rack, "S7 Rack must be between 0 and 15.");
        if (slot is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "S7 Slot must be between 0 and 15.");

        IpAddress = ipAddress;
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

    public override bool IsConnected => !_disposed && _plc?.IsConnected == true;

    protected override bool HasActiveConnectionResources() => _plc != null;

    protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var effectivePort = Port > 0 ? Port : DefaultPort;
        var plc = new Plc(MapCpuType(_cpuType), IpAddress, effectivePort, (short)_rack, (short)_slot)
        {
            ReadTimeout = ReadTimeout,
            WriteTimeout = WriteTimeout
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
            try
            {
                plc.Close();
            }
            catch
            {
            }

            throw;
        }
    }

    protected override Task DisconnectCoreAsync()
    {
        var plc = Interlocked.Exchange(ref _plc, null);
        if (plc != null)
        {
            try
            {
                plc.Close();
            }
            catch
            {
            }
        }

        return Task.CompletedTask;
    }

    protected override void ForcePhysicalClose()
    {
        var plc = _plc;
        if (plc != null)
        {
            try
            {
                plc.Close();
            }
            catch
            {
            }
        }
    }

    protected override ushort GetReadLengthForType<T>(string address)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
        {
            return 1;
        }

        if (parsed.Content.DataType == PlcDataType.Bit)
        {
            return 1;
        }

        var (targetBytes, _) = GetTypeInfo<T>();
        var elementBytes = GetElementByteSize(parsed.Content.DataType);
        return (ushort)((targetBytes + elementBytes - 1) / elementBytes);
    }

    protected override async Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
        {
            return OperateResult<byte[]>.Failure(parsed.ErrorCode, parsed.Message);
        }

        if (length == 0)
        {
            return OperateResult<byte[]>.Failure("Read length must be greater than zero.");
        }

        ct.ThrowIfCancellationRequested();
        var plcAddress = parsed.Content;
        if (plcAddress.DataType == PlcDataType.Bit)
        {
            return length <= 1
                ? await ReadSingleBoolAsync(address, ct)
                : await ReadBoolArrayAsync(address, length, ct);
        }

        var byteCount = GetByteCount(plcAddress.DataType, length);
        return await ReadBytesProtocolAsync(address, byteCount, ct);
    }

    protected override async Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
        {
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);
        }

        if (value == null || value.Length == 0)
        {
            return OperateResult.Failure("Write value cannot be empty.");
        }

        ct.ThrowIfCancellationRequested();
        var plcAddress = parsed.Content;
        if (plcAddress.DataType == PlcDataType.Bit)
        {
            if (value.Length == 1)
            {
                return await WriteBoolProtocolAsync(address, value[0] != 0, ct);
            }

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

            // 支持连续多位写入，不再静默丢弃后续位
            for (var i = 0; i < value.Length; i++)
            {
                var bitResult = await WriteBoolProtocolAsync(targets[i], value[i] != 0, ct);
                if (!bitResult.IsSuccess)
                {
                    return bitResult;
                }
            }

            return OperateResult.Success();
        }

        return await WriteBytesProtocolAsync(address, value, ct);
    }

    protected override async Task<bool> PingCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await ReadBytesProtocolAsync(GetHeartbeatAddress(), 2, ct);
        return result.IsSuccess;
    }

    protected virtual string GetHeartbeatAddress() => "MW0";

    protected virtual async Task<OperateResult<byte[]>> ReadBytesProtocolAsync(
        string address,
        ushort byteCount,
        CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
        {
            return OperateResult<byte[]>.Failure(parsed.ErrorCode, parsed.Message);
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
            throw new TimeoutException($"S7 读取超时 ({ReadTimeout}ms)");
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
        {
            return OperateResult<bool>.Failure(parsed.ErrorCode, parsed.Message);
        }

        var bytesResult = await ReadBytesProtocolAsync(address, 1, ct);
        if (!bytesResult.IsSuccess || bytesResult.Content == null || bytesResult.Content.Length == 0)
        {
            return OperateResult<bool>.Failure(bytesResult.ErrorCode, bytesResult.Message);
        }

        var bitOffset = Math.Clamp(parsed.Content.BitOffset, 0, 7);
        var bitValue = (bytesResult.Content[0] & (1 << bitOffset)) != 0;
        return OperateResult<bool>.Success(bitValue);
    }

    protected virtual async Task<OperateResult<bool[]>> ReadBoolProtocolAsync(
        string address,
        ushort length,
        CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
        {
            return OperateResult<bool[]>.Failure(parsed.ErrorCode, parsed.Message);
        }

        var startBit = Math.Clamp(parsed.Content.BitOffset, 0, 7);
        var byteCount = checked((ushort)((startBit + length + 7) / 8));
        var bytesResult = await ReadBytesProtocolAsync(address, byteCount, ct);
        if (!bytesResult.IsSuccess || bytesResult.Content == null)
        {
            return OperateResult<bool[]>.Failure(bytesResult.ErrorCode, bytesResult.Message);
        }

        var values = new bool[length];
        for (var i = 0; i < length; i++)
        {
            var absoluteBit = startBit + i;
            var byteIndex = absoluteBit / 8;
            var bitOffset = absoluteBit % 8;
            values[i] = byteIndex < bytesResult.Content.Length &&
                        (bytesResult.Content[byteIndex] & (1 << bitOffset)) != 0;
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
        {
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);
        }

        var plc = RequireConnectedPlc();
        var (dataType, db) = MapS7Area(parsed.Content);
        var bitOffset = Math.Clamp(parsed.Content.BitOffset, 0, 7);

        using var timeoutCts = CreateOperationTimeoutCts(WriteTimeout, ct);
        try
        {
            await plc.WriteBitAsync(dataType, db, parsed.Content.StartAddress, bitOffset, value, timeoutCts.Token);
            return OperateResult.Success();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"S7 位写入超时 ({WriteTimeout}ms)");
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
        {
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);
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
            throw new TimeoutException($"S7 写入超时 ({WriteTimeout}ms)");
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
        var plc = _plc;
        if (plc == null || !plc.IsConnected)
        {
            throw new IOException("S7 PLC 未连接");
        }

        plc.ReadTimeout = ReadTimeout;
        plc.WriteTimeout = WriteTimeout;
        return plc;
    }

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

    private static bool IsTransportError(PlcException ex) =>
        ex.ErrorCode is ErrorCode.ConnectionError or
            ErrorCode.SendData or
            ErrorCode.ReadData or
            ErrorCode.IPAddressNotAvailable ||
        ex.InnerException is IOException or SocketException;

    internal static ushort GetElementByteSize(PlcDataType dataType) =>
        dataType switch
        {
            PlcDataType.Bit or PlcDataType.Byte => 1,
            PlcDataType.Word or PlcDataType.Int16 => 2,
            PlcDataType.DWord or PlcDataType.Int32 or PlcDataType.Float => 4,
            PlcDataType.LWord or PlcDataType.Double => 8,
            _ => 2
        };

    private static ushort GetByteCount(PlcDataType dataType, ushort count)
    {
        var typeSize = GetElementByteSize(dataType);
        return checked((ushort)(typeSize * count));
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
