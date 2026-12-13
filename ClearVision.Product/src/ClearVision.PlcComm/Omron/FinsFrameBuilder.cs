// FinsFrameBuilder.cs
// 欧姆龙 FINS/TCP（W421）协议帧构造与响应解析器
// 作者：蘅芜君

using System.Buffers.Binary;

namespace ClearVision.PlcComm.Omron;

/// <summary>
/// FINS/TCP 帧构造器（严格遵循 Omron W421 FINS/TCP 规范）
/// </summary>
public class FinsFrameBuilder
{
    public const int TcpHeaderLength = 16;
    public const int NodeAddressResponseLength = 24;
    public const byte MrcMemoryArea = 0x01;
    public const byte SrcMemoryAreaRead = 0x01;
    public const byte SrcMemoryAreaWrite = 0x02;

    private static readonly byte[] FinsMagic = { 0x46, 0x49, 0x4E, 0x53 }; // "FINS"

    private const uint NodeAddressRequest = 0;
    private const uint NodeAddressResponse = 1;
    private const uint FinsFrameSend = 2;

    private const byte IcfCommand = 0x80;
    private const byte IcfResponseFlag = 0x40;
    private const byte Rsv = 0x00;
    private const byte Gct = 0x02;
    private const byte Dna = 0x00;
    private const byte Sna = 0x00;
    private const byte Da2 = 0x00;
    private const byte Sa2 = 0x00;

    private int _sidCounter;

    /// <summary>
    /// 构建节点地址请求帧（FINS/TCP 握手第一步，共 20 字节）
    /// </summary>
    public byte[] BuildNodeAddressRequest(uint requestedClientNode = 0)
    {
        var frame = new byte[20];
        var offset = 0;

        Array.Copy(FinsMagic, 0, frame, offset, 4);
        offset += 4;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset), 12u); // Command(4) + ErrorCode(4) + ClientNode(4)
        offset += 4;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset), NodeAddressRequest);
        offset += 4;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset), 0u);
        offset += 4;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset), requestedClientNode);

        return frame;
    }

    /// <summary>
    /// 解析节点地址响应帧（W421 规范：offset 16..19 为 ClientNode/SA1，offset 20..23 为 ServerNode/DA1）
    /// </summary>
    public (bool success, byte clientNode, byte serverNode, string? error) ParseNodeAddressResponse(byte[] response)
    {
        if (response == null || response.Length < NodeAddressResponseLength)
            return (false, 0, 0, "响应帧太短");

        if (!response.AsSpan(0, 4).SequenceEqual(FinsMagic))
            return (false, 0, 0, "无效的FINS魔数");

        var length = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(4, 4));
        var command = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(8, 4));
        if (command != NodeAddressResponse)
            return (false, 0, 0, $"无效的响应命令: {command}");

        if (response.Length != 8 + length)
            return (false, 0, 0, $"FINS/TCP node response length mismatch: declared {length}, actual {response.Length - 8}");

        var errorCode = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(12, 4));
        if (errorCode != 0)
            return (false, 0, 0, $"握手错误码: 0x{errorCode:X8}");

        // W421 规范顺序：第 16..19 字节是客户端节点号 (SA1)，第 20..23 字节是服务器节点号 (DA1)
        var clientNode = (byte)BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(16, 4));
        var serverNode = (byte)BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(20, 4));

        return (true, clientNode, serverNode, null);
    }

    /// <summary>
    /// 构建 FINS 内存区读取请求帧（兼容入口）
    /// </summary>
    public byte[] BuildReadRequest(
        byte areaCode,
        ushort startAddress,
        byte bitAddress,
        ushort length,
        byte clientNode,
        byte serverNode) =>
        BuildMemoryReadRequest(areaCode, startAddress, bitAddress, length, clientNode, serverNode);

    /// <summary>
    /// 构建内存区读取请求
    /// </summary>
    public byte[] BuildMemoryReadRequest(
        byte areaCode,
        ushort startAddress,
        byte bitAddress,
        ushort length,
        byte clientNode,
        byte serverNode) =>
        BuildMemoryReadRequest(areaCode, startAddress, bitAddress, length, clientNode, serverNode, out _);

    /// <summary>
    /// 构建内存区读取请求并返回本次请求 SID
    /// </summary>
    public byte[] BuildMemoryReadRequest(
        byte areaCode,
        ushort startAddress,
        byte bitAddress,
        ushort length,
        byte clientNode,
        byte serverNode,
        out byte sid)
    {
        if (length == 0)
            throw new ArgumentOutOfRangeException(nameof(length), length, "FINS 读取长度必须大于 0");

        sid = GetNextSid();
        var finsFrame = new byte[18];
        WriteFinsHeader(finsFrame, clientNode, serverNode, sid);

        finsFrame[10] = MrcMemoryArea;
        finsFrame[11] = SrcMemoryAreaRead;
        finsFrame[12] = areaCode;
        BinaryPrimitives.WriteUInt16BigEndian(finsFrame.AsSpan(13, 2), startAddress);
        finsFrame[15] = bitAddress;
        BinaryPrimitives.WriteUInt16BigEndian(finsFrame.AsSpan(16, 2), length);

        return WrapFinsFrame(finsFrame);
    }

    /// <summary>
    /// 构建内存区写入请求
    /// </summary>
    public byte[] BuildMemoryWriteRequest(
        byte areaCode,
        ushort startAddress,
        byte bitAddress,
        byte[] data,
        bool isBitAccess,
        byte clientNode,
        byte serverNode) =>
        BuildMemoryWriteRequest(areaCode, startAddress, bitAddress, data, isBitAccess, clientNode, serverNode, out _);

    /// <summary>
    /// 构建内存区写入请求并返回本次请求 SID
    /// </summary>
    public byte[] BuildMemoryWriteRequest(
        byte areaCode,
        ushort startAddress,
        byte bitAddress,
        byte[] data,
        bool isBitAccess,
        byte clientNode,
        byte serverNode,
        out byte sid)
    {
        if (data == null || data.Length == 0)
            throw new ArgumentException("写入数据不能为空", nameof(data));

        ushort length;
        if (isBitAccess)
        {
            if (data.Length > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(data), "FINS 位写入点数超出最大限制");
            length = (ushort)data.Length;
        }
        else
        {
            if (data.Length % 2 != 0)
                throw new ArgumentException("FINS 字写入数据长度必须是 2 的倍数", nameof(data));
            length = checked((ushort)(data.Length / 2));
        }

        sid = GetNextSid();
        var finsFrame = new byte[18 + data.Length];
        WriteFinsHeader(finsFrame, clientNode, serverNode, sid);

        finsFrame[10] = MrcMemoryArea;
        finsFrame[11] = SrcMemoryAreaWrite;
        finsFrame[12] = areaCode;
        BinaryPrimitives.WriteUInt16BigEndian(finsFrame.AsSpan(13, 2), startAddress);
        finsFrame[15] = bitAddress;
        BinaryPrimitives.WriteUInt16BigEndian(finsFrame.AsSpan(16, 2), length);
        Array.Copy(data, 0, finsFrame, 18, data.Length);

        return WrapFinsFrame(finsFrame);
    }

    /// <summary>
    /// 解析 FINS 响应帧（不校验期望 SID/MRC/SRC 的兼容重载）
    /// </summary>
    public (bool success, byte[]? data, string? error) ParseResponse(byte[] response) =>
        ParseResponse(response, expectedSid: null, expectedMrc: null, expectedSrc: null);

    /// <summary>
    /// 解析并严格校验 FINS/TCP 响应帧（支持 SID / MRC / SRC 匹配校验，防止跨请求响应错位）
    /// </summary>
    public (bool success, byte[]? data, string? error) ParseResponse(
        byte[] response,
        byte? expectedSid,
        byte? expectedMrc,
        byte? expectedSrc)
    {
        if (response == null || response.Length < TcpHeaderLength)
            return (false, null, "响应帧太短");

        if (!response.AsSpan(0, 4).SequenceEqual(FinsMagic))
            return (false, null, "无效的FINS魔数");

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(4, 4));
        var command = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(8, 4));
        if (command != FinsFrameSend)
            return (false, null, $"无效的命令类型: {command}");

        var payloadLength = response.Length - TcpHeaderLength;
        if (declaredLength != (uint)(payloadLength + 8))
            return (false, null, $"FINS/TCP response length mismatch: declared {declaredLength}, expected {payloadLength + 8}");

        var errorCode = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(12, 4));
        if (errorCode != 0)
            return (false, null, $"FINS/TCP错误码: 0x{errorCode:X8}");

        if (payloadLength < 14)
            return (false, null, "FINS响应帧太短");

        var offset = TcpHeaderLength;
        var icf = response[offset];
        if ((icf & IcfResponseFlag) == 0)
            return (false, null, $"无效的ICF响应标志: 0x{icf:X2}");

        var sid = response[offset + 9];
        if (expectedSid.HasValue && sid != expectedSid.Value)
            return (false, null, $"FINS响应SID不匹配: 预期 0x{expectedSid.Value:X2}，实际 0x{sid:X2}");

        var mrc = response[offset + 10];
        var src = response[offset + 11];
        if (expectedMrc.HasValue && mrc != expectedMrc.Value)
            return (false, null, $"FINS响应MRC不匹配: 预期 0x{expectedMrc.Value:X2}，实际 0x{mrc:X2}");
        if (expectedSrc.HasValue && src != expectedSrc.Value)
            return (false, null, $"FINS响应SRC不匹配: 预期 0x{expectedSrc.Value:X2}，实际 0x{src:X2}");

        var endCode = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 12, 2));
        // FINS 规范 (W342/W421)：
        // - MRES bit 7 (0x8000): Network Relay Error（网络中继错误，响应体还会附带 2 字节路由错误字段）
        // - SRES bit 7 (0x0080): Fatal CPU Error（PLC 致命故障）
        // - SRES bit 6 (0x0040): Non-fatal CPU Warning（非致命警告，如电池欠压，仅此位可忽略）
        if ((endCode & 0x8000) != 0)
            return (false, null, $"FINS网络中继错误: 0x{endCode:X4}");

        var fatalCode = (ushort)(endCode & 0xFFBF);
        if (fatalCode != 0x0000)
            return (false, null, $"FINS结束码错误: 0x{endCode:X4} - {GetErrorMessage(mrc, src, fatalCode)}");

        var dataOffset = offset + 14;
        var dataLength = response.Length - dataOffset;
        var data = new byte[dataLength];
        if (dataLength > 0)
        {
            Array.Copy(response, dataOffset, data, 0, dataLength);
        }

        return (true, data, null);
    }

    private static void WriteFinsHeader(byte[] finsFrame, byte clientNode, byte serverNode, byte sid)
    {
        finsFrame[0] = IcfCommand;
        finsFrame[1] = Rsv;
        finsFrame[2] = Gct;
        finsFrame[3] = Dna;
        finsFrame[4] = serverNode; // DA1
        finsFrame[5] = Da2;
        finsFrame[6] = Sna;
        finsFrame[7] = clientNode; // SA1
        finsFrame[8] = Sa2;
        finsFrame[9] = sid;
    }

    private static byte[] WrapFinsFrame(byte[] finsFrame)
    {
        var result = new byte[TcpHeaderLength + finsFrame.Length];
        Array.Copy(FinsMagic, 0, result, 0, 4);
        // W421 规范：Length = Command(4) + ErrorCode(4) + FINS 载荷长度
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4, 4), (uint)(8 + finsFrame.Length));
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8, 4), FinsFrameSend);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12, 4), 0u);
        Array.Copy(finsFrame, 0, result, TcpHeaderLength, finsFrame.Length);
        return result;
    }

    private byte GetNextSid() => (byte)(Interlocked.Increment(ref _sidCounter) & 0xFF);

    private static string GetErrorMessage(byte mrc, byte src, ushort endCode)
    {
        return endCode switch
        {
            0x0000 => "正常完成",
            0x0001 => "服务取消",
            0x0101 => "本地节点不在网络",
            0x0102 => "令牌超时",
            0x0103 => "重复接收",
            0x0104 => "发送忙",
            0x0105 => "响应超时",
            0x0201 => "目标节点不在网络",
            0x0202 => "目标节点不存在",
            0x0203 => "目标节点忙",
            0x0301 => "通信控制器错误",
            0x0401 => "地址范围超出",
            0x1001 => "命令格式错误",
            0x1002 => "不支持命令",
            0x1101 => "区域类型错误",
            0x1103 => "地址范围超出",
            0x2201 => "属性错误",
            0x2202 => "条件错误",
            _ => $"未知错误: MRC=0x{mrc:X2}, SRC=0x{src:X2}, EndCode=0x{endCode:X4}"
        };
    }
}
