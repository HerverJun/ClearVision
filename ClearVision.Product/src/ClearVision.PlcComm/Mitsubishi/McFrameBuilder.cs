// McFrameBuilder.cs
// 三菱 MC 协议 3E Binary 帧构造与响应解析器
// 作者：蘅芜君

using System.Buffers.Binary;

namespace ClearVision.PlcComm.Mitsubishi;

/// <summary>
/// 三菱 MC 协议 3E Binary 帧构造器
/// 严格遵循 MELSEC Q/L/iQ-R 3E Binary 规范：
/// 请求头固定 9 字节（Subheader[2] + Network[1] + PC[1] + ModuleIO[2] + Station[1] + DataLength[2]）
/// 批量读/写请求数据部分 = 12 字节命令头 + 写入载荷。
/// </summary>
public class McFrameBuilder
{
    public const int HeaderLength = 9;
    private const int MinResponseLength = 11;

    public const ushort RequestSubHeader = 0x0050;
    public const ushort ResponseSubHeader = 0x00D0;

    private const byte DefaultNetworkNumber = 0x00;
    private const byte DefaultPcNumber = 0xFF;
    private const ushort DefaultModuleIo = 0x03FF;
    private const byte DefaultStationNumber = 0x00;
    private const ushort DefaultMonitorTimer = 0x0010;

    private const ushort BatchReadCommand = 0x0401;
    private const ushort BatchWriteCommand = 0x1401;

    private const ushort WordAccess = 0x0000;
    private const ushort BitAccess = 0x0001;

    public byte NetworkNumber { get; set; } = DefaultNetworkNumber;
    public byte PcNumber { get; set; } = DefaultPcNumber;
    public ushort ModuleIo { get; set; } = DefaultModuleIo;
    public byte StationNumber { get; set; } = DefaultStationNumber;
    public ushort MonitorTimer { get; set; } = DefaultMonitorTimer;

    /// <summary>
    /// 构建批量读取请求帧（总长精确 21 字节）
    /// </summary>
    public byte[] BuildReadRequest(byte deviceCode, int startAddress, ushort length, bool isBitAccess)
    {
        if (startAddress < 0 || startAddress > 0xFFFFFF)
            throw new ArgumentOutOfRangeException(nameof(startAddress), startAddress, "MC 起始地址必须在 0..0xFFFFFF 之间");
        if (length == 0)
            throw new ArgumentOutOfRangeException(nameof(length), length, "MC 读取点数必须大于 0");

        const ushort dataLength = 12;
        var frame = new byte[HeaderLength + dataLength];
        var offset = WriteRequestHeader(frame, dataLength);
        WriteBatchCommandBody(frame, offset, BatchReadCommand, isBitAccess ? BitAccess : WordAccess, deviceCode, startAddress, length);
        return frame;
    }

    /// <summary>
    /// 构建批量写入请求帧。
    /// - 位访问：入参 <paramref name="data"/> 为每点 1 字节（0/非0），按 MC 3E Binary 规范每字节打包 2 点（高4位先、低4位后）。
    /// - 字访问：入参 <paramref name="data"/> 字节长度必须为偶数且等于 <paramref name="length"/> * 2。
    /// </summary>
    public byte[] BuildWriteRequest(byte deviceCode, int startAddress, ushort length, byte[] data, bool isBitAccess)
    {
        if (startAddress < 0 || startAddress > 0xFFFFFF)
            throw new ArgumentOutOfRangeException(nameof(startAddress), startAddress, "MC 起始地址必须在 0..0xFFFFFF 之间");
        if (data == null || data.Length == 0)
            throw new ArgumentException("写入数据不能为空", nameof(data));
        if (length == 0)
            throw new ArgumentOutOfRangeException(nameof(length), length, "MC 写入点数必须大于 0");

        byte[] wirePayload;
        if (isBitAccess)
        {
            if (data.Length < length)
                throw new ArgumentException($"MC 位写入数据长度({data.Length})小于请求点数({length})", nameof(data));

            wirePayload = PackBitWritePayload(data, length);
        }
        else
        {
            if (data.Length % 2 != 0)
                throw new ArgumentException("MC 字写入数据长度必须是 2 的倍数", nameof(data));
            if (data.Length != length * 2)
                throw new ArgumentException($"MC 字写入数据长度({data.Length})与字数({length})不匹配", nameof(data));

            wirePayload = data;
        }

        var dataLengthInt = 12 + wirePayload.Length;
        if (dataLengthInt > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(data), "MC 写入请求超出 3E 帧最大长度限制");

        var frame = new byte[HeaderLength + dataLengthInt];
        var offset = WriteRequestHeader(frame, (ushort)dataLengthInt);
        offset = WriteBatchCommandBody(frame, offset, BatchWriteCommand, isBitAccess ? BitAccess : WordAccess, deviceCode, startAddress, length);
        Array.Copy(wirePayload, 0, frame, offset, wirePayload.Length);

        return frame;
    }

    /// <summary>
    /// 将 MC 3E Binary 位读取响应的 nibble 压缩载荷解包为每点 1 字节（0x01 / 0x00）
    /// </summary>
    public static byte[] UnpackBitReadPayload(byte[] packed, ushort bitCount)
    {
        if (bitCount == 0)
            return Array.Empty<byte>();

        var expectedBytes = (bitCount + 1) / 2;
        if (packed == null || packed.Length < expectedBytes)
            throw new IOException($"MC 位读取响应字节不足: 预期至少 {expectedBytes} 字节，实际 {packed?.Length ?? 0} 字节");

        var result = new byte[bitCount];
        for (var i = 0; i < bitCount; i++)
        {
            var b = packed[i / 2];
            var isSet = (i % 2 == 0) ? ((b & 0x10) != 0) : ((b & 0x01) != 0);
            result[i] = isSet ? (byte)1 : (byte)0;
        }

        return result;
    }

    /// <summary>
    /// 将每点 1 字节的位数据打包为 MC 3E Binary nibble 格式
    /// </summary>
    public static byte[] PackBitWritePayload(byte[] bits, ushort bitCount)
    {
        var packedLength = (bitCount + 1) / 2;
        var packed = new byte[packedLength];
        for (var i = 0; i < bitCount; i++)
        {
            if (bits[i] == 0)
                continue;

            if (i % 2 == 0)
                packed[i / 2] |= 0x10;
            else
                packed[i / 2] |= 0x01;
        }

        return packed;
    }

    /// <summary>
    /// 解析读取响应帧
    /// </summary>
    public (bool success, byte[]? data, string? error) ParseReadResponse(byte[] response)
    {
        var (ok, _, payloadOffset, _, error) = ValidateResponseHeaderDetailed(response);
        if (!ok)
            return (false, null, error);

        var data = new byte[response.Length - payloadOffset];
        Array.Copy(response, payloadOffset, data, 0, data.Length);
        return (true, data, null);
    }

    /// <summary>
    /// 解析读取响应帧并区分帧失步错误与 PLC 结束码错误
    /// </summary>
    internal (bool success, bool isFramingError, int errorCode, byte[]? data, string? error) ParseReadResponseDetailed(byte[] response)
    {
        var (ok, isFramingError, payloadOffset, endCode, error) = ValidateResponseHeaderDetailed(response);
        if (!ok)
            return (false, isFramingError, endCode, null, error);

        var data = new byte[response.Length - payloadOffset];
        Array.Copy(response, payloadOffset, data, 0, data.Length);
        return (true, false, 0, data, null);
    }

    /// <summary>
    /// 解析写入响应帧
    /// </summary>
    public (bool success, string? error) ParseWriteResponse(byte[] response)
    {
        var (ok, _, _, _, error) = ValidateResponseHeaderDetailed(response);
        return (ok, error);
    }

    /// <summary>
    /// 解析写入响应帧并区分帧失步错误与 PLC 结束码错误
    /// </summary>
    internal (bool success, bool isFramingError, int errorCode, string? error) ParseWriteResponseDetailed(byte[] response)
    {
        var (ok, isFramingError, _, endCode, error) = ValidateResponseHeaderDetailed(response);
        return (ok, isFramingError, endCode, error);
    }

    private int WriteRequestHeader(byte[] frame, ushort dataLength)
    {
        var offset = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), RequestSubHeader);
        offset += 2;
        frame[offset++] = NetworkNumber;
        frame[offset++] = PcNumber;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), ModuleIo);
        offset += 2;
        frame[offset++] = StationNumber;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), dataLength);
        offset += 2;
        return offset;
    }

    private int WriteBatchCommandBody(
        byte[] frame,
        int offset,
        ushort command,
        ushort subCommand,
        byte deviceCode,
        int startAddress,
        ushort length)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), MonitorTimer);
        offset += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), command);
        offset += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), subCommand);
        offset += 2;
        frame[offset++] = (byte)(startAddress & 0xFF);
        frame[offset++] = (byte)((startAddress >> 8) & 0xFF);
        frame[offset++] = (byte)((startAddress >> 16) & 0xFF);
        frame[offset++] = deviceCode;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), length);
        offset += 2;
        return offset;
    }

    private static (bool ok, bool isFramingError, int payloadOffset, int endCode, string? error) ValidateResponseHeaderDetailed(byte[]? response)
    {
        if (response == null || response.Length < MinResponseLength)
            return (false, true, 0, -1, "响应帧太短");

        var subHeader = BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(0, 2));
        if (subHeader != ResponseSubHeader)
            return (false, true, 0, -1, $"无效的响应副头部: 0x{subHeader:X4}");

        var dataLength = BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(7, 2));
        if (dataLength < 2)
            return (false, true, 0, -1, $"Invalid MC data length: {dataLength}");

        if (response.Length != HeaderLength + dataLength)
            return (false, true, 0, -1, $"MC response length mismatch: declared {dataLength}, actual {response.Length - HeaderLength}");

        var endCode = BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(9, 2));
        if (endCode != 0x0000)
            return (false, false, 0, endCode, $"PLC返回错误码: 0x{endCode:X4} - {GetErrorMessage(endCode)}");

        return (true, false, MinResponseLength, 0, null);
    }

    /// <summary>
    /// 按 MELSEC Q/L/iQ-R SLMP 3E 规范映射结束码说明
    /// </summary>
    public static string GetErrorMessage(ushort endCode)
    {
        return endCode switch
        {
            0x0000 => "正常完成",
            0x0055 => "CPU 禁止 RUN 中写入",
            0xC050 => "ASCII 编码数据无法转换为二进制",
            0xC051 => "单次读写点数超出允许上限",
            0xC052 => "软元件起始地址超出范围",
            0xC053 => "随机读写点数超出范围",
            0xC054 => "监视登录点数超出范围",
            0xC056 => "读写请求超出软元件最大地址范围",
            0xC058 => "ASCII/二进制转换后的请求数据长度与字符区长度不匹配",
            0xC059 => "命令或子命令指定错误（不支持或参数无效）",
            0xC05B => "CPU 模块无法对该软元件执行读写",
            0xC05C => "请求内容错误（软元件访问单位或参数非法）",
            0xC05F => "无法对目标站执行该请求",
            0xC060 => "请求内容错误（写入位软元件数据值非法）",
            0xC061 => "请求数据长度与帧头声明的 DataLength 不匹配",
            0xC06F => "通信数据代码（ASCII/Binary）不匹配",
            0xC070 => "无法对目标站执行软元件内存扩展指定",
            0xC0B5 => "CPU 模块无法处理指定数据",
            0xC200 => "远程口令错误",
            0xC201 => "通信端口处于锁定状态",
            0xCEE0 => "其他站正在访问，当前无法处理",
            0xCEE1 => "数据长度超出允许上限",
            0xCEE2 => "数据长度超出允许上限",
            0xCF10 => "无法找到目标站",
            0xCF20 => "无法与目标站通信",
            0xCF30 => "监视定时器超时（CPU 响应超时）",
            _ => $"未知错误: 0x{endCode:X4}"
        };
    }
}
