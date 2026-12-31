using System.Buffers.Binary;
using System.IO;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using Microsoft.Extensions.Logging;

namespace ClearVision.PlcComm.Mitsubishi;

/// <summary>
/// 三菱 MC 协议 3E Binary 原生 TCP 客户端（零商业依赖，支持自动分片与帧错位强制断连）
/// </summary>
public class MitsubishiMcClient : PlcBaseClient
{
    public const int MaxWordsPerFrame = 960;
    public const int MaxBitsPerFrame = 7168;
    private const int MaxMcAddress = 0xFFFFFF;

    private readonly McAddressParser _addressParser = new();
    private readonly McFrameBuilder _frameBuilder = new();

    public MitsubishiMcClient(string ipAddress, ILogger? logger = null)
        : this(ipAddress, logger, McAddressMode.Default)
    {
    }

    public MitsubishiMcClient(string ipAddress, ILogger? logger, McAddressMode addressMode)
        : base(logger)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            throw new ArgumentException("IP 地址不能为空", nameof(ipAddress));

        IpAddress = ipAddress.Trim();
        Port = DefaultPort;
        AddressMode = addressMode;
        ByteTransform = LittleEndianTransform.Instance;
    }

    public override int DefaultPort => 5002;

    public McAddressMode AddressMode { get; set; }

    protected override bool RequiresWordAlignedStringWrite(string address) =>
        _addressParser.Parse(address, AddressMode) is { IsSuccess: true, Content.DataType: not PlcDataType.Bit };

    protected override OperateResult ValidateStringAccess(string address, bool isWrite)
    {
        var parsed = _addressParser.Parse(address, AddressMode);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        if (parsed.Content.DataType == PlcDataType.Bit)
        {
            return OperateResult.Failure(
                $"MC 位软元件 '{address}' 不支持字符串{(isWrite ? "写入" : "读取")}，请使用字软元件（如 D/W/R）。");
        }

        return OperateResult.Success();
    }

    protected override OperateResult ValidateTypedAccess<T>(string address, bool isWrite)
    {
        var parsed = _addressParser.Parse(address, AddressMode);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult.Failure(parsed.ErrorCode, parsed.Message);

        var isBitAddress = parsed.Content.DataType == PlcDataType.Bit;
        if (isBitAddress)
        {
            if (typeof(T) != typeof(bool))
            {
                return OperateResult.Failure(
                    $"MC 位软元件 '{address}' 仅支持 bool 类型访问，拒绝 {typeof(T).Name} 以防破坏相邻位。");
            }

            return OperateResult.Success();
        }

        if (isWrite && (typeof(T) == typeof(bool) || typeof(T) == typeof(byte)))
        {
            return OperateResult.Failure(
                $"MC 字软元件 '{address}' 不支持直接写入单字节类型 {typeof(T).Name}（最小写入单位为 16 位字），请改用 ushort/short 或位软元件。");
        }

        return OperateResult.Success();
    }

    protected override Task<bool> ConnectCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // MC 3E/TCP 建链后无需额外应用层握手
        return Task.FromResult(true);
    }

    protected override Task DisconnectCoreAsync() => Task.CompletedTask;

    protected override ushort GetReadLengthForType<T>(string address)
    {
        var parsed = _addressParser.Parse(address, AddressMode);
        if (parsed.IsSuccess && parsed.Content?.DataType == PlcDataType.Bit)
            return 1;

        var (byteLength, _) = GetTypeInfo<T>();
        if (typeof(T) == typeof(bool))
            return 1;

        // MC 字元件按 16 位 Word 寻址
        return (ushort)Math.Max(1, (byteLength + 1) / 2);
    }

    protected override async Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address, AddressMode);
        if (!parsed.IsSuccess || parsed.Content == null)
            return OperateResult<byte[]>.Failure(parsed.ErrorCode, parsed.Message);

        if (length == 0)
            return OperateResult<byte[]>.Failure("Read length must be greater than zero.");

        var plcAddress = parsed.Content;
        var isBit = plcAddress.DataType == PlcDataType.Bit;
        if ((long)plcAddress.StartAddress + length - 1 > MaxMcAddress)
        {
            return OperateResult<byte[]>.Failure(
                $"MC 读取范围超出最大地址 0x{MaxMcAddress:X}（起始 {plcAddress.StartAddress}，点数 {length}）。");
        }

        var maxChunkPoints = isBit ? MaxBitsPerFrame : MaxWordsPerFrame;
        var totalBuffer = new byte[isBit ? length : length * 2];
        var processedPoints = 0;

        while (processedPoints < length)
        {
            ct.ThrowIfCancellationRequested();
            var chunkPoints = (ushort)Math.Min(maxChunkPoints, length - processedPoints);
            var chunkStartAddress = plcAddress.StartAddress + processedPoints;

            var request = _frameBuilder.BuildReadRequest(
                plcAddress.DeviceCode,
                chunkStartAddress,
                chunkPoints,
                isBit);

            var response = await SendAndReceiveAsync(request, ReadMcResponseFrameAsync, ct);
            var (success, isFramingError, errorCode, rawData, error) = _frameBuilder.ParseReadResponseDetailed(response);
            if (!success || rawData == null)
            {
                if (isFramingError)
                    throw new IOException($"MC 响应帧失步/格式异常: {error}");

                return OperateResult<byte[]>.Failure(errorCode, error ?? "MC 读取失败");
            }

            if (isBit)
            {
                var unpacked = McFrameBuilder.UnpackBitReadPayload(rawData, chunkPoints);
                Array.Copy(unpacked, 0, totalBuffer, processedPoints, chunkPoints);
            }
            else
            {
                var expectedBytes = chunkPoints * 2;
                if (rawData.Length < expectedBytes)
                {
                    throw new IOException(
                        $"MC 字读取响应数据不足（疑似帧失步）: 预期 {expectedBytes} 字节，实际 {rawData.Length} 字节");
                }

                Array.Copy(rawData, 0, totalBuffer, processedPoints * 2, expectedBytes);
            }

            processedPoints += chunkPoints;
        }

        return OperateResult<byte[]>.Success(totalBuffer);
    }

    protected override async Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct)
    {
        var parsed = _addressParser.Parse(address, AddressMode);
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
                return OperateResult.Failure("MC 字写入数据长度必须是 2 的倍数");

            totalPoints = value.Length / 2;
        }

        if ((long)plcAddress.StartAddress + totalPoints - 1 > MaxMcAddress)
        {
            return OperateResult.Failure(
                $"MC 写入范围超出最大地址 0x{MaxMcAddress:X}（起始 {plcAddress.StartAddress}，点数 {totalPoints}）。");
        }

        var maxChunkPoints = isBit ? MaxBitsPerFrame : MaxWordsPerFrame;
        var processedPoints = 0;

        while (processedPoints < totalPoints)
        {
            ct.ThrowIfCancellationRequested();
            var chunkPoints = (ushort)Math.Min(maxChunkPoints, totalPoints - processedPoints);
            var chunkStartAddress = plcAddress.StartAddress + processedPoints;

            byte[] chunkData;
            if (isBit)
            {
                chunkData = new byte[chunkPoints];
                Array.Copy(value, processedPoints, chunkData, 0, chunkPoints);
            }
            else
            {
                var chunkByteLength = chunkPoints * 2;
                chunkData = new byte[chunkByteLength];
                Array.Copy(value, processedPoints * 2, chunkData, 0, chunkByteLength);
            }

            var request = _frameBuilder.BuildWriteRequest(
                plcAddress.DeviceCode,
                chunkStartAddress,
                chunkPoints,
                chunkData,
                isBit);

            var response = await SendAndReceiveAsync(request, ReadMcResponseFrameAsync, ct);
            var (success, isFramingError, errorCode, error) = _frameBuilder.ParseWriteResponseDetailed(response);
            if (!success)
            {
                if (isFramingError)
                    throw new IOException($"MC 写入响应帧失步/格式异常: {error}");

                return OperateResult.Failure(errorCode, error ?? "MC 写入失败");
            }

            processedPoints += chunkPoints;
        }

        return OperateResult.Success();
    }

    private static async Task<byte[]> ReadMcResponseFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[McFrameBuilder.HeaderLength];
        if (!await ReadExactAsync(stream, header, 0, header.Length, ct))
            throw new IOException("读取 MC 响应头部时连接已断开");

        var subHeader = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0, 2));
        if (subHeader != McFrameBuilder.ResponseSubHeader)
        {
            throw new IOException(
                $"MC 响应副头部错位（强制断连）: 预期 0x{McFrameBuilder.ResponseSubHeader:X4}，实际 0x{subHeader:X4}");
        }

        var dataLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(7, 2));
        if (dataLength < 2)
            throw new IOException($"非法 MC 响应数据长度: {dataLength}");

        var fullFrame = new byte[header.Length + dataLength];
        Array.Copy(header, 0, fullFrame, 0, header.Length);
        if (!await ReadExactAsync(stream, fullFrame, header.Length, dataLength, ct))
            throw new IOException("读取 MC 响应载荷时连接已断开");

        return fullFrame;
    }
}
