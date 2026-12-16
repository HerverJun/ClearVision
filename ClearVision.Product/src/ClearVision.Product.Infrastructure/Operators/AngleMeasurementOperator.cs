using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "角度测量",
    Description = "通过三点或两线计算角度，兼容亚像素级输入与高位深多通道底图可视化。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "angle-measure",
    Keywords = new[] { "Angle", "ThreePoint", "LineAngle", "Degree", "Radian" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维三点/双线矢量夹角测量、不确定度传播与安全视口裁剪叠加",
    CoreApi = "AngleMeasurementCore（TryMeasure / TryResolveGeometry / TryClipSegmentLiangBarsky / BuildOverlayPlan）, OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas, Cv2.Line/Circle/Polylines/PutText",
    ImplementationStrategy = "严格按成对失败关闭原则解析输入几何：显式提供 Line1 或 Line2 时强制进入两线无向夹角模式（拒绝单侧缺失或非法输入静默回退）；未提供直线且显式提供任意点端口时要求 Point1/Point2/Point3 完整成套（禁止与默认坐标参数混用）；仅在未连接几何端口时以 InvariantCulture 解析节点回退坐标。采用归一化方向向量 atan2 求解夹角与双线/三点一阶角度不确定度传播，并通过 Liang-Barsky 将远交点延长虚线与标记安全裁剪至 [-16384, 16384] 视口包络后绘制于 CV_8UC3 画布。",
    TimeComplexity = "O(1)（几何解析、误差传播与 Liang-Barsky 裁剪）+ O(W*H)（CV_8UC3 可视化画布归一化与叠加绘制）",
    TypicalLatency = "纯几何计算 < 0.05 ms，含 2MP 图像转换与叠加约 1~3 ms",
    SpaceComplexity = "O(W*H)（CV_8UC3 输出可视化画布）",
    SuitableUseCases = new[]
    {
        "上游卡尺或直线拟合输出的两条边缘直线夹角测量（如倒角、折弯角、V 型槽角度及视场外远交点微倾边）。",
        "基于三个亚像素特征点或标定点的局部几何夹角计算与不确定度评估。"
    },
    UnsuitableUseCases = new[]
    {
        "未经过边缘或特征提取的原始图像直接测角（本算子不直接从图像搜索边缘）。",
        "存在显著透视畸变且未做相机标定与平面校正的三维空间真实角度测量。"
    },
    KnownLimitations = new[]
    {
        "两线模式计算无向直线方向夹角（0°~90°），三点模式以 Point2 为顶点计算内角（0°~180°），需按几何语义成对提供对应端口。",
        "任一输入线段或测角边臂长度小于 1e-6 px（或含非有限坐标）时严格判定为 DegenerateGeometry 失败关闭；两线平行无交点时 HasIntersection 输出 false，Vertex 安全回退为双线段中点均值。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(AngleMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(AngleMeasurementCore))]
[OperatorGenerationDependency(typeof(AngleMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(MeasurementGeometryHelper))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "用于绘制测量角度几何叠加层的输入图像（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道图像）。")]
[InputPort("Point1", "点 1", PortDataType.Point, IsRequired = false, Description = "三点测角模式的第一臂端点（像素坐标 px），须与 Point2、Point3 成套连接，未连接任何几何端口时回退使用 Point1X/Point1Y 参数。")]
[InputPort("Point2", "点 2", PortDataType.Point, IsRequired = false, Description = "三点测角模式的夹角顶点（像素坐标 px），须与 Point1、Point3 成套连接，未连接任何几何端口时回退使用 Point2X/Point2Y 参数。")]
[InputPort("Point3", "点 3", PortDataType.Point, IsRequired = false, Description = "三点测角模式的第二臂端点（像素坐标 px），须与 Point1、Point2 成套连接，未连接任何几何端口时回退使用 Point3X/Point3Y 参数。")]
[InputPort("Line1", "直线 1", PortDataType.LineData, IsRequired = false, Description = "两线测角模式的第一条输入直线（像素域 LineData），显式提供时须与 Line2 成对连接并优先启用两线测角。")]
[InputPort("Line2", "直线 2", PortDataType.LineData, IsRequired = false, Description = "两线测角模式的第二条输入直线（像素域 LineData），显式提供时须与 Line1 成对连接并优先启用两线测角。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了测角顶点、边线、安全裁剪延长虚线及角度读数的 CV_8UC3 可视化图像。")]
[OutputPort("Angle", "夹角", PortDataType.Float, Description = "测得的夹角主数值，单位由 Unit 参数决定（角度 ° 或弧度 rad）。")]
[OutputPort("AngleDegrees", "角度读数 (°)", PortDataType.Float, Description = "始终以角度制（°）输出的夹角数值。")]
[OutputPort("AngleRadians", "弧度读数 (rad)", PortDataType.Float, Description = "始终以弧度制（rad）输出的夹角数值。")]
[OutputPort("Vertex", "顶点", PortDataType.Point, Description = "夹角顶点的亚像素图像坐标（px）；两线平行无交点时安全取两线段中点的均值位置。")]
[OutputPort("HasIntersection", "是否相交", PortDataType.Boolean, Description = "两线模式下指示是否存在有限延长线交点（平行无交点时为 false）；三点模式下固定为 true。")]
[OperatorParam("Point1X", "点1 X", "int", DefaultValue = AngleMeasurementCore.DefaultPoint1X, Description = "未连接任何几何输入端口时使用的第一臂端点 X 像素坐标（px）。")]
[OperatorParam("Point1Y", "点1 Y", "int", DefaultValue = AngleMeasurementCore.DefaultPoint1Y, Description = "未连接任何几何输入端口时使用的第一臂端点 Y 像素坐标（px）。")]
[OperatorParam("Point2X", "点2 X", "int", DefaultValue = AngleMeasurementCore.DefaultPoint2X, Description = "未连接任何几何输入端口时使用的夹角顶点 X 像素坐标（px）。")]
[OperatorParam("Point2Y", "点2 Y", "int", DefaultValue = AngleMeasurementCore.DefaultPoint2Y, Description = "未连接任何几何输入端口时使用的夹角顶点 Y 像素坐标（px）。")]
[OperatorParam("Point3X", "点3 X", "int", DefaultValue = AngleMeasurementCore.DefaultPoint3X, Description = "未连接任何几何输入端口时使用的第二臂端点 X 像素坐标（px）。")]
[OperatorParam("Point3Y", "点3 Y", "int", DefaultValue = AngleMeasurementCore.DefaultPoint3Y, Description = "未连接任何几何输入端口时使用的第二臂端点 Y 像素坐标（px）。")]
[OperatorParam("Unit", "角度单位", "enum", DefaultValue = AngleMeasurementCore.DefaultUnit, Options = new[] { "Degree|角度 (°)", "Radian|弧度 (rad)" }, Description = "输出角度主值 Angle 的计量单位，支持角度制（°，0~180）或弧度制（rad，0~π）。")]
[OperatorParameterRule("Point1X", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Point1", "Line1", "Line2" }, ReasonCode = "ANGLE_MEAS_FALLBACK_COORDINATES_SATISFIED_BY_GEOMETRY_PORTS")]
[OperatorParameterRule("Point1Y", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Point1", "Line1", "Line2" }, ReasonCode = "ANGLE_MEAS_FALLBACK_COORDINATES_SATISFIED_BY_GEOMETRY_PORTS")]
[OperatorParameterRule("Point2X", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Point2", "Line1", "Line2" }, ReasonCode = "ANGLE_MEAS_FALLBACK_COORDINATES_SATISFIED_BY_GEOMETRY_PORTS")]
[OperatorParameterRule("Point2Y", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Point2", "Line1", "Line2" }, ReasonCode = "ANGLE_MEAS_FALLBACK_COORDINATES_SATISFIED_BY_GEOMETRY_PORTS")]
[OperatorParameterRule("Point3X", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Point3", "Line1", "Line2" }, ReasonCode = "ANGLE_MEAS_FALLBACK_COORDINATES_SATISFIED_BY_GEOMETRY_PORTS")]
[OperatorParameterRule("Point3Y", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Point3", "Line1", "Line2" }, ReasonCode = "ANGLE_MEAS_FALLBACK_COORDINATES_SATISFIED_BY_GEOMETRY_PORTS")]
[OperatorParameterRule("Unit", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "ANGLE_MEAS_UNIT_REQUIRED")]
public class AngleMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.AngleMeasurement;

    public AngleMeasurementOperator(ILogger<AngleMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Unsupported image depth: {depth}. Expected CV_8U, CV_16U, or CV_32F."));
        }

        var channels = src.Channels();
        if (channels is not (1 or 3 or 4))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels."));
        }

        if (depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity."));
        }

        if (!AngleMeasurementCore.TryMeasure(@operator, inputs, out var measurement, out var measurementError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(measurementError));
        }

        var overlayPlan = AngleMeasurementCore.BuildOverlayPlan(measurement, src.Width, src.Height);

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            DrawOverlayPlan(resultImage, overlayPlan);

            var output = CreateImageOutput(resultImage, new Dictionary<string, object>
            {
                { "Angle", measurement.Angle },
                { "AngleDegrees", measurement.AngleDegrees },
                { "AngleRadians", measurement.AngleRadians },
                { "Unit", measurement.CanonicalUnit },
                { "Vertex", measurement.Vertex },
                { "HasIntersection", measurement.HasIntersection },
                { "InputMode", measurement.InputMode },
                { "StatusCode", "OK" },
                { "StatusMessage", "Success" },
                { "Confidence", measurement.Confidence },
                { "UncertaintyPx", measurement.UncertaintyPx },
                { "UncertaintyDeg", measurement.UncertaintyDeg },
                { "UncertaintyRad", measurement.UncertaintyRad }
            });
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        AngleMeasurementCore.ValidateParameters(@operator);

    private static void DrawOverlayPlan(Mat canvas, AngleOverlayPlan plan)
    {
        foreach (var segment in plan.Segments)
        {
            Cv2.Line(
                canvas,
                new Point(segment.StartX, segment.StartY),
                new Point(segment.EndX, segment.EndY),
                ResolveColor(segment.Role),
                segment.Thickness,
                LineTypes.AntiAlias);
        }

        if (plan.ArcPolyline.Count >= 2)
        {
            var pts = new Point[plan.ArcPolyline.Count];
            for (var i = 0; i < plan.ArcPolyline.Count; i++)
            {
                pts[i] = new Point(plan.ArcPolyline[i].X, plan.ArcPolyline[i].Y);
            }

            Cv2.Polylines(
                canvas,
                new[] { pts },
                isClosed: false,
                ResolveColor(AngleOverlayColorRole.AngleArc),
                thickness: 1,
                lineType: LineTypes.AntiAlias);
        }

        foreach (var circle in plan.Circles)
        {
            Cv2.Circle(
                canvas,
                new Point(circle.CenterX, circle.CenterY),
                circle.Radius,
                ResolveColor(circle.Role),
                thickness: -1,
                lineType: LineTypes.AntiAlias);
        }

        Cv2.PutText(
            canvas,
            plan.LabelText,
            new Point(plan.LabelAnchor.X, plan.LabelAnchor.Y),
            HersheyFonts.HersheySimplex,
            0.7,
            new Scalar(255, 255, 255),
            2,
            LineTypes.AntiAlias);
    }

    private static Scalar ResolveColor(AngleOverlayColorRole role) =>
        role switch
        {
            AngleOverlayColorRole.PrimaryArmOrLine1 => new Scalar(0, 255, 255),
            AngleOverlayColorRole.SecondaryLine2 => new Scalar(255, 128, 0),
            AngleOverlayColorRole.ExtensionGuide => new Scalar(180, 220, 180),
            AngleOverlayColorRole.Point1Marker => new Scalar(0, 0, 255),
            AngleOverlayColorRole.VertexMarker => new Scalar(0, 255, 0),
            AngleOverlayColorRole.Point3Marker => new Scalar(255, 0, 0),
            AngleOverlayColorRole.AngleArc => new Scalar(0, 220, 120),
            _ => new Scalar(255, 255, 255)
        };
}
