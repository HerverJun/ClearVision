using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Features;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct PPFEstimationParameters(
    float NormalRadius,
    float FeatureRadius,
    bool UseExistingNormals);

/// <summary>
/// 纯托管（零 OpenCvSharp / 零 PointCloud 实例依赖）PPF 特征估计核心逻辑：
/// 负责端口归一化、参数校验、空间哈希建网格、协方差 PCA 法线估计与一致化朝向、
/// 以及对联合法线翻转稳健的四维点对特征（PPF）计算。
/// </summary>
public static class PPFEstimationCore
{
    public const string PointCloudPortName = "PointCloud";

    public const double DefaultNormalRadius = 0.03;
    public const double DefaultFeatureRadius = 0.05;
    public const bool DefaultUseExistingNormals = true;
    public const double MinRadius = 1e-6;
    public const double MaxRadius = 1000.0;

    private const float MinLengthSquared = 1e-20f;
    private const int MaxQuantizedDistance = 1023;
    private const int MaxQuantizedAngle = 63;
    private const long MaxQuantizedDistance64 = (1L << 22) - 1; // 4,194,303
    private const long MaxQuantizedAngle64 = (1L << 14) - 1;    // 16,383（支持 AngleStepDeg 低至 0.011° 无坍缩）

    public readonly record struct CellKey(int X, int Y, int Z)
    {
        public override int GetHashCode()
        {
            unchecked
            {
                int h = 17;
                h = (h * 31) + X;
                h = (h * 31) + Y;
                h = (h * 31) + Z;
                return h;
            }
        }
    }

    public sealed class ManagedSpatialGrid
    {
        public float CellSize { get; }
        public double InvCellSize { get; }
        public Dictionary<CellKey, List<int>> Cells { get; }

        internal ManagedSpatialGrid(float cellSize, double invCellSize, Dictionary<CellKey, List<int>> cells)
        {
            CellSize = cellSize;
            InvCellSize = invCellSize;
            Cells = cells;
        }
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSingleDeclaredPort(inputs, PointCloudPortName, out error);
    }

    internal static bool TryNormalizeSingleDeclaredPort(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = matchedValue!;
        }

        return true;
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out PPFEstimationParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictDoubleParam(@operator, "NormalRadius", DefaultNormalRadius, out var normalRadius) ||
            !double.IsFinite(normalRadius) ||
            normalRadius < MinRadius ||
            normalRadius > MaxRadius)
        {
            error = $"NormalRadius 必须为 [{MinRadius}, {MaxRadius}] 范围内的有限正数。";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "FeatureRadius", DefaultFeatureRadius, out var featureRadius) ||
            !double.IsFinite(featureRadius) ||
            featureRadius < MinRadius ||
            featureRadius > MaxRadius)
        {
            error = $"FeatureRadius 必须为 [{MinRadius}, {MaxRadius}] 范围内的有限正数。";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "UseExistingNormals", DefaultUseExistingNormals, out var useExistingNormals))
        {
            error = "UseExistingNormals 必须为有效的布尔值。";
            return false;
        }

        parameters = new PPFEstimationParameters((float)normalRadius, (float)featureRadius, useExistingNormals);
        error = string.Empty;
        return true;
    }

    public static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public static bool TryNormalize(Vector3 v, out Vector3 normalized)
    {
        if (!IsFinite(v))
        {
            normalized = default;
            return false;
        }

        var len2 = v.LengthSquared();
        if (len2 <= MinLengthSquared || !float.IsFinite(len2))
        {
            normalized = default;
            return false;
        }

        normalized = v / MathF.Sqrt(len2);
        return IsFinite(normalized);
    }

    public static bool TryToCellCoord(float value, double invCellSize, out int coord)
    {
        coord = 0;
        if (!float.IsFinite(value) || !double.IsFinite(invCellSize) || invCellSize <= 0.0)
        {
            return false;
        }

        var scaled = Math.Floor(value * invCellSize);
        // 留出 +/-1 邻域偏移余量，避免后续 cx+dx 溢出。
        if (!double.IsFinite(scaled) || scaled < int.MinValue + 2.0 || scaled > int.MaxValue - 2.0)
        {
            return false;
        }

        coord = (int)scaled;
        return true;
    }

    public static bool TryBuildSpatialGrid(
        ReadOnlySpan<Vector3> points,
        float cellSize,
        out ManagedSpatialGrid grid)
    {
        grid = null!;
        if (cellSize <= 0f || !float.IsFinite(cellSize))
        {
            return false;
        }

        var inv = 1.0 / cellSize;
        if (!double.IsFinite(inv) || inv <= 0.0)
        {
            return false;
        }

        var cells = new Dictionary<CellKey, List<int>>(capacity: Math.Min(points.Length, 1_000_000));
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (!TryToCellCoord(p.X, inv, out var cx) ||
                !TryToCellCoord(p.Y, inv, out var cy) ||
                !TryToCellCoord(p.Z, inv, out var cz))
            {
                continue;
            }

            var key = new CellKey(cx, cy, cz);
            ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(cells, key, out var exists);
            if (!exists || list is null)
            {
                list = new List<int>(capacity: 8);
            }

            list.Add(i);
        }

        grid = new ManagedSpatialGrid(cellSize, inv, cells);
        return true;
    }

    public static void CollectRadiusNeighbors(
        ReadOnlySpan<Vector3> points,
        int index,
        ManagedSpatialGrid grid,
        double radiusSquared,
        List<int> output)
    {
        if (index < 0 || index >= points.Length)
        {
            return;
        }

        var p = points[index];
        if (!TryToCellCoord(p.X, grid.InvCellSize, out var cx) ||
            !TryToCellCoord(p.Y, grid.InvCellSize, out var cy) ||
            !TryToCellCoord(p.Z, grid.InvCellSize, out var cz))
        {
            return;
        }

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    var key = new CellKey(cx + dx, cy + dy, cz + dz);
                    if (!grid.Cells.TryGetValue(key, out var candidates))
                    {
                        continue;
                    }

                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var j = candidates[c];
                        if (j == index)
                        {
                            continue;
                        }

                        var pj = points[j];
                        var ddx = (double)pj.X - p.X;
                        var ddy = (double)pj.Y - p.Y;
                        var ddz = (double)pj.Z - p.Z;
                        var d2 = (ddx * ddx) + (ddy * ddy) + (ddz * ddz);
                        if (double.IsFinite(d2) && d2 <= radiusSquared)
                        {
                            output.Add(j);
                        }
                    }
                }
            }
        }
    }

    public static bool TryComputeCanonicalFeature(
        Vector3 p1,
        Vector3 n1,
        Vector3 p2,
        Vector3 n2,
        out PPFFeature feature)
    {
        feature = default;
        if (!PPFFeature.TryCompute(p1, n1, p2, n2, out var primary))
        {
            return false;
        }

        if (!PPFFeature.TryCompute(p1, -n1, p2, -n2, out var flipped))
        {
            feature = primary;
            return true;
        }

        feature = CompareCanonicalFeature(primary, flipped) <= 0 ? primary : flipped;
        return true;
    }

    public static PPFFeature ComputeCanonicalFeature(Vector3 p1, Vector3 n1, Vector3 p2, Vector3 n2) =>
        TryComputeCanonicalFeature(p1, n1, p2, n2, out var feature) ? feature : default;

    public static int CompareCanonicalFeature(PPFFeature left, PPFFeature right)
    {
        var cmp = left.Distance.CompareTo(right.Distance);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Angle1.CompareTo(right.Angle1);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Angle2.CompareTo(right.Angle2);
        if (cmp != 0)
        {
            return cmp;
        }

        return left.AngleNormals.CompareTo(right.AngleNormals);
    }

    public static bool TryQuantizeKey(PPFFeature f, float distanceStep, float angleStepRad, out int key)
    {
        key = 0;
        if (distanceStep <= 0f || !float.IsFinite(distanceStep) ||
            angleStepRad <= 0f || !float.IsFinite(angleStepRad) ||
            !float.IsFinite(f.Distance) || f.Distance < 0f ||
            !float.IsFinite(f.Angle1) || !float.IsFinite(f.Angle2) || !float.IsFinite(f.AngleNormals))
        {
            return false;
        }

        var dBin = Math.Round((double)f.Distance / distanceStep);
        var a1Bin = Math.Round((double)f.Angle1 / angleStepRad);
        var a2Bin = Math.Round((double)f.Angle2 / angleStepRad);
        var anBin = Math.Round((double)f.AngleNormals / angleStepRad);

        if (!double.IsFinite(dBin) || !double.IsFinite(a1Bin) || !double.IsFinite(a2Bin) || !double.IsFinite(anBin))
        {
            return false;
        }

        var qd = (int)Math.Clamp(dBin, 0.0, MaxQuantizedDistance);
        var qa1 = (int)Math.Clamp(a1Bin, 0.0, MaxQuantizedAngle);
        var qa2 = (int)Math.Clamp(a2Bin, 0.0, MaxQuantizedAngle);
        var qan = (int)Math.Clamp(anBin, 0.0, MaxQuantizedAngle);

        key = qd | (qa1 << 10) | (qa2 << 16) | (qan << 22);
        return true;
    }

    public static bool TryQuantizeKey64(PPFFeature f, float distanceStep, float angleStepRad, out long key)
    {
        key = 0L;
        if (distanceStep <= 0f || !float.IsFinite(distanceStep) ||
            angleStepRad <= 0f || !float.IsFinite(angleStepRad) ||
            !float.IsFinite(f.Distance) || f.Distance < 0f ||
            !float.IsFinite(f.Angle1) || !float.IsFinite(f.Angle2) || !float.IsFinite(f.AngleNormals))
        {
            return false;
        }

        var dBin = Math.Round((double)f.Distance / distanceStep);
        var a1Bin = Math.Round((double)f.Angle1 / angleStepRad);
        var a2Bin = Math.Round((double)f.Angle2 / angleStepRad);
        var anBin = Math.Round((double)f.AngleNormals / angleStepRad);

        if (!double.IsFinite(dBin) || !double.IsFinite(a1Bin) || !double.IsFinite(a2Bin) || !double.IsFinite(anBin))
        {
            return false;
        }

        var qd = (long)Math.Clamp(dBin, 0.0, MaxQuantizedDistance64);
        var qa1 = (long)Math.Clamp(a1Bin, 0.0, MaxQuantizedAngle64);
        var qa2 = (long)Math.Clamp(a2Bin, 0.0, MaxQuantizedAngle64);
        var qan = (long)Math.Clamp(anBin, 0.0, MaxQuantizedAngle64);

        key = qd | (qa1 << 22) | (qa2 << 36) | (qan << 50);
        return true;
    }

    public static bool EstimateNormals(
        ReadOnlySpan<Vector3> points,
        float normalRadius,
        out Vector3[] normals,
        out string error)
    {
        normals = Array.Empty<Vector3>();
        error = string.Empty;

        if (normalRadius <= 0f || !float.IsFinite(normalRadius))
        {
            error = "NormalRadius 必须为有限正数。";
            return false;
        }

        if (points.Length == 0)
        {
            return true;
        }

        if (!TryBuildSpatialGrid(points, normalRadius, out var grid))
        {
            error = "无法为法线估计构建空间哈希网格。";
            return false;
        }

        var result = new Vector3[points.Length];
        var r2 = (double)normalRadius * normalRadius;
        var neighbors = new List<int>(capacity: 64);

        for (int i = 0; i < points.Length; i++)
        {
            if (!IsFinite(points[i]))
            {
                result[i] = Vector3.Zero;
                continue;
            }

            neighbors.Clear();
            CollectRadiusNeighbors(points, i, grid, r2, neighbors);
            if (neighbors.Count < 3)
            {
                neighbors.Add(i);
            }

            if (neighbors.Count < 3)
            {
                result[i] = Vector3.UnitZ;
                continue;
            }

            double cx = 0, cy = 0, cz = 0;
            for (int t = 0; t < neighbors.Count; t++)
            {
                var p = points[neighbors[t]];
                cx += p.X;
                cy += p.Y;
                cz += p.Z;
            }

            var inv = 1.0 / neighbors.Count;
            cx *= inv;
            cy *= inv;
            cz *= inv;

            double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
            for (int t = 0; t < neighbors.Count; t++)
            {
                var p = points[neighbors[t]];
                var x = p.X - cx;
                var y = p.Y - cy;
                var z = p.Z - cz;
                xx += x * x;
                xy += x * y;
                xz += x * z;
                yy += y * y;
                yz += y * z;
                zz += z * z;
            }

            xx *= inv;
            xy *= inv;
            xz *= inv;
            yy *= inv;
            yz *= inv;
            zz *= inv;

            if (!TryComputeSmallestEigenvector3x3(xx, xy, xz, yy, yz, zz, out var normal) ||
                !TryNormalize(normal, out normal))
            {
                result[i] = Vector3.UnitZ;
                continue;
            }

            result[i] = normal;
        }

        NormalizeAndOrientConsistently(points, result, normalRadius);
        normals = result;
        return true;
    }

    public static void NormalizeAndOrientConsistently(
        ReadOnlySpan<Vector3> points,
        Span<Vector3> normals,
        float neighborRadius)
    {
        if (points.Length == 0 || points.Length != normals.Length ||
            neighborRadius <= 0f || !float.IsFinite(neighborRadius))
        {
            return;
        }

        for (int i = 0; i < normals.Length; i++)
        {
            if (TryNormalize(normals[i], out var normalized))
            {
                normals[i] = normalized;
            }
            else
            {
                normals[i] = Vector3.Zero;
            }
        }

        if (!TryBuildSpatialGrid(points, neighborRadius, out var grid))
        {
            return;
        }

        var r2 = (double)neighborRadius * neighborRadius;
        double cx = 0, cy = 0, cz = 0;
        var validCount = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (!IsFinite(points[i]))
            {
                continue;
            }

            cx += points[i].X;
            cy += points[i].Y;
            cz += points[i].Z;
            validCount++;
        }

        var centroid = validCount > 0
            ? new Vector3((float)(cx / validCount), (float)(cy / validCount), (float)(cz / validCount))
            : Vector3.Zero;

        var visited = new bool[points.Length];
        var neighbors = new List<int>(capacity: 64);
        var queue = new Queue<int>(capacity: 64);
        var component = new List<int>(capacity: 128);

        for (int seed = 0; seed < points.Length; seed++)
        {
            if (visited[seed] || !IsFinite(points[seed]) || normals[seed].LengthSquared() <= MinLengthSquared)
            {
                continue;
            }

            component.Clear();
            visited[seed] = true;
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                component.Add(current);

                neighbors.Clear();
                CollectRadiusNeighbors(points, current, grid, r2, neighbors);
                var currentNormal = normals[current];

                for (int t = 0; t < neighbors.Count; t++)
                {
                    var neighbor = neighbors[t];
                    if (neighbor == current || visited[neighbor] || normals[neighbor].LengthSquared() <= MinLengthSquared)
                    {
                        continue;
                    }

                    if (Vector3.Dot(currentNormal, normals[neighbor]) < 0f)
                    {
                        normals[neighbor] = -normals[neighbor];
                    }

                    visited[neighbor] = true;
                    queue.Enqueue(neighbor);
                }
            }

            double radialScore = 0;
            for (int i = 0; i < component.Count; i++)
            {
                var idx = component[i];
                radialScore += Vector3.Dot(normals[idx], points[idx] - centroid);
            }

            if (radialScore < 0)
            {
                for (int i = 0; i < component.Count; i++)
                {
                    var idx = component[i];
                    normals[idx] = -normals[idx];
                }
            }
        }
    }

    public static Dictionary<int, List<PPFFeature>> ComputeModel(
        ReadOnlySpan<Vector3> points,
        ReadOnlySpan<Vector3> normals,
        float featureRadius)
    {
        if (points.Length < 2 || normals.Length != points.Length ||
            featureRadius <= 0f || !float.IsFinite(featureRadius))
        {
            return new Dictionary<int, List<PPFFeature>>(capacity: 0);
        }

        if (!TryBuildSpatialGrid(points, featureRadius, out var grid))
        {
            return new Dictionary<int, List<PPFFeature>>(capacity: 0);
        }

        var r2 = (double)featureRadius * featureRadius;
        var neighbors = new List<int>(capacity: 64);
        var map = new Dictionary<int, List<PPFFeature>>(capacity: points.Length);

        for (int i = 0; i < points.Length; i++)
        {
            var p1 = points[i];
            var n1 = normals[i];
            if (!IsFinite(p1) || !TryNormalize(n1, out n1))
            {
                map[i] = new List<PPFFeature>(capacity: 0);
                continue;
            }

            neighbors.Clear();
            CollectRadiusNeighbors(points, i, grid, r2, neighbors);
            var features = new List<PPFFeature>(capacity: neighbors.Count);

            for (int t = 0; t < neighbors.Count; t++)
            {
                var j = neighbors[t];
                var p2 = points[j];
                var n2 = normals[j];
                if (!IsFinite(p2) || !TryNormalize(n2, out n2))
                {
                    continue;
                }

                if (TryComputeCanonicalFeature(p1, n1, p2, n2, out var ppf) && ppf.Distance > 0f)
                {
                    features.Add(ppf);
                }
            }

            map[i] = features;
        }

        return map;
    }

    /// <summary>
    /// 3x3 对称矩阵 Jacobi 特征分解，返回最小特征值对应的单位特征向量。
    /// </summary>
    internal static bool TryComputeSmallestEigenvector3x3(
        double a00,
        double a01,
        double a02,
        double a11,
        double a12,
        double a22,
        out Vector3 eigenvector)
    {
        eigenvector = default;
        if (!double.IsFinite(a00) || !double.IsFinite(a01) || !double.IsFinite(a02) ||
            !double.IsFinite(a11) || !double.IsFinite(a12) || !double.IsFinite(a22))
        {
            return false;
        }

        double[,] a =
        {
            { a00, a01, a02 },
            { a01, a11, a12 },
            { a02, a12, a22 }
        };
        double[,] v =
        {
            { 1.0, 0.0, 0.0 },
            { 0.0, 1.0, 0.0 },
            { 0.0, 0.0, 1.0 }
        };

        for (int iter = 0; iter < 50; iter++)
        {
            int p = 0, q = 1;
            double maxOff = Math.Abs(a[0, 1]);
            if (Math.Abs(a[0, 2]) > maxOff)
            {
                maxOff = Math.Abs(a[0, 2]);
                p = 0;
                q = 2;
            }
            if (Math.Abs(a[1, 2]) > maxOff)
            {
                maxOff = Math.Abs(a[1, 2]);
                p = 1;
                q = 2;
            }

            if (maxOff <= 1e-15)
            {
                break;
            }

            double app = a[p, p];
            double aqq = a[q, q];
            double apq = a[p, q];
            double phi = 0.5 * Math.Atan2(2.0 * apq, aqq - app);
            double c = Math.Cos(phi);
            double s = Math.Sin(phi);

            for (int i = 0; i < 3; i++)
            {
                if (i == p || i == q)
                {
                    continue;
                }

                double aip = a[i, p];
                double aiq = a[i, q];
                a[i, p] = a[p, i] = (c * aip) - (s * aiq);
                a[i, q] = a[q, i] = (s * aip) + (c * aiq);
            }

            a[p, p] = (c * c * app) - (2.0 * s * c * apq) + (s * s * aqq);
            a[q, q] = (s * s * app) + (2.0 * s * c * apq) + (c * c * aqq);
            a[p, q] = a[q, p] = 0.0;

            for (int i = 0; i < 3; i++)
            {
                double vip = v[i, p];
                double viq = v[i, q];
                v[i, p] = (c * vip) - (s * viq);
                v[i, q] = (s * vip) + (c * viq);
            }
        }

        // 检查是否为共线/重合退化邻域（最大特征值过小）。
        int maxIdx = 0;
        int minIdx = 0;
        for (int i = 1; i < 3; i++)
        {
            if (a[i, i] > a[maxIdx, maxIdx]) maxIdx = i;
            if (a[i, i] < a[minIdx, minIdx]) minIdx = i;
        }

        if (a[maxIdx, maxIdx] <= 1e-18)
        {
            return false;
        }

        var candidate = new Vector3((float)v[0, minIdx], (float)v[1, minIdx], (float)v[2, minIdx]);
        return TryNormalize(candidate, out eigenvector);
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        value = defaultValue;
        var param = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (param is null || param.Value is null)
        {
            return true;
        }

        return TryConvertToDouble(param.Value, out value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        value = defaultValue;
        var param = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (param is null || param.Value is null)
        {
            return true;
        }

        return TryConvertToInt(param.Value, out value);
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var param = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (param is null || param.Value is null)
        {
            return true;
        }

        return param.Value switch
        {
            bool b => Assign(b, out value),
            JsonElement { ValueKind: JsonValueKind.True } => Assign(true, out value),
            JsonElement { ValueKind: JsonValueKind.False } => Assign(false, out value),
            string s when bool.TryParse(s, out var parsed) => Assign(parsed, out value),
            _ => false
        };
    }

    private static bool TryConvertToDouble(object raw, out double value)
    {
        value = 0;
        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return float.IsFinite(f);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            default:
                return false;
        }
    }

    private static bool TryConvertToInt(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when double.IsFinite(d) && d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue:
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f == MathF.Truncate(f) && f >= int.MinValue && f <= int.MaxValue:
                value = (int)f;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji;
                return true;
            case string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            default:
                return false;
        }
    }

    private static bool Assign<T>(T input, out T output)
    {
        output = input;
        return true;
    }
}
