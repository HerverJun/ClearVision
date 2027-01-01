using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.Calibration;

/// <summary>
/// 多格式三维位姿输入（Matrix4x4、4x4/16元素数组、6D 数组、字典与 JSON）解析与校验工具。
/// </summary>
public static class Pose3DInputParser
{
    public static bool TryParsePose(
        object? raw,
        PoseAngleFormat fallback6DFormat,
        bool allow6D,
        bool requireMatrix4x4,
        out Matrix4x4 pose,
        out string error)
    {
        pose = Matrix4x4.Identity;
        error = string.Empty;

        if (raw is null)
        {
            error = "位姿输入不能为空。";
            return false;
        }

        if (raw is Matrix4x4 matrix)
        {
            if (!Pose3DRotationMath.TryValidateRigidMatrix4x4(matrix, "Pose", out error))
            {
                return false;
            }

            pose = matrix;
            return true;
        }

        if (raw is string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "位姿 JSON 字符串不能为空。";
                return false;
            }

            try
            {
                using var doc = JsonDocument.Parse(text);
                return TryParsePose(doc.RootElement, fallback6DFormat, allow6D, requireMatrix4x4, out pose, out error);
            }
            catch (Exception ex)
            {
                error = $"解析位姿 JSON 失败: {ex.Message}";
                return false;
            }
        }

        if (raw is JsonElement je)
        {
            return TryParsePoseJsonElement(je, fallback6DFormat, allow6D, requireMatrix4x4, out pose, out error);
        }

        if (raw is IDictionary dict)
        {
            if (!allow6D || requireMatrix4x4)
            {
                error = "当前模式要求 4x4 齐次矩阵输入，不支持 6D 位姿字典。";
                return false;
            }

            return TryParsePoseDictionary(dict, fallback6DFormat, out pose, out error);
        }

        if (TryExtractNumericSequence(raw, out var seq))
        {
            if (seq.Count == 16)
            {
                if (!Pose3DSerialization.TryParsePose(seq, out pose, out error))
                {
                    return false;
                }

                return Pose3DRotationMath.TryValidateRigidMatrix4x4(pose, "Pose", out error);
            }

            if (seq.Count == 6 && allow6D && !requireMatrix4x4)
            {
                var format = fallback6DFormat == PoseAngleFormat.Matrix4x4 ? PoseAngleFormat.ZYX_Deg : fallback6DFormat;
                pose = Pose3DRotationMath.FromPose6D(format, seq[0], seq[1], seq[2], seq[3], seq[4], seq[5]);
                return true;
            }
        }

        if (Pose3DSerialization.TryParsePose(raw, out pose, out var matrixError))
        {
            return Pose3DRotationMath.TryValidateRigidMatrix4x4(pose, "Pose", out error);
        }

        error = string.IsNullOrWhiteSpace(matrixError)
            ? $"无法解析位姿输入（类型: {raw.GetType().Name}）。"
            : matrixError;
        return false;
    }

    public static bool TryConvertFiniteDouble(object? raw, out double value)
    {
        value = 0.0;
        switch (raw)
        {
            case null or bool:
                return false;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(value);
            case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sd):
                value = sd;
                return double.IsFinite(value);
            case IConvertible conv:
                try
                {
                    value = conv.ToDouble(CultureInfo.InvariantCulture);
                    return double.IsFinite(value);
                }
                catch
                {
                    return false;
                }
            default:
                return false;
        }
    }

    private static bool TryParsePoseJsonElement(
        JsonElement je,
        PoseAngleFormat fallback6DFormat,
        bool allow6D,
        bool requireMatrix4x4,
        out Matrix4x4 pose,
        out string error)
    {
        pose = Matrix4x4.Identity;
        error = string.Empty;

        if (je.ValueKind == JsonValueKind.Array && je.GetArrayLength() == 6)
        {
            if (!allow6D || requireMatrix4x4)
            {
                error = "当前格式设为 Matrix4x4，但输入为 6 元素位姿数组。";
                return false;
            }

            var vals = new double[6];
            var i = 0;
            foreach (var item in je.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var d) || !double.IsFinite(d))
                {
                    error = "6 元素位姿数组必须全部为有限数值。";
                    return false;
                }

                vals[i++] = d;
            }

            var format = fallback6DFormat == PoseAngleFormat.Matrix4x4 ? PoseAngleFormat.ZYX_Deg : fallback6DFormat;
            pose = Pose3DRotationMath.FromPose6D(format, vals[0], vals[1], vals[2], vals[3], vals[4], vals[5]);
            return true;
        }

        if (je.ValueKind == JsonValueKind.Object &&
            !je.TryGetProperty("matrix", out _) &&
            !(je.TryGetProperty("rotation", out _) && je.TryGetProperty("translation", out _)))
        {
            if (!allow6D || requireMatrix4x4)
            {
                error = "当前格式设为 Matrix4x4，请提供 4x4 矩阵而非 X/Y/Z/Rx/Ry/Rz 对象。";
                return false;
            }

            var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in je.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var d))
                {
                    map[prop.Name] = d;
                }
            }

            return TryParsePoseDictionary(map, fallback6DFormat, out pose, out error);
        }

        if (!Pose3DSerialization.TryParsePose(je, out pose, out error))
        {
            return false;
        }

        return Pose3DRotationMath.TryValidateRigidMatrix4x4(pose, "Pose", out error);
    }

    private static bool TryParsePoseDictionary(IDictionary dict, PoseAngleFormat format, out Matrix4x4 pose, out string error)
    {
        pose = Matrix4x4.Identity;
        error = string.Empty;

        var lookup = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dict)
        {
            if (entry.Key is string key)
            {
                lookup[key] = entry.Value;
            }
        }

        if (!TryReadAxis(lookup, "X", required: true, out var x, out error) ||
            !TryReadAxis(lookup, "Y", required: true, out var y, out error) ||
            !TryReadAxis(lookup, "Z", required: true, out var z, out error) ||
            !TryReadAxis(lookup, "Rx", required: false, out var rx, out error) ||
            !TryReadAxis(lookup, "Ry", required: false, out var ry, out error) ||
            !TryReadAxis(lookup, "Rz", required: false, out var rz, out error))
        {
            return false;
        }

        var effectiveFormat = format == PoseAngleFormat.Matrix4x4 ? PoseAngleFormat.ZYX_Deg : format;
        pose = Pose3DRotationMath.FromPose6D(effectiveFormat, x, y, z, rx, ry, rz);
        return true;
    }

    private static bool TryReadAxis(Dictionary<string, object?> map, string name, bool required, out double val, out string error)
    {
        val = 0.0;
        error = string.Empty;
        if (!map.TryGetValue(name, out var raw) || raw is null)
        {
            if (required)
            {
                error = $"6D 位姿缺少必填字段 '{name}'。";
                return false;
            }

            return true;
        }

        if (!TryConvertFiniteDouble(raw, out val))
        {
            error = $"6D 位姿字段 '{name}' 必须为有限数值。";
            return false;
        }

        return true;
    }

    private static bool TryExtractNumericSequence(object raw, out List<double> values)
    {
        values = [];
        if (raw is IEnumerable<double> dSeq)
        {
            foreach (var d in dSeq)
            {
                if (!double.IsFinite(d)) return false;
                values.Add(d);
            }

            return values.Count > 0;
        }

        if (raw is IEnumerable<float> fSeq)
        {
            foreach (var f in fSeq)
            {
                if (!float.IsFinite(f)) return false;
                values.Add(f);
            }

            return values.Count > 0;
        }

        if (raw is IEnumerable seq and not string)
        {
            foreach (var item in seq)
            {
                if (!TryConvertFiniteDouble(item, out var d))
                {
                    values.Clear();
                    return false;
                }

                values.Add(d);
            }

            return values.Count > 0;
        }

        return false;
    }
}
