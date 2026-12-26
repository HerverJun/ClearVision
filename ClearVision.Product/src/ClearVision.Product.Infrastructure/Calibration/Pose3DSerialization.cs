using System.Numerics;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.Calibration;

public static class Pose3DSerialization
{
    public static bool TryParsePoseList(object? raw, out List<Matrix4x4> poses, out string error)
    {
        poses = [];
        error = string.Empty;

        if (raw == null)
        {
            error = "Pose list input is required.";
            return false;
        }

        if (raw is IEnumerable<Matrix4x4> typedMatrices)
        {
            poses = typedMatrices.ToList();
            if (poses.Count == 0)
            {
                error = "Pose list is empty.";
                return false;
            }

            return true;
        }

        if (raw is JsonElement jsonElement)
        {
            return TryParsePoseList(jsonElement, out poses, out error);
        }

        if (raw is string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                return TryParsePoseList(document.RootElement, out poses, out error);
            }
            catch (Exception ex)
            {
                error = $"Failed to parse pose list JSON: {ex.Message}";
                return false;
            }
        }

        if (raw is IEnumerable<object> values)
        {
            var index = 0;
            foreach (var value in values)
            {
                if (!TryParsePose(value, out var pose, out error))
                {
                    error = $"Failed to parse pose at index {index}: {error}";
                    return false;
                }

                poses.Add(pose);
                index++;
            }

            if (poses.Count == 0)
            {
                error = "Pose list is empty.";
                return false;
            }

            return true;
        }

        error = $"Unsupported pose list input type: {raw.GetType().Name}";
        return false;
    }

    public static bool TryParsePose(object? raw, out Matrix4x4 pose, out string error)
    {
        pose = Matrix4x4.Identity;
        error = string.Empty;

        if (raw == null)
        {
            error = "Pose input is null.";
            return false;
        }

        if (raw is Matrix4x4 matrix)
        {
            if (!IsFiniteMatrix4x4(matrix))
            {
                error = "Pose matrix contains non-finite values.";
                return false;
            }

            pose = matrix;
            return true;
        }

        if (raw is JsonElement jsonElement)
        {
            return TryParsePose(jsonElement, out pose, out error);
        }

        if (raw is string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                return TryParsePose(document.RootElement, out pose, out error);
            }
            catch (Exception ex)
            {
                error = $"Failed to parse pose JSON: {ex.Message}";
                return false;
            }
        }

        if (raw is IEnumerable<float> floatValues && TryCreateMatrix(floatValues.Select(x => (double)x).ToArray(), out pose))
        {
            return true;
        }

        if (raw is IEnumerable<double> doubleValues && TryCreateMatrix(doubleValues.ToArray(), out pose))
        {
            return true;
        }

        if (raw is IEnumerable<object> objectValues)
        {
            var values = objectValues.ToList();
            if (values.Count == 16)
            {
                var numeric = new double[16];
                var allOk = true;
                for (var i = 0; i < 16; i++)
                {
                    if (!TryToDouble(values[i], out numeric[i]))
                    {
                        allOk = false;
                        break;
                    }
                }

                if (allOk && TryCreateMatrix(numeric, out pose))
                {
                    return true;
                }
            }
        }

        error = $"Unsupported pose input type: {raw.GetType().Name}";
        return false;
    }

    public static string ToJson(Matrix4x4 matrix)
    {
        var rows = new[]
        {
            new[] { matrix.M11, matrix.M12, matrix.M13, matrix.M14 },
            new[] { matrix.M21, matrix.M22, matrix.M23, matrix.M24 },
            new[] { matrix.M31, matrix.M32, matrix.M33, matrix.M34 },
            new[] { matrix.M41, matrix.M42, matrix.M43, matrix.M44 }
        };

        return JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true });
    }

    private static bool TryParsePoseList(JsonElement root, out List<Matrix4x4> poses, out string error)
    {
        poses = [];
        error = string.Empty;

        if (root.ValueKind != JsonValueKind.Array)
        {
            error = "Pose list JSON must be an array.";
            return false;
        }

        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            if (!TryParsePose(item, out var pose, out error))
            {
                error = $"Failed to parse pose at index {index}: {error}";
                return false;
            }

            poses.Add(pose);
            index++;
        }

        if (poses.Count == 0)
        {
            error = "Pose list is empty.";
            return false;
        }

        return true;
    }

    private static bool TryParsePose(JsonElement element, out Matrix4x4 pose, out string error)
    {
        pose = Matrix4x4.Identity;
        error = string.Empty;

        if (element.ValueKind == JsonValueKind.Array)
        {
            var flat = TryReadFlatMatrix(element, out pose);
            if (!flat)
            {
                error = "Pose array must be a flat 16-number array or a 4x4 nested array.";
            }

            return flat;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Pose JSON must be an object or array.";
            return false;
        }

        if (element.TryGetProperty("matrix", out var matrixElement))
        {
            if (TryParsePose(matrixElement, out pose, out error))
            {
                return true;
            }
        }

        if (element.TryGetProperty("rotation", out var rotationElement) &&
            element.TryGetProperty("translation", out var translationElement) &&
            TryReadRotation(rotationElement, out var rotation) &&
            TryReadTranslation(translationElement, out var translation))
        {
            pose = rotation;
            pose.M41 = translation.X;
            pose.M42 = translation.Y;
            pose.M43 = translation.Z;
            pose.M44 = 1f;
            return true;
        }

        error = "Pose object must contain either 'matrix' or ('rotation' + 'translation').";
        return false;
    }

    private static bool TryReadFlatMatrix(JsonElement element, out Matrix4x4 pose)
    {
        pose = Matrix4x4.Identity;

        var numbers = new List<double>(16);
        if (element.GetArrayLength() == 4 && element.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Array))
        {
            foreach (var row in element.EnumerateArray())
            {
                if (row.GetArrayLength() != 4)
                {
                    return false;
                }

                foreach (var value in row.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var d) || !double.IsFinite(d))
                    {
                        return false;
                    }

                    numbers.Add(d);
                }
            }
        }
        else
        {
            foreach (var value in element.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var d) || !double.IsFinite(d))
                {
                    return false;
                }

                numbers.Add(d);
            }
        }

        return TryCreateMatrix(numbers, out pose);
    }

    private static bool TryCreateMatrix(IReadOnlyList<double> values, out Matrix4x4 matrix)
    {
        matrix = Matrix4x4.Identity;
        if (values.Count != 16)
        {
            return false;
        }

        var candidate = new Matrix4x4(
            (float)values[0], (float)values[1], (float)values[2], (float)values[3],
            (float)values[4], (float)values[5], (float)values[6], (float)values[7],
            (float)values[8], (float)values[9], (float)values[10], (float)values[11],
            (float)values[12], (float)values[13], (float)values[14], (float)values[15]);
        if (!IsFiniteMatrix4x4(candidate))
        {
            return false;
        }

        matrix = candidate;
        return true;
    }

    private static bool TryReadRotation(JsonElement element, out Matrix4x4 rotation)
    {
        rotation = Matrix4x4.Identity;

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var values = new List<double>(9);
        if (element.GetArrayLength() == 3 && element.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Array))
        {
            foreach (var row in element.EnumerateArray())
            {
                if (row.GetArrayLength() != 3)
                {
                    return false;
                }

                foreach (var value in row.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var d) || !double.IsFinite(d))
                    {
                        return false;
                    }

                    values.Add(d);
                }
            }
        }
        else
        {
            foreach (var value in element.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var d) || !double.IsFinite(d))
                {
                    return false;
                }

                values.Add(d);
            }
        }

        if (values.Count != 9)
        {
            return false;
        }

        var candidate = new Matrix4x4(
            (float)values[0], (float)values[1], (float)values[2], 0f,
            (float)values[3], (float)values[4], (float)values[5], 0f,
            (float)values[6], (float)values[7], (float)values[8], 0f,
            0f, 0f, 0f, 1f);
        if (!IsFiniteMatrix4x4(candidate))
        {
            return false;
        }

        rotation = candidate;
        return true;
    }

    private static bool TryReadTranslation(JsonElement element, out Vector3 translation)
    {
        translation = Vector3.Zero;
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 3)
        {
            return false;
        }

        var values = new float[3];
        var idx = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var d) || !double.IsFinite(d))
            {
                return false;
            }

            var f = (float)d;
            if (!float.IsFinite(f))
            {
                return false;
            }

            values[idx++] = f;
        }

        translation = new Vector3(values[0], values[1], values[2]);
        return true;
    }

    private static bool IsFiniteMatrix4x4(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    private static bool TryToDouble(object? value, out double result)
    {
        result = 0d;
        switch (value)
        {
            case null:
            case bool:
                return false;
            case JsonElement jsonElement when jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetDouble(out var jd):
                result = jd;
                return double.IsFinite(result);
            case IConvertible convertible:
                try
                {
                    result = convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture);
                    return double.IsFinite(result);
                }
                catch
                {
                    return false;
                }
            default:
                return false;
        }
    }
}
