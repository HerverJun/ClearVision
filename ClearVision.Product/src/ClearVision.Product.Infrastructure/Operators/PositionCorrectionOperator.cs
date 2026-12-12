// PositionCorrectionOperator.cs
// ROI 位姿补偿算子
// 基于像素偏差对 ROI 坐标执行位姿补偿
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
    DisplayName = "ROI位姿补偿（像素）",
    Description = "根据参考点与基准点的像素偏差，对 ROI 坐标执行平移或平移旋转补偿并输出变换信息；作为物理世界补偿使用前需先完成标定。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "position",
    Keywords = new[] { "position correction", "roi offset", "translation", "rotation", "位置修正" },
    Version = "1.0.3"
)]
[AlgorithmInfo(
    Name = "像素空间 ROI 跟随位姿补偿",
    CoreApi = "围绕基准点 BasePoint 的二维刚性旋转平移变换 (2x3 仿射矩阵) + 整型像素坐标取整",
    ImplementationStrategy = "以建模基准点 BasePoint 为局部坐标系原点，计算输入 ROI 起点相对 BasePoint 的局部向量；在 Translation 模式下直接叠加 (ReferencePoint - BasePoint) 平移偏移，在 TranslationRotation 模式下先按角度差（ReferenceAngle - CurrentAngle）旋转局部向量再平移至当前帧 ReferencePoint，输出取整后的跟随坐标与 2x3 刚性矩阵。",
    TimeComplexity = "O(1)（常数级二维坐标变换）",
    TypicalLatency = "< 0.05 ms（纯标量几何运算）",
    SpaceComplexity = "O(1)（仅 2x3 矩阵与标量输出）",
    SuitableUseCases = new[]
    {
        "上游定位算子检出当前帧特征点后，驱动下游轴对齐裁剪/测量 ROI 起点跟随平移或旋转偏移。",
        "在像素坐标系内构造绕基准点旋转并平移至当前特征点的 2x3 刚性跟随变换矩阵。"
    },
    UnsuitableUseCases = new[]
    {
        "需要同时输出带旋转角度的斜矩形 ROI（SearchRegion 字典结构）供卡尺/测量算子消费的场景（应优先使用 ROI位姿变换 RoiTransform 算子）。",
        "未经相机与手眼标定的机械手物理坐标直接补偿。"
    },
    KnownLimitations = new[]
    {
        "注意角度定义：旋转角 Angle = NormalizeAngle(ReferenceAngle - CurrentAngle)，请确认示教角与当前实测角的绑定关系。",
        "CorrectedX 与 CorrectedY 会四舍五入为整数像素坐标，不保留亚像素小数位。"
    }
)]
[InputPort("ReferencePoint", "当前参考点", PortDataType.Point, IsRequired = true, Description = "当前帧定位到的目标参考点像素坐标（支持 Position、OpenCvSharp 点、含 X/Y 字典或 'x,y' 文本）。")]
[InputPort("BasePoint", "基准点", PortDataType.Point, IsRequired = true, Description = "模板示教阶段记录的基准特征点像素坐标，同时作为旋转补偿的旋转中心。")]
[InputPort("RoiX", "ROI起点X", PortDataType.Integer, IsRequired = false, Description = "示教阶段原始 ROI 左上角或锚点的 X 像素坐标，未连接时默认取 0。")]
[InputPort("RoiY", "ROI起点Y", PortDataType.Integer, IsRequired = false, Description = "示教阶段原始 ROI 左上角或锚点的 Y 像素坐标，未连接时默认取 0。")]
[OutputPort("CorrectedX", "补偿后X", PortDataType.Integer, Description = "经平移或平移旋转刚性补偿后四舍五入的 ROI X 像素坐标（单位：px）。")]
[OutputPort("CorrectedY", "补偿后Y", PortDataType.Integer, Description = "经平移或平移旋转刚性补偿后四舍五入的 ROI Y 像素坐标（单位：px）。")]
[OutputPort("OffsetX", "基准偏移X", PortDataType.Float, Description = "当前参考点相对基准点的纯平移 X 像素偏差（ReferencePoint.X - BasePoint.X，单位：px）。")]
[OutputPort("OffsetY", "基准偏移Y", PortDataType.Float, Description = "当前参考点相对基准点的纯平移 Y 像素偏差（ReferencePoint.Y - BasePoint.Y，单位：px）。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "实际应用的归一化旋转补偿角度（ReferenceAngle - CurrentAngle，单位：°，范围 [-180, 180)）。")]
[OutputPort("AppliedOffsetX", "实际应用偏移X", PortDataType.Float, Description = "含旋转效应后 ROI 坐标实际发生的 X 总位移量（精确浮点 CorrectedX - RoiX，单位：px）。")]
[OutputPort("AppliedOffsetY", "实际应用偏移Y", PortDataType.Float, Description = "含旋转效应后 ROI 坐标实际发生的 Y 总位移量（精确浮点 CorrectedY - RoiY，单位：px）。")]
[OutputPort("TransformMatrix", "变换矩阵", PortDataType.Any, Description = "从示教基准坐标系变换到当前参考坐标系的像素空间 2x3 刚性变换矩阵（double[2][3]）。")]
[OutputPort("RotationCenter", "旋转中心", PortDataType.Point, Description = "执行刚性旋转补偿所围绕的中心点像素坐标（即输入 BasePoint）。")]
[OutputPort("CompensationMode", "补偿模式", PortDataType.String, Description = "本次执行实际采用的位姿补偿模式标识字符串（Translation 或 TranslationRotation）。")]
[OperatorParam("CorrectionMode", "Correction Mode", "enum", DefaultValue = "Translation", Options = new[] { "Translation|仅平移", "TranslationRotation|平移加旋转" }, Description = "ROI 跟随补偿模式：Translation 仅叠加平移偏移，TranslationRotation 绕基准点旋转后再平移。")]
[OperatorParam("ReferenceAngle", "Reference Angle", "double", DefaultValue = 0.0, Min = -360.0, Max = 360.0, Description = "用于计算旋转差（ReferenceAngle - CurrentAngle）的目标角度参数（单位：°，-360~360）。")]
[OperatorParam("CurrentAngle", "Current Angle", "double", DefaultValue = 0.0, Min = -360.0, Max = 360.0, Description = "用于计算旋转差（ReferenceAngle - CurrentAngle）的起始角度参数（单位：°，可被 BaseAngle 输入覆盖）。")]
public class PositionCorrectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PositionCorrection;

    public PositionCorrectionOperator(ILogger<PositionCorrectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PositionCorrection requires ReferencePoint and BasePoint"));
        }

        if (!inputs.TryGetValue("ReferencePoint", out var referenceObj) || !TryParsePoint(referenceObj, out var referencePoint))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'ReferencePoint' is missing or invalid"));
        }

        if (!inputs.TryGetValue("BasePoint", out var baseObj) || !TryParsePoint(baseObj, out var basePoint))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'BasePoint' is missing or invalid"));
        }

        var correctionMode = GetStringParam(@operator, "CorrectionMode", "Translation");
        var referenceAngle = GetDoubleParam(@operator, "ReferenceAngle", 0.0, -360.0, 360.0);
        var roiX = GetInputOrParamDouble(inputs, @operator, "RoiX", 0.0);
        var roiY = GetInputOrParamDouble(inputs, @operator, "RoiY", 0.0);

        var offsetX = referencePoint.X - basePoint.X;
        var offsetY = referencePoint.Y - basePoint.Y;
        var correctedX = roiX + offsetX;
        var correctedY = roiY + offsetY;
        var angleDelta = 0.0;
        var transformMatrix = BuildTranslationMatrix(offsetX, offsetY);

        if (correctionMode.Equals("TranslationRotation", StringComparison.OrdinalIgnoreCase))
        {
            var currentAngle = GetInputOrParamDouble(inputs, @operator, "CurrentAngle", 0.0);
            if (inputs.TryGetValue("BaseAngle", out var baseAngleObj) && TryConvertToDouble(baseAngleObj, out var baseAngle))
            {
                currentAngle = baseAngle;
            }

            angleDelta = NormalizeAngle(referenceAngle - currentAngle);

            var rad = angleDelta * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);

            var localX = roiX - basePoint.X;
            var localY = roiY - basePoint.Y;
            var rotatedX = localX * cos - localY * sin;
            var rotatedY = localX * sin + localY * cos;

            correctedX = referencePoint.X + rotatedX;
            correctedY = referencePoint.Y + rotatedY;
            transformMatrix = BuildRigidTransformMatrix(basePoint, referencePoint, cos, sin);
        }

        var output = new Dictionary<string, object>
        {
            { "CorrectedX", (int)Math.Round(correctedX) },
            { "CorrectedY", (int)Math.Round(correctedY) },
            { "OffsetX", offsetX },
            { "OffsetY", offsetY },
            { "Angle", angleDelta },
            { "AppliedOffsetX", correctedX - roiX },
            { "AppliedOffsetY", correctedY - roiY },
            { "TransformMatrix", transformMatrix },
            { "RotationCenter", new Position(basePoint.X, basePoint.Y) },
            { "CompensationMode", correctionMode }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "CorrectionMode", "Translation");
        var validModes = new[] { "Translation", "TranslationRotation" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("CorrectionMode must be Translation or TranslationRotation");
        }

        return ValidationResult.Valid();
    }

    private static double GetInputOrParamDouble(Dictionary<string, object>? inputs, Operator @operator, string key, double fallback)
    {
        if (inputs != null && inputs.TryGetValue(key, out var raw) && TryConvertToDouble(raw, out var value))
        {
            return value;
        }

        return @operator.Parameters
            .FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value is { } paramValue &&
            TryConvertToDouble(paramValue, out var paramDouble)
            ? paramDouble
            : fallback;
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
                point = p;
                return true;
            case Point cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
            case Point2f cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
            case Point2d cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
        }

        if (obj is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var x) &&
            TryGetDouble(dict, "Y", out var y))
        {
            point = new Position(x, y);
            return true;
        }

        if (obj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);

            if (TryGetDouble(normalized, "X", out var parsedX) &&
                TryGetDouble(normalized, "Y", out var parsedY))
            {
                point = new Position(parsedX, parsedY);
                return true;
            }
        }

        var text = obj.ToString();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var stripped = text.Trim().Trim('(', ')', '[', ']');
            var parts = stripped.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 &&
                double.TryParse(parts[0], out var px) &&
                double.TryParse(parts[1], out var py))
            {
                point = new Position(px, py);
                return true;
            }
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return TryConvertToDouble(raw, out value);
    }

    private static bool TryConvertToDouble(object? raw, out double value)
    {
        value = 0;
        if (raw == null)
        {
            return false;
        }

        return raw switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => double.TryParse(raw.ToString(), out value)
        };
    }

    private static double[][] BuildTranslationMatrix(double offsetX, double offsetY)
    {
        return
        [
            [1.0, 0.0, offsetX],
            [0.0, 1.0, offsetY]
        ];
    }

    private static double[][] BuildRigidTransformMatrix(Position basePoint, Position referencePoint, double cos, double sin)
    {
        return
        [
            [cos, -sin, referencePoint.X - (cos * basePoint.X) + (sin * basePoint.Y)],
            [sin, cos, referencePoint.Y - (sin * basePoint.X) - (cos * basePoint.Y)]
        ];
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
}
