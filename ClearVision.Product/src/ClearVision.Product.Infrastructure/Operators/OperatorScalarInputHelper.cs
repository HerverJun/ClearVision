// OperatorScalarInputHelper.cs
// 纯托管算子共享的 JSON 标量安全解包与声明输入端口原位归一化辅助工具
// 作者：蘅芜君

using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class OperatorScalarInputHelper
{
    /// <summary>
    /// 仅对声明的输入端口执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未声明扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        ReadOnlySpan<string> declaredPorts,
        out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        List<(string OldKey, string CanonicalKey, object Value)>? renames = null;

        foreach (var canonical in declaredPorts)
        {
            string? matchedKey = null;
            object? matchedValue = null;

            foreach (var kvp in inputs)
            {
                if (!string.Equals(kvp.Key, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"输入字典中存在大小写重复冲突的端口键 '{canonical}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                    return false;
                }

                matchedKey = kvp.Key;
                matchedValue = kvp.Value;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonical, StringComparison.Ordinal))
            {
                renames ??= new List<(string, string, object)>();
                renames.Add((matchedKey, canonical, matchedValue!));
            }
        }

        if (renames is not null)
        {
            foreach (var (oldKey, canonicalKey, value) in renames)
            {
                inputs.Remove(oldKey);
                inputs[canonicalKey] = value;
            }
        }

        return true;
    }

    /// <summary>
    /// 零异常安全解包 <see cref="JsonValue"/> 与 <see cref="JsonElement"/> 标量；
    /// 超 <see cref="long.MaxValue"/> 的无符号 JSON 整数优先解包为 <see cref="ulong"/> 以保留精度，
    /// 复合节点（Object/Array）或自定义对象原样返回。
    /// </summary>
    public static object? UnwrapJsonScalar(object? raw)
    {
        if (raw is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<JsonElement>(out var wrappedElement))
            {
                raw = wrappedElement;
            }
            else if (jsonValue.TryGetValue<bool>(out var jb))
            {
                return jb;
            }
            else if (jsonValue.TryGetValue<double>(out var jd))
            {
                return jd;
            }
            else if (jsonValue.TryGetValue<float>(out var jf))
            {
                return jf;
            }
            else if (jsonValue.TryGetValue<decimal>(out var jm))
            {
                return jm;
            }
            else if (jsonValue.TryGetValue<int>(out var ji))
            {
                return ji;
            }
            else if (jsonValue.TryGetValue<long>(out var jl))
            {
                return jl;
            }
            else if (jsonValue.TryGetValue<uint>(out var jui))
            {
                return jui;
            }
            else if (jsonValue.TryGetValue<ulong>(out var jul))
            {
                return jul;
            }
            else if (jsonValue.TryGetValue<short>(out var jsh))
            {
                return jsh;
            }
            else if (jsonValue.TryGetValue<ushort>(out var jush))
            {
                return jush;
            }
            else if (jsonValue.TryGetValue<byte>(out var jby))
            {
                return jby;
            }
            else if (jsonValue.TryGetValue<sbyte>(out var jsb))
            {
                return jsb;
            }
            else if (jsonValue.TryGetValue<string>(out var js))
            {
                return js;
            }
            else
            {
                return raw;
            }
        }

        if (raw is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Number when je.TryGetInt64(out var l) => l is >= int.MinValue and <= int.MaxValue ? (int)l : l,
                JsonValueKind.Number when je.TryGetUInt64(out var ul) => ul,
                JsonValueKind.Number when je.TryGetDouble(out var d) => d,
                JsonValueKind.Number => je.GetRawText(),
                _ => raw
            };
        }

        return raw;
    }
}
