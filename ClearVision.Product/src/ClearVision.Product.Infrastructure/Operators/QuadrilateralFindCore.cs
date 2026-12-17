// QuadrilateralFindCore.cs
// 四边形查找算子纯托管参数解析、简单/凸四边形拓扑校验、确定性顶点排序、亚像素安全窗口与图像契约核心（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct QuadrilateralVertex2D(double X, double Y);

internal readonly record struct QuadrilateralFindParameters(
    int MinArea,
    int MaxArea,
    double ApproxEpsilon,
    bool ConvexOnly);

internal readonly record struct ValidatedQuadrilateral(
    QuadrilateralVertex2D[] Vertices,
    QuadrilateralVertex2D[] OrderedVertices,
    double PolygonArea,
    QuadrilateralVertex2D Centroid,
    bool UsedSubpixelRefinement);

internal static class QuadrilateralFindCore
{
    public const int DefaultMinArea = 100;
    public const int DefaultMaxArea = 10_000_000;
    public const int MaxAllowedArea = 100_000_000;

    public const double DefaultApproxEpsilon = 0.02;
    public const double MinApproxEpsilon = 0.0001;
    public const double MaxApproxEpsilon = 1000.0;

    public const bool DefaultConvexOnly = false;

    public const int DefaultSubPixHalfWin = 5;
    public const int SafeDrawCoordinateLimit = 16_384;

    public const double MinEdgeLengthPx = 1.0;
    public const double MinPolygonAreaPx2 = 0.5;
    public const double VertexOrderYTolerancePx = 0.5;

    private const double MinTurnSinEpsilon = 1e-3;
    private const double OppositeEdgeClearanceFactor = 1e-2;
    private const double MinOppositeEdgeClearancePx = 1e-3;
    private const double CrossSignEpsilon = 1e-12;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out QuadrilateralFindParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictIntParam(@operator, "MinArea", DefaultMinArea, out var minArea) ||
            minArea < 0 || minArea > MaxAllowedArea)
        {
            return Fail($"MinArea must be a finite integer in [0, {MaxAllowedArea}].", out error);
        }

        if (!TryReadStrictIntParam(@operator, "MaxArea", DefaultMaxArea, out var maxArea) ||
            maxArea <= 0 || maxArea > MaxAllowedArea)
        {
            return Fail($"MaxArea must be a finite integer in [1, {MaxAllowedArea}].", out error);
        }

        if (minArea > maxArea)
        {
            return Fail("MinArea cannot be greater than MaxArea.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "ApproxEpsilon", DefaultApproxEpsilon, out var approxEpsilon) ||
            approxEpsilon < MinApproxEpsilon || approxEpsilon > MaxApproxEpsilon)
        {
            return Fail("ApproxEpsilon must be a finite number in [0.0001, 1000.0].", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "ConvexOnly", DefaultConvexOnly, out var convexOnly))
        {
            return Fail("ConvexOnly must be a valid boolean value (true or false).", out error);
        }

        parameters = new QuadrilateralFindParameters(minArea, maxArea, approxEpsilon, convexOnly);
        error = string.Empty;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        bool hasNonFiniteFloat,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            return Fail(
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count {channels}. Expected 1, 3, or 4 channels.",
                out error);
        }

        if (depthName is not ("CV_8U" or "CV_16U" or "CV_32F"))
        {
            return Fail(
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depthName ?? "Unknown"}'. Expected CV_8U, CV_16U, or CV_32F.",
                out error);
        }

        if (depthName == "CV_32F" && hasNonFiniteFloat)
        {
            return Fail(
                "IMAGE_NONFINITE_INPUT: Input image contains non-finite floating-point pixel values (NaN or Infinity).",
                out error);
        }

        error = string.Empty;
        return true;
    }

    public static bool IsAreaInRange(double area, int minArea, int maxArea) =>
        double.IsFinite(area) && area >= minArea && area <= maxArea;

    public static bool TryComputeApproxEpsilon(double perimeter, double approxEpsilon, out double epsilon)
    {
        epsilon = 0.0;
        if (!double.IsFinite(perimeter) || perimeter <= 0.0 ||
            !double.IsFinite(approxEpsilon) || approxEpsilon < MinApproxEpsilon || approxEpsilon > MaxApproxEpsilon)
        {
            return false;
        }

        epsilon = approxEpsilon <= 1.0 ? perimeter * approxEpsilon : approxEpsilon;
        return double.IsFinite(epsilon) && epsilon > 0.0;
    }

    public static double ComputeSignedArea(IReadOnlyList<QuadrilateralVertex2D> polygon)
    {
        if (polygon is null || polygon.Count < 3)
        {
            return 0.0;
        }

        double twiceArea = 0.0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var current = polygon[i];
            var next = polygon[(i + 1) % polygon.Count];
            twiceArea += (current.X * next.Y) - (next.X * current.Y);
        }

        return CanonicalizeZero(twiceArea * 0.5);
    }

    public static bool TryComputePolygonCentroid(
        IReadOnlyList<QuadrilateralVertex2D> polygon,
        out QuadrilateralVertex2D centroid)
    {
        centroid = default;
        if (polygon is null || polygon.Count < 3)
        {
            return false;
        }

        double twiceArea = 0.0;
        double cxAccum = 0.0;
        double cyAccum = 0.0;

        for (var i = 0; i < polygon.Count; i++)
        {
            var curr = polygon[i];
            var next = polygon[(i + 1) % polygon.Count];
            if (!double.IsFinite(curr.X) || !double.IsFinite(curr.Y) ||
                !double.IsFinite(next.X) || !double.IsFinite(next.Y))
            {
                return false;
            }

            var cross = (curr.X * next.Y) - (next.X * curr.Y);
            twiceArea += cross;
            cxAccum += (curr.X + next.X) * cross;
            cyAccum += (curr.Y + next.Y) * cross;
        }

        if (!double.IsFinite(twiceArea) || Math.Abs(twiceArea) < 2.0 * MinPolygonAreaPx2)
        {
            return false;
        }

        var invFactor = 1.0 / (3.0 * twiceArea);
        var cx = CanonicalizeZero(cxAccum * invFactor);
        var cy = CanonicalizeZero(cyAccum * invFactor);
        if (!double.IsFinite(cx) || !double.IsFinite(cy))
        {
            return false;
        }

        centroid = new QuadrilateralVertex2D(cx, cy);
        return true;
    }

    /// <summary>
    /// 在严格保持简单多边形原有周界连接拓扑的前提下（绝不使用质心极角重排或上下二分法打乱 45° 菱形/凹四边形连接关系），
    /// 将环绕方向统一为图像坐标系顺时针（SignedArea &gt; 0，即 TL -&gt; TR -&gt; BR -&gt; BL），
    /// 再在顶部最小 Y 亚像素容差带内选取最小 X（并列时取最小 Y）作为确定性起点 TL。
    /// </summary>
    public static QuadrilateralVertex2D[] OrderVertices(
        IReadOnlyList<QuadrilateralVertex2D> vertices,
        double yTolerancePx = VertexOrderYTolerancePx)
    {
        if (vertices is null)
        {
            return [];
        }

        var ordered = new QuadrilateralVertex2D[vertices.Count];
        for (var i = 0; i < vertices.Count; i++)
        {
            ordered[i] = CanonicalizeVertex(vertices[i]);
        }

        if (ordered.Length != 4 || ordered.Any(v => !double.IsFinite(v.X) || !double.IsFinite(v.Y)))
        {
            return ordered;
        }

        if (ComputeSignedArea(ordered) < 0.0)
        {
            Array.Reverse(ordered);
        }

        var startIndex = SelectDeterministicStartIndex(ordered, yTolerancePx);
        if (startIndex == 0)
        {
            return ordered;
        }

        var rotated = new QuadrilateralVertex2D[4];
        for (var offset = 0; offset < 4; offset++)
        {
            rotated[offset] = ordered[(startIndex + offset) % 4];
        }

        return rotated;
    }

    /// <summary>
    /// 校验并排序四顶点轮廓：
    /// 1) 4 个顶点全部有限，4 条边及 2 条对角线长度均 &gt;= minEdgeLengthPx；
    /// 2) 保持原周界拓扑将有向面积归一化为正（&gt;= MinPolygonAreaPx2）；
    /// 3) 4 个顶角处相邻有向边转向叉积绝对值均严格大于共线/折返阈值（剔除三点 180° 共线伪四边形与 0° 往返尖刺）；
    /// 4) ConvexOnly=true 时要求 4 个转向叉积全部严格为正（严格凸四边形）；
    ///    ConvexOnly=false 时允许严格凸（4 正）或合法简单凹四边形（3 正 1 负），并严禁两组对边相交或近触碰（彻底剔除对称/非对称蝴蝶结自交形）。
    /// </summary>
    public static bool TryValidateAndOrderQuadrilateral(
        IReadOnlyList<QuadrilateralVertex2D> vertices,
        bool convexOnly,
        out QuadrilateralVertex2D[] orderedVertices,
        out double polygonArea,
        out QuadrilateralVertex2D centroid,
        double minEdgeLengthPx = MinEdgeLengthPx,
        double yTolerancePx = VertexOrderYTolerancePx)
    {
        orderedVertices = [];
        polygonArea = 0.0;
        centroid = default;

        if (vertices is not { Count: 4 } ||
            !double.IsFinite(minEdgeLengthPx) ||
            minEdgeLengthPx <= 0.0)
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            if (!double.IsFinite(vertices[i].X) || !double.IsFinite(vertices[i].Y))
            {
                return false;
            }
        }

        var minDistSq = minEdgeLengthPx * minEdgeLengthPx;
        for (var i = 0; i < 4; i++)
        {
            for (var j = i + 1; j < 4; j++)
            {
                var dx = vertices[i].X - vertices[j].X;
                var dy = vertices[i].Y - vertices[j].Y;
                var distSq = (dx * dx) + (dy * dy);
                if (!double.IsFinite(distSq) || distSq < minDistSq)
                {
                    return false;
                }
            }
        }

        var rawSignedArea = ComputeSignedArea(vertices);
        if (!double.IsFinite(rawSignedArea) || Math.Abs(rawSignedArea) < MinPolygonAreaPx2)
        {
            return false;
        }

        var candidate = OrderVertices(vertices, yTolerancePx);
        var area = ComputeSignedArea(candidate);
        if (!double.IsFinite(area) || area < MinPolygonAreaPx2)
        {
            return false;
        }

        Span<double> edgeX = stackalloc double[4];
        Span<double> edgeY = stackalloc double[4];
        Span<double> edgeLen = stackalloc double[4];

        for (var i = 0; i < 4; i++)
        {
            var curr = candidate[i];
            var next = candidate[(i + 1) % 4];
            var dx = next.X - curr.X;
            var dy = next.Y - curr.Y;
            var length = Math.Sqrt((dx * dx) + (dy * dy));
            if (!double.IsFinite(length) || length < minEdgeLengthPx)
            {
                return false;
            }

            edgeX[i] = dx;
            edgeY[i] = dy;
            edgeLen[i] = length;
        }

        var positiveTurns = 0;
        var negativeTurns = 0;
        for (var i = 0; i < 4; i++)
        {
            var prev = (i + 3) % 4;
            var cross = (edgeX[prev] * edgeY[i]) - (edgeY[prev] * edgeX[i]);
            var minTurnMagnitude = MinTurnSinEpsilon * edgeLen[prev] * edgeLen[i];
            if (!double.IsFinite(cross) || Math.Abs(cross) <= minTurnMagnitude)
            {
                return false;
            }

            if (cross > 0.0)
            {
                positiveTurns++;
            }
            else
            {
                negativeTurns++;
            }
        }

        if (convexOnly)
        {
            if (positiveTurns != 4 || negativeTurns != 0)
            {
                return false;
            }
        }
        else
        {
            // 正向简单四边形仅可能为凸形（4 正 0 负）或单凹点镖形（3 正 1 负）；蝴蝶结自交形必为 2 正 2 负。
            if (!((positiveTurns == 4 && negativeTurns == 0) ||
                  (positiveTurns == 3 && negativeTurns == 1)))
            {
                return false;
            }
        }

        var minOppositeClearance = Math.Max(MinOppositeEdgeClearancePx, minEdgeLengthPx * OppositeEdgeClearanceFactor);
        if (SegmentsIntersectOrNearlyTouch(candidate[0], candidate[1], candidate[2], candidate[3], minOppositeClearance) ||
            SegmentsIntersectOrNearlyTouch(candidate[1], candidate[2], candidate[3], candidate[0], minOppositeClearance))
        {
            return false;
        }

        if (!TryComputePolygonCentroid(candidate, out centroid))
        {
            return false;
        }

        orderedVertices = candidate;
        polygonArea = area;
        return true;
    }

    /// <summary>
    /// 计算单个角点在图像尺寸与邻近角点间距双重约束下的安全 CornerSubPix 搜索半窗尺寸。
    /// OpenCV CornerSubPix 在窗口周围额外需要 1 像素梯度边界，故要求 corner 距四边至少 halfWin + 1 像素，
    /// 且图像宽高至少为 2 * halfWin + 3，同时限制 halfWin 不超过最近邻顶点间距的一半以防相邻角点塌缩合并。
    /// 返回 false 表示该角点应跳过亚像素细化并安全保留整数角点。
    /// </summary>
    public static bool TryComputeSafeCornerSubPixHalfWin(
        IReadOnlyList<QuadrilateralVertex2D> corners,
        int cornerIndex,
        int imageWidth,
        int imageHeight,
        out int safeHalfWin,
        int requestedHalfWin = DefaultSubPixHalfWin)
    {
        safeHalfWin = 0;
        if (corners is not { Count: 4 } ||
            cornerIndex is < 0 or >= 4 ||
            imageWidth < 5 ||
            imageHeight < 5 ||
            requestedHalfWin < 1)
        {
            return false;
        }

        var pt = corners[cornerIndex];
        if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
        {
            return false;
        }

        var minBorderMargin = Math.Min(
            Math.Min(pt.X, (imageWidth - 1) - pt.X),
            Math.Min(pt.Y, (imageHeight - 1) - pt.Y));
        if (!double.IsFinite(minBorderMargin) || minBorderMargin < 2.0)
        {
            return false;
        }

        var maxBorderHalfWin = (int)Math.Floor(minBorderMargin) - 1;
        var maxImageHalfWin = (Math.Min(imageWidth, imageHeight) - 3) / 2;

        var minNeighborDist = double.PositiveInfinity;
        for (var i = 0; i < 4; i++)
        {
            if (i == cornerIndex)
            {
                continue;
            }

            var other = corners[i];
            if (!double.IsFinite(other.X) || !double.IsFinite(other.Y))
            {
                return false;
            }

            var dx = pt.X - other.X;
            var dy = pt.Y - other.Y;
            var dist = Math.Sqrt((dx * dx) + (dy * dy));
            if (dist < minNeighborDist)
            {
                minNeighborDist = dist;
            }
        }

        if (!double.IsFinite(minNeighborDist) || minNeighborDist < 3.0)
        {
            return false;
        }

        var maxNeighborHalfWin = (int)Math.Floor((minNeighborDist - 1.0) * 0.5);
        var resolved = Math.Min(
            requestedHalfWin,
            Math.Min(maxBorderHalfWin, Math.Min(maxImageHalfWin, maxNeighborHalfWin)));

        if (resolved < 1)
        {
            return false;
        }

        safeHalfWin = resolved;
        return true;
    }

    public static bool IsRefinedCornerWithinBoundsAndDrift(
        QuadrilateralVertex2D originalCorner,
        QuadrilateralVertex2D refinedCorner,
        int imageWidth,
        int imageHeight,
        int appliedHalfWin)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || appliedHalfWin < 1 ||
            !double.IsFinite(originalCorner.X) || !double.IsFinite(originalCorner.Y) ||
            !double.IsFinite(refinedCorner.X) || !double.IsFinite(refinedCorner.Y))
        {
            return false;
        }

        if (refinedCorner.X < -0.5 || refinedCorner.X > (imageWidth - 0.5) ||
            refinedCorner.Y < -0.5 || refinedCorner.Y > (imageHeight - 0.5))
        {
            return false;
        }

        var maxDrift = appliedHalfWin + 0.5;
        var dx = refinedCorner.X - originalCorner.X;
        var dy = refinedCorner.Y - originalCorner.Y;
        return ((dx * dx) + (dy * dy)) <= (maxDrift * maxDrift);
    }

    /// <summary>
    /// 结合亚像素精化前后的四顶点执行拓扑闭环仲裁：
    /// - 若初始 approx 本身不构成合法简单/凸四边形，直接返回 false 剔除该候选轮廓；
    /// - 若精化后角点全部在图像边界与最大漂移半径内、环绕方向未翻转且仍满足合法简单/凸四边形约束，采用精化顶点；
    /// - 若 CornerSubPix 在边缘噪声或梯度拉扯下发生越界、过量漂移、环绕翻转或拓扑退化（自交/凹陷/塌缩），安全回退至已校验合法的精化前整数顶点。
    /// </summary>
    public static bool TryResolveRefinedOrFallbackQuadrilateral(
        IReadOnlyList<QuadrilateralVertex2D> approxVertices,
        IReadOnlyList<QuadrilateralVertex2D>? refinedVertices,
        bool convexOnly,
        int imageWidth,
        int imageHeight,
        int maxAllowedHalfWinDrift,
        out ValidatedQuadrilateral result,
        double minEdgeLengthPx = MinEdgeLengthPx,
        double yTolerancePx = VertexOrderYTolerancePx)
    {
        result = default;

        var approxYSpan = approxVertices is { Count: 4 }
            ? approxVertices.Max(v => v.Y) - approxVertices.Min(v => v.Y)
            : 0.0;
        var approxFallbackYTol = double.IsFinite(approxYSpan) && approxYSpan > 0.0
            ? Math.Max(yTolerancePx, Math.Min(1.25, 0.1 * approxYSpan))
            : yTolerancePx;
        if (!TryValidateAndOrderQuadrilateral(
                approxVertices,
                convexOnly,
                out var approxOrdered,
                out var approxArea,
                out var approxCentroid,
                minEdgeLengthPx,
                approxFallbackYTol))
        {
            return false;
        }

        var approxRawSignedArea = ComputeSignedArea(approxVertices);
        var normalizedApproxRaw = approxVertices.Select(CanonicalizeVertex).ToArray();

        if (refinedVertices is { Count: 4 } &&
            imageWidth > 0 &&
            imageHeight > 0 &&
            maxAllowedHalfWinDrift >= 1)
        {
            var allWithinDrift = true;
            for (var i = 0; i < 4; i++)
            {
                if (!IsRefinedCornerWithinBoundsAndDrift(
                        approxVertices[i],
                        refinedVertices[i],
                        imageWidth,
                        imageHeight,
                        maxAllowedHalfWinDrift))
                {
                    allWithinDrift = false;
                    break;
                }
            }

            if (allWithinDrift)
            {
                var refinedRawSignedArea = ComputeSignedArea(refinedVertices);
                if (double.IsFinite(refinedRawSignedArea) &&
                    (approxRawSignedArea * refinedRawSignedArea) > 0.0 &&
                    TryValidateAndOrderQuadrilateral(
                        refinedVertices,
                        convexOnly,
                        out var refinedOrdered,
                        out var refinedArea,
                        out var refinedCentroid,
                        minEdgeLengthPx,
                        yTolerancePx))
                {
                    var normalizedRefinedRaw = refinedVertices.Select(CanonicalizeVertex).ToArray();
                    result = new ValidatedQuadrilateral(
                        normalizedRefinedRaw,
                        refinedOrdered,
                        refinedArea,
                        refinedCentroid,
                        UsedSubpixelRefinement: true);
                    return true;
                }
            }
        }

        result = new ValidatedQuadrilateral(
            normalizedApproxRaw,
            approxOrdered,
            approxArea,
            approxCentroid,
            UsedSubpixelRefinement: false);
        return true;
    }

    public static bool AreAllVerticesWithinSafeDrawRange(
        IReadOnlyList<QuadrilateralVertex2D> vertices,
        int limit = SafeDrawCoordinateLimit) =>
        vertices is { Count: > 0 } &&
        limit > 0 &&
        vertices.All(v =>
            double.IsFinite(v.X) &&
            double.IsFinite(v.Y) &&
            Math.Abs(v.X) <= limit &&
            Math.Abs(v.Y) <= limit);

    /// <summary>
    /// Liang-Barsky 线段裁剪，防止超大尺寸图像（&gt; 16384 px）叠加绘制时触发 OpenCV XY_SHIFT=16 定点坐标溢出。
    /// </summary>
    public static bool TryClipSegmentToBounds(
        double x0,
        double y0,
        double x1,
        double y1,
        int minX,
        int minY,
        int maxX,
        int maxY,
        out (int X0, int Y0, int X1, int Y1) clipped)
    {
        clipped = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) ||
            !double.IsFinite(x1) || !double.IsFinite(y1) ||
            minX > maxX || minY > maxY)
        {
            return false;
        }

        var safeMinX = Math.Max(minX, -SafeDrawCoordinateLimit);
        var safeMaxX = Math.Min(maxX, SafeDrawCoordinateLimit);
        var safeMinY = Math.Max(minY, -SafeDrawCoordinateLimit);
        var safeMaxY = Math.Min(maxY, SafeDrawCoordinateLimit);
        if (safeMinX > safeMaxX || safeMinY > safeMaxY)
        {
            return false;
        }

        var dx = x1 - x0;
        var dy = y1 - y0;
        var t0 = 0.0;
        var t1 = 1.0;

        if (!ClipTest(-dx, x0 - safeMinX, ref t0, ref t1) ||
            !ClipTest(dx, safeMaxX - x0, ref t0, ref t1) ||
            !ClipTest(-dy, y0 - safeMinY, ref t0, ref t1) ||
            !ClipTest(dy, safeMaxY - y0, ref t0, ref t1))
        {
            return false;
        }

        var cx0 = Math.Clamp((int)Math.Round(x0 + (t0 * dx)), safeMinX, safeMaxX);
        var cy0 = Math.Clamp((int)Math.Round(y0 + (t0 * dy)), safeMinY, safeMaxY);
        var cx1 = Math.Clamp((int)Math.Round(x0 + (t1 * dx)), safeMinX, safeMaxX);
        var cy1 = Math.Clamp((int)Math.Round(y0 + (t1 * dy)), safeMinY, safeMaxY);
        clipped = (cx0, cy0, cx1, cy1);
        return true;
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictBool(raw, out value);
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && (double)f is >= int.MinValue and <= int.MaxValue && (double)f == Math.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case string str:
                return TryParseStrictIntString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) &&
                    double.IsFinite(jd) &&
                    jd is >= int.MinValue and <= int.MaxValue &&
                    jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictIntString(je.GetString(), out value);
            default:
                value = default;
                return false;
        }
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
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
                value = (double)dec;
                return double.IsFinite(value);
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryParseStrictBool(object? raw, out bool value)
    {
        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case string str when bool.TryParse(str.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                bool.TryParse(je.GetString()?.Trim(), out var parsedJsonStr):
                value = parsedJsonStr;
                return true;
            default:
                value = false;
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec) &&
            dec is >= int.MinValue and <= int.MaxValue &&
            dec == decimal.Truncate(dec))
        {
            value = (int)dec;
            return true;
        }

        return false;
    }

    private static int SelectDeterministicStartIndex(IReadOnlyList<QuadrilateralVertex2D> ordered, double yTolerancePx)
    {
        var minY = ordered[0].Y;
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Y < minY)
            {
                minY = ordered[i].Y;
            }
        }

        var bandUpperY = minY + Math.Max(0.0, double.IsFinite(yTolerancePx) ? yTolerancePx : 0.0);
        var bestIndex = -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Y > bandUpperY)
            {
                continue;
            }

            if (bestIndex < 0 ||
                ordered[i].X < ordered[bestIndex].X ||
                (ordered[i].X == ordered[bestIndex].X && ordered[i].Y < ordered[bestIndex].Y))
            {
                bestIndex = i;
            }
        }

        return bestIndex >= 0 ? bestIndex : 0;
    }

    private static bool SegmentsIntersectOrNearlyTouch(
        QuadrilateralVertex2D a,
        QuadrilateralVertex2D b,
        QuadrilateralVertex2D c,
        QuadrilateralVertex2D d,
        double minClearancePx)
    {
        var d1 = ComputeCross(a, b, c);
        var d2 = ComputeCross(a, b, d);
        var d3 = ComputeCross(c, d, a);
        var d4 = ComputeCross(c, d, b);

        if (((d1 > CrossSignEpsilon && d2 < -CrossSignEpsilon) || (d1 < -CrossSignEpsilon && d2 > CrossSignEpsilon)) &&
            ((d3 > CrossSignEpsilon && d4 < -CrossSignEpsilon) || (d3 < -CrossSignEpsilon && d4 > CrossSignEpsilon)))
        {
            return true;
        }

        var minClearanceSq = minClearancePx * minClearancePx;
        return PointToSegmentDistanceSquared(c, a, b) <= minClearanceSq ||
               PointToSegmentDistanceSquared(d, a, b) <= minClearanceSq ||
               PointToSegmentDistanceSquared(a, c, d) <= minClearanceSq ||
               PointToSegmentDistanceSquared(b, c, d) <= minClearanceSq;
    }

    private static double ComputeCross(
        QuadrilateralVertex2D a,
        QuadrilateralVertex2D b,
        QuadrilateralVertex2D c) =>
        ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));

    private static double PointToSegmentDistanceSquared(
        QuadrilateralVertex2D p,
        QuadrilateralVertex2D a,
        QuadrilateralVertex2D b)
    {
        var abX = b.X - a.X;
        var abY = b.Y - a.Y;
        var abLenSq = (abX * abX) + (abY * abY);
        if (abLenSq <= 0.0)
        {
            var dx0 = p.X - a.X;
            var dy0 = p.Y - a.Y;
            return (dx0 * dx0) + (dy0 * dy0);
        }

        var t = Math.Clamp((((p.X - a.X) * abX) + ((p.Y - a.Y) * abY)) / abLenSq, 0.0, 1.0);
        var projX = a.X + (t * abX);
        var projY = a.Y + (t * abY);
        var dx = p.X - projX;
        var dy = p.Y - projY;
        return (dx * dx) + (dy * dy);
    }

    private static bool ClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0.0)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (p < 0.0)
        {
            if (r > t1)
            {
                return false;
            }

            if (r > t0)
            {
                t0 = r;
            }
        }
        else
        {
            if (r < t0)
            {
                return false;
            }

            if (r < t1)
            {
                t1 = r;
            }
        }

        return true;
    }

    private static QuadrilateralVertex2D CanonicalizeVertex(QuadrilateralVertex2D vertex) =>
        new(CanonicalizeZero(vertex.X), CanonicalizeZero(vertex.Y));

    private static double CanonicalizeZero(double value) =>
        value == 0.0 ? 0.0 : value;

    private static object? FindRawParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class QuadrilateralFindImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Input is converted to single-channel grayscale and affine-quantized to CV_8UC1 before GaussianBlur, Canny, and CornerSubPix.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && channels == 1
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1.",
                    "Output Image is always CV_8UC3 visualization; Vertices, OrderedVertices, Area, and Center are pixel-domain measurements.",
                    "8-bit 0..255 Canny and CornerSubPix working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    "IMAGE_NONFINITE_INPUT",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(depth, channels, "Unsupported bit depth for quadrilateral contour detection.", "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny edge extraction and CornerSubPix.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 edge and subpixel corner working domain.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before the native image call.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
