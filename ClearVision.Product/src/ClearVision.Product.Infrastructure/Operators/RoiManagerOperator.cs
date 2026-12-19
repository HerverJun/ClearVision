// RoiManagerOperator.cs
// ROI 裁剪与掩膜算子 - 支持矩形、圆形和多边形区域（CV_8U/CV_16U/CV_32F × C1/C3/C4 原生保位深保通道与防定点溢出安全光栅化）
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// ROI 裁剪与掩膜算子 - 矩形/圆形/多边形区域选择
/// </summary>
[OperatorMeta(
    DisplayName = "ROI裁剪与掩膜",
    Description = "按矩形、圆形或多边形 ROI 裁剪图像或应用掩膜，保留源图像位深与通道数并输出空间上下文。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "roi",
    Keywords = new[] { "ROI", "区域", "感兴趣区", "掩膜", "选区", "Region", "Mask", "Area of interest", "ROI管理器" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多形状感兴趣区域（ROI）裁剪、二值掩膜与空间坐标系传递",
    CoreApi = "RoiManagerCore / Mat.CopyTo / Cv2.Circle / Cv2.FillPoly / Cv2.CheckRange / SpatialContextV1",
    ImplementationStrategy = "前置执行大小写无关图像端口规范化、CV_8U/CV_16U/CV_32F（1/3/4 通道）位深通道校验与 CV_32F 有限值门禁，仅按当前激活 Shape 物理隔离解析几何参数；多边形采用局部锚点指数缩放鞋带面积检验共线退化并以双精度 Sutherland-Hodgman 精确裁剪至图像画布，大坐标/大半径圆与超 16384 尺寸画布自动切换纯托管扫描线光栅化以彻底消除 OpenCV 16 位定点溢出；Crop 模式以独立缓冲区截取有效外接矩形并构建追加平移链的 RoiLocal 空间上下文，Mask 模式保持全图尺寸按掩膜无损复制源像素并透传原坐标系。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "掩膜光栅化与掩膜复制/子图克隆均在原图内存尺度完成，百万像素图像通常耗时 1~3 毫秒",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[]
    {
        "圆形表盘、超大曲率半径弧边、异形冲压件或多边形检测区内屏蔽夹具与外部背景干扰，同时输出与全图等尺寸的 CV_8UC1 二值掩膜",
        "8 位、16 位无符号整型或 32 位浮点灰度/BGR/BGRA 局部 ROI 裁剪检测后，通过 SpatialContextV1 将局部检出坐标自动映射还原至父图像或标定世界坐标系的级联流程"
    },
    UnsuitableUseCases = new[]
    {
        "旋转斜矩形区域的无黑边旋转摆正裁剪（Polygon 裁剪仍输出轴对齐外接正矩形并在斜边外置零，摆正需用仿射或透视变换）",
        "单次调用同时管理多个互不连通分离多边形或带内部镂空孔洞的复合环形掩膜（当前仅支持单个几何形状）"
    },
    KnownLimitations = new[]
    {
        "仅当 PolygonPoints 未配置、为空白字符串或为合法 0 元素空 JSON 数组 [] 时兼容回退至整幅图像范围；损坏 JSON、顶点数少于 3 个、共线零面积或与图像无有效面积交集时均严格失败关闭",
        "仅支持 1 通道、3 通道或 4 通道且位深为 CV_8U、CV_16U 或有限值 CV_32F 的输入图像；若几何区域与源图像范围无有效交集，算子直接返回“ROI区域超出图像边界”失败"
    },
    Dependencies = new[] { "OpenCvSharp", "RoiManagerCore" }
)]
[OperatorImageContractProvider(typeof(RoiManagerImageContractProvider))]
[OperatorGenerationDependency(typeof(RoiManagerCore))]
[OperatorGenerationDependency(typeof(RoiManagerImageContractProvider))]
[OperatorGenerationDependency(typeof(SpatialContextV1))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取局部区域或施加二值掩膜的源图像，支持 CV_8U、CV_16U 或有限值 CV_32F 位深的 1/3/4 通道图像（可附带上游空间上下文）。")]
[OutputPort("Image", "ROI图像", PortDataType.Image, Description = "保留源图像位深与通道数的目标图像：Crop 模式输出有效外接矩形尺寸独立缓冲区图像（圆形/多边形在形状外置零），Mask 模式输出与原图等尺寸且掩膜外置零的图像。")]
[OutputPort("Mask", "掩膜", PortDataType.Image, Description = "始终与输入源图像尺寸完全一致的单通道 8 位二值掩膜图像（CV_8UC1），ROI 内部为 255，外部为 0。")]
[OutputPort("SpatialContext", "空间上下文", PortDataType.Any, Description = "描述输出 ROI图像 像素坐标系与父坐标系变换关系的 SpatialContextV1 对象（Crop 模式追加局部平移矩阵，Mask 模式原样透传）。")]
[OperatorParam("Shape", "形状", "enum", Description = "感兴趣区域的几何形状类型：支持轴对齐矩形（Rectangle）、正圆形（Circle）或任意顶点多边形（Polygon）。", DefaultValue = RoiManagerCore.DefaultShapeName, Options = new[] { "Rectangle|矩形", "Circle|圆形", "Polygon|多边形" })]
[OperatorParam("Operation", "操作", "enum", Description = "ROI 作用方式：Crop 裁剪为有效外接矩形子图并更新局部空间坐标系，Mask 保持原图尺寸仅将 ROI 外部像素置零。", DefaultValue = RoiManagerCore.DefaultOperationName, Options = new[] { "Crop|裁剪", "Mask|掩膜" })]
[OperatorParam("X", "X", "int", Description = "当形状为 Rectangle 时，矩形左上角在源图像中的水平列坐标（单位 px，最小值 0）。", DefaultValue = RoiManagerCore.DefaultX, Min = 0)]
[OperatorParam("Y", "Y", "int", Description = "当形状为 Rectangle 时，矩形左上角在源图像中的垂直行坐标（单位 px，最小值 0）。", DefaultValue = RoiManagerCore.DefaultY, Min = 0)]
[OperatorParam("Width", "宽度", "int", Description = "当形状为 Rectangle 时，矩形区域的水平像素宽度（单位 px，最小值 1，超出右边界部分自动裁剪至图像边缘）。", DefaultValue = RoiManagerCore.DefaultWidth, Min = 1)]
[OperatorParam("Height", "高度", "int", Description = "当形状为 Rectangle 时，矩形区域的垂直像素高度（单位 px，最小值 1，超出下边界部分自动裁剪至图像边缘）。", DefaultValue = RoiManagerCore.DefaultHeight, Min = 1)]
[OperatorParam("CenterX", "圆心X", "int", Description = "当形状为 Circle 时，圆形 ROI 中心的水平像素列坐标（单位 px）。", DefaultValue = RoiManagerCore.DefaultCenterX)]
[OperatorParam("CenterY", "圆心Y", "int", Description = "当形状为 Circle 时，圆形 ROI 中心的垂直像素行坐标（单位 px）。", DefaultValue = RoiManagerCore.DefaultCenterY)]
[OperatorParam("Radius", "半径", "int", Description = "当形状为 Circle 时，圆形 ROI 的像素半径（单位 px，最小值 1）。", DefaultValue = RoiManagerCore.DefaultRadius, Min = 1)]
[OperatorParam("PolygonPoints", "多边形顶点(JSON)", "string", Description = "当形状为 Polygon 时的顶点坐标 JSON 数组（支持 [[x,y],...] 或含 x/y/imageX/imageY/pixelX/pixelY 的对象数组，单位 px；空数组 [] 回退整图，少于 3 点、共线退化或损坏 JSON 均报错拦截）。", DefaultValue = RoiManagerCore.DefaultPolygonPointsJson)]
[OperatorParameterRule("X", DisabledWhenAll = new[] { "Shape!=Rectangle" }, HiddenWhenAll = new[] { "Shape!=Rectangle" }, IgnoredWhenAll = new[] { "Shape!=Rectangle" }, ReasonCode = RoiManagerCore.RectangleParamRuleReasonCode)]
[OperatorParameterRule("Y", DisabledWhenAll = new[] { "Shape!=Rectangle" }, HiddenWhenAll = new[] { "Shape!=Rectangle" }, IgnoredWhenAll = new[] { "Shape!=Rectangle" }, ReasonCode = RoiManagerCore.RectangleParamRuleReasonCode)]
[OperatorParameterRule("Width", DisabledWhenAll = new[] { "Shape!=Rectangle" }, HiddenWhenAll = new[] { "Shape!=Rectangle" }, IgnoredWhenAll = new[] { "Shape!=Rectangle" }, ReasonCode = RoiManagerCore.RectangleParamRuleReasonCode)]
[OperatorParameterRule("Height", DisabledWhenAll = new[] { "Shape!=Rectangle" }, HiddenWhenAll = new[] { "Shape!=Rectangle" }, IgnoredWhenAll = new[] { "Shape!=Rectangle" }, ReasonCode = RoiManagerCore.RectangleParamRuleReasonCode)]
[OperatorParameterRule("CenterX", DisabledWhenAll = new[] { "Shape!=Circle" }, HiddenWhenAll = new[] { "Shape!=Circle" }, IgnoredWhenAll = new[] { "Shape!=Circle" }, ReasonCode = RoiManagerCore.CircleParamRuleReasonCode)]
[OperatorParameterRule("CenterY", DisabledWhenAll = new[] { "Shape!=Circle" }, HiddenWhenAll = new[] { "Shape!=Circle" }, IgnoredWhenAll = new[] { "Shape!=Circle" }, ReasonCode = RoiManagerCore.CircleParamRuleReasonCode)]
[OperatorParameterRule("Radius", DisabledWhenAll = new[] { "Shape!=Circle" }, HiddenWhenAll = new[] { "Shape!=Circle" }, IgnoredWhenAll = new[] { "Shape!=Circle" }, ReasonCode = RoiManagerCore.CircleParamRuleReasonCode)]
[OperatorParameterRule("PolygonPoints", DisabledWhenAll = new[] { "Shape!=Polygon" }, HiddenWhenAll = new[] { "Shape!=Polygon" }, IgnoredWhenAll = new[] { "Shape!=Polygon" }, ReasonCode = RoiManagerCore.PolygonParamRuleReasonCode)]
public class RoiManagerOperator : OperatorBase
{
    public const string SpatialContextOutputKey = "SpatialContext";
    public const string MaskSpatialContextOutputKey = "MaskSpatialContext";
    public const string ImageSpatialContextInputKey = "ImageSpatialContext";

    public override OperatorType OperatorType => OperatorType.RoiManager;

    public RoiManagerOperator(ILogger<RoiManagerOperator> logger) : base(logger)
    {
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RoiManagerCore.ValidateParameters(@operator);

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RoiManagerCore.TryGetInputEntryCaseInsensitive(
                inputs,
                "Image",
                out var matchedImageKey,
                out var hasImageValue,
                out var rawImagePayload,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        if (!hasImageValue || inputs is null || rawImagePayload is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        // 若输入键与规范端口名 "Image" 大小写不一致（如小写 "image"），先规范化键名并补调权威图像输入契约门禁
        if (!inputs.ContainsKey("Image"))
        {
            inputs.Remove(matchedImageKey);
            inputs["Image"] = rawImagePayload;
            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    inputs,
                    out var contractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
            }
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Width <= 0 || src.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var depth = src.Depth();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        var hasNonFiniteFloat = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!RoiManagerCore.TryValidateImageLayout(
                depthName,
                src.Channels(),
                hasNonFiniteFloat,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (!RoiManagerCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!RoiManagerCore.TryBuildExecutionPlan(parameters, src.Width, src.Height, out var plan, out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        var inputSpatialContext = RoiManagerCore.ResolveInputSpatialContext(inputs);
        Mat? mask = null;
        Mat? resultImage = null;

        try
        {
            mask = new Mat(src.Size(), MatType.CV_8UC1, Scalar.All(0));

            switch (plan.Shape)
            {
                case RoiManagerShape.Rectangle:
                    ProcessRectangle(src, mask, plan.Operation, plan.RegionBounds, out resultImage);
                    break;

                case RoiManagerShape.Circle:
                    ProcessCircle(
                        src,
                        mask,
                        plan.Operation,
                        parameters.CenterX,
                        parameters.CenterY,
                        parameters.Radius,
                        plan.RegionBounds,
                        out resultImage);
                    break;

                case RoiManagerShape.Polygon:
                    ProcessPolygon(src, mask, plan, out resultImage);
                    break;

                default:
                    return Task.FromResult(OperatorExecutionOutput.Failure("形状必须是: Rectangle, Circle, Polygon"));
            }

            if (resultImage.Depth() == MatType.CV_32F && !Cv2.CheckRange(resultImage, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{RoiManagerCore.FailureCodeNonFiniteOutput}: ROI output CV_32F image contains NaN or Infinity values."));
            }

            var outputImage = resultImage;
            resultImage = null;
            var maskOutput = mask;
            mask = null;

            var additionalData = new Dictionary<string, object>
            {
                { "Shape", parameters.CanonicalShape },
                { "Operation", parameters.CanonicalOperation },
                { "ParentWidth", src.Width },
                { "ParentHeight", src.Height },
                { "Mask", new ImageWrapper(maskOutput) },
                { SpatialContextOutputKey, RoiManagerCore.BuildImageSpatialContext(inputSpatialContext, @operator, parameters.Operation, plan.OutputBounds) },
                { MaskSpatialContextOutputKey, RoiManagerCore.BuildPassThroughSpatialContext(inputSpatialContext, @operator, "Mask") }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputImage, additionalData)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "[RoiManager] ROI execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"ROI处理失败: {ex.Message}"));
        }
        finally
        {
            resultImage?.Dispose();
            mask?.Dispose();
        }
    }

    private static void ProcessRectangle(
        Mat src,
        Mat mask,
        RoiManagerOperation operation,
        RoiManagerRect regionBounds,
        out Mat resultImage)
    {
        var rect = ToCvRect(regionBounds);
        using (var maskSubView = new Mat(mask, rect))
        {
            maskSubView.SetTo(Scalar.All(255));
        }

        if (operation == RoiManagerOperation.Crop)
        {
            // 裁剪模式：克隆独立缓冲区，禁止将未克隆子矩阵交给 ImageWrapper / MatPool
            using var subView = new Mat(src, rect);
            resultImage = subView.Clone();
        }
        else
        {
            resultImage = new Mat(src.Size(), src.Type(), Scalar.All(0));
            src.CopyTo(resultImage, mask);
        }
    }

    private static void ProcessCircle(
        Mat src,
        Mat mask,
        RoiManagerOperation operation,
        int centerX,
        int centerY,
        int radius,
        RoiManagerRect regionBounds,
        out Mat resultImage)
    {
        if (RoiManagerCore.RequiresManagedCircleRasterization(centerX, centerY, radius, src.Width, src.Height))
        {
            RasterizeManagedCircleIntoMat(mask, centerX, centerY, radius);
        }
        else
        {
            Cv2.Circle(mask, new Point(centerX, centerY), radius, Scalar.All(255), -1);
        }

        if (operation == RoiManagerOperation.Crop)
        {
            var rect = ToCvRect(regionBounds);
            using var cropped = new Mat(src, rect);
            using var croppedMask = new Mat(mask, rect);
            resultImage = new Mat(cropped.Size(), src.Type(), Scalar.All(0));
            cropped.CopyTo(resultImage, croppedMask);
        }
        else
        {
            resultImage = new Mat(src.Size(), src.Type(), Scalar.All(0));
            src.CopyTo(resultImage, mask);
        }
    }

    private static void ProcessPolygon(
        Mat src,
        Mat mask,
        in RoiManagerExecutionPlan plan,
        out Mat resultImage)
    {
        if (plan.PolygonUseFullImageFallback)
        {
            mask.SetTo(Scalar.All(255));
            resultImage = src.Clone();
            return;
        }

        if (RoiManagerCore.RequiresManagedPolygonRasterization(src.Width, src.Height))
        {
            RasterizeManagedPolygonIntoMat(mask, plan.RasterPolygonPoints);
        }
        else
        {
            var cvPoints = new Point[plan.RasterPolygonPoints.Count];
            for (var i = 0; i < cvPoints.Length; i++)
            {
                cvPoints[i] = new Point(plan.RasterPolygonPoints[i].X, plan.RasterPolygonPoints[i].Y);
            }

            Cv2.FillPoly(mask, [cvPoints], Scalar.All(255));
        }

        if (plan.Operation == RoiManagerOperation.Crop)
        {
            var rect = ToCvRect(plan.RegionBounds);
            using var cropped = new Mat(src, rect);
            using var croppedMask = new Mat(mask, rect);
            resultImage = new Mat(cropped.Size(), src.Type(), Scalar.All(0));
            cropped.CopyTo(resultImage, croppedMask);
        }
        else
        {
            resultImage = new Mat(src.Size(), src.Type(), Scalar.All(0));
            src.CopyTo(resultImage, mask);
        }
    }

    private static unsafe void RasterizeManagedCircleIntoMat(
        Mat mask,
        int centerX,
        int centerY,
        int radius)
    {
        if (!RoiManagerCore.TryGetCircleInclusiveYRange(mask.Rows, centerY, radius, out var yTop, out var yBottom))
        {
            return;
        }

        var width = mask.Cols;
        for (var y = yTop; y <= yBottom; y++)
        {
            var rowSpan = new Span<byte>((void*)mask.Ptr(y), width);
            RoiManagerCore.RasterizeCircleRow(rowSpan, y, centerX, centerY, radius);
        }
    }

    private static unsafe void RasterizeManagedPolygonIntoMat(
        Mat mask,
        IReadOnlyList<RoiManagerIntPoint> rasterPolygonPoints)
    {
        RoiManagerCore.RasterizePolygonSpans(
            mask.Cols,
            mask.Rows,
            rasterPolygonPoints,
            mask,
            static (targetMask, y, xLeft, xRight) =>
            {
                var rowSpan = new Span<byte>((void*)targetMask.Ptr(y), targetMask.Cols);
                rowSpan.Slice(xLeft, xRight - xLeft + 1).Fill(255);
            });
    }

    private static Rect ToCvRect(RoiManagerRect rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);
}
