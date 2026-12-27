// RegionDilationOperator.cs
// 区域膨胀算子 - 基于游程编码的区域级形态学膨胀
// 对标 Halcon: dilation_region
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
/// 区域膨胀算子 - 基于游程编码的区域级形态学膨胀
/// 对标 Halcon dilation_region
/// </summary>
[OperatorMeta(
    DisplayName = "区域膨胀",
    Description = "使用指定结构元素对区域执行膨胀（基于区域的形态学）。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-dilation",
    Keywords = new[] { "Region", "Dilation", "Morphology", "Expand", "Grow", "RLE" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(RegionDilationImageContractProvider))]
[OperatorGenerationDependency(typeof(RegionDilationCore))]
[OperatorGenerationDependency(typeof(RegionDilationImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[AlgorithmInfo(
    Name = "游程编码行区间归并区域膨胀",
    CoreApi = "RegionDilationCore.BuildKernelRowSpans -> long 区间映射与线性归并 -> 安全视口裁剪 RLE 叠加渲染",
    ImplementationStrategy = "在每次迭代中以纯托管方式将源区域每条游程直接与结构元素行区间做 long 算术映射并按行线性归并重叠/相邻区间，彻底消除 HashSet 点集展开 OOM；内置坐标界限、候选区间预算与输出总面积溢出门禁；可视化直接按裁剪后 RLE 游程在安全画布上叠加渲染。",
    TimeComplexity = "O(I * R * Kh * log(R * Kh))（I 为迭代次数，R 为游程数，Kh 为核高度）",
    TypicalLatency = "纯托管游程区间归并较逐像素 HashSet 展开显著提速",
    SpaceComplexity = "O(R * Kh)",
    SuitableUseCases = new[] { "外扩前景缺陷或屏蔽掩膜边界、在布尔运算前弥合细微间隙，以及为检测 ROI 增加像素级安全容差边距。" },
    UnsuitableUseCases = new[] { "要求膨胀结果自动裁剪在原图像边界内且下游无显式边界交集裁剪的流程。", "总像素面积超过安全上限（200,000,000 像素）的超大规模膨胀场景。" },
    KnownLimitations = new[] { "基于无界坐标集合设计，靠近图像边缘的区域膨胀后可能产生负坐标或超出原图宽高的游程。", "结构元素为矩形、椭圆、十字形的离散栅格化近似，多次迭代椭圆核会产生多边形化效应。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "区域膨胀的主输入，必须是 Region/像素区域；Image 或 Contour 不能直接替代。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "仅用于参考图和结果可视化，不参与区域膨胀计算，也不是主输入。")]
[OutputPort("Region", "膨胀后区域", PortDataType.Region, Description = "膨胀运算得到的 Region/像素区域。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "在参考图或区域底图上绘制的预览结果。")]
[OutputPort("Area", "膨胀后面积", PortDataType.Integer, Description = "膨胀运算后输出 Region 包含的前景像素总面积（像素²）。")]
[OperatorParam("KernelShape", "Structuring Element Shape", "enum", DefaultValue = "Rectangle", Options = new[] { "Rectangle|矩形", "Ellipse|椭圆形", "Cross|十字形" }, Description = "离散结构元素的几何形状：矩形沿外接框扩张，椭圆形按近似圆弧均匀外扩，十字形仅向四邻域方向生长。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "单次膨胀结构元素的水平宽度（1~99 px），决定左右方向的外扩跨度。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "单次膨胀结构元素的垂直高度（1~99 px），决定上下方向的外扩跨度。")]
[OperatorParam("Iterations", "Iterations", "int", DefaultValue = 1, Min = 1, Max = 100, Description = "区域膨胀的连续重复迭代次数（1~100 次），总外扩半径随迭代次数线性累加。")]
public class RegionDilationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionDilation;

    public RegionDilationOperator(ILogger<RegionDilationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RegionDilationCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!RegionDilationCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        // 获取输入区域
        if (!TryGetInputRegion(inputs, RegionDilationCore.RegionInputPort, out var region) || region == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("当前缺少 Region；Image/Contour 不能直接替代；请使用 BinaryImageToRegion 或区域生成算子。"));
        }

        if (!TryValidateAndResolveOptionalImage(@operator, inputs, out var backgroundMat, out var imageError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        if (region.IsEmpty)
        {
            return Task.FromResult(CreateEmptyOutput());
        }

        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // 执行纯托管 RLE 行区间归并膨胀
        if (!RegionDilationCore.TryDilateRegion(region, parameters, out var dilatedRegion, out var dilationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(dilationError));
        }

        stopwatch.Stop();

        cancellationToken.ThrowIfCancellationRequested();

        // 安全创建可视化图像（按裁剪后 RLE 游程直接渲染，避免 ToMat / GetContourPoints OOM 与溢出）
        Mat? visualization = null;
        try
        {
            visualization = backgroundMat is not null && !backgroundMat.Empty()
                ? CreateVisualization(backgroundMat, region, dilatedRegion)
                : CreateRegionVisualization(region, dilatedRegion);

            var resultData = new Dictionary<string, object>
            {
                { "Region", dilatedRegion },
                { "OriginalArea", region.Area },
                { "Area", dilatedRegion.Area },
                { "AreaIncrease", dilatedRegion.Area - region.Area },
                { "IncreaseRatio", region.Area > 0 ? (double)(dilatedRegion.Area - region.Area) / region.Area : 0 },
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
            Logger.LogWarning(ex, "RegionDilation visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"RegionDilation visualization rendering failed: {ex.Message}"));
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

        if (inputs is null || !inputs.TryGetValue(RegionDilationCore.ImageInputPort, out var rawImage) || rawImage is null)
        {
            return true;
        }

        if (!TryGetInputImage(inputs, RegionDilationCore.ImageInputPort, out var imageWrapper) || imageWrapper is null)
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
        if (!RegionDilationCore.IsSupportedImageLayout(depthName, candidateMat.Channels(), out error))
        {
            return false;
        }

        if (depthName is RegionDilationCore.DepthCv32F or RegionDilationCore.DepthCv64F &&
            !Cv2.CheckRange(candidateMat, quiet: true))
        {
            error = $"{RegionDilationCore.FailureCodeNonFiniteInput}: Input 'Image' {depthName} image contains NaN or Infinity values.";
            return false;
        }

        backgroundMat = candidateMat;
        return true;
    }

    private static bool TryGetInputRegion(Dictionary<string, object>? inputs, string key, out Region? region)
    {
        region = null;
        if (inputs == null)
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

    private static Mat CreateVisualization(Mat background, Region original, Region dilated)
    {
        var result = EnsureDepthSafeBgr8Canvas(background);
        try
        {
            // 绘制膨胀后区域（半透明红色），按视口裁剪游程直接混合
            BlendRuns(result, dilated, 0, 0, new Scalar(0, 0, 255), 0.7, 0.3);

            // 绘制原始区域（半透明绿色），按视口裁剪游程直接混合
            BlendRuns(result, original, 0, 0, new Scalar(0, 255, 0), 0.7, 0.5);

            Cv2.PutText(
                result,
                $"Dilation: {original.Area} -> {dilated.Area}",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(0, 255, 0),
                2);

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Mat CreateRegionVisualization(Region original, Region dilated)
    {
        var plan = RegionDilationCore.BuildPreviewCanvasPlan(dilated.BoundingBox);
        var mat = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            // 填充膨胀后区域（红色），直接裁剪至安全预览画布
            FillRuns(mat, dilated, plan.OffsetX, plan.OffsetY, new Scalar(0, 0, 255));

            // 叠加原始区域（绿色半透明）
            BlendRuns(mat, original, plan.OffsetX, plan.OffsetY, new Scalar(0, 255, 0), 0.4, 0.6);

            Cv2.PutText(
                mat,
                $"Original Area: {original.Area}",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(0, 255, 0),
                2);
            Cv2.PutText(
                mat,
                $"Dilated Area: {dilated.Area}",
                new Point(10, 60),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(0, 0, 255),
                2);

            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static void FillRuns(Mat canvas, Region region, long offsetX, long offsetY, Scalar color)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        var indexer = canvas.GetGenericIndexer<Vec3b>();
        var pixel = new Vec3b(
            (byte)Math.Clamp((int)Math.Round(color.Val0), 0, 255),
            (byte)Math.Clamp((int)Math.Round(color.Val1), 0, 255),
            (byte)Math.Clamp((int)Math.Round(color.Val2), 0, 255));

        foreach (var run in region.RunLengths)
        {
            if (!RegionDilationCore.TryClipRunToViewport(run, offsetX, offsetY, width, height, out int y, out int startX, out int endX))
            {
                continue;
            }

            for (int x = startX; x <= endX; x++)
            {
                indexer[y, x] = pixel;
            }
        }
    }

    private static void BlendRuns(
        Mat canvas,
        Region region,
        long offsetX,
        long offsetY,
        Scalar color,
        double canvasWeight,
        double overlayWeight)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        var indexer = canvas.GetGenericIndexer<Vec3b>();
        double addB = color.Val0 * overlayWeight;
        double addG = color.Val1 * overlayWeight;
        double addR = color.Val2 * overlayWeight;

        foreach (var run in region.RunLengths)
        {
            if (!RegionDilationCore.TryClipRunToViewport(run, offsetX, offsetY, width, height, out int y, out int startX, out int endX))
            {
                continue;
            }

            for (int x = startX; x <= endX; x++)
            {
                var px = indexer[y, x];
                byte b = (byte)Math.Clamp((int)Math.Round(px.Item0 * canvasWeight + addB), 0, 255);
                byte g = (byte)Math.Clamp((int)Math.Round(px.Item1 * canvasWeight + addG), 0, 255);
                byte r = (byte)Math.Clamp((int)Math.Round(px.Item2 * canvasWeight + addR), 0, 255);
                indexer[y, x] = new Vec3b(b, g, r);
            }
        }
    }

    private OperatorExecutionOutput CreateEmptyOutput()
    {
        var mat = new Mat(300, 400, MatType.CV_8UC3, Scalar.Black);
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
        return RegionDilationCore.TryResolveParameters(@operator, out _, out var error)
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
