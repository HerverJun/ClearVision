// PointSetToolOperator.cs
// 点集工具算子
// 对二维点集执行合并、确定性排序、范围过滤及双精度凸包/外接矩形与集合属性计算
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点集工具",
    Description = "合并、排序、过滤二维点列表，并以双精度计算凸包、外接矩形与集合几何属性。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "point-set",
    Keywords = new[] { "point set", "sort points", "convex hull", "bounding rect" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "双精度二维点集合并、确定性排序、轴对齐裁剪与 Andrew 单调链凸包/包围盒计算",
    CoreApi = "PointSetToolCore（TryExecute / SortPoints / FilterPoints / TryBuildConvexHull / TryComputeBoundingBox / TryComputePolygonArea）",
    ImplementationStrategy = "以 CultureInfo.InvariantCulture 与有限数门禁严格解析多格式 Points1 与可选 Points2（拒绝 null 元素、布尔值、千分位格式及 NaN/±Infinity 坐标），按激活 Operation 物理隔离非活跃参数：Merge 保序拼接、Sort 基于防上下溢欧氏范数 double.Hypot 与多级确定性次序（Primary -> X -> Y -> OriginalIndex）稳定排序、Filter 严格校验区间上下界执行轴对齐裁剪、ConvexHull 采用 O(N log N) 二维滑动带近似重合去重与局部锚点自适应容差的 IEEE-754 双精度 Andrew 单调链提取最小凸包顶点、BoundingRect 输出精确双精度外接矩形四角点；同步以局部锚点 Neumaier 补偿求和输出质心 Center 与无损双精度包围盒 BoundingBox。",
    TimeComplexity = "合并/过滤/外接矩形 O(N)；排序与凸包 O(N log N)，N 为合并后有效总点数",
    TypicalLatency = "< 0.15 ms（千点以内纯托管双精度计算）",
    SpaceComplexity = "O(N)",
    SuitableUseCases = new[]
    {
        "多路亚像素边缘点、角点或质心点集的保序合并、按 X/Y/原点距离确定性重排与有效视场范围裁剪。",
        "提取亚像素或大世界坐标系下离散特征点群的双精度凸包顶点、轴对齐外接矩形及几何中心。"
    },
    UnsuitableUseCases = new[]
    {
        "最小面积旋转外接矩形（MinAreaRect）或最小外接圆求解（请使用最小外接几何算子）。",
        "三维点云裁剪、体素下采样或三维凸包计算。"
    },
    KnownLimitations = new[]
    {
        "Points1 必须包含至少 1 个可解析的有限二维点；集合中含任何 null、非法元素或 NaN/±Infinity 坐标将严格失败关闭。",
        "BoundingRect 模式下若所有点共线或重合导致外接矩形宽或高为 0，结果点集 Points 将返回空列表。"
    },
    Dependencies = new[] { "System.Numerics" }
)]
[OperatorGenerationDependency(typeof(PointSetToolCore))]
[InputPort("Points1", "点集 1", PortDataType.PointList, IsRequired = true, Description = "主输入二维点列表（必填且至少含一个有效有限点），支持 Position、OpenCvSharp 点类型、元组、JSON 点数组或含有限 X/Y 的字典序列。")]
[InputPort("Points2", "点集 2", PortDataType.PointList, IsRequired = false, Description = "可选的第二路二维点列表；提供非空有效点集时会先追加到点集 1 尾部再执行后续几何操作。")]
[OutputPort("Points", "结果点集", PortDataType.PointList, Description = "按 Operation 处理后输出的双精度二维点列表（List<Position>）。")]
[OutputPort("Count", "点数量", PortDataType.Integer, Description = "输出点集 Points 中包含的二维点总数。")]
[OutputPort("Center", "中心点", PortDataType.Point, Description = "结果点集所有点经局部锚点补偿平均得到的双精度质心（Position）；结果为空时输出 (0, 0)。")]
[OutputPort("BoundingBox", "包围盒", PortDataType.Rectangle, Description = "结果点集的轴对齐外接矩形字典（含双精度 X、Y、Width、Height 及 MinX、MinY、MaxX、MaxY 字段）。")]
[OperatorParam("Operation", "Operation", "enum", DefaultValue = PointSetToolCore.DefaultOperation, Options = new[] { "Merge|合并点集", "Sort|坐标排序", "Filter|范围过滤", "ConvexHull|计算凸包", "BoundingRect|外接矩形顶点" }, Description = "对合并后点集执行的几何处理操作；BoundingRect 模式会将输出点集替换为外接矩形的 4 个角点。")]
[OperatorParam("SortBy", "Sort By", "enum", DefaultValue = PointSetToolCore.DefaultSortBy, Options = new[] { "X|按X坐标", "Y|按Y坐标", "Distance|按原点距离" }, Description = "仅在 Operation 为 Sort 时生效：按 X 升序、按 Y 升序或按距坐标原点 (0,0) 的防溢出欧氏距离升序排列（主键相同时按 X -> Y -> 原始下标确定性破平局）。")]
[OperatorParam("FilterMinX", "Filter Min X", "double", DefaultValue = PointSetToolCore.DefaultFilterMin, Description = "仅在 Operation 为 Filter 时生效：允许保留的最小 X 坐标下限（含边界，须满足 FilterMinX <= FilterMaxX）。")]
[OperatorParam("FilterMinY", "Filter Min Y", "double", DefaultValue = PointSetToolCore.DefaultFilterMin, Description = "仅在 Operation 为 Filter 时生效：允许保留的最小 Y 坐标下限（含边界，须满足 FilterMinY <= FilterMaxY）。")]
[OperatorParam("FilterMaxX", "Filter Max X", "double", DefaultValue = PointSetToolCore.DefaultFilterMax, Description = "仅在 Operation 为 Filter 时生效：允许保留的最大 X 坐标上限（含边界，须满足 FilterMinX <= FilterMaxX）。")]
[OperatorParam("FilterMaxY", "Filter Max Y", "double", DefaultValue = PointSetToolCore.DefaultFilterMax, Description = "仅在 Operation 为 Filter 时生效：允许保留的最大 Y 坐标上限（含边界，须满足 FilterMinY <= FilterMaxY）。")]
[OperatorParameterRule(
    "SortBy",
    DisabledWhenAll = new[] { "Operation!=Sort" },
    HiddenWhenAll = new[] { "Operation!=Sort" },
    IgnoredWhenAll = new[] { "Operation!=Sort" },
    ReasonCode = PointSetToolCore.SortByRuleReasonCode)]
[OperatorParameterRule(
    "FilterMinX",
    DisabledWhenAll = new[] { "Operation!=Filter" },
    HiddenWhenAll = new[] { "Operation!=Filter" },
    IgnoredWhenAll = new[] { "Operation!=Filter" },
    ReasonCode = PointSetToolCore.FilterRangeRuleReasonCode)]
[OperatorParameterRule(
    "FilterMinY",
    DisabledWhenAll = new[] { "Operation!=Filter" },
    HiddenWhenAll = new[] { "Operation!=Filter" },
    IgnoredWhenAll = new[] { "Operation!=Filter" },
    ReasonCode = PointSetToolCore.FilterRangeRuleReasonCode)]
[OperatorParameterRule(
    "FilterMaxX",
    DisabledWhenAll = new[] { "Operation!=Filter" },
    HiddenWhenAll = new[] { "Operation!=Filter" },
    IgnoredWhenAll = new[] { "Operation!=Filter" },
    ReasonCode = PointSetToolCore.FilterRangeRuleReasonCode)]
[OperatorParameterRule(
    "FilterMaxY",
    DisabledWhenAll = new[] { "Operation!=Filter" },
    HiddenWhenAll = new[] { "Operation!=Filter" },
    IgnoredWhenAll = new[] { "Operation!=Filter" },
    ReasonCode = PointSetToolCore.FilterRangeRuleReasonCode)]
public class PointSetToolOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointSetTool;

    public PointSetToolOperator(ILogger<PointSetToolOperator> logger) : base(logger)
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
            if (!PointSetToolCore.TryExecute(@operator, inputs, out var result, out var error))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(error));
            }

            var output = new Dictionary<string, object>
            {
                { "Points", result.Points },
                { "Count", result.Count },
                { "Center", result.Center },
                { "BoundingBox", result.BoundingBox.ToDictionary() }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"PointSetTool execution failed: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            return PointSetToolCore.ValidateParameters(@operator);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ValidationResult.Invalid($"PointSetTool parameter validation failed: {ex.Message}");
        }
    }
}
