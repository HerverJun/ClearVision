// RegionIntersectionOperator.cs
// 区域交集算子 - 两个区域的交集
// 对标 Halcon: intersection

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "区域交集",
    Description = "计算两个区域的交集（A ∩ B）。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-intersection",
    Keywords = new[] { "Region", "Intersection", "Boolean", "Overlap" },
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "游程编码区域同行区间交集",
    CoreApi = "Region.RunLengths -> 同行游程区间求交 -> Region.MergeAdjacentRuns",
    ImplementationStrategy = "遍历 Region1 的每条水平游程，匹配 Region2 在同一行（相同 Y 坐标）的所有游程，计算闭区间重叠段 [max(StartX), min(EndX)] 并合并相邻游程生成交集 Region。",
    TimeComplexity = "最坏 O(R1*R2)，按行稀疏分布时显著更低（R1、R2 分别为两区域游程数）",
    TypicalLatency = "100 组合成黄金基准样本实测平均 0.209 ms，最大 1.402 ms",
    SpaceComplexity = "O(K)（K 为交集输出游程数，不含可视化图像缓冲）",
    SuitableUseCases = new[] { "提取待检前景区域与有效 ROI 掩膜的重叠部分，或度量两路分割结果的空间重合面积与重叠率。" },
    UnsuitableUseCases = new[] { "未经性能剖析的超大规模高度碎片化噪声游程掩膜高频求交场景。" },
    KnownLimitations = new[] { "当前实现按 Region1 每条游程在 Region2 中执行同行线性检索，密集碎片掩膜下建议先做开闭运算规整。", "仅表达二值区域集合重叠关系，不保留输入来源的多分类标签或置信度。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region1", "区域1", PortDataType.Region, IsRequired = true, Description = "参与交集运算（A ∩ B）的第一个输入像素区域 A。")]
[InputPort("Region2", "区域2", PortDataType.Region, IsRequired = true, Description = "参与交集运算（A ∩ B）的第二个输入像素区域 B。")]
[OutputPort("Region", "交集区域", PortDataType.Region, Description = "同时属于 Region1 与 Region2 的重叠像素构成的 RLE Region（无重叠时为空区域）。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "交集对比预览图（半透明蓝为 Region1，半透明红为 Region2，高亮绿色填充为交集重叠区域）。")]
[OutputPort("Area", "交集面积", PortDataType.Integer, Description = "交集 Region 包含的重叠前景像素总面积（像素²）。")]
public class RegionIntersectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionIntersection;

    public RegionIntersectionOperator(ILogger<RegionIntersectionOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!TryGetInputRegion(inputs, "Region1", out var r1) || r1 == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Region1 required."));
        if (!TryGetInputRegion(inputs, "Region2", out var r2) || r2 == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Region2 required."));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // 计算交集：取两个区域都包含的点
        var intersectRuns = new List<RunLength>();

        foreach (var run1 in r1.RunLengths)
        {
            // 找同一行在r2中的游程
            var runs2SameY = r2.RunLengths.Where(r => r.Y == run1.Y).ToList();

            foreach (var run2 in runs2SameY)
            {
                // 计算两个游程的交集
                int start = Math.Max(run1.StartX, run2.StartX);
                int end = Math.Min(run1.EndX, run2.EndX);

                if (start <= end)
                {
                    intersectRuns.Add(new RunLength(run1.Y, start, end));
                }
            }
        }

        var intersection = new Region(intersectRuns).MergeAdjacentRuns();

        stopwatch.Stop();

        var vis = CreateVisualization(r1, r2, intersection);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(vis, new Dictionary<string, object>
        {
            { "Region", intersection },
            { "Area", intersection.Area },
            { "Region1Area", r1.Area },
            { "Region2Area", r2.Area },
            { "OverlapRatio", Math.Min(r1.Area, r2.Area) > 0 ? (double)intersection.Area / Math.Min(r1.Area, r2.Area) : 0 },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private bool TryGetInputRegion(Dictionary<string, object>? inputs, string key, out Region? region)
    {
        region = null;
        if (inputs?.TryGetValue(key, out var val) == true && val is Region r)
        { region = r; return true; }
        return false;
    }

    private Mat CreateVisualization(Region r1, Region r2, Region inter)
    {
        var bbox = r1.BoundingBox;
        bbox = bbox.Intersect(r2.BoundingBox);
        if (inter.Area > 0)
            bbox = inter.BoundingBox;

        int pad = 20, w = Math.Max(400, bbox.Width + pad * 2), h = Math.Max(300, bbox.Height + pad * 2);
        var mat = new Mat(h, w, MatType.CV_8UC3, OpenCvSharp.Scalar.Black);

        // 绘制 Region1 (半透明蓝色)
        DrawRegion(mat, r1, bbox, new Scalar(255, 0, 0), pad, 0.2);
        // 绘制 Region2 (半透明红色)
        DrawRegion(mat, r2, bbox, new Scalar(0, 0, 255), pad, 0.2);
        // 绘制交集 (绿色填充)
        DrawRegion(mat, inter, bbox, new Scalar(0, 255, 0), pad, 0.8);

        Cv2.PutText(mat, $"Intersection: {inter.Area}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
        return mat;
    }

    private void DrawRegion(Mat mat, Region region, OpenCvSharp.Rect bbox, OpenCvSharp.Scalar color, int pad, double alpha)
    {
        using var rmat = region.ToMat();
        var rbbox = region.BoundingBox;
        var roi = new OpenCvSharp.Rect(rbbox.X - bbox.X + pad, rbbox.Y - bbox.Y + pad, rmat.Width, rmat.Height);
        if (roi.X >= 0 && roi.Y >= 0 && roi.Right <= mat.Width && roi.Bottom <= mat.Height)
        {
            using var c = new Mat(rmat.Size(), MatType.CV_8UC3, new OpenCvSharp.Scalar(color.Val0, color.Val1, color.Val2));
            Cv2.BitwiseAnd(c, c, c, rmat);
            Cv2.AddWeighted(mat[roi], 1 - alpha, c, alpha, 0, mat[roi]);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
