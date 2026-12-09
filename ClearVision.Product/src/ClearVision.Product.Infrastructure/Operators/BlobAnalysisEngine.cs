// BlobAnalysisEngine.cs
// 纯托管工业级 Blob 连通域增强分析引擎（零 OpenCV 依赖）：
// 1. 盒式积分图快速平滑的 HALCON dyn_threshold 风格局部背景差分阈值与 DirectBinary 直通分割；
// 2. 基于 Felzenszwalb-Huttenlocher 精确欧氏距离变换（EDT）与局部峰值种子的优先队列分水岭粘连拆分；
// 3. Monotone Chain 凸包 + 旋转卡尺最小面积外接矩形（OBB）计算旋转不变矩形度、姿态角与长宽比。

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 旋转最小面积外接矩形（Oriented Bounding Box）纯托管几何指标。
/// </summary>
public readonly record struct OrientedBoundingBoxMetrics(
    double CenterX,
    double CenterY,
    double MajorLength,
    double MinorLength,
    double AngleDegrees,
    double OrientedRectangularity,
    double AspectRatio);

/// <summary>
/// 纯托管 Blob 分割、分水岭拆分与旋转几何计算核心引擎（零 OpenCV 依赖，可在任意跨平台托管环境单测与执行）。
/// </summary>
public static class BlobAnalysisEngine
{
    private const double NumericalEpsilon = 1e-9;

    /// <summary>
    /// HALCON dyn_threshold 风格局部动态背景差分二值化：
    /// 使用 2 趟积分图盒式均值近似高斯局部背景，仅当前景与局部背景温差严格超过 dynamicOffset 时置 255，
    /// 彻底解决斜射光照不均、极小占比缺陷被全局 Otsu 漏检、以及纯背景良品图（OK 件）被 Otsu 强行切分误报的问题。
    /// </summary>
    public static byte[] SegmentDynamicLocal(
        ReadOnlySpan<byte> gray,
        int width,
        int height,
        int bgKernelSize,
        double dynamicOffset,
        bool detectDarkObjects,
        CancellationToken cancellationToken = default)
    {
        if (width <= 0 || height <= 0)
        {
            return Array.Empty<byte>();
        }

        var pixelCount = width * height;
        if (gray.Length < pixelCount)
        {
            throw new ArgumentException("Grayscale buffer length is smaller than width * height.", nameof(gray));
        }

        var radius = Math.Max(1, Math.Clamp(bgKernelSize, 3, 511) / 2);
        var effectiveOffset = double.IsFinite(dynamicOffset) ? Math.Max(0.0, dynamicOffset) : 15.0;

        // 两趟盒式滤波（Box -> Tent 平滑）逼近高斯背景，消除单趟盒式滤波的方形振铃伪影，且全程 O(W*H) 与核半径无关
        var pass1 = ComputeBoxMean(gray, width, height, radius, cancellationToken);
        var bg = ComputeBoxMeanFloat(pass1, width, height, Math.Max(1, radius / 2), cancellationToken);

        var binary = new byte[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            if ((i & 0x3FFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var diff = detectDarkObjects
                ? bg[i] - gray[i]
                : gray[i] - bg[i];
            binary[i] = diff > effectiveOffset ? (byte)255 : (byte)0;
        }

        return binary;
    }

    /// <summary>
    /// 直通二值分割（DirectBinary）：适用于上游已通过自定义阈值/深度学习掩码完成二值化的图像，避免二次 Otsu 在全黑/全白或极端占比掩码上误翻转。
    /// </summary>
    public static byte[] SegmentDirectBinary(
        ReadOnlySpan<byte> gray,
        int width,
        int height,
        bool detectDarkObjects,
        byte binaryCutoff = 127)
    {
        if (width <= 0 || height <= 0)
        {
            return Array.Empty<byte>();
        }

        var pixelCount = width * height;
        if (gray.Length < pixelCount)
        {
            throw new ArgumentException("Grayscale buffer length is smaller than width * height.", nameof(gray));
        }

        var binary = new byte[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            var isForeground = detectDarkObjects
                ? gray[i] <= binaryCutoff
                : gray[i] > binaryCutoff;
            binary[i] = isForeground ? (byte)255 : (byte)0;
        }

        return binary;
    }

    /// <summary>
    /// 基于精确欧氏距离变换（Felzenszwalb-Huttenlocher O(N) EDT）与局部峰值种子的分水岭粘连拆分。
    /// 对每个独立连通域按其自身最大内切半径自适应判定峰值门限（dist >= componentMaxDist * distRatio），
    /// 避免大小不一的零件混排时小零件因全局最大距离过高而丢失种子。
    /// </summary>
    /// <returns>标签矩阵（0 为背景，1..LabelCount 为拆分后的独立前景区域）及前景最大标签数。</returns>
    public static (int[] Labels, int LabelCount) SplitTouchingBlobsWatershed(
        ReadOnlySpan<byte> binary,
        int width,
        int height,
        int minPeakDistance = 9,
        double minDistRatio = 0.45,
        CancellationToken cancellationToken = default)
    {
        if (width <= 0 || height <= 0)
        {
            return (Array.Empty<int>(), 0);
        }

        var pixelCount = width * height;
        if (binary.Length < pixelCount)
        {
            throw new ArgumentException("Binary buffer length is smaller than width * height.", nameof(binary));
        }

        // 1. 先提取基础 8 连通分量，用于按连通域自适应归一化距离峰值门限，并为无峰值退化连通域保底
        var (ccLabels, ccCount) = LabelConnectedComponents8(binary, width, height, cancellationToken);
        if (ccCount == 0)
        {
            return (ccLabels, 0);
        }

        // 2. 计算精确欧氏距离变换并进行轻量 3x3 高斯平滑抑制边界像素锯齿产生的伪双峰
        var rawDist = ComputeExactEuclideanDistanceTransform(binary, width, height, cancellationToken);
        var smoothDist = SmoothDistanceField3x3(rawDist, binary, width, height);

        var ccMaxDist = new float[ccCount + 1];
        for (var i = 0; i < pixelCount; i++)
        {
            var cc = ccLabels[i];
            if (cc > 0 && smoothDist[i] > ccMaxDist[cc])
            {
                ccMaxDist[cc] = smoothDist[i];
            }
        }

        // 3. 在滑窗内提取候选峰值平台，并对候选种子质心执行严格欧氏最小峰距非极大值抑制（NMS）：
        // 避免两个等高邻近峰同时等于滑窗局部最大值（dist == localMax）而绕过 minPeakDistance 产生过分割
        var clampedMinPeakDist = Math.Clamp(minPeakDistance, 3, 255);
        var peakRadius = Math.Max(1, clampedMinPeakDist / 2);
        var ratio = Math.Clamp(double.IsFinite(minDistRatio) ? minDistRatio : 0.45, 0.05, 0.95);
        var localMax = ComputeComponentLocalMaximum2D(smoothDist, ccLabels, ccCount, width, height, peakRadius, cancellationToken);

        var peakMask = new byte[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            var cc = ccLabels[i];
            if (cc <= 0)
            {
                continue;
            }

            var compMax = ccMaxDist[cc];
            var floor = Math.Max(1.0, compMax * ratio);
            if (smoothDist[i] >= floor && smoothDist[i] >= localMax[i] - 1e-4f)
            {
                peakMask[i] = 255;
            }
        }

        var (rawSeedLabels, rawSeedCount) = LabelConnectedComponents8(peakMask, width, height, cancellationToken);
        var (seedLabels, seedCount) = SuppressCloseSeedComponents(
            rawSeedLabels,
            rawSeedCount,
            ccLabels,
            smoothDist,
            width,
            clampedMinPeakDist);

        // 对极细长或未能产生种子的连通域，回退赋予单个连通种子以确保永不丢失原有前景
        var ccHasSeed = new bool[ccCount + 1];
        for (var i = 0; i < pixelCount; i++)
        {
            if (seedLabels[i] > 0)
            {
                ccHasSeed[ccLabels[i]] = true;
            }
        }

        var fallbackSeedForCc = new int[ccCount + 1];
        for (var cc = 1; cc <= ccCount; cc++)
        {
            if (!ccHasSeed[cc])
            {
                fallbackSeedForCc[cc] = ++seedCount;
            }
        }

        var labels = new int[pixelCount];
        var queue = new PriorityQueue<int, (float NegDist, int TieBreak)>();
        var tieCounter = 0;

        for (var i = 0; i < pixelCount; i++)
        {
            var cc = ccLabels[i];
            if (cc <= 0)
            {
                continue;
            }

            if (seedLabels[i] > 0)
            {
                labels[i] = seedLabels[i];
                queue.Enqueue(i, (-smoothDist[i], tieCounter++));
            }
            else if (fallbackSeedForCc[cc] > 0)
            {
                labels[i] = fallbackSeedForCc[cc];
            }
        }

        // 4. 沿距离场从峰顶向粘连鞍部作优先队列分水岭扩展（仅在 binary > 0 前景域内传播）
        ReadOnlySpan<int> dx8 = [-1, 0, 1, -1, 1, -1, 0, 1];
        ReadOnlySpan<int> dy8 = [-1, -1, -1, 0, 0, 1, 1, 1];
        var dequeueSteps = 0;

        while (queue.Count > 0)
        {
            if ((++dequeueSteps & 0x3FFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var idx = queue.Dequeue();
            var curLabel = labels[idx];
            var curCc = ccLabels[idx];
            var x = idx % width;
            var y = idx / width;

            for (var dir = 0; dir < 8; dir++)
            {
                var nx = x + dx8[dir];
                var ny = y + dy8[dir];
                if ((uint)nx >= (uint)width || (uint)ny >= (uint)height)
                {
                    continue;
                }

                var nIdx = (ny * width) + nx;
                if (labels[nIdx] == 0 && ccLabels[nIdx] == curCc)
                {
                    labels[nIdx] = curLabel;
                    queue.Enqueue(nIdx, (-smoothDist[nIdx], tieCounter++));
                }
            }
        }

        return (labels, seedCount);
    }

    /// <summary>
    /// 判断边界框是否触碰图像四周边框（用于 ExcludeBorderBlobs 剔除视野边缘截断的残缺件）。
    /// </summary>
    public static bool TouchesImageBorder(int left, int top, int width, int height, int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return false;
        }

        return left <= 0 ||
               top <= 0 ||
               (left + width) >= imageWidth ||
               (top + height) >= imageHeight;
    }

    /// <summary>
    /// 基于离散前景轮廓顶点集（或像素中心点集）计算旋转不变最小面积外接矩形（OBB）几何指标：
    /// 采用像素块四角扩展（[x-0.5, x+0.5] x [y-0.5, y+0.5]）消除单像素栅格宽度坍缩，
    /// 使任意旋转角度下的矩形实心目标的 OrientedRectangularity = pixelArea / (Major * Minor) 稳定逼近 1.0。
    /// </summary>
    public static OrientedBoundingBoxMetrics ComputeOrientedBoundingBox(
        ReadOnlySpan<(double X, double Y)> boundaryPoints,
        double pixelArea)
    {
        if (boundaryPoints.IsEmpty || pixelArea <= 0)
        {
            return new OrientedBoundingBoxMetrics(0, 0, 0, 0, 0, 0, 1.0);
        }

        // 将每个边界栅格像素扩展为其单位像素正方形的 4 个角点 (±0.5, ±0.5)，使 1xN 或任意栅格矩形的连续包络面积与离散像素计数严格对齐
        var expanded = new (double X, double Y)[boundaryPoints.Length * 4];
        var k = 0;
        for (var i = 0; i < boundaryPoints.Length; i++)
        {
            var px = boundaryPoints[i].X;
            var py = boundaryPoints[i].Y;
            expanded[k++] = (px - 0.5, py - 0.5);
            expanded[k++] = (px + 0.5, py - 0.5);
            expanded[k++] = (px + 0.5, py + 0.5);
            expanded[k++] = (px - 0.5, py + 0.5);
        }

        var hull = ComputeConvexHull(expanded);
        if (hull.Count < 3)
        {
            return new OrientedBoundingBoxMetrics(boundaryPoints[0].X, boundaryPoints[0].Y, 1.0, 1.0, 0.0, Math.Clamp(pixelArea, 0.0, 1.0), 1.0);
        }

        var bestArea = double.PositiveInfinity;
        var bestCenterX = 0.0;
        var bestCenterY = 0.0;
        var bestMajor = 1.0;
        var bestMinor = 1.0;
        var bestAngleDeg = 0.0;

        var n = hull.Count;
        for (var i = 0; i < n; i++)
        {
            var p0 = hull[i];
            var p1 = hull[(i + 1) % n];
            var ux = p1.X - p0.X;
            var uy = p1.Y - p0.Y;
            var len = Math.Sqrt((ux * ux) + (uy * uy));
            if (len <= NumericalEpsilon)
            {
                continue;
            }

            ux /= len;
            uy /= len;
            var vx = -uy;
            var vy = ux;

            var minU = double.PositiveInfinity;
            var maxU = double.NegativeInfinity;
            var minV = double.PositiveInfinity;
            var maxV = double.NegativeInfinity;

            for (var j = 0; j < n; j++)
            {
                var pt = hull[j];
                var u = (pt.X * ux) + (pt.Y * uy);
                var v = (pt.X * vx) + (pt.Y * vy);
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            var extentU = Math.Max(NumericalEpsilon, maxU - minU);
            var extentV = Math.Max(NumericalEpsilon, maxV - minV);
            var area = extentU * extentV;
            if (area < bestArea)
            {
                bestArea = area;
                var midU = 0.5 * (minU + maxU);
                var midV = 0.5 * (minV + maxV);
                bestCenterX = (midU * ux) + (midV * vx);
                bestCenterY = (midU * uy) + (midV * vy);

                double majorAxisX;
                double majorAxisY;
                if (extentU >= extentV)
                {
                    bestMajor = extentU;
                    bestMinor = extentV;
                    majorAxisX = ux;
                    majorAxisY = uy;
                }
                else
                {
                    bestMajor = extentV;
                    bestMinor = extentU;
                    majorAxisX = vx;
                    majorAxisY = vy;
                }

                // 归一化主轴方向角度到 [-90, 90) 度，消除 180° 翻转歧义
                var angle = Math.Atan2(majorAxisY, majorAxisX) * (180.0 / Math.PI);
                while (angle >= 90.0) angle -= 180.0;
                while (angle < -90.0) angle += 180.0;
                bestAngleDeg = angle;
            }
        }

        var obbArea = Math.Max(NumericalEpsilon, bestMajor * bestMinor);
        var orientedRect = Math.Clamp(pixelArea / obbArea, 0.0, 1.0);
        var aspectRatio = bestMinor > NumericalEpsilon ? bestMajor / bestMinor : 1.0;

        return new OrientedBoundingBoxMetrics(
            bestCenterX,
            bestCenterY,
            bestMajor,
            bestMinor,
            bestAngleDeg,
            orientedRect,
            aspectRatio);
    }

    /// <summary>
    /// 纯托管 8 连通域标记（返回 1..Count 标签矩阵）。
    /// </summary>
    public static (int[] Labels, int ComponentCount) LabelConnectedComponents8(
        ReadOnlySpan<byte> binary,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        var pixelCount = width * height;
        var labels = new int[pixelCount];
        var queue = new int[pixelCount];
        var currentLabel = 0;

        ReadOnlySpan<int> dx8 = [-1, 0, 1, -1, 1, -1, 0, 1];
        ReadOnlySpan<int> dy8 = [-1, -1, -1, 0, 0, 1, 1, 1];

        for (var i = 0; i < pixelCount; i++)
        {
            if (binary[i] == 0 || labels[i] != 0)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            currentLabel++;
            var head = 0;
            var tail = 0;
            labels[i] = currentLabel;
            queue[tail++] = i;

            while (head < tail)
            {
                var cur = queue[head++];
                var cx = cur % width;
                var cy = cur / width;

                for (var dir = 0; dir < 8; dir++)
                {
                    var nx = cx + dx8[dir];
                    var ny = cy + dy8[dir];
                    if ((uint)nx >= (uint)width || (uint)ny >= (uint)height)
                    {
                        continue;
                    }

                    var nIdx = (ny * width) + nx;
                    if (binary[nIdx] != 0 && labels[nIdx] == 0)
                    {
                        labels[nIdx] = currentLabel;
                        queue[tail++] = nIdx;
                    }
                }
            }
        }

        return (labels, currentLabel);
    }

    /// <summary>
    /// Felzenszwalb &amp; Huttenlocher (2012) 精确欧氏距离变换（O(W*H) 线性时间）。
    /// 前景像素距离为其到最近背景像素（binary == 0）或图像外边界的欧氏距离；故单像素孤立前景距离为 1.0。
    /// </summary>
    public static float[] ComputeExactEuclideanDistanceTransform(
        ReadOnlySpan<byte> binary,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        const double inf = 1e20;
        var padW = width + 2;
        var padH = height + 2;
        var grid = new double[padW * padH];

        // 外围补 1 圈背景零值，确保贴边粘连目标也能形成正确的内切圆距离场峰值
        for (var y = 0; y < height; y++)
        {
            var rowSrc = y * width;
            var rowDst = (y + 1) * padW;
            for (var x = 0; x < width; x++)
            {
                grid[rowDst + x + 1] = binary[rowSrc + x] != 0 ? inf : 0.0;
            }
        }

        // 垂直一维抛物线下包络（全程使用 double + 64 位宽乘积避免超宽线扫图像 >46,340 px 整数平方溢出与 float32 精度灾难性抵消）
        var maxDim = Math.Max(padW, padH);
        var f = new double[maxDim];
        var d = new double[maxDim];
        var v = new int[maxDim];
        var z = new double[maxDim + 1];

        for (var x = 0; x < padW; x++)
        {
            if ((x & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            for (var y = 0; y < padH; y++)
            {
                f[y] = grid[(y * padW) + x];
            }

            DistanceTransform1D(f, d, v, z, padH);

            for (var y = 0; y < padH; y++)
            {
                grid[(y * padW) + x] = d[y];
            }
        }

        // 水平一维抛物线下包络并开方还原内部图像
        var result = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            if ((y & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var rowPad = (y + 1) * padW;
            for (var x = 0; x < padW; x++)
            {
                f[x] = grid[rowPad + x];
            }

            DistanceTransform1D(f, d, v, z, padW);

            var rowOut = y * width;
            for (var x = 0; x < width; x++)
            {
                result[rowOut + x] = binary[rowOut + x] != 0 ? (float)Math.Sqrt(Math.Max(0.0, d[x + 1])) : 0f;
            }
        }

        return result;
    }

    private static void DistanceTransform1D(double[] f, double[] d, int[] v, double[] z, int n)
    {
        var k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;

        for (var q = 1; q < n; q++)
        {
            var qSq = (double)q * q;
            double s;
            while (true)
            {
                var vk = v[k];
                var vkSq = (double)vk * vk;
                s = ((f[q] - f[vk]) + (qSq - vkSq)) / (2.0 * ((double)q - vk));
                if (s > z[k])
                {
                    break;
                }

                k--;
            }

            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }

        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
            {
                k++;
            }

            var diff = (double)q - v[k];
            d[q] = (diff * diff) + f[v[k]];
        }
    }

    private static (int[] SeedLabels, int SeedCount) SuppressCloseSeedComponents(
        int[] rawSeedLabels,
        int rawSeedCount,
        int[] ccLabels,
        float[] smoothDist,
        int width,
        int minPeakDistance)
    {
        if (rawSeedCount <= 1)
        {
            return (rawSeedLabels, rawSeedCount);
        }

        var sumX = new double[rawSeedCount + 1];
        var sumY = new double[rawSeedCount + 1];
        var count = new int[rawSeedCount + 1];
        var peakVal = new float[rawSeedCount + 1];
        var parentCc = new int[rawSeedCount + 1];
        var maxCcId = 0;

        for (var i = 0; i < rawSeedLabels.Length; i++)
        {
            var s = rawSeedLabels[i];
            if (s <= 0)
            {
                continue;
            }

            sumX[s] += i % width;
            sumY[s] += i / width;
            count[s]++;
            var cc = ccLabels[i];
            parentCc[s] = cc;
            if (cc > maxCcId)
            {
                maxCcId = cc;
            }

            if (smoothDist[i] > peakVal[s])
            {
                peakVal[s] = smoothDist[i];
            }
        }

        var order = Enumerable.Range(1, rawSeedCount)
            .Where(s => count[s] > 0)
            .OrderByDescending(s => peakVal[s])
            .ThenByDescending(s => count[s])
            .ThenBy(s => s)
            .ToArray();

        // 按连通分量 ID 分桶存储已保留种子，避免多独立目标/噪声点场景下跨组件 O(K^2) 无效扫描
        var acceptedByCc = new List<(double Cx, double Cy)>?[maxCcId + 1];
        var minDistSq = (double)minPeakDistance * minPeakDistance;
        var remap = new int[rawSeedCount + 1];
        var nextSeedId = 0;

        foreach (var s in order)
        {
            var cx = sumX[s] / count[s];
            var cy = sumY[s] / count[s];
            var cc = parentCc[s];
            var bucket = acceptedByCc[cc];
            var suppressed = false;

            if (bucket != null)
            {
                for (var j = 0; j < bucket.Count; j++)
                {
                    var acc = bucket[j];
                    var dx = cx - acc.Cx;
                    var dy = cy - acc.Cy;
                    if ((dx * dx) + (dy * dy) < minDistSq)
                    {
                        suppressed = true;
                        break;
                    }
                }
            }

            if (!suppressed)
            {
                var id = ++nextSeedId;
                remap[s] = id;
                bucket ??= new List<(double Cx, double Cy)>(4);
                bucket.Add((cx, cy));
                acceptedByCc[cc] = bucket;
            }
        }

        var filtered = new int[rawSeedLabels.Length];
        for (var i = 0; i < rawSeedLabels.Length; i++)
        {
            var s = rawSeedLabels[i];
            if (s > 0 && remap[s] > 0)
            {
                filtered[i] = remap[s];
            }
        }

        return (filtered, nextSeedId);
    }

    private static float[] SmoothDistanceField3x3(float[] dist, ReadOnlySpan<byte> binary, int width, int height)
    {
        var outDist = new float[width * height];
        ReadOnlySpan<float> k1D = [0.25f, 0.5f, 0.25f];
        var temp = new float[width * height];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var xm1 = x > 0 ? x - 1 : 0;
                var xp1 = x + 1 < width ? x + 1 : width - 1;
                temp[row + x] = (k1D[0] * dist[row + xm1]) + (k1D[1] * dist[row + x]) + (k1D[2] * dist[row + xp1]);
            }
        }

        for (var y = 0; y < height; y++)
        {
            var ym1 = (y > 0 ? y - 1 : 0) * width;
            var y0 = y * width;
            var yp1 = (y + 1 < height ? y + 1 : height - 1) * width;
            for (var x = 0; x < width; x++)
            {
                outDist[y0 + x] = binary[y0 + x] != 0
                    ? (k1D[0] * temp[ym1 + x]) + (k1D[1] * temp[y0 + x]) + (k1D[2] * temp[yp1 + x])
                    : 0f;
            }
        }

        return outDist;
    }

    private static float[] ComputeComponentLocalMaximum2D(
        float[] src,
        int[] ccLabels,
        int ccCount,
        int width,
        int height,
        int radius,
        CancellationToken cancellationToken)
    {
        var pixelCount = width * height;
        var dst = new float[pixelCount];
        if (ccCount <= 0)
        {
            return dst;
        }

        // 先一次性统计每个连通分量的轴对齐外接框，仅在各连通分量自身局部 ROI 内掩码隔离计算 2D 滑窗最大值：
        // 彻底杜绝邻近独立大目标跨背景间隙压制细小粘连组件的距离场峰值，且避免全图空背景无效滑窗
        var minX = new int[ccCount + 1];
        var minY = new int[ccCount + 1];
        var maxX = new int[ccCount + 1];
        var maxY = new int[ccCount + 1];
        Array.Fill(minX, int.MaxValue);
        Array.Fill(minY, int.MaxValue);
        Array.Fill(maxX, int.MinValue);
        Array.Fill(maxY, int.MinValue);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var cc = ccLabels[row + x];
                if (cc <= 0)
                {
                    continue;
                }

                if (x < minX[cc]) minX[cc] = x;
                if (x > maxX[cc]) maxX[cc] = x;
                if (y < minY[cc]) minY[cc] = y;
                if (y > maxY[cc]) maxY[cc] = y;
            }
        }

        float[]? roiTemp = null;
        for (var cc = 1; cc <= ccCount; cc++)
        {
            if ((cc & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (minX[cc] > maxX[cc])
            {
                continue;
            }

            var xStart = minX[cc];
            var yStart = minY[cc];
            var bw = maxX[cc] - xStart + 1;
            var bh = maxY[cc] - yStart + 1;

            if (bw == 1 && bh == 1)
            {
                var idx = (yStart * width) + xStart;
                dst[idx] = src[idx];
                continue;
            }

            var roiLen = bw * bh;
            if (roiTemp == null || roiTemp.Length < roiLen)
            {
                roiTemp = new float[roiLen];
            }

            for (var ry = 0; ry < bh; ry++)
            {
                if ((ry & 0x7F) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var imgRow = (yStart + ry) * width;
                var roiRow = ry * bw;
                for (var rx = 0; rx < bw; rx++)
                {
                    var rx0 = Math.Max(0, rx - radius);
                    var rx1 = Math.Min(bw - 1, rx + radius);
                    var maxVal = 0f;
                    for (var xi = rx0; xi <= rx1; xi++)
                    {
                        var imgIdx = imgRow + xStart + xi;
                        if (ccLabels[imgIdx] == cc && src[imgIdx] > maxVal)
                        {
                            maxVal = src[imgIdx];
                        }
                    }

                    roiTemp[roiRow + rx] = maxVal;
                }
            }

            for (var ry = 0; ry < bh; ry++)
            {
                if ((ry & 0x7F) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var ry0 = Math.Max(0, ry - radius);
                var ry1 = Math.Min(bh - 1, ry + radius);
                var imgRow = (yStart + ry) * width;
                for (var rx = 0; rx < bw; rx++)
                {
                    var imgIdx = imgRow + xStart + rx;
                    if (ccLabels[imgIdx] != cc)
                    {
                        continue;
                    }

                    var maxVal = 0f;
                    for (var yi = ry0; yi <= ry1; yi++)
                    {
                        var v = roiTemp[(yi * bw) + rx];
                        if (v > maxVal)
                        {
                            maxVal = v;
                        }
                    }

                    dst[imgIdx] = maxVal;
                }
            }
        }

        return dst;
    }

    private static int ReflectIndex(int index, int length)
    {
        if (length <= 1)
        {
            return 0;
        }

        while (index < 0 || index >= length)
        {
            if (index < 0)
            {
                index = -index;
            }

            if (index >= length)
            {
                index = (2 * length) - index - 2;
            }
        }

        return index;
    }

    private static float[] ComputeBoxMean(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        int radius,
        CancellationToken cancellationToken)
    {
        var temp = new float[width * height];
        for (var i = 0; i < temp.Length; i++)
        {
            temp[i] = src[i];
        }

        return ComputeBoxMeanFloat(temp, width, height, radius, cancellationToken);
    }

    private static float[] ComputeBoxMeanFloat(
        ReadOnlySpan<float> src,
        int width,
        int height,
        int radius,
        CancellationToken cancellationToken)
    {
        // 采用对称镜像边界（Reflect101 等价）的一维可分离积分滑动均值：
        // 消除图像边角因截断单侧窗口导致的斜坡光照/渐晕二阶外推过冲，同时保持严格 O(W*H) 复杂度
        var winLen = (2 * radius) + 1;
        var invWin = 1.0 / winLen;
        var temp = new float[width * height];
        var dst = new float[width * height];

        var padW = width + (2 * radius);
        var rowPrefix = new double[padW + 1];

        for (var y = 0; y < height; y++)
        {
            if ((y & 0x7F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var srcRow = y * width;
            rowPrefix[0] = 0.0;
            for (var px = 0; px < padW; px++)
            {
                var sx = ReflectIndex(px - radius, width);
                rowPrefix[px + 1] = rowPrefix[px] + src[srcRow + sx];
            }

            for (var x = 0; x < width; x++)
            {
                temp[srcRow + x] = (float)((rowPrefix[x + winLen] - rowPrefix[x]) * invWin);
            }
        }

        var padH = height + (2 * radius);
        var colPrefix = new double[padH + 1];

        for (var x = 0; x < width; x++)
        {
            if ((x & 0x7F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            colPrefix[0] = 0.0;
            for (var py = 0; py < padH; py++)
            {
                var sy = ReflectIndex(py - radius, height);
                colPrefix[py + 1] = colPrefix[py] + temp[(sy * width) + x];
            }

            for (var y = 0; y < height; y++)
            {
                dst[(y * width) + x] = (float)((colPrefix[y + winLen] - colPrefix[y]) * invWin);
            }
        }

        return dst;
    }

    private static List<(double X, double Y)> ComputeConvexHull((double X, double Y)[] points)
    {
        Array.Sort(points, static (a, b) =>
        {
            var cmpX = a.X.CompareTo(b.X);
            return cmpX != 0 ? cmpX : a.Y.CompareTo(b.Y);
        });

        var hull = new List<(double X, double Y)>(Math.Min(points.Length, 64));

        // Lower hull
        for (var i = 0; i < points.Length; i++)
        {
            var pt = points[i];
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], pt) <= 0.0)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(pt);
        }

        // Upper hull
        var lowerCount = hull.Count;
        for (var i = points.Length - 2; i >= 0; i--)
        {
            var pt = points[i];
            while (hull.Count > lowerCount && Cross(hull[^2], hull[^1], pt) <= 0.0)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(pt);
        }

        if (hull.Count > 1)
        {
            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    private static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b)
    {
        return ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));
    }
}
