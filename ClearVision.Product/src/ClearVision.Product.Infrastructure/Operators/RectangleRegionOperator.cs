using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "矩形框定义",
    Description = "根据 X、Y、宽度和高度参数生成 Rectangle 矩形框，供需要 Rectangle 输入的算子使用。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "rectangle-region",
    Keywords = new[] { "rectangle", "region", "search region", "caliper", "矩形区域" },
    Version = "1.0.2"
)]
[OperatorGenerationDependency(typeof(FlowUtilityCore))]
[AlgorithmInfo(
    Name = "参数化轴对齐矩形框构造",
    CoreApi = "FlowUtilityCore.TryParseRectangleRegionParameters(X, Y, Width, Height) -> Dictionary<string, object>",
    ImplementationStrategy = "严格解析并校验非负起点坐标（X、Y）、正整数宽高（Width、Height）及 X+Width / Y+Height 整型溢出边界，直接构造标准 Rectangle 键值字典输出，无图像解码或像素遍历开销。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.01 ms（纯内存字典构造）",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "为卡尺测量、模板匹配搜索区、局部统计或图像裁剪算子提供静态或参数化的轴对齐矩形 ROI 输入。" },
    UnsuitableUseCases = new[] { "需要带旋转角度的仿射矩形或任意多边形掩膜（应改用带角度 ROI 或 BinaryImageToRegion 算子）。", "需要直接接入 Region* 游程编码算子的像素区域输入端口（本算子输出为 Rectangle 字典而非 RLE Region）。" },
    KnownLimitations = new[] { "不接收参考图像输入，因此不会在算子内部裁剪或校验矩形是否超出下游目标图像边界。", "仅支持整数像素坐标与正整数宽高，不支持亚像素浮点矩形定义。" }
)]
[OutputPort("Rectangle", "Rectangle", PortDataType.Rectangle, Description = "包含 X、Y、Width、Height 四个整型键值字段的轴对齐矩形字典对象，供卡尺、裁剪或搜索区域输入端口连接。")]
[OperatorParam("X", "X", "int", DefaultValue = 0, Min = 0, Description = "矩形框左上角起点的水平像素坐标（px，>= 0，以图像左上角为原点）。")]
[OperatorParam("Y", "Y", "int", DefaultValue = 0, Min = 0, Description = "矩形框左上角起点的垂直像素坐标（px，>= 0，以图像左上角为原点）。")]
[OperatorParam("Width", "Width", "int", DefaultValue = 1, Min = 1, Description = "矩形框的水平像素宽度（px，必须 >= 1）。")]
[OperatorParam("Height", "Height", "int", DefaultValue = 1, Min = 1, Description = "矩形框的垂直像素高度（px，必须 >= 1）。")]
public sealed class RectangleRegionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RectangleRegion;

    public RectangleRegionOperator(ILogger<RectangleRegionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!FlowUtilityCore.TryParseRectangleRegionParameters(@operator, out var rect, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Rectangle"] = new Dictionary<string, object>
            {
                ["X"] = rect.X,
                ["Y"] = rect.Y,
                ["Width"] = rect.Width,
                ["Height"] = rect.Height
            }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!FlowUtilityCore.TryParseRectangleRegionParameters(@operator, out _, out var error))
        {
            return ValidationResult.Invalid(error);
        }

        return ValidationResult.Valid();
    }
}
