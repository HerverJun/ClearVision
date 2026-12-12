// UnitConvertOperator.cs
// 单位转换算子
// 执行像素、毫米等测量单位之间转换
// 作者：蘅芜君
using System.Globalization;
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
    Keywords = new[] { "unit convert", "pixel to mm", "mm", "um", "inch" }
)]
[AlgorithmInfo(
    Name = "基于毫米中间基准的像素与物理长度双向线性换算",
    CoreApi = "ConvertToMillimeter / ConvertFromMillimeter 比例尺映射 + 正有限浮点数校验",
    ImplementationStrategy = "校验输入值与比例尺为有效有限数，当涉及 Pixel 单位时优先根据 UseCalibration 读取上游 PixelSize（mm/px）或使用静态 Scale 参数，先统一归一化为毫米（mm）后再换算至目标物理或像素单位。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "利用相机单像素物理当量（mm/px）将图像像素距离或直径转换为毫米/微米/英寸物理尺寸。", "在公制（mm、um）与英制（inch，1 inch = 25.4 mm）长度标量之间做标准单位换算。" },
    UnsuitableUseCases = new[] { "存在透视倾斜或镜头严重畸变但未去畸变场景下的非线性二维空间坐标转换（应使用像素到世界坐标转换算子）。", "面积（平方单位）或角度（弧度/度）换算（本算子仅按一维线性比例换算）。" },
    KnownLimitations = new[] { "当 UseCalibration=true 时，即使源单位与目标单位均为物理单位（如 mm 转 um），也强制要求上游提供大于 0 的有限 PixelSize 输入。", "仅适用于一维长度量纲；若直接输入像素面积，仅会乘以一次像素尺寸而非平方。" }
)]
[InputPort("Value", "输入数值", PortDataType.Float, IsRequired = true, Description = "待换算的一维有限长度测量数值（量纲对应 FromUnit）。")]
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
        if (!TryGetInputDouble(inputs, "Value", out var value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Value' is required and must be a valid number."));
        }

        if (!double.IsFinite(value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Value' must be a finite number."));
        }

        var fromUnit = NormalizeUnit(GetStringParam(@operator, "FromUnit", "Pixel"));
        var toUnit = NormalizeUnit(GetStringParam(@operator, "ToUnit", "mm"));
        if (!TryGetFiniteDoubleParameter(@operator, "Scale", 1.0, out var scale))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Scale must be a finite number greater than 0."));
        }

        var useCalibration = GetBoolParam(@operator, "UseCalibration", false);
        var pixelSize = 0.0;

        if (!IsSupportedUnit(fromUnit) || !IsSupportedUnit(toUnit))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Unsupported unit. Supported: Pixel/mm/um/inch"));
        }

        if (!IsPositiveFinite(scale))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Scale must be a finite number greater than 0."));
        }

        if (useCalibration)
        {
            if (!TryGetInputDouble(inputs, "PixelSize", out pixelSize) || !IsPositiveFinite(pixelSize))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("UseCalibration=true requires finite 'PixelSize' input greater than 0."));
            }
        }

        var requiresPixelSize = fromUnit == "pixel" || toUnit == "pixel";
        if (requiresPixelSize)
        {
            if (!useCalibration)
            {
                pixelSize = scale;
            }

            if (!IsPositiveFinite(pixelSize))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Pixel size must be a finite number greater than 0."));
            }
        }

        var mmValue = ConvertToMillimeter(value, fromUnit, pixelSize);
        var result = ConvertFromMillimeter(mmValue, toUnit, pixelSize);

        if (!double.IsFinite(mmValue) || !double.IsFinite(result))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Conversion result must be finite."));
        }

        var output = new Dictionary<string, object>
        {
            { "Result", result },
            { "Unit", ToDisplayUnit(toUnit) }
        };

        if (requiresPixelSize)
        {
            output["UsedPixelSize"] = pixelSize;
        }

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var fromUnit = NormalizeUnit(GetStringParam(@operator, "FromUnit", "Pixel"));
        var toUnit = NormalizeUnit(GetStringParam(@operator, "ToUnit", "mm"));

        if (!IsSupportedUnit(fromUnit) || !IsSupportedUnit(toUnit))
        {
            return ValidationResult.Invalid("FromUnit/ToUnit must be Pixel/mm/um/inch");
        }

        if (!TryGetFiniteDoubleParameter(@operator, "Scale", 1.0, out var scale))
        {
            return ValidationResult.Invalid("Scale must be a finite number greater than 0.");
        }

        if (!IsPositiveFinite(scale))
        {
            return ValidationResult.Invalid("Scale must be a finite number greater than 0.");
        }

        return ValidationResult.Valid();
    }

    private static bool TryGetInputDouble(Dictionary<string, object>? inputs, string key, out double value)
    {
        value = 0;
        if (inputs == null || !inputs.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            double d => (value = d) == d || double.IsNaN(d),
            float f => (value = f) == f || float.IsNaN(f),
            decimal m => (value = (double)m) == (double)m,
            int i => (value = i) == i,
            uint ui => (value = ui) == ui,
            short s => (value = s) == s,
            ushort us => (value = us) == us,
            long l => (value = l) == l,
            ulong ul => (value = ul) == ul,
            _ => double.TryParse(raw.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
        };
    }

    private static bool IsPositiveFinite(double value)
    {
        return double.IsFinite(value) && value > 0;
    }

    private static bool TryGetFiniteDoubleParameter(Operator @operator, string name, double defaultValue, out double value)
    {
        value = defaultValue;

        var parameterValue = @operator.Parameters
            .FirstOrDefault(parameter => parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?.Value;

        if (parameterValue == null)
        {
            return true;
        }

        return TryGetInputDouble(new Dictionary<string, object> { [name] = parameterValue }, name, out value);
    }

    private static string NormalizeUnit(string unit)
    {
        var normalized = unit.Trim().ToLowerInvariant();
        return normalized switch
        {
            "px" => "pixel",
            "μm" => "um",
            _ => normalized
        };
    }

    private static bool IsSupportedUnit(string unit)
    {
        return unit is "pixel" or "mm" or "um" or "inch";
    }

    private static double ConvertToMillimeter(double value, string fromUnit, double pixelSize)
    {
        return fromUnit switch
        {
            "pixel" => value * pixelSize,
            "mm" => value,
            "um" => value / 1000.0,
            "inch" => value * 25.4,
            _ => value
        };
    }

    private static double ConvertFromMillimeter(double mmValue, string toUnit, double pixelSize)
    {
        return toUnit switch
        {
            "pixel" => mmValue / pixelSize,
            "mm" => mmValue,
            "um" => mmValue * 1000.0,
            "inch" => mmValue / 25.4,
            _ => mmValue
        };
    }

    private static string ToDisplayUnit(string unit)
    {
        return unit switch
        {
            "pixel" => "px",
            _ => unit
        };
    }
}

