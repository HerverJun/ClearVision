// RegionSkeletonOperator.cs
// 区域骨架化算子 - 使用纯托管 Zhang-Suen 并行细化引擎（RegionSkeletonCore）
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
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(RegionSkeletonImageContractProvider))]
[OperatorGenerationDependency(typeof(RegionSkeletonCore))]
[OperatorGenerationDependency(typeof(RegionSkeletonImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[AlgorithmInfo(
    Name = "Zhang-Suen 双步并行区域骨架细化",
    CoreApi = "RegionSkeletonCore.TryComputeSkeleton（纯托管一维平坦数组 Zhang-Suen 细化）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "直接在纯托管一维平坦 byte[] 网格（带 1 像素零边框与 16384 单边 / 64M 像素预算门禁）上光栅化 Region.RunLengths，执行零迭代内堆分配的 Zhang-Suen 双子步 8 邻域跃迁细化直至收敛或达到最大迭代次数，直接提取原坐标系骨架 Region 与端点/分支点；可选 Image 经 28 变体契约准入与安全视口裁剪后叠加预览。",
    TimeComplexity = "O(I*W_bbox*H_bbox)（I 为实际收敛迭代轮数，W_bbox、H_bbox 为区域外接框宽高）",
    TypicalLatency = "100 组合成黄金基准样本实测平均 1.438 ms，最大 18.477 ms（纯托管重构消除迭代内 List<byte> 分配）",
    SpaceComplexity = "O(W_bbox*H_bbox)（受 16384×16384 / 64M 像素门禁保护）",
    SuitableUseCases = new[] { "提取条状区域、字符笔画、焊缝或裂纹的像素级中心骨架，用于拓扑连通性检查及粗略端点/分叉点计数。" },
    UnsuitableUseCases = new[] { "需要亚像素级中心线提取、计量级中轴拟合（可改用 Steger 条纹线条提取）或超大跨度稀疏块直接细化场景。" },
    KnownLimitations = new[] { "端点（8 邻域前景数=1）与分支点（8 邻域顺时针 0->1 跃迁数 A(p)>=3，即 Crossing Number >= 3）基于离散单像素栅格统计，已消除 90° 折线拐角与分叉邻接像素的误报。", "当 PreserveTopology=false 时，在 Zhang-Suen 细化后会额外剪除长度不超过 3 像素且直连分支点的短端枝毛刺。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "待提取单像素骨架的源像素区域（RLE Region）。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "可选参考底图（支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 的 1/3/4 通道图像），仅用于叠加绘制黄色骨架线、红色端点与蓝色分支点预览，不参与骨架计算。")]
[OutputPort("Region", "骨架区域", PortDataType.Region, Description = "细化收敛后与原区域同坐标系的单像素级骨架 RLE Region。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "骨架拓扑诊断预览图（黄色为骨架像素，红点为端点，蓝点为分支点）。")]
[OutputPort("SkeletonLength", "骨架长度", PortDataType.Integer, Description = "骨架 Region 包含的像素总个数（px，作为离散骨架像素长度估计）。")]
[OutputPort("BranchPoints", "分支点数量", PortDataType.Integer, Description = "骨架上 8 邻域顺时针 0->1 跃迁数 A(p) >= 3（Crossing Number >= 3）的分叉/交叉像素点数量。")]
[OutputPort("EndPoints", "端点数量", PortDataType.Integer, Description = "骨架上 8 邻域前景邻居数等于 1 的末端像素点数量。")]
[OperatorParam("MaxIterations", "Max Iterations", "int", DefaultValue = 100, Min = 1, Max = 1000, Description = "Zhang-Suen 双步细化的最大迭代轮数上限（1~1000 次；实心区域半宽超过该轮数时内部可能残留未完全细化的核块）。")]
[OperatorParam("PreserveTopology", "Preserve Topology", "bool", DefaultValue = true, Description = "是否严格保持完整骨架拓扑：true 保留 Zhang-Suen 全部端枝与连通结构；false 在细化后剪除长度 <= 3px 的分支短毛刺。")]
public class RegionSkeletonOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionSkeleton;

    public RegionSkeletonOperator(ILogger<RegionSkeletonOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RegionSkeletonCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!RegionSkeletonCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryValidateAndResolveOptionalImage(@operator, inputs, out var backgroundMat, out var imageError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        if (!TryGetRequiredRegion(inputs, out var region, out var regionError) || region is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(regionError));
        }

        if (region.IsEmpty)
        {
            return Task.FromResult(CreateEmptyOutput(parameters.PreserveTopology));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (!RegionSkeletonCore.TryComputeSkeleton(region, parameters, out var skeletonResult, out var skeletonError, cancellationToken))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(skeletonError));
        }

        stopwatch.Stop();

        cancellationToken.ThrowIfCancellationRequested();

        Mat? visualization = null;
        try
        {
            visualization = backgroundMat is not null && !backgroundMat.Empty()
                ? CreateOverlayVisualization(backgroundMat, skeletonResult)
                : CreateStandaloneVisualization(region, skeletonResult);

            var output = CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "Region", skeletonResult.SkeletonRegion },
                { "SkeletonLength", skeletonResult.SkeletonLength },
                { "EndPoints", skeletonResult.EndPoints.Count },
                { "BranchPoints", skeletonResult.BranchPoints.Count },
                { "OriginalArea", skeletonResult.OriginalArea },
                { "ReductionRatio", skeletonResult.ReductionRatio },
                { "Algorithm", RegionSkeletonCore.AlgorithmName },
                { "Connectivity", RegionSkeletonCore.Connectivity },
                { "PreserveTopology", parameters.PreserveTopology },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });
            visualization = null;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "RegionSkeleton visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"RegionSkeleton visualization rendering failed: {ex.Message}"));
        }
        finally
        {
            visualization?.Dispose();
        }
    }

    private bool TryValidateAndResolveOptionalImage(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out Mat? backgroundMat,
        out string error)
    {
        backgroundMat = null;
        error = string.Empty;
        if (inputs is null ||
            !inputs.TryGetValue(RegionSkeletonCore.ImageInputPort, out var rawImage) ||
            rawImage is null)
        {
            return true;
        }

        if (!TryGetInputImage(inputs, RegionSkeletonCore.ImageInputPort, out var imageWrapper) || imageWrapper is null)
        {
            error = "Input 'Image' is not a valid image.";
            return false;
        }

        var candidateMat = imageWrapper.GetMat();
        if (candidateMat.Empty() || candidateMat.Rows <= 0 || candidateMat.Cols <= 0)
        {
            return true;
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            error = contractError;
            return false;
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(candidateMat.Depth());
        if (!RegionSkeletonCore.IsSupportedImageLayout(depthName, candidateMat.Channels(), out _, out error))
        {
            return false;
        }

        if (depthName is RegionSkeletonCore.DepthCv32F or RegionSkeletonCore.DepthCv64F &&
            !Cv2.CheckRange(candidateMat, quiet: true))
        {
            error = $"{RegionSkeletonCore.FailureCodeNonFiniteInput}: Input 'Image' {depthName} image contains NaN or Infinity values.";
            return false;
        }

        backgroundMat = candidateMat;
        return true;
    }

    private static bool TryGetRequiredRegion(
        Dictionary<string, object>? inputs,
        out Region? region,
        out string error)
    {
        region = null;
        if (inputs is not null &&
            inputs.TryGetValue(RegionSkeletonCore.RegionInputPort, out var rawRegion) &&
            rawRegion is Region typedRegion)
        {
            region = typedRegion;
            error = string.Empty;
            return true;
        }

        error = "Input region required.";
        return false;
    }

    private static Mat CreateOverlayVisualization(Mat background, RegionSkeletonResult result)
    {
        var canvas = EnsureDepthSafeBgr8Canvas(background);
        try
        {
            var plan = RegionSkeletonCore.CreateOverlayCanvasPlan(canvas.Width, canvas.Height);
            DrawClippedSkeleton(canvas, result, in plan, blendWithBackground: true);
            Cv2.PutText(
                canvas,
                $"Skeleton: {result.SkeletonLength}px E:{result.EndPoints.Count} B:{result.BranchPoints.Count}",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.5,
                new Scalar(0, 255, 255),
                2);
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    private static Mat CreateStandaloneVisualization(Region originalRegion, RegionSkeletonResult result)
    {
        var plan = RegionSkeletonCore.CreateStandaloneCanvasPlan(originalRegion);
        var canvas = new Mat(plan.CanvasHeight, plan.CanvasWidth, MatType.CV_8UC3, Scalar.Black);
        try
        {
            DrawClippedSkeleton(canvas, result, in plan, blendWithBackground: false);
            Cv2.PutText(
                canvas,
                $"Len:{result.SkeletonLength} E:{result.EndPoints.Count} B:{result.BranchPoints.Count}",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.5,
                new Scalar(0, 255, 255),
                2);
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    private static void DrawClippedSkeleton(
        Mat canvas,
        RegionSkeletonResult result,
        in RegionSkeletonCanvasPlan plan,
        bool blendWithBackground)
    {
        var runs = result.SkeletonRegion.RunLengths;
        for (var i = 0; i < runs.Count; i++)
        {
            if (!RegionSkeletonCore.TryClipRunToCanvas(runs[i], in plan, out var clipped))
            {
                continue;
            }

            if (blendWithBackground)
            {
                for (var x = clipped.StartX; x <= clipped.EndX; x++)
                {
                    var pixel = canvas.At<Vec3b>(clipped.Y, x);
                    pixel.Item0 = (byte)Math.Min(255, (int)Math.Round(pixel.Item0 * 0.8));
                    pixel.Item1 = (byte)Math.Min(255, (int)Math.Round(pixel.Item1 * 0.8 + 255.0 * 0.8));
                    pixel.Item2 = (byte)Math.Min(255, (int)Math.Round(pixel.Item2 * 0.8 + 255.0 * 0.8));
                    canvas.Set(clipped.Y, x, pixel);
                }
            }
            else
            {
                var yellow = new Vec3b(0, 255, 255);
                for (var x = clipped.StartX; x <= clipped.EndX; x++)
                {
                    canvas.Set(clipped.Y, x, yellow);
                }
            }
        }

        var endPoints = result.EndPoints;
        for (var i = 0; i < endPoints.Count; i++)
        {
            if (RegionSkeletonCore.TryClipPointToCanvas(endPoints[i].X, endPoints[i].Y, in plan, out var pt))
            {
                DrawFixedPointSafeFilledCircle(canvas, pt.X, pt.Y, 3, new Scalar(0, 0, 255));
            }
        }

        var branchPoints = result.BranchPoints;
        for (var i = 0; i < branchPoints.Count; i++)
        {
            if (RegionSkeletonCore.TryClipPointToCanvas(branchPoints[i].X, branchPoints[i].Y, in plan, out var pt))
            {
                DrawFixedPointSafeFilledCircle(canvas, pt.X, pt.Y, 4, new Scalar(255, 0, 0));
            }
        }
    }

    private static void DrawFixedPointSafeFilledCircle(Mat canvas, int centerX, int centerY, int radius, Scalar color)
    {
        if (canvas.Empty() || radius < 0)
        {
            return;
        }

        var pad = radius + 2;
        var roiX = Math.Max(0, centerX - pad);
        var roiY = Math.Max(0, centerY - pad);
        var roiRight = Math.Min(canvas.Cols, centerX + pad + 1);
        var roiBottom = Math.Min(canvas.Rows, centerY + pad + 1);
        if (roiRight <= roiX || roiBottom <= roiY)
        {
            return;
        }

        using var sub = canvas.SubMat(roiY, roiBottom, roiX, roiRight);
        Cv2.Circle(sub, new Point(centerX - roiX, centerY - roiY), radius, color, -1);
    }

    private OperatorExecutionOutput CreateEmptyOutput(bool preserveTopology)
    {
        var m = new Mat(
            RegionSkeletonCore.MinStandaloneCanvasHeight,
            RegionSkeletonCore.MinStandaloneCanvasWidth,
            MatType.CV_8UC3,
            Scalar.Black);
        try
        {
            Cv2.PutText(m, "Empty Region", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
            return OperatorExecutionOutput.Success(CreateImageOutput(m, new Dictionary<string, object>
            {
                { "Region", new Region() },
                { "SkeletonLength", 0 },
                { "EndPoints", 0 },
                { "BranchPoints", 0 },
                { "Algorithm", RegionSkeletonCore.AlgorithmName },
                { "Connectivity", RegionSkeletonCore.Connectivity },
                { "PreserveTopology", preserveTopology },
                { "Message", "Input region is empty" }
            }));
        }
        catch
        {
            m.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RegionSkeletonCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        using var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
        }
        else
        {
            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
            }
            else
            {
                using var half = new Mat();
                luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
                var halfMin = minVal * 0.5;
                var halfRange = (maxVal * 0.5) - halfMin;
                var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
                if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
                {
                    half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                }
                else
                {
                    Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
                }
            }
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }
}
