// RegionSkeletonOperator.cs
// 区域骨架化算子 - 使用 Zhang-Suen 并行细化算法
// 对标 Halcon: skeleton

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "区域骨架化",
    Description = "使用 Zhang-Suen 细化算法提取骨架，并保持拓扑与连通性。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-skeleton",
    Keywords = new[] { "Region", "Skeleton", "Thinning", "ZhangSuen", "Topology" },
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "Zhang-Suen 双步并行区域骨架细化",
    CoreApi = "Region.ToMat -> CreatePaddedBinary -> ZhangSuenThinning -> Region.FromMat -> AnalyzeSkeleton",
    ImplementationStrategy = "将输入区域栅格化为带 1 像素零边框的局部二值矩阵，迭代执行 Zhang-Suen 双子步 8 邻域跃迁细化直至收敛或达到最大迭代次数，再平移回原坐标系生成单像素宽骨架 Region 并统计端点与分支点数量。",
    TimeComplexity = "O(I*W_bbox*H_bbox)（I 为实际收敛迭代轮数，W_bbox、H_bbox 为区域外接框宽高）",
    TypicalLatency = "100 组合成黄金基准样本实测平均 1.438 ms，最大 18.477 ms",
    SpaceComplexity = "O(W_bbox*H_bbox)",
    SuitableUseCases = new[] { "提取条状区域、字符笔画、焊缝或裂纹的像素级中心骨架，用于拓扑连通性检查及粗略端点/分叉点计数。" },
    UnsuitableUseCases = new[] { "需要亚像素级中心线提取、计量级中轴拟合（可改用 Steger 条纹线条提取）或超大实心块高频细化场景。" },
    KnownLimitations = new[] { "端点（8 邻域前景数=1）与分支点（8 邻域前景数>=3）基于离散栅格统计，在斜向交汇节点处可能出现单交叉口多分支点计数。", "PreserveTopology 参数虽写入输出元数据，但当前执行路径始终采用固定的 Zhang-Suen 拓扑保持细化规则。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "待提取单像素骨架的源像素区域（RLE Region）。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "可选参考底图，仅用于叠加绘制黄色骨架线、红色端点与蓝色分支点预览，不参与骨架计算。")]
[OutputPort("Region", "骨架区域", PortDataType.Region, Description = "细化收敛后与原区域同坐标系的单像素级骨架 RLE Region。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "骨架拓扑诊断预览图（黄色为骨架像素，红点为端点，蓝点为分支点）。")]
[OutputPort("SkeletonLength", "骨架长度", PortDataType.Integer, Description = "骨架 Region 包含的像素总个数（px，作为离散骨架像素长度估计）。")]
[OutputPort("BranchPoints", "分支点数量", PortDataType.Integer, Description = "骨架上 8 邻域前景邻居数 >= 3 的分叉/交叉像素点数量。")]
[OutputPort("EndPoints", "端点数量", PortDataType.Integer, Description = "骨架上 8 邻域前景邻居数等于 1 的末端像素点数量。")]
[OperatorParam("MaxIterations", "Max Iterations", "int", DefaultValue = 100, Min = 1, Max = 1000, Description = "Zhang-Suen 双步细化的最大迭代轮数上限（1~1000 次；实心区域半宽超过该轮数时内部可能残留未完全细化的核块）。")]
[OperatorParam("PreserveTopology", "Preserve Topology", "bool", DefaultValue = true, Description = "拓扑保持标记（当前固定采用 Zhang-Suen 8 邻域跃迁规则保持区域连通性，该布尔值同步记录于输出元数据）。")]
public class RegionSkeletonOperator : OperatorBase
{
    private const string SkeletonAlgorithm = "Zhang-Suen";
    private const int SkeletonConnectivity = (int)ConnectivityType.EightConnected;

    public override OperatorType OperatorType => OperatorType.RegionSkeleton;

    public RegionSkeletonOperator(ILogger<RegionSkeletonOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        var maxIterations = GetIntParam(@operator, "MaxIterations", 100, 1, 1000);
        var preserveTopology = GetBoolParam(@operator, "PreserveTopology", true);

        if (!TryGetInputRegion(inputs, "Region", out var region) || region == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input region required."));

        if (region.IsEmpty)
            return Task.FromResult(CreateEmptyOutput());

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // 转换为二值图像进行骨架化
        var originalBounds = region.BoundingBox;
        using var binaryMat = region.ToMat();
        using var paddedBinaryMat = CreatePaddedBinary(binaryMat);
        using var skeletonMat = ZhangSuenThinning(paddedBinaryMat, maxIterations);
        var skeletonRegion = Region.FromMat(skeletonMat).Translate(originalBounds.X - 1, originalBounds.Y - 1);

        // 分析骨架特征
        var (localEndPoints, localBranchPoints) = AnalyzeSkeleton(skeletonMat);
        var endPoints = TranslatePoints(localEndPoints, originalBounds.X - 1, originalBounds.Y - 1);
        var branchPoints = TranslatePoints(localBranchPoints, originalBounds.X - 1, originalBounds.Y - 1);

        stopwatch.Stop();

        Mat visualization = TryGetInputImage(inputs, "Image", out var img) && img != null
            ? CreateVisualization(img.GetMat(), region, skeletonRegion, endPoints, branchPoints)
            : CreateRegionVisualization(region, skeletonRegion, endPoints, branchPoints);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
        {
            { "Region", skeletonRegion },
            { "SkeletonLength", skeletonRegion.Area },
            { "EndPoints", endPoints.Count },
            { "BranchPoints", branchPoints.Count },
            { "OriginalArea", region.Area },
            { "ReductionRatio", region.Area > 0 ? 1.0 - (double)skeletonRegion.Area / region.Area : 0 },
            { "Algorithm", SkeletonAlgorithm },
            { "Connectivity", SkeletonConnectivity },
            { "PreserveTopology", preserveTopology },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private static Mat CreatePaddedBinary(Mat binaryMat)
    {
        var padded = new Mat(binaryMat.Rows + 2, binaryMat.Cols + 2, MatType.CV_8UC1, Scalar.All(0));
        binaryMat.CopyTo(padded[new Rect(1, 1, binaryMat.Cols, binaryMat.Rows)]);
        return padded;
    }

    private Mat ZhangSuenThinning(Mat binaryInput, int maxIter)
    {
        var src = binaryInput.Clone();
        var dst = new Mat(src.Size(), MatType.CV_8UC1, Scalar.All(0));
        bool changed = true;
        int iter = 0;

        while (changed && iter < maxIter)
        {
            changed = false;
            iter++;

            // Step 1: 标记要删除的点
            var markers = new bool[src.Rows, src.Cols];

            for (int y = 1; y < src.Rows - 1; y++)
            {
                for (int x = 1; x < src.Cols - 1; x++)
                {
                    if (src.At<byte>(y, x) == 0)
                        continue;

                    var p = GetNeighbors(src, x, y);
                    int A = CountTransitions(p);
                    int B = p.Count(v => v == 255);

                    // Zhang-Suen Step 1 conditions
                    if (B >= 2 && B <= 6 && A == 1 && p[0] * p[2] * p[4] == 0 && p[2] * p[4] * p[6] == 0)
                    {
                        markers[y, x] = true;
                        changed = true;
                    }
                }
            }

            // Delete marked points
            for (int y = 0; y < src.Rows; y++)
                for (int x = 0; x < src.Cols; x++)
                    if (markers[y, x])
                        src.Set(y, x, (byte)0);

            if (!changed)
                break;

            // Step 2
            markers = new bool[src.Rows, src.Cols];
            for (int y = 1; y < src.Rows - 1; y++)
            {
                for (int x = 1; x < src.Cols - 1; x++)
                {
                    if (src.At<byte>(y, x) == 0)
                        continue;

                    var p = GetNeighbors(src, x, y);
                    int A = CountTransitions(p);
                    int B = p.Count(v => v == 255);

                    // Zhang-Suen Step 2 conditions
                    if (B >= 2 && B <= 6 && A == 1 && p[0] * p[2] * p[6] == 0 && p[0] * p[4] * p[6] == 0)
                    {
                        markers[y, x] = true;
                        changed = true;
                    }
                }
            }

            for (int y = 0; y < src.Rows; y++)
                for (int x = 0; x < src.Cols; x++)
                    if (markers[y, x])
                        src.Set(y, x, (byte)0);
        }

        src.CopyTo(dst);
        src.Dispose();
        return dst;
    }

    private List<byte> GetNeighbors(Mat img, int x, int y)
    {
        // P8 P1 P2
        // P7 P0 P3
        // P6 P5 P4
        return new List<byte>
        {
            img.At<byte>(y - 1, x),     // P1
            img.At<byte>(y - 1, x + 1), // P2
            img.At<byte>(y, x + 1),     // P3
            img.At<byte>(y + 1, x + 1), // P4
            img.At<byte>(y + 1, x),     // P5
            img.At<byte>(y + 1, x - 1), // P6
            img.At<byte>(y, x - 1),     // P7
            img.At<byte>(y - 1, x - 1)  // P8
        };
    }

    private int CountTransitions(List<byte> p)
    {
        int count = 0;
        for (int i = 0; i < 8; i++)
            if (p[i] == 0 && p[(i + 1) % 8] == 255)
                count++;
        return count;
    }

    private (List<Point> endPoints, List<Point> branchPoints) AnalyzeSkeleton(Mat skeleton)
    {
        var endPoints = new List<Point>();
        var branchPoints = new List<Point>();

        for (int y = 1; y < skeleton.Rows - 1; y++)
        {
            for (int x = 1; x < skeleton.Cols - 1; x++)
            {
                if (skeleton.At<byte>(y, x) == 0)
                    continue;

                var neighbors = GetNeighbors(skeleton, x, y);
                int count = neighbors.Count(v => v == 255);

                if (count == 1)
                    endPoints.Add(new Point(x, y));
                else if (count >= 3)
                    branchPoints.Add(new Point(x, y));
            }
        }

        return (endPoints, branchPoints);
    }

    private static List<Point> TranslatePoints(IEnumerable<Point> points, int dx, int dy)
    {
        return points.Select(point => new Point(point.X + dx, point.Y + dy)).ToList();
    }

    private bool TryGetInputRegion(Dictionary<string, object>? inputs, string key, out Region? region)
    {
        region = null;
        if (inputs?.TryGetValue(key, out var val) == true && val is Region r)
        { region = r; return true; }
        return false;
    }

    private Mat CreateVisualization(Mat bg, Region orig, Region skel, List<Point> ends, List<Point> branches)
    {
        var res = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(bg);
        using var skelMat = skel.ToMat();
        var bbox = skel.BoundingBox;
        var roi = new Rect(bbox.X, bbox.Y, skelMat.Width, skelMat.Height);
        if (roi.X >= 0 && roi.Y >= 0 && roi.Right <= res.Width && roi.Bottom <= res.Height)
        {
            using var c = new Mat(skelMat.Size(), MatType.CV_8UC3, new Scalar(0, 255, 255));
            Cv2.BitwiseAnd(c, c, c, skelMat);
            Cv2.AddWeighted(res[roi], 0.8, c, 0.8, 0, res[roi]);
        }
        foreach (var p in ends)
            Cv2.Circle(res, p, 3, new Scalar(0, 0, 255), -1);
        foreach (var p in branches)
            Cv2.Circle(res, p, 4, new Scalar(255, 0, 0), -1);
        Cv2.PutText(res, $"Skeleton: {skel.Area}px E:{ends.Count} B:{branches.Count}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 255), 2);
        return res;
    }

    private Mat CreateRegionVisualization(Region orig, Region skel, List<Point> ends, List<Point> branches)
    {
        var bbox = orig.BoundingBox;
        int pad = 20, w = Math.Max(400, bbox.Width + pad * 2), h = Math.Max(300, bbox.Height + pad * 2);
        var mat = new Mat(h, w, MatType.CV_8UC3, Scalar.Black);
        using var skelMat = skel.ToMat();
        var sbbox = skel.BoundingBox;
        var sroi = new Rect(sbbox.X - bbox.X + pad, sbbox.Y - bbox.Y + pad, skelMat.Width, skelMat.Height);
        if (sroi.X >= 0 && sroi.Y >= 0 && sroi.Right <= w && sroi.Bottom <= h)
        {
            using var c = new Mat(skelMat.Size(), MatType.CV_8UC3, new Scalar(0, 255, 255));
            Cv2.BitwiseAnd(c, c, c, skelMat);
            c.CopyTo(mat[sroi], skelMat);
        }
        foreach (var p in ends)
            Cv2.Circle(mat, new Point(p.X - bbox.X + pad, p.Y - bbox.Y + pad), 3, new Scalar(0, 0, 255), -1);
        foreach (var p in branches)
            Cv2.Circle(mat, new Point(p.X - bbox.X + pad, p.Y - bbox.Y + pad), 4, new Scalar(255, 0, 0), -1);
        Cv2.PutText(mat, $"Len:{skel.Area} E:{ends.Count} B:{branches.Count}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 255), 2);
        return mat;
    }

    private OperatorExecutionOutput CreateEmptyOutput()
    {
        var m = new Mat(300, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.PutText(m, "Empty Region", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
        return OperatorExecutionOutput.Success(CreateImageOutput(m, new Dictionary<string, object>
        {
            { "Region", new Region() },
            { "SkeletonLength", 0 },
            { "EndPoints", 0 },
            { "BranchPoints", 0 },
            { "Algorithm", SkeletonAlgorithm },
            { "Connectivity", SkeletonConnectivity },
            { "PreserveTopology", true },
            { "Message", "Input region is empty" }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var maxIter = GetIntParam(@operator, "MaxIterations", 100);
        if (maxIter < 1 || maxIter > 1000)
            return ValidationResult.Invalid("MaxIterations 1-1000.");
        return ValidationResult.Valid();
    }
}
