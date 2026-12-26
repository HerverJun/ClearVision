// PositionCorrectionCore.cs
// 零原生 OpenCV 依赖的 ROI 位姿补偿（像素）纯托管核心：
// 1. 严格 InvariantCulture + double.IsFinite 标量与多格式二维点解析（拒绝 bool/NaN/Infinity/残缺字典/区域性逗号小数）
// 2. Translation / TranslationRotation 双模式隔离：Translation 模式下彻底隔离隐藏角度参数与旋转输入
// 3. 静态 ValidateParameters 仅校验活跃不可覆盖参数，端口可覆盖的 RoiX/RoiY 回退延后至执行期未连端口时失败关闭
// 4. [-180°, 180°) 半开区间确定性差角折算（消除 +180° 越界与 -0.0 负零）与 double.SinCosPi 精确二维刚性矩阵构造
// 5. 双精度几何自洽校验与 CorrectedX/CorrectedY 整型四舍五入 Int32 溢出失败关闭保护

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PositionCorrectionMode
{
    Translation = 0,
    TranslationRotation = 1
}

internal readonly record struct PositionCorrectionComputation(
    PositionCorrectionMode Mode,
    string CanonicalCompensationMode,
    Position ReferencePoint,
    Position BasePoint,
    double RoiX,
    double RoiY,
    double ExactCorrectedX,
    double ExactCorrectedY,
    int CorrectedX,
    int CorrectedY,
    double OffsetX,
    double OffsetY,
    double Angle,
    double AppliedOffsetX,
    double AppliedOffsetY,
    double[][] TransformMatrix,
    Position RotationCenter);

internal static class PositionCorrectionCore
{
    public const string DefaultCorrectionMode = "Translation";
    public const string TranslationModeName = "Translation";
    public const string TranslationRotationModeName = "TranslationRotation";

    public const double DefaultReferenceAngle = 0.0;
    public const double DefaultCurrentAngle = 0.0;
    public const double MinAngleParameterDegrees = -360.0;
    public const double MaxAngleParameterDegrees = 360.0;
    public const double DefaultRoiCoordinate = 0.0;

    public const string CorrectionModeRequiredReasonCode = "POSITION_CORRECTION_MODE_REQUIRED";
    public const string RotationParamsOnlyInTranslationRotationReasonCode = "POSITION_CORRECTION_ANGLES_ONLY_IN_TRANSLATION_ROTATION";

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryResolveCorrectionMode(@operator, out var mode, out _, out var modeError))
        {
            return ValidationResult.Invalid(modeError);
        }

        // Translation 模式下 ReferenceAngle 与 CurrentAngle 处于隐藏/忽略态，严格跳过校验；
        // 同时 RoiX/RoiY 可由同名输入端口在运行期提供，静态校验绝不拦截任何端口可覆盖的回退项。
        if (mode == PositionCorrectionMode.Translation)
        {
            return ValidationResult.Valid();
        }

        if (!TryReadAngleParameter(@operator, "ReferenceAngle", DefaultReferenceAngle, out _, out var refAngleError))
        {
            return ValidationResult.Invalid(refAngleError);
        }

        // CurrentAngle 在运行期允许被调用方显式传入的 BaseAngle / CurrentAngle 动态输入覆盖；
        // 但其未绑定元数据声明输入端口（无 SatisfiedByInputPorts），当节点显式配置了非法静态 CurrentAngle 参数时予以拦截。
        if (!TryReadAngleParameter(@operator, "CurrentAngle", DefaultCurrentAngle, out _, out var curAngleError))
        {
            return ValidationResult.Invalid(curAngleError);
        }

        return ValidationResult.Valid();
    }

    public static bool TryCompute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PositionCorrectionComputation computation,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        computation = default;

        if (inputs is null)
        {
            return Fail("PositionCorrection requires ReferencePoint and BasePoint.", out error);
        }

        if (!TryGetExplicitInput(inputs, "ReferencePoint", out var rawReferencePoint))
        {
            return Fail("Input 'ReferencePoint' is missing or invalid.", out error);
        }

        if (!TryParsePoint(rawReferencePoint, "ReferencePoint", out var referencePoint, out var refPointError))
        {
            return Fail(refPointError, out error);
        }

        if (!TryGetExplicitInput(inputs, "BasePoint", out var rawBasePoint))
        {
            return Fail("Input 'BasePoint' is missing or invalid.", out error);
        }

        if (!TryParsePoint(rawBasePoint, "BasePoint", out var basePoint, out var basePointError))
        {
            return Fail(basePointError, out error);
        }

        if (!TryResolveCorrectionMode(@operator, out var mode, out var canonicalMode, out error))
        {
            return false;
        }

        if (!TryResolveInputOrFallbackCoordinate(inputs, @operator, "RoiX", DefaultRoiCoordinate, out var roiX, out error) ||
            !TryResolveInputOrFallbackCoordinate(inputs, @operator, "RoiY", DefaultRoiCoordinate, out var roiY, out error))
        {
            return false;
        }

        var offsetX = CanonicalZero(referencePoint.X - basePoint.X);
        var offsetY = CanonicalZero(referencePoint.Y - basePoint.Y);
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY))
        {
            return Fail("ReferencePoint and BasePoint offset overflowed finite double precision.", out error);
        }

        double exactCorrectedX;
        double exactCorrectedY;
        double angleDelta;
        double[][] transformMatrix;

        if (mode == PositionCorrectionMode.Translation)
        {
            angleDelta = 0.0;
            exactCorrectedX = CanonicalZero(roiX + offsetX);
            exactCorrectedY = CanonicalZero(roiY + offsetY);
            if (!double.IsFinite(exactCorrectedX) || !double.IsFinite(exactCorrectedY))
            {
                return Fail("Translated ROI coordinates overflowed finite double precision.", out error);
            }

            transformMatrix = BuildTranslationMatrix(offsetX, offsetY);
        }
        else
        {
            if (!TryResolveReferenceAngle(inputs, @operator, out var referenceAngle, out error) ||
                !TryResolveCurrentAngle(inputs, @operator, out var currentAngle, out error))
            {
                return false;
            }

            var rawAngleDelta = referenceAngle - currentAngle;
            if (!double.IsFinite(rawAngleDelta))
            {
                return Fail("Angle difference (ReferenceAngle - CurrentAngle) overflowed finite double precision.", out error);
            }

            angleDelta = NormalizeAngle(rawAngleDelta);
            var (rawSin, rawCos) = double.SinCosPi(angleDelta / 180.0);
            var cos = CanonicalZero(rawCos);
            var sin = CanonicalZero(rawSin);

            var localX = roiX - basePoint.X;
            var localY = roiY - basePoint.Y;
            if (!double.IsFinite(localX) || !double.IsFinite(localY))
            {
                return Fail("Local ROI vector relative to BasePoint overflowed finite double precision.", out error);
            }

            var rotatedX = (localX * cos) - (localY * sin);
            var rotatedY = (localX * sin) + (localY * cos);
            exactCorrectedX = CanonicalZero(referencePoint.X + rotatedX);
            exactCorrectedY = CanonicalZero(referencePoint.Y + rotatedY);
            if (!double.IsFinite(exactCorrectedX) || !double.IsFinite(exactCorrectedY))
            {
                return Fail("Rotated and translated ROI coordinates overflowed finite double precision.", out error);
            }

            if (!TryBuildRigidTransformMatrix(basePoint, referencePoint, cos, sin, out transformMatrix, out error))
            {
                return false;
            }
        }

        var appliedOffsetX = CanonicalZero(exactCorrectedX - roiX);
        var appliedOffsetY = CanonicalZero(exactCorrectedY - roiY);
        if (!double.IsFinite(appliedOffsetX) || !double.IsFinite(appliedOffsetY))
        {
            return Fail("Applied ROI offset overflowed finite double precision.", out error);
        }

        if (!TryRoundCoordinateToInt32(exactCorrectedX, "CorrectedX", out var correctedX, out error) ||
            !TryRoundCoordinateToInt32(exactCorrectedY, "CorrectedY", out var correctedY, out error))
        {
            return false;
        }

        computation = new PositionCorrectionComputation(
            mode,
            canonicalMode,
            referencePoint,
            basePoint,
            roiX,
            roiY,
            exactCorrectedX,
            exactCorrectedY,
            correctedX,
            correctedY,
            offsetX,
            offsetY,
            angleDelta,
            appliedOffsetX,
            appliedOffsetY,
            transformMatrix,
            new Position(basePoint.X, basePoint.Y));
        error = string.Empty;
        return true;
    }

    public static bool TryResolveCorrectionMode(
        Operator @operator,
        out PositionCorrectionMode mode,
        out string canonicalMode,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        mode = PositionCorrectionMode.Translation;
        canonicalMode = DefaultCorrectionMode;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "CorrectionMode", out var raw))
        {
            return true;
        }

        var text = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            PositionCorrectionMode typedMode => typedMode == PositionCorrectionMode.TranslationRotation
                ? TranslationRotationModeName
                : TranslationModeName,
            _ => null
        };

        if (string.IsNullOrEmpty(text))
        {
            return Fail("CorrectionMode must be Translation or TranslationRotation.", out error);
        }

        if (text.Equals(TranslationModeName, StringComparison.OrdinalIgnoreCase))
        {
            mode = PositionCorrectionMode.Translation;
            canonicalMode = TranslationModeName;
            return true;
        }

        if (text.Equals(TranslationRotationModeName, StringComparison.OrdinalIgnoreCase))
        {
            mode = PositionCorrectionMode.TranslationRotation;
            canonicalMode = TranslationRotationModeName;
            return true;
        }

        return Fail("CorrectionMode must be Translation or TranslationRotation.", out error);
    }

    public static bool TryParsePoint(object? raw, string sourceName, out Position point, out string error)
    {
        point = new Position(0.0, 0.0);
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{sourceName}' is missing or null.", out error);
        }

        switch (raw!)
        {
            case Position pos:
                if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(pos.X), CanonicalZero(pos.Y));
                return true;

            case Point cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;

            case Point2f cvPoint2F:
                if (!float.IsFinite(cvPoint2F.X) || !float.IsFinite(cvPoint2F.Y))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(cvPoint2F.X), CanonicalZero(cvPoint2F.Y));
                return true;

            case Point2d cvPoint2D:
                if (!double.IsFinite(cvPoint2D.X) || !double.IsFinite(cvPoint2D.Y))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(cvPoint2D.X), CanonicalZero(cvPoint2D.Y));
                return true;

            case Vector2 vec2:
                if (!float.IsFinite(vec2.X) || !float.IsFinite(vec2.Y))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(vec2.X), CanonicalZero(vec2.Y));
                return true;

            case (double tx, double ty):
                if (!double.IsFinite(tx) || !double.IsFinite(ty))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(tx), CanonicalZero(ty));
                return true;

            case (float fx, float fy):
                if (!float.IsFinite(fx) || !float.IsFinite(fy))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(fx), CanonicalZero(fy));
                return true;

            case (int ix, int iy):
                point = new Position(ix, iy);
                return true;

            case double[] { Length: 2 } da:
                if (!double.IsFinite(da[0]) || !double.IsFinite(da[1]))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(da[0]), CanonicalZero(da[1]));
                return true;

            case float[] { Length: 2 } fa:
                if (!float.IsFinite(fa[0]) || !float.IsFinite(fa[1]))
                {
                    return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
                }

                point = new Position(CanonicalZero(fa[0]), CanonicalZero(fa[1]));
                return true;

            case int[] { Length: 2 } ia:
                point = new Position(ia[0], ia[1]);
                return true;

            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParsePointJsonObject(jsonElement, sourceName, out point, out error),
                    JsonValueKind.Array => TryParsePointJsonArray(jsonElement, sourceName, out point, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), sourceName, out point, out error),
                    _ => Fail($"Input '{sourceName}' has an unsupported JSON point payload.", out error)
                };

            case string text:
                return TryParsePointString(text, sourceName, out point, out error);
        }

        if (TryExtractDictionaryCoordinates(raw!, sourceName, out point, out var isDictionary, out error))
        {
            return true;
        }

        if (isDictionary)
        {
            return false;
        }

        return Fail($"Input '{sourceName}' is invalid and cannot be parsed as a 2D point.", out error);
    }

    public static bool TryParseFiniteDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw!)
        {
            case double d when double.IsFinite(d):
                value = CanonicalZero(d);
                return true;
            case float f when float.IsFinite(f):
                value = CanonicalZero(f);
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s16:
                value = s16;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case byte u8:
                value = u8;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                var converted = (double)dec;
                if (!double.IsFinite(converted))
                {
                    return false;
                }

                value = CanonicalZero(converted);
                return true;
            case bool:
                return false;
            case string str:
                return TryParseInvariantDoubleString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) && double.IsFinite(jd):
                value = CanonicalZero(jd);
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseInvariantDoubleString(je.GetString(), out value);
            default:
                return false;
        }
    }

    public static double NormalizeAngle(double angleDegrees)
    {
        if (!double.IsFinite(angleDegrees))
        {
            throw new ArgumentOutOfRangeException(nameof(angleDegrees), angleDegrees, "Angle must be a finite number.");
        }

        var normalized = angleDegrees % 360.0;
        if (normalized >= 180.0)
        {
            normalized -= 360.0;
        }
        else if (normalized < -180.0)
        {
            normalized += 360.0;
        }

        // 防御极端边界浮点舍入（例如 BitDecrement(-180) + 360 或 +180 边界）并消除 -0.0
        if (normalized >= 180.0 || normalized < -180.0 || normalized == -180.0)
        {
            normalized = -180.0;
        }
        else if (normalized == 0.0)
        {
            normalized = 0.0;
        }

        return normalized;
    }

    public static bool TryRoundCoordinateToInt32(
        double coordinate,
        string portName,
        out int roundedInt,
        out string error)
    {
        roundedInt = 0;
        if (!double.IsFinite(coordinate))
        {
            return Fail($"Computed '{portName}' coordinate is non-finite.", out error);
        }

        var rounded = Math.Round(coordinate, MidpointRounding.ToEven);
        if (!double.IsFinite(rounded) || rounded < int.MinValue || rounded > int.MaxValue)
        {
            return Fail(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Computed '{portName}' pixel coordinate ({coordinate:G17}) exceeds Int32 range [{int.MinValue}, {int.MaxValue}]."),
                out error);
        }

        roundedInt = (int)rounded;
        error = string.Empty;
        return true;
    }

    public static double[][] BuildTranslationMatrix(double offsetX, double offsetY) =>
    [
        [1.0, 0.0, CanonicalZero(offsetX)],
        [0.0, 1.0, CanonicalZero(offsetY)]
    ];

    public static bool TryBuildRigidTransformMatrix(
        Position basePoint,
        Position referencePoint,
        double cos,
        double sin,
        out double[][] matrix,
        out string error)
    {
        var tx = CanonicalZero(referencePoint.X - (cos * basePoint.X) + (sin * basePoint.Y));
        var ty = CanonicalZero(referencePoint.Y - (sin * basePoint.X) - (cos * basePoint.Y));
        if (!double.IsFinite(cos) || !double.IsFinite(sin) || !double.IsFinite(tx) || !double.IsFinite(ty))
        {
            matrix = [];
            return Fail("Rigid 2x3 transform matrix overflowed finite double precision.", out error);
        }

        matrix =
        [
            [CanonicalZero(cos), CanonicalZero(-sin), tx],
            [CanonicalZero(sin), CanonicalZero(cos), ty]
        ];
        error = string.Empty;
        return true;
    }

    private static bool TryReadAngleParameter(
        Operator @operator,
        string parameterName,
        double defaultValue,
        out double angleDegrees,
        out string error)
    {
        angleDegrees = defaultValue;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, parameterName, out var raw))
        {
            return true;
        }

        if (!TryParseFiniteDouble(raw, out var parsed))
        {
            return Fail($"Parameter '{parameterName}' must be a valid finite InvariantCulture number.", out error);
        }

        if (parsed < MinAngleParameterDegrees || parsed > MaxAngleParameterDegrees)
        {
            return Fail(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Parameter '{parameterName}' must be within [{MinAngleParameterDegrees:F1}, {MaxAngleParameterDegrees:F1}] degrees."),
                out error);
        }

        angleDegrees = CanonicalZero(parsed);
        return true;
    }

    private static bool TryResolveReferenceAngle(
        IReadOnlyDictionary<string, object> inputs,
        Operator @operator,
        out double referenceAngle,
        out string error)
    {
        referenceAngle = DefaultReferenceAngle;

        if (TryGetExplicitInput(inputs, "ReferenceAngle", out var rawReferenceAngleInput))
        {
            if (!TryParseFiniteDouble(rawReferenceAngleInput, out referenceAngle))
            {
                return Fail("Input 'ReferenceAngle' must be a valid finite InvariantCulture number.", out error);
            }

            error = string.Empty;
            return true;
        }

        return TryReadAngleParameter(@operator, "ReferenceAngle", DefaultReferenceAngle, out referenceAngle, out error);
    }

    private static bool TryResolveCurrentAngle(
        IReadOnlyDictionary<string, object> inputs,
        Operator @operator,
        out double currentAngle,
        out string error)
    {
        currentAngle = DefaultCurrentAngle;

        // 优先级 1：显式 BaseAngle 动态输入（激活时严格校验，彻底隔离低优先级 CurrentAngle 输入与静态参数）
        if (TryGetExplicitInput(inputs, "BaseAngle", out var rawBaseAngle))
        {
            if (!TryParseFiniteDouble(rawBaseAngle, out currentAngle))
            {
                return Fail("Input 'BaseAngle' must be a valid finite InvariantCulture number.", out error);
            }

            error = string.Empty;
            return true;
        }

        // 优先级 2：显式 CurrentAngle 动态输入（激活时严格校验，彻底隔离静态 CurrentAngle 参数）
        if (TryGetExplicitInput(inputs, "CurrentAngle", out var rawCurrentAngleInput))
        {
            if (!TryParseFiniteDouble(rawCurrentAngleInput, out currentAngle))
            {
                return Fail("Input 'CurrentAngle' must be a valid finite InvariantCulture number.", out error);
            }

            error = string.Empty;
            return true;
        }

        // 优先级 3：节点静态 CurrentAngle 参数
        return TryReadAngleParameter(@operator, "CurrentAngle", DefaultCurrentAngle, out currentAngle, out error);
    }

    private static bool TryResolveInputOrFallbackCoordinate(
        IReadOnlyDictionary<string, object> inputs,
        Operator @operator,
        string key,
        double fallback,
        out double coordinate,
        out string error)
    {
        coordinate = fallback;

        // 输入端口提供键值时严格失败关闭，绝不静默吞错回退到节点参数或 0.0
        if (TryGetExplicitInput(inputs, key, out var rawInput))
        {
            if (!TryParseFiniteDouble(rawInput, out coordinate))
            {
                return Fail($"Input '{key}' must be a valid finite InvariantCulture number.", out error);
            }

            error = string.Empty;
            return true;
        }

        if (HasExplicitParameterValue(@operator, key, out var rawParam))
        {
            if (!TryParseFiniteDouble(rawParam, out coordinate))
            {
                return Fail($"Parameter '{key}' must be a valid finite InvariantCulture number.", out error);
            }

            error = string.Empty;
            return true;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryParsePointJsonObject(
        JsonElement element,
        string sourceName,
        out Position point,
        out string error)
    {
        point = new Position(0.0, 0.0);
        bool hasX = false, hasY = false;
        double x = 0.0, y = 0.0;

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                if (hasX)
                {
                    return Fail($"Input '{sourceName}' JSON object contains duplicate 'X' keys.", out error);
                }

                if (!TryParseFiniteDouble(prop.Value, out x))
                {
                    return Fail($"Input '{sourceName}' JSON field 'X' must be a finite number.", out error);
                }

                hasX = true;
            }
            else if (prop.Name.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                if (hasY)
                {
                    return Fail($"Input '{sourceName}' JSON object contains duplicate 'Y' keys.", out error);
                }

                if (!TryParseFiniteDouble(prop.Value, out y))
                {
                    return Fail($"Input '{sourceName}' JSON field 'Y' must be a finite number.", out error);
                }

                hasY = true;
            }
        }

        if (!hasX || !hasY)
        {
            return Fail($"Input '{sourceName}' JSON object must contain both 'X' and 'Y' fields.", out error);
        }

        point = new Position(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointJsonArray(
        JsonElement element,
        string sourceName,
        out Position point,
        out string error)
    {
        point = new Position(0.0, 0.0);
        if (element.GetArrayLength() != 2)
        {
            return Fail($"Input '{sourceName}' JSON point array must contain exactly 2 elements.", out error);
        }

        using var enumerator = element.EnumerateArray();
        enumerator.MoveNext();
        var first = enumerator.Current;
        enumerator.MoveNext();
        var second = enumerator.Current;

        if (!TryParseFiniteDouble(first, out var x) || !TryParseFiniteDouble(second, out var y))
        {
            return Fail($"Input '{sourceName}' JSON point array elements must be finite numbers.", out error);
        }

        point = new Position(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(
        string? rawText,
        string sourceName,
        out Position point,
        out string error)
    {
        point = new Position(0.0, 0.0);
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return Fail($"Input '{sourceName}' coordinate text is empty.", out error);
        }

        var trimmed = rawText.AsSpan().Trim();
        if (trimmed.Length >= 2)
        {
            var first = trimmed[0];
            var last = trimmed[^1];
            if ((first == '(' && last == ')') || (first == '[' && last == ']'))
            {
                trimmed = trimmed[1..^1].Trim();
            }
            else if (first is '(' or '[' || last is ')' or ']')
            {
                return Fail($"Input '{sourceName}' coordinate text has mismatched brackets.", out error);
            }
        }

        var body = trimmed.ToString();
        if (body.IndexOfAny(['(', ')', '[', ']']) >= 0)
        {
            return Fail($"Input '{sourceName}' coordinate text contains unexpected brackets.", out error);
        }

        var parts = body.Split(',');
        if (parts.Length != 2 ||
            !TryParseInvariantDoubleString(parts[0], out var x) ||
            !TryParseInvariantDoubleString(parts[1], out var y))
        {
            return Fail($"Input '{sourceName}' coordinate text must contain two finite InvariantCulture comma-separated numbers.", out error);
        }

        point = new Position(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryExtractDictionaryCoordinates(
        object raw,
        string sourceName,
        out Position point,
        out bool isDictionary,
        out string error)
    {
        point = new Position(0.0, 0.0);
        error = string.Empty;
        isDictionary = false;

        bool hasX = false, hasY = false;
        object? rawX = null, rawY = null;

        if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            isDictionary = true;
            foreach (var kvp in typedPairs)
            {
                if (!AccumulatePointEntry(kvp.Key, kvp.Value, sourceName, ref hasX, ref rawX, ref hasY, ref rawY, out error))
                {
                    return false;
                }
            }
        }
        else if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            isDictionary = true;
            foreach (var kvp in nullablePairs)
            {
                if (!AccumulatePointEntry(kvp.Key, kvp.Value, sourceName, ref hasX, ref rawX, ref hasY, ref rawY, out error))
                {
                    return false;
                }
            }
        }
        else if (raw is IDictionary legacyDict)
        {
            isDictionary = true;
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key as string ?? Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (!AccumulatePointEntry(key, entry.Value, sourceName, ref hasX, ref rawX, ref hasY, ref rawY, out error))
                {
                    return false;
                }
            }
        }
        else
        {
            return false;
        }

        if (!hasX || !hasY)
        {
            return Fail($"Input '{sourceName}' dictionary must contain both 'X' and 'Y' fields.", out error);
        }

        if (!TryParseFiniteDouble(rawX, out var x) || !TryParseFiniteDouble(rawY, out var y))
        {
            return Fail($"Input '{sourceName}' dictionary 'X' and 'Y' fields must be non-null finite numbers.", out error);
        }

        point = new Position(x, y);
        return true;
    }

    private static bool AccumulatePointEntry(
        string? key,
        object? value,
        string sourceName,
        ref bool hasX,
        ref object? rawX,
        ref bool hasY,
        ref object? rawY,
        out string error)
    {
        error = string.Empty;
        if (string.IsNullOrEmpty(key))
        {
            return true;
        }

        if (key.Equals("X", StringComparison.OrdinalIgnoreCase))
        {
            if (hasX)
            {
                return Fail($"Input '{sourceName}' dictionary contains duplicate 'X' keys.", out error);
            }

            hasX = true;
            rawX = value;
            return true;
        }

        if (key.Equals("Y", StringComparison.OrdinalIgnoreCase))
        {
            if (hasY)
            {
                return Fail($"Input '{sourceName}' dictionary contains duplicate 'Y' keys.", out error);
            }

            hasY = true;
            rawY = value;
            return true;
        }

        return true;
    }

    private static bool TryGetExplicitInput(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out object? rawValue)
    {
        rawValue = null;
        if (inputs is null)
        {
            return false;
        }

        if (inputs.TryGetValue(portName, out rawValue))
        {
            return true;
        }

        foreach (var kvp in inputs)
        {
            if (kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                rawValue = kvp.Value;
                return true;
            }
        }

        return false;
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }

    private static bool TryParseInvariantDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // 严禁包含 NumberStyles.AllowThousands，防止 "12,345"（德语/土耳其语逗号小数）在 InvariantCulture 下被误解析为 12345.0
        if (!double.TryParse(text.AsSpan().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
            !double.IsFinite(parsed))
        {
            return false;
        }

        value = CanonicalZero(parsed);
        return true;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double CanonicalZero(double value) =>
        value == 0.0 ? 0.0 : value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
