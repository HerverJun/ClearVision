using System.Buffers.Binary;
using System.IO;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using Microsoft.Extensions.Logging;

namespace ClearVision.PlcComm.Omron;

/// <summary>
/// 欧姆龙 FINS/TCP 原生客户端（零商业依赖，默认 CDAB 字节序）
/// </summary>
public class OmronFinsClient : PlcBaseClient
{
    private const uint MaxFinsTcpLength = 65536;

    private readonly FinsAddressParser _addressParser = new();
    private readonly FinsFrameBuilder _frameBuilder = new();
    private byte _clientNode;
    private byte _serverNode;

    public OmronFinsClient(string ipAddress, ILogger? logger = null)
        : base(logger)
    {
        IpAddress = ipAddress;
        Port = DefaultPort;
        // 欧姆龙 CS/CJ/CP/NJ/NX 原生 32/64 位多字存储为 CDAB（字内大端、低字在前）
        ByteTransform = WordSwappedBigEndianTransform.Instance;
    }

    public override int DefaultPort => 9600;

    protected override bool RequiresWordAlignedStringWrite(string address) =>
        _addressParser.Parse(address) is { IsSuccess: true, Content.DataType: not PlcDataType.Bit };

    public byte ClientNode => _clientNode;
    public byte ServerNode => _serverNode;

    protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
    {
        var stream = _networkStream ?? throw new IOException("网络流未初始化");
        var handshakeRequest = _frameBuilder.BuildNodeAddressRequest();
        LogFrame("TX", handshakeRequest);

        await stream.WriteAsync(handshakeRequest, ct);
        await stream.FlushAsync(ct);

        var handshakeResponse = new byte[FinsFrameBuilder.NodeAddressResponseLength];
        if (!await ReadExactAsync(stream, handshakeResponse, 0, handshakeResponse.Length, ct))
        {
            _logger.LogWarning("[OmronFinsClient] FINS/TCP 节点握手响应不完整");
            return false;
        }

        LogFrame("RX", handshakeResponse);
        var (success, clientNode, serverNode, error) = _frameBuilder.ParseNodeAddressResponse(handshakeResponse);
        if (!success)
        {
            _logger.LogWarning("[OmronFinsClient] FINS/TCP 节点握手失败: {Error}", error);
            return false;
        }

        _clientNode = clientNode;
        _serverNode = serverNode;
        return true;
    }

    protected override Task DisconnectCoreAsync()
    {
        _clientNode = 0;
        _serverNode = 0;
        return Task.CompletedTask;
    }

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

        // FINS 字区按 16 位 Word 寻址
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
        var protocolStartAddress = FinsAddressParser.GetProtocolStartAddress(plcAddress);
        var bitOffset = isBit ? (byte)plcAddress.BitOffset : (byte)0;

        var request = _frameBuilder.BuildMemoryReadRequest(
            plcAddress.DeviceCode,
            protocolStartAddress,
            bitOffset,
            length,
            _clientNode,
            _serverNode,
            out var sid);

        var response = await SendAndReceiveAsync(request, ReadFinsResponseFrameAsync, ct);
        var (success, data, error) = _frameBuilder.ParseResponse(
            response,
            expectedSid: sid,
            expectedMrc: FinsFrameBuilder.MrcMemoryArea,
            expectedSrc: FinsFrameBuilder.SrcMemoryAreaRead);
        if (!success || data == null)
        {
            return OperateResult<byte[]>.Failure(error ?? "FINS 读取失败");
        }

        var expectedBytes = isBit ? length : length * 2;
        if (data.Length < expectedBytes)
        {
            return OperateResult<byte[]>.Failure(
                $"FINS 读取响应数据不足: 预期 {expectedBytes} 字节，实际 {data.Length} 字节");
        }

        if (isBit)
        {
            var normalizedBits = new byte[length];
            for (var i = 0; i < length; i++)
            {
                normalizedBits[i] = data[i] != 0 ? (byte)1 : (byte)0;
            }

            return OperateResult<byte[]>.Success(normalizedBits);
        }

        return OperateResult<byte[]>.Success(data);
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
        if (!isBit && value.Length % 2 != 0)
        {
            return OperateResult.Failure("FINS 字写入数据长度必须是 2 的倍数");
        }

        var wireData = isBit
            ? value.Select(item => item != 0 ? (byte)1 : (byte)0).ToArray()
            : value;
        var protocolStartAddress = FinsAddressParser.GetProtocolStartAddress(plcAddress);
        var bitOffset = isBit ? (byte)plcAddress.BitOffset : (byte)0;

        var request = _frameBuilder.BuildMemoryWriteRequest(
            plcAddress.DeviceCode,
            protocolStartAddress,
            bitOffset,
            wireData,
            isBit,
            _clientNode,
            _serverNode,
            out var sid);

        var response = await SendAndReceiveAsync(request, ReadFinsResponseFrameAsync, ct);
        var (success, _, error) = _frameBuilder.ParseResponse(
            response,
            expectedSid: sid,
            expectedMrc: FinsFrameBuilder.MrcMemoryArea,
            expectedSrc: FinsFrameBuilder.SrcMemoryAreaWrite);

        return success
            ? OperateResult.Success()
            : OperateResult.Failure(error ?? "FINS 写入失败");
    }

    protected override async Task<bool> PingCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await ReadCoreAsync("DM0", 1, ct);
        return result.IsSuccess;
    }

    private static async Task<byte[]> ReadFinsResponseFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[FinsFrameBuilder.TcpHeaderLength];
        if (!await ReadExactAsync(stream, header, 0, header.Length, ct))
        {
            throw new IOException("读取 FINS/TCP 响应头部时连接已断开");
        }

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        if (declaredLength < 8 || declaredLength > MaxFinsTcpLength)
        {
            throw new IOException($"非法 FINS/TCP 响应长度: {declaredLength}");
        }

        var payloadLength = checked((int)(declaredLength - 8));
        var fullFrame = new byte[header.Length + payloadLength];
        Array.Copy(header, 0, fullFrame, 0, header.Length);
        if (payloadLength > 0 && !await ReadExactAsync(stream, fullFrame, header.Length, payloadLength, ct))
        {
            throw new IOException("读取 FINS/TCP 响应载荷时连接已断开");
        }

        return fullFrame;
    }
}
