// UnitConvertOperator.cs
// 单位转换算子
// 执行像素、毫米等测量单位之间转换
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "单位换算",
    Description = "在像素、mm、um 和英寸之间进行数值换算。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "unit",
    Keywords = new[] { "unit convert", "pixel to mm", "mm", "um", "inch" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于毫米中间基准的像素与物理长度双向线性换算",
    CoreApi = "UnitConvertCore（NumberStyles.Float + InvariantCulture 严格数值解析 + 正有限比例尺校验 + 溢出拦截）",
    ImplementationStrategy = "仅对声明端口 Value 与 PixelSize 执行大小写不敏感原位归一化与重键冲突拦截；拒绝布尔值、非有限数及千分位/货币符号脏串；当涉及 Pixel 单位或启用 UseCalibration 时要求正有限比例尺，统一归一化为毫米后再换算至目标单位并拦截乘法/除法溢出。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "利用相机单像素物理当量（mm/px）将图像像素距离或直径转换为毫米/微米/英寸物理尺寸。", "在公制（mm、um）与英制（inch，1 inch = 25.4 mm）长度标量之间做标准单位换算。" },
    UnsuitableUseCases = new[] { "存在透视倾斜或镜头严重畸变但未去畸变场景下的非线性二维空间坐标转换（应使用像素到世界坐标转换算子）。", "面积（平方单位）或角度（弧度/度）换算（本算子仅按一维线性比例换算）。" },
    KnownLimitations = new[] { "当 UseCalibration=true 时，即使源单位与目标单位均为物理单位（如 mm 转 um），也强制要求上游提供大于 0 的有限 PixelSize 输入。", "仅适用于一维长度量纲；若直接输入像素面积，仅会乘以一次像素尺寸而非平方。" },
    Dependencies = new[] { "UnitConvertCore" }
)]
[OperatorGenerationDependency(typeof(UnitConvertCore))]
[InputPort("Value", "输入数值", PortDataType.Float, IsRequired = true, Description = "待换算的一维有限长度测量数值（量纲对应 FromUnit，拒绝布尔值与非有限数）。")]
[InputPort("PixelSize", "Pixel Size", PortDataType.Float, IsRequired = false, Description = "动态标定单像素物理尺寸（单位 mm/px，需 > 0）；当启用 UseCalibration 时为必填输入。")]
[OutputPort("Result", "换算结果", PortDataType.Float, Description = "转换到目标单位 ToUnit 后的有限双精度长度数值。")]
[OutputPort("Unit", "目标单位", PortDataType.String, Description = "目标单位规范化显示符号（Pixel 输出为 px，其余输出 mm、um 或 inch）。")]
[OperatorParam("FromUnit", "From Unit", "enum", DefaultValue = "Pixel", Options = new[] { "Pixel|像素(px)", "mm|毫米(mm)", "um|微米(um)", "inch|英寸(inch)" }, Description = "输入测量值 Value 当前所处的源长度单位。")]
[OperatorParam("ToUnit", "To Unit", "enum", DefaultValue = "mm", Options = new[] { "Pixel|像素(px)", "mm|毫米(mm)", "um|微米(um)", "inch|英寸(inch)" }, Description = "期望换算输出的目标长度单位。")]
[OperatorParam("Scale", "Scale", "double", DefaultValue = 1.0, Min = 1E-09, Max = 1000000.0, Description = "未启用动态标定（UseCalibration=false）且涉及像素换算时使用的单像素物理尺寸（单位 mm/px，必须 > 0）。")]
[OperatorParam("UseCalibration", "Use Calibration", "bool", DefaultValue = false, Description = "为 true 时忽略静态 Scale 参数，强制从输入端口 PixelSize 读取上游标定传入的 mm/px 比例系数。")]
public class UnitConvertOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.UnitConvert;

    public UnitConvertOperator(ILogger<UnitConvertOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!UnitConvertCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!UnitConvertCore.TryGetInputDouble(inputs, UnitConvertCore.ValuePortName, out var value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Value' is required and must be a valid number."));
        }

        if (!double.IsFinite(value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Value' must be a finite number."));
        }

        if (!UnitConvertCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var hasExplicitPixelSize = inputs != null &&
            inputs.TryGetValue(UnitConvertCore.PixelSizePortName, out var rawPixelSize) &&
            rawPixelSize != null;
        var hasPixelSize = UnitConvertCore.TryGetInputDouble(inputs, UnitConvertCore.PixelSizePortName, out var pixelSize);
        if (hasExplicitPixelSize && (!hasPixelSize || !double.IsFinite(pixelSize)))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'PixelSize' must be a finite number."));
        }

        if (!UnitConvertCore.TryConvert(value, parameters, hasPixelSize, pixelSize, out var converted, out var convertError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(convertError));
        }

        var output = new Dictionary<string, object>
        {
            { "Result", converted.Result },
            { "Unit", converted.DisplayUnit }
        };

        if (converted.UsedPixelSizeFlag)
        {
            output["UsedPixelSize"] = converted.UsedPixelSize;
        }

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return UnitConvertCore.ValidateParameters(@operator);
    }
}

