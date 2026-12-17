using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点线距离",
    Description = "计算二维特征点到有限线段或无限直线的最短欧氏距离、有向符号距离与双精度正交投影垂足。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "distance",
    Keywords = new[] { "point", "line", "distance", "perpendicular", "segment", "signed" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维点到线段/无限直线局部中心化双精度正交投影与解析不确定度传播",
    CoreApi = "PointLineDistanceCore（TryMeasure / TryComputeGeometry / PropagateAnalyticalDistanceUncertainty / TryClipSegmentLiangBarsky / BuildOverlayPlan）",
    ImplementationStrategy = "以 CultureInfo.InvariantCulture + StringComparison.OrdinalIgnoreCase 严格校验参数与多格式点/线输入（全程保留 IEEE-754 double 坐标，拒绝 float 窄化、bool、非有限值、Hashtable 空值伪造与跨族冲突键），拦截长度 <= 1e-6 px 的退化线段；选取距离待测点更近的线段端点作为局部双精度中心原点执行正交投影（消除 1e8+ 大坐标偏移下的叉积灾难性抵消），按 Segment 钳位 [0,1] 或 InfiniteLine 无界求解垂足、无符号/有符号距离及平移不变的一阶解析雅可比不确定度，并提供 [-16384, 16384] Liang-Barsky 安全视口裁剪规划。",
    TimeComplexity = "O(1)（常数级双精度闭式局部正交投影与解析雅可比传播）",
    TypicalLatency = "< 0.05 ms（纯托管标量解析几何运算）",
    SpaceComplexity = "O(1)（常数级标量内存）",
    SuitableUseCases = new[]
    {
        "圆心、焊点、角点或特征质心到零件基准边缘直线的最短垂距、有向偏置符号距离与投影垂足坐标精确求解。",
        "大视场拼接或全局世界/像素大坐标偏移场景下的亚像素级零图像拷贝二维尺寸链计算。"
    },
    UnsuitableUseCases = new[]
    {
        "点到圆弧、椭圆、自由样条曲线或多段折线轮廓的最短距离计算。"
    },
    KnownLimitations = new[]
    {
        "主端口 Distance 保持非负无符号欧氏像素距离（px），需区分有向直线左右半平面侧向偏置时请读取运行时输出 SignedDistance 或 SignedPerpendicularDistance。",
        "输入参考线段长度小于或等于 1e-6 px（或含非有限坐标）时将严格作为 [DegenerateGeometry] 退化几何失败关闭。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(PointLineDistanceCore))]
[InputPort("Point", "Point", PortDataType.Point, IsRequired = true, Description = "待测二维特征点（支持 Position、OpenCvSharp Point/Point2f/Point2d、Vector2、二元元组/数组、JsonElement、含 X/Y 的字典或逗号分隔坐标文本，单位 px）。")]
[InputPort("Line", "Line", PortDataType.LineData, IsRequired = true, Description = "目标参考直线或线段（支持 LineData、LineSegmentPoint、端点对元组/数组、四元坐标数组、JsonElement 或含 StartX/StartY/EndX/EndY、X1/Y1/X2/Y2、Start/End、P1/P2 的双精度字典，单位 px）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "待测点到目标有限线段或无限延长直线的最短无符号欧氏像素距离（px）。")]
[OutputPort("FootPoint", "垂足", PortDataType.Point, Description = "待测点在目标直线上的双精度正交投影垂足像素坐标（Position，px；Segment 模型下超出线段区间时钳位至最近端点）。")]
[OperatorParam("DistanceModel", "Distance Model", "enum", DefaultValue = PointLineDistanceCore.DefaultDistanceModel, Options = new[] { "Segment|有限线段模型", "InfiniteLine|无限直线模型" }, Description = "直线边界模型：Segment 限制在有限线段端点区间内求最近距离与投影点，InfiniteLine 按无限直线求正交垂距。")]
[OperatorParam("Unit", "Unit", "enum", DefaultValue = PointLineDistanceCore.DefaultUnit, Options = new[] { "Pixel|像素 (px)" }, Description = "输出距离的计量单位（当前固定为图像像素域 Pixel）。")]
[OperatorParameterRule("DistanceModel", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "POINT_LINE_DISTANCE_MODEL_REQUIRED")]
[OperatorParameterRule("Unit", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "POINT_LINE_DISTANCE_UNIT_REQUIRED")]
public class PointLineDistanceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointLineDistance;

    public PointLineDistanceOperator(ILogger<PointLineDistanceOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PointLineDistanceCore.TryMeasure(@operator, inputs, out var measurement, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        var output = new Dictionary<string, object>
        {
            { "Distance", measurement.Distance },
            { "FootPoint", measurement.FootPoint },
            { "FootPointX", measurement.FootPointX },
            { "FootPointY", measurement.FootPointY },
            { "SignedDistance", measurement.SignedDistance },
            { "SignedPerpendicularDistance", measurement.SignedPerpendicularDistance },
            { "ProjectionFactor", measurement.ProjectionFactor },
            { "ClampedProjectionFactor", measurement.ClampedProjectionFactor },
            { "IsClamped", measurement.IsClamped },
            { "DeltaX", measurement.DeltaX },
            { "DeltaY", measurement.DeltaY },
            { "DistanceModel", measurement.CanonicalDistanceModel },
            { "Unit", measurement.CanonicalUnit },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", measurement.Confidence },
            { "UncertaintyPx", measurement.UncertaintyPx }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PointLineDistanceCore.ValidateParameters(@operator);
}
