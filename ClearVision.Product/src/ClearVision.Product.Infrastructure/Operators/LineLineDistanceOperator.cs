using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "线线距离",
    Description = "计算两条直线或线段之间的距离、无向夹角、交点、最近点对与测量不确定度。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "parallel",
    Keywords = new[] { "line distance", "angle", "parallel", "segment", "closest points" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维双线对称解析距离、无向方向夹角、最近点对/交点求解与双精度一阶不确定度传播",
    CoreApi = "LineLineDistanceCore（TryMeasure / TryResolveParameters / TryComputeGeometry / ComputeSymmetricInfiniteParallelDistance / TryClipSegmentLiangBarsky）",
    ImplementationStrategy = "采用 InvariantCulture + double.IsFinite 严格校验参数与多格式双线（LineData / LineSegmentPoint / JsonElement / 字典）双精度坐标并拦截零长退化线段（<= 1e-6 px）；通过双线中点均值构建局部平移参考系消除大坐标灾难性抵消，以 atan2(|u1×u2|, |u1·u2|) 计算无向夹角并与 ParallelThreshold 判定平行关系；Segment 模型完备覆盖横截相交、T 型接触、端点接触、共线重叠（返回对称重叠中心交点）及 4 端点钳位投影凸平均最近点对，InfiniteLine 模型在平行/近似平行时采用双向中点正交垂距均值 0.5*(d(M1,L2)+d(M2,L1)) 保证严格交换对称性，并在同分支光滑几何泛函上完成纯双精度一阶不确定度传播。",
    TimeComplexity = "O(1)（常数级双精度闭式几何运算与 8 维局部有限差分）",
    TypicalLatency = "< 0.05 ms（纯托管标量几何运算）",
    SpaceComplexity = "O(1)（常数级栈/标量内存）",
    SuitableUseCases = new[]
    {
        "工件对边平行间距、导轨槽宽、十字基准线交点坐标、最近点对及双边缘平行度容差快速检验。",
        "承接上游直线测量、卡尺边缘拟合或 JSON/字典序列化输出的直线特征进行零图像拷贝的高精度二维尺寸链计算。"
    },
    UnsuitableUseCases = new[]
    {
        "两条边缘存在明显局部凹凸弯曲或宽度起伏、需要沿长度方向多截面统计最小/最大/P95 宽度的场景（应改用宽度测量算子）。"
    },
    KnownLimitations = new[]
    {
        "在 InfiniteLine 模型下，当两线夹角 Angle <= ParallelThreshold 时输出两线段中点向对侧无限直线正交投射的双向对称平均垂距；若 Angle > ParallelThreshold 则视为相交无限直线，输出距离恒为 0 px。",
        "任一输入线段长度小于或等于 1e-6 px（或包含 NaN / Infinity 非有限坐标）时将作为 [DegenerateGeometry] 退化几何失败关闭。"
    }
)]
[OperatorGenerationDependency(typeof(LineLineDistanceCore))]
[InputPort("Line1", "直线 1", PortDataType.LineData, IsRequired = true, Description = "第一条输入直线或线段（支持 LineData、LineSegmentPoint、JsonElement 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。")]
[InputPort("Line2", "直线 2", PortDataType.LineData, IsRequired = true, Description = "第二条输入直线或线段（支持 LineData、LineSegmentPoint、JsonElement 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "两线最短像素距离（px）：Segment 模型下为两有限线段最短欧氏距离；InfiniteLine 模型下平行时为双向对称平均正交垂距，非平行时为 0。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "两条直线方向之间的无向夹角（deg，范围 0°~90°）。")]
[OutputPort("Intersection", "交点", PortDataType.Point, Description = "当前距离模型下的两线交点像素坐标（Position，px；共线重叠时为重叠区间中心）；无有效交点时坐标为 (NaN, NaN)。")]
[OutputPort("HasIntersection", "是否相交", PortDataType.Boolean, Description = "当前距离模型下是否存在有效交点（Segment 模型涵盖实体横截相交、T 型/端点接触与共线重叠；InfiniteLine 模型要求非平行且存在有限交点）。")]
[OutputPort("IsParallel", "是否平行", PortDataType.Boolean, Description = "当两线方向夹角 Angle 小于或等于 ParallelThreshold 平行阈值时输出 true。")]
[OperatorParam("ParallelThreshold", "Parallel Threshold", "double", DefaultValue = LineLineDistanceCore.DefaultParallelThresholdDeg, Min = LineLineDistanceCore.MinParallelThresholdDeg, Max = LineLineDistanceCore.MaxParallelThresholdDeg, Description = "判定两条直线平行的最大无向夹角容差阈值（°，范围 0°~45°）。")]
[OperatorParam("DistanceModel", "Distance Model", "enum", DefaultValue = LineLineDistanceCore.DefaultDistanceModel, Options = new[] { "Segment|有限线段模型", "InfiniteLine|无限直线模型" }, Description = "线线距离与交点计算模型：Segment 限制在线段端点区间内，InfiniteLine 按无限延伸直线计算。")]
[OperatorParam("Unit", "Unit", "enum", DefaultValue = LineLineDistanceCore.DefaultUnit, Options = new[] { "Pixel|像素 (px)" }, Description = "输出距离的计量单位（当前固定为图像像素域 Pixel）。")]
[OperatorParameterRule("ParallelThreshold", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "LINE_LINE_DIST_PARALLEL_THRESHOLD_REQUIRED")]
[OperatorParameterRule("DistanceModel", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "LINE_LINE_DIST_MODEL_REQUIRED")]
[OperatorParameterRule("Unit", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "LINE_LINE_DIST_UNIT_REQUIRED")]
public class LineLineDistanceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LineLineDistance;

    public LineLineDistanceOperator(ILogger<LineLineDistanceOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!LineLineDistanceCore.TryMeasure(@operator, inputs, out var measurement, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        var output = new Dictionary<string, object>
        {
            { "Distance", measurement.Distance },
            { "Angle", measurement.AngleDegrees },
            { "Intersection", measurement.Intersection },
            { "HasIntersection", measurement.HasIntersection },
            { "IsParallel", measurement.IsParallel },
            { "ClosestPoint1", measurement.ClosestPoint1 },
            { "ClosestPoint2", measurement.ClosestPoint2 },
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
        LineLineDistanceCore.ValidateParameters(@operator);
}
