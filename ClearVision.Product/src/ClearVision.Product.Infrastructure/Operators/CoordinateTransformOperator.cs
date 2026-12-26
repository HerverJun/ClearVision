using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "像素到物理坐标（单点）",
    Description = "使用 CalibrationBundleV2 的二维标定变换，将单个像素坐标转换为物理坐标。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "coordinate-transform",
    Keywords = new[] { "coordinate", "pixel", "physical", "calibration", "transform2d", "坐标转换", "Coordinate Transform" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维平面单点像素到物理坐标双精度变换与安全视口叠加",
    CoreApi = "CoordinateTransformCore (TryExecute / TryValidateBundleAndCreateMatrix / TryApplyForward / BuildOverlayPlan), CalibrationBundleV2Json.TryDeserialize, OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "以 CultureInfo.InvariantCulture + NumberStyles.Float（无 AllowThousands）严格失败关闭解析 PixelX / PixelY 端口或回退参数（并兼容单点 Point / 批量点集 Points 输入，拒绝异常静默回退）；校验 Accepted 的 PlanarTransform2D / RigidTransform2D 标定包，对 ScaleOffset、Similarity、Affine (2x3) 及 Homography (3x3) 执行尺度不变奇异矩阵门禁与齐次透视分母 |w| <= max(1e-12, 1e-12*(|h20*x|+|h21*y|+|h22|)) 无穷远点拦截；可选图像经 EnsureBgr8VisualizationCanvas 归一化为 CV_8UC3 画布并在 [-16384, 16384] 定点安全视口内叠加标注。",
    TimeComplexity = "O(1)（单点双精度矩阵投影）或 O(N)（批量点集）；传入可选图像叠加绘制时附加 O(W*H) 画布转换开销",
    TypicalLatency = "< 0.1 ms（纯坐标解算）；约 1~3 ms（含 1080p CV_8UC3 画布转换与叠加）",
    SpaceComplexity = "O(1)（无输入图像单点模式）或 O(W*H)（有输入图像生成 CV_8UC3 可视化画布时）",
    SuitableUseCases = new[]
    {
        "配合 N 点标定或平移旋转标定结果，将定位算子输出的单个目标中心像素 (PixelX, PixelY) 转换为机械手/运动平台物理坐标。",
        "在 CV_8U / CV_16U / CV_32F（1/3/4 通道）调试画面上直观叠加像素坐标、转换后物理坐标及所用变换模型名称。"
    },
    UnsuitableUseCases = new[]
    {
        "需要结合镜头径向/切向畸变去畸变的三维相机光线投影场景（请改用 PixelToWorldTransform）。",
        "需要结合 ROI SpatialContextV1 坐标系链双向正逆映射的复杂多帧链路（请改用 PixelToWorldTransform）。"
    },
    KnownLimitations = new[]
    {
        "仅接受 Quality.Accepted 为 true、类型为 PlanarTransform2D 或 RigidTransform2D 且矩阵非奇异的 CalibrationBundleV2。",
        "不执行镜头畸变校正；Homography 下输入点落在射影消隐线（齐次分母 w ≈ 0）附近时将严格按射影奇异失败关闭。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(CoordinateTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(CoordinateTransformCore))]
[OperatorGenerationDependency(typeof(CoordinateTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationPlanarTransformRuntime))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选输入图像（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道图像）；提供时将在 CV_8UC3 可视化画布上安全绘制目标像素圆环及转换后的物理坐标叠加文本。")]
[InputPort("PixelX", "像素X", PortDataType.Float, IsRequired = false, Description = "待转换目标点的图像像素 X 坐标（px），连接时优先覆盖同名参数 PixelX（非法或非有限值严格失败关闭）。")]
[InputPort("PixelY", "像素Y", PortDataType.Float, IsRequired = false, Description = "待转换目标点的图像像素 Y 坐标（px），连接时优先覆盖同名参数 PixelY（非法或非有限值严格失败关闭）。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "符合 CalibrationBundleV2 契约且已通过质量门禁的二维平面或刚体变换标定 JSON 字符串。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加了像素点标记、物理坐标数值与变换模型信息的 CV_8UC3 可视化图像（仅在提供输入图像时输出）。")]
[OutputPort("PhysicalX", "物理X", PortDataType.Float, Description = "转换后的目标点物理坐标系 X 坐标，单位与标定包 Unit 字段一致（通常为 mm）。")]
[OutputPort("PhysicalY", "物理Y", PortDataType.Float, Description = "转换后的目标点物理坐标系 Y 坐标，单位与标定包 Unit 字段一致（通常为 mm）。")]
[OperatorParam("PixelX", "Pixel X", "double", DefaultValue = CoordinateTransformCore.DefaultPixelX, Description = "未连接 PixelX 输入端口时使用的默认图像像素 X 坐标（单位：px，须为有限 InvariantCulture 浮点数）。")]
[OperatorParam("PixelY", "Pixel Y", "double", DefaultValue = CoordinateTransformCore.DefaultPixelY, Description = "未连接 PixelY 输入端口时使用的默认图像像素 Y 坐标（单位：px，须为有限 InvariantCulture 浮点数）。")]
[OperatorParam("CalibrationData", "Calibration Data", "string", DefaultValue = "", IsRequired = false, Description = "未连接 CalibrationData 输入端口时使用的内联 CalibrationBundleV2 JSON 字符串（支持 ScaleOffset / Rigid / Similarity / Affine / Homography）。")]
[OperatorParameterRule(
    "PixelX",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "PixelX" },
    ReasonCode = CoordinateTransformCore.PixelXFallbackRuleReasonCode)]
[OperatorParameterRule(
    "PixelY",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "PixelY" },
    ReasonCode = CoordinateTransformCore.PixelYFallbackRuleReasonCode)]
[OperatorParameterRule(
    "CalibrationData",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "CalibrationData" },
    ReasonCode = CoordinateTransformCore.CalibrationDataFallbackRuleReasonCode)]
public class CoordinateTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CoordinateTransform;

    public CoordinateTransformOperator(ILogger<CoordinateTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CoordinateTransformCore.TryGetOptionalInputEntry(
                inputs,
                "Image",
                out var hasImageInput,
                out _,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        Mat? src = null;
        if (hasImageInput)
        {
            if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
            }

            src = imageWrapper.GetMat();
            if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
            }

            var depth = src.Depth();
            if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth {depth}. Expected CV_8U, CV_16U, or CV_32F."));
            }

            var channels = src.Channels();
            if (channels is not (1 or 3 or 4))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count {channels}. Expected 1, 3, or 4 channels."));
            }

            if (depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity."));
            }
        }

        if (!CoordinateTransformCore.TryExecute(@operator, inputs, out var transformResult, out var transformError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(transformError));
        }

        var outputData = new Dictionary<string, object>
        {
            ["PixelX"] = transformResult.PixelX,
            ["PixelY"] = transformResult.PixelY,
            ["PhysicalX"] = transformResult.PhysicalX,
            ["PhysicalY"] = transformResult.PhysicalY,
            ["TransformModel"] = transformResult.TransformModel.ToString(),
            ["CalibrationKind"] = transformResult.CalibrationKind.ToString(),
            ["SourceFrame"] = transformResult.SourceFrame,
            ["TargetFrame"] = transformResult.TargetFrame,
            ["Unit"] = transformResult.Unit
        };

        if (transformResult.IsBatch)
        {
            var physicalPositions = new List<Position>(transformResult.PhysicalPoints.Count);
            for (var i = 0; i < transformResult.PhysicalPoints.Count; i++)
            {
                physicalPositions.Add(transformResult.PhysicalPoints[i].ToPosition());
            }

            outputData["PhysicalPoints"] = physicalPositions;
            outputData["PointCount"] = physicalPositions.Count;
        }

        if (src != null)
        {
            var overlayPlan = CoordinateTransformCore.BuildOverlayPlan(in transformResult);
            Mat? resultImage = null;
            try
            {
                resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
                DrawOverlayPlan(resultImage, overlayPlan);
                var imageOutput = CreateImageOutput(resultImage, outputData);
                resultImage = null;
                return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
            }
            finally
            {
                resultImage?.Dispose();
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(outputData));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        CoordinateTransformCore.ValidateParameters(@operator);

    private static void DrawOverlayPlan(Mat canvas, CoordinateTransformOverlayPlan plan)
    {
        foreach (var circle in plan.Circles)
        {
            var color = circle.IsInnerMarker
                ? new Scalar(0, 0, 255)
                : new Scalar(0, 255, 0);
            Cv2.Circle(
                canvas,
                new Point(circle.CenterX, circle.CenterY),
                circle.Radius,
                color,
                circle.Thickness);
        }

        foreach (var line in plan.TextLines)
        {
            Cv2.PutText(
                canvas,
                line.Text,
                new Point(line.OriginX, line.OriginY),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(255, 255, 255),
                2);
        }
    }
}
