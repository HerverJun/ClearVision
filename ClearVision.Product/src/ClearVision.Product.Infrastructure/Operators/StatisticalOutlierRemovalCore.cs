using System.Globalization;
using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 统计离群点去除（SOR）纯托管核心（零 OpenCvSharp / 零 PointCloud 容器依赖）。
/// </summary>
public static class StatisticalOutlierRemovalCore
{
    public const string PointCloudPortName = "PointCloud";
    public const string MeanKParamName = "MeanK";
    public const string StddevMulParamName = "StddevMul";

    public const int DefaultMeanK = 50;
    public const int MinMeanK = 1;
    public const int MaxMeanK = 500;

    public const double DefaultStddevMul = 1.0;
    public const double MinStddevMul = 0.0;
    public const double MaxStddevMul = 10.0;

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
    /// 校验并解析 SOR 算子参数（拒绝非有限值、非法类型与越界值）。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out int meanK,
        out double stddevMul,
        out string error)
    {
        meanK = DefaultMeanK;
        stddevMul = DefaultStddevMul;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var meanKParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, MeanKParamName, StringComparison.OrdinalIgnoreCase));
        if (meanKParam is not null)
        {
            if (!TryConvertToStrictInt(meanKParam.GetValue(), out meanK))
            {
                error = $"参数 '{MeanKParamName}' 必须是整数。";
                return false;
            }

            if (meanK < MinMeanK || meanK > MaxMeanK)
            {
                error = $"参数 '{MeanKParamName}' 必须在 [{MinMeanK}, {MaxMeanK}] 范围内（当前值：{meanK}）。";
                return false;
            }
        }

        var stddevParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, StddevMulParamName, StringComparison.OrdinalIgnoreCase));
        if (stddevParam is not null)
        {
            if (!TryConvertToDouble(stddevParam.GetValue(), out stddevMul))
            {
                error = $"参数 '{StddevMulParamName}' 必须是有限数值。";
                return false;
            }

            if (!double.IsFinite(stddevMul) || stddevMul < MinStddevMul || stddevMul > MaxStddevMul)
            {
                error = $"参数 '{StddevMulParamName}' 必须在 [{MinStddevMul}, {MaxStddevMul}] 范围内的有限数值（当前值：{stddevMul}）。";
                return false;
            }
        }

        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// 执行纯托管三维 KD-Tree 统计离群点去除（SOR），返回保留的原始点索引。
    /// </summary>
    public static StatisticalOutlierRemovalResult Filter(
        ReadOnlySpan<Vector3> points,
        int meanK = DefaultMeanK,
        double stddevMul = DefaultStddevMul,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (meanK <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(meanK), $"参数 meanK 必须为正整数（当前值：{meanK}）。");
        }

        if (!double.IsFinite(stddevMul) || stddevMul < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(stddevMul), $"参数 stddevMul 必须为非负有限数值（当前值：{stddevMul}）。");
        }

        int n = points.Length;
        if (n == 0)
        {
            return new StatisticalOutlierRemovalResult(
                KeepIndices: Array.Empty<int>(),
                RemovedCount: 0,
                InvalidCount: 0,
                MeanDistance: 0.0,
                StddevDistance: 0.0,
                Threshold: 0.0,
                ActualK: 0);
        }

        // 先过滤出全部有限坐标点，避免 NaN/Infinity 污染 KD-Tree 轴选择与排序
        var validIndices = new int[n];
        var validPoints = new Vector3[n];
        int validCount = 0;

        for (int i = 0; i < n; i++)
        {
            var p = points[i];
            if (!IsFinite(p))
            {
                continue;
            }

            validIndices[validCount] = i;
            validPoints[validCount] = p;
            validCount++;
        }

        int invalidCount = n - validCount;
        if (validCount == 0)
        {
            return new StatisticalOutlierRemovalResult(
                KeepIndices: Array.Empty<int>(),
                RemovedCount: n,
                InvalidCount: invalidCount,
                MeanDistance: 0.0,
                StddevDistance: 0.0,
                Threshold: 0.0,
                ActualK: 0);
        }

        if (validCount == 1)
        {
            return new StatisticalOutlierRemovalResult(
                KeepIndices: new[] { validIndices[0] },
                RemovedCount: n - 1,
                InvalidCount: invalidCount,
                MeanDistance: 0.0,
                StddevDistance: 0.0,
                Threshold: 0.0,
                ActualK: 0);
        }

        int actualK = Math.Min(meanK, validCount - 1);
        var kdTree = KdNode.Build(validPoints, validCount, cancellationToken);

        var meanDists = new double[validCount];
        var heap = new MaxHeap(capacity: actualK);

        for (int i = 0; i < validCount; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            heap.Clear();
            kdTree.Search(validPoints, i, heap);

            if (heap.Count == 0)
            {
                meanDists[i] = double.PositiveInfinity;
                continue;
            }

            double sum = 0.0;
            var items = heap.Items;
            for (int t = 0; t < items.Length; t++)
            {
                sum += Math.Sqrt(items[t]);
            }

            meanDists[i] = sum / items.Length;
        }

        // 使用 Welford 单遍算法在 double 精度下计算全局均值与总体方差，防止灾难性抵消
        int m = 0;
        double mean = 0.0;
        double m2 = 0.0;
        for (int i = 0; i < validCount; i++)
        {
            double x = meanDists[i];
            if (!double.IsFinite(x))
            {
                continue;
            }

            m++;
            double delta = x - mean;
            mean += delta / m;
            double delta2 = x - mean;
            m2 += delta * delta2;
        }

        if (m == 0)
        {
            return new StatisticalOutlierRemovalResult(
                KeepIndices: Array.Empty<int>(),
                RemovedCount: n,
                InvalidCount: invalidCount,
                MeanDistance: 0.0,
                StddevDistance: 0.0,
                Threshold: 0.0,
                ActualK: actualK);
        }

        double variance = Math.Max(0.0, m2 / m);
        double std = Math.Sqrt(variance);

        // 零标准差退化防护：当所有点等距（std ≈ 0）时保留浮点容差，避免误删正常点
        double zeroStdTolerance = std <= 1e-12 * Math.Max(1.0, Math.Abs(mean))
            ? 1e-12 * Math.Max(1.0, Math.Abs(mean))
            : 0.0;
        double threshold = mean + (stddevMul * std) + zeroStdTolerance;

        var keep = new List<int>(capacity: Math.Min(validCount, 4096));
        for (int i = 0; i < validCount; i++)
        {
            double d = meanDists[i];
            if (!double.IsFinite(d))
            {
                continue;
            }

            if (d <= threshold)
            {
                keep.Add(validIndices[i]);
            }
        }

        return new StatisticalOutlierRemovalResult(
            KeepIndices: keep.ToArray(),
            RemovedCount: n - keep.Count,
            InvalidCount: invalidCount,
            MeanDistance: mean,
            StddevDistance: std,
            Threshold: threshold,
            ActualK: actualK);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool TryConvertToStrictInt(object? raw, out int result)
    {
        result = 0;
        if (raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case int i:
                result = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                result = (int)l;
                return true;
            case short s:
                result = s;
                return true;
            case byte b:
                result = b;
                return true;
            case double d when double.IsFinite(d) && d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue:
                result = (int)d;
                return true;
            case float f when float.IsFinite(f) && f == MathF.Truncate(f) && f >= int.MinValue && f <= int.MaxValue:
                result = (int)f;
                return true;
            case string str:
                return int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
            default:
                return false;
        }
    }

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

    private sealed class MaxHeap
    {
        private readonly double[] _items;

        public int Count { get; private set; }
        public ReadOnlySpan<double> Items => _items.AsSpan(0, Count);
        public int Capacity => _items.Length;
        public double MaxValue => Count == 0 ? double.PositiveInfinity : _items[0];

        public MaxHeap(int capacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _items = new double[capacity];
        }

        public void Clear()
        {
            Count = 0;
        }

        public void TryAdd(double value)
        {
            if (Count < _items.Length)
            {
                _items[Count] = value;
                SiftUp(Count);
                Count++;
                return;
            }

            if (value >= _items[0])
            {
                return;
            }

            _items[0] = value;
            SiftDown(0);
        }

        private void SiftUp(int index)
        {
            int i = index;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (_items[parent] >= _items[i])
                {
                    break;
                }

                (_items[parent], _items[i]) = (_items[i], _items[parent]);
                i = parent;
            }
        }

        private void SiftDown(int index)
        {
            int i = index;
            while (true)
            {
                int left = (2 * i) + 1;
                if (left >= Count)
                {
                    return;
                }

                int right = left + 1;
                int largest = left;
                if (right < Count && _items[right] > _items[left])
                {
                    largest = right;
                }

                if (_items[i] >= _items[largest])
                {
                    return;
                }

                (_items[i], _items[largest]) = (_items[largest], _items[i]);
                i = largest;
            }
        }
    }

    private sealed class KdNode
    {
        private readonly int _pointIndex;
        private readonly int _axis;
        private readonly KdNode? _left;
        private readonly KdNode? _right;

        private KdNode(int pointIndex, int axis, KdNode? left, KdNode? right)
        {
            _pointIndex = pointIndex;
            _axis = axis;
            _left = left;
            _right = right;
        }

        public static KdNode Build(Vector3[] points, int count, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var indices = new int[count];
            for (int i = 0; i < count; i++)
            {
                indices[i] = i;
            }

            return Build(points, indices, 0, count, cancellationToken)!;
        }

        public void Search(Vector3[] points, int targetIndex, MaxHeap heap)
        {
            Search(points, points[targetIndex], targetIndex, heap);
        }

        private static KdNode? Build(Vector3[] points, int[] indices, int start, int length, CancellationToken cancellationToken)
        {
            if (length <= 0)
            {
                return null;
            }

            if (length >= 256)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int axis = SelectAxis(points, indices, start, length);
            Array.Sort(indices, start, length, Comparer<int>.Create((a, b) =>
            {
                int compare = Coordinate(points[a], axis).CompareTo(Coordinate(points[b], axis));
                return compare != 0 ? compare : a.CompareTo(b);
            }));

            int mid = start + (length / 2);
            return new KdNode(
                indices[mid],
                axis,
                Build(points, indices, start, mid - start, cancellationToken),
                Build(points, indices, mid + 1, start + length - mid - 1, cancellationToken));
        }

        private static int SelectAxis(Vector3[] points, int[] indices, int start, int length)
        {
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            double maxZ = double.NegativeInfinity;

            for (int i = start; i < start + length; i++)
            {
                var p = points[indices[i]];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }

            double rangeX = maxX - minX;
            double rangeY = maxY - minY;
            double rangeZ = maxZ - minZ;

            if (rangeX >= rangeY && rangeX >= rangeZ)
            {
                return 0;
            }

            return rangeY >= rangeZ ? 1 : 2;
        }

        private void Search(Vector3[] points, Vector3 target, int targetIndex, MaxHeap heap)
        {
            var current = points[_pointIndex];
            double axisDistance = Coordinate(target, _axis) - Coordinate(current, _axis);
            var near = axisDistance <= 0.0 ? _left : _right;
            var far = axisDistance <= 0.0 ? _right : _left;

            near?.Search(points, target, targetIndex, heap);

            if (_pointIndex != targetIndex)
            {
                double dx = (double)current.X - target.X;
                double dy = (double)current.Y - target.Y;
                double dz = (double)current.Z - target.Z;
                double d2 = (dx * dx) + (dy * dy) + (dz * dz);
                if (double.IsFinite(d2))
                {
                    heap.TryAdd(d2);
                }
            }

            double axisDistanceSquared = axisDistance * axisDistance;
            if (heap.Count < heap.Capacity || axisDistanceSquared < heap.MaxValue)
            {
                far?.Search(points, target, targetIndex, heap);
            }
        }

        private static double Coordinate(in Vector3 v, int axis) => axis switch
        {
            0 => v.X,
            1 => v.Y,
            _ => v.Z
        };
    }
}

public readonly record struct StatisticalOutlierRemovalResult(
    int[] KeepIndices,
    int RemovedCount,
    int InvalidCount,
    double MeanDistance,
    double StddevDistance,
    double Threshold,
    int ActualK);
