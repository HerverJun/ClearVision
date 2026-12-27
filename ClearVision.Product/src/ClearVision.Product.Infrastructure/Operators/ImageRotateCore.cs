// ImageRotateCore.cs
// 零 OpenCV 依赖的图像旋转纯托管核心与 28 变体图像输入契约提供器

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal sealed record ImageRotateParameters(
    double AngleDegrees,
    int CenterX,
    int CenterY,
    double Scale,
    bool AutoResize);

internal sealed record ImageRotateAffinePlan(
    int SourceWidth,
    int SourceHeight,
    double CenterX,
    double CenterY,
    double NormalizedAngleDegrees,
    double CosTheta,
    double SinTheta,
    double Scale,
    bool AutoResize,
    int TargetWidth,
    int TargetHeight,
    double[,] Matrix);

internal static class ImageRotateCore
{
    public const string InputPortImage = "Image";
    public const string OutputPortImage = "Image";

    public const double DefaultAngle = 0.0;
    public const double MinAngle = -360.0;
    public const double MaxAngle = 360.0;

    public const int DefaultCenter = -1;
    public const int MinExplicitCenter = -100000;
    public const int MaxExplicitCenter = 100000;

    public const double DefaultScale = 1.0;
    public const double MinScale = 0.1;
    public const double MaxScale = 10.0;

    public const bool DefaultAutoResize = true;

    public const int MaxOutputDimension = 32768;
    public const long MaxTotalPixels = 268_435_456L;

    private const double RightAngleSnapToleranceDegrees = 1e-12;
    private const double CanvasIntegerSnapTolerance = 1e-9;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out ImageRotateParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;
        error = string.Empty;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Angle", DefaultAngle, out var angle, out var angleError))
        {
            error = angleError;
            return false;
        }

        if (angle < MinAngle || angle > MaxAngle)
        {
            error = $"旋转角度必须在 {MinAngle} 到 {MaxAngle} 之间。";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "CenterX", DefaultCenter, out var centerX, out var cxError))
        {
            error = cxError;
            return false;
        }

        if (centerX != DefaultCenter && (centerX < MinExplicitCenter || centerX > MaxExplicitCenter))
        {
            error = $"CenterX 必须在 {MinExplicitCenter} 到 {MaxExplicitCenter} 之间（或设为 -1 使用图像中心）。";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "CenterY", DefaultCenter, out var centerY, out var cyError))
        {
            error = cyError;
            return false;
        }

        if (centerY != DefaultCenter && (centerY < MinExplicitCenter || centerY > MaxExplicitCenter))
        {
            error = $"CenterY 必须在 {MinExplicitCenter} 到 {MaxExplicitCenter} 之间（或设为 -1 使用图像中心）。";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Scale", DefaultScale, out var scale, out var scaleError))
        {
            error = scaleError;
            return false;
        }

        if (scale <= 0.0)
        {
            error = "缩放比例必须大于 0。";
            return false;
        }

        if (scale < MinScale || scale > MaxScale)
        {
            error = $"缩放比例必须在 {MinScale} 到 {MaxScale} 之间。";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "AutoResize", DefaultAutoResize, out var autoResize, out var arError))
        {
            error = arError;
            return false;
        }

        parameters = new ImageRotateParameters(angle, centerX, centerY, scale, autoResize);
        return true;
    }

    /// <summary>
    /// 将任意有限角度归一化至 (-180, 180] 并对 k*90° 倍数返回精确三角函数值，消除 cos(90°)/sin(180°) 浮点残差。
    /// </summary>
    public static (double NormalizedAngleDegrees, double CosTheta, double SinTheta) ComputeExactRotationTrig(double angleDegrees)
    {
        if (!double.IsFinite(angleDegrees))
        {
            throw new ArgumentOutOfRangeException(nameof(angleDegrees), "旋转角度必须为有限浮点数。");
        }

        var normalized = angleDegrees % 360.0;
        if (normalized <= -180.0)
        {
            normalized += 360.0;
        }
        else if (normalized > 180.0)
        {
            normalized -= 360.0;
        }

        if (Math.Abs(normalized) <= RightAngleSnapToleranceDegrees)
        {
            return (0.0, 1.0, 0.0);
        }

        if (Math.Abs(normalized - 90.0) <= RightAngleSnapToleranceDegrees)
        {
            return (90.0, 0.0, 1.0);
        }

        if (Math.Abs(normalized + 90.0) <= RightAngleSnapToleranceDegrees)
        {
            return (-90.0, 0.0, -1.0);
        }

        if (Math.Abs(Math.Abs(normalized) - 180.0) <= RightAngleSnapToleranceDegrees)
        {
            return (180.0, -1.0, 0.0);
        }

        var radians = normalized * Math.PI / 180.0;
        return (normalized, Math.Cos(radians), Math.Sin(radians));
    }

    /// <summary>
    /// 按 OpenCV Cv2.GetRotationMatrix2D 定义生成双精度 2×3 仿射矩阵，并按 AutoResize 策略计算目标画布与平移补偿。
    /// </summary>
    public static bool TryBuildPlan(
        int sourceWidth,
        int sourceHeight,
        ImageRotateParameters parameters,
        out ImageRotateAffinePlan plan,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        plan = null!;
        error = string.Empty;

        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            error = $"源图像尺寸无效：{sourceWidth}×{sourceHeight}。";
            return false;
        }

        if (!double.IsFinite(parameters.AngleDegrees))
        {
            error = "旋转角度必须为有限浮点数。";
            return false;
        }

        if (!double.IsFinite(parameters.Scale) || parameters.Scale <= 0.0)
        {
            error = "缩放比例必须为大于 0 的有限浮点数。";
            return false;
        }

        var cx = parameters.CenterX == DefaultCenter ? (sourceWidth - 1) / 2.0 : parameters.CenterX;
        var cy = parameters.CenterY == DefaultCenter ? (sourceHeight - 1) / 2.0 : parameters.CenterY;

        var (normalizedAngle, cos, sin) = ComputeExactRotationTrig(parameters.AngleDegrees);
        var alpha = parameters.Scale * cos;
        var beta = parameters.Scale * sin;

        var matrix = new double[2, 3];
        matrix[0, 0] = alpha;
        matrix[0, 1] = beta;
        matrix[0, 2] = (1.0 - alpha) * cx - beta * cy;
        matrix[1, 0] = -beta;
        matrix[1, 1] = alpha;
        matrix[1, 2] = beta * cx + (1.0 - alpha) * cy;

        int targetWidth;
        int targetHeight;

        if (parameters.AutoResize)
        {
            var absCos = Math.Abs(cos);
            var absSin = Math.Abs(sin);
            var spanX = parameters.Scale * (sourceWidth * absCos + sourceHeight * absSin);
            var spanY = parameters.Scale * (sourceWidth * absSin + sourceHeight * absCos);

            if (!TryComputeSafeDimension(spanX, out targetWidth, out error) ||
                !TryComputeSafeDimension(spanY, out targetHeight, out error))
            {
                return false;
            }

            if ((long)targetWidth * targetHeight > MaxTotalPixels)
            {
                error = $"输出图像总像素数 {targetWidth}×{targetHeight} 超过安全上限 {MaxTotalPixels}。";
                return false;
            }

            // 变换四个源图像像素中心角点 [0, W-1] × [0, H-1]，按目标像素中心网格 [0, targetW-1] × [0, targetH-1] 做居中平移补偿，
            // 确保 90°/-90°/180° 旋转严丝合缝、无 1px 偏移与纯黑伪边，且支持偏心旋转中心。
            ComputeCornerBounds(sourceWidth, sourceHeight, matrix, out var minX, out var minY);
            var centerSpanX = parameters.Scale * ((sourceWidth - 1) * absCos + (sourceHeight - 1) * absSin);
            var centerSpanY = parameters.Scale * ((sourceWidth - 1) * absSin + (sourceHeight - 1) * absCos);
            matrix[0, 2] += -minX + ((targetWidth - 1) - centerSpanX) / 2.0;
            matrix[1, 2] += -minY + ((targetHeight - 1) - centerSpanY) / 2.0;
        }
        else
        {
            targetWidth = sourceWidth;
            targetHeight = sourceHeight;

            if (targetWidth > MaxOutputDimension || targetHeight > MaxOutputDimension ||
                (long)targetWidth * targetHeight > MaxTotalPixels)
            {
                error = $"输出图像尺寸 {targetWidth}×{targetHeight} 超过安全上限。";
                return false;
            }
        }

        if (!AllMatrixEntriesFinite(matrix))
        {
            error = "仿射变换矩阵包含非有限值（NaN 或 Infinity）。";
            return false;
        }

        plan = new ImageRotateAffinePlan(
            sourceWidth,
            sourceHeight,
            cx,
            cy,
            normalizedAngle,
            cos,
            sin,
            parameters.Scale,
            parameters.AutoResize,
            targetWidth,
            targetHeight,
            matrix);
        return true;
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        return raw switch
        {
            null or bool => false,
            double d => AssignFiniteDouble(d, out value),
            float f => AssignFiniteDouble(f, out value),
            int i => AssignFiniteDouble(i, out value),
            long l => AssignFiniteDouble(l, out value),
            decimal m => AssignFiniteDouble((double)m, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) => AssignFiniteDouble(jd, out value),
            JsonElement { ValueKind: JsonValueKind.String } je => TryParseInvariantDoubleString(je.GetString(), out value),
            string str => TryParseInvariantDoubleString(str, out value),
            sbyte or byte or short or ushort or uint or ulong =>
                TryParseInvariantDoubleString(Convert.ToString(raw, CultureInfo.InvariantCulture), out value),
            _ => false
        };
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        return raw switch
        {
            null or bool => false,
            int i => AssignInt(i, out value),
            short s => AssignInt(s, out value),
            ushort us => AssignInt(us, out value),
            byte b => AssignInt(b, out value),
            sbyte sb => AssignInt(sb, out value),
            long l when l >= int.MinValue && l <= int.MaxValue => AssignInt((int)l, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je => je.TryGetInt32(out value),
            JsonElement { ValueKind: JsonValueKind.String } je =>
                int.TryParse(je.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value),
            string str =>
                int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    public static bool TryParseStrictBool(object? raw, out bool value)
    {
        value = false;
        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseBoolString(je.GetString(), out value);
            case string str:
                return TryParseBoolString(str, out value);
            default:
                return false;
        }
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        error = string.Empty;
        if (@operator.Parameters is null || @operator.Parameters.Count == 0)
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (param is null || string.IsNullOrWhiteSpace(param.Name))
            {
                continue;
            }

            if (!seen.Add(param.Name))
            {
                error = $"检测到重复参数定义：'{param.Name}'。";
                return false;
            }
        }

        return true;
    }

    private static object? FindRawParameterValue(Operator @operator, string name, out bool found)
    {
        found = false;
        if (@operator.Parameters is null)
        {
            return null;
        }

        foreach (var param in @operator.Parameters)
        {
            if (param is not null && string.Equals(param.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                return param.Value;
            }
        }

        return null;
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string name,
        double defaultValue,
        out double value,
        out string error)
    {
        error = string.Empty;
        var raw = FindRawParameterValue(@operator, name, out var found);
        if (!found || raw is null)
        {
            value = defaultValue;
            return true;
        }

        if (!TryParseStrictDouble(raw, out value))
        {
            error = $"参数 '{name}' 必须为合法的有限浮点数（InvariantCulture，禁止千分位与布尔值）。";
            return false;
        }

        return true;
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string name,
        int defaultValue,
        out int value,
        out string error)
    {
        error = string.Empty;
        var raw = FindRawParameterValue(@operator, name, out var found);
        if (!found || raw is null)
        {
            value = defaultValue;
            return true;
        }

        if (!TryParseStrictInt(raw, out value))
        {
            error = $"参数 '{name}' 必须为合法的整数（InvariantCulture，禁止千分位与布尔值）。";
            return false;
        }

        return true;
    }

    private static bool TryReadStrictBoolParam(
        Operator @operator,
        string name,
        bool defaultValue,
        out bool value,
        out string error)
    {
        error = string.Empty;
        var raw = FindRawParameterValue(@operator, name, out var found);
        if (!found || raw is null)
        {
            value = defaultValue;
            return true;
        }

        if (!TryParseStrictBool(raw, out value))
        {
            error = $"参数 '{name}' 必须为合法的布尔值（true/false）。";
            return false;
        }

        return true;
    }

    private static bool TryComputeSafeDimension(double rawSpan, out int dimension, out string error)
    {
        dimension = 0;
        error = string.Empty;

        if (!double.IsFinite(rawSpan) || rawSpan <= 0.0)
        {
            error = $"计算得到的输出画布尺寸无效：{rawSpan}。";
            return false;
        }

        var rounded = Math.Round(rawSpan);
        var effective = Math.Abs(rawSpan - rounded) <= CanvasIntegerSnapTolerance
            ? rounded
            : Math.Ceiling(rawSpan);

        if (effective < 1.0)
        {
            effective = 1.0;
        }

        if (effective > MaxOutputDimension)
        {
            error = $"输出画布单边尺寸 {effective} 超过安全上限 {MaxOutputDimension}。";
            return false;
        }

        dimension = (int)effective;
        return true;
    }

    private static void ComputeCornerBounds(
        int width,
        int height,
        double[,] m,
        out double minX,
        out double minY)
    {
        var maxX = Math.Max(0, width - 1);
        var maxY = Math.Max(0, height - 1);
        double[] xs = [0.0, maxX, maxX, 0.0];
        double[] ys = [0.0, 0.0, maxY, maxY];

        minX = double.PositiveInfinity;
        minY = double.PositiveInfinity;
        for (var i = 0; i < 4; i++)
        {
            var tx = m[0, 0] * xs[i] + m[0, 1] * ys[i] + m[0, 2];
            var ty = m[1, 0] * xs[i] + m[1, 1] * ys[i] + m[1, 2];
            if (tx < minX) minX = tx;
            if (ty < minY) minY = ty;
        }
    }

    private static bool AllMatrixEntriesFinite(double[,] matrix)
    {
        for (var r = 0; r < 2; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                if (!double.IsFinite(matrix[r, c]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool AssignFiniteDouble(double candidate, out double value)
    {
        value = candidate;
        return double.IsFinite(candidate);
    }

    private static bool AssignInt(int candidate, out int value)
    {
        value = candidate;
        return true;
    }

    private static bool TryParseInvariantDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        const NumberStyles styles = NumberStyles.Float; // 不含 AllowThousands
        return double.TryParse(trimmed, styles, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static bool TryParseBoolString(string? text, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        return false;
    }
}

public sealed class ImageRotateImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllDepths = ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];
    private static readonly int[] RejectedChannels = [2];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);

        // 15 Allowed variants: (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) x (C1, C3, C4)
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Cv2.WarpAffine resamples 1/3/4-channel images natively while preserving depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain; out-of-bounds pixels fill with constant zero.",
            "E2_EXECUTABLE_PROBE",
            "IMAGE_NONFINITE_INPUT",
            depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        // 6 Rejected depth variants: (CV_8S, CV_32S) x (C1, C3, C4)
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            AdmittedChannels,
            "Cv2.WarpAffine linear interpolation does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        // 7 Rejected channel variants: all 7 depths x C2
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AllDepths,
            RejectedChannels,
            "ImageRotate does not admit 2-channel images.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits native OpenCvSharp WarpAffine depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels; rejects CV_8S, CV_32S and C2.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling.",
            variants,
            "RejectNonFiniteForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
