// RegionDifferenceOperator.cs
// 区域差集算子 - A - B (在A中但不在B中的点)
// 对标 Halcon: difference

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "区域差集",
    Description = "计算两个区域的差集（A - B）。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-difference",
    Keywords = new[] { "Region", "Difference", "Boolean", "Subtract" },
    Version = "1.1.0"
)]
[OperatorGenerationDependency(typeof(RegionDifferenceCore))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[AlgorithmInfo(
    Name = "纯托管游程编码按行双指针区间差集",
    CoreApi = "RegionDifferenceCore（TryValidateParameters / TryResolveInputs / TryComputeDifference / CreatePreviewCanvasPlan / TryClipRunToViewport）",
    ImplementationStrategy = "对输入 Region1 与 Region2 执行游程规范化（过滤退化游程、按 (Y, StartX) 排序并使用 long 游标合并同行重叠/相邻游程及校验面积溢出），随后按行号对齐并通过同行双指针线性区间扣减计算差集（A - B），全程采用 long 算术消除 int.MinValue/int.MaxValue 边界整数溢出；预览可视化使用有界画布（最大 4096×4096 px）与 GetGenericIndexer<Vec3b>() 按裁剪后的 RLE 游程直接着色，避免 region.ToMat() 与 GetContourPoints() 大跨度 OOM。",
    TimeComplexity = "O(R1 log R1 + R2 log R2)（R1、R2 分别为两区域游程数；归并后同行双指针扣减严格线性 O(R1 + R2)）",
    TypicalLatency = "常规工业区域 < 1 ms",
    SpaceComplexity = "O(R1 + R2 + K)（K 为差集输出游程数，不含可视化图像缓冲）",
    SuitableUseCases = new[] { "从待检区域中扣除夹具遮挡区、免检屏蔽掩膜或已检出前景目标，提取净剩余检测区域。" },
    UnsuitableUseCases = new[] { "需要保留多类别实例标签或灰度置信度的带标签布尔扣减场景。" },
    KnownLimitations = new[] { "输出为二值集合语义的单一 Region，不保留源连通分量编号。", "预览画布最大尺寸钳位为 4096×4096 px，超出部分仅裁剪预览显示，不影响输出 Region 坐标与面积。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region1", "被减区域", PortDataType.Region, IsRequired = true, Description = "差集运算（A - B）中的被减主区域 A（保留属于该区域但不属于减数区域的像素）。")]
[InputPort("Region2", "减数区域", PortDataType.Region, IsRequired = true, Description = "差集运算（A - B）中需要从被减区域内扣除的屏蔽或次级区域 B。")]
[OutputPort("Region", "差集区域", PortDataType.Region, Description = "属于被减区域 Region1 且不属于减数区域 Region2 的像素构成的 RLE Region。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "差集对比预览图（半透明蓝为 Region1，半透明红为 Region2，亮绿色为差集结果）。")]
[OutputPort("Area", "差集面积", PortDataType.Integer, Description = "差集 Region 包含的前景像素总面积（像素²）。")]
public class RegionDifferenceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionDifference;

    public RegionDifferenceOperator(ILogger<RegionDifferenceOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RegionDifferenceCore.TryValidateParameters(@operator, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!RegionDifferenceCore.TryResolveInputs(inputs, out var r1, out var r2, out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (!RegionDifferenceCore.TryComputeDifference(r1, r2, out var diffResult, out var diffError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(diffError));
        }
        stopwatch.Stop();

        cancellationToken.ThrowIfCancellationRequested();

        Mat? vis = null;
        try
        {
            vis = CreateVisualization(r1, r2, diffResult);

            var output = CreateImageOutput(vis, new Dictionary<string, object>
            {
                { "Region", diffResult.Region },
                { "Area", diffResult.Area },
                { "Region1Area", diffResult.Region1Area },
                { "Region2Area", diffResult.Region2Area },
                { "RemovedArea", diffResult.RemovedArea },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });
            vis = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "RegionDifference visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"RegionDifference visualization rendering failed: {ex.Message}"));
        }
        finally
        {
            vis?.Dispose();
        }
    }

    private static Mat CreateVisualization(Region r1, Region r2, RegionDifferenceResult diffResult)
    {
        var plan = RegionDifferenceCore.CreatePreviewCanvasPlan(r1, r2, diffResult.Region);
        var mat = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            var indexer = mat.GetGenericIndexer<Vec3b>();

            // 绘制 Region1 (半透明蓝色)
            BlendRegionRuns(indexer, r1, plan, new Vec3b(255, 0, 0), 0.2);
            // 绘制 Region2 (半透明红色)
            BlendRegionRuns(indexer, r2, plan, new Vec3b(0, 0, 255), 0.2);
            // 绘制差集结果 (绿色高亮)
            PaintRegionRuns(indexer, diffResult.Region, plan, new Vec3b(0, 255, 0));

            Cv2.PutText(mat, $"Difference: {diffResult.Area}", new Point(10, 30),
                HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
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
        RegionDifferenceCanvasPlan plan,
        Vec3b color,
        double alpha)
    {
        if (region.IsEmpty)
        {
            return;
        }

        double invAlpha = 1.0 - alpha;
        foreach (var run in region.RunLengths)
        {
            if (!RegionDifferenceCore.TryClipRunToViewport(
                    run,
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
                byte b = ClampToByte(pixel.Item0 * invAlpha + color.Item0 * alpha);
                byte g = ClampToByte(pixel.Item1 * invAlpha + color.Item1 * alpha);
                byte r = ClampToByte(pixel.Item2 * invAlpha + color.Item2 * alpha);
                indexer[destY, x] = new Vec3b(b, g, r);
            }
        }
    }

    private static void PaintRegionRuns(
        MatIndexer<Vec3b> indexer,
        Region region,
        RegionDifferenceCanvasPlan plan,
        Vec3b color)
    {
        if (region.IsEmpty)
        {
            return;
        }

        foreach (var run in region.RunLengths)
        {
            if (!RegionDifferenceCore.TryClipRunToViewport(
                    run,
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
                indexer[destY, x] = color;
            }
        }
    }

    private static byte ClampToByte(double value)
    {
        int rounded = (int)Math.Round(value, MidpointRounding.ToEven);
        return (byte)Math.Clamp(rounded, 0, 255);
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RegionDifferenceCore.TryValidateParameters(@operator, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
}
