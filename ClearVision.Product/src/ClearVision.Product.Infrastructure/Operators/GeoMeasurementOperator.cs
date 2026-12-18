using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "几何测量",
    Description = "对点、线、圆等几何元素进行通用双精度几何测量。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "geometry",
    Keywords = new[] { "geometry", "point-line", "line-circle", "circle-circle", "segment", "intersection" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维多态几何图元双精度局部锚点解析、距离交点求解与一阶不确定度传播",
    CoreApi = "GeoMeasurementCore（TryExecute / TryEvaluate / TryParsePrimitive / ComputeAdaptiveTolerance / TryClipSegmentLiangBarsky）",
    ImplementationStrategy = "直接读取 Parameter.Value 并以 CultureInfo.InvariantCulture 严格解析参数与多格式点、直线、圆输入（拒绝 bool、千分位、垃圾后缀、null 静默归零、非有限坐标、零长退化直线与非正半径圆，全程保持 IEEE-754 double 不窄化 float）；通过局部锚点平移消除 1e8+ 大世界坐标下的叉积与判别式灾难性抵消，结合尺度自适应 IEEE-754 容差 max(1e-11, 64 * 2^-52 * globalScale) 与因式分解 / Kahan 面积配方精确求解 Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle 在 Segment（含圆内包涵线段到圆周净间隙）与 InfiniteLine 模型下的最短距离、中心距、最近点对、交点、线线无向夹角及平移不变一阶不确定度传播。",
    TimeComplexity = "O(1)（常数级双精度闭式解析几何与局部雅可比/差分误差传播）",
    TypicalLatency = "< 0.05 ms（纯托管标量几何计算）",
    SpaceComplexity = "O(1)（常数级标量内存）",
    SuitableUseCases = new[]
    {
        "上游拟合出的特征点、边缘直线、圆孔之间的孔边净距、双孔边界间隙、线圆交点、最近点对或点线垂足组合测量。",
        "大视场拼接、世界大坐标偏移或微米/毫米物理尺度下，需要在有限线段（Segment）与无限延长基准线（InfiniteLine）两种制图语义间精确切换的二维几何关系解算。"
    },
    UnsuitableUseCases = new[]
    {
        "椭圆、样条曲线或任意自由多边形轮廓之间的最短距离求解（当前仅支持点、直线、正圆三类基元）。",
        "未经二维标定直接要求消除相机透视倾斜的三维空间距离解算。"
    },
    KnownLimitations = new[]
    {
        "当输入为通用字典且类型设为 Auto 时，按显式圆键(CenterX/CenterY/Radius) -> 直线键(StartX..EndY 或 X1..Y2) -> 点键(X/Y) 识别；若圆字典使用 X/Y/R 简写键名，须显式将元素类型设为 Circle 以免被优先识别为 Point。",
        "两圆同心/分离、线段完全位于圆内或线圆相离无实交点时，Intersection1 与 Intersection2 坐标分量输出为 NaN；零长度直线或非正半径圆将严格失败关闭。"
    }
)]
[OperatorGenerationDependency(typeof(GeoMeasurementCore))]
[InputPort("Element1", "几何元素 1", PortDataType.Any, IsRequired = true, Description = "第一个输入几何基元（支持 Position、Point/Point2f/Point2d、LineData、LineSegmentPoint、CircleData、CircleSegment、JsonElement 或含对应双精度坐标键的字典，单位 px）。")]
[InputPort("Element2", "几何元素 2", PortDataType.Any, IsRequired = true, Description = "第二个输入几何基元（支持 Position、Point/Point2f/Point2d、LineData、LineSegmentPoint、CircleData、CircleSegment、JsonElement 或含对应双精度坐标键的字典，单位 px）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "两几何元素间的最短像素距离或圆周边界净间隙（px）：点-点为中心距，含圆组合为到圆周边界净间隙（相切/相交时为 0，圆内包含线段为到圆周最短净距）。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "线-线组合下的无向直线方向夹角（deg，范围 0°~90°）；其余几何元素组合固定输出 0。")]
[OutputPort("Intersection1", "交点 1", PortDataType.Point, Description = "第一交点或点到直线的投影垂足像素坐标（Position，px）；无交点时坐标为 (NaN, NaN)。")]
[OutputPort("Intersection2", "交点 2", PortDataType.Point, Description = "线-圆或圆-圆相交时的第二交点像素坐标（Position，px）；单交点或无交点时坐标为 (NaN, NaN)。")]
[OutputPort("MeasureType", "测量类型", PortDataType.String, Description = "实际解析执行的规范化几何元素组合标识（Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle）。")]
[OperatorParam("Element1Type", "Element1 Type", "enum", DefaultValue = GeoMeasurementCore.DefaultElementType, Options = new[] { "Auto|自动识别", "Point|点", "Line|直线", "Circle|圆" }, Description = "几何元素 1 的解析类型；设为 Auto 时按数据结构与坐标键自动推断。")]
[OperatorParam("Element2Type", "Element2 Type", "enum", DefaultValue = GeoMeasurementCore.DefaultElementType, Options = new[] { "Auto|自动识别", "Point|点", "Line|直线", "Circle|圆" }, Description = "几何元素 2 的解析类型；设为 Auto 时按数据结构与坐标键自动推断。")]
[OperatorParam("DistanceModel", "Distance Model", "enum", DefaultValue = GeoMeasurementCore.DefaultDistanceModel, Options = new[] { "Segment|有限线段模型", "InfiniteLine|无限直线模型" }, Description = "涉及直线基元时的几何模型：Segment 限制在线段首尾端点之间求距离与交点，InfiniteLine 按无限延伸直线计算。")]
[OperatorParameterRule("Element1Type", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = GeoMeasurementCore.Element1TypeRuleReasonCode)]
[OperatorParameterRule("Element2Type", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = GeoMeasurementCore.Element2TypeRuleReasonCode)]
[OperatorParameterRule("DistanceModel", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = GeoMeasurementCore.DistanceModelRuleReasonCode)]
public class GeoMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.GeoMeasurement;

    public GeoMeasurementOperator(ILogger<GeoMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!GeoMeasurementCore.TryExecute(@operator, inputs, out var measurement, out var error))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(error));
            }

            var output = new Dictionary<string, object>
            {
                { "Distance", measurement.Distance },
                { "Angle", measurement.Angle },
                { "Intersection1", measurement.Intersection1 },
                { "Intersection2", measurement.Intersection2 },
                { "MeasureType", measurement.MeasureType },
                { "DistanceModel", measurement.CanonicalDistanceModel },
                { "DistanceUnit", measurement.DistanceUnit },
                { "DistanceMeaning", measurement.DistanceMeaning },
                { "Relation", measurement.Relation },
                { "IntersectionCount", measurement.IntersectionCount },
                { "ClosestPoint1", measurement.ClosestPoint1 },
                { "ClosestPoint2", measurement.ClosestPoint2 },
                { "CenterDistance", measurement.CenterDistance },
                { "StatusCode", "OK" },
                { "StatusMessage", "Success" },
                { "Confidence", measurement.Confidence },
                { "UncertaintyPx", measurement.UncertaintyPx }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "GeoMeasurement execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"GeoMeasurement execution failed: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            return GeoMeasurementCore.ValidateParameters(@operator);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ValidationResult.Invalid($"GeoMeasurement parameter validation failed: {ex.Message}");
        }
    }
}
