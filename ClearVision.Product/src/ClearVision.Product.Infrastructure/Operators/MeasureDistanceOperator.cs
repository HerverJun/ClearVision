using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "测量",
    Description = "统一基础二维几何测量入口，支持点点距离、点线距离、线线距离/夹角和三点角度；默认保持旧版点点测量行为。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "measure",
    Keywords = new[] { "测量", "距离", "点线", "线线", "夹角", "三点角度", "Measure", "Distance", "Angle" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "统一二维基础几何距离与角度测量门面算子",
    CoreApi = "MeasureDistanceCore（TryMeasure / TryResolveParameters / TryCompute*Geometry / TryClipSegmentLiangBarsky / BuildOverlayPlan）, ImageInputRuntimeContractEvaluator.TryValidate, OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "按 MeasureType 参数严格物理隔离并分派六类二维几何测量（PointToPoint、Horizontal、Vertical、PointToLine、LineToLine、ThreePointAngle），采用 CultureInfo.InvariantCulture + NumberStyles.Float（拒绝千分位、布尔值与非有限值）解析多格式点/线输入且显式连入端口优先、非法端口严格失败关闭；通过最近端点/质心/顶点局部平移参考系消除 1e8+ 大坐标灾难性抵消，以尺度感知 IEEE-754 阈值 max(1e-11, 64 * 2^-52 * scale) 拦截退化几何与判定共线相交并传播平移不变一阶不确定度；提供可选图像时经 28 变体权威图像契约门禁校验后安全转换至 CV_8UC3 画布，并以 [-16384, 16384] Liang-Barsky 裁剪杜绝 OpenCV XY_SHIFT=16 定点溢出。",
    TimeComplexity = "O(1)（双精度解析几何、误差传播与 Liang-Barsky 裁剪），连接可选输入图像时画布转换与叠加绘制为 O(W*H)",
    TypicalLatency = "无图纯几何计算 < 0.05 ms；含 2MP 图像可视化转换与标注约 1~3 ms",
    SpaceComplexity = "无图模式 O(1)，含图可视化输出模式 O(W*H)",
    SuitableUseCases = new[]
    {
        "通过单一统一入口完成点点欧氏/轴向间距、点线垂距、线线距离或三点夹角计算的通用几何测量流程。",
        "兼容使用 X1/Y1/X2/Y2 固定像素坐标参数并在 CV_8U / CV_16U / CV_32F（1/3/4 通道）底图上绘制距离标注的测距流程。"
    },
    UnsuitableUseCases = new[]
    {
        "涉及圆基元（点-圆、线-圆、圆-圆边界净间隙与交点）的多态几何测量（应使用几何测量 GeoMeasurement 算子）。",
        "直接从原始图像中搜索灰度边缘进行测宽的场景（应先通过卡尺工具、直线测量或圆测量提取几何特征）。"
    },
    KnownLimitations = new[]
    {
        "所有距离与位移分量均固定输出为图像像素单位（Pixel），物理毫米尺寸转换需在下游标定换算环节完成。",
        "当点对点测量距离退化为零、输入线段长度为零或三点测角存在零长度边臂时，算子会严格返回 [DegenerateGeometry] 失败关闭以防无效零值误导下游判定。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(MeasureDistanceImageContractProvider))]
[OperatorGenerationDependency(typeof(MeasureDistanceCore))]
[OperatorGenerationDependency(typeof(MeasureDistanceImageContractProvider))]
[OperatorGenerationDependency(typeof(MeasurementGeometryHelper))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorParameterRule(
    "MeasureType",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    ReasonCode = MeasureDistanceCore.MeasureTypeRuleReasonCode)]
[OperatorParameterRule(
    "X1",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    HiddenWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    IgnoredWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    SatisfiedByInputPorts = new[] { "PointA" },
    ReasonCode = MeasureDistanceCore.CoordinatesRuleReasonCode)]
[OperatorParameterRule(
    "Y1",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    HiddenWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    IgnoredWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    SatisfiedByInputPorts = new[] { "PointA" },
    ReasonCode = MeasureDistanceCore.CoordinatesRuleReasonCode)]
[OperatorParameterRule(
    "X2",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    HiddenWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    IgnoredWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    SatisfiedByInputPorts = new[] { "PointB" },
    ReasonCode = MeasureDistanceCore.CoordinatesRuleReasonCode)]
[OperatorParameterRule(
    "Y2",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    HiddenWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    IgnoredWhenAny = new[] { "MeasureType==PointToLine", "MeasureType==LineToLine", "MeasureType==ThreePointAngle" },
    SatisfiedByInputPorts = new[] { "PointB" },
    ReasonCode = MeasureDistanceCore.CoordinatesRuleReasonCode)]
[OperatorParameterRule(
    "DistanceModel",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    DisabledWhenAny = new[] { "MeasureType==PointToPoint", "MeasureType==Horizontal", "MeasureType==Vertical", "MeasureType==ThreePointAngle" },
    HiddenWhenAny = new[] { "MeasureType==PointToPoint", "MeasureType==Horizontal", "MeasureType==Vertical", "MeasureType==ThreePointAngle" },
    IgnoredWhenAny = new[] { "MeasureType==PointToPoint", "MeasureType==Horizontal", "MeasureType==Vertical", "MeasureType==ThreePointAngle" },
    ReasonCode = MeasureDistanceCore.DistanceModelRuleReasonCode)]
[OperatorParameterRule(
    "ParallelThreshold",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    DisabledWhenAll = new[] { "MeasureType!=LineToLine" },
    HiddenWhenAll = new[] { "MeasureType!=LineToLine" },
    IgnoredWhenAll = new[] { "MeasureType!=LineToLine" },
    ReasonCode = MeasureDistanceCore.ParallelThresholdRuleReasonCode)]
[OperatorParameterRule(
    "AngleUnit",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    DisabledWhenAll = new[] { "MeasureType!=ThreePointAngle" },
    HiddenWhenAll = new[] { "MeasureType!=ThreePointAngle" },
    IgnoredWhenAll = new[] { "MeasureType!=ThreePointAngle" },
    ReasonCode = MeasureDistanceCore.AngleUnitRuleReasonCode)]
[OperatorOutputRule("Distance", AvailableWhenAny = new[] { "MeasureType==PointToPoint", "MeasureType==Horizontal", "MeasureType==Vertical", "MeasureType==PointToLine", "MeasureType==LineToLine" }, ReasonCode = "MEASUREMENT_DISTANCE_OUTPUT")]
[OperatorOutputRule("DeltaX", AvailableWhenAny = new[] { "MeasureType==PointToPoint", "MeasureType==Horizontal", "MeasureType==Vertical", "MeasureType==PointToLine" }, ReasonCode = "MEASUREMENT_DELTA_OUTPUT")]
[OperatorOutputRule("DeltaY", AvailableWhenAny = new[] { "MeasureType==PointToPoint", "MeasureType==Horizontal", "MeasureType==Vertical", "MeasureType==PointToLine" }, ReasonCode = "MEASUREMENT_DELTA_OUTPUT")]
[OperatorOutputRule("Angle", AvailableWhenAny = new[] { "MeasureType==LineToLine", "MeasureType==ThreePointAngle" }, ReasonCode = "MEASUREMENT_ANGLE_OUTPUT")]
[OperatorOutputRule("FootPoint", AvailableWhenAll = new[] { "MeasureType==PointToLine" }, ReasonCode = "MEASUREMENT_FOOT_POINT_OUTPUT")]
[OperatorOutputRule("Intersection", AvailableWhenAll = new[] { "MeasureType==LineToLine" }, ReasonCode = "MEASUREMENT_INTERSECTION_OUTPUT")]
[OperatorOutputRule("HasIntersection", AvailableWhenAll = new[] { "MeasureType==LineToLine" }, ReasonCode = "MEASUREMENT_INTERSECTION_OUTPUT")]
[OperatorOutputRule("IsParallel", AvailableWhenAll = new[] { "MeasureType==LineToLine" }, ReasonCode = "MEASUREMENT_PARALLEL_OUTPUT")]
[OperatorOutputRule("UncertaintyDeg", AvailableWhenAll = new[] { "MeasureType==ThreePointAngle" }, ReasonCode = "MEASUREMENT_ANGLE_UNCERTAINTY_OUTPUT")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选可视化底图（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道图像）；点距离模式下若未连接 PointA/PointB 端口，则须提供图像以配合 X1/Y1/X2/Y2 参数执行测量。")]
[InputPort("PointA", "点A/待测点", PortDataType.Point, IsRequired = false, Description = "点距离模式的起点、点到线模式的待测点，或三点角度模式的第一臂端点（像素坐标 px）。")]
[InputPort("PointB", "点B/角度顶点", PortDataType.Point, IsRequired = false, Description = "点距离模式的终点，或三点角度模式的夹角顶点（像素坐标 px）。")]
[InputPort("PointC", "点C", PortDataType.Point, IsRequired = false, Description = "三点角度（ThreePointAngle）模式的第二臂端点（像素坐标 px）。")]
[InputPort("Line1", "线1", PortDataType.LineData, IsRequired = false, Description = "点到线（PointToLine）模式的目标直线，或线到线（LineToLine）模式的第一条直线（LineData，单位 px）。")]
[InputPort("Line2", "线2", PortDataType.LineData, IsRequired = false, Description = "线到线（LineToLine）模式的第二条直线（LineData，单位 px）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了测量连线、垂足连线或夹角边线标注的 CV_8UC3 可视化图像（仅在输入有效图像时输出）。")]
[OutputPort("Distance", "测量距离", PortDataType.Float, Description = "点点距离、水平/垂直距离、点线距离或线线距离模式计算出的像素距离（px）。")]
[OutputPort("DeltaX", "水平分量", PortDataType.Float, Description = "目标点（或点到线投影垂足）相对于起点的水平 X 轴有符号像素位移分量（px）。")]
[OutputPort("DeltaY", "垂直分量", PortDataType.Float, Description = "目标点（或点到线投影垂足）相对于起点的垂直 Y 轴有符号像素位移分量（px）。")]
[OutputPort("Angle", "夹角", PortDataType.Float, Description = "线到线模式下的无向直线方向夹角（deg，0°~90°）或三点角度模式下的顶点内角（度或弧度）。")]
[OutputPort("Value", "主测量值", PortDataType.Float, Description = "当前测量模式的主标量结果（距离模式下等于 Distance，三点角度模式下等于 Angle）。")]
[OutputPort("Unit", "单位", PortDataType.String, Description = "主测量值 Value 的计量单位字符串（Pixel、Degree 或 Radian）。")]
[OutputPort("MeasurementType", "实际测量类型", PortDataType.String, Description = "本次实际执行的测量子模式标识（PointToPoint、Horizontal、Vertical、PointToLine、LineToLine 或 ThreePointAngle）。")]
[OutputPort("StatusCode", "状态码", PortDataType.String, Description = "测量执行状态码（正常完成时输出 OK）。")]
[OutputPort("StatusMessage", "状态信息", PortDataType.String, Description = "测量执行状态的可读描述文本。")]
[OutputPort("FootPoint", "垂足", PortDataType.Point, Description = "点到线（PointToLine）模式下待测点在目标线段或无限直线上的投影垂足像素坐标（Position，px）。")]
[OutputPort("Intersection", "交点", PortDataType.Point, Description = "线到线（LineToLine）模式下的两线交点像素坐标（Position，px）；无有效交点时为 (NaN, NaN)。")]
[OutputPort("HasIntersection", "是否相交", PortDataType.Boolean, Description = "线到线（LineToLine）模式下在所选距离模型中是否存在有效交点。")]
[OutputPort("IsParallel", "是否平行", PortDataType.Boolean, Description = "线到线（LineToLine）模式下两直线方向夹角是否小于或等于 ParallelThreshold。")]
[OutputPort("Confidence", "测量置信度", PortDataType.Float, Description = "基于几何传播不确定度映射的测量置信度评分（范围 0~1）。")]
[OutputPort("UncertaintyPx", "输入几何像素不确定度", PortDataType.Float, Description = "距离模式下的像素距离合成标准差，或三点角度模式下的输入三点平均定位标准差（px）。")]
[OutputPort("UncertaintyDeg", "角度不确定度（度）", PortDataType.Float, Description = "三点角度（ThreePointAngle）模式下传播得到的夹角标准差不确定度（deg）。")]
[OperatorParam("X1", "起点X", "int", DefaultValue = MeasureDistanceCore.DefaultX1, Description = "点距离模式下未连接 PointA/PointB 端口时的起点 X 像素坐标（px）。")]
[OperatorParam("Y1", "起点Y", "int", DefaultValue = MeasureDistanceCore.DefaultY1, Description = "点距离模式下未连接 PointA/PointB 端口时的起点 Y 像素坐标（px）。")]
[OperatorParam("X2", "终点X", "int", DefaultValue = MeasureDistanceCore.DefaultX2, Description = "点距离模式下未连接 PointA/PointB 端口时的终点 X 像素坐标（px）。")]
[OperatorParam("Y2", "终点Y", "int", DefaultValue = MeasureDistanceCore.DefaultY2, Description = "点距离模式下未连接 PointA/PointB 端口时的终点 Y 像素坐标（px）。")]
[OperatorParam("MeasureType", "测量类型", "enum", Description = "默认 PointToPoint 保持旧流程。", DefaultValue = MeasureDistanceCore.DefaultMeasureType, Options = new[] { "PointToPoint|点到点", "Horizontal|水平距离", "Vertical|垂直距离", "PointToLine|点到线", "LineToLine|线到线", "ThreePointAngle|三点角度" })]
[OperatorParam("DistanceModel", "线距离模型", "enum", DefaultValue = MeasureDistanceCore.DefaultDistanceModel, Options = new[] { "Segment|线段", "InfiniteLine|无限直线" }, Description = "点到线与线到线模式下的直线边界模型：Segment 按有限线段端点区间计算，InfiniteLine 按无限延伸直线计算。")]
[OperatorParam("ParallelThreshold", "平行阈值(度)", "double", DefaultValue = MeasureDistanceCore.DefaultParallelThresholdDeg, Min = MeasureDistanceCore.MinParallelThresholdDeg, Max = MeasureDistanceCore.MaxParallelThresholdDeg, Description = "线到线（LineToLine）模式下判定两条直线平行的最大方向夹角容差阈值（°，范围 0°~45°）。")]
[OperatorParam("AngleUnit", "角度单位", "enum", DefaultValue = MeasureDistanceCore.DefaultAngleUnit, Options = new[] { "Degree|度", "Radian|弧度" }, Description = "三点角度（ThreePointAngle）模式下输出角度的计量单位（角度制 ° 或弧度制 rad）。")]
public class MeasureDistanceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.Measurement;

    public MeasureDistanceOperator(ILogger<MeasureDistanceOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!MeasureDistanceCore.TryResolveParameters(@operator, out var parameters, out var parameterError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(parameterError));
        }

        if (!MeasureDistanceCore.TryGetOptionalInputEntry(
                inputs,
                "Image",
                out _,
                out var hasImageInput,
                out var rawImagePayload,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        Mat? sourceImage = null;
        if (hasImageInput && inputs != null)
        {
            if (!inputs.ContainsKey("Image"))
            {
                var matchedKey = inputs.Keys.First(k => k.Equals("Image", StringComparison.OrdinalIgnoreCase));
                inputs.Remove(matchedKey);
                inputs["Image"] = rawImagePayload!;
            }
            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    inputs,
                    out var contractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
            }

            if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("输入图像无效"));
            }

            sourceImage = imageWrapper.GetMat();
            if (sourceImage.Empty() || sourceImage.Rows <= 0 || sourceImage.Cols <= 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("输入图像无效"));
            }
        }

        if (!MeasureDistanceCore.TryMeasureResolved(
                in parameters,
                @operator,
                inputs,
                hasValidImage: sourceImage != null,
                out var measurement,
                out var measureError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(measureError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var output = MeasureDistanceCore.BuildOutputDictionary(in measurement);
        if (sourceImage == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }

        Mat? resultImage = null;
        try
        {
            var overlayPlan = MeasureDistanceCore.BuildOverlayPlan(in measurement, sourceImage.Cols, sourceImage.Rows);
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(sourceImage);
            DrawOverlayPlan(resultImage, overlayPlan);

            var imageOutput = CreateImageOutput(resultImage, output);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            resultImage?.Dispose();
            Logger.LogError(ex, "MeasureDistance visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"MeasureDistance execution failed: {ex.Message}"));
        }
        catch
        {
            resultImage?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        MeasureDistanceCore.ValidateParameters(@operator);

    private static void DrawOverlayPlan(Mat canvas, MeasureDistanceOverlayPlan plan)
    {
        foreach (var seg in plan.Segments)
        {
            Cv2.Line(
                canvas,
                new Point(seg.StartX, seg.StartY),
                new Point(seg.EndX, seg.EndY),
                ResolveColor(seg.Role),
                seg.Thickness,
                LineTypes.AntiAlias);
        }

        if (plan.ArcPolyline.Count >= 2)
        {
            var arcPts = new Point[plan.ArcPolyline.Count];
            for (var i = 0; i < plan.ArcPolyline.Count; i++)
            {
                arcPts[i] = new Point(plan.ArcPolyline[i].X, plan.ArcPolyline[i].Y);
            }

            Cv2.Polylines(
                canvas,
                new[] { arcPts },
                isClosed: false,
                ResolveColor(MeasureDistanceOverlayRole.AngleArc),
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
            new Scalar(0, 0, 255),
            2,
            LineTypes.AntiAlias);
    }

    private static Scalar ResolveColor(MeasureDistanceOverlayRole role) =>
        role switch
        {
            MeasureDistanceOverlayRole.MeasurementBridge => new Scalar(0, 255, 0),
            MeasureDistanceOverlayRole.ReferenceLine1 => new Scalar(0, 255, 255),
            MeasureDistanceOverlayRole.ReferenceLine2 => new Scalar(255, 128, 0),
            MeasureDistanceOverlayRole.ExtensionGuide => new Scalar(180, 220, 180),
            MeasureDistanceOverlayRole.PrimaryEndpointMarker => new Scalar(255, 0, 0),
            MeasureDistanceOverlayRole.SecondaryEndpointMarker => new Scalar(255, 0, 0),
            MeasureDistanceOverlayRole.TertiaryEndpointMarker => new Scalar(255, 0, 0),
            MeasureDistanceOverlayRole.IntersectionOrVertexMarker => new Scalar(0, 255, 0),
            MeasureDistanceOverlayRole.AngleArc => new Scalar(0, 220, 120),
            _ => new Scalar(255, 255, 255)
        };
}
