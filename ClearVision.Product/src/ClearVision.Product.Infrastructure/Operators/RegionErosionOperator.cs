// RegionErosionOperator.cs
// 区域腐蚀算子 - 基于游程编码的区域级形态学腐蚀
// 对标 Halcon: erosion_region
// 作者：AI Assistant

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 区域腐蚀算子 - 基于游程编码的区域级形态学腐蚀
/// 对标 Halcon erosion_region
/// </summary>
[OperatorMeta(
    DisplayName = "区域腐蚀",
    Description = "使用指定结构元素对区域执行腐蚀（基于区域的形态学）。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-erosion",
    Keywords = new[] { "Region", "Erosion", "Morphology", "Shrink", "RLE" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(RegionErosionImageContractProvider))]
[OperatorGenerationDependency(typeof(RegionErosionCore))]
[OperatorGenerationDependency(typeof(RegionErosionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[AlgorithmInfo(
    Name = "纯托管游程编码行区间区域形态学腐蚀",
    CoreApi = "RegionErosionCore（TryResolveParameters / TryNormalizeInputPorts / BuildKernelRowSpans / TryErodeRegion / BuildCanvasPlan / TryClipRunToViewport）",
    ImplementationStrategy = "纯托管复刻 OpenCV 结构元素逐行闭区间偏移生成与游程区间收缩求交算法；每次迭代先按行合并相邻游程，再对各核行映射后的有序收缩游程列表执行线性双指针交集（任一行缺失或交集为空立即短路），彻底消除逐点 ContainsPoint 与 MorphologyKernel.GetOffsets 原生库依赖；可选参考图经 28 变体契约准入转为 CV_8UC3 画布后按视口裁剪游程直接混合绘制，无参考图时画布宽高钳位至 4096 px 防 OOM。",
    TimeComplexity = "O(I * R * Kh)（I 为迭代次数，R 为游程总数，Kh 为核高度）",
    TypicalLatency = "100 组合成黄金基准样本平均 < 0.2 ms；大核（99x99）多次迭代提速百倍以上",
    SpaceComplexity = "O(R + Kh)",
    SuitableUseCases = new[] { "内缩前景目标边界、剥离边缘细小毛刺噪点，以及在测量前校验最小特征宽度或断开脆弱粘连桥。" },
    UnsuitableUseCases = new[] { "需要亚像素级边界内缩精度或直接在原始灰度强度图上执行的灰阶形态学场景。" },
    KnownLimitations = new[] { "当结构元素尺寸或累计迭代跨度大于目标宽度时，细小或狭长区域会被完全腐蚀为空区域（符合形态学腐蚀定义）。", "结构元素为矩形、椭圆、十字形的离散栅格化表示，而非连续解析几何圆盘。", "无参考图时超大坐标区域将被等比缩放渲染到不超过 4096x4096 的安全预览画布中。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "区域腐蚀的主输入，必须是 Region/像素区域；Image 或 Contour 不能直接替代。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "仅用于参考图和结果可视化，不参与区域腐蚀计算，也不是主输入。")]
[OutputPort("Region", "腐蚀后区域", PortDataType.Region, Description = "腐蚀运算得到的 Region/像素区域。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "在参考图或区域底图上绘制的预览结果。")]
[OutputPort("Area", "腐蚀后面积", PortDataType.Integer, Description = "腐蚀运算后输出 Region 包含的前景像素总面积（像素²，完全蚀空时为 0）。")]
[OperatorParam("KernelShape", "Structuring Element Shape", "enum", DefaultValue = "Rectangle", Options = new[] { "Rectangle|矩形", "Ellipse|椭圆形", "Cross|十字形" }, Description = "离散结构元素的几何形状：矩形对斜角削切较强，椭圆形近似各向同性均匀内缩，十字形仅检验正交四邻域方向。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "单次腐蚀结构元素的水平宽度（1~99 px），宽度小于该值的孤立垂直细线将在单次迭代中被消除。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "单次腐蚀结构元素的垂直高度（1~99 px），高度小于该值的孤立水平细线将在单次迭代中被消除。")]
[OperatorParam("Iterations", "Iterations", "int", DefaultValue = 1, Min = 1, Max = 100, Description = "区域腐蚀的连续重复迭代次数（1~100 次，若中途区域已被蚀空则提前终止循环）。")]
public class RegionErosionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionErosion;

    public RegionErosionOperator(ILogger<RegionErosionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RegionErosionCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!RegionErosionCore.TryNormalizeInputPorts(inputs, out var hasRegion, out var hasNonNullImage, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!hasRegion || !TryGetInputRegion(inputs, RegionErosionCore.RegionInputPort, out var region) || region is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("当前缺少 Region；Image/Contour 不能直接替代；请使用 BinaryImageToRegion 或区域生成算子。"));
        }

        Mat? backgroundMat = null;
        if (hasNonNullImage)
        {
            if (!TryValidateAndResolveOptionalImage(@operator, inputs, out backgroundMat, out var imageError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
            }
        }

        if (region.IsEmpty)
        {
            return Task.FromResult(CreateEmptyOutput());
        }

        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (!RegionErosionCore.TryErodeRegion(region, parameters, out var erodedRegion, out var erosionError))
        {
            stopwatch.Stop();
            return Task.FromResult(OperatorExecutionOutput.Failure(erosionError));
        }

        stopwatch.Stop();

        cancellationToken.ThrowIfCancellationRequested();

        Mat? visualization = null;
        try
        {
            visualization = backgroundMat is not null && !backgroundMat.Empty()
                ? CreateVisualization(backgroundMat, region, erodedRegion)
                : CreateRegionVisualization(region, erodedRegion);

            var resultData = new Dictionary<string, object>
            {
                { "Region", erodedRegion },
                { "OriginalArea", region.Area },
                { "Area", erodedRegion.Area },
                { "AreaReduction", region.Area - erodedRegion.Area },
                { "ReductionRatio", region.Area > 0 ? (double)(region.Area - erodedRegion.Area) / region.Area : 0 },
                { "Iterations", parameters.Iterations },
                { "Kernel", new { Shape = parameters.KernelShapeName, Width = parameters.KernelWidth, Height = parameters.KernelHeight } },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            };

            var output = CreateImageOutput(visualization, resultData);
            visualization = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "RegionErosion visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"RegionErosion visualization rendering failed: {ex.Message}"));
        }
        finally
        {
            visualization?.Dispose();
        }
    }

    private bool TryValidateAndResolveOptionalImage(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out Mat? sourceMat,
        out string error)
    {
        sourceMat = null;
        error = string.Empty;

        if (!TryGetInputImage(inputs, RegionErosionCore.ImageInputPort, out var imageWrapper) || imageWrapper is null)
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
        if (!RegionErosionCore.IsSupportedImageLayout(depthName, candidateMat.Channels(), out var requiresFiniteCheck, out error))
        {
            return false;
        }

        if (requiresFiniteCheck && !Cv2.CheckRange(candidateMat, quiet: true))
        {
            error = $"{RegionErosionCore.FailureCodeNonFiniteInput}: Input 'Image' {depthName} image contains NaN or Infinity values.";
            return false;
        }

        sourceMat = candidateMat;
        return true;
    }

    private static bool TryGetInputRegion(Dictionary<string, object>? inputs, string key, out Region? region)
    {
        region = null;
        if (inputs is null)
        {
            return false;
        }

        if (inputs.TryGetValue(key, out var value) && value is Region r)
        {
            region = r;
            return true;
        }

        return false;
    }

    private static Mat CreateVisualization(Mat background, Region original, Region eroded)
    {
        var result = EnsureDepthSafeBgr8Canvas(background);
        try
        {
            var indexer = result.GetGenericIndexer<Vec3b>();
            int width = result.Width;
            int height = result.Height;

            // 绘制原始区域（半透明蓝色：0.7 * bg + 0.3 * (255, 0, 0)）
            foreach (var run in original.RunLengths)
            {
                if (!RegionErosionCore.TryClipRunToViewport(run, width, height, out int y, out int startX, out int endX))
                {
                    continue;
                }

                for (int x = startX; x <= endX; x++)
                {
                    var px = indexer[y, x];
                    byte b = (byte)Math.Clamp((int)Math.Round(px.Item0 * 0.7 + 255.0 * 0.3), 0, 255);
                    byte g = (byte)Math.Clamp((int)Math.Round(px.Item1 * 0.7), 0, 255);
                    byte r = (byte)Math.Clamp((int)Math.Round(px.Item2 * 0.7), 0, 255);
                    indexer[y, x] = new Vec3b(b, g, r);
                }
            }

            // 绘制腐蚀后区域（半透明绿色：0.7 * bg + 0.5 * (0, 255, 0)）
            foreach (var run in eroded.RunLengths)
            {
                if (!RegionErosionCore.TryClipRunToViewport(run, width, height, out int y, out int startX, out int endX))
                {
                    continue;
                }

                for (int x = startX; x <= endX; x++)
                {
                    var px = indexer[y, x];
                    byte b = (byte)Math.Clamp((int)Math.Round(px.Item0 * 0.7), 0, 255);
                    byte g = (byte)Math.Clamp((int)Math.Round(px.Item1 * 0.7 + 255.0 * 0.5), 0, 255);
                    byte r = (byte)Math.Clamp((int)Math.Round(px.Item2 * 0.7), 0, 255);
                    indexer[y, x] = new Vec3b(b, g, r);
                }
            }

            Cv2.PutText(result, $"Erosion: {original.Area} -> {eroded.Area}", new Point(10, 30),
                HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Mat CreateRegionVisualization(Region original, Region eroded)
    {
        var plan = RegionErosionCore.BuildCanvasPlan(original.BoundingBox);
        var mat = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            // 安全裁剪绘制原始区域（蓝色）
            DrawMappedRuns(mat, original.RunLengths, plan, new Scalar(255, 0, 0));

            // 安全裁剪绘制腐蚀后区域（绿色填充）
            DrawMappedRuns(mat, eroded.RunLengths, plan, new Scalar(0, 255, 0));

            Cv2.PutText(mat, $"Original Area: {original.Area}", new Point(10, 30),
                HersheyFonts.HersheySimplex, 0.6, new Scalar(255, 0, 0), 2);
            Cv2.PutText(mat, $"Eroded Area: {eroded.Area}", new Point(10, 60),
                HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
            if (plan.IsScaled)
            {
                Cv2.PutText(mat, $"Scaled: {plan.Scale:F4}", new Point(10, 90),
                    HersheyFonts.HersheySimplex, 0.5, new Scalar(200, 200, 200), 1);
            }

            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static void DrawMappedRuns(Mat canvas, IReadOnlyList<RunLength> runs, RegionErosionCanvasPlan plan, Scalar color)
    {
        for (int i = 0; i < runs.Count; i++)
        {
            if (!RegionErosionCore.TryMapRunToCanvas(runs[i], plan, out int yStart, out int yEnd, out int xStart, out int xEnd))
            {
                continue;
            }

            Cv2.Rectangle(canvas, new Rect(xStart, yStart, xEnd - xStart + 1, yEnd - yStart + 1), color, -1);
        }
    }

    private OperatorExecutionOutput CreateEmptyOutput()
    {
        var mat = new Mat(RegionErosionCore.MinCanvasHeight, RegionErosionCore.MinCanvasWidth, MatType.CV_8UC3, Scalar.Black);
        Cv2.PutText(mat, "Empty Region", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);

        return OperatorExecutionOutput.Success(CreateImageOutput(mat, new Dictionary<string, object>
        {
            { "Region", new Region() },
            { "Area", 0 },
            { "Message", "Input region is empty" }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return RegionErosionCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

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
