using System.Buffers.Binary;
using System.IO;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using Microsoft.Extensions.Logging;

namespace ClearVision.PlcComm.Mitsubishi;

/// <summary>
/// 三菱 MC 协议 3E Binary 原生 TCP 客户端（零商业依赖）
/// </summary>
public class MitsubishiMcClient : PlcBaseClient
{
    private readonly McAddressParser _addressParser = new();
    private readonly McFrameBuilder _frameBuilder = new();

    public MitsubishiMcClient(string ipAddress, ILogger? logger = null)
        : base(logger)
    {
        IpAddress = ipAddress;
        Port = DefaultPort;
        ByteTransform = LittleEndianTransform.Instance;
    }

    public override int DefaultPort => 5002;

    protected override bool RequiresWordAlignedStringWrite(string address) =>
        _addressParser.Parse(address) is { IsSuccess: true, Content.DataType: not PlcDataType.Bit };

    protected override Task<bool> ConnectCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // MC 3E/TCP 建链后无需额外应用层握手
        return Task.FromResult(true);
    }

    protected override Task DisconnectCoreAsync() => Task.CompletedTask;

    protected override ushort GetReadLengthForType<T>(string address)
    {
        var parsed = _addressParser.Parse(address);
        if (parsed.IsSuccess && parsed.Content?.DataType == PlcDataType.Bit)
        {
            return 1;
        }

        var (byteLength, _) = GetTypeInfo<T>();
        if (typeof(T) == typeof(bool))
        {
            return 1;
        }

        // MC 字元件按 16 位 Word 寻址
        return (ushort)Math.Max(1, (byteLength + 1) / 2);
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

        var plcAddress = parsed.Content;
        var isBit = plcAddress.DataType == PlcDataType.Bit;
        var request = _frameBuilder.BuildReadRequest(plcAddress.DeviceCode, plcAddress.StartAddress, length, isBit);
        var response = await SendAndReceiveAsync(request, ReadMcResponseFrameAsync, ct);
        var (success, rawData, error) = _frameBuilder.ParseReadResponse(response);
        if (!success || rawData == null)
        {
            return OperateResult<byte[]>.Failure(error ?? "MC 读取失败");
        }

        if (isBit)
        {
            var unpacked = McFrameBuilder.UnpackBitReadPayload(rawData, length);
            return OperateResult<byte[]>.Success(unpacked);
        }

        var expectedWordBytes = length * 2;
        if (rawData.Length < expectedWordBytes)
        {
            return OperateResult<byte[]>.Failure(
                $"MC 字读取响应数据不足: 预期 {expectedWordBytes} 字节，实际 {rawData.Length} 字节");
        }

        return OperateResult<byte[]>.Success(rawData);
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

        var plcAddress = parsed.Content;
        var isBit = plcAddress.DataType == PlcDataType.Bit;
        ushort pointCount;
        if (isBit)
        {
            if (value.Length > ushort.MaxValue)
            {
                return OperateResult.Failure("MC 位写入点数超出最大限制");
            }

            pointCount = (ushort)value.Length;
        }
        else
        {
            if (value.Length % 2 != 0)
            {
                return OperateResult.Failure("MC 字写入数据长度必须是 2 的倍数");
            }

            pointCount = checked((ushort)(value.Length / 2));
        }

        var request = _frameBuilder.BuildWriteRequest(plcAddress.DeviceCode, plcAddress.StartAddress, pointCount, value, isBit);
        var response = await SendAndReceiveAsync(request, ReadMcResponseFrameAsync, ct);
        var (success, error) = _frameBuilder.ParseWriteResponse(response);
        return success
            ? OperateResult.Success()
            : OperateResult.Failure(error ?? "MC 写入失败");
    }

    protected override async Task<bool> PingCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await ReadCoreAsync("D0", 1, ct);
        return result.IsSuccess;
    }

    private static async Task<byte[]> ReadMcResponseFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[McFrameBuilder.HeaderLength];
        if (!await ReadExactAsync(stream, header, 0, header.Length, ct))
        {
            throw new IOException("读取 MC 响应头部时连接已断开");
        }

        var dataLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(7, 2));
        if (dataLength < 2)
        {
            throw new IOException($"非法 MC 响应数据长度: {dataLength}");
        }

        var fullFrame = new byte[header.Length + dataLength];
        Array.Copy(header, 0, fullFrame, 0, header.Length);
        if (!await ReadExactAsync(stream, fullFrame, header.Length, dataLength, ct))
        {
            throw new IOException("读取 MC 响应载荷时连接已断开");
        }

        return fullFrame;
    }
}
