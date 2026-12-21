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
    Version = "1.1.0"
)]
[OperatorGenerationDependency(typeof(RegionIntersectionCore))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[AlgorithmInfo(
    Name = "纯托管游程编码按行双指针线性求交",
    CoreApi = "RegionIntersectionCore（TryValidateParameters / TryResolveInputs / TryIntersect / CreatePreviewCanvasPlan / TryClipRunToViewport）",
    ImplementationStrategy = "先分别对 Region1 与 Region2 执行游程规范化归并（过滤退化段、按 (Y, StartX) 升序排列并以 long 算术合并同行重叠/相邻游程，精确去重统计面积），再按行号 Y 与同行有序游程执行双指针线性区间求交 [max(StartX), min(EndX)]；可视化直接按裁剪后 RLE 游程在有界画布上着色，避免 Region.ToMat 超大跨度 OOM。",
    TimeComplexity = "O(R1 log R1 + R2 log R2)（规范化排序后双指针线性归并扫描 O(R1 + R2)）",
    TypicalLatency = "100 组合成黄金基准样本实测平均 < 0.2 ms；万级碎片游程毫秒级完成",
    SpaceComplexity = "O(R1 + R2 + K)（R1、R2 为输入规范化游程数，K 为交集输出游程数，不含可视化图像缓冲）",
    SuitableUseCases = new[] { "提取待检前景区域与有效 ROI 掩膜的重叠部分，或度量两路分割结果的空间重合面积与重叠率。" },
    UnsuitableUseCases = new[] { "需要保留输入来源的多分类标签或像素级置信度加权的融合场景。" },
    KnownLimitations = new[] { "仅表达二值区域集合重叠关系，不保留输入来源的多分类标签或置信度。", "预览画布最大尺寸钳位为 4096×4096 px，超出部分仅裁剪预览显示，不影响输出 Region 坐标与面积。" },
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

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RegionIntersectionCore.TryValidateParameters(@operator, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!RegionIntersectionCore.TryResolveInputs(inputs, out var r1, out var r2, out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (!RegionIntersectionCore.TryIntersect(r1, r2, out var result, out var intersectError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(intersectError));
        }
        stopwatch.Stop();

        cancellationToken.ThrowIfCancellationRequested();

        Mat? vis = null;
        try
        {
            vis = CreateVisualization(r1, r2, result.Region, result.Area);

            var output = CreateImageOutput(vis, new Dictionary<string, object>
            {
                { "Region", result.Region },
                { "Area", result.Area },
                { "Region1Area", result.Region1Area },
                { "Region2Area", result.Region2Area },
                { "OverlapRatio", result.OverlapRatio },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });
            vis = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "RegionIntersection visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"RegionIntersection visualization rendering failed: {ex.Message}"));
        }
        finally
        {
            vis?.Dispose();
        }
    }

    private static Mat CreateVisualization(Region r1, Region r2, Region intersection, int intersectionArea)
    {
        var plan = RegionIntersectionCore.CreatePreviewCanvasPlan(r1, r2, intersection);
        var mat = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            var indexer = mat.GetGenericIndexer<Vec3b>();

            // 绘制 Region1 (半透明蓝色: BGR = 255, 0, 0)
            BlendRegionRuns(indexer, r1, plan, blue: 255, green: 0, red: 0, alpha: 0.2);
            // 绘制 Region2 (半透明红色: BGR = 0, 0, 255)
            BlendRegionRuns(indexer, r2, plan, blue: 0, green: 0, red: 255, alpha: 0.2);
            // 绘制交集 (高亮绿色: BGR = 0, 255, 0)
            BlendRegionRuns(indexer, intersection, plan, blue: 0, green: 255, red: 0, alpha: 0.8);

            Cv2.PutText(mat, $"Intersection: {intersectionArea}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static void BlendRegionRuns(
        MatIndexer<Vec3b> indexer,
        Region region,
        RegionIntersectionCanvasPlan plan,
        double blue,
        double green,
        double red,
        double alpha)
    {
        if (region.RunLengths.Count == 0)
        {
            return;
        }

        double invAlpha = 1.0 - alpha;
        double addB = blue * alpha;
        double addG = green * alpha;
        double addR = red * alpha;

        var runs = region.RunLengths;
        for (int i = 0; i < runs.Count; i++)
        {
            if (!RegionIntersectionCore.TryClipRunToViewport(
                    runs[i],
                    plan.OffsetX,
                    plan.OffsetY,
                    plan.Width,
                    plan.Height,
                    out var destY,
                    out var destStartX,
                    out var destEndX))
            {
                continue;
            }

            for (int x = destStartX; x <= destEndX; x++)
            {
                var pixel = indexer[destY, x];
                indexer[destY, x] = new Vec3b(
                    ClampToByte(pixel.Item0 * invAlpha + addB),
                    ClampToByte(pixel.Item1 * invAlpha + addG),
                    ClampToByte(pixel.Item2 * invAlpha + addR));
            }
        }
    }

    private static byte ClampToByte(double value)
    {
        int rounded = (int)Math.Round(value, MidpointRounding.ToEven);
        return (byte)Math.Clamp(rounded, 0, 255);
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RegionIntersectionCore.TryValidateParameters(@operator, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
}
