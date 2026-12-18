// PointSetToolCore.cs
// 零原生 OpenCV P/Invoke 依赖的二维点集几何运算纯托管双精度核心：
// 1. 严格 InvariantCulture + NumberStyles.Float 参数与多格式点集解析，拒绝 null 元素、布尔伪造、千分位字符串与 NaN/±Infinity 坐标
// 2. Merge / Sort / Filter / ConvexHull / BoundingRect 五模式物理隔离校验与执行，非激活模式隐藏脏参数绝不误拦活跃模式
// 3. Distance 排序采用防上下溢范数（double.Hypot + 超大指数半尺度分级键），全排序模式提供 (Primary -> X -> Y -> OriginalIndex) 确定性多级破平局
// 4. 纯托管 IEEE-754 双精度 Andrew 单调链（Monotone Chain）凸包：O(N log N) 二维滑动带近似重合预去重 + 局部锚点叉积 + 尺度自适应共线容差，兼顾亚像素与 1e10+ 大坐标无损精度
// 5. 局部锚点 + Neumaier 补偿求和计算质心与 Shoelace 包络面积，全程双精度轴对齐包围盒杜绝 Int32 截断回绕
// 作者：蘅芜君

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PointSetToolOperation
{
    Merge = 0,
    Sort = 1,
    Filter = 2,
    ConvexHull = 3,
    BoundingRect = 4
}

internal enum PointSetToolSortBy
{
    X = 0,
    Y = 1,
    Distance = 2
}

internal readonly record struct PointSetToolPoint2D(double X, double Y)
{
    public Position ToPosition() => new(X, Y);
}

internal readonly record struct PointSetToolBoundingBox(
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    double Width,
    double Height)
{
    public static PointSetToolBoundingBox Empty => new(0.0, 0.0, 0.0, 0.0, 0.0, 0.0);

    public Dictionary<string, object> ToDictionary() => new()
    {
        { "X", MinX },
        { "Y", MinY },
        { "Width", Width },
        { "Height", Height },
        { "MinX", MinX },
        { "MinY", MinY },
        { "MaxX", MaxX },
        { "MaxY", MaxY }
    };
}

internal readonly record struct PointSetToolParameters(
    PointSetToolOperation Operation,
    string CanonicalOperation,
    PointSetToolSortBy SortBy,
    string CanonicalSortBy,
    double FilterMinX,
    double FilterMinY,
    double FilterMaxX,
    double FilterMaxY);

internal sealed record PointSetToolResult(
    PointSetToolOperation Operation,
    string CanonicalOperation,
    List<Position> Points,
    IReadOnlyList<PointSetToolPoint2D> ExactPoints,
    int Count,
    Position Center,
    PointSetToolBoundingBox BoundingBox,
    double? HullArea);

internal static class PointSetToolCore
{
    public const string DefaultOperation = "Merge";
    public const string DefaultSortBy = "X";
    public const double DefaultFilterMin = -1_000_000_000.0;
    public const double DefaultFilterMax = 1_000_000_000.0;

    public const string SortByRuleReasonCode = "POINT_SET_TOOL_SORT_BY_ONLY_IN_SORT_MODE";
    public const string FilterRangeRuleReasonCode = "POINT_SET_TOOL_FILTER_BOUNDS_ONLY_IN_FILTER_MODE";

    private const double DoubleMachineEpsilon = 2.2204460492503131e-16; // 2^-52
    private const double CoincidentUlpFactor = 16.0;
    private const double CollinearGlobalUlpFactor = 32.0;
    private const double CollinearLocalUlpFactor = 16.0;
    private const double SafeProductComponentThreshold = 1e150;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out PointSetToolParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryResolveOperation(@operator, out var operation, out var canonicalOperation, out error))
        {
            return false;
        }

        var sortBy = PointSetToolSortBy.X;
        var canonicalSortBy = DefaultSortBy;
        if (operation == PointSetToolOperation.Sort &&
            !TryResolveSortBy(@operator, out sortBy, out canonicalSortBy, out error))
        {
            return false;
        }

        var filterMinX = DefaultFilterMin;
        var filterMinY = DefaultFilterMin;
        var filterMaxX = DefaultFilterMax;
        var filterMaxY = DefaultFilterMax;

        if (operation == PointSetToolOperation.Filter)
        {
            if (!TryReadStrictDoubleParam(@operator, "FilterMinX", DefaultFilterMin, out filterMinX, out error) ||
                !TryReadStrictDoubleParam(@operator, "FilterMinY", DefaultFilterMin, out filterMinY, out error) ||
                !TryReadStrictDoubleParam(@operator, "FilterMaxX", DefaultFilterMax, out filterMaxX, out error) ||
                !TryReadStrictDoubleParam(@operator, "FilterMaxY", DefaultFilterMax, out filterMaxY, out error))
            {
                return false;
            }

            if (filterMinX > filterMaxX)
            {
                return Fail("FilterMinX must be less than or equal to FilterMaxX.", out error);
            }

            if (filterMinY > filterMaxY)
            {
                return Fail("FilterMinY must be less than or equal to FilterMaxY.", out error);
            }
        }

        parameters = new PointSetToolParameters(
            operation,
            canonicalOperation,
            sortBy,
            canonicalSortBy,
            filterMinX,
            filterMinY,
            filterMaxX,
            filterMaxY);
        error = string.Empty;
        return true;
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PointSetToolResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = null!;

        if (!TryResolveParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        if (!TryGetInputValue(inputs, "Points1", out var rawPoints1) || IsNullPayload(rawPoints1))
        {
            return Fail("Points1 is required.", out error);
        }

        if (!TryParsePointList(rawPoints1!, "Points1", allowEmpty: false, out var mergedPoints, out error))
        {
            return false;
        }

        if (TryGetInputValue(inputs, "Points2", out var rawPoints2) && !IsNullPayload(rawPoints2))
        {
            if (!TryParsePointList(rawPoints2!, "Points2", allowEmpty: true, out var secondPoints, out error))
            {
                return false;
            }

            if (secondPoints.Count > 0)
            {
                mergedPoints.AddRange(secondPoints);
            }
        }

        return TryExecutePoints(mergedPoints, in parameters, out result, out error);
    }

    public static bool TryExecutePoints(
        IReadOnlyList<PointSetToolPoint2D> inputPoints,
        in PointSetToolParameters parameters,
        out PointSetToolResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(inputPoints);
        result = null!;

        if (inputPoints.Count == 0)
        {
            return Fail("Points1 must contain at least one valid 2D point.", out error);
        }

        for (var i = 0; i < inputPoints.Count; i++)
        {
            var pt = inputPoints[i];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            {
                return Fail($"[NonFiniteCoordinate] Point at index {i} contains non-finite coordinates (NaN or Infinity).", out error);
            }
        }

        List<PointSetToolPoint2D> exactPoints;
        switch (parameters.Operation)
        {
            case PointSetToolOperation.Merge:
                exactPoints = new List<PointSetToolPoint2D>(inputPoints.Count);
                for (var i = 0; i < inputPoints.Count; i++)
                {
                    exactPoints.Add(new PointSetToolPoint2D(
                        NormalizeZero(inputPoints[i].X),
                        NormalizeZero(inputPoints[i].Y)));
                }

                break;

            case PointSetToolOperation.Sort:
                exactPoints = SortPoints(inputPoints, parameters.SortBy);
                break;

            case PointSetToolOperation.Filter:
                exactPoints = FilterPoints(
                    inputPoints,
                    parameters.FilterMinX,
                    parameters.FilterMinY,
                    parameters.FilterMaxX,
                    parameters.FilterMaxY);
                break;

            case PointSetToolOperation.ConvexHull:
                if (!TryBuildConvexHull(inputPoints, out exactPoints, out error))
                {
                    return false;
                }

                break;

            case PointSetToolOperation.BoundingRect:
                if (!TryBuildBoundingRectPoints(inputPoints, out exactPoints, out error))
                {
                    return false;
                }

                break;

            default:
                return Fail("Operation must be Merge, Sort, Filter, ConvexHull, or BoundingRect.", out error);
        }

        if (!TryComputeBoundingBox(exactPoints, out var boundingBox, out error))
        {
            return false;
        }

        if (!TryComputeCentroid(exactPoints, out var center, out error))
        {
            return false;
        }

        double? hullArea = null;
        if (parameters.Operation is PointSetToolOperation.ConvexHull or PointSetToolOperation.BoundingRect)
        {
            if (TryComputePolygonArea(exactPoints, out var directArea, out _))
            {
                hullArea = directArea;
            }
        }
        else if (TryBuildConvexHull(exactPoints, out var hullForArea, out _) &&
                 TryComputePolygonArea(hullForArea, out var derivedArea, out _))
        {
            hullArea = derivedArea;
        }

        var outputPositions = new List<Position>(exactPoints.Count);
        for (var i = 0; i < exactPoints.Count; i++)
        {
            outputPositions.Add(exactPoints[i].ToPosition());
        }

        result = new PointSetToolResult(
            parameters.Operation,
            parameters.CanonicalOperation,
            outputPositions,
            exactPoints,
            outputPositions.Count,
            center,
            boundingBox,
            hullArea);
        error = string.Empty;
        return true;
    }

    public static List<PointSetToolPoint2D> SortPoints(
        IReadOnlyList<PointSetToolPoint2D> points,
        PointSetToolSortBy sortBy)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
        {
            return [];
        }

        var entries = new IndexedSortEntry[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var x = NormalizeZero(points[i].X);
            var y = NormalizeZero(points[i].Y);
            var isScaled = false;
            var distanceKey = 0.0;

            if (sortBy == PointSetToolSortBy.Distance)
            {
                var rawHypot = double.Hypot(x, y);
                if (double.IsFinite(rawHypot))
                {
                    distanceKey = NormalizeZero(rawHypot);
                }
                else
                {
                    isScaled = true;
                    distanceKey = NormalizeZero(double.Hypot(x * 0.5, y * 0.5));
                }
            }

            entries[i] = new IndexedSortEntry(new PointSetToolPoint2D(x, y), i, isScaled, distanceKey);
        }

        Comparison<IndexedSortEntry> comparison = sortBy switch
        {
            PointSetToolSortBy.X => static (a, b) =>
            {
                var cmp = a.Point.X.CompareTo(b.Point.X);
                if (cmp != 0) return cmp;
                cmp = a.Point.Y.CompareTo(b.Point.Y);
                return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            },
            PointSetToolSortBy.Y => static (a, b) =>
            {
                var cmp = a.Point.Y.CompareTo(b.Point.Y);
                if (cmp != 0) return cmp;
                cmp = a.Point.X.CompareTo(b.Point.X);
                return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            },
            PointSetToolSortBy.Distance => static (a, b) =>
            {
                var cmp = a.IsScaledDistance.CompareTo(b.IsScaledDistance);
                if (cmp != 0) return cmp;
                cmp = a.DistanceKey.CompareTo(b.DistanceKey);
                if (cmp != 0) return cmp;
                cmp = a.Point.X.CompareTo(b.Point.X);
                if (cmp != 0) return cmp;
                cmp = a.Point.Y.CompareTo(b.Point.Y);
                return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            },
            _ => throw new ArgumentOutOfRangeException(nameof(sortBy), sortBy, "Unsupported SortBy mode.")
        };

        Array.Sort(entries, comparison);

        var sorted = new List<PointSetToolPoint2D>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            sorted.Add(entries[i].Point);
        }

        return sorted;
    }

    public static List<PointSetToolPoint2D> FilterPoints(
        IReadOnlyList<PointSetToolPoint2D> points,
        double minX,
        double minY,
        double maxX,
        double maxY)
    {
        ArgumentNullException.ThrowIfNull(points);

        var filtered = new List<PointSetToolPoint2D>(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var x = NormalizeZero(points[i].X);
            var y = NormalizeZero(points[i].Y);
            if (x >= minX && x <= maxX && y >= minY && y <= maxY)
            {
                filtered.Add(new PointSetToolPoint2D(x, y));
            }
        }

        return filtered;
    }

    public static bool TryBuildConvexHull(
        IReadOnlyList<PointSetToolPoint2D> points,
        out List<PointSetToolPoint2D> hull,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(points);
        hull = [];
        error = string.Empty;

        if (points.Count == 0)
        {
            return true;
        }

        var globalMaxAbs = 0.0;
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        var indexed = new (PointSetToolPoint2D Point, int OriginalIndex)[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var x = NormalizeZero(points[i].X);
            var y = NormalizeZero(points[i].Y);
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                return Fail($"[NonFiniteCoordinate] Point at index {i} contains non-finite coordinates (NaN or Infinity).", out error);
            }

            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;

            var absMax = Math.Max(Math.Abs(x), Math.Abs(y));
            if (absMax > globalMaxAbs)
            {
                globalMaxAbs = absMax;
            }

            indexed[i] = (new PointSetToolPoint2D(x, y), i);
        }

        if (!double.IsFinite(maxX - minX) || !double.IsFinite(maxY - minY))
        {
            return Fail("Point set coordinate span overflows finite IEEE-754 double range.", out error);
        }

        Array.Sort(indexed, static (a, b) =>
        {
            var cmp = a.Point.X.CompareTo(b.Point.X);
            if (cmp != 0) return cmp;
            cmp = a.Point.Y.CompareTo(b.Point.Y);
            return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        });

        var coincidentTol = CoincidentUlpFactor * DoubleMachineEpsilon * globalMaxAbs;
        var unique = DeduplicateSortedPoints(indexed, coincidentTol);

        if (unique.Count <= 1)
        {
            hull = unique;
            return true;
        }

        if (unique.Count == 2)
        {
            hull = ArePointsCoincident(unique[0], unique[1], coincidentTol)
                ? [unique[0]]
                : unique;
            return true;
        }

        // 全局基线共线快速精确检测：若所有点到首尾极值端点连线的法向偏差均在 IEEE-754 舍入上界内，直接返回首尾双极值端点
        if (AreAllCollinearWithBaseline(unique, globalMaxAbs, coincidentTol))
        {
            hull = ArePointsCoincident(unique[0], unique[^1], coincidentTol)
                ? [unique[0]]
                : [unique[0], unique[^1]];
            return true;
        }

        // Andrew 单调链：下链 + 上链
        var chain = new List<PointSetToolPoint2D>(unique.Count + 1);
        for (var i = 0; i < unique.Count; i++)
        {
            var current = unique[i];
            while (chain.Count >= 2 &&
                   !IsStrictlyCounterClockwise(chain[^2], chain[^1], current, globalMaxAbs))
            {
                chain.RemoveAt(chain.Count - 1);
            }

            chain.Add(current);
        }

        var lowerCount = chain.Count;
        for (var i = unique.Count - 2; i >= 0; i--)
        {
            var current = unique[i];
            while (chain.Count > lowerCount &&
                   !IsStrictlyCounterClockwise(chain[^2], chain[^1], current, globalMaxAbs))
            {
                chain.RemoveAt(chain.Count - 1);
            }

            chain.Add(current);
        }

        // 移除末尾重复的起点
        chain.RemoveAt(chain.Count - 1);

        // 环形接缝清理：消除上下链衔接处的冗余共线内点
        PruneCyclicHullVertices(chain, globalMaxAbs, coincidentTol);

        // 确保起点确定性固定在字典序最小 (MinX, MinY) 顶点
        RotateHullToLexicographicalStart(chain);

        hull = chain;
        return true;
    }

    public static bool TryBuildBoundingRectPoints(
        IReadOnlyList<PointSetToolPoint2D> points,
        out List<PointSetToolPoint2D> corners,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(points);
        corners = [];

        if (!TryComputeBoundingBox(points, out var bbox, out error))
        {
            return false;
        }

        if (bbox.Width <= 0.0 || bbox.Height <= 0.0)
        {
            return true;
        }

        corners =
        [
            new PointSetToolPoint2D(bbox.MinX, bbox.MinY),
            new PointSetToolPoint2D(bbox.MaxX, bbox.MinY),
            new PointSetToolPoint2D(bbox.MaxX, bbox.MaxY),
            new PointSetToolPoint2D(bbox.MinX, bbox.MaxY)
        ];
        return true;
    }

    public static bool TryComputeBoundingBox(
        IReadOnlyList<PointSetToolPoint2D> points,
        out PointSetToolBoundingBox boundingBox,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(points);
        error = string.Empty;

        if (points.Count == 0)
        {
            boundingBox = PointSetToolBoundingBox.Empty;
            return true;
        }

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        for (var i = 0; i < points.Count; i++)
        {
            var x = NormalizeZero(points[i].X);
            var y = NormalizeZero(points[i].Y);
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                boundingBox = PointSetToolBoundingBox.Empty;
                return Fail($"[NonFiniteCoordinate] Point at index {i} contains non-finite coordinates (NaN or Infinity).", out error);
            }

            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        var width = NormalizeZero(maxX - minX);
        var height = NormalizeZero(maxY - minY);
        if (!double.IsFinite(width) || !double.IsFinite(height))
        {
            boundingBox = PointSetToolBoundingBox.Empty;
            return Fail("Point set bounding box span overflows finite IEEE-754 double range.", out error);
        }

        boundingBox = new PointSetToolBoundingBox(
            NormalizeZero(minX),
            NormalizeZero(minY),
            NormalizeZero(maxX),
            NormalizeZero(maxY),
            Math.Max(0.0, width),
            Math.Max(0.0, height));
        return true;
    }

    public static bool TryComputeCentroid(
        IReadOnlyList<PointSetToolPoint2D> points,
        out Position centroid,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(points);
        error = string.Empty;

        if (points.Count == 0)
        {
            centroid = new Position(0.0, 0.0);
            return true;
        }

        if (points.Count == 1)
        {
            centroid = new Position(NormalizeZero(points[0].X), NormalizeZero(points[0].Y));
            return true;
        }

        var anchorX = points[0].X;
        var anchorY = points[0].Y;
        var sumDx = 0.0;
        var compDx = 0.0;
        var sumDy = 0.0;
        var compDy = 0.0;
        var shiftOverflowed = false;

        for (var i = 1; i < points.Count; i++)
        {
            var dx = points[i].X - anchorX;
            var dy = points[i].Y - anchorY;
            if (!double.IsFinite(dx) || !double.IsFinite(dy))
            {
                shiftOverflowed = true;
                break;
            }

            NeumaierAdd(ref sumDx, ref compDx, dx);
            NeumaierAdd(ref sumDy, ref compDy, dy);
        }

        var invCount = 1.0 / points.Count;
        double cx;
        double cy;

        if (!shiftOverflowed)
        {
            var meanDx = (sumDx + compDx) * invCount;
            var meanDy = (sumDy + compDy) * invCount;
            if (double.IsFinite(meanDx) && double.IsFinite(meanDy))
            {
                cx = anchorX + meanDx;
                cy = anchorY + meanDy;
                if (double.IsFinite(cx) && double.IsFinite(cy))
                {
                    centroid = new Position(NormalizeZero(cx), NormalizeZero(cy));
                    return true;
                }
            }
        }

        // 跨越 ±1e308 极端对称区间导致 p_i - p_0 溢出时，回退至预缩放 Neumaier 补偿均值
        var scaledSumX = 0.0;
        var scaledCompX = 0.0;
        var scaledSumY = 0.0;
        var scaledCompY = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            NeumaierAdd(ref scaledSumX, ref scaledCompX, points[i].X * invCount);
            NeumaierAdd(ref scaledSumY, ref scaledCompY, points[i].Y * invCount);
        }

        cx = scaledSumX + scaledCompX;
        cy = scaledSumY + scaledCompY;
        if (!double.IsFinite(cx) || !double.IsFinite(cy))
        {
            centroid = new Position(0.0, 0.0);
            return Fail("Point set centroid calculation overflowed finite IEEE-754 double range.", out error);
        }

        centroid = new Position(NormalizeZero(cx), NormalizeZero(cy));
        return true;
    }

    public static bool TryComputePolygonArea(
        IReadOnlyList<PointSetToolPoint2D> polygon,
        out double area,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        area = 0.0;
        error = string.Empty;

        if (polygon.Count < 3)
        {
            return true;
        }

        // 局部锚点平移 + 二进制指数无损缩放 Shoelace 公式，同时消除 1e10+ 大坐标相消、1e154+ 叉积上溢与 1e-165 下溢
        var anchorX = polygon[0].X;
        var anchorY = polygon[0].Y;
        var maxDelta = 0.0;
        for (var i = 1; i < polygon.Count; i++)
        {
            var dx = Math.Abs(polygon[i].X - anchorX);
            var dy = Math.Abs(polygon[i].Y - anchorY);
            if (!double.IsFinite(dx) || !double.IsFinite(dy))
            {
                return Fail("Point set polygon area overflows finite IEEE-754 double range.", out error);
            }

            maxDelta = Math.Max(maxDelta, Math.Max(dx, dy));
        }

        if (maxDelta == 0.0)
        {
            return true;
        }

        var exp = Math.ILogB(maxDelta);
        var sumTwoArea = 0.0;
        var compTwoArea = 0.0;

        for (var i = 1; i < polygon.Count - 1; i++)
        {
            var dx1 = Math.ScaleB(polygon[i].X - anchorX, -exp);
            var dy1 = Math.ScaleB(polygon[i].Y - anchorY, -exp);
            var dx2 = Math.ScaleB(polygon[i + 1].X - anchorX, -exp);
            var dy2 = Math.ScaleB(polygon[i + 1].Y - anchorY, -exp);
            var cross = (dx1 * dy2) - (dy1 * dx2);

            if (!double.IsFinite(cross))
            {
                return Fail("Point set polygon area overflows finite IEEE-754 double range.", out error);
            }

            NeumaierAdd(ref sumTwoArea, ref compTwoArea, cross);
        }

        var scaledArea = 0.5 * Math.Abs(sumTwoArea + compTwoArea);
        var computedArea = scaledArea == 0.0 ? 0.0 : Math.ScaleB(scaledArea, 2 * exp);
        if (!double.IsFinite(computedArea))
        {
            return Fail("Point set polygon area overflows finite IEEE-754 double range.", out error);
        }

        area = NormalizeZero(computedArea);
        return true;
    }

    public static bool TryParsePointList(
        object raw,
        string portName,
        bool allowEmpty,
        out List<PointSetToolPoint2D> points,
        out string error)
    {
        points = [];
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{portName}' cannot be null.", out error);
        }

        if (raw is string rawText)
        {
            var trimmed = rawText.Trim();
            if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']'))
            {
                return Fail($"Input '{portName}' string must be a valid JSON array of 2D points.", out error);
            }

            try
            {
                using var document = JsonDocument.Parse(trimmed);
                return TryParsePointListFromJsonArray(document.RootElement, portName, allowEmpty, out points, out error);
            }
            catch (JsonException)
            {
                return Fail($"Input '{portName}' contains invalid JSON point array syntax.", out error);
            }
        }

        if (raw is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind != JsonValueKind.Array)
            {
                return Fail($"Input '{portName}' JSON payload must be an array of 2D points.", out error);
            }

            return TryParsePointListFromJsonArray(jsonElement, portName, allowEmpty, out points, out error);
        }

        if (raw is IDictionary || IsKeyValuePairEnumerable(raw.GetType()))
        {
            return Fail($"Input '{portName}' must be a collection of 2D points, not a single dictionary object.", out error);
        }

        if (raw is not IEnumerable enumerable)
        {
            return Fail($"Input '{portName}' must be an enumerable collection of 2D points.", out error);
        }

        var index = 0;
        foreach (var item in enumerable)
        {
            if (IsNullPayload(item))
            {
                return Fail($"Input '{portName}' contains a null element at index {index}.", out error);
            }

            if (!TryParsePointStrict(item!, $"{portName}[{index}]", out var parsed, out error))
            {
                return false;
            }

            points.Add(parsed);
            index++;
        }

        if (!allowEmpty && points.Count == 0)
        {
            return Fail($"Input '{portName}' must contain at least one valid 2D point.", out error);
        }

        return true;
    }

    public static bool TryParsePointStrict(
        object raw,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"'{sourceLabel}' cannot be null.", out error);
        }

        switch (raw)
        {
            case PointSetToolPoint2D exact:
                return ValidateFinitePoint(exact.X, exact.Y, sourceLabel, out point, out error);

            case Position position:
                return ValidateFinitePoint(position.X, position.Y, sourceLabel, out point, out error);

            case Point cvPoint:
                point = new PointSetToolPoint2D(cvPoint.X, cvPoint.Y);
                return true;

            case Point2f cvPoint2f:
                return ValidateFinitePoint(cvPoint2f.X, cvPoint2f.Y, sourceLabel, out point, out error);

            case Point2d cvPoint2d:
                return ValidateFinitePoint(cvPoint2d.X, cvPoint2d.Y, sourceLabel, out point, out error);

            case Vector2 vec2:
                return ValidateFinitePoint(vec2.X, vec2.Y, sourceLabel, out point, out error);

            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParsePointJsonObject(jsonElement, sourceLabel, out point, out error),
                    JsonValueKind.Array => TryParsePointJsonArray(jsonElement, sourceLabel, out point, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), sourceLabel, out point, out error),
                    _ => Fail($"'{sourceLabel}' JSON element must be an {{X,Y}} object or [x,y] pair.", out error)
                };

            case string pointText:
                return TryParsePointString(pointText, sourceLabel, out point, out error);

            case ITuple tuple:
                if (tuple.Length != 2 || IsNullPayload(tuple[0]) || IsNullPayload(tuple[1]))
                {
                    return Fail($"'{sourceLabel}' tuple must contain exactly 2 non-null numeric coordinates.", out error);
                }

                return TryBuildCoordinatePair(tuple[0]!, tuple[1]!, sourceLabel, out point, out error);
        }

        if (TryExtractNormalizedMap(raw, sourceLabel, out var map, out var mapError))
        {
            if (!string.IsNullOrEmpty(mapError))
            {
                return Fail(mapError, out error);
            }

            return TryParsePointMap(map, sourceLabel, out point, out error);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        if (raw is IList list)
        {
            if (list.Count != 2 || IsNullPayload(list[0]) || IsNullPayload(list[1]))
            {
                return Fail($"'{sourceLabel}' coordinate array must contain exactly 2 non-null numeric values.", out error);
            }

            return TryBuildCoordinatePair(list[0]!, list[1]!, sourceLabel, out point, out error);
        }

        if (TryParseReflectivePointObject(raw, sourceLabel, out point, out error))
        {
            return true;
        }

        if (string.IsNullOrEmpty(error))
        {
            error = $"'{sourceLabel}' is not a supported 2D point format.";
        }

        return false;
    }

    private static List<PointSetToolPoint2D> DeduplicateSortedPoints(
        (PointSetToolPoint2D Point, int OriginalIndex)[] sortedByXY,
        double coincidentTol)
    {
        var unique = new List<PointSetToolPoint2D>(sortedByXY.Length);
        if (sortedByXY.Length == 0)
        {
            return unique;
        }

        if (coincidentTol <= 0.0)
        {
            unique.Add(sortedByXY[0].Point);
            for (var i = 1; i < sortedByXY.Length; i++)
            {
                var pt = sortedByXY[i].Point;
                if (pt.X != unique[^1].X || pt.Y != unique[^1].Y)
                {
                    unique.Add(pt);
                }
            }

            return unique;
        }

        // O(N log N) 二维滑动带去重：
        // 按 X 升序推进窗口 [candidate.X - tol, candidate.X]，并在平衡树中按 Y 范围 [candidate.Y - tol, candidate.Y + tol] 检索；
        // 由于窗口内已保留点两两距离 > tol，在宽 tol、高 2*tol 的矩形带内至多存在 6 个候选邻居，单次查询严格 O(log W)。
        var activeQueue = new Queue<ActiveWindowEntry>();
        var activeByY = new SortedSet<ActiveWindowEntry>(ActiveWindowYComparer.Instance);

        for (var i = 0; i < sortedByXY.Length; i++)
        {
            var candidate = sortedByXY[i].Point;
            while (activeQueue.Count > 0 && (candidate.X - activeQueue.Peek().Point.X) > coincidentTol)
            {
                activeByY.Remove(activeQueue.Dequeue());
            }

            var lowerBound = new ActiveWindowEntry(
                new PointSetToolPoint2D(double.NegativeInfinity, candidate.Y - coincidentTol),
                int.MinValue);
            var upperBound = new ActiveWindowEntry(
                new PointSetToolPoint2D(double.PositiveInfinity, candidate.Y + coincidentTol),
                int.MaxValue);

            var isDuplicate = false;
            foreach (var neighbor in activeByY.GetViewBetween(lowerBound, upperBound))
            {
                if (ArePointsCoincident(neighbor.Point, candidate, coincidentTol))
                {
                    isDuplicate = true;
                    break;
                }
            }

            if (isDuplicate)
            {
                continue;
            }

            var accepted = new ActiveWindowEntry(candidate, unique.Count);
            unique.Add(candidate);
            activeQueue.Enqueue(accepted);
            activeByY.Add(accepted);
        }

        return unique;
    }

    private static bool TryParsePointListFromJsonArray(
        JsonElement arrayElement,
        string portName,
        bool allowEmpty,
        out List<PointSetToolPoint2D> points,
        out string error)
    {
        points = new List<PointSetToolPoint2D>(arrayElement.GetArrayLength());
        error = string.Empty;

        var index = 0;
        foreach (var element in arrayElement.EnumerateArray())
        {
            if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return Fail($"Input '{portName}' contains a null element at index {index}.", out error);
            }

            if (!TryParsePointStrict(element, $"{portName}[{index}]", out var parsed, out error))
            {
                return false;
            }

            points.Add(parsed);
            index++;
        }

        if (!allowEmpty && points.Count == 0)
        {
            return Fail($"Input '{portName}' must contain at least one valid 2D point.", out error);
        }

        return true;
    }

    private static bool ArePointsCoincident(
        PointSetToolPoint2D a,
        PointSetToolPoint2D b,
        double tolerance)
    {
        if (a.X == b.X && a.Y == b.Y)
        {
            return true;
        }

        var dx = Math.Abs(b.X - a.X);
        var dy = Math.Abs(b.Y - a.Y);
        if (dx > tolerance || dy > tolerance)
        {
            return false;
        }

        return double.Hypot(dx, dy) <= tolerance;
    }

    private static bool AreAllCollinearWithBaseline(
        IReadOnlyList<PointSetToolPoint2D> sortedUnique,
        double globalMaxAbs,
        double coincidentTol)
    {
        var first = sortedUnique[0];
        var last = sortedUnique[^1];
        var baseX = last.X - first.X;
        var baseY = last.Y - first.Y;
        var baseLen = double.Hypot(baseX, baseY);
        if (baseLen <= coincidentTol)
        {
            return true;
        }

        for (var i = 1; i < sortedUnique.Count - 1; i++)
        {
            if (TryComputeScaledTurn(first, sortedUnique[i], last, globalMaxAbs, out var absCross, out var tol) &&
                absCross > tol)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsStrictlyCounterClockwise(
        PointSetToolPoint2D a,
        PointSetToolPoint2D b,
        PointSetToolPoint2D c,
        double globalMaxAbs)
    {
        var abX = b.X - a.X;
        var abY = b.Y - a.Y;
        var acX = c.X - a.X;
        var acY = c.Y - a.Y;

        var maxDelta = Math.Max(
            Math.Max(Math.Abs(abX), Math.Abs(abY)),
            Math.Max(Math.Abs(acX), Math.Abs(acY)));
        if (maxDelta == 0.0)
        {
            return false;
        }

        var scaleBase = Math.Max(maxDelta, globalMaxAbs);
        var exp = Math.ILogB(scaleBase);
        abX = Math.ScaleB(abX, -exp);
        abY = Math.ScaleB(abY, -exp);
        acX = Math.ScaleB(acX, -exp);
        acY = Math.ScaleB(acY, -exp);
        var scaledGlobalMax = Math.ScaleB(globalMaxAbs, -exp);

        var cross = (abX * acY) - (abY * acX);
        if (cross <= 0.0)
        {
            return false;
        }

        var lenAb = double.Hypot(abX, abY);
        var lenAc = double.Hypot(acX, acY);
        var tol = DoubleMachineEpsilon * (
            (CollinearGlobalUlpFactor * scaledGlobalMax * Math.Max(lenAb, lenAc)) +
            (CollinearLocalUlpFactor * lenAb * lenAc));

        return cross > tol;
    }

    private static bool TryComputeScaledTurn(
        PointSetToolPoint2D a,
        PointSetToolPoint2D b,
        PointSetToolPoint2D c,
        double globalMaxAbs,
        out double absCross,
        out double tolerance)
    {
        var abX = b.X - a.X;
        var abY = b.Y - a.Y;
        var acX = c.X - a.X;
        var acY = c.Y - a.Y;

        var maxDelta = Math.Max(
            Math.Max(Math.Abs(abX), Math.Abs(abY)),
            Math.Max(Math.Abs(acX), Math.Abs(acY)));
        if (maxDelta == 0.0)
        {
            absCross = 0.0;
            tolerance = 0.0;
            return true;
        }

        var scaleBase = Math.Max(maxDelta, globalMaxAbs);
        var exp = Math.ILogB(scaleBase);
        abX = Math.ScaleB(abX, -exp);
        abY = Math.ScaleB(abY, -exp);
        acX = Math.ScaleB(acX, -exp);
        acY = Math.ScaleB(acY, -exp);
        var scaledGlobalMax = Math.ScaleB(globalMaxAbs, -exp);

        absCross = Math.Abs((abX * acY) - (abY * acX));
        var lenAb = double.Hypot(abX, abY);
        var lenAc = double.Hypot(acX, acY);
        tolerance = DoubleMachineEpsilon * (
            (CollinearGlobalUlpFactor * scaledGlobalMax * Math.Max(lenAb, lenAc)) +
            (CollinearLocalUlpFactor * lenAb * lenAc));
        return true;
    }

    private static void PruneCyclicHullVertices(
        List<PointSetToolPoint2D> chain,
        double globalMaxAbs,
        double coincidentTol)
    {
        var changed = true;
        while (changed && chain.Count >= 2)
        {
            changed = false;

            for (var i = chain.Count - 1; i >= 0 && chain.Count >= 2; i--)
            {
                var prevIndex = (i - 1 + chain.Count) % chain.Count;
                if (ArePointsCoincident(chain[prevIndex], chain[i], coincidentTol))
                {
                    var removeIndex = i == 0 ? prevIndex : i;
                    chain.RemoveAt(removeIndex);
                    changed = true;
                    break;
                }
            }

            if (changed || chain.Count < 3)
            {
                continue;
            }

            for (var i = 0; i < chain.Count && chain.Count >= 3; i++)
            {
                var prev = chain[(i - 1 + chain.Count) % chain.Count];
                var curr = chain[i];
                var next = chain[(i + 1) % chain.Count];
                if (!IsStrictlyCounterClockwise(prev, curr, next, globalMaxAbs))
                {
                    chain.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
    }

    private static void RotateHullToLexicographicalStart(List<PointSetToolPoint2D> chain)
    {
        if (chain.Count <= 1)
        {
            return;
        }

        var bestIndex = 0;
        for (var i = 1; i < chain.Count; i++)
        {
            var cmp = chain[i].X.CompareTo(chain[bestIndex].X);
            if (cmp < 0 || (cmp == 0 && chain[i].Y.CompareTo(chain[bestIndex].Y) < 0))
            {
                bestIndex = i;
            }
        }

        if (bestIndex == 0)
        {
            return;
        }

        var rotated = new PointSetToolPoint2D[chain.Count];
        for (var i = 0; i < chain.Count; i++)
        {
            rotated[i] = chain[(bestIndex + i) % chain.Count];
        }

        chain.Clear();
        chain.AddRange(rotated);
    }

    private static bool TryResolveOperation(
        Operator @operator,
        out PointSetToolOperation operation,
        out string canonicalOperation,
        out string error)
    {
        operation = PointSetToolOperation.Merge;
        canonicalOperation = DefaultOperation;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, "Operation", out var raw, out var lookupError))
        {
            return string.IsNullOrEmpty(lookupError) || Fail(lookupError, out error);
        }

        if (IsNullPayload(raw))
        {
            return true;
        }

        if (!TryExtractEnumToken(raw!, out var token))
        {
            return Fail("Operation must be Merge, Sort, Filter, ConvexHull, or BoundingRect.", out error);
        }

        if (token.Equals("Merge", StringComparison.OrdinalIgnoreCase))
        {
            operation = PointSetToolOperation.Merge;
            canonicalOperation = "Merge";
            return true;
        }

        if (token.Equals("Sort", StringComparison.OrdinalIgnoreCase))
        {
            operation = PointSetToolOperation.Sort;
            canonicalOperation = "Sort";
            return true;
        }

        if (token.Equals("Filter", StringComparison.OrdinalIgnoreCase))
        {
            operation = PointSetToolOperation.Filter;
            canonicalOperation = "Filter";
            return true;
        }

        if (token.Equals("ConvexHull", StringComparison.OrdinalIgnoreCase))
        {
            operation = PointSetToolOperation.ConvexHull;
            canonicalOperation = "ConvexHull";
            return true;
        }

        if (token.Equals("BoundingRect", StringComparison.OrdinalIgnoreCase))
        {
            operation = PointSetToolOperation.BoundingRect;
            canonicalOperation = "BoundingRect";
            return true;
        }

        return Fail("Operation must be Merge, Sort, Filter, ConvexHull, or BoundingRect.", out error);
    }

    private static bool TryResolveSortBy(
        Operator @operator,
        out PointSetToolSortBy sortBy,
        out string canonicalSortBy,
        out string error)
    {
        sortBy = PointSetToolSortBy.X;
        canonicalSortBy = DefaultSortBy;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, "SortBy", out var raw, out var lookupError))
        {
            return string.IsNullOrEmpty(lookupError) || Fail(lookupError, out error);
        }

        if (IsNullPayload(raw))
        {
            return true;
        }

        if (!TryExtractEnumToken(raw!, out var token))
        {
            return Fail("SortBy must be X, Y, or Distance.", out error);
        }

        if (token.Equals("X", StringComparison.OrdinalIgnoreCase))
        {
            sortBy = PointSetToolSortBy.X;
            canonicalSortBy = "X";
            return true;
        }

        if (token.Equals("Y", StringComparison.OrdinalIgnoreCase))
        {
            sortBy = PointSetToolSortBy.Y;
            canonicalSortBy = "Y";
            return true;
        }

        if (token.Equals("Distance", StringComparison.OrdinalIgnoreCase))
        {
            sortBy = PointSetToolSortBy.Distance;
            canonicalSortBy = "Distance";
            return true;
        }

        return Fail("SortBy must be X, Y, or Distance.", out error);
    }

    private static bool TryExtractEnumToken(object raw, out string token)
    {
        token = string.Empty;
        switch (raw)
        {
            case string str:
                token = str.Trim();
                return token.Length > 0;

            case JsonElement { ValueKind: JsonValueKind.String } je:
                token = (je.GetString() ?? string.Empty).Trim();
                return token.Length > 0;

            case PointSetToolOperation opEnum:
                token = opEnum.ToString();
                return true;

            case PointSetToolSortBy sortEnum:
                token = sortEnum.ToString();
                return true;

            default:
                return false;
        }
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string name,
        double defaultValue,
        out double value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            return string.IsNullOrEmpty(lookupError) || Fail(lookupError, out error);
        }

        if (IsNullPayload(raw))
        {
            return true;
        }

        if (!TryParseCoordinateComponent(raw!, out var parsed, out var isNonFinite))
        {
            return Fail(
                isNonFinite
                    ? $"Parameter '{name}' must be a finite number."
                    : $"Parameter '{name}' must be a valid finite number (InvariantCulture, no thousands separators or booleans).",
                out error);
        }

        value = NormalizeZero(parsed);
        return true;
    }

    private static bool TryGetExplicitParameterValue(
        Operator @operator,
        string name,
        out object? value,
        out string error)
    {
        value = null;
        error = string.Empty;
        Parameter? matched = null;

        foreach (var parameter in @operator.Parameters)
        {
            if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (matched is not null)
                {
                    error = $"Operator contains duplicate parameter '{name}'.";
                    return false;
                }

                matched = parameter;
            }
        }

        if (matched is null)
        {
            return false;
        }

        value = matched.Value;
        return true;
    }

    private static bool TryGetInputValue(
        IReadOnlyDictionary<string, object>? inputs,
        string key,
        out object? value)
    {
        if (inputs is null)
        {
            value = null;
            return false;
        }

        if (inputs.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in inputs)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool ValidateFinitePoint(
        double x,
        double y,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            point = default;
            return Fail($"[NonFiniteCoordinate] '{sourceLabel}' contains non-finite coordinates (NaN or Infinity).", out error);
        }

        point = new PointSetToolPoint2D(NormalizeZero(x), NormalizeZero(y));
        error = string.Empty;
        return true;
    }

    private static bool TryBuildCoordinatePair(
        object rawX,
        object rawY,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        var okX = TryParseCoordinateComponent(rawX, out var x, out var nfX);
        var okY = TryParseCoordinateComponent(rawY, out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[NonFiniteCoordinate] '{sourceLabel}' contains non-finite coordinates (NaN or Infinity)."
                    : $"'{sourceLabel}' contains non-numeric coordinate values.",
                out error);
        }

        point = new PointSetToolPoint2D(NormalizeZero(x), NormalizeZero(y));
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointJsonObject(
        JsonElement element,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in element.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name))
            {
                return Fail($"'{sourceLabel}' JSON object contains an empty property name.", out error);
            }

            if (!map.TryAdd(prop.Name, prop.Value))
            {
                return Fail($"'{sourceLabel}' JSON object contains duplicate case-colliding key '{prop.Name}'.", out error);
            }
        }

        return TryParsePointMap(map, sourceLabel, out point, out error);
    }

    private static bool TryParsePointJsonArray(
        JsonElement element,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        if (element.GetArrayLength() != 2)
        {
            return Fail($"'{sourceLabel}' JSON coordinate array must contain exactly 2 elements.", out error);
        }

        return TryBuildCoordinatePair(element[0], element[1], sourceLabel, out point, out error);
    }

    private static bool TryParsePointString(
        string? text,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail($"'{sourceLabel}' cannot be an empty coordinate string.", out error);
        }

        var trimmed = text.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return TryParsePointStrict(doc.RootElement, sourceLabel, out point, out error);
            }
            catch (JsonException)
            {
                return Fail($"'{sourceLabel}' contains invalid JSON point syntax.", out error);
            }
        }

        if (trimmed.StartsWith('(') && trimmed.EndsWith(')') && trimmed.Length >= 5)
        {
            trimmed = trimmed[1..^1].Trim();
        }

        var parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || string.IsNullOrEmpty(parts[0]) || string.IsNullOrEmpty(parts[1]))
        {
            return Fail($"'{sourceLabel}' string must be formatted as 'x, y' or valid JSON.", out error);
        }

        return TryBuildCoordinatePair(parts[0], parts[1], sourceLabel, out point, out error);
    }

    private static bool TryParsePointMap(
        IReadOnlyDictionary<string, object?> map,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        if (!map.TryGetValue("X", out var rawX) || IsNullPayload(rawX) ||
            !map.TryGetValue("Y", out var rawY) || IsNullPayload(rawY))
        {
            return Fail($"'{sourceLabel}' dictionary must provide non-null 'X' and 'Y' coordinates.", out error);
        }

        return TryBuildCoordinatePair(rawX!, rawY!, sourceLabel, out point, out error);
    }

    private static bool TryExtractNormalizedMap(
        object raw,
        string sourceLabel,
        out Dictionary<string, object?> normalized,
        out string error)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        switch (raw)
        {
            case IEnumerable<KeyValuePair<string, object?>> pNullable:
                return TryPopulateMap(pNullable, sourceLabel, normalized, out error);
            case IEnumerable<KeyValuePair<string, double>> pDouble:
                return TryPopulateMap(pDouble, sourceLabel, normalized, out error);
            case IEnumerable<KeyValuePair<string, float>> pFloat:
                return TryPopulateMap(pFloat, sourceLabel, normalized, out error);
            case IEnumerable<KeyValuePair<string, int>> pInt:
                return TryPopulateMap(pInt, sourceLabel, normalized, out error);
            case IEnumerable<KeyValuePair<string, long>> pLong:
                return TryPopulateMap(pLong, sourceLabel, normalized, out error);
            case IEnumerable<KeyValuePair<string, decimal>> pDecimal:
                return TryPopulateMap(pDecimal, sourceLabel, normalized, out error);
            case IDictionary legacyDict:
                foreach (DictionaryEntry entry in legacyDict)
                {
                    if (entry.Key is null)
                    {
                        error = $"'{sourceLabel}' dictionary contains a null key.";
                        return false;
                    }

                    var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        error = $"'{sourceLabel}' dictionary contains an empty key.";
                        return false;
                    }

                    if (!normalized.TryAdd(key, entry.Value))
                    {
                        error = $"'{sourceLabel}' dictionary contains duplicate case-colliding key '{key}'.";
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static bool TryPopulateMap<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> pairs,
        string sourceLabel,
        Dictionary<string, object?> normalized,
        out string error)
    {
        error = string.Empty;
        foreach (var kvp in pairs)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key))
            {
                error = $"'{sourceLabel}' dictionary contains an empty key.";
                return false;
            }

            if (!normalized.TryAdd(kvp.Key, kvp.Value))
            {
                error = $"'{sourceLabel}' dictionary contains duplicate case-colliding key '{kvp.Key}'.";
                return false;
            }
        }

        return true;
    }

    private static bool TryParseReflectivePointObject(
        object raw,
        string sourceLabel,
        out PointSetToolPoint2D point,
        out string error)
    {
        point = default;
        error = string.Empty;

        var type = raw.GetType();
        if (type.IsPrimitive || type.IsEnum || raw is decimal or IEnumerable)
        {
            return false;
        }

        PropertyInfo? propX = null;
        PropertyInfo? propY = null;
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0 || !prop.CanRead)
            {
                continue;
            }

            if (prop.Name.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                if (propX is not null)
                {
                    return Fail($"'{sourceLabel}' object defines ambiguous case-colliding 'X' properties.", out error);
                }

                propX = prop;
            }
            else if (prop.Name.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                if (propY is not null)
                {
                    return Fail($"'{sourceLabel}' object defines ambiguous case-colliding 'Y' properties.", out error);
                }

                propY = prop;
            }
        }

        if (propX is null || propY is null)
        {
            return false;
        }

        var rawX = propX.GetValue(raw);
        var rawY = propY.GetValue(raw);
        if (IsNullPayload(rawX) || IsNullPayload(rawY))
        {
            return Fail($"'{sourceLabel}' object properties 'X' and 'Y' must be non-null.", out error);
        }

        return TryBuildCoordinatePair(rawX!, rawY!, sourceLabel, out point, out error);
    }

    private static bool IsKeyValuePairEnumerable(Type type)
    {
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType &&
                iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                var itemType = iface.GetGenericArguments()[0];
                if (itemType.IsGenericType &&
                    itemType.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseCoordinateComponent(
        object raw,
        out double value,
        out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;

        switch (raw)
        {
            case bool:
                return false;

            case double d:
                isNonFinite = !double.IsFinite(d);
                if (isNonFinite) return false;
                value = NormalizeZero(d);
                return true;

            case float f:
                isNonFinite = !float.IsFinite(f);
                if (isNonFinite) return false;
                value = NormalizeZero(f);
                return true;

            case int i:
                value = i;
                return true;

            case long l:
                value = l;
                return true;

            case short s:
                value = s;
                return true;

            case byte b:
                value = b;
                return true;

            case sbyte sb:
                value = sb;
                return true;

            case ushort us:
                value = us;
                return true;

            case uint ui:
                value = ui;
                return true;

            case ulong ul:
                value = ul;
                return true;

            case decimal dec:
                value = NormalizeZero((double)dec);
                return true;

            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Number => jsonElement.TryGetDouble(out var jd) &&
                                            (!(isNonFinite = !double.IsFinite(jd))) &&
                                            ((value = NormalizeZero(jd)) == value),
                    JsonValueKind.String => TryParseStrictDoubleText(jsonElement.GetString(), out value, out isNonFinite),
                    _ => false
                };

            case string text:
                return TryParseStrictDoubleText(text, out value, out isNonFinite);

            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleText(
        string? text,
        out double value,
        out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Equals("NaN", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("+Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("-Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("∞", StringComparison.Ordinal) ||
            trimmed.Equals("+∞", StringComparison.Ordinal) ||
            trimmed.Equals("-∞", StringComparison.Ordinal))
        {
            isNonFinite = true;
            return false;
        }

        if (!double.TryParse(
                trimmed,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed))
        {
            return false;
        }

        if (!double.IsFinite(parsed))
        {
            isNonFinite = true;
            return false;
        }

        value = NormalizeZero(parsed);
        return true;
    }

    private static void NeumaierAdd(ref double sum, ref double compensation, double term)
    {
        var t = sum + term;
        if (Math.Abs(sum) >= Math.Abs(term))
        {
            compensation += (sum - t) + term;
        }
        else
        {
            compensation += (term - t) + sum;
        }

        sum = t;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double NormalizeZero(double value) =>
        value == 0.0 ? 0.0 : value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private readonly record struct IndexedSortEntry(
        PointSetToolPoint2D Point,
        int OriginalIndex,
        bool IsScaledDistance,
        double DistanceKey);

    private readonly record struct ActiveWindowEntry(
        PointSetToolPoint2D Point,
        int AcceptedOrder);

    private sealed class ActiveWindowYComparer : IComparer<ActiveWindowEntry>
    {
        public static readonly ActiveWindowYComparer Instance = new();

        public int Compare(ActiveWindowEntry x, ActiveWindowEntry y)
        {
            var cmp = x.Point.Y.CompareTo(y.Point.Y);
            if (cmp != 0) return cmp;
            cmp = x.Point.X.CompareTo(y.Point.X);
            return cmp != 0 ? cmp : x.AcceptedOrder.CompareTo(y.AcceptedOrder);
        }
    }
}
