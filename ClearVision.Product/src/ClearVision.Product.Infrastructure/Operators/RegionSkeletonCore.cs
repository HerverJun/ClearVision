// RegionSkeletonCore.cs
// 零原生 OpenCV P/Invoke 依赖的区域骨架化（RegionSkeleton）纯托管核心与图像契约提供器：
// 1. 严格参数解析（拦截重复同名参数，MaxIterations 严格 InvariantCulture 整型 [1..1000]，PreserveTopology 严格布尔）
// 2. 输入端口大小写无关原位规范化（必填 Region + 可选 Image，拦截冲突键）
// 3. 纯托管一维平坦数组零堆碎片 Zhang-Suen 双子步 8 邻域跃迁细化引擎与拓扑端点/分支点提取
// 4. 超大稀疏外接框网格预算门禁（单边 <= 16384，总像素 <= 64_000_000，防 OOM）
// 5. 安全可视化画布尺寸钳位（独立画布 <= 4096x4096）与 [-16384, 16384] 视口坐标裁剪辅助方法
// 6. 可选 Image 端口 28 变体精确图像契约（15 Allowed + 13 Rejected，0 Unknown，无 MinMax 描述）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct RegionSkeletonParameters(
    int MaxIterations,
    bool PreserveTopology);

public readonly record struct RegionSkeletonPoint(int X, int Y);

public sealed record RegionSkeletonResult(
    Region SkeletonRegion,
    int SkeletonLength,
    IReadOnlyList<RegionSkeletonPoint> EndPoints,
    IReadOnlyList<RegionSkeletonPoint> BranchPoints,
    int OriginalArea,
    double ReductionRatio,
    int IterationsExecuted,
    bool Converged);

public readonly record struct RegionSkeletonCanvasPlan(
    int CanvasWidth,
    int CanvasHeight,
    int OriginX,
    int OriginY,
    int Padding,
    double Scale);

public readonly record struct RegionSkeletonClippedRun(
    int Y,
    int StartX,
    int EndX);

public static class RegionSkeletonCore
{
    public const string RegionInputPort = "Region";
    public const string ImageInputPort = "Image";
    public const string AlgorithmName = "Zhang-Suen";
    public const int Connectivity = (int)ConnectivityType.EightConnected;

    public const int DefaultMaxIterations = 100;
    public const int MinMaxIterations = 1;
    public const int MaxMaxIterations = 1000;
    public const bool DefaultPreserveTopology = true;
    public const int DefaultNonTopologyMaxSpurLength = 3;

    public const int MaxGridDimension = 16_384;
    public const long MaxGridPixels = 64_000_000L;

    public const int MinStandaloneCanvasWidth = 400;
    public const int MinStandaloneCanvasHeight = 300;
    public const int MaxStandaloneCanvasDimension = 4_096;
    public const int StandaloneCanvasPadding = 20;
    public const int SafeFixedPointDrawLimit = 16_384;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out RegionSkeletonParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(
                @operator,
                "MaxIterations",
                DefaultMaxIterations,
                out var maxIterations,
                out error))
        {
            return false;
        }

        if (maxIterations < MinMaxIterations || maxIterations > MaxMaxIterations)
        {
            error = $"MaxIterations must be within [{MinMaxIterations}, {MaxMaxIterations}] (got {maxIterations}).";
            return false;
        }

        if (!TryReadStrictBoolParam(
                @operator,
                "PreserveTopology",
                DefaultPreserveTopology,
                out var preserveTopology,
                out error))
        {
            return false;
        }

        parameters = new RegionSkeletonParameters(maxIterations, preserveTopology);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSinglePort(inputs, RegionInputPort, out error) &&
               TryNormalizeSinglePort(inputs, ImageInputPort, out error);
    }

    public static bool IsSupportedImageLayout(
        string depthName,
        int channels,
        out string failureCode,
        out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv16S or DepthCv32F or DepthCv64F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: RegionSkeleton supports CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F inputs, but received '{depthName}'.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: RegionSkeleton supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryComputeSkeleton(
        Region region,
        RegionSkeletonParameters parameters,
        out RegionSkeletonResult result,
        out string error,
        CancellationToken cancellationToken = default)
    {
        result = null!;
        if (region is null)
        {
            error = "Input region required.";
            return false;
        }

        if (parameters.MaxIterations < MinMaxIterations || parameters.MaxIterations > MaxMaxIterations)
        {
            error = $"MaxIterations must be within [{MinMaxIterations}, {MaxMaxIterations}] (got {parameters.MaxIterations}).";
            return false;
        }

        if (region.IsEmpty)
        {
            result = new RegionSkeletonResult(
                new Region(),
                0,
                Array.Empty<RegionSkeletonPoint>(),
                Array.Empty<RegionSkeletonPoint>(),
                0,
                0.0,
                0,
                true);
            error = string.Empty;
            return true;
        }

        var runs = region.RunLengths;
        long minX = long.MaxValue;
        long maxX = long.MinValue;
        long minY = long.MaxValue;
        long maxY = long.MinValue;
        long originalAreaLong = 0;

        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.EndX < run.StartX)
            {
                error = $"Invalid run-length segment at index {i}: StartX ({run.StartX}) > EndX ({run.EndX}).";
                return false;
            }

            if (run.StartX < minX) minX = run.StartX;
            if (run.EndX > maxX) maxX = run.EndX;
            if (run.Y < minY) minY = run.Y;
            if (run.Y > maxY) maxY = run.Y;
            originalAreaLong += (long)run.EndX - run.StartX + 1L;
        }

        var paddedWLong = maxX - minX + 3L;
        var paddedHLong = maxY - minY + 3L;
        if (paddedWLong <= 0 || paddedHLong <= 0 ||
            paddedWLong > MaxGridDimension || paddedHLong > MaxGridDimension ||
            paddedWLong > MaxGridPixels / paddedHLong)
        {
            error = $"Region bounding box ({maxX - minX + 1L}x{maxY - minY + 1L}, padded {paddedWLong}x{paddedHLong}) exceeds skeleton grid budget (max side {MaxGridDimension}, max pixels {MaxGridPixels}).";
            return false;
        }

        var w = (int)paddedWLong;
        var h = (int)paddedHLong;
        var totalCells = w * h;
        var originX = (int)(minX - 1L);
        var originY = (int)(minY - 1L);

        var grid = new byte[totalCells];
        var markers = new byte[totalCells];

        // 光栅化游程编码到带 1px 零边框的一维平坦数组（1 = 前景, 0 = 背景），同步去重统计真实原始面积
        originalAreaLong = 0;
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var rowOffset = (run.Y - originY) * w;
            var start = run.StartX - originX;
            var end = run.EndX - originX;
            for (var x = start; x <= end; x++)
            {
                var pos = rowOffset + x;
                if (grid[pos] == 0)
                {
                    grid[pos] = 1;
                    originalAreaLong++;
                }
            }
        }

        // Zhang-Suen 双子步 8 邻域跃迁并行细化（零迭代内堆分配，含 2x2 最后存活像素守卫防连通分量蒸发）
        var iterations = 0;
        var converged = false;

        while (iterations < parameters.MaxIterations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            iterations++;
            var step1Changed = false;

            // 子步 1
            for (var y = 1; y < h - 1; y++)
            {
                var rowOffset = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = rowOffset + x;
                    if (grid[idx] == 0)
                    {
                        continue;
                    }

                    var p1 = grid[idx - w];
                    var p2 = grid[idx - w + 1];
                    var p3 = grid[idx + 1];
                    var p4 = grid[idx + w + 1];
                    var p5 = grid[idx + w];
                    var p6 = grid[idx + w - 1];
                    var p7 = grid[idx - 1];
                    var p8 = grid[idx - w - 1];

                    var b = p1 + p2 + p3 + p4 + p5 + p6 + p7 + p8;
                    if (b < 2 || b > 6)
                    {
                        continue;
                    }

                    var a = CountTransitions(p1, p2, p3, p4, p5, p6, p7, p8);

                    if (a == 1 && (p1 & p3 & p5) == 0 && (p3 & p5 & p7) == 0)
                    {
                        markers[idx] = 1;
                        step1Changed = true;
                    }
                }
            }

            if (step1Changed)
            {
                step1Changed = ApplyDeletionsAndClearMarkers(grid, markers, w, h);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 子步 2
            var step2Changed = false;
            for (var y = 1; y < h - 1; y++)
            {
                var rowOffset = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = rowOffset + x;
                    if (grid[idx] == 0)
                    {
                        continue;
                    }

                    var p1 = grid[idx - w];
                    var p2 = grid[idx - w + 1];
                    var p3 = grid[idx + 1];
                    var p4 = grid[idx + w + 1];
                    var p5 = grid[idx + w];
                    var p6 = grid[idx + w - 1];
                    var p7 = grid[idx - 1];
                    var p8 = grid[idx - w - 1];

                    var b = p1 + p2 + p3 + p4 + p5 + p6 + p7 + p8;
                    if (b < 2 || b > 6)
                    {
                        continue;
                    }

                    var a = CountTransitions(p1, p2, p3, p4, p5, p6, p7, p8);

                    if (a == 1 && (p1 & p3 & p7) == 0 && (p1 & p5 & p7) == 0)
                    {
                        markers[idx] = 1;
                        step2Changed = true;
                    }
                }
            }

            if (step2Changed)
            {
                step2Changed = ApplyDeletionsAndClearMarkers(grid, markers, w, h);
            }

            if (!step1Changed && !step2Changed)
            {
                converged = true;
                break;
            }
        }

        if (!parameters.PreserveTopology)
        {
            PruneShortTerminalSpurs(grid, w, h, DefaultNonTopologyMaxSpurLength);
        }

        // 从平坦网格直接提取原坐标系游程、端点与分支点
        var skeletonRuns = new List<RunLength>();
        var endPoints = new List<RegionSkeletonPoint>();
        var branchPoints = new List<RegionSkeletonPoint>();
        var skeletonLength = 0;

        for (var y = 1; y < h - 1; y++)
        {
            var rowOffset = y * w;
            var worldY = y + originY;
            var x = 1;
            while (x < w - 1)
            {
                if (grid[rowOffset + x] == 0)
                {
                    x++;
                    continue;
                }

                var startX = x;
                while (x < w - 1 && grid[rowOffset + x] != 0)
                {
                    var idx = rowOffset + x;
                    var p1 = grid[idx - w];
                    var p2 = grid[idx - w + 1];
                    var p3 = grid[idx + 1];
                    var p4 = grid[idx + w + 1];
                    var p5 = grid[idx + w];
                    var p6 = grid[idx + w - 1];
                    var p7 = grid[idx - 1];
                    var p8 = grid[idx - w - 1];

                    var neighbors = p1 + p2 + p3 + p4 + p5 + p6 + p7 + p8;
                    var transitions = CountTransitions(p1, p2, p3, p4, p5, p6, p7, p8);

                    if (neighbors == 1)
                    {
                        endPoints.Add(new RegionSkeletonPoint(x + originX, worldY));
                    }
                    else if (transitions >= 3)
                    {
                        branchPoints.Add(new RegionSkeletonPoint(x + originX, worldY));
                    }

                    x++;
                }

                var endX = x - 1;
                skeletonRuns.Add(new RunLength(worldY, startX + originX, endX + originX));
                skeletonLength += endX - startX + 1;
            }
        }

        var originalArea = originalAreaLong > int.MaxValue ? int.MaxValue : (int)originalAreaLong;
        var reductionRatio = originalAreaLong > 0 ? 1.0 - (double)skeletonLength / originalAreaLong : 0.0;

        result = new RegionSkeletonResult(
            new Region(skeletonRuns),
            skeletonLength,
            endPoints,
            branchPoints,
            originalArea,
            reductionRatio,
            iterations,
            converged);
        error = string.Empty;
        return true;
    }

    public static RegionSkeletonCanvasPlan CreateStandaloneCanvasPlan(Region region)
    {
        if (region is null || region.IsEmpty)
        {
            return new RegionSkeletonCanvasPlan(
                MinStandaloneCanvasWidth,
                MinStandaloneCanvasHeight,
                0,
                0,
                StandaloneCanvasPadding,
                1.0);
        }

        var bbox = region.BoundingBox;
        var desiredW = Math.Max((long)MinStandaloneCanvasWidth, (long)bbox.Width + StandaloneCanvasPadding * 2L);
        var desiredH = Math.Max((long)MinStandaloneCanvasHeight, (long)bbox.Height + StandaloneCanvasPadding * 2L);

        if (desiredW <= MaxStandaloneCanvasDimension && desiredH <= MaxStandaloneCanvasDimension)
        {
            return new RegionSkeletonCanvasPlan(
                (int)desiredW,
                (int)desiredH,
                bbox.X,
                bbox.Y,
                StandaloneCanvasPadding,
                1.0);
        }

        var usable = MaxStandaloneCanvasDimension - StandaloneCanvasPadding * 2.0;
        var scaleX = bbox.Width > 0 ? usable / bbox.Width : 1.0;
        var scaleY = bbox.Height > 0 ? usable / bbox.Height : 1.0;
        var scale = Math.Min(scaleX, scaleY);
        if (!double.IsFinite(scale) || scale <= 0.0)
        {
            scale = 1.0;
        }

        var canvasW = Math.Clamp(
            (int)Math.Ceiling(bbox.Width * scale) + StandaloneCanvasPadding * 2,
            MinStandaloneCanvasWidth,
            MaxStandaloneCanvasDimension);
        var canvasH = Math.Clamp(
            (int)Math.Ceiling(bbox.Height * scale) + StandaloneCanvasPadding * 2,
            MinStandaloneCanvasHeight,
            MaxStandaloneCanvasDimension);

        return new RegionSkeletonCanvasPlan(
            canvasW,
            canvasH,
            bbox.X,
            bbox.Y,
            StandaloneCanvasPadding,
            scale);
    }

    public static RegionSkeletonCanvasPlan CreateOverlayCanvasPlan(int imageWidth, int imageHeight) =>
        new(Math.Max(0, imageWidth), Math.Max(0, imageHeight), 0, 0, 0, 1.0);

    public static bool TryClipPointToCanvas(
        int worldX,
        int worldY,
        in RegionSkeletonCanvasPlan plan,
        out RegionSkeletonPoint canvasPoint)
    {
        canvasPoint = default;
        if (plan.CanvasWidth <= 0 || plan.CanvasHeight <= 0)
        {
            return false;
        }

        var mappedX = MapCoordinate(worldX, plan.OriginX, plan.Padding, plan.Scale);
        var mappedY = MapCoordinate(worldY, plan.OriginY, plan.Padding, plan.Scale);

        const long minX = 0L;
        const long minY = 0L;
        var maxX = (long)plan.CanvasWidth - 1L;
        var maxY = (long)plan.CanvasHeight - 1L;

        if (mappedX < minX || mappedX > maxX || mappedY < minY || mappedY > maxY)
        {
            return false;
        }

        canvasPoint = new RegionSkeletonPoint((int)mappedX, (int)mappedY);
        return true;
    }

    public static bool TryClipRunToCanvas(
        RunLength run,
        in RegionSkeletonCanvasPlan plan,
        out RegionSkeletonClippedRun clipped)
    {
        clipped = default;
        if (plan.CanvasWidth <= 0 || plan.CanvasHeight <= 0 || run.EndX < run.StartX)
        {
            return false;
        }

        var mappedY = MapCoordinate(run.Y, plan.OriginY, plan.Padding, plan.Scale);
        const long minY = 0L;
        var maxY = (long)plan.CanvasHeight - 1L;
        if (mappedY < minY || mappedY > maxY)
        {
            return false;
        }

        var mappedStart = MapCoordinate(run.StartX, plan.OriginX, plan.Padding, plan.Scale);
        var mappedEnd = MapCoordinate(run.EndX, plan.OriginX, plan.Padding, plan.Scale);
        if (mappedEnd < mappedStart)
        {
            (mappedStart, mappedEnd) = (mappedEnd, mappedStart);
        }

        const long minX = 0L;
        var maxX = (long)plan.CanvasWidth - 1L;
        if (mappedEnd < minX || mappedStart > maxX)
        {
            return false;
        }

        var clampedStart = Math.Clamp(mappedStart, minX, maxX);
        var clampedEnd = Math.Clamp(mappedEnd, minX, maxX);
        if (clampedEnd < clampedStart)
        {
            return false;
        }

        clipped = new RegionSkeletonClippedRun((int)mappedY, (int)clampedStart, (int)clampedEnd);
        return true;
    }

    private static long MapCoordinate(int worldCoord, int origin, int padding, double scale)
    {
        if (Math.Abs(scale - 1.0) <= 1e-12)
        {
            return (long)worldCoord - origin + padding;
        }

        var scaled = ((double)worldCoord - origin) * scale + padding;
        if (!double.IsFinite(scaled))
        {
            return long.MinValue;
        }

        if (scaled <= int.MinValue)
        {
            return int.MinValue;
        }

        if (scaled >= int.MaxValue)
        {
            return int.MaxValue;
        }

        return (long)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }

    private static bool ApplyDeletionsAndClearMarkers(byte[] grid, byte[] markers, int width, int height)
    {
        var anyDeleted = false;
        for (var y = 1; y < height - 1; y++)
        {
            var rowOffset = y * width;
            for (var x = 1; x < width - 1; x++)
            {
                var idx = rowOffset + x;
                if (markers[idx] == 0)
                {
                    continue;
                }

                markers[idx] = 0;

                // 防止 Zhang-Suen 对孤立 2x2 实心块四点同步擦除导致连通分量完全蒸发
                var liveNeighbors =
                    grid[idx - width] + grid[idx - width + 1] + grid[idx + 1] + grid[idx + width + 1] +
                    grid[idx + width] + grid[idx + width - 1] + grid[idx - 1] + grid[idx - width - 1];
                if (liveNeighbors == 0)
                {
                    continue;
                }

                grid[idx] = 0;
                anyDeleted = true;
            }
        }

        return anyDeleted;
    }

    private static int CountTransitions(
        byte p1,
        byte p2,
        byte p3,
        byte p4,
        byte p5,
        byte p6,
        byte p7,
        byte p8) =>
        (p1 == 0 && p2 == 1 ? 1 : 0)
        + (p2 == 0 && p3 == 1 ? 1 : 0)
        + (p3 == 0 && p4 == 1 ? 1 : 0)
        + (p4 == 0 && p5 == 1 ? 1 : 0)
        + (p5 == 0 && p6 == 1 ? 1 : 0)
        + (p6 == 0 && p7 == 1 ? 1 : 0)
        + (p7 == 0 && p8 == 1 ? 1 : 0)
        + (p8 == 0 && p1 == 1 ? 1 : 0);

    private static int CountTransitions(byte[] grid, int w, int idx) =>
        CountTransitions(
            grid[idx - w],
            grid[idx - w + 1],
            grid[idx + 1],
            grid[idx + w + 1],
            grid[idx + w],
            grid[idx + w - 1],
            grid[idx - 1],
            grid[idx - w - 1]);

    private static bool IsTerminalTip(byte[] grid, int w, int idx)
    {
        var p1 = grid[idx - w];
        var p2 = grid[idx - w + 1];
        var p3 = grid[idx + 1];
        var p4 = grid[idx + w + 1];
        var p5 = grid[idx + w];
        var p6 = grid[idx + w - 1];
        var p7 = grid[idx - 1];
        var p8 = grid[idx - w - 1];

        var neighbors = p1 + p2 + p3 + p4 + p5 + p6 + p7 + p8;
        if (neighbors == 1)
        {
            return true;
        }

        var cardinalNeighbors = p1 + p3 + p5 + p7;
        return cardinalNeighbors == 1 && CountTransitions(p1, p2, p3, p4, p5, p6, p7, p8) == 1;
    }

    /// <summary>
    /// 当 PreserveTopology == false 时执行受控短端枝毛刺剪枝：
    /// 仅移除长度不超过 maxSpurLength 且完全汇入原始分支点主干的末端毛刺，保留无分支主干与长主臂。
    /// </summary>
    private static void PruneShortTerminalSpurs(byte[] grid, int w, int h, int maxSpurLength)
    {
        if (maxSpurLength <= 0)
        {
            return;
        }

        var totalCells = grid.Length;
        var isOriginalBranch = new bool[totalCells];
        var totalForeground = 0;
        var hasBranchPoint = false;

        for (var y = 1; y < h - 1; y++)
        {
            var rowOffset = y * w;
            for (var x = 1; x < w - 1; x++)
            {
                var idx = rowOffset + x;
                if (grid[idx] == 0)
                {
                    continue;
                }

                totalForeground++;
                if (CountTransitions(grid, w, idx) >= 3)
                {
                    isOriginalBranch[idx] = true;
                    hasBranchPoint = true;
                }
            }
        }

        if (!hasBranchPoint || totalForeground <= 1)
        {
            return;
        }

        var peel = new byte[totalCells];
        Buffer.BlockCopy(grid, 0, peel, 0, totalCells);
        var removed = new bool[totalCells];
        var stepRemoved = new List<int>();

        for (var step = 0; step < maxSpurLength; step++)
        {
            stepRemoved.Clear();
            for (var y = 1; y < h - 1; y++)
            {
                var rowOffset = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = rowOffset + x;
                    if (peel[idx] != 0 && IsTerminalTip(peel, w, idx))
                    {
                        stepRemoved.Add(idx);
                    }
                }
            }

            if (stepRemoved.Count == 0)
            {
                break;
            }

            for (var i = 0; i < stepRemoved.Count; i++)
            {
                var idx = stepRemoved[i];
                peel[idx] = 0;
                removed[idx] = true;
            }
        }

        var visitedRemoved = new bool[totalCells];
        var queue = new Queue<int>();
        var component = new List<int>();
        var toPrune = new List<int>();
        int[] neighborOffsets = [-w - 1, -w, -w + 1, -1, 1, w - 1, w, w + 1];

        for (var y = 1; y < h - 1; y++)
        {
            var rowOffset = y * w;
            for (var x = 1; x < w - 1; x++)
            {
                var seed = rowOffset + x;
                if (!removed[seed] || visitedRemoved[seed])
                {
                    continue;
                }

                component.Clear();
                visitedRemoved[seed] = true;
                queue.Enqueue(seed);

                var hasAnchors = false;
                var touchesOriginalBranch = false;
                var touchesRemainingTip = false;

                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    component.Add(cur);

                    for (var k = 0; k < neighborOffsets.Length; k++)
                    {
                        var next = cur + neighborOffsets[k];
                        if (removed[next])
                        {
                            if (!visitedRemoved[next])
                            {
                                visitedRemoved[next] = true;
                                queue.Enqueue(next);
                            }
                        }
                        else if (peel[next] != 0)
                        {
                            hasAnchors = true;
                            if (isOriginalBranch[next])
                            {
                                touchesOriginalBranch = true;
                            }

                            if (IsTerminalTip(peel, w, next))
                            {
                                touchesRemainingTip = true;
                            }
                        }
                    }
                }

                if (hasAnchors && touchesOriginalBranch && !touchesRemainingTip)
                {
                    toPrune.AddRange(component);
                }
            }
        }

        if (toPrune.Count > 0 && toPrune.Count < totalForeground)
        {
            for (var i = 0; i < toPrune.Count; i++)
            {
                grid[toPrune[i]] = 0;
            }
        }
    }

    private static bool TryNormalizeSinglePort(
        Dictionary<string, object> inputs,
        string canonicalName,
        out string error)
    {
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var pair in inputs)
        {
            if (!string.Equals(pair.Key, canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous duplicate input keys for port '{canonicalName}'.";
                return false;
            }

            matchedKey = pair.Key;
            matchedValue = pair.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalName] = matchedValue!;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = default;
                error = $"{paramName} must be a strict integer (bool is not allowed).";
                return false;
            case int i:
                value = i;
                error = string.Empty;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                error = string.Empty;
                return true;
            case short s:
                value = s;
                error = string.Empty;
                return true;
            case ushort us:
                value = us;
                error = string.Empty;
                return true;
            case byte b:
                value = b;
                error = string.Empty;
                return true;
            case sbyte sb:
                value = sb;
                error = string.Empty;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                error = string.Empty;
                return true;
            case string str:
                if (int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    error = string.Empty;
                    return true;
                }

                value = default;
                error = $"{paramName} must be a strict integer (got '{str}').";
                return false;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                var jsonText = je.GetString();
                if (jsonText is not null &&
                    int.TryParse(jsonText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var jsi))
                {
                    value = jsi;
                    error = string.Empty;
                    return true;
                }

                value = default;
                error = $"{paramName} must be a strict integer (got '{jsonText}').";
                return false;
            default:
                value = default;
                error = $"{paramName} must be a strict integer (got {raw.GetType().Name}: '{raw}').";
                return false;
        }
    }

    private static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                error = string.Empty;
                return true;
            case string str:
                return TryParseStrictBoolString(paramName, str, out value, out error);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictBoolString(paramName, je.GetString(), out value, out error);
            default:
                value = default;
                error = $"{paramName} must be a strict boolean (got {raw.GetType().Name}: '{raw}').";
                return false;
        }
    }

    private static bool TryParseStrictBoolString(
        string paramName,
        string? raw,
        out bool value,
        out string error)
    {
        if (raw is not null)
        {
            var trimmed = raw.Trim();
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                error = string.Empty;
                return true;
            }

            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                error = string.Empty;
                return true;
            }
        }

        value = default;
        error = $"{paramName} must be a strict boolean ('true' or 'false', got '{raw}').";
        return false;
    }
}

public sealed class RegionSkeletonImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [RegionSkeletonCore.ImageInputPort];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            RegionSkeletonCore.AdmittedDepths,
            RegionSkeletonCore.AdmittedChannels,
            "Verified optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 1/3/4-channel reference image for RegionSkeleton preview overlay rendering.",
            (depth, channels) => depth == RegionSkeletonCore.DepthCv8U && channels == 3
                ? ImageContractVerification.VerifiedSupport
                : ImageContractVerification.VerifiedConversion,
            "CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; higher bit depths convert to single-channel grayscale and scale linearly across the frame intensity span to 8-bit BGR.",
            "Optional visualization Image output is always CV_8UC3 with viewport-clipped skeleton runs, endpoints, and branch points.",
            "Skeleton thinning runs purely on managed RLE coordinates independent of image depth; CV_32F/CV_64F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: RegionSkeletonCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth is RegionSkeletonCore.DepthCv32F or RegionSkeletonCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionSkeletonCore.AdmittedDepths,
            RegionSkeletonCore.RejectedChannels,
            "Two-channel image layout is unsupported; RegionSkeleton preview requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
            RegionSkeletonCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionSkeletonCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are outside the verified RegionSkeleton preview canvas contract.",
            RegionSkeletonCore.FailureCodeDepthUnsupported,
            evidence));

        return ports.Select(port => new ImageInputContract(
            port,
            RegionSkeletonCore.AdmittedDepths,
            RegionSkeletonCore.AdmittedChannels,
            [RegionSkeletonCore.DepthCv8U],
            "Exact support for optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F grayscale (C1), BGR (C3), and BGRA (C4) preview background images (15 allowed, 13 rejected, 0 unknown).",
            "CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U/CV_16S/CV_32F/CV_64F convert via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            "Optional visualization Image output is always CV_8UC3; skeleton region extraction is pure managed and independent of background image depth.",
            "Thinning runs in exact integer grid coordinates; floating-point 32F/64F reference images reject NaN and Infinity fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            RegionSkeletonCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
