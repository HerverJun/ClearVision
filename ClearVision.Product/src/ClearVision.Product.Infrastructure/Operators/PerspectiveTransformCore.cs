// PerspectiveTransformCore.cs
// 零 OpenCV 依赖的透视变换纯托管核心与图像输入契约提供器

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PerspectivePointSourceTier
{
    Legacy16Params = 0,
    JsonParameters = 1,
    InputPorts = 2
}

internal readonly record struct PerspectivePoint2D(double X, double Y);

internal sealed record PerspectiveTransformSettings(
    PerspectivePointSourceTier SourceTier,
    string PointSetMode,
    int OutputWidth,
    int OutputHeight,
    IReadOnlyList<PerspectivePoint2D> SrcPoints,
    IReadOnlyList<PerspectivePoint2D> DstPoints,
    double[][] TransformMatrix);

internal static class PerspectiveTransformCore
{
    public const int RequiredPointCount = 4;
    public const int DefaultOutputWidth = 640;
    public const int DefaultOutputHeight = 480;
    public const int MinOutputDimension = 1;
    public const int MaxOutputDimension = 8192;

    public const string JsonRuleReasonCode = "PERSPECTIVE_JSON_OVERRIDDEN_BY_INPUT_PORTS";
    public const string LegacyCoordRuleReasonCode = "PERSPECTIVE_LEGACY_COORDS_OVERRIDDEN_BY_POINT_SET";

    private const double MinPointDistance = 1e-4;
    private const double MinAbsoluteTriangleTwiceArea = 1e-5;
    private const double RelativeTriangleTwiceAreaFactor = 1e-6;
    private const double MinHomogeneousWeight = 1e-8;
    private const double MinNormalizedDeterminant = 1e-10;
    private const double MinRawDeterminant = 1e-12;
    private const double MaxReprojectionResidualPx = 1e-2;

    private static readonly (string XName, double DefaultX, string YName, double DefaultY)[] LegacySrcDefaults =
    [
        ("SrcX1", 0.0, "SrcY1", 0.0),
        ("SrcX2", 100.0, "SrcY2", 0.0),
        ("SrcX3", 100.0, "SrcY3", 100.0),
        ("SrcX4", 0.0, "SrcY4", 100.0)
    ];

    private static readonly (string XName, double DefaultX, string YName, double DefaultY)[] LegacyDstDefaults =
    [
        ("DstX1", 0.0, "DstY1", 0.0),
        ("DstX2", 640.0, "DstY2", 0.0),
        ("DstX3", 640.0, "DstY3", 480.0),
        ("DstX4", 0.0, "DstY4", 480.0)
    ];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        // 静态参数校验阶段无连接与运行时输入上下文；当流程通过 SrcPoints/DstPoints 端口供电时，
        // SrcPointsJson/DstPointsJson 与 16 个旧版独立坐标均由 SatisfiedByInputPorts 覆盖并被执行期忽略。
        // 因此此处仅校验无条件生效的输出画布尺寸，静态点集解析与四边形单应几何校验延后至执行期按实际激活层级闭环。
        return TryResolveOutputDimensions(@operator, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private static bool TryResolveOutputDimensions(
        Operator @operator,
        out int outputWidth,
        out int outputHeight,
        out string error)
    {
        outputWidth = 0;
        outputHeight = 0;
        error = string.Empty;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "OutputWidth", DefaultOutputWidth, out outputWidth) ||
            outputWidth < MinOutputDimension || outputWidth > MaxOutputDimension)
        {
            return Fail($"输出宽度必须是 {MinOutputDimension}-{MaxOutputDimension} 之间的整数。", out error);
        }

        if (!TryReadStrictIntParam(@operator, "OutputHeight", DefaultOutputHeight, out outputHeight) ||
            outputHeight < MinOutputDimension || outputHeight > MaxOutputDimension)
        {
            return Fail($"输出高度必须是 {MinOutputDimension}-{MaxOutputDimension} 之间的整数。", out error);
        }

        return true;
    }

    public static bool TryResolveSettings(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PerspectiveTransformSettings settings,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = null!;
        error = string.Empty;

        if (!TryResolveOutputDimensions(@operator, out var outputWidth, out var outputHeight, out error))
        {
            return false;
        }

        if (!TryGetInputEntry(inputs, "SrcPoints", out var hasSrcPortKey, out var rawSrcPort, out error) ||
            !TryGetInputEntry(inputs, "DstPoints", out var hasDstPortKey, out var rawDstPort, out error))
        {
            return false;
        }

        PerspectivePointSourceTier tier;
        PerspectivePoint2D[] srcQuad;
        PerspectivePoint2D[] dstQuad;

        if (hasSrcPortKey || hasDstPortKey)
        {
            // 一级优先级：动态输入端口（严格成对校验，绝不回退 JSON 或独立坐标参数）
            if (!hasSrcPortKey || !hasDstPortKey || rawSrcPort is null || rawDstPort is null)
            {
                return Fail("SrcPoints 与 DstPoints 输入端口必须成对同时提供且不能为空。", out error);
            }

            if (!TryParseFourPoints(rawSrcPort, "SrcPoints", out srcQuad, out error))
            {
                return false;
            }

            if (!TryParseFourPoints(rawDstPort, "DstPoints", out dstQuad, out error))
            {
                return false;
            }

            tier = PerspectivePointSourceTier.InputPorts;
        }
        else
        {
            // 二级优先级：JSON 字符串参数（严格成对校验，彻底隔离低优先级 16 个独立坐标参数）
            if (!TryReadOptionalStringParam(@operator, "SrcPointsJson", out var srcJson, out var srcJsonTypeError))
            {
                return Fail($"SrcPointsJson 参数无效: {srcJsonTypeError}", out error);
            }

            if (!TryReadOptionalStringParam(@operator, "DstPointsJson", out var dstJson, out var dstJsonTypeError))
            {
                return Fail($"DstPointsJson 参数无效: {dstJsonTypeError}", out error);
            }

            var hasSrcJson = !string.IsNullOrWhiteSpace(srcJson);
            var hasDstJson = !string.IsNullOrWhiteSpace(dstJson);
            if (hasSrcJson ^ hasDstJson)
            {
                return Fail("SrcPointsJson 与 DstPointsJson 需要同时提供。", out error);
            }

            if (hasSrcJson && hasDstJson)
            {
                if (!TryParseFourPoints(srcJson!, "SrcPoints", out srcQuad, out error))
                {
                    return false;
                }

                if (!TryParseFourPoints(dstJson!, "DstPoints", out dstQuad, out error))
                {
                    return false;
                }

                tier = PerspectivePointSourceTier.JsonParameters;
            }
            else
            {
                // 三级优先级：16 个独立坐标参数
                if (!TryReadLegacyPoints(@operator, LegacySrcDefaults, "SrcPoints", out srcQuad, out error))
                {
                    return false;
                }

                if (!TryReadLegacyPoints(@operator, LegacyDstDefaults, "DstPoints", out dstQuad, out error))
                {
                    return false;
                }

                tier = PerspectivePointSourceTier.Legacy16Params;
            }
        }

        if (!TryBuildPerspectiveMatrix(srcQuad, dstQuad, out var matrix, out error))
        {
            return false;
        }

        var pointSetMode = tier == PerspectivePointSourceTier.Legacy16Params
            ? "Legacy16Params"
            : "PointSetJsonOrInput";

        settings = new PerspectiveTransformSettings(
            tier,
            pointSetMode,
            outputWidth,
            outputHeight,
            srcQuad,
            dstQuad,
            matrix);
        return true;
    }

    public static bool TryBuildPerspectiveMatrix(
        IReadOnlyList<PerspectivePoint2D> srcPoints,
        IReadOnlyList<PerspectivePoint2D> dstPoints,
        out double[][] matrix,
        out string error)
    {
        matrix = Array.Empty<double[]>();
        if (!TryValidateConvexQuadPointSet(srcPoints, "SrcPoints", out var srcHullOrder, out error))
        {
            return false;
        }

        if (!TryValidateConvexQuadPointSet(dstPoints, "DstPoints", out _, out error))
        {
            return false;
        }

        if (!TryValidateCorrespondenceTopology(srcHullOrder, dstPoints, out error))
        {
            return false;
        }

        if (!TrySolveHomography4Point(srcPoints, dstPoints, out var solved, out error))
        {
            return false;
        }

        if (!TryValidatePerspectiveMatrix(solved, srcPoints, dstPoints, out error))
        {
            return false;
        }

        matrix = solved;
        return true;
    }

    public static bool TryValidateConvexQuadPointSet(
        IReadOnlyList<PerspectivePoint2D>? points,
        string label,
        out int[] ccwHullOrder,
        out string error)
    {
        ccwHullOrder = Array.Empty<int>();
        error = string.Empty;

        if (points is null || points.Count < RequiredPointCount)
        {
            return Fail($"{label} 至少需要 {RequiredPointCount} 个点。", out error);
        }

        var quad = new PerspectivePoint2D[RequiredPointCount];
        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;

        for (var i = 0; i < RequiredPointCount; i++)
        {
            var pt = points[i];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            {
                return Fail($"{label} 包含非有限坐标（NaN 或 Infinity）。", out error);
            }

            quad[i] = pt;
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        var span = Math.Max(maxX - minX, maxY - minY);
        var minDistSq = Math.Max(MinPointDistance * MinPointDistance, (span * 1e-6) * (span * 1e-6));

        for (var i = 0; i < RequiredPointCount; i++)
        {
            for (var j = i + 1; j < RequiredPointCount; j++)
            {
                var dx = quad[i].X - quad[j].X;
                var dy = quad[i].Y - quad[j].Y;
                var distSq = (dx * dx) + (dy * dy);
                if (!double.IsFinite(distSq) || distSq <= minDistSq)
                {
                    return Fail($"{label} 几何退化：包含重复或近重合顶点。", out error);
                }
            }
        }

        var minTwiceArea = Math.Max(MinAbsoluteTriangleTwiceArea, span * span * RelativeTriangleTwiceAreaFactor);
        if (!double.IsFinite(minTwiceArea))
        {
            return Fail($"{label} 坐标跨度溢出，几何退化。", out error);
        }

        // 射影一般位置门禁：4 个点中的任意 3 点子集均不得共线
        for (var i = 0; i < RequiredPointCount - 2; i++)
        {
            for (var j = i + 1; j < RequiredPointCount - 1; j++)
            {
                for (var k = j + 1; k < RequiredPointCount; k++)
                {
                    var twiceArea = ComputeCross(quad[i], quad[j], quad[k]);
                    if (!double.IsFinite(twiceArea) || Math.Abs(twiceArea) <= minTwiceArea)
                    {
                        return Fail($"{label} 几何退化（存在三点共线或整体面积近零）。", out error);
                    }
                }
            }
        }

        // 绕质心按极角排序恢复唯一逆时针周界，检验四点是否构成严格 4 顶点凸包（拦截一点落入其余三点三角形内的凹四边形）
        var cx = (quad[0].X + quad[1].X + quad[2].X + quad[3].X) * 0.25;
        var cy = (quad[0].Y + quad[1].Y + quad[2].Y + quad[3].Y) * 0.25;

        var ordered = Enumerable.Range(0, RequiredPointCount)
            .OrderBy(idx => Math.Atan2(quad[idx].Y - cy, quad[idx].X - cx))
            .ToArray();

        for (var i = 0; i < RequiredPointCount; i++)
        {
            var pPrev = quad[ordered[i]];
            var pCurr = quad[ordered[(i + 1) % RequiredPointCount]];
            var pNext = quad[ordered[(i + 2) % RequiredPointCount]];
            var turn = ComputeCross(pPrev, pCurr, pNext);
            if (!double.IsFinite(turn) || turn <= minTwiceArea)
            {
                return Fail($"{label} 几何退化：四点构成凹四边形而非严格凸四边形。", out error);
            }
        }

        ccwHullOrder = ordered;
        return true;
    }

    public static bool TryValidateCorrespondenceTopology(
        IReadOnlyList<int> srcCcwHullOrder,
        IReadOnlyList<PerspectivePoint2D> dstPoints,
        out string error)
    {
        error = string.Empty;
        if (srcCcwHullOrder is null || srcCcwHullOrder.Count != RequiredPointCount ||
            dstPoints is null || dstPoints.Count < RequiredPointCount)
        {
            return Fail("源与目标四边形顶点对应关系不完整。", out error);
        }

        // 将源凸包的逆时针顶点环顺序作用到目标对应点上：
        // 若源与目标采用一致拓扑（如均为顺时针、逆时针或相同的行优先 Z 序），映射后的目标环必为严格同向凸环；
        // 若顶点对应顺序扭曲交叉（沙漏/蝴蝶结自交映射），映射后的四条有向边转向叉积会出现正负交替或对边相交。
        var mappedLoop = new PerspectivePoint2D[RequiredPointCount];
        for (var i = 0; i < RequiredPointCount; i++)
        {
            mappedLoop[i] = dstPoints[srcCcwHullOrder[i]];
        }

        if (SegmentsProperlyIntersect(mappedLoop[0], mappedLoop[1], mappedLoop[2], mappedLoop[3]) ||
            SegmentsProperlyIntersect(mappedLoop[1], mappedLoop[2], mappedLoop[3], mappedLoop[0]))
        {
            return Fail("源与目标四点对应顺序发生自交扭曲（沙漏形四边形），几何退化。", out error);
        }

        var positiveCount = 0;
        var negativeCount = 0;
        for (var i = 0; i < RequiredPointCount; i++)
        {
            var a = mappedLoop[i];
            var b = mappedLoop[(i + 1) % RequiredPointCount];
            var c = mappedLoop[(i + 2) % RequiredPointCount];
            var cross = ComputeCross(a, b, c);
            if (!double.IsFinite(cross))
            {
                return Fail("目标四边形叉积计算溢出。", out error);
            }

            if (cross > 0.0) positiveCount++;
            else if (cross < 0.0) negativeCount++;
        }

        if (positiveCount != RequiredPointCount && negativeCount != RequiredPointCount)
        {
            return Fail("源与目标四点对应拓扑不一致（自交或翻转折返），几何退化。", out error);
        }

        return true;
    }

    public static bool TrySolveHomography4Point(
        IReadOnlyList<PerspectivePoint2D> srcPoints,
        IReadOnlyList<PerspectivePoint2D> dstPoints,
        out double[][] matrix,
        out string error)
    {
        matrix = Array.Empty<double[]>();
        error = string.Empty;

        if (srcPoints is null || dstPoints is null ||
            srcPoints.Count < RequiredPointCount || dstPoints.Count < RequiredPointCount)
        {
            return Fail("透视矩阵求解需要 4 对控制点。", out error);
        }

        // Hartley 各向同性中心尺度归一化，提升大坐标跨度下的线性条件数
        if (!TryComputeNormalizationTransform(srcPoints, out var srcScale, out var srcCx, out var srcCy) ||
            !TryComputeNormalizationTransform(dstPoints, out var dstScale, out var dstCx, out var dstCy))
        {
            return Fail("控制点坐标归一化失败，点集退化。", out error);
        }

        var a = new double[8, 9];
        for (var i = 0; i < RequiredPointCount; i++)
        {
            var x = (srcPoints[i].X - srcCx) * srcScale;
            var y = (srcPoints[i].Y - srcCy) * srcScale;
            var u = (dstPoints[i].X - dstCx) * dstScale;
            var v = (dstPoints[i].Y - dstCy) * dstScale;

            var r0 = i * 2;
            var r1 = r0 + 1;

            a[r0, 0] = x;
            a[r0, 1] = y;
            a[r0, 2] = 1.0;
            a[r0, 3] = 0.0;
            a[r0, 4] = 0.0;
            a[r0, 5] = 0.0;
            a[r0, 6] = -u * x;
            a[r0, 7] = -u * y;
            a[r0, 8] = u;

            a[r1, 0] = 0.0;
            a[r1, 1] = 0.0;
            a[r1, 2] = 0.0;
            a[r1, 3] = x;
            a[r1, 4] = y;
            a[r1, 5] = 1.0;
            a[r1, 6] = -v * x;
            a[r1, 7] = -v * y;
            a[r1, 8] = v;
        }

        if (!TrySolveLinearSystem8x8(a, out var hn))
        {
            return Fail("透视矩阵线性方程组奇异（几何退化），无法求解。", out error);
        }

        var hNorm = new[,]
        {
            { hn[0], hn[1], hn[2] },
            { hn[3], hn[4], hn[5] },
            { hn[6], hn[7], 1.0 }
        };

        var detNorm = ComputeDeterminant3x3(hNorm);
        if (!double.IsFinite(detNorm) || Math.Abs(detNorm) <= MinNormalizedDeterminant)
        {
            return Fail("归一化透视变换矩阵奇异或近奇异（几何退化）。", out error);
        }

        // 反归一化: H = T_dst^{-1} * H_norm * T_src
        // T_src = [[s, 0, -s*cx], [0, s, -s*cy], [0, 0, 1]]
        // T_dst^{-1} = [[1/sd, 0, cxd], [0, 1/sd, cyd], [0, 0, 1]]
        var invDstScale = 1.0 / dstScale;
        var temp = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            temp[r, 0] = hNorm[r, 0] * srcScale;
            temp[r, 1] = hNorm[r, 1] * srcScale;
            temp[r, 2] = (-hNorm[r, 0] * srcScale * srcCx) - (hNorm[r, 1] * srcScale * srcCy) + hNorm[r, 2];
        }

        var raw = new double[3, 3];
        for (var c = 0; c < 3; c++)
        {
            raw[0, c] = (invDstScale * temp[0, c]) + (dstCx * temp[2, c]);
            raw[1, c] = (invDstScale * temp[1, c]) + (dstCy * temp[2, c]);
            raw[2, c] = temp[2, c];
        }

        var scaleAnchor = Math.Abs(raw[2, 2]) > 1e-12
            ? raw[2, 2]
            : MaxAbsElement(raw);
        if (!double.IsFinite(scaleAnchor) || Math.Abs(scaleAnchor) <= 1e-15)
        {
            return Fail("透视矩阵尺度因子退化。", out error);
        }

        matrix =
        [
            [raw[0, 0] / scaleAnchor, raw[0, 1] / scaleAnchor, raw[0, 2] / scaleAnchor],
            [raw[1, 0] / scaleAnchor, raw[1, 1] / scaleAnchor, raw[1, 2] / scaleAnchor],
            [raw[2, 0] / scaleAnchor, raw[2, 1] / scaleAnchor, raw[2, 2] / scaleAnchor]
        ];
        return true;
    }

    public static bool TryValidatePerspectiveMatrix(
        double[][]? matrix,
        IReadOnlyList<PerspectivePoint2D>? srcPoints,
        IReadOnlyList<PerspectivePoint2D>? dstPoints,
        out string error)
    {
        error = string.Empty;
        if (matrix is not [{ Length: 3 } r0, { Length: 3 } r1, { Length: 3 } r2])
        {
            return Fail("透视变换矩阵维度无效，必须为 3×3。", out error);
        }

        var m = new double[3, 3];
        var frobSq = 0.0;
        for (var r = 0; r < 3; r++)
        {
            var row = matrix[r];
            for (var c = 0; c < 3; c++)
            {
                if (!double.IsFinite(row[c]))
                {
                    return Fail("透视变换矩阵包含非有限数值（NaN 或 Infinity）。", out error);
                }

                m[r, c] = row[c];
                frobSq += row[c] * row[c];
            }
        }

        var det = ComputeDeterminant3x3(m);
        if (!double.IsFinite(det) || Math.Abs(det) <= 1e-15)
        {
            return Fail("透视变换矩阵奇异或近奇异。", out error);
        }

        if (srcPoints is { Count: >= RequiredPointCount } && dstPoints is { Count: >= RequiredPointCount } &&
            TryComputeNormalizationTransform(srcPoints, out var srcScale, out var srcCx, out var srcCy) &&
            TryComputeNormalizationTransform(dstPoints, out var dstScale, out var dstCx, out var dstCy))
        {
            // 在无量纲 Hartley 归一化坐标系下计算 H_norm = T_dst * H * T_src^-1，消除大坐标平移/缩放对 ||H||_F^3 的混合量纲污染
            var invSrcScale = 1.0 / srcScale;
            var hNorm = new double[3, 3];
            var tmp = new double[3, 3];
            // tmp = T_dst * H
            for (var c = 0; c < 3; c++)
            {
                tmp[0, c] = dstScale * (m[0, c] - (dstCx * m[2, c]));
                tmp[1, c] = dstScale * (m[1, c] - (dstCy * m[2, c]));
                tmp[2, c] = m[2, c];
            }

            // hNorm = tmp * T_src^-1
            for (var r = 0; r < 3; r++)
            {
                hNorm[r, 0] = tmp[r, 0] * invSrcScale;
                hNorm[r, 1] = tmp[r, 1] * invSrcScale;
                hNorm[r, 2] = (tmp[r, 0] * srcCx) + (tmp[r, 1] * srcCy) + tmp[r, 2];
            }

            var normFrobSq = 0.0;
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    normFrobSq += hNorm[r, c] * hNorm[r, c];
                }
            }

            var normDet = ComputeDeterminant3x3(hNorm);
            var normFrob = Math.Sqrt(normFrobSq);
            var normScaleCube = normFrob * normFrob * normFrob;
            if (!double.IsFinite(normDet) || !double.IsFinite(normScaleCube) ||
                normScaleCube <= 1e-18 ||
                Math.Abs(normDet) <= MinNormalizedDeterminant * normScaleCube)
            {
                return Fail("透视变换矩阵在归一化坐标系下奇异或近奇异。", out error);
            }
        }
        else
        {
            var frobNorm = Math.Sqrt(frobSq);
            var scaleCube = frobNorm * frobNorm * frobNorm;
            if (!double.IsFinite(scaleCube) ||
                Math.Abs(det) <= MinRawDeterminant ||
                Math.Abs(det) <= MinNormalizedDeterminant * Math.Max(1.0, scaleCube * 1e-6))
            {
                return Fail("透视变换矩阵奇异或近奇异。", out error);
            }
        }

        if (srcPoints is { Count: >= RequiredPointCount } && dstPoints is { Count: >= RequiredPointCount })
        {
            // 检查正变换在源四角点与质心处的齐次分母 w 同号且不跨无穷远视平线，并校验正逆映射一致性
            var sign = 0;
            for (var i = 0; i < RequiredPointCount; i++)
            {
                var s = srcPoints[i];
                var d = dstPoints[i];
                var w = (r2[0] * s.X) + (r2[1] * s.Y) + r2[2];
                if (!double.IsFinite(w) || Math.Abs(w) <= MinHomogeneousWeight)
                {
                    return Fail("透视变换将控制点映射至无穷远极线附近，矩阵退化。", out error);
                }

                var currentSign = w > 0.0 ? 1 : -1;
                if (sign == 0)
                {
                    sign = currentSign;
                }
                else if (currentSign != sign)
                {
                    return Fail("透视变换在四边形内部跨越无穷远极线（齐次分母符号翻转），几何退化。", out error);
                }

                var u = ((r0[0] * s.X) + (r0[1] * s.Y) + r0[2]) / w;
                var v = ((r1[0] * s.X) + (r1[1] * s.Y) + r1[2]) / w;
                var residual = double.Hypot(u - d.X, v - d.Y);
                var dstTolerance = Math.Max(MaxReprojectionResidualPx, 1e-4 * Math.Max(1.0, double.Hypot(d.X, d.Y)));
                if (!double.IsFinite(residual) || residual > dstTolerance)
                {
                    return Fail("透视变换矩阵控制点重投影一致性校验失败，点集接近奇异退化。", out error);
                }
            }

            var srcCentroidX = (srcPoints[0].X + srcPoints[1].X + srcPoints[2].X + srcPoints[3].X) * 0.25;
            var srcCentroidY = (srcPoints[0].Y + srcPoints[1].Y + srcPoints[2].Y + srcPoints[3].Y) * 0.25;
            var wCenter = (r2[0] * srcCentroidX) + (r2[1] * srcCentroidY) + r2[2];
            if (!double.IsFinite(wCenter) || Math.Abs(wCenter) <= MinHomogeneousWeight || (wCenter > 0.0 ? 1 : -1) != sign)
            {
                return Fail("透视变换在四边形中心跨越无穷远极线。", out error);
            }

            // 逆矩阵在目标四角点处的齐次分母同样不得跨视平线
            if (!TryInvert3x3(m, det, out var inv))
            {
                return Fail("透视变换逆矩阵不可逆。", out error);
            }

            var invSign = 0;
            for (var i = 0; i < RequiredPointCount; i++)
            {
                var d = dstPoints[i];
                var iw = (inv[2, 0] * d.X) + (inv[2, 1] * d.Y) + inv[2, 2];
                if (!double.IsFinite(iw) || Math.Abs(iw) <= MinHomogeneousWeight)
                {
                    return Fail("逆透视变换将目标点映射至无穷远极线附近。", out error);
                }

                var currentInvSign = iw > 0.0 ? 1 : -1;
                if (invSign == 0)
                {
                    invSign = currentInvSign;
                }
                else if (currentInvSign != invSign)
                {
                    return Fail("逆透视变换在目标四边形内部跨越无穷远极线，几何退化。", out error);
                }
            }
        }

        return true;
    }

    public static bool TryParseFourPoints(
        object? raw,
        string label,
        out PerspectivePoint2D[] quad,
        out string error)
    {
        quad = Array.Empty<PerspectivePoint2D>();
        if (!TryParsePoints(raw, out var allPoints, out var parseError))
        {
            return Fail($"{label} 解析失败: {parseError}", out error);
        }

        if (allPoints.Length < RequiredPointCount)
        {
            return Fail($"{label} 至少需要 {RequiredPointCount} 个点（实际 {allPoints.Length} 个）。", out error);
        }

        quad = [allPoints[0], allPoints[1], allPoints[2], allPoints[3]];
        error = string.Empty;
        return true;
    }

    public static bool TryParsePoints(object? raw, out PerspectivePoint2D[] points, out string error)
    {
        points = Array.Empty<PerspectivePoint2D>();
        error = string.Empty;
        if (raw is null)
        {
            return Fail("点集为空。", out error);
        }

        if (raw is string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return Fail("JSON 为空。", out error);
            }

            try
            {
                using var doc = JsonDocument.Parse(json);
                return TryParseJsonArray(doc.RootElement, out points, out error);
            }
            catch (JsonException ex)
            {
                return Fail($"JSON 解析失败: {ex.Message}", out error);
            }
        }

        if (raw is JsonElement je)
        {
            return je.ValueKind == JsonValueKind.String
                ? TryParsePoints(je.GetString(), out points, out error)
                : TryParseJsonArray(je, out points, out error);
        }

        if (raw is IDictionary)
        {
            return Fail("点集必须是数组或列表，不能是单个字典对象。", out error);
        }

        return raw is IEnumerable enumerable
            ? TryParseSequence(enumerable, out points, out error)
            : Fail($"不支持的点集类型: {raw.GetType().Name}", out error);
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        return raw switch
        {
            null or bool => false,
            double d => AssignFiniteDouble(d, out value),
            float f => AssignFiniteDouble(f, out value),
            int i => AssignFiniteDouble(i, out value),
            long l => AssignFiniteDouble(l, out value),
            short s => AssignFiniteDouble(s, out value),
            ushort us => AssignFiniteDouble(us, out value),
            byte b => AssignFiniteDouble(b, out value),
            sbyte sb => AssignFiniteDouble(sb, out value),
            uint ui => AssignFiniteDouble(ui, out value),
            ulong ul => AssignFiniteDouble(ul, out value),
            decimal m => AssignFiniteDouble((double)m, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) => AssignFiniteDouble(jd, out value),
            JsonElement { ValueKind: JsonValueKind.String } je => TryParseInvariantDoubleString(je.GetString(), out value),
            string str => TryParseInvariantDoubleString(str, out value),
            _ => false
        };
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case double d when double.IsFinite(d) && d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue:
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f == MathF.Truncate(f) && f >= int.MinValue && f <= int.MaxValue:
                value = (int)f;
                return true;
            case decimal m when m == decimal.Truncate(m) && m >= int.MinValue && m <= int.MaxValue:
                value = (int)m;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd == Math.Truncate(jd) &&
                    jd >= int.MinValue && jd <= int.MaxValue)
                {
                    value = (int)jd;
                    return true;
                }

                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseInvariantIntString(je.GetString(), out value);
            case string str:
                return TryParseInvariantIntString(str, out value);
            default:
                return false;
        }
    }

    private static bool TryParseInvariantDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // 禁用 AllowThousands，防止 tr-TR / de-DE 逗号小数 "12,5" 被误解析为 125
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private static bool TryParseInvariantIntString(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            double.IsFinite(asDouble) &&
            asDouble == Math.Truncate(asDouble) &&
            asDouble >= int.MinValue &&
            asDouble <= int.MaxValue)
        {
            value = (int)asDouble;
            return true;
        }

        return false;
    }

    private static bool AssignFiniteDouble(double source, out double target)
    {
        target = source;
        return double.IsFinite(source);
    }

    private static object? FindRawParameterValue(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"检测到重复或大小写冲突参数 '{parameter.Name}'。";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool found,
        out object? value,
        out string error)
    {
        found = false;
        value = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var kvp in inputs)
        {
            if (!kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"检测到大小写冲突输入端口键 '{matchedKey}' 与 '{kvp.Key}'，仅允许提供一个 '{portName}'。";
                return false;
            }

            matchedKey = kvp.Key;
            value = kvp.Value;
            found = true;
        }

        return true;
    }

    private static bool TryReadOptionalStringParam(Operator @operator, string name, out string? value, out string error)
    {
        value = null;
        error = string.Empty;
        var raw = FindRawParameterValue(@operator, name);
        if (raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case string text:
                value = text;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Null }:
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                value = je.GetString();
                return true;
            case JsonElement { ValueKind: JsonValueKind.Array } jeArray:
                value = jeArray.GetRawText();
                return true;
            default:
                return Fail($"参数 {name} 必须是 JSON 字符串。", out error);
        }
    }

    private static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    private static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var raw = FindRawParameterValue(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryReadLegacyPoints(
        Operator @operator,
        IReadOnlyList<(string XName, double DefaultX, string YName, double DefaultY)> specs,
        string label,
        out PerspectivePoint2D[] points,
        out string error)
    {
        points = new PerspectivePoint2D[RequiredPointCount];
        error = string.Empty;

        for (var i = 0; i < RequiredPointCount; i++)
        {
            var spec = specs[i];
            if (!TryReadStrictDoubleParam(@operator, spec.XName, spec.DefaultX, out var x))
            {
                return Fail($"{label} 独立坐标参数 {spec.XName} 必须是有限数字。", out error);
            }

            if (!TryReadStrictDoubleParam(@operator, spec.YName, spec.DefaultY, out var y))
            {
                return Fail($"{label} 独立坐标参数 {spec.YName} 必须是有限数字。", out error);
            }

            points[i] = new PerspectivePoint2D(x, y);
        }

        return true;
    }

    private static bool TryParseJsonArray(JsonElement root, out PerspectivePoint2D[] points, out string error)
    {
        points = Array.Empty<PerspectivePoint2D>();
        return root.ValueKind == JsonValueKind.Array
            ? TryParseSequence(root.EnumerateArray().Cast<object?>(), out points, out error)
            : Fail("JSON 根节点必须是数组。", out error);
    }

    private static bool TryParseSequence(IEnumerable items, out PerspectivePoint2D[] points, out string error)
    {
        points = Array.Empty<PerspectivePoint2D>();
        error = string.Empty;
        var parsed = new List<PerspectivePoint2D>();
        var index = 0;
        foreach (var item in items)
        {
            if (!TryParsePointObject(item, index, out var pt, out error))
            {
                return false;
            }

            parsed.Add(pt);
            index++;
        }

        if (parsed.Count == 0)
        {
            return Fail("点集为空。", out error);
        }

        points = parsed.ToArray();
        return true;
    }

    private static bool TryParsePointObject(object? item, int index, out PerspectivePoint2D point, out string error)
    {
        point = default;
        error = string.Empty;
        switch (item)
        {
            case PerspectivePoint2D pp when double.IsFinite(pp.X) && double.IsFinite(pp.Y):
                point = pp;
                return true;
            case Position pos when double.IsFinite(pos.X) && double.IsFinite(pos.Y):
                point = new PerspectivePoint2D(pos.X, pos.Y);
                return true;
            case (double tx, double ty) when double.IsFinite(tx) && double.IsFinite(ty):
                point = new PerspectivePoint2D(tx, ty);
                return true;
            case (float fx, float fy) when float.IsFinite(fx) && float.IsFinite(fy):
                point = new PerspectivePoint2D(fx, fy);
                return true;
            case (int ix, int iy):
                point = new PerspectivePoint2D(ix, iy);
                return true;
            case JsonElement { ValueKind: JsonValueKind.Array } je when je.GetArrayLength() == 2 &&
                TryParseStrictDouble(je[0], out var jx) && TryParseStrictDouble(je[1], out var jy):
                point = new PerspectivePoint2D(jx, jy);
                return true;
            case JsonElement { ValueKind: JsonValueKind.Object } je when
                TryGetJsonProperty(je, out var ox, "x", "X") && TryGetJsonProperty(je, out var oy, "y", "Y"):
                point = new PerspectivePoint2D(ox, oy);
                return true;
            case IDictionary dict when
                TryGetDictCoord(dict, out var dx, "x", "X") && TryGetDictCoord(dict, out var dy, "y", "Y"):
                point = new PerspectivePoint2D(dx, dy);
                return true;
            case IReadOnlyDictionary<string, object> roDict when
                TryGetReadOnlyDictCoord(roDict, out var rdx, "x", "X") && TryGetReadOnlyDictCoord(roDict, out var rdy, "y", "Y"):
                point = new PerspectivePoint2D(rdx, rdy);
                return true;
            case IEnumerable nested when item is not (string or JsonElement or IDictionary):
                var coords = nested.Cast<object?>().Take(3).ToArray();
                if (coords.Length == 2 && TryParseStrictDouble(coords[0], out var ax) && TryParseStrictDouble(coords[1], out var ay))
                {
                    point = new PerspectivePoint2D(ax, ay);
                    return true;
                }

                break;
            case not null when item is not (string or JsonElement) &&
                TryReadMember(item, out var mx, "X", "x") && TryReadMember(item, out var my, "Y", "y"):
                point = new PerspectivePoint2D(mx, my);
                return true;
        }

        return Fail($"点集第 {index} 个元素无效或包含非有限坐标。", out error);
    }

    private static bool TryGetJsonProperty(JsonElement obj, out double value, string lower, string upper)
    {
        value = double.NaN;
        if (obj.TryGetProperty(lower, out var p) || obj.TryGetProperty(upper, out p))
        {
            return TryParseStrictDouble(p, out value);
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(lower, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseStrictDouble(prop.Value, out value);
            }
        }

        return false;
    }

    private static bool TryGetDictCoord(IDictionary dict, out double value, string lower, string upper)
    {
        value = double.NaN;
        if (dict.Contains(lower))
        {
            return TryParseStrictDouble(dict[lower], out value);
        }

        if (dict.Contains(upper))
        {
            return TryParseStrictDouble(dict[upper], out value);
        }

        foreach (DictionaryEntry entry in dict)
        {
            if (entry.Key is string key && key.Equals(lower, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseStrictDouble(entry.Value, out value);
            }
        }

        return false;
    }

    private static bool TryGetReadOnlyDictCoord(IReadOnlyDictionary<string, object> dict, out double value, string lower, string upper)
    {
        value = double.NaN;
        if (dict.TryGetValue(lower, out var raw) || dict.TryGetValue(upper, out raw))
        {
            return TryParseStrictDouble(raw, out value);
        }

        foreach (var kvp in dict)
        {
            if (kvp.Key.Equals(lower, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseStrictDouble(kvp.Value, out value);
            }
        }

        return false;
    }

    private static bool TryReadMember(object instance, out double value, string upper, string lower)
    {
        value = double.NaN;
        var type = instance.GetType();
        foreach (var name in new[] { upper, lower })
        {
            var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop is { CanRead: true } && prop.GetIndexParameters().Length == 0)
            {
                return TryParseStrictDouble(prop.GetValue(instance), out value);
            }

            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field is not null)
            {
                return TryParseStrictDouble(field.GetValue(instance), out value);
            }
        }

        return false;
    }

    private static double ComputeCross(PerspectivePoint2D a, PerspectivePoint2D b, PerspectivePoint2D c) =>
        ((b.X - a.X) * (c.Y - a.Y)) - ((c.X - a.X) * (b.Y - a.Y));

    private static bool SegmentsProperlyIntersect(
        PerspectivePoint2D a,
        PerspectivePoint2D b,
        PerspectivePoint2D c,
        PerspectivePoint2D d)
    {
        var c1 = ComputeCross(a, b, c);
        var c2 = ComputeCross(a, b, d);
        var c3 = ComputeCross(c, d, a);
        var c4 = ComputeCross(c, d, b);
        return ((c1 > 0.0 && c2 < 0.0) || (c1 < 0.0 && c2 > 0.0)) &&
               ((c3 > 0.0 && c4 < 0.0) || (c3 < 0.0 && c4 > 0.0));
    }

    private static bool TryComputeNormalizationTransform(
        IReadOnlyList<PerspectivePoint2D> points,
        out double scale,
        out double cx,
        out double cy)
    {
        cx = 0.0;
        cy = 0.0;
        scale = 0.0;

        for (var i = 0; i < RequiredPointCount; i++)
        {
            cx += points[i].X;
            cy += points[i].Y;
        }

        cx *= 0.25;
        cy *= 0.25;

        var meanDist = 0.0;
        for (var i = 0; i < RequiredPointCount; i++)
        {
            meanDist += double.Hypot(points[i].X - cx, points[i].Y - cy);
        }

        meanDist *= 0.25;
        if (!double.IsFinite(meanDist) || meanDist <= 1e-12)
        {
            return false;
        }

        scale = Math.Sqrt(2.0) / meanDist;
        return double.IsFinite(scale) && scale > 0.0;
    }

    private static bool TrySolveLinearSystem8x8(double[,] augmented, out double[] solution)
    {
        const int n = 8;
        solution = new double[n];

        for (var col = 0; col < n; col++)
        {
            var pivotRow = col;
            var maxPivot = Math.Abs(augmented[col, col]);
            for (var row = col + 1; row < n; row++)
            {
                var candidate = Math.Abs(augmented[row, col]);
                if (candidate > maxPivot)
                {
                    maxPivot = candidate;
                    pivotRow = row;
                }
            }

            if (!double.IsFinite(maxPivot) || maxPivot <= 1e-12)
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var k = col; k <= n; k++)
                {
                    (augmented[col, k], augmented[pivotRow, k]) = (augmented[pivotRow, k], augmented[col, k]);
                }
            }

            var pivotVal = augmented[col, col];
            for (var row = col + 1; row < n; row++)
            {
                var factor = augmented[row, col] / pivotVal;
                augmented[row, col] = 0.0;
                for (var k = col + 1; k <= n; k++)
                {
                    augmented[row, k] -= factor * augmented[col, k];
                }
            }
        }

        for (var row = n - 1; row >= 0; row--)
        {
            var sum = augmented[row, n];
            for (var col = row + 1; col < n; col++)
            {
                sum -= augmented[row, col] * solution[col];
            }

            var val = sum / augmented[row, row];
            if (!double.IsFinite(val))
            {
                return false;
            }

            solution[row] = val;
        }

        return true;
    }

    private static double ComputeDeterminant3x3(double[,] m) =>
        (m[0, 0] * ((m[1, 1] * m[2, 2]) - (m[1, 2] * m[2, 1]))) -
        (m[0, 1] * ((m[1, 0] * m[2, 2]) - (m[1, 2] * m[2, 0]))) +
        (m[0, 2] * ((m[1, 0] * m[2, 1]) - (m[1, 1] * m[2, 0])));

    private static bool TryInvert3x3(double[,] m, double det, out double[,] inv)
    {
        inv = new double[3, 3];
        if (!double.IsFinite(det) || Math.Abs(det) <= 1e-15)
        {
            return false;
        }

        var invDet = 1.0 / det;
        inv[0, 0] = ((m[1, 1] * m[2, 2]) - (m[1, 2] * m[2, 1])) * invDet;
        inv[0, 1] = ((m[0, 2] * m[2, 1]) - (m[0, 1] * m[2, 2])) * invDet;
        inv[0, 2] = ((m[0, 1] * m[1, 2]) - (m[0, 2] * m[1, 1])) * invDet;

        inv[1, 0] = ((m[1, 2] * m[2, 0]) - (m[1, 0] * m[2, 2])) * invDet;
        inv[1, 1] = ((m[0, 0] * m[2, 2]) - (m[0, 2] * m[2, 0])) * invDet;
        inv[1, 2] = ((m[0, 2] * m[1, 0]) - (m[0, 0] * m[1, 2])) * invDet;

        inv[2, 0] = ((m[1, 0] * m[2, 1]) - (m[1, 1] * m[2, 0])) * invDet;
        inv[2, 1] = ((m[0, 1] * m[2, 0]) - (m[0, 0] * m[2, 1])) * invDet;
        inv[2, 2] = ((m[0, 0] * m[1, 1]) - (m[0, 1] * m[1, 0])) * invDet;

        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                if (!double.IsFinite(inv[r, c]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static double MaxAbsElement(double[,] m)
    {
        var max = 0.0;
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                var abs = Math.Abs(m[r, c]);
                if (abs > max) max = abs;
            }
        }

        return max;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class PerspectiveTransformImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Cv2.WarpPerspective resamples 1/3/4-channel images natively while preserving source depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain; out-of-bounds pixels fill with constant zero.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Two-channel images are not admitted for spatial perspective resampling.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Cv2.WarpPerspective linear interpolation does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits native OpenCvSharp WarpPerspective depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
