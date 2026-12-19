// IByteTransform.cs
// 三菱MC帧类型
// 作者：蘅芜君

using System.Text;
using ClearVision.PlcComm.Core;

namespace ClearVision.PlcComm.Interfaces;

/// <summary>
/// 字节序转换接口
/// </summary>
public interface IByteTransform
{
    // 基础类型转换 (byte[] → 值类型)
    short ToInt16(byte[] buffer, int index);
    ushort ToUInt16(byte[] buffer, int index);
    int ToInt32(byte[] buffer, int index);
    uint ToUInt32(byte[] buffer, int index);
    long ToInt64(byte[] buffer, int index);
    ulong ToUInt64(byte[] buffer, int index);
    float ToFloat(byte[] buffer, int index);
    double ToDouble(byte[] buffer, int index);
    bool ToBool(byte[] buffer, int index);
    string ToString(byte[] buffer, int index, int length, Encoding encoding);

    // 反向: 值类型 → byte[]
    byte[] GetBytes(short value);
    byte[] GetBytes(ushort value);
    byte[] GetBytes(int value);
    byte[] GetBytes(uint value);
    byte[] GetBytes(long value);
    byte[] GetBytes(ulong value);
    byte[] GetBytes(float value);
    byte[] GetBytes(double value);
    byte[] GetBytes(bool value);
    byte[] GetBytes(string value, int length, Encoding encoding);
}

/// <summary>
/// 地址解析器接口
/// </summary>
public interface IAddressParser
{
    /// <summary>
    /// 解析地址字符串为统一结构
    /// </summary>
    OperateResult<PlcAddress> Parse(string address);

    /// <summary>
    /// 尝试解析（不抛异常）
    /// </summary>
    bool TryParse(string address, out PlcAddress result);

    /// <summary>
    /// 将统一结构转回字符串
    /// </summary>
    string ToAddressString(PlcAddress address);

    /// <summary>
    /// 验证地址格式是否有效
    /// </summary>
    bool IsValidAddress(string address);
}

/// <summary>
/// 西门子CPU类型
/// </summary>
public enum SiemensCpuType
{
    S7200 = 0,
    S7200Smart,
    S7300,
    S7400,
    S71200,
    S71500
}
