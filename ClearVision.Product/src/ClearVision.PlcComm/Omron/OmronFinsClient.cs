using System.Buffers.Binary;
using System.IO;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using Microsoft.Extensions.Logging;

namespace ClearVision.PlcComm.Omron;

/// <summary>
/// 欧姆龙 FINS/TCP 原生客户端（零商业依赖，默认 CDAB 字节序，支持自动分片、16B 拒绝帧速返与 SID 失步强制断连）
/// </summary>
public class OmronFinsClient : PlcBaseClient
{
    public const int MaxWordsPerFrame = 960;
    public const int MaxBitsPerFrame = 1900;
    private const uint MaxFinsTcpLength = 65536;

    private readonly FinsAddressParser _addressParser = new();
    private readonly FinsFrameBuilder _frameBuilder = new();
    private byte _localNode;
    private byte _remoteNode;
    private byte _clientNode;
    private byte _serverNode;

    public OmronFinsClient(string ipAddress, ILogger? logger = null)
        : this(ipAddress, logger, 0, 0)
    {
    }

    public OmronFinsClient(string ipAddress, ILogger? logger, byte localNode, byte remoteNode)
        : base(logger)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            throw new ArgumentException("IP 地址不能为空", nameof(ipAddress));

        IpAddress = ipAddress.Trim();
        Port = DefaultPort;
        LocalNode = localNode;
        RemoteNode = remoteNode;
        // 欧姆龙 CS/CJ/CP/NJ/NX 原生 32/64 位多字存储为 CDAB（字内大端、低字在前）
        ByteTransform = WordSwappedBigEndianTransform.Instance;
    }

    public override int DefaultPort => 9600;

    protected override bool RequiresWordAlignedStringWrite(string address) =>
        _addressParser.Parse(address) is { IsSuccess: true, Content.DataType: not PlcDataType.Bit };

    protected override OperateResult ValidateStringAccess(string address, bool isWrite)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        if (parsed.Content.DataType == PlcDataType.Bit)
        {
            return OperateResult.Failure(
                $"FINS 位地址 '{address}' 不支持字符串{(isWrite ? "写入" : "读取")}，请使用字地址（如 DM/EM/WR）。");
        }

        return OperateResult.Success();
    }

    protected override OperateResult ValidateTypedAccess<T>(string address, bool isWrite)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        var isBitAddress = parsed.Content.DataType == PlcDataType.Bit;
        if (isBitAddress)
        {
            if (typeof(T) != typeof(bool))
            {
                return OperateResult.Failure(
                    $"FINS 位地址 '{address}' 仅支持 bool 类型访问，拒绝 {typeof(T).Name} 以防破坏相邻位。");
            }

            return OperateResult.Success();
        }

        if (isWrite && (typeof(T) == typeof(bool) || typeof(T) == typeof(byte)))
        {
            return OperateResult.Failure(
                $"FINS 字地址 '{address}' 不支持直接写入单字节类型 {typeof(T).Name}（最小写入单位为 16 位字），请改用 ushort/short 或位地址。");
        }

        return OperateResult.Success();
    }

    /// <summary>
    /// 可选客户端本地 FINS 节点号（0 表示由 PLC 自动分配，1..254 表示显式指定）。
    /// </summary>
    public byte LocalNode
    {
        get => _localNode;
        set
        {
            if (value == 255)
                throw new ArgumentOutOfRangeException(nameof(value), value, "FINS LocalNode 必须为 0（自动）或 1..254。");
            _localNode = value;
        }
    }

    /// <summary>
    /// 可选目标 PLC FINS 节点号（0 表示使用握手响应节点号，1..254 表示显式指定）。
    /// </summary>
    public byte RemoteNode
    {
        get => _remoteNode;
        set
        {
            if (value == 255)
                throw new ArgumentOutOfRangeException(nameof(value), value, "FINS RemoteNode 必须为 0（自动）或 1..254。");
            _remoteNode = value;
        }
    }

    public byte ClientNode => _clientNode;
    public byte ServerNode => _serverNode;

    protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
    {
        var stream = Volatile.Read(ref _networkStream) ?? throw new IOException("网络流未初始化");
        var handshakeRequest = _frameBuilder.BuildNodeAddressRequest(_localNode);
        LogFrame("TX", handshakeRequest);

        await stream.WriteAsync(handshakeRequest, ct);
        await stream.FlushAsync(ct);

        // 先读取固定 16 字节 FINS/TCP 头：Magic[4] + Length[4] + Command[4] + ErrorCode[4]
        // 避免 PLC 返回 16 字节错误拒绝帧（如 0x20/0x21/0x22）时死读 24 字节导致 10s 假超时
        var header = new byte[FinsFrameBuilder.TcpHeaderLength];
        if (!await ReadExactAsync(stream, header, 0, header.Length, ct))
        {
            throw new IOException("FINS/TCP 节点握手响应头部不完整");
        }

        if (!FinsFrameBuilder.HasValidMagic(header))
        {
            LogFrame("RX", header);
            throw new IOException("FINS/TCP 节点握手响应魔数无效");
        }

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        var command = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8, 4));
        var errorCode = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12, 4));

        if (errorCode != 0)
        {
            LogFrame("RX", header);
            var errorText = FinsFrameBuilder.GetTcpErrorMessage(errorCode);
            _logger.LogWarning(
                "[OmronFinsClient] FINS/TCP 节点握手被拒绝: ErrorCode=0x{ErrorCode:X8} ({ErrorText})",
                errorCode, errorText);
            throw new IOException($"FINS/TCP 握手错误码: 0x{errorCode:X8} - {errorText}");
        }

        if (command != FinsFrameBuilder.NodeAddressResponseCommand)
        {
            LogFrame("RX", header);
            throw new IOException($"FINS/TCP 节点握手响应命令无效: {command}");
        }

        if (declaredLength < 16 || declaredLength > MaxFinsTcpLength)
        {
            LogFrame("RX", header);
            throw new IOException($"FINS/TCP 节点握手响应长度异常: {declaredLength}");
        }

        var remainingLength = checked((int)(declaredLength - 8));
        var fullResponse = new byte[header.Length + remainingLength];
        Array.Copy(header, 0, fullResponse, 0, header.Length);
        if (!await ReadExactAsync(stream, fullResponse, header.Length, remainingLength, ct))
        {
            throw new IOException("FINS/TCP 节点握手响应节点号载荷不完整");
        }

        LogFrame("RX", fullResponse);
        var (success, clientNode, serverNode, error) = _frameBuilder.ParseNodeAddressResponse(fullResponse);
        if (!success)
        {
            _logger.LogWarning("[OmronFinsClient] FINS/TCP 节点握手失败: {Error}", error);
            throw new IOException(error ?? "FINS/TCP 节点握手失败");
        }

        _clientNode = _localNode != 0 ? _localNode : clientNode;
        _serverNode = _remoteNode != 0 ? _remoteNode : serverNode;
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
            return 1;

        var (byteLength, _) = GetTypeInfo<T>();
        if (typeof(T) == typeof(bool))
            return 1;

        // FINS 字区按 16 位 Word 寻址
        return (ushort)Math.Max(1, (byteLength + 1) / 2);
    }

    protected override async Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult<byte[]>.Failure(parsed.ErrorCode, parsed.Message);

        if (length == 0)
            return OperateResult<byte[]>.Failure("Read length must be greater than zero.");

        var plcAddress = parsed.Content;
        var isBit = plcAddress.DataType == PlcDataType.Bit;
        var maxAreaWord = FinsAddressParser.GetMaxAddress(plcAddress.AreaType);
        var protocolBase = FinsAddressParser.GetProtocolStartAddress(plcAddress);

        if (!ValidateFinsRange(plcAddress, protocolBase, length, isBit, maxAreaWord, out var rangeError))
            return OperateResult<byte[]>.Failure(rangeError);

        var maxChunkPoints = isBit ? MaxBitsPerFrame : MaxWordsPerFrame;
        var totalBuffer = new byte[isBit ? length : length * 2];
        var processed = 0;

        while (processed < length)
        {
            ct.ThrowIfCancellationRequested();
            var chunkLength = (ushort)Math.Min(maxChunkPoints, length - processed);
            var (chunkWordAddress, chunkBitOffset) = AdvanceAddress(protocolBase, plcAddress.BitOffset, processed, isBit);

            var request = _frameBuilder.BuildMemoryReadRequest(
                plcAddress.DeviceCode,
                chunkWordAddress,
                chunkBitOffset,
                chunkLength,
                _clientNode,
                _serverNode,
                out var sid);

            var response = await SendAndReceiveAsync(request, ReadFinsResponseFrameAsync, ct);
            var (success, isFramingError, errorCode, data, error) = _frameBuilder.ParseResponseDetailed(
                response,
                expectedSid: sid,
                expectedMrc: FinsFrameBuilder.MrcMemoryArea,
                expectedSrc: FinsFrameBuilder.SrcMemoryAreaRead);
            if (!success || data == null)
            {
                if (isFramingError)
                    throw new IOException($"FINS 响应帧失步/校验失败（强制断连）: {error}");

                return OperateResult<byte[]>.Failure(errorCode, error ?? "FINS 读取失败");
            }

            var expectedBytes = isBit ? chunkLength : chunkLength * 2;
            if (data.Length < expectedBytes)
            {
                throw new IOException(
                    $"FINS 读取响应数据不足（疑似帧失步）: 预期 {expectedBytes} 字节，实际 {data.Length} 字节");
            }

            if (isBit)
            {
                for (var i = 0; i < chunkLength; i++)
                {
                    totalBuffer[processed + i] = data[i] != 0 ? (byte)1 : (byte)0;
                }
            }
            else
            {
                Array.Copy(data, 0, totalBuffer, processed * 2, expectedBytes);
            }

            processed += chunkLength;
        }

        return OperateResult<byte[]>.Success(totalBuffer);
    }

    protected override async Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        if (value == null || value.Length == 0)
            return OperateResult.Failure("Write value cannot be empty.");

        var plcAddress = parsed.Content;
        var isBit = plcAddress.DataType == PlcDataType.Bit;
        int totalPoints;
        if (isBit)
        {
            totalPoints = value.Length;
        }
        else
        {
            if (value.Length % 2 != 0)
                return OperateResult.Failure("FINS 字写入数据长度必须是 2 的倍数");

            totalPoints = value.Length / 2;
        }

        var maxAreaWord = FinsAddressParser.GetMaxAddress(plcAddress.AreaType);
        var protocolBase = FinsAddressParser.GetProtocolStartAddress(plcAddress);
        if (!ValidateFinsRange(plcAddress, protocolBase, totalPoints, isBit, maxAreaWord, out var rangeError))
            return OperateResult.Failure(rangeError);

        var maxChunkPoints = isBit ? MaxBitsPerFrame : MaxWordsPerFrame;
        var processed = 0;

        while (processed < totalPoints)
        {
            ct.ThrowIfCancellationRequested();
            var chunkPoints = (ushort)Math.Min(maxChunkPoints, totalPoints - processed);
            var (chunkWordAddress, chunkBitOffset) = AdvanceAddress(protocolBase, plcAddress.BitOffset, processed, isBit);

            byte[] wireData;
            if (isBit)
            {
                wireData = new byte[chunkPoints];
                for (var i = 0; i < chunkPoints; i++)
                {
                    wireData[i] = value[processed + i] != 0 ? (byte)1 : (byte)0;
                }
            }
            else
            {
                var byteLen = chunkPoints * 2;
                wireData = new byte[byteLen];
                Array.Copy(value, processed * 2, wireData, 0, byteLen);
            }

            var request = _frameBuilder.BuildMemoryWriteRequest(
                plcAddress.DeviceCode,
                chunkWordAddress,
                chunkBitOffset,
                wireData,
                isBit,
                _clientNode,
                _serverNode,
                out var sid);

            var response = await SendAndReceiveAsync(request, ReadFinsResponseFrameAsync, ct);
            var (success, isFramingError, errorCode, _, error) = _frameBuilder.ParseResponseDetailed(
                response,
                expectedSid: sid,
                expectedMrc: FinsFrameBuilder.MrcMemoryArea,
                expectedSrc: FinsFrameBuilder.SrcMemoryAreaWrite);
            if (!success)
            {
                if (isFramingError)
                    throw new IOException($"FINS 写入响应帧失步/校验失败（强制断连）: {error}");

                return OperateResult.Failure(errorCode, error ?? "FINS 写入失败");
            }

            processed += chunkPoints;
        }

        return OperateResult.Success();
    }

    private static bool ValidateFinsRange(
        PlcAddress plcAddress,
        ushort protocolBase,
        int totalPoints,
        bool isBit,
        int maxAreaWord,
        out string error)
    {
        if (isBit)
        {
            var startBit = plcAddress.BitOffset;
            if (startBit is < 0 or > 15)
            {
                error = $"FINS 位偏移无效: {startBit}";
                return false;
            }

            var endWordDelta = (startBit + (long)totalPoints - 1) / 16;
            if (plcAddress.StartAddress + endWordDelta > maxAreaWord ||
                protocolBase + endWordDelta > ushort.MaxValue)
            {
                error = $"FINS 位访问范围超出 {plcAddress.AreaType} 存储区上限 ({maxAreaWord})。";
                return false;
            }
        }
        else
        {
            var endWordDelta = (long)totalPoints - 1;
            if (plcAddress.StartAddress + endWordDelta > maxAreaWord ||
                protocolBase + endWordDelta > ushort.MaxValue)
            {
                error = $"FINS 字访问范围超出 {plcAddress.AreaType} 存储区上限 ({maxAreaWord})。";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static (ushort wordAddress, byte bitOffset) AdvanceAddress(
        ushort protocolBase,
        int initialBitOffset,
        int processedPoints,
        bool isBit)
    {
        if (!isBit)
        {
            return (checked((ushort)(protocolBase + processedPoints)), 0);
        }

        var absBit = initialBitOffset + processedPoints;
        var wordDelta = absBit / 16;
        var bitOffset = (byte)(absBit % 16);
        return (checked((ushort)(protocolBase + wordDelta)), bitOffset);
    }

    private static async Task<byte[]> ReadFinsResponseFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[FinsFrameBuilder.TcpHeaderLength];
        if (!await ReadExactAsync(stream, header, 0, header.Length, ct))
            throw new IOException("读取 FINS/TCP 响应头部时连接已断开");

        if (!FinsFrameBuilder.HasValidMagic(header))
            throw new IOException("FINS/TCP 响应魔数错位（强制断连）");

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        var command = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8, 4));
        var tcpErrorCode = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12, 4));

        if (tcpErrorCode != 0)
        {
            throw new IOException(
                $"FINS/TCP 传输错误（强制断连）: 0x{tcpErrorCode:X8} - {FinsFrameBuilder.GetTcpErrorMessage(tcpErrorCode)}");
        }

        if (command != FinsFrameBuilder.FinsFrameSendCommand)
        {
            throw new IOException(
                $"FINS/TCP 响应命令错位（强制断连）: 预期 {FinsFrameBuilder.FinsFrameSendCommand}，实际 {command}");
        }

        if (declaredLength < 8 || declaredLength > MaxFinsTcpLength)
            throw new IOException($"非法 FINS/TCP 响应长度: {declaredLength}");

        var payloadLength = checked((int)(declaredLength - 8));
        var fullFrame = new byte[header.Length + payloadLength];
        Array.Copy(header, 0, fullFrame, 0, header.Length);
        if (payloadLength > 0 && !await ReadExactAsync(stream, fullFrame, header.Length, payloadLength, ct))
            throw new IOException("读取 FINS/TCP 响应载荷时连接已断开");

        return fullFrame;
    }
}
