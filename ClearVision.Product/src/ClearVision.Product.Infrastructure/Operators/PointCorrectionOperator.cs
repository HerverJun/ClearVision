// PointCorrectionOperator.cs
// 点位刚性补偿算子
// 根据检测点与参考点计算二维刚性补偿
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
    DisplayName = "点位刚性补偿",
    Description = "根据检测点/角度与参考点/角度计算像素空间二维刚性补偿量和变换矩阵；按 PixelSize 输出 mm 前需确认标定尺度。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "point-correction",
    Keywords = new[] { "correction", "compensation", "robot", "pick place", "点位修正" },
    Version = "1.0.4"
)]
[AlgorithmInfo(
    Name = "二维平面刚性位姿纠偏计算",
    CoreApi = "二维平移/旋转刚性变换矩阵求解 + [-180°, 180°) 角度归一化 + 最大纠偏行程超限保护",
    ImplementationStrategy = "校验检测点与参考点间距不超过 MaxAllowedDistance 后，在 TranslationOnly 模式下计算直接平移差值，在 TranslationRotation 模式下按归一化角度差（ReferenceAngle - DetectedAngle）求解将检测点映射至参考点的二维刚性变换矩阵，并按 OutputUnit 输出补偿量。",
    TimeComplexity = "O(1)（常数级刚性矩阵求解）",
    TypicalLatency = "< 0.05 ms（纯标量与三角函数计算）",
    SpaceComplexity = "O(1)（仅 2x3 矩阵与标量输出）",
    SuitableUseCases = new[]
    {
        "平面视觉引导中将当前检测点与角度对齐至示教参考位姿的二维平移或平移+旋转补偿计算。",
        "带有最大允许纠偏距离防呆拦截（MaxAllowedDistance）的上下游点位纠偏流程。"
    },
    UnsuitableUseCases = new[]
    {
        "图像坐标系与机械手坐标系存在旋转夹角、镜像或透视倾斜且尚未做九点手眼标定的直接物理引导。",
        "三维空间六自由度（6-DoF）位姿变换补偿。"
    },
    KnownLimitations = new[]
    {
        "TranslationRotation 模式以像素坐标系原点 (0, 0) 为旋转基准构造 R*detected + t = reference；若机构绕自定义工具中心旋转，需注意旋转中心差异。",
        "即使 OutputUnit 选为 mm，TransformMatrix 仍固定保持像素空间矩阵，且 TransformUnit 恒输出 Pixel。"
    }
)]
[InputPort("DetectedPoint", "检测点", PortDataType.Point, IsRequired = true, Description = "当前实测特征点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典）。")]
[InputPort("DetectedAngle", "检测角度", PortDataType.Float, IsRequired = false, Description = "当前实测目标旋转角度（单位：°），未连接时默认取 0°。")]
[InputPort("ReferencePoint", "参考点", PortDataType.Point, IsRequired = true, Description = "示教基准参考点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典）。")]
[InputPort("ReferenceAngle", "Reference Angle", PortDataType.Float, IsRequired = false, Description = "示教基准参考角度（单位：°），未连接时默认取 0°。")]
[OutputPort("CorrectionX", "X补偿量", PortDataType.Float, Description = "将检测点纠偏至参考点所需的 X 轴平移补偿量（单位由 OutputUnit 决定）。")]
[OutputPort("CorrectionY", "Y补偿量", PortDataType.Float, Description = "将检测点纠偏至参考点所需的 Y 轴平移补偿量（单位由 OutputUnit 决定）。")]
[OutputPort("CorrectionAngle", "角度补偿量", PortDataType.Float, Description = "归一化到 [-180°, 180°) 的旋转补偿角度（单位：°，仅平移模式下固定为 0）。")]
[OutputPort("TransformMatrix", "变换矩阵", PortDataType.Any, Description = "将检测点映射至参考点的像素空间 2x3 二维刚性仿射变换矩阵（double[2][3]）。")]
[OutputPort("TransformUnit", "变换矩阵单位", PortDataType.String, Description = "TransformMatrix 所在的坐标空间单位标识，固定输出为 Pixel。")]
[OperatorParam("CorrectionMode", "Correction Mode", "enum", DefaultValue = "TranslationOnly", Options = new[] { "TranslationOnly|仅平移", "TranslationRotation|平移加旋转" }, Description = "位姿纠偏模式：TranslationOnly 仅计算平移差，TranslationRotation 同时计算旋转与平移刚性变换。")]
[OperatorParam("OutputUnit", "Output Unit", "enum", DefaultValue = "Pixel", Options = new[] { "Pixel|像素", "mm|毫米" }, Description = "CorrectionX、CorrectionY 及距离防呆阈值的单位：Pixel 为像素，mm 按 PixelSize 换算为毫米。")]
[OperatorParam("PixelSize", "Pixel Size", "double", DefaultValue = 1.0, Min = 1E-09, Max = 1000000.0, Description = "单像素对应的物理毫米当量（单位：mm/px，正有限数），在 OutputUnit 为 mm 时生效。")]
[OperatorParam("MaxAllowedDistance", "Max Allowed Distance", "double", DefaultValue = 0.0, Min = 0.0, Max = 1000000.0, Description = "检测点与参考点间允许的最大安全距离（单位同 OutputUnit）；0 表示不限制，超限则执行报错拦截。")]
public class PointCorrectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointCorrection;

    public PointCorrectionOperator(ILogger<PointCorrectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("DetectedPoint and ReferencePoint are required"));
        }

        if (!inputs.TryGetValue("DetectedPoint", out var detectedObj) || !TryParsePoint(detectedObj, out var detectedPoint))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'DetectedPoint' is missing or invalid"));
        }

        if (!inputs.TryGetValue("ReferencePoint", out var referenceObj) || !TryParsePoint(referenceObj, out var referencePoint))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'ReferencePoint' is missing or invalid"));
        }

        var mode = GetStringParam(@operator, "CorrectionMode", "TranslationOnly");
        var outputUnit = GetStringParam(@operator, "OutputUnit", "Pixel");
        if (!mode.Equals("TranslationOnly", StringComparison.OrdinalIgnoreCase) &&
            !mode.Equals("TranslationRotation", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("CorrectionMode must be TranslationOnly or TranslationRotation"));
        }

        if (!outputUnit.Equals("Pixel", StringComparison.OrdinalIgnoreCase) &&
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

        if (!TryGetFiniteDoubleParameter(@operator, "MaxAllowedDistance", 0.0, out var maxAllowedDistance))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("MaxAllowedDistance must be a finite number greater than or equal to 0"));
        }

        if (!double.IsFinite(maxAllowedDistance) || maxAllowedDistance < 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("MaxAllowedDistance must be a finite number greater than or equal to 0"));
        }

        if (!TryResolveFiniteInputOrParameter(inputs, @operator, "DetectedAngle", 0.0, out var detectedAngle, out var detectedAngleError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(detectedAngleError ?? "DetectedAngle must be a finite number"));
        }

        if (!TryResolveFiniteInputOrParameter(inputs, @operator, "ReferenceAngle", 0.0, out var referenceAngle, out var referenceAngleError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(referenceAngleError ?? "ReferenceAngle must be a finite number"));
        }

        var detectedToReferenceDistance = Math.Sqrt(
            (referencePoint.X - detectedPoint.X) * (referencePoint.X - detectedPoint.X) +
            (referencePoint.Y - detectedPoint.Y) * (referencePoint.Y - detectedPoint.Y));

        var distanceForThreshold = outputUnit.Equals("mm", StringComparison.OrdinalIgnoreCase)
            ? detectedToReferenceDistance * pixelSize
            : detectedToReferenceDistance;

        if (maxAllowedDistance > 0 && distanceForThreshold > maxAllowedDistance)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"DetectedPoint is too far from ReferencePoint. Distance={distanceForThreshold:F6}, MaxAllowedDistance={maxAllowedDistance:F6}"));
        }

        var correctionXPixel = referencePoint.X - detectedPoint.X;
        var correctionYPixel = referencePoint.Y - detectedPoint.Y;
        var correctionAngle = 0.0;

        var matrix = new double[2][]
        {
            [1.0, 0.0, correctionXPixel],
            [0.0, 1.0, correctionYPixel]
        };

        if (mode.Equals("TranslationRotation", StringComparison.OrdinalIgnoreCase))
        {
            correctionAngle = NormalizeAngle(referenceAngle - detectedAngle);
            var rad = correctionAngle * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);

            var tx = referencePoint.X - (cos * detectedPoint.X - sin * detectedPoint.Y);
            var ty = referencePoint.Y - (sin * detectedPoint.X + cos * detectedPoint.Y);

            correctionXPixel = tx;
            correctionYPixel = ty;
            matrix =
            [
                [cos, -sin, tx],
                [sin, cos, ty]
            ];
        }

        var correctionX = correctionXPixel;
        var correctionY = correctionYPixel;
        if (outputUnit.Equals("mm", StringComparison.OrdinalIgnoreCase))
        {
            correctionX *= pixelSize;
            correctionY *= pixelSize;
        }

        var output = new Dictionary<string, object>
        {
            { "CorrectionX", correctionX },
            { "CorrectionY", correctionY },
            { "CorrectionAngle", correctionAngle },
            { "TransformMatrix", matrix },
            { "TransformUnit", "Pixel" }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "CorrectionMode", "TranslationOnly");
        var validModes = new[] { "TranslationOnly", "TranslationRotation" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("CorrectionMode must be TranslationOnly or TranslationRotation");
        }

        var unit = GetStringParam(@operator, "OutputUnit", "Pixel");
        var validUnits = new[] { "Pixel", "mm" };
        if (!validUnits.Contains(unit, StringComparer.OrdinalIgnoreCase))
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

        if (!TryGetFiniteDoubleParameter(@operator, "MaxAllowedDistance", 0.0, out var maxAllowedDistance))
        {
            return ValidationResult.Invalid("MaxAllowedDistance must be a finite number greater than or equal to 0");
        }

        if (!double.IsFinite(maxAllowedDistance) || maxAllowedDistance < 0)
        {
            return ValidationResult.Invalid("MaxAllowedDistance must be a finite number greater than or equal to 0");
        }

        return ValidationResult.Valid();
    }

    private static bool TryResolveFiniteInputOrParameter(
        Dictionary<string, object>? inputs,
        Operator @operator,
        string key,
        double fallback,
        out double value,
        out string? error)
    {
        value = fallback;
        error = null;

        if (inputs != null && inputs.TryGetValue(key, out var inputRaw))
        {
            if (!TryConvertToFiniteDouble(inputRaw, out value))
            {
                error = $"{key} must be a finite number";
                return false;
            }

            return true;
        }

        var paramValue = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value;
        if (paramValue == null)
        {
            return true;
        }

        if (!TryConvertToFiniteDouble(paramValue, out value))
        {
            error = $"{key} must be a finite number";
            return false;
        }

        return true;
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

    private static bool TryConvertToFiniteDouble(object? raw, out double value)
    {
        value = 0;
        if (raw == null)
        {
            return false;
        }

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

    private static double NormalizeAngle(double angleDegrees)
    {
        var normalized = angleDegrees % 360.0;
        if (normalized >= 180.0)
        {
            normalized -= 360.0;
        }
        else if (normalized < -180.0)
        {
            normalized += 360.0;
        }

        return normalized;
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

