// OperatorEnumOptionHelper.cs
// 枚举参数选项标签剥离工具（兼容 [OperatorParam] Options 的 "Value|Label" 持久化值）
// 作者：蘅芜君

namespace ClearVision.Product.Infrastructure.Operators;

internal static class OperatorEnumOptionHelper
{
    /// <summary>
    /// 剥离 [OperatorParam] Options 的 "|显示标签" 后缀，
    /// 保留首尾空白以维持对含多余空白枚举值的严格拒绝契约。
    /// </summary>
    public static string StripLabel(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var separatorIndex = value.IndexOf('|', StringComparison.Ordinal);
        return separatorIndex >= 0 ? value[..separatorIndex] : value;
    }
}
