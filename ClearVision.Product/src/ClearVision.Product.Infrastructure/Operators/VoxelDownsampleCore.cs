using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 体素下采样纯托管核心（零 OpenCvSharp / 零 PointCloud 容器依赖）。
/// </summary>
public static class VoxelDownsampleCore
{
    public const string PointCloudPortName = "PointCloud";
    public const string LeafSizeParamName = "LeafSize";

    public const double DefaultLeafSize = 0.01;
    public const double MinLeafSize = 1e-6;
    public const double MaxLeafSize = 10_000.0;

    /// <summary>
    /// 单个轴向上允许的最大体素跨度（防止三维网格索引整数溢出回绕）。
    /// </summary>
    public const int MaxVoxelSpanPerAxis = int.MaxValue;

    private const double ZeroNormalLengthSqThreshold = 1e-20;

    /// <summary>
    /// 仅对声明的输入端口（PointCloud）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, PointCloudPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{PointCloudPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, PointCloudPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[PointCloudPortName] = matchedValue!;
        }

        return true;
    }

    /// <summary>
    /// 校验并解析算子参数（拒绝 null、非有限值以及越界的 LeafSize）。
    /// </summary>
    public static bool TryParseParameters(Operator? @operator, out float leafSize, out string error)
    {
        leafSize = (float)DefaultLeafSize;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, LeafSizeParamName, StringComparison.OrdinalIgnoreCase));

        if (param is null)
        {
            leafSize = (float)DefaultLeafSize;
            return true;
        }

        var raw = param.GetValue();
        if (!TryConvertToDouble(raw, out var value))
        {
            error = $"参数 '{LeafSizeParamName}' 必须是有限数值。";
            return false;
        }

        if (!double.IsFinite(value) || value <= 0.0)
        {
            error = $"参数 '{LeafSizeParamName}' 必须为正有限数值（当前值：{value}）。";
            return false;
        }

        if (value < MinLeafSize || value > MaxLeafSize)
        {
            error = $"参数 '{LeafSizeParamName}' 必须在 [{MinLeafSize}, {MaxLeafSize}] 范围内（当前值：{value}）。";
            return false;
        }

        leafSize = (float)value;
        if (!float.IsFinite(leafSize) || leafSize <= 0f)
        {
            error = $"参数 '{LeafSizeParamName}' 转换为 float 后无效（当前值：{value}）。";
            return false;
        }

        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// 执行纯托管三维体素网格质心下采样。
    /// </summary>
    /// <param name="points">输入三维坐标。</param>
    /// <param name="leafSize">体素边长（须为正有限值）。</param>
    /// <param name="colors">可选 RGB 颜色（长度须与 points 一致）。</param>
    /// <param name="normals">可选法线向量（长度须与 points 一致）。</param>
    public static VoxelDownsampleResult Downsample(
        ReadOnlySpan<Vector3> points,
        float leafSize,
        ReadOnlySpan<(byte R, byte G, byte B)> colors = default,
        ReadOnlySpan<Vector3> normals = default)
    {
        if (!float.IsFinite(leafSize) || leafSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(leafSize), $"体素边长 leafSize 必须为正有限数值（当前值：{leafSize}）。");
        }

        var hasColors = !colors.IsEmpty;
        if (hasColors && colors.Length != points.Length)
        {
            throw new ArgumentException($"颜色数组长度 ({colors.Length}) 必须与点数组长度 ({points.Length}) 一致。", nameof(colors));
        }

        var hasNormals = !normals.IsEmpty;
        if (hasNormals && normals.Length != points.Length)
        {
            throw new ArgumentException($"法线数组长度 ({normals.Length}) 必须与点数组长度 ({points.Length}) 一致。", nameof(normals));
        }

        if (points.IsEmpty)
        {
            return new VoxelDownsampleResult(
                Array.Empty<Vector3>(),
                hasColors ? Array.Empty<(byte R, byte G, byte B)>() : null,
                hasNormals ? Array.Empty<Vector3>() : null,
                SkippedInvalidCount: 0);
        }

        // 第一遍：统计有效点包围盒并跳过 NaN/Infinity 坏点
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;
        int validCount = 0;

        for (int i = 0; i < points.Length; i++)
        {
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

        int skippedInvalidCount = points.Length - validCount;
        if (validCount == 0)
        {
            return new VoxelDownsampleResult(
                Array.Empty<Vector3>(),
                hasColors ? Array.Empty<(byte R, byte G, byte B)>() : null,
                hasNormals ? Array.Empty<Vector3>() : null,
                SkippedInvalidCount: skippedInvalidCount);
        }

        // 体素跨度整数溢出防护：禁止 (int)MathF.Floor 静默回绕把远距离点折叠进同一体素
        double leaf = leafSize;
        ValidateVoxelAxisSpan("X", minX, maxX, leaf);
        ValidateVoxelAxisSpan("Y", minY, maxY, leaf);
        ValidateVoxelAxisSpan("Z", minZ, maxZ, leaf);

        var voxels = new Dictionary<VoxelKey, Accumulator>(capacity: Math.Min(validCount, 1_000_000));

        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (!IsFinite(p))
            {
                continue;
            }

            double dx = p.X - minX;
            double dy = p.Y - minY;
            double dz = p.Z - minZ;

            int vx = ToSafeVoxelIndex("X", dx, leaf);
            int vy = ToSafeVoxelIndex("Y", dy, leaf);
            int vz = ToSafeVoxelIndex("Z", dz, leaf);

            var key = new VoxelKey(vx, vy, vz);
            ref var acc = ref CollectionsMarshal.GetValueRefOrAddDefault(voxels, key, out _);

            // 使用相对于包围盒最小点的 double 偏移累加，防止大坐标（如 1e7）累加精度损失
            acc.SumDx += dx;
            acc.SumDy += dy;
            acc.SumDz += dz;
            acc.Count++;

            if (hasColors)
            {
                var c = colors[i];
                acc.SumR += c.R;
                acc.SumG += c.G;
                acc.SumB += c.B;
            }

            if (hasNormals)
            {
                var n = normals[i];
                if (IsFinite(n))
                {
                    acc.SumNx += n.X;
                    acc.SumNy += n.Y;
                    acc.SumNz += n.Z;
                    acc.NormalCount++;
                }
            }
        }

        int outCount = voxels.Count;
        var outPoints = new Vector3[outCount];
        var outColors = hasColors ? new (byte R, byte G, byte B)[outCount] : null;
        var outNormals = hasNormals ? new Vector3[outCount] : null;

        int row = 0;
        foreach (var (_, acc) in voxels)
        {
            double inv = 1.0 / Math.Max(1L, acc.Count);
            outPoints[row] = new Vector3(
                (float)(minX + (acc.SumDx * inv)),
                (float)(minY + (acc.SumDy * inv)),
                (float)(minZ + (acc.SumDz * inv)));

            if (outColors is not null)
            {
                outColors[row] = (
                    (byte)Math.Clamp((int)Math.Round(acc.SumR * inv), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(acc.SumG * inv), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(acc.SumB * inv), 0, 255));
            }

            if (outNormals is not null)
            {
                outNormals[row] = ComputeSafeNormalizedNormal(acc);
            }

            row++;
        }

        return new VoxelDownsampleResult(outPoints, outColors, outNormals, skippedInvalidCount);
    }

    private static Vector3 ComputeSafeNormalizedNormal(in Accumulator acc)
    {
        if (acc.NormalCount == 0)
        {
            return Vector3.Zero;
        }

        double invN = 1.0 / acc.NormalCount;
        double nx = acc.SumNx * invN;
        double ny = acc.SumNy * invN;
        double nz = acc.SumNz * invN;
        double lenSq = (nx * nx) + (ny * ny) + (nz * nz);

        // 零法线退化防护：相反法线抵消或输入为零向量时安全置零，绝不除以 0 产生 NaN
        if (!double.IsFinite(lenSq) || lenSq <= ZeroNormalLengthSqThreshold)
        {
            return Vector3.Zero;
        }

        double invLen = 1.0 / Math.Sqrt(lenSq);
        return new Vector3((float)(nx * invLen), (float)(ny * invLen), (float)(nz * invLen));
    }

    private static void ValidateVoxelAxisSpan(string axisName, double min, double max, double leaf)
    {
        double range = max - min;
        if (!double.IsFinite(range) || range < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaf),
                $"点云在 {axisName} 轴上的坐标跨度超出有限范围，无法执行体素下采样。");
        }

        double span = Math.Floor(range / leaf);
        if (!double.IsFinite(span) || span > MaxVoxelSpanPerAxis)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaf),
                $"体素网格索引在 {axisName} 轴上超出安全范围（跨度={range:G6}, LeafSize={leaf:G6}, 网格数={span:G6} > {MaxVoxelSpanPerAxis}），请增大 LeafSize。");
        }
    }

    private static int ToSafeVoxelIndex(string axisName, double offset, double leaf)
    {
        double q = Math.Floor(offset / leaf);
        if (!double.IsFinite(q) || q < 0.0 || q > MaxVoxelSpanPerAxis)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaf),
                $"体素网格索引在 {axisName} 轴上超出安全整数范围（q={q:G6}），请增大 LeafSize。");
        }

        return (int)q;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool TryConvertToDouble(object? raw, out double result)
    {
        result = 0.0;
        if (raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case double d:
                result = d;
                return true;
            case float f:
                result = f;
                return true;
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case decimal m:
                result = (double)m;
                return true;
            case short s:
                result = s;
                return true;
            case byte b:
                result = b;
                return true;
            case sbyte sb:
                result = sb;
                return true;
            case ushort us:
                result = us;
                return true;
            case uint ui:
                result = ui;
                return true;
            case ulong ul:
                result = ul;
                return true;
            case string str:
                return double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            default:
                return false;
        }
    }

    private readonly record struct VoxelKey(int X, int Y, int Z)
    {
        public override int GetHashCode()
        {
            return HashCode.Combine(X, Y, Z);
        }
    }

    private struct Accumulator
    {
        public long Count;
        public double SumDx;
        public double SumDy;
        public double SumDz;

        public long SumR;
        public long SumG;
        public long SumB;

        public long NormalCount;
        public double SumNx;
        public double SumNy;
        public double SumNz;
    }
}

public readonly record struct VoxelDownsampleResult(
    Vector3[] Points,
    (byte R, byte G, byte B)[]? Colors,
    Vector3[]? Normals,
    int SkippedInvalidCount);
