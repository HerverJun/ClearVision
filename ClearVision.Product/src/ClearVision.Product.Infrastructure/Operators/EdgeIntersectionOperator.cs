// EdgeIntersectionOperator.cs
// 边线交点算子
// 计算两条边线或线段的交点坐标与无向锐角/直角夹角

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "边线交点",
    Description = "计算两条直线的交点和夹角。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "intersection",
    Keywords = new[] { "intersection", "cross point", "line angle" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "中心化双精度二维直线/线段解析求交与尺度不变平行门禁",
    CoreApi = "EdgeIntersectionCore（TryExecute / TryComputeGeometry / TryParseLine / TryClipSegmentLiangBarsky / BuildOverlayPlan）",
    ImplementationStrategy = "严格按 InvariantCulture 与有限值契约将两条输入直线解析为双精度线段（支持 LineData、StartX..EndY 或 X1..Y2 字典、端点对及 JsonElement，拒绝 NaN/Infinity/bool/空值与长度 <= 1e-6 的退化线段）；基于归一化单位方向向量执行尺度不变正弦门禁（|u1 × u2| <= 1e-9 判定平行或共线）与良态 atan2(|u1 × u2|, |u1 · u2|) 求解 [0°, 90°] 无向夹角；对非平行直线选取最近端点局部相对坐标锚点计算无限延长线交点与归一化线段参数 t, u，消除大坐标偏移下的二阶行列式灾难性相消，并按 t, u ∈ [-1e-8, 1+1e-8] 判定有限线段实际相交（含 T 型交点与共端点接触）。",
    TimeComplexity = "O(1)（常数级双精度解析几何计算）",
    TypicalLatency = "< 0.05 ms（纯标量几何运算）",
    SpaceComplexity = "O(1)（常数额外空间）",
    SuitableUseCases = new[]
    {
        "两条拟合边线或卡尺边缘直线的亚像素角点定位与拐角夹角测量（兼容大视场拼接及物理标定大偏移坐标）。",
        "零件基准边延长线虚拟交点构造、T 型/L 型共端点接触判定及下游位姿基准点提取。"
    },
    UnsuitableUseCases = new[]
    {
        "两条近乎平行或共线重合边线的唯一角点定位（单位方向叉积正弦值接近零时交点对角度微扰高度病态敏感）。",
        "多条直线簇（>= 3 条）的全局最小二乘交点拟合（本算子仅处理两条输入直线）。"
    },
    KnownLimitations = new[]
    {
        "当两直线平行或共线重合（单位方向向量叉积 |sin(θ)| <= 1e-9）时无唯一横截交点，HasIntersection 与 SegmentsIntersect 均为 false，Point 固定输出 (0, 0)。",
        "SegmentOnly 模式下即使有限线段不相交（HasIntersection=false、SegmentsIntersect=false），非平行直线的 Point 仍携带无限延长线理论交点坐标。",
        "输出夹角 Angle 始终折算到 [0°, 90°] 无向锐角/直角区间，不区分有向旋转方向。"
    }
)]
[OperatorGenerationDependency(typeof(EdgeIntersectionCore))]
[InputPort("Line1", "直线1", PortDataType.LineData, IsRequired = true, Description = "第一条输入直线段（支持 LineData、StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 字典、端点对及 JsonElement），长度须大于 1e-6。")]
[InputPort("Line2", "直线2", PortDataType.LineData, IsRequired = true, Description = "第二条输入直线段（支持 LineData、StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 字典、端点对及 JsonElement），长度须大于 1e-6。")]
[OutputPort("Point", "Point", PortDataType.Point, Description = "两条直线无限延长线的交点坐标 Position(X, Y)；两线平行或共线时输出 (0, 0)。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "两条直线之间的锐角或直角夹角（单位：°，范围 0~90）。")]
[OutputPort("HasIntersection", "是否相交", PortDataType.Boolean, Description = "在当前 IntersectionMode 规则下是否存在有效唯一交点（InfiniteLine 下非平行/非共线，或 SegmentOnly 下有限线段实际横截相交）。")]
[OutputPort("SegmentsIntersect", "线段是否相交", PortDataType.Boolean, Description = "两条非平行输入有限线段在各自端点范围内是否实际相交（含 T 型交点与非共线共端点接触）。")]
[OperatorParam("IntersectionMode", "Intersection Mode", "enum", DefaultValue = EdgeIntersectionCore.DefaultIntersectionMode, Options = new[] { "InfiniteLine|无限延长线", "SegmentOnly|仅限线段内" }, Description = "交点有效性判定模式：InfiniteLine 按无限延长线判定，SegmentOnly 要求唯一交点落在两条有限线段内部（含端点）。")]
[OperatorParameterRule("IntersectionMode", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "EDGE_INTERSECTION_MODE_REQUIRED")]
public class EdgeIntersectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.EdgeIntersection;

    public EdgeIntersectionOperator(ILogger<EdgeIntersectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!EdgeIntersectionCore.TryExecute(@operator, inputs, out var result, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        return Task.FromResult(
            OperatorExecutionOutput.Success(EdgeIntersectionCore.BuildOutputDictionary(result)));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        EdgeIntersectionCore.ValidateParameters(@operator);
}
