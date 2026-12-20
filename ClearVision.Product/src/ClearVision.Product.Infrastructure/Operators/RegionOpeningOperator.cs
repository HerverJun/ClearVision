// RegionOpeningOperator.cs
// 区域开运算算子 - 先腐蚀后膨胀，用于去除小噪声
// 对标 Halcon: opening_region
// 作者：AI Assistant

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "区域开运算",
    Description = "执行开运算（先腐蚀后膨胀），用于去噪并平滑区域边界。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-opening",
    Keywords = new[] { "Region", "Opening", "Morphology", "NoiseRemoval", "Smooth" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(RegionOpeningImageContractProvider))]
[OperatorGenerationDependency(typeof(RegionOpeningCore))]
[OperatorGenerationDependency(typeof(RegionOpeningImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[AlgorithmInfo(
    Name = "纯托管游程编码行区间区域形态学开运算",
    CoreApi = "RegionOpeningCore（TryResolveParameters / TryNormalizeInputPorts / BuildKernelRowSpans / TryOpenRegion / CreatePreviewCanvasPlan / TryClipRunToViewport）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "使用纯托管离散结构元素行区间生成器精确复刻 OpenCV getStructuringElement 偏移，在 RLE 行区间上先执行有序区间收缩求交腐蚀（若为空直接短路返回），再执行区间映射排序归并膨胀，严格满足反扩展性、单调性与幂等性；可选参考图经 28 变体契约准入转为 CV_8UC3 画布并直接按裁剪后的 RLE 游程叠加渲染，避免大跨度区域 ToMat OOM。",
    TimeComplexity = "O(R*S*log Rrow + R'*S*log(R'*S))（R、R' 为腐蚀前后游程数，S 为核行数，无逐像素 HashSet 展开）",
    TypicalLatency = "常规工业区域 < 1 ms",
    SpaceComplexity = "O(R + R' + S)",
    SuitableUseCases = new[] { "滤除孤立前景噪点、削平区域边缘细小突起毛刺并断开纤细粘连桥，同时保持大块主体区域面积基本不变。" },
    UnsuitableUseCases = new[] { "需要保留尺寸小于所选结构元素的微小真实缺陷（如针孔、细裂纹）的检测场景。" },
    KnownLimitations = new[] { "当结构元素尺寸大于窄桥或细长目标宽度时，开运算会将其彻底抹除或截断。", "单次执行仅包含一轮先腐蚀后膨胀；多轮开运算需在流程中显式串联。", "无参考图预览画布最大尺寸钳位为 4096×4096 px，超出部分仅裁剪预览显示，不影响输出 Region 坐标与面积。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "区域开运算的主输入，必须是 Region/像素区域；Image 或 Contour 不能直接替代。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "仅用于参考图和结果可视化，不参与区域开运算计算，也不是主输入。")]
[OutputPort("Region", "开运算后区域", PortDataType.Region, Description = "开运算得到的 Region/像素区域。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "在参考图或区域底图上绘制的预览结果。")]
[OutputPort("Area", "开运算后面积", PortDataType.Integer, Description = "开运算去噪后输出 Region 包含的前景像素总面积（像素²）。")]
[OperatorParam("KernelShape", "Structuring Element Shape", "enum", DefaultValue = "Rectangle", Options = new[] { "Rectangle|矩形", "Ellipse|椭圆形", "Cross|十字形" }, Description = "离散结构元素的几何形状：椭圆形适合圆滑过渡区域外轮廓，矩形适合平直边缘毛刺修整，十字形仅抑制四邻域单点突起。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "结构元素的水平宽度（1~99 px），水平宽度小于该尺寸的突起或噪点将被滤除。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "结构元素的垂直高度（1~99 px），垂直高度小于该尺寸的突起或噪点将被滤除。")]
public class RegionOpeningOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionOpening;

    public RegionOpeningOperator(ILogger<RegionOpeningOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RegionOpeningCore.TryNormalizeInputPorts(inputs, out var hasImage, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!RegionOpeningCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputRegion(inputs, RegionOpeningCore.RegionInputPort, out var region) || region is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("当前缺少 Region；Image/Contour 不能直接替代；请使用 BinaryImageToRegion 或区域生成算子。"));
        }

        Mat? backgroundMat = null;
        if (hasImage && !TryValidateAndResolveOptionalImage(@operator, inputs, out backgroundMat, out var imageError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        if (region.IsEmpty)
        {
            return Task.FromResult(CreateEmptyOutput());
        }

        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (!RegionOpeningCore.TryOpenRegion(region, parameters, out var opened, out var openError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(openError));
        }
        stopwatch.Stop();

        cancellationToken.ThrowIfCancellationRequested();

        Mat? visualization = null;
        try
        {
            visualization = backgroundMat is not null && !backgroundMat.Empty()
                ? CreateVisualization(backgroundMat, region, opened)
                : CreateRegionVisualization(region, opened);

            var resultData = new Dictionary<string, object>
            {
                { "Region", opened },
                { "OriginalArea", region.Area },
                { "Area", opened.Area },
                { "AreaChange", opened.Area - region.Area },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds },
                { "Kernel", new { Shape = parameters.KernelShapeName, Width = parameters.KernelWidth, Height = parameters.KernelHeight } }
            };

            var output = CreateImageOutput(visualization, resultData);
            visualization = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "RegionOpening visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"RegionOpening visualization rendering failed: {ex.Message}"));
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
        if (inputs is null)
        {
            return true;
        }

        if (!TryGetInputImage(inputs, RegionOpeningCore.ImageInputPort, out var imageWrapper) || imageWrapper is null)
        {
            error = $"Input '{RegionOpeningCore.ImageInputPort}' is not a valid image.";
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
        if (!RegionOpeningCore.IsSupportedImageLayout(depthName, candidateMat.Channels(), out error))
        {
            return false;
        }

        if (depthName is RegionOpeningCore.DepthCv32F or RegionOpeningCore.DepthCv64F &&
            !Cv2.CheckRange(candidateMat, quiet: true))
        {
            error = $"{RegionOpeningCore.FailureCodeNonFiniteInput}: Input '{RegionOpeningCore.ImageInputPort}' {depthName} image contains NaN or Infinity values.";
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

    private static Mat CreateVisualization(Mat background, Region original, Region opened)
    {
        var result = EnsureDepthSafeBgr8Canvas(background);
        try
        {
            if (!opened.IsEmpty && result.Width > 0 && result.Height > 0)
            {
                var indexer = result.GetGenericIndexer<Vec3b>();
                foreach (var run in opened.RunLengths)
                {
                    if (!RegionOpeningCore.TryClipRunToViewport(
                            run,
                            offsetX: 0,
                            offsetY: 0,
                            result.Width,
                            result.Height,
                            out var destY,
                            out var destStartX,
                            out var destEndX))
                    {
                        continue;
                    }

                    for (int x = destStartX; x <= destEndX; x++)
                    {
                        var pixel = indexer[destY, x];
                        byte b = ClampToByte(pixel.Item0 * 0.7);
                        byte g = ClampToByte(pixel.Item1 * 0.7 + 127.5);
                        byte r = ClampToByte(pixel.Item2 * 0.7);
                        indexer[destY, x] = new Vec3b(b, g, r);
                    }
                }
            }

            Cv2.PutText(result, $"Opening: {original.Area} -> {opened.Area}", new Point(10, 30),
                HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Mat CreateRegionVisualization(Region original, Region opened)
    {
        var plan = RegionOpeningCore.CreatePreviewCanvasPlan(original);
        var mat = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            if (!opened.IsEmpty)
            {
                var green = new Vec3b(0, 255, 0);
                var indexer = mat.GetGenericIndexer<Vec3b>();
                foreach (var run in opened.RunLengths)
                {
                    if (!RegionOpeningCore.TryClipRunToViewport(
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
                        indexer[destY, x] = green;
                    }
                }
            }

            Cv2.PutText(mat, $"Original: {original.Area}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(255, 255, 255), 2);
            Cv2.PutText(mat, $"Opened: {opened.Area}", new Point(10, 60), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static byte ClampToByte(double value)
    {
        int rounded = (int)Math.Round(value, MidpointRounding.ToEven);
        return (byte)Math.Clamp(rounded, 0, 255);
    }

    private OperatorExecutionOutput CreateEmptyOutput()
    {
        var mat = new Mat(RegionOpeningCore.MinPreviewCanvasHeight, RegionOpeningCore.MinPreviewCanvasWidth, MatType.CV_8UC3, Scalar.Black);
        Cv2.PutText(mat, "Empty Region", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
        return OperatorExecutionOutput.Success(CreateImageOutput(mat, new Dictionary<string, object>
        {
            { "Region", new Region() },
            { "Area", 0 },
            { "Message", "Input region is empty" }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RegionOpeningCore.TryResolveParameters(@operator, out _, out var error)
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
