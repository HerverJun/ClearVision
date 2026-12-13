// PointAlignmentOperator.cs
// 点位偏差计算算子
// 计算当前点相对参考点的偏差与距离
// 作者：蘅芜君
using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点位偏差计算",
    Description = "计算当前点相对参考点的 X/Y 偏差与距离；属于像素空间偏差工具，按 PixelSize 换算 mm 前需确认标定尺度。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "align-point",
    Keywords = new[] { "alignment", "offset", "reference point", "distance", "点位对齐" },
    Version = "1.0.4"
)]
[AlgorithmInfo(
    Name = "二维点位差值与欧氏距离计算",
    CoreApi = "二维笛卡尔坐标差值 (CurrentPoint - ReferencePoint) + 欧氏范数 + 线性单像素当量换算",
    ImplementationStrategy = "解析并校验有限浮点数坐标点 CurrentPoint 与 ReferencePoint，计算像素空间有向位移 OffsetX、OffsetY 及直线欧氏距离 Distance；当 OutputUnit 设为 mm 时按各向同性比例系数 PixelSize 线性换算为毫米值。",
    TimeComplexity = "O(1)（常数级标量计算）",
    TypicalLatency = "< 0.05 ms（纯标量算术计算）",
    SpaceComplexity = "O(1)（常数额外空间）",
    SuitableUseCases = new[]
    {
        "相机平行正视场景下，模板定位点或质心点相对于示教基准点的 X/Y 位置偏移监控。",
        "无镜头畸变与透视倾斜前提下，使用已知均匀单像素当量快速换算平面位置误差。"
    },
    UnsuitableUseCases = new[]
    {
        "存在相机倾斜透视、镜头桶形/枕形畸变或 X/Y 轴方向尺度不一致的物理坐标转换（应先执行标定变换）。",
        "包含旋转角度耦合的机械手抓取位姿补偿（应改用点位刚性补偿或手眼标定算子）。"
    },
    KnownLimitations = new[]
    {
        "偏差符号固定为 CurrentPoint 减去 ReferencePoint，若下游机构需要反向纠偏量请留意符号方向。",
        "mm 模式仅对像素差乘以单一标量 PixelSize，不具备旋转轴对齐与非均匀畸变校正能力。"
    }
)]
[InputPort("CurrentPoint", "当前点", PortDataType.Point, IsRequired = true, Description = "当前实测点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典）。")]
[InputPort("ReferencePoint", "参考点", PortDataType.Point, IsRequired = true, Description = "基准参考点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典）。")]
[OutputPort("OffsetX", "X方向偏差", PortDataType.Float, Description = "当前点相对参考点的 X 轴有向偏差（CurrentPoint.X - ReferencePoint.X，单位由 OutputUnit 决定）。")]
[OutputPort("OffsetY", "Y方向偏差", PortDataType.Float, Description = "当前点相对参考点的 Y 轴有向偏差（CurrentPoint.Y - ReferencePoint.Y，单位由 OutputUnit 决定）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "当前点与参考点之间的二维欧氏直线距离（单位由 OutputUnit 决定）。")]
[OperatorParam("OutputUnit", "Output Unit", "enum", DefaultValue = "Pixel", Options = new[] { "Pixel|像素", "mm|毫米" }, Description = "输出偏差与距离的数值单位：Pixel 直接输出像素差，mm 按 PixelSize 线性乘算为毫米。")]
[OperatorParam("PixelSize", "Pixel Size", "double", DefaultValue = 1.0, Min = 1E-09, Max = 1000000.0, Description = "单像素对应的物理毫米尺寸（单位：mm/px，正有限数），仅在 OutputUnit 为 mm 时参与换算。")]
public class PointAlignmentOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointAlignment;

    public PointAlignmentOperator(ILogger<PointAlignmentOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("CurrentPoint and ReferencePoint are required"));
        }

        if (!inputs.TryGetValue("CurrentPoint", out var currentObj) || !TryParsePoint(currentObj, out var currentPoint))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'CurrentPoint' is missing or invalid"));
        }

        if (!inputs.TryGetValue("ReferencePoint", out var referenceObj) || !TryParsePoint(referenceObj, out var referencePoint))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'ReferencePoint' is missing or invalid"));
        }

        var outputUnit = GetStringParam(@operator, "OutputUnit", "Pixel");
        if (outputUnit is not "Pixel" and not "mm" &&
            !outputUnit.Equals("Pixel", StringComparison.OrdinalIgnoreCase) &&
            !outputUnit.Equals("mm", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("OutputUnit must be Pixel or mm"));
        }

        if (!TryGetFiniteDoubleParameter(@operator, "PixelSize", 1.0, out var pixelSize))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PixelSize must be a positive finite number"));
        }

        if (!double.IsFinite(pixelSize) || pixelSize <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PixelSize must be a positive finite number"));
        }

        var offsetX = currentPoint.X - referencePoint.X;
        var offsetY = currentPoint.Y - referencePoint.Y;
        var distance = Math.Sqrt(offsetX * offsetX + offsetY * offsetY);

        if (outputUnit.Equals("mm", StringComparison.OrdinalIgnoreCase))
        {
            offsetX *= pixelSize;
            offsetY *= pixelSize;
            distance *= pixelSize;
        }

        var output = new Dictionary<string, object>
        {
            { "OffsetX", offsetX },
            { "OffsetY", offsetY },
            { "Distance", distance }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var outputUnit = GetStringParam(@operator, "OutputUnit", "Pixel");
        var validUnits = new[] { "Pixel", "mm" };
        if (!validUnits.Contains(outputUnit, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("OutputUnit must be Pixel or mm");
        }

        if (!TryGetFiniteDoubleParameter(@operator, "PixelSize", 1.0, out var pixelSize))
        {
            return ValidationResult.Invalid("PixelSize must be a positive finite number");
        }

        if (!double.IsFinite(pixelSize) || pixelSize <= 0)
        {
            return ValidationResult.Invalid("PixelSize must be a positive finite number");
        }

        return ValidationResult.Valid();
    }

    private static bool TryParsePoint(object? obj, out Position point)
    {
        point = new Position(0, 0);
        if (obj == null)
        {
            return false;
        }

        switch (obj)
        {
            case Position p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Point p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Point2f p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Point2d p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
        }

        if (obj is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var x) &&
            TryGetDouble(dict, "Y", out var y))
        {
            return TryCreateFinitePoint(x, y, out point);
        }

        if (obj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryParsePoint(normalized, out point);
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!TryGetCaseInsensitiveValue(dict, key, out var raw) || raw == null)
        {
            return false;
        }

        return TryConvertToFiniteDouble(raw, out value);
    }

    private static bool TryCreateFinitePoint(double x, double y, out Position point)
    {
        point = new Position(0, 0);
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return false;
        }

        point = new Position(x, y);
        return true;
    }

    private static bool TryConvertToFiniteDouble(object raw, out double value)
    {
        value = 0;
        var converted = raw switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            _ => double.TryParse(raw.ToString(), out var parsed) ? parsed : double.NaN
        };

        if (!double.IsFinite(converted))
        {
            return false;
        }

        value = converted;
        return true;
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

        return TryConvertToFiniteDouble(parameterValue, out value);
    }

    private static bool TryGetCaseInsensitiveValue(IDictionary<string, object> dict, string key, out object? value)
    {
        if (dict.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in dict)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }
}

