using System.Diagnostics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "轮廓极值",
    Description = "在指定坐标轴、任意方向角或参考点距离度量下精确查找轮廓极值点。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "contour-extrema",
    Keywords = new[] { "Contour", "Extrema", "Min", "Max", "Boundary", "Angle", "Distance" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "双精度定向轮廓极值线性扫描与自适应安全视口可视化",
    CoreApi = "ContourExtremaCore（TryExecute / TryComputeExtrema / BuildCanvasPlan / TryClipSegmentLiangBarsky） + OpenCvSharp 安全视口绘制",
    ImplementationStrategy = "以 CultureInfo.InvariantCulture 与有限值门禁严格解析多格式轮廓（Point/Point2f/Point2d/Position/字典/JSON）与参考点，任何 null 元素、非法 Direction 字符串或 NaN/±Infinity 立即失败关闭；全程在 IEEE-754 double 域执行单趟线性极值扫描（angle 模式使用 double.SinCosPi 并以首点局部中心化消除大坐标灾难性抵消，distance 模式采用防平方溢出欧氏范数），通过全局极值带确定性多级次序打破平局；可视化阶段按双精度包围盒自动计算最大 2048 px 各向同性缩放画布并以 [-16384, 16384] Liang-Barsky 线段裁剪彻底杜绝超大坐标 OOM 与 OpenCV XY_SHIFT=16 定点溢出。",
    TimeComplexity = "O(N)，其中 N 为输入轮廓点数（单趟双精度线性极值扫描与分段裁剪）",
    TypicalLatency = "22 个合成 Golden 基准用例平均 < 0.25 ms",
    SpaceComplexity = "O(N + W_vis * H_vis)，可视化画布上限受控于 2048×2048",
    SuitableUseCases = new[]
    {
        "在已知轮廓点集上提取最左/最右、最上/最下、任意投影角度方向或距参考点最近/最远的边界极值点。",
        "大视场拼接/世界大坐标偏移或存在共线重复极值点、需要双精度确定性平局决胜规则的下游几何尺寸测量。"
    },
    UnsuitableUseCases = new[]
    {
        "直接从原始图像提取轮廓（须先串联轮廓检测算子输出轮廓点集）。",
        "超出离散轮廓采样点精度的连续样条曲线拟合或曲率极值估计。"
    },
    KnownLimitations = new[]
    {
        "未知或非法的 Direction 字符串严格失败关闭（支持 horizontal/x、vertical/y、angle、distance）；仅当 Direction 缺省或为 null 时默认按 horizontal 计算。",
        "distance 模式必须通过 ReferencePoint 输入端口或回退参数提供有限二维参考点；非 distance 模式下自动隔离 ReferencePoint 与 AngleDeg。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(ContourExtremaCore))]
[InputPort("Contour", "输入轮廓", PortDataType.Any, IsRequired = true, Description = "非空有效轮廓点集，支持 Point[]、Point2f[]、Point2d[]、Position[]、对应 IEnumerable<T>、JSON 点数组或含有限数值 X/Y 的字典点列表。")]
[InputPort("Direction", "搜索方向", PortDataType.String, IsRequired = false, Description = "可选动态极值方向覆盖端口，支持 horizontal（别名 x）、vertical（别名 y）、angle（任意方向角）与 distance（到参考点距离）；传入非法字符串严格失败关闭。")]
[InputPort("ReferencePoint", "参考点", PortDataType.Any, IsRequired = false, Description = "distance 模式下的参考点坐标（支持 Point2f、Point、Point2d、Position、{X,Y} 字典、二元数组/元组或 'x,y' 字符串）；非 distance 模式下自动忽略。")]
[OutputPort("ExtremaPoints", "极值点列表", PortDataType.Any, Description = "极值点列表（List<Point2f>），依次包含极小值点与极大值点（单点或两点重合时仅含 1 个点）。")]
[OutputPort("MinPoint", "极小值点", PortDataType.Any, Description = "选定方向投影或距离度量下的极小值轮廓点坐标（Point2f；双精度坐标同步输出于 MinPosition）。")]
[OutputPort("MaxPoint", "极大值点", PortDataType.Any, Description = "选定方向投影或距离度量下的极大值轮廓点坐标（Point2f；双精度坐标同步输出于 MaxPosition）。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "按双精度包围盒自适应缩放并经 [-16384, 16384] Liang-Barsky 裁剪的黑底可视化图（上限 2048×2048），标注轮廓与红/绿 MIN/MAX 极值点。")]
[OutputPort("MinValue", "极小值", PortDataType.Float, Description = "极小值点对应的双精度轴向/方向角投影值或到参考点的最小欧氏距离（单位：px）。")]
[OutputPort("MaxValue", "极大值", PortDataType.Float, Description = "极大值点对应的双精度轴向/方向角投影值或到参考点的最大欧氏距离（单位：px）。")]
[OperatorParam(
    "Direction",
    "搜索方向",
    "enum",
    DefaultValue = ContourExtremaCore.DefaultDirection,
    Options = new[]
    {
        "horizontal|水平方向 (X 轴)",
        "vertical|垂直方向 (Y 轴)",
        "angle|任意方向角",
        "distance|参考点欧氏距离"
    },
    Description = "未连入非空 Direction 端口时使用的极值度量模式：horizontal（或 x）、vertical（或 y）、angle（配合 AngleDeg）或 distance（配合 ReferencePoint）。")]
[OperatorParam(
    "AngleDeg",
    "投影方向角(°)",
    "double",
    DefaultValue = ContourExtremaCore.DefaultAngleDeg,
    Min = ContourExtremaCore.MinAngleDeg,
    Max = ContourExtremaCore.MaxAngleDeg,
    Description = "仅在 Direction 为 angle 时生效：投影单位向量 (cos θ, sin θ) 的角度（单位 °，范围 -360~360，0° 为水平向右 +X，90° 为垂直向下 +Y）。")]
[OperatorParam(
    "ReferencePoint",
    "参考点回退坐标",
    "string",
    DefaultValue = "",
    Description = "仅在 Direction 为 distance 且未连入 ReferencePoint 端口时使用的可选回退坐标（格式如 '100, 200' 或 JSON '{\"X\":100,\"Y\":200}'；留空则要求端口输入）。")]
[OperatorParam(
    "RequireMultiplePoints",
    "要求多点轮廓",
    "bool",
    DefaultValue = ContourExtremaCore.DefaultRequireMultiplePoints,
    Description = "是否要求输入轮廓至少包含 2 个有效点；默认 false（允许有效有限单点轮廓输出重合的唯一极值点）。")]
[OperatorParameterRule(
    "Direction",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "Direction" },
    ReasonCode = ContourExtremaCore.DirectionRuleReasonCode)]
[OperatorParameterRule(
    "AngleDeg",
    DisabledWhenAll = new[] { "Direction!=angle" },
    HiddenWhenAll = new[] { "Direction!=angle" },
    IgnoredWhenAll = new[] { "Direction!=angle" },
    ReasonCode = ContourExtremaCore.AngleDegRuleReasonCode)]
[OperatorParameterRule(
    "ReferencePoint",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Direction!=distance" },
    HiddenWhenAll = new[] { "Direction!=distance" },
    IgnoredWhenAll = new[] { "Direction!=distance" },
    SatisfiedByInputPorts = new[] { "ReferencePoint" },
    ReasonCode = ContourExtremaCore.ReferencePointRuleReasonCode)]
[OperatorParameterRule(
    "RequireMultiplePoints",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    ReasonCode = ContourExtremaCore.RequireMultiplePointsRuleReasonCode)]
public class ContourExtremaOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ContourExtrema;

    public ContourExtremaOperator(ILogger<ContourExtremaOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = Stopwatch.StartNew();
        if (!ContourExtremaCore.TryExecute(@operator, inputs, out var results, out var canvasPlan, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        cancellationToken.ThrowIfCancellationRequested();

        Mat? vis = null;
        try
        {
            vis = new Mat(canvasPlan.Height, canvasPlan.Width, MatType.CV_8UC3, Scalar.Black);

            if (canvasPlan.SingleContourMarker.HasValue)
            {
                var single = canvasPlan.SingleContourMarker.Value;
                Cv2.Circle(vis, new Point(single.CenterX, single.CenterY), single.Radius, Scalar.White, -1);
            }
            else
            {
                foreach (var seg in canvasPlan.ContourSegments)
                {
                    Cv2.Line(
                        vis,
                        new Point(seg.StartX, seg.StartY),
                        new Point(seg.EndX, seg.EndY),
                        Scalar.White,
                        2,
                        LineTypes.Link8);
                }
            }

            if (canvasPlan.ReferenceMarker.HasValue)
            {
                if (canvasPlan.ReferenceToMinSegment.HasValue)
                {
                    var minLine = canvasPlan.ReferenceToMinSegment.Value;
                    Cv2.Line(
                        vis,
                        new Point(minLine.StartX, minLine.StartY),
                        new Point(minLine.EndX, minLine.EndY),
                        new Scalar(0, 0, 255),
                        1,
                        LineTypes.Link8);
                }

                if (canvasPlan.ReferenceToMaxSegment.HasValue)
                {
                    var maxLine = canvasPlan.ReferenceToMaxSegment.Value;
                    Cv2.Line(
                        vis,
                        new Point(maxLine.StartX, maxLine.StartY),
                        new Point(maxLine.EndX, maxLine.EndY),
                        new Scalar(0, 255, 0),
                        1,
                        LineTypes.Link8);
                }

                var refMarker = canvasPlan.ReferenceMarker.Value;
                Cv2.Circle(
                    vis,
                    new Point(refMarker.CenterX, refMarker.CenterY),
                    refMarker.Radius,
                    new Scalar(255, 0, 255),
                    -1);
            }

            Cv2.Circle(
                vis,
                new Point(canvasPlan.MinMarker.CenterX, canvasPlan.MinMarker.CenterY),
                canvasPlan.MinMarker.Radius,
                new Scalar(0, 0, 255),
                -1);
            Cv2.Circle(
                vis,
                new Point(canvasPlan.MaxMarker.CenterX, canvasPlan.MaxMarker.CenterY),
                canvasPlan.MaxMarker.Radius,
                new Scalar(0, 255, 0),
                -1);

            Cv2.PutText(
                vis,
                "MIN",
                new Point(canvasPlan.MinLabelAnchor.X, canvasPlan.MinLabelAnchor.Y),
                HersheyFonts.HersheySimplex,
                0.5,
                new Scalar(0, 0, 255),
                1);
            Cv2.PutText(
                vis,
                "MAX",
                new Point(canvasPlan.MaxLabelAnchor.X, canvasPlan.MaxLabelAnchor.Y),
                HersheyFonts.HersheySimplex,
                0.5,
                new Scalar(0, 255, 0),
                1);

            stopwatch.Stop();

            var payload = new Dictionary<string, object>
            {
                { "ExtremaPoints", results.ExtremaPoints },
                { "MinPoint", results.MinPoint },
                { "MaxPoint", results.MaxPoint },
                { "MinValue", results.MinValue },
                { "MaxValue", results.MaxValue },
                { "SpanValue", results.SpanValue },
                { "MinIndex", results.MinIndex },
                { "MaxIndex", results.MaxIndex },
                { "MinPosition", results.MinPointExact.ToPosition() },
                { "MaxPosition", results.MaxPointExact.ToPosition() },
                { "ExtremaPositions", results.ExtremaPositions },
                { "Direction", results.CanonicalDirection },
                { "AngleDeg", results.AngleDeg },
                { "PointCount", results.PointCount },
                { "CanvasScale", canvasPlan.Scale },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            };

            var output = CreateImageOutput(vis, payload);
            vis = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            vis?.Dispose();
            Logger.LogError(ex, "ContourExtrema execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"ContourExtrema execution failed: {ex.Message}"));
        }
        catch
        {
            vis?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ContourExtremaCore.ValidateParameters(@operator);
}

public class ExtremaResult
{
    public Point2f MinPoint { get; set; }
    public Point2f MaxPoint { get; set; }
    public double MinValue { get; set; }
    public double MaxValue { get; set; }
    public List<Point2f> AllExtrema { get; set; } = new();
}
