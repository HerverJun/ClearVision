using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "像素到物理坐标（单点）",
    Description = "使用 CalibrationBundleV2 的二维标定变换，将单个像素坐标转换为物理坐标。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "coordinate-transform",
    Keywords = new[] { "coordinate", "pixel", "physical", "calibration", "transform2d", "坐标转换", "Coordinate Transform" }
)]
[AlgorithmInfo(
    Name = "二维平面单点像素到物理坐标变换",
    CoreApi = "CalibrationBundleV2Json.TryDeserialize -> CalibrationPlanarTransformRuntime.TryApplyForward",
    ImplementationStrategy = "解析并通过 Accepted 门禁校验 CalibrationBundleV2（支持 PlanarTransform2D 与 RigidTransform2D），构建 ScaleOffset、Similarity、Affine 或 Homography 平面变换运行时，将单点像素坐标正向映射为物理坐标，并在可选输入图像上叠加可视化标注。",
    TimeComplexity = "O(1)（坐标矩阵乘法）；若传入图像叠加绘制则为 O(W*H) 图像克隆开销",
    TypicalLatency = "< 0.2 ms（纯坐标解算）；约 1~3 ms（含 1080p 图像克隆与文字叠加）",
    SpaceComplexity = "O(1)（无输入图像时）或 O(W*H)（有输入图像克隆时）",
    SuitableUseCases = new[] { "配合 N 点标定或平移旋转标定结果，将定位算子输出的单个目标中心像素 (PixelX, PixelY) 转换为机械手/运动平台物理坐标。", "在调试画面上直观叠加像素坐标、转换后物理坐标及所用变换模型名称。" },
    UnsuitableUseCases = new[] { "需要结合镜头径向/切向畸变去畸变的三维相机光线投影场景（请改用 PixelToWorldTransform）。", "大批量点集的高吞吐坐标转换（建议使用支持点列表的 PixelToWorldTransform）。" },
    KnownLimitations = new[] { "仅接受 Quality.Accepted 为 true 且类型为 PlanarTransform2D 或 RigidTransform2D 的 CalibrationBundleV2。", "不执行镜头畸变校正，若镜头畸变显著需先在上游对图像或特征点去畸变。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选输入图像；提供时将在克隆图像上绘制目标像素位置圆环及转换后的物理坐标叠加文本。")]
[InputPort("PixelX", "像素X", PortDataType.Float, IsRequired = false, Description = "待转换目标点的图像像素 X 坐标（px），连接时优先覆盖同名参数 PixelX。")]
[InputPort("PixelY", "像素Y", PortDataType.Float, IsRequired = false, Description = "待转换目标点的图像像素 Y 坐标（px），连接时优先覆盖同名参数 PixelY。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "符合 CalibrationBundleV2 契约且已通过质量门禁的二维平面或刚体变换标定 JSON 字符串。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加了像素点标记、物理坐标数值与变换模型信息的可视化图像（仅在提供输入图像时输出）。")]
[OutputPort("PhysicalX", "物理X", PortDataType.Float, Description = "转换后的目标点物理坐标系 X 坐标，单位与标定包 Unit 字段一致（通常为 mm）。")]
[OutputPort("PhysicalY", "物理Y", PortDataType.Float, Description = "转换后的目标点物理坐标系 Y 坐标，单位与标定包 Unit 字段一致（通常为 mm）。")]
[OperatorParam("PixelX", "Pixel X", "double", DefaultValue = 0.0, Description = "未连接 PixelX 输入端口时使用的默认图像像素 X 坐标（单位：px，须为有限浮点数）。")]
[OperatorParam("PixelY", "Pixel Y", "double", DefaultValue = 0.0, Description = "未连接 PixelY 输入端口时使用的默认图像像素 Y 坐标（单位：px，须为有限浮点数）。")]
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
        var pixelX = GetParameterOrInput(inputs, @operator, "PixelX", 0.0);
        var pixelY = GetParameterOrInput(inputs, @operator, "PixelY", 0.0);

        if (!TryResolveCalibrationData(@operator, inputs, out var calibrationJson))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("CalibrationBundleV2 data is required. Provide CalibrationData input or inline CalibrationData parameter."));
        }

        if (!CalibrationBundleV2Json.TryDeserialize(calibrationJson!, out var bundle, out var parseError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid CalibrationBundleV2: {parseError}"));
        }

        if (!CalibrationBundleV2Json.TryRequireAccepted(bundle, out var acceptedError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(acceptedError));
        }

        if (!IsSupportedKind(bundle.CalibrationKind))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Unsupported CalibrationKind for CoordinateTransform: {bundle.CalibrationKind}."));
        }

        if (!CalibrationPlanarTransformRuntime.TryCreate(
                bundle,
                new[] { TransformModelV2.ScaleOffset, TransformModelV2.Similarity, TransformModelV2.Affine, TransformModelV2.Homography },
                out var runtime,
                out var runtimeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(runtimeError));
        }

        if (!runtime.TryApplyForward(pixelX, pixelY, out var physicalX, out var physicalY, out var transformError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Coordinate transform failed: {transformError}"));
        }

        var outputData = new Dictionary<string, object>
        {
            ["PixelX"] = pixelX,
            ["PixelY"] = pixelY,
            ["PhysicalX"] = physicalX,
            ["PhysicalY"] = physicalY,
            ["TransformModel"] = runtime.Model.ToString(),
            ["CalibrationKind"] = bundle.CalibrationKind.ToString(),
            ["SourceFrame"] = bundle.SourceFrame,
            ["TargetFrame"] = bundle.TargetFrame,
            ["Unit"] = bundle.Unit
        };

        if (TryGetInputImage(inputs, "Image", out var imageWrapper) && imageWrapper != null)
        {
            var src = imageWrapper.GetMat();
            if (src.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
            }

            var resultImage = src.Clone();
            DrawOverlay(resultImage, pixelX, pixelY, physicalX, physicalY, runtime.Model.ToString(), bundle.Unit);
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, outputData)));
        }

        return Task.FromResult(OperatorExecutionOutput.Success(outputData));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var pixelX = GetDoubleParam(@operator, "PixelX", 0.0);
        var pixelY = GetDoubleParam(@operator, "PixelY", 0.0);

        if (!double.IsFinite(pixelX) || !double.IsFinite(pixelY))
        {
            return ValidationResult.Invalid("PixelX and PixelY must be finite numbers.");
        }

        return ValidationResult.Valid();
    }

    private static bool IsSupportedKind(CalibrationKindV2 kind)
    {
        return kind == CalibrationKindV2.PlanarTransform2D || kind == CalibrationKindV2.RigidTransform2D;
    }

    private static void DrawOverlay(
        Mat image,
        double pixelX,
        double pixelY,
        double physicalX,
        double physicalY,
        string model,
        string unit)
    {
        var center = new Point((int)Math.Round(pixelX), (int)Math.Round(pixelY));
        Cv2.Circle(image, center, 5, new Scalar(0, 0, 255), -1);
        Cv2.Circle(image, center, 11, new Scalar(0, 255, 0), 2);

        Cv2.PutText(
            image,
            $"Pixel: ({pixelX:F2}, {pixelY:F2})",
            new Point(10, 30),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
        Cv2.PutText(
            image,
            $"Physical: ({physicalX:F4}, {physicalY:F4}) {unit}",
            new Point(10, 55),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
        Cv2.PutText(
            image,
            $"Model: {model}",
            new Point(10, 80),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
    }

    private bool TryResolveCalibrationData(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out string? calibrationData)
    {
        calibrationData = null;

        if (inputs != null &&
            inputs.TryGetValue("CalibrationData", out var data) &&
            data is string inlineData &&
            !string.IsNullOrWhiteSpace(inlineData))
        {
            calibrationData = inlineData;
            return true;
        }

        var inlineParameterData = GetStringParam(@operator, "CalibrationData", string.Empty);
        if (!string.IsNullOrWhiteSpace(inlineParameterData))
        {
            calibrationData = inlineParameterData;
            return true;
        }

        return false;
    }

    private double GetParameterOrInput(
        Dictionary<string, object>? inputs,
        Operator @operator,
        string paramName,
        double defaultValue)
    {
        if (inputs != null && inputs.TryGetValue(paramName, out var value) && value != null)
        {
            try
            {
                return Convert.ToDouble(value);
            }
            catch
            {
                // Fall through and read parameter value.
            }
        }

        return GetDoubleParam(@operator, paramName, defaultValue);
    }
}
