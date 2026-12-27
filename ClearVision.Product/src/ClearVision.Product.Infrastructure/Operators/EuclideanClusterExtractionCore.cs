using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Pure managed (zero OpenCvSharp dependency) core for 3D Euclidean cluster extraction:
/// input-port normalization, parameter validation, overflow-safe 3D spatial hashing,
/// non-finite point exclusion, and deterministic BFS clustering.
/// </summary>
public static class EuclideanClusterExtractionCore
{
    public const string PointCloudPortName = "PointCloud";

    public const double DefaultClusterTolerance = 0.02;
    public const double MinClusterTolerance = 1e-6;
    public const double MaxClusterTolerance = 1000.0;

    public const int DefaultMinClusterSize = 100;
    public const int MinMinClusterSize = 1;
    public const int MaxMinClusterSize = 10_000_000;

    public const int DefaultMaxClusterSize = 1_000_000;
    public const int MinMaxClusterSize = 1;
    public const int MaxMaxClusterSize = 10_000_000;

    // Keep grid span well inside double precision safety bounds and inflate cell width slightly
    // so subtraction/division rounding can never separate neighbors within tol by >= 2 cells.
    private const double MaxSafeGridSpan = 1_000_000_000.0;
    private const double GridCellMarginFactor = 1.0 + 1e-5;

    /// <summary>
    /// Normalizes the declared <c>PointCloud</c> input port key in place using case-insensitive matching.
    /// Rejects ambiguous duplicate keys that differ only by case, and preserves all unrelated extension keys.
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs == null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!string.Equals(key, PointCloudPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey != null)
            {
                error = $"输入端口冲突：检测到多个大小写不同的 {PointCloudPortName} 键（'{matchedKey}' 与 '{key}'）。";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey != null && !string.Equals(matchedKey, PointCloudPortName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[PointCloudPortName] = value;
        }

        return true;
    }

    /// <summary>
    /// Validates Euclidean cluster extraction parameters including cross-parameter bounds.
    /// </summary>
    public static bool TryValidateParameters(
        double clusterTolerance,
        int minClusterSize,
        int maxClusterSize,
        out string error)
    {
        if (!double.IsFinite(clusterTolerance) || clusterTolerance <= 0.0 ||
            clusterTolerance < MinClusterTolerance || clusterTolerance > MaxClusterTolerance)
        {
            error = $"ClusterTolerance 必须为有限数值且位于 [{MinClusterTolerance}, {MaxClusterTolerance}] 范围内，当前值={clusterTolerance}。";
            return false;
        }

        if (minClusterSize < MinMinClusterSize || minClusterSize > MaxMinClusterSize)
        {
            error = $"MinClusterSize 必须位于 [{MinMinClusterSize}, {MaxMinClusterSize}] 范围内，当前值={minClusterSize}。";
            return false;
        }

        if (maxClusterSize < MinMaxClusterSize || maxClusterSize > MaxMaxClusterSize)
        {
            error = $"MaxClusterSize 必须位于 [{MinMaxClusterSize}, {MaxMaxClusterSize}] 范围内，当前值={maxClusterSize}。";
            return false;
        }

        if (minClusterSize > maxClusterSize)
        {
            error = $"InvalidParameters: MinClusterSize ({minClusterSize}) 必须小于或等于 MaxClusterSize ({maxClusterSize})。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 无静默钳制地从算子实例解析并校验欧氏聚类参数。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out double clusterTolerance,
        out int minClusterSize,
        out int maxClusterSize,
        out bool materializePointClouds,
        out string error)
    {
        clusterTolerance = DefaultClusterTolerance;
        minClusterSize = DefaultMinClusterSize;
        maxClusterSize = DefaultMaxClusterSize;
        materializePointClouds = true;

        if (@operator == null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        if (!SpatialFilterCore.TryReadStrictDoubleParam(@operator, "ClusterTolerance", DefaultClusterTolerance, out clusterTolerance, out error) ||
            !SpatialFilterCore.TryReadStrictIntParam(@operator, "MinClusterSize", DefaultMinClusterSize, out minClusterSize, out error) ||
            !SpatialFilterCore.TryReadStrictIntParam(@operator, "MaxClusterSize", DefaultMaxClusterSize, out maxClusterSize, out error) ||
            !TryReadStrictBoolParam(@operator, "MaterializePointClouds", defaultValue: true, out materializePointClouds, out error))
        {
            return false;
        }

        return TryValidateParameters(clusterTolerance, minClusterSize, maxClusterSize, out error);
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool result,
        out string error)
    {
        result = defaultValue;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
        if (param == null)
        {
            return true;
        }

        var value = param.GetValue();
        if (value == null)
        {
            return true;
        }

        if (value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
                return true;
            if (je.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                result = je.GetBoolean();
                return true;
            }
            if (je.ValueKind == JsonValueKind.String && bool.TryParse(je.GetString(), out result))
                return true;

            error = $"InvalidParameters: 参数 {paramName} 必须是有效的布尔值。";
            return false;
        }

        if (value is bool b)
        {
            result = b;
            return true;
        }

        if (value is string str && bool.TryParse(str.Trim(), out var parsed))
        {
            result = parsed;
            return true;
        }

        error = $"InvalidParameters: 参数 {paramName} 必须是有效的布尔值。";
        return false;
    }

    /// <summary>
    /// Extracts connected clusters using 3D Euclidean distance connectivity (BFS).
    /// Non-finite points (NaN/Infinity) are excluded while preserving original input indices.
    /// Shifts coordinates by the minimum finite bound and uses 64-bit grid keys to prevent integer overflow;
    /// if the bounding span divided by tolerance still exceeds safe exact-integer bounds, falls back to
    /// exact pairwise BFS over finite points.
    /// Clusters are returned deterministically sorted by size descending, then by smallest point index ascending.
    /// </summary>
    public static List<int[]> Extract(
        ReadOnlySpan<Vector3> points,
        float clusterTolerance = 0.02f,
        int minClusterSize = 100,
        int maxClusterSize = 1_000_000,
        CancellationToken cancellationToken = default)
    {
        if (clusterTolerance <= 0f || !float.IsFinite(clusterTolerance))
        {
            throw new ArgumentOutOfRangeException(nameof(clusterTolerance), "clusterTolerance must be positive and finite.");
        }

        if (minClusterSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minClusterSize), "minClusterSize must be > 0.");
        }

        if (maxClusterSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxClusterSize), "maxClusterSize must be > 0.");
        }

        if (minClusterSize > maxClusterSize)
        {
            throw new ArgumentOutOfRangeException(nameof(minClusterSize), "minClusterSize must be <= maxClusterSize.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        int n = points.Length;
        if (n == 0 || minClusterSize > n)
        {
            return new List<int[]>(capacity: 0);
        }

        double tol = clusterTolerance;
        double tol2 = tol * tol;

        // Gather finite bounding box and count finite points.
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        int validCount = 0;

        for (int i = 0; i < n; i++)
        {
            if ((i & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var p = points[i];
            if (!IsFinite(p))
            {
                continue;
            }

            validCount++;
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z > maxZ) maxZ = p.Z;
        }

        if (validCount == 0 || minClusterSize > validCount)
        {
            return new List<int[]>(capacity: 0);
        }

        double cellSize = tol * GridCellMarginFactor;
        List<int[]> clusters;
        if (double.IsFinite(cellSize) && cellSize > 0.0)
        {
            double spanX = (maxX - minX) / cellSize;
            double spanY = (maxY - minY) / cellSize;
            double spanZ = (maxZ - minZ) / cellSize;
            bool isBoundedSpan =
                double.IsFinite(spanX) && spanX <= MaxSafeGridSpan &&
                double.IsFinite(spanY) && spanY <= MaxSafeGridSpan &&
                double.IsFinite(spanZ) && spanZ <= MaxSafeGridSpan;

            double originX, originY, originZ;
            if (isBoundedSpan)
            {
                originX = minX;
                originY = minY;
                originZ = minZ;
            }
            else
            {
                (originX, originY, originZ) = SelectRobustOrigin(points, n);
            }

            clusters = ExtractWithHybridSpatialHash(points, n, originX, originY, originZ, cellSize, tol2, minClusterSize, maxClusterSize, cancellationToken);
        }
        else
        {
            clusters = ExtractWithExactPairwiseBfs(points, n, tol2, minClusterSize, maxClusterSize, cancellationToken);
        }

        // Sort deterministically: largest cluster first, tie-break by smallest original point index.
        if (clusters.Count > 1)
        {
            clusters.Sort(static (a, b) =>
            {
                int cmp = b.Length.CompareTo(a.Length);
                if (cmp != 0)
                {
                    return cmp;
                }

                int minA = MinIndex(a);
                int minB = MinIndex(b);
                return minA.CompareTo(minB);
            });
        }

        return clusters;
    }

    private static List<int[]> ExtractWithHybridSpatialHash(
        ReadOnlySpan<Vector3> points,
        int n,
        double originX,
        double originY,
        double originZ,
        double tol,
        double tol2,
        int minClusterSize,
        int maxClusterSize,
        CancellationToken cancellationToken)
    {
        var visited = new bool[n];
        var grid = new Dictionary<CellKey, List<int>>(capacity: Math.Min(n, 1_000_000));
        var overflowIndices = new List<int>();
        var isHashable = new bool[n];

        for (int i = 0; i < n; i++)
        {
            if ((i & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var p = points[i];
            if (!IsFinite(p))
            {
                visited[i] = true;
                continue;
            }

            if (TryComputeSafeCellKey(p, originX, originY, originZ, tol, out var key))
            {
                isHashable[i] = true;
                ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(grid, key, out bool exists);
                if (!exists || list == null)
                {
                    list = new List<int>(capacity: 8);
                }

                list.Add(i);
            }
            else
            {
                overflowIndices.Add(i);
            }
        }

        var clusters = new List<int[]>();
        var queue = new Queue<int>(capacity: Math.Min(n, 4096));
        var scratch = new List<int>(capacity: Math.Min(n, 4096));

        for (int i = 0; i < n; i++)
        {
            if ((i & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (visited[i])
            {
                continue;
            }

            scratch.Clear();
            queue.Clear();
            visited[i] = true;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                scratch.Add(current);
                if ((scratch.Count & 255) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var cp = points[current];
                if (isHashable[current] && TryComputeSafeCellKey(cp, originX, originY, originZ, tol, out var cKey))
                {
                    for (long dz = -1; dz <= 1; dz++)
                    {
                        for (long dy = -1; dy <= 1; dy++)
                        {
                            for (long dx = -1; dx <= 1; dx++)
                            {
                                var key = new CellKey(cKey.X + dx, cKey.Y + dy, cKey.Z + dz);
                                if (!grid.TryGetValue(key, out var candidates))
                                {
                                    continue;
                                }

                                for (int c = 0; c < candidates.Count; c++)
                                {
                                    if ((c & 1023) == 0)
                                    {
                                        cancellationToken.ThrowIfCancellationRequested();
                                    }

                                    int j = candidates[c];
                                    if (visited[j])
                                    {
                                        continue;
                                    }

                                    var jp = points[j];
                                    double ddx = (double)jp.X - cp.X;
                                    double ddy = (double)jp.Y - cp.Y;
                                    double ddz = (double)jp.Z - cp.Z;
                                    double d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                                    if (d2 <= tol2)
                                    {
                                        visited[j] = true;
                                        queue.Enqueue(j);
                                    }
                                }
                            }
                        }
                    }

                    // 仅与极少数超出空间哈希范围的超远点交叉比对（常规点云 overflowIndices 为空，零开销）
                    for (int o = 0; o < overflowIndices.Count; o++)
                    {
                        int j = overflowIndices[o];
                        if (visited[j])
                        {
                            continue;
                        }

                        var jp = points[j];
                        double ddx = (double)jp.X - cp.X;
                        double ddy = (double)jp.Y - cp.Y;
                        double ddz = (double)jp.Z - cp.Z;
                        double d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                        if (d2 <= tol2)
                        {
                            visited[j] = true;
                            queue.Enqueue(j);
                        }
                    }
                }
                else
                {
                    // 当前点本身属于超远点，对所有未访问点做精确距离检查
                    for (int j = 0; j < n; j++)
                    {
                        if ((j & 1023) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        if (visited[j])
                        {
                            continue;
                        }

                        var jp = points[j];
                        double ddx = (double)jp.X - cp.X;
                        double ddy = (double)jp.Y - cp.Y;
                        double ddz = (double)jp.Z - cp.Z;
                        double d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                        if (d2 <= tol2)
                        {
                            visited[j] = true;
                            queue.Enqueue(j);
                        }
                    }
                }
            }

            if (scratch.Count >= minClusterSize && scratch.Count <= maxClusterSize)
            {
                clusters.Add(scratch.ToArray());
            }
        }

        return clusters;
    }

    private static (double X, double Y, double Z) SelectRobustOrigin(ReadOnlySpan<Vector3> points, int n)
    {
        const int maxSamples = 256;
        int step = Math.Max(1, n / maxSamples);
        var xs = new List<double>(Math.Min(n, maxSamples + 1));
        var ys = new List<double>(Math.Min(n, maxSamples + 1));
        var zs = new List<double>(Math.Min(n, maxSamples + 1));

        for (int i = 0; i < n; i += step)
        {
            var p = points[i];
            if (!IsFinite(p))
            {
                continue;
            }

            xs.Add(p.X);
            ys.Add(p.Y);
            zs.Add(p.Z);
        }

        if (xs.Count == 0)
        {
            for (int i = 0; i < n; i++)
            {
                var p = points[i];
                if (IsFinite(p))
                {
                    return (p.X, p.Y, p.Z);
                }
            }

            return (0.0, 0.0, 0.0);
        }

        xs.Sort();
        ys.Sort();
        zs.Sort();
        int mid = xs.Count / 2;
        return (xs[mid], ys[mid], zs[mid]);
    }

    private static bool TryComputeSafeCellKey(
        Vector3 p,
        double originX,
        double originY,
        double originZ,
        double cellSize,
        out CellKey key)
    {
        const double maxSafeCoord = MaxSafeGridSpan;
        double gx = Math.Floor((p.X - originX) / cellSize);
        double gy = Math.Floor((p.Y - originY) / cellSize);
        double gz = Math.Floor((p.Z - originZ) / cellSize);
        if (!double.IsFinite(gx) || !double.IsFinite(gy) || !double.IsFinite(gz) ||
            Math.Abs(gx) > maxSafeCoord || Math.Abs(gy) > maxSafeCoord || Math.Abs(gz) > maxSafeCoord)
        {
            key = default;
            return false;
        }

        key = new CellKey((long)gx, (long)gy, (long)gz);
        return true;
    }

    private static List<int[]> ExtractWithExactPairwiseBfs(
        ReadOnlySpan<Vector3> points,
        int n,
        double tol2,
        int minClusterSize,
        int maxClusterSize,
        CancellationToken cancellationToken)
    {
        var visited = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (!IsFinite(points[i]))
            {
                visited[i] = true;
            }
        }

        var clusters = new List<int[]>();
        var queue = new Queue<int>(capacity: Math.Min(n, 4096));
        var scratch = new List<int>(capacity: Math.Min(n, 4096));

        for (int i = 0; i < n; i++)
        {
            if ((i & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (visited[i])
            {
                continue;
            }

            scratch.Clear();
            queue.Clear();
            visited[i] = true;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                scratch.Add(current);
                var cp = points[current];

                for (int j = 0; j < n; j++)
                {
                    if ((j & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (visited[j])
                    {
                        continue;
                    }

                    var jp = points[j];
                    double ddx = (double)jp.X - cp.X;
                    double ddy = (double)jp.Y - cp.Y;
                    double ddz = (double)jp.Z - cp.Z;
                    double d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                    if (d2 <= tol2)
                    {
                        visited[j] = true;
                        queue.Enqueue(j);
                    }
                }
            }

            if (scratch.Count >= minClusterSize && scratch.Count <= maxClusterSize)
            {
                clusters.Add(scratch.ToArray());
            }
        }

        return clusters;
    }

    private static CellKey ComputeCellKey(Vector3 p, double originX, double originY, double originZ, double tol) =>
        new(
            (long)Math.Floor((p.X - originX) / tol),
            (long)Math.Floor((p.Y - originY) / tol),
            (long)Math.Floor((p.Z - originZ) / tol));

    private static bool IsFinite(Vector3 p) =>
        float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    private static int MinIndex(int[] indices)
    {
        if (indices.Length == 0)
        {
            return int.MaxValue;
        }

        int min = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            if (indices[i] < min)
            {
                min = indices[i];
            }
        }

        return min;
    }

    private readonly record struct CellKey(long X, long Y, long Z)
    {
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    }
}
