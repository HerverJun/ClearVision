// SparseGradientShapeEngine.cs
// Steger 风格多尺度稀疏梯度形状匹配核心引擎（纯托管零原生库依赖，支持空间-姿态联合金字塔粗精追踪）

using System.Buffers;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 模板稀疏边缘点（相对模板中心的坐标与单位梯度方向向量）。
/// </summary>
internal readonly record struct SparseEdgePoint(float Dx, float Dy, float Ux, float Uy);

/// <summary>
/// 经解析旋转缩放后的稀疏边缘点（预取整像素偏移 + 旋转后的单位梯度向量）。
/// </summary>
internal readonly record struct TransformedEdgePoint(int OffsetX, int OffsetY, float Ux, float Uy);

/// <summary>
/// 稀疏梯度形状模型（对应单一金字塔层）。
/// </summary>
internal sealed class SparseEdgeModel
{
    public int Width { get; }
    public int Height { get; }
    public float OriginX { get; }
    public float OriginY { get; }
    public SparseEdgePoint[] Points { get; }

    public SparseEdgeModel(int width, int height, SparseEdgePoint[] points)
        : this(width, height, points, width * 0.5f, height * 0.5f)
    {
    }

    public SparseEdgeModel(int width, int height, SparseEdgePoint[] points, float originX, float originY)
    {
        Width = width;
        Height = height;
        OriginX = originX;
        OriginY = originY;
        Points = points;
    }

    /// <summary>
    /// 按与 OpenCV GetRotationMatrix2D 一致的符号约定（正角为逆时针，图像 Y 轴向下）
    /// 对稀疏点集执行解析旋转缩放，零图像插值模糊、零黑边 Mask。
    /// </summary>
    public void TransformTo(double angleDeg, double scale, Span<TransformedEdgePoint> destination)
    {
        var rad = angleDeg * (Math.PI / 180.0);
        var cos = (float)Math.Cos(rad);
        var sin = (float)Math.Sin(rad);
        var s = (float)scale;

        var pts = Points;
        for (var i = 0; i < pts.Length; i++)
        {
            var p = pts[i];
            var rx = s * ((p.Dx * cos) + (p.Dy * sin));
            var ry = s * ((-p.Dx * sin) + (p.Dy * cos));
            var rux = (p.Ux * cos) + (p.Uy * sin);
            var ruy = (-p.Ux * sin) + (p.Uy * cos);
            destination[i] = new TransformedEdgePoint(
                (int)MathF.Round(rx, MidpointRounding.AwayFromZero),
                (int)MathF.Round(ry, MidpointRounding.AwayFromZero),
                rux,
                ruy);
        }
    }

    /// <summary>
    /// 将模型整数锚点坐标 (OriginX, OriginY) 换算为模板几何中心 (Width * 0.5, Height * 0.5) 的旋转缩放偏移量。
    /// </summary>
    public (double OffsetX, double OffsetY) ComputeAnchorToCenterOffset(double angleDeg, double scale)
    {
        var dx = (Width * 0.5) - OriginX;
        var dy = (Height * 0.5) - OriginY;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9)
        {
            return (0.0, 0.0);
        }

        var rad = angleDeg * (Math.PI / 180.0);
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return (
            scale * ((dx * cos) + (dy * sin)),
            scale * ((-dx * sin) + (dy * cos)));
    }
}

/// <summary>
/// 逐像素局部归一化单位梯度场，免疫局部强反光与非均匀光照。
/// </summary>
internal sealed class UnitGradientField
{
    public int Width { get; }
    public int Height { get; }
    public float[] Gx { get; }
    public float[] Gy { get; }

    public UnitGradientField(int width, int height, float[] gx, float[] gy)
    {
        Width = width;
        Height = height;
        Gx = gx;
        Gy = gy;
    }
}

/// <summary>
/// 金字塔空间-姿态候选结果。
/// </summary>
internal sealed class SparseMatchCandidate
{
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public double Angle { get; set; }
    public double Scale { get; set; }
    public double Score { get; set; }
}

/// <summary>
/// 多尺度稀疏梯度形状匹配纯逻辑引擎。
/// </summary>
internal static class SparseGradientShapeEngine
{
    private const float LowContrastMagFloor = 4.0f;

    /// <summary>
    /// 从原始灰度缓冲区构建 3×3 高斯平滑 + Sobel 局部归一化单位梯度场（纯托管实现，不依赖 OpenCvSharp 原生库）。
    /// </summary>
    public static UnitGradientField BuildUnitGradientFieldFromGray(
        ReadOnlySpan<byte> gray,
        int width,
        int height,
        float minMagRatio = 0.12f,
        float minMagAbs = LowContrastMagFloor)
    {
        var count = width * height;
        if (width < 3 || height < 3 || gray.Length < count)
        {
            return new UnitGradientField(width, height, new float[Math.Max(0, count)], new float[Math.Max(0, count)]);
        }

        var smoothed = ArrayPool<float>.Shared.Rent(count);
        var gxRaw = ArrayPool<float>.Shared.Rent(count);
        var gyRaw = ArrayPool<float>.Shared.Rent(count);
        try
        {
            GaussianBlur3x3(gray, smoothed, width, height);
            ComputeSobel3x3(smoothed, gxRaw, gyRaw, width, height);
            return BuildUnitGradientFieldFromSobel(
                gxRaw.AsSpan(0, count),
                gyRaw.AsSpan(0, count),
                width,
                height,
                minMagRatio,
                minMagAbs);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(smoothed);
            ArrayPool<float>.Shared.Return(gxRaw);
            ArrayPool<float>.Shared.Return(gyRaw);
        }
    }

    /// <summary>
    /// 从已算好的 Sobel (gx, gy) 构建逐像素局部归一化单位梯度场。
    /// 使用 95 分位自适应门限抑噪，避免单点高光尖峰压扁全图梯度。
    /// </summary>
    public static UnitGradientField BuildUnitGradientFieldFromSobel(
        ReadOnlySpan<float> gxRaw,
        ReadOnlySpan<float> gyRaw,
        int width,
        int height,
        float minMagRatio = 0.12f,
        float minMagAbs = LowContrastMagFloor)
    {
        var count = width * height;
        var gxU = new float[count];
        var gyU = new float[count];
        if (count == 0)
        {
            return new UnitGradientField(width, height, gxU, gyU);
        }

        var mags = ArrayPool<float>.Shared.Rent(count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var x = gxRaw[i];
                var y = gyRaw[i];
                mags[i] = MathF.Sqrt((x * x) + (y * y));
            }

            var p95 = EstimatePercentile(mags.AsSpan(0, count), 0.95);
            var magThreshold = MathF.Max(minMagAbs, minMagRatio * p95);

            for (var i = 0; i < count; i++)
            {
                var m = mags[i];
                if (m >= magThreshold)
                {
                    var inv = 1.0f / (m + 1e-6f);
                    gxU[i] = gxRaw[i] * inv;
                    gyU[i] = gyRaw[i] * inv;
                }
            }

            return new UnitGradientField(width, height, gxU, gyU);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(mags);
        }
    }

    /// <summary>
    /// 从灰度缓冲区直接提取模板稀疏边缘点集（带 3×3 梯度方向非极大值抑制）。
    /// </summary>
    public static SparseEdgeModel ExtractSparseModelFromGray(
        ReadOnlySpan<byte> tmplGray,
        int width,
        int height,
        int maxPoints = 260,
        float minMagAbs = 15.0f)
    {
        var count = width * height;
        if (width < 5 || height < 5 || tmplGray.Length < count)
        {
            return new SparseEdgeModel(width, height, Array.Empty<SparseEdgePoint>());
        }

        var smoothed = ArrayPool<float>.Shared.Rent(count);
        var gxRaw = ArrayPool<float>.Shared.Rent(count);
        var gyRaw = ArrayPool<float>.Shared.Rent(count);
        try
        {
            GaussianBlur3x3(tmplGray, smoothed, width, height);
            ComputeSobel3x3(smoothed, gxRaw, gyRaw, width, height);
            return ExtractSparseModelFromSobel(
                gxRaw.AsSpan(0, count),
                gyRaw.AsSpan(0, count),
                ReadOnlySpan<byte>.Empty,
                width,
                height,
                maxPoints,
                minMagAbs);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(smoothed);
            ArrayPool<float>.Shared.Return(gxRaw);
            ArrayPool<float>.Shared.Return(gyRaw);
        }
    }

    /// <summary>
    /// 从 Sobel 梯度（可选配合 Canny 细化掩码）提取高置信稀疏边缘点集。
    /// </summary>
    public static SparseEdgeModel ExtractSparseModelFromSobel(
        ReadOnlySpan<float> gxRaw,
        ReadOnlySpan<float> gyRaw,
        ReadOnlySpan<byte> optionalEdgeMask,
        int width,
        int height,
        int maxPoints = 260,
        float minMagAbs = 15.0f)
    {
        var count = width * height;
        if (width < 5 || height < 5 || gxRaw.Length < count || gyRaw.Length < count)
        {
            return new SparseEdgeModel(width, height, Array.Empty<SparseEdgePoint>());
        }

        var mags = ArrayPool<float>.Shared.Rent(count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var x = gxRaw[i];
                var y = gyRaw[i];
                mags[i] = MathF.Sqrt((x * x) + (y * y));
            }

            // 排除最外圈 2px，避免模板裁切边界产生伪梯度
            var border = Math.Min(2, Math.Min(width, height) / 4);
            var candidates = new List<(int X, int Y, float Mag)>(512);
            var hasEdgeMask = optionalEdgeMask.Length >= count;

            var p88 = EstimatePercentile(mags.AsSpan(0, count), 0.88);
            var ridgeFloor = MathF.Max(minMagAbs, p88 * 0.45f);

            for (var y = border; y < height - border; y++)
            {
                var row = y * width;
                for (var x = border; x < width - border; x++)
                {
                    var idx = row + x;
                    var mag = mags[idx];
                    if (mag < minMagAbs)
                    {
                        continue;
                    }

                    if (hasEdgeMask)
                    {
                        if (optionalEdgeMask[idx] == 0)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        if (mag < ridgeFloor || !IsGradientRidgePoint(mags, gxRaw[idx], gyRaw[idx], x, y, width))
                        {
                            continue;
                        }
                    }

                    candidates.Add((x, y, mag));
                }
            }

            // 低对比度或细小模板兜底：放宽到 88 分位强梯度点，与场景单位梯度场下限保持一致
            if (candidates.Count < 20)
            {
                candidates.Clear();
                var fallbackTh = MathF.Max(LowContrastMagFloor, p88);
                for (var y = border; y < height - border; y++)
                {
                    var row = y * width;
                    for (var x = border; x < width - border; x++)
                    {
                        var mag = mags[row + x];
                        if (mag >= fallbackTh)
                        {
                            candidates.Add((x, y, mag));
                        }
                    }
                }
            }

            if (candidates.Count == 0)
            {
                return new SparseEdgeModel(width, height, Array.Empty<SparseEdgePoint>());
            }

            var targetCount = Math.Min(candidates.Count, Math.Max(20, maxPoints));
            var points = new SparseEdgePoint[targetCount];
            // 使用整数网格锚点，保证奇数尺寸模板在 0°/90°/scale=1 时偏移为精确整数，避免半像素舍入折叠
            var originX = width / 2;
            var originY = height / 2;

            for (var i = 0; i < targetCount; i++)
            {
                var srcIdx = targetCount == candidates.Count
                    ? i
                    : (int)((long)i * (candidates.Count - 1) / (targetCount - 1));
                var (x, y, mag) = candidates[srcIdx];
                var idx = (y * width) + x;
                var inv = 1.0f / (mag + 1e-6f);
                points[i] = new SparseEdgePoint(
                    x - originX,
                    y - originY,
                    gxRaw[idx] * inv,
                    gyRaw[idx] * inv);
            }

            return new SparseEdgeModel(width, height, points, originX, originY);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(mags);
        }
    }

    /// <summary>
    /// 2×2 盒式降采样灰度图（纯托管版本，供无 OpenCV 单元测试端到端构建金字塔）。
    /// </summary>
    public static (byte[] Data, int Width, int Height) PyrDownGray(ReadOnlySpan<byte> src, int width, int height)
    {
        var nw = width / 2;
        var nh = height / 2;
        var dst = new byte[nw * nh];
        for (var y = 0; y < nh; y++)
        {
            var sy = y * 2;
            var row0 = sy * width;
            var row1 = (sy + 1) * width;
            var dstRow = y * nw;
            for (var x = 0; x < nw; x++)
            {
                var sx = x * 2;
                var sum = src[row0 + sx] + src[row0 + sx + 1] + src[row1 + sx] + src[row1 + sx + 1];
                dst[dstRow + x] = (byte)((sum + 2) >> 2);
            }
        }

        return (dst, nw, nh);
    }

    /// <summary>
    /// 顶层全图粗搜（纯托管版本，按步长扫描顶层单位梯度场并返回 Top-K 空间+姿态候选）。
    /// </summary>
    public static List<SparseMatchCandidate> SearchCoarseLevel(
        UnitGradientField field,
        SparseEdgeModel model,
        IReadOnlyList<double> angles,
        IReadOnlyList<double> scales,
        double coarseMinScore,
        bool ignorePolarity,
        int maxCandidates = 10,
        int spatialStride = 1)
    {
        if (model.Points.Length == 0 || field.Width <= 0 || field.Height <= 0)
        {
            return new List<SparseMatchCandidate>();
        }

        var stride = Math.Max(1, spatialStride);
        var transformed = ArrayPool<TransformedEdgePoint>.Shared.Rent(model.Points.Length);
        var raw = new List<SparseMatchCandidate>();

        try
        {
            var span = transformed.AsSpan(0, model.Points.Length);
            foreach (var angle in angles)
            {
                foreach (var scale in scales)
                {
                    model.TransformTo(angle, scale, span);
                    ComputeBoundingMargins(span, out var minDx, out var maxDx, out var minDy, out var maxDy);

                    var xStart = Math.Max(0, -minDx);
                    var xEnd = Math.Min(field.Width - 1, field.Width - 1 - maxDx);
                    var yStart = Math.Max(0, -minDy);
                    var yEnd = Math.Min(field.Height - 1, field.Height - 1 - maxDy);
                    if (xStart > xEnd || yStart > yEnd)
                    {
                        continue;
                    }

                    // 每个姿态保留 Top-3 空间分离的局部峰值，防止高分干扰件在顶层挤掉被遮挡的真实目标
                    const int peaksPerPose = 3;
                    const double minPeakDistSq = 25.0; // 5px 空间分离
                    var posePeaks = new List<(int X, int Y, double Score)>(peaksPerPose + 1);

                    for (var cy = yStart; cy <= yEnd; cy += stride)
                    {
                        for (var cx = xStart; cx <= xEnd; cx += stride)
                        {
                            var sc = EvaluateSinglePoint(field, span, cx, cy, ignorePolarity);
                            if (sc < coarseMinScore)
                            {
                                continue;
                            }

                            var merged = false;
                            for (var k = 0; k < posePeaks.Count; k++)
                            {
                                var dx = cx - posePeaks[k].X;
                                var dy = cy - posePeaks[k].Y;
                                if ((dx * dx) + (dy * dy) < minPeakDistSq)
                                {
                                    if (sc > posePeaks[k].Score)
                                    {
                                        posePeaks[k] = (cx, cy, sc);
                                    }

                                    merged = true;
                                    break;
                                }
                            }

                            if (!merged)
                            {
                                if (posePeaks.Count < peaksPerPose)
                                {
                                    posePeaks.Add((cx, cy, sc));
                                }
                                else
                                {
                                    var minIdx = 0;
                                    for (var k = 1; k < posePeaks.Count; k++)
                                    {
                                        if (posePeaks[k].Score < posePeaks[minIdx].Score)
                                        {
                                            minIdx = k;
                                        }
                                    }

                                    if (sc > posePeaks[minIdx].Score)
                                    {
                                        posePeaks[minIdx] = (cx, cy, sc);
                                    }
                                }
                            }
                        }
                    }

                    foreach (var pk in posePeaks)
                    {
                        raw.Add(new SparseMatchCandidate
                        {
                            CenterX = pk.X,
                            CenterY = pk.Y,
                            Angle = angle,
                            Scale = scale,
                            Score = pk.Score
                        });
                    }
                }
            }
        }
        finally
        {
            ArrayPool<TransformedEdgePoint>.Shared.Return(transformed);
        }

        return DeduplicateCandidates(raw, minCenterDistance: 6.0, angleTolerance: 8.0, maxCandidates: maxCandidates);
    }

    /// <summary>
    /// 细层真正的「空间小窗口 × 局部姿态邻域」稀疏点集追踪。
    /// 不再全图重算 MatchTemplate，复杂度从 O(W*H*A*S) 降至 O(M * window^2 * localPose * K)。
    /// </summary>
    public static List<SparseMatchCandidate> TrackFineLevel(
        UnitGradientField field,
        SparseEdgeModel model,
        IReadOnlyList<SparseMatchCandidate> coarseCandidates,
        double angleStart,
        double angleEnd,
        double angleStep,
        double scaleMin,
        double scaleMax,
        double scaleStep,
        int searchRadius,
        bool isFinalLevel,
        bool ignorePolarity,
        int maxOutputCandidates,
        double dedupCenterDistance,
        double centerScaleFactor = 2.0)
    {
        if (coarseCandidates.Count == 0 || model.Points.Length == 0)
        {
            return new List<SparseMatchCandidate>();
        }

        var transformed = ArrayPool<TransformedEdgePoint>.Shared.Rent(model.Points.Length);
        var nextCandidates = new List<SparseMatchCandidate>(coarseCandidates.Count);
        var winSize = (searchRadius * 2) + 1;
        var scoreGrid = ArrayPool<double>.Shared.Rent(winSize * winSize);

        try
        {
            var span = transformed.AsSpan(0, model.Points.Length);

            foreach (var cand in coarseCandidates)
            {
                var baseCx = (int)Math.Round(cand.CenterX * centerScaleFactor);
                var baseCy = (int)Math.Round(cand.CenterY * centerScaleFactor);

                var x0 = Math.Max(0, baseCx - searchRadius);
                var x1 = Math.Min(field.Width - 1, baseCx + searchRadius);
                var y0 = Math.Max(0, baseCy - searchRadius);
                var y1 = Math.Min(field.Height - 1, baseCy + searchRadius);
                if (x0 > x1 || y0 > y1)
                {
                    continue;
                }

                var wCols = x1 - x0 + 1;
                var wRows = y1 - y0 + 1;

                var localAngles = BuildLocalRange(cand.Angle, 2.0 * angleStep, angleStart, angleEnd, angleStep);
                var localScales = BuildLocalRange(cand.Scale, scaleStep, scaleMin, scaleMax, scaleStep);

                SparseMatchCandidate? bestLocal = null;
                var bestPeakX = 0;
                var bestPeakY = 0;

                foreach (var ang in localAngles)
                {
                    foreach (var sc in localScales)
                    {
                        model.TransformTo(ang, sc, span);
                        double peakScore = -2.0;
                        int peakCol = 0;
                        int peakRow = 0;

                        for (var r = 0; r < wRows; r++)
                        {
                            var cy = y0 + r;
                            var rowOffset = r * wCols;
                            for (var c = 0; c < wCols; c++)
                            {
                                var cx = x0 + c;
                                var score = EvaluateSinglePoint(field, span, cx, cy, ignorePolarity);
                                scoreGrid[rowOffset + c] = score;
                                if (score > peakScore)
                                {
                                    peakScore = score;
                                    peakCol = c;
                                    peakRow = r;
                                }
                            }
                        }

                        if (bestLocal == null || peakScore > bestLocal.Score)
                        {
                            bestPeakX = x0 + peakCol;
                            bestPeakY = y0 + peakRow;
                            double subX = bestPeakX;
                            double subY = bestPeakY;
                            if (isFinalLevel && peakCol > 0 && peakCol < wCols - 1 && peakRow > 0 && peakRow < wRows - 1)
                            {
                                var (dx, dy) = RefineSubpixel3x3(scoreGrid, wCols, peakCol, peakRow);
                                subX += dx;
                                subY += dy;
                            }

                            bestLocal = new SparseMatchCandidate
                            {
                                CenterX = subX,
                                CenterY = subY,
                                Angle = ang,
                                Scale = sc,
                                Score = peakScore
                            };
                        }
                    }
                }

                if (bestLocal != null)
                {
                    if (isFinalLevel && angleEnd > angleStart + 1e-6)
                    {
                        RefineSubangle(field, model, span, bestLocal, bestPeakX, bestPeakY, angleStart, angleEnd, angleStep, ignorePolarity);
                    }

                    if (isFinalLevel)
                    {
                        var (centerDx, centerDy) = model.ComputeAnchorToCenterOffset(bestLocal.Angle, bestLocal.Scale);
                        bestLocal.CenterX += centerDx;
                        bestLocal.CenterY += centerDy;
                    }

                    nextCandidates.Add(bestLocal);
                }
            }
        }
        finally
        {
            ArrayPool<TransformedEdgePoint>.Shared.Return(transformed);
            ArrayPool<double>.Shared.Return(scoreGrid);
        }

        return DeduplicateCandidates(
            nextCandidates,
            dedupCenterDistance,
            angleTolerance: 360.0,
            maxCandidates: maxOutputCandidates,
            scaleDistanceByCandidate: true);
    }

    /// <summary>
    /// 按分数降序执行空间中心距与角度去重（确定性排序）。
    /// </summary>
    public static List<SparseMatchCandidate> DeduplicateCandidates(
        List<SparseMatchCandidate> candidates,
        double minCenterDistance,
        double angleTolerance,
        int maxCandidates,
        bool scaleDistanceByCandidate = false)
    {
        if (candidates.Count == 0)
        {
            return new List<SparseMatchCandidate>();
        }

        var sorted = candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.CenterY)
            .ThenBy(c => c.CenterX)
            .ThenBy(c => c.Angle)
            .ThenBy(c => c.Scale)
            .ToList();

        var kept = new List<SparseMatchCandidate>(Math.Min(maxCandidates, sorted.Count));

        foreach (var cand in sorted)
        {
            var suppressed = false;
            foreach (var existing in kept)
            {
                var dx = cand.CenterX - existing.CenterX;
                var dy = cand.CenterY - existing.CenterY;
                var effectiveDist = scaleDistanceByCandidate
                    ? Math.Max(3.0, minCenterDistance * Math.Max(0.1, Math.Min(cand.Scale, existing.Scale)))
                    : minCenterDistance;
                var closeInSpace = ((dx * dx) + (dy * dy)) < (effectiveDist * effectiveDist);
                var closeInAngle = Math.Abs(cand.Angle - existing.Angle) <= angleTolerance;
                if (closeInSpace && closeInAngle)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                kept.Add(cand);
                if (kept.Count >= maxCandidates)
                {
                    break;
                }
            }
        }

        return kept;
    }

    /// <summary>
    /// 计算模板自定义参考原点在目标旋转缩放后的相对中心偏移量。
    /// </summary>
    public static (double OffsetX, double OffsetY) ComputeRotatedReferenceOffset(
        double angleDeg,
        double scale,
        double templateWidth,
        double templateHeight,
        double originX,
        double originY)
    {
        var dx = originX - (templateWidth * 0.5);
        var dy = originY - (templateHeight * 0.5);
        var rad = angleDeg * (Math.PI / 180.0);
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return (
            scale * ((dx * cos) + (dy * sin)),
            scale * ((-dx * sin) + (dy * cos)));
    }

    /// <summary>
    /// 在单个中心点 (cx, cy) 上计算稀疏模型的平均梯度点积得分。
    /// </summary>
    internal static double EvaluateSinglePoint(
        UnitGradientField field,
        ReadOnlySpan<TransformedEdgePoint> points,
        int cx,
        int cy,
        bool ignorePolarity)
    {
        var width = field.Width;
        var height = field.Height;
        var gx = field.Gx;
        var gy = field.Gy;
        double sum = 0.0;

        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i];
            var px = cx + p.OffsetX;
            var py = cy + p.OffsetY;
            if ((uint)px >= (uint)width || (uint)py >= (uint)height)
            {
                continue;
            }

            var idx = (py * width) + px;
            var dot = (gx[idx] * p.Ux) + (gy[idx] * p.Uy);
            sum += ignorePolarity ? Math.Abs(dot) : dot;
        }

        return sum / points.Length;
    }

    internal static double FitParabolicPeakOffset(double left, double center, double right)
    {
        // 仅当二次抛物线严格开口向下（局部极大值）时才拟合亚像素/亚角度偏移，避免凹谷反推
        var denom = left - (2.0 * center) + right;
        if (denom >= -1e-9)
        {
            return 0.0;
        }

        return Math.Clamp(0.5 * (left - right) / denom, -0.5, 0.5);
    }

    private static (double Dx, double Dy) RefineSubpixel3x3(double[] grid, int cols, int peakCol, int peakRow)
    {
        var center = grid[(peakRow * cols) + peakCol];
        var left = grid[(peakRow * cols) + peakCol - 1];
        var right = grid[(peakRow * cols) + peakCol + 1];
        var up = grid[((peakRow - 1) * cols) + peakCol];
        var down = grid[((peakRow + 1) * cols) + peakCol];

        var dx = FitParabolicPeakOffset(left, center, right);
        var dy = FitParabolicPeakOffset(up, center, down);
        return (dx, dy);
    }

    private static void RefineSubangle(
        UnitGradientField field,
        SparseEdgeModel model,
        Span<TransformedEdgePoint> scratch,
        SparseMatchCandidate candidate,
        int peakX,
        int peakY,
        double angleStart,
        double angleEnd,
        double angleStep,
        bool ignorePolarity)
    {
        var minusAngle = candidate.Angle - angleStep;
        var plusAngle = candidate.Angle + angleStep;
        if (minusAngle < angleStart - 1e-9 || plusAngle > angleEnd + 1e-9)
        {
            return;
        }

        model.TransformTo(minusAngle, candidate.Scale, scratch);
        var sMinus = EvaluateSinglePoint(field, scratch, peakX, peakY, ignorePolarity);

        model.TransformTo(plusAngle, candidate.Scale, scratch);
        var sPlus = EvaluateSinglePoint(field, scratch, peakX, peakY, ignorePolarity);

        var offset = FitParabolicPeakOffset(sMinus, candidate.Score, sPlus);
        if (Math.Abs(offset) > 0.0)
        {
            var delta = offset * angleStep;
            candidate.Angle = Math.Round(Math.Clamp(candidate.Angle + delta, angleStart, angleEnd), 3);
        }
    }

    internal static List<double> BuildLocalRange(double center, double halfSpan, double minBound, double maxBound, double step)
    {
        var safeStep = Math.Max(0.01, step);
        var start = Math.Max(minBound, center - halfSpan);
        var end = Math.Min(maxBound, center + halfSpan);
        var values = new List<double>();
        for (var v = start; v <= end + 1e-9; v += safeStep)
        {
            values.Add(Math.Round(v, 4));
        }

        // 区间被边界裁剪时，始终保留候选自身姿态值，避免精修网格跳过粗层已命中的精确角度/尺度
        var clampedCenter = Math.Round(Math.Clamp(center, minBound, maxBound), 4);
        if (!values.Any(v => Math.Abs(v - clampedCenter) < 1e-6))
        {
            values.Add(clampedCenter);
            values.Sort();
        }

        return values;
    }

    private static void ComputeBoundingMargins(
        ReadOnlySpan<TransformedEdgePoint> points,
        out int minDx,
        out int maxDx,
        out int minDy,
        out int maxDy)
    {
        minDx = int.MaxValue;
        maxDx = int.MinValue;
        minDy = int.MaxValue;
        maxDy = int.MinValue;

        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (p.OffsetX < minDx) minDx = p.OffsetX;
            if (p.OffsetX > maxDx) maxDx = p.OffsetX;
            if (p.OffsetY < minDy) minDy = p.OffsetY;
            if (p.OffsetY > maxDy) maxDy = p.OffsetY;
        }
    }

    private static bool IsGradientRidgePoint(float[] mags, float gx, float gy, int x, int y, int width)
    {
        var mag = mags[(y * width) + x];
        var angle = MathF.Atan2(gy, gx) * (180.0f / MathF.PI);
        if (angle < 0) angle += 180.0f;

        float n1, n2;
        if (angle < 22.5f || angle >= 157.5f)
        {
            n1 = mags[(y * width) + (x - 1)];
            n2 = mags[(y * width) + (x + 1)];
        }
        else if (angle < 67.5f)
        {
            n1 = mags[((y + 1) * width) + (x + 1)];
            n2 = mags[((y - 1) * width) + (x - 1)];
        }
        else if (angle < 112.5f)
        {
            n1 = mags[((y - 1) * width) + x];
            n2 = mags[((y + 1) * width) + x];
        }
        else
        {
            n1 = mags[((y - 1) * width) + (x + 1)];
            n2 = mags[((y + 1) * width) + (x - 1)];
        }

        return mag >= n1 && mag >= n2;
    }

    private static void GaussianBlur3x3(ReadOnlySpan<byte> src, float[] dst, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var ym = Math.Max(0, y - 1) * width;
            var y0 = y * width;
            var yp = Math.Min(height - 1, y + 1) * width;
            for (var x = 0; x < width; x++)
            {
                var xm = Math.Max(0, x - 1);
                var xp = Math.Min(width - 1, x + 1);
                var val =
                    src[ym + xm] + (2 * src[ym + x]) + src[ym + xp] +
                    (2 * src[y0 + xm]) + (4 * src[y0 + x]) + (2 * src[y0 + xp]) +
                    src[yp + xm] + (2 * src[yp + x]) + src[yp + xp];
                dst[y0 + x] = val * (1.0f / 16.0f);
            }
        }
    }

    private static void ComputeSobel3x3(float[] src, float[] gx, float[] gy, int width, int height)
    {
        Array.Clear(gx, 0, width * height);
        Array.Clear(gy, 0, width * height);

        for (var y = 1; y < height - 1; y++)
        {
            var ym = (y - 1) * width;
            var y0 = y * width;
            var yp = (y + 1) * width;
            for (var x = 1; x < width - 1; x++)
            {
                var xm = x - 1;
                var xp = x + 1;
                gx[y0 + x] =
                    -src[ym + xm] + src[ym + xp]
                    - (2.0f * src[y0 + xm]) + (2.0f * src[y0 + xp])
                    - src[yp + xm] + src[yp + xp];
                gy[y0 + x] =
                    -src[ym + xm] - (2.0f * src[ym + x]) - src[ym + xp]
                    + src[yp + xm] + (2.0f * src[yp + x]) + src[yp + xp];
            }
        }
    }

    private static float EstimatePercentile(ReadOnlySpan<float> values, double percentile)
    {
        if (values.Length == 0)
        {
            return 0.0f;
        }

        // 采样最多 8192 点估算分位数，O(1) 极快且不受图像分辨率拖累
        var step = Math.Max(1, values.Length / 8192);
        var sampleCount = (values.Length + step - 1) / step;
        var sample = ArrayPool<float>.Shared.Rent(sampleCount);
        try
        {
            var k = 0;
            for (var i = 0; i < values.Length; i += step)
            {
                sample[k++] = values[i];
            }

            Array.Sort(sample, 0, k);
            var idx = Math.Clamp((int)(percentile * (k - 1)), 0, k - 1);
            return sample[idx];
        }
        finally
        {
            ArrayPool<float>.Shared.Return(sample);
        }
    }
}
