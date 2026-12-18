// PointCorrectionCore.cs
// 零原生 OpenCV 运行时依赖的点位刚性补偿纯托管核心：
// 1. 严格 InvariantCulture + NumberStyles.Float + double.IsFinite 解析（拒绝 bool、NaN/Infinity、千分位逗号区域陷阱与残缺字典）
// 2. 支持四种旋转中心运动学模型（Origin / DetectedPoint / ReferencePoint / Custom），统一局部平台补偿量与全局 2x3 像素齐次刚体矩阵
// 3. 严格 IEEE-754 [-180°, 180°) 半开区间差角归一化（修复极小负角/临界角舍入越界，保留 -180°，折叠 +180° -> -180°，消除 -0.0）
// 4. 条件参数物理隔离（Pixel 模式隔离 PixelSize；TranslationOnly 隔离旋转中心；Custom 端口激活隔离静态坐标；静态校验不拦截 SatisfiedByInputPorts）
// 5. 可选批量点集（TargetPoints -> CorrectedPoints）以 DetectedPoint 为局部锚点执行 R*(p - det) + ref，消除大坐标灾难性相消

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PointCorrectionMode
{
    TranslationOnly = 0,
    TranslationRotation = 1
}

internal enum PointCorrectionOutputUnit
{
    Pixel = 0,
    Millimeter = 1
}

internal enum PointCorrectionPivotMode
{
    Origin = 0,
    DetectedPoint = 1,
    ReferencePoint = 2,
    Custom = 3
}

internal enum PointCorrectionPivotSource
{
    NotApplicable = 0,
    Origin = 1,
    DetectedPoint = 2,
    ReferencePoint = 3,
    CustomParameters = 4,
    CustomInputPort = 5
}

internal readonly record struct PointCorrectionPoint2D(double X, double Y)
{
    public Position ToPosition() => new(X, Y);

    public static PointCorrectionPoint2D FromPosition(Position position) => new(position.X, position.Y);
}

internal readonly record struct PointCorrectionResult(
    PointCorrectionMode Mode,
    PointCorrectionOutputUnit OutputUnit,
    PointCorrectionPivotMode PivotMode,
    PointCorrectionPivotSource PivotSource,
    PointCorrectionPoint2D DetectedPoint,
    PointCorrectionPoint2D ReferencePoint,
    PointCorrectionPoint2D EffectiveRotationCenter,
    double PixelDistance,
    double DistanceInOutputUnit,
    double CorrectionXPixel,
    double CorrectionYPixel,
    double CorrectionX,
    double CorrectionY,
    double CorrectionAngle,
    double[][] TransformMatrix,
    string TransformUnit,
    List<Position> CorrectedPoints);

internal static class PointCorrectionCore
{
    public const string DefaultCorrectionMode = "TranslationOnly";
    public const string TranslationOnlyModeName = "TranslationOnly";
    public const string TranslationRotationModeName = "TranslationRotation";

    public const string DefaultOutputUnit = "Pixel";
    public const string PixelUnitName = "Pixel";
    public const string MillimeterUnitName = "mm";

    public const double DefaultPixelSize = 1.0;
    public const double MinPixelSize = 1E-09;
    public const double MaxPixelSize = 1000000.0;

    public const double DefaultMaxAllowedDistance = 0.0;
    public const double MinMaxAllowedDistance = 0.0;
    public const double MaxMaxAllowedDistance = 1000000.0;

    public const string DefaultRotationCenterMode = "Origin";
    public const string OriginPivotName = "Origin";
    public const string DetectedPointPivotName = "DetectedPoint";
    public const string ReferencePointPivotName = "ReferencePoint";
    public const string CustomPivotName = "Custom";

    public const double DefaultRotationCenterCoordinate = 0.0;
    public const double MinRotationCenterCoordinate = -1000000000.0;
    public const double MaxRotationCenterCoordinate = 1000000000.0;
    public const double DefaultAngleDegrees = 0.0;

    public const string CorrectionModeRequiredReasonCode = "POINT_CORRECTION_MODE_REQUIRED";
    public const string OutputUnitRequiredReasonCode = "POINT_CORRECTION_OUTPUT_UNIT_REQUIRED";
    public const string PixelSizeOnlyInMillimeterReasonCode = "POINT_CORRECTION_PIXEL_SIZE_ONLY_IN_MM";
    public const string RotationCenterModeOnlyInRotationReasonCode = "POINT_CORRECTION_PIVOT_ONLY_IN_TRANSLATION_ROTATION";
    public const string CustomRotationCenterRuleReasonCode = "POINT_CORRECTION_CUSTOM_PIVOT_COORDINATES";

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryResolveCorrectionMode(@operator, out var mode, out var modeError))
            return ValidationResult.Invalid(modeError);

        if (!TryResolveOutputUnit(@operator, out var outputUnit, out var unitError))
            return ValidationResult.Invalid(unitError);

        // OutputUnit == Pixel 时 PixelSize 处于隐藏/忽略态，严格物理隔离
        if (outputUnit == PointCorrectionOutputUnit.Millimeter &&
            !TryReadPixelSizeParameter(@operator, out _, out var pixelSizeError))
        {
            return ValidationResult.Invalid(pixelSizeError);
        }

        if (!TryReadMaxAllowedDistanceParameter(@operator, out _, out var maxDistError))
            return ValidationResult.Invalid(maxDistError);

        // TranslationOnly 模式物理隔离 RotationCenterMode；静态校验绝不拦截声明了 SatisfiedByInputPorts 的 RotationCenterX/Y
        if (mode == PointCorrectionMode.TranslationRotation &&
            !TryResolvePivotMode(@operator, out _, out var pivotError))
        {
            return ValidationResult.Invalid(pivotError);
        }

        return ValidationResult.Valid();
    }

    public static bool TryCompute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PointCorrectionResult result,
        out string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (inputs is null)
            return Fail("DetectedPoint and ReferencePoint are required", out error);

        if (!TryGetExplicitInput(inputs, "DetectedPoint", out var detectedObj) ||
            !TryParsePoint(detectedObj, "DetectedPoint", out var detectedPoint, out _))
        {
            return Fail("Input 'DetectedPoint' is missing or invalid", out error);
        }

        if (!TryGetExplicitInput(inputs, "ReferencePoint", out var referenceObj) ||
            !TryParsePoint(referenceObj, "ReferencePoint", out var referencePoint, out _))
        {
            return Fail("Input 'ReferencePoint' is missing or invalid", out error);
        }

        if (!TryResolveCorrectionMode(@operator, out var mode, out error) ||
            !TryResolveOutputUnit(@operator, out var outputUnit, out error))
        {
            return false;
        }

        var pixelSize = DefaultPixelSize;
        if (outputUnit == PointCorrectionOutputUnit.Millimeter &&
            !TryReadPixelSizeParameter(@operator, out pixelSize, out error))
        {
            return false;
        }

        if (!TryReadMaxAllowedDistanceParameter(@operator, out var maxAllowedDistance, out error))
            return false;

        // 契约兼容要求：DetectedAngle 与 ReferenceAngle 是输入端口，显式注入非法非有限数时无论何种模式均须拦截报错
        if (!TryResolveFiniteInputOrParameter(inputs, @operator, "DetectedAngle", DefaultAngleDegrees, out var detectedAngle, out error) ||
            !TryResolveFiniteInputOrParameter(inputs, @operator, "ReferenceAngle", DefaultAngleDegrees, out var referenceAngle, out error))
        {
            return false;
        }

        var dx = referencePoint.X - detectedPoint.X;
        var dy = referencePoint.Y - detectedPoint.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
            return Fail("DetectedPoint and ReferencePoint displacement overflowed finite double precision.", out error);

        var pixelDistance = CanonicalZero(double.Hypot(dx, dy));
        var distanceForThreshold = outputUnit == PointCorrectionOutputUnit.Millimeter
            ? CanonicalZero(pixelDistance * pixelSize)
            : pixelDistance;
        if (!double.IsFinite(pixelDistance) || !double.IsFinite(distanceForThreshold))
            return Fail("DetectedPoint to ReferencePoint distance overflowed finite double precision.", out error);

        if (maxAllowedDistance > 0.0 && distanceForThreshold > maxAllowedDistance)
        {
            return Fail(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DetectedPoint is too far from ReferencePoint. Distance={distanceForThreshold:F6}, MaxAllowedDistance={maxAllowedDistance:F6}"),
                out error);
        }

        double correctionXPixel;
        double correctionYPixel;
        double correctionAngle;
        double cos;
        double sin;
        double[][] matrix;
        var pivotMode = PointCorrectionPivotMode.Origin;
        var pivotSource = PointCorrectionPivotSource.NotApplicable;
        var effectivePivot = new PointCorrectionPoint2D(0.0, 0.0);

        if (mode == PointCorrectionMode.TranslationOnly)
        {
            correctionXPixel = CanonicalZero(dx);
            correctionYPixel = CanonicalZero(dy);
            correctionAngle = 0.0;
            cos = 1.0;
            sin = 0.0;
            matrix = [[1.0, 0.0, correctionXPixel], [0.0, 1.0, correctionYPixel]];
        }
        else
        {
            if (!TryResolvePivotMode(@operator, out pivotMode, out error) ||
                !TryResolveEffectivePivot(@operator, inputs, pivotMode, detectedPoint, referencePoint, out effectivePivot, out pivotSource, out error))
            {
                return false;
            }

            var rawAngleDelta = referenceAngle - detectedAngle;
            if (!double.IsFinite(rawAngleDelta))
                return Fail("Angle difference (ReferenceAngle - DetectedAngle) overflowed finite double precision.", out error);

            correctionAngle = NormalizeAngle(rawAngleDelta);
            var (rawSin, rawCos) = double.SinCosPi(correctionAngle / 180.0);
            cos = CanonicalZero(rawCos);
            sin = CanonicalZero(rawSin);

            // 机构/UVW 平台旋转中心运动学：
            // det 先绕 C 旋转 Δθ 至 det_rot = C + R*(det - C)，再平移 Δt_pivot = (ref - C) - R*(det - C) 到达 ref；
            // 全局像素点变换 p' = C + R*(p - C) + Δt_pivot = R*(p - det) + ref = R*p + (ref - R*det)。
            switch (pivotMode)
            {
                case PointCorrectionPivotMode.Origin:
                    correctionXPixel = CanonicalZero(referencePoint.X - ((cos * detectedPoint.X) - (sin * detectedPoint.Y)));
                    correctionYPixel = CanonicalZero(referencePoint.Y - ((sin * detectedPoint.X) + (cos * detectedPoint.Y)));
                    break;
                case PointCorrectionPivotMode.DetectedPoint:
                    correctionXPixel = CanonicalZero(dx);
                    correctionYPixel = CanonicalZero(dy);
                    break;
                case PointCorrectionPivotMode.ReferencePoint:
                {
                    var detRelRefX = detectedPoint.X - referencePoint.X;
                    var detRelRefY = detectedPoint.Y - referencePoint.Y;
                    if (!double.IsFinite(detRelRefX) || !double.IsFinite(detRelRefY))
                        return Fail("Relative vector between DetectedPoint and ReferencePoint overflowed.", out error);
                    correctionXPixel = CanonicalZero(-((cos * detRelRefX) - (sin * detRelRefY)));
                    correctionYPixel = CanonicalZero(-((sin * detRelRefX) + (cos * detRelRefY)));
                    break;
                }
                default:
                {
                    var refRelX = referencePoint.X - effectivePivot.X;
                    var refRelY = referencePoint.Y - effectivePivot.Y;
                    var detRelX = detectedPoint.X - effectivePivot.X;
                    var detRelY = detectedPoint.Y - effectivePivot.Y;
                    if (!double.IsFinite(refRelX) || !double.IsFinite(refRelY) || !double.IsFinite(detRelX) || !double.IsFinite(detRelY))
                        return Fail("Relative vector to custom RotationCenter overflowed.", out error);
                    correctionXPixel = CanonicalZero(refRelX - ((cos * detRelX) - (sin * detRelY)));
                    correctionYPixel = CanonicalZero(refRelY - ((sin * detRelX) + (cos * detRelY)));
                    break;
                }
            }

            if (!double.IsFinite(correctionXPixel) || !double.IsFinite(correctionYPixel))
                return Fail("Computed pixel translation compensation overflowed finite double precision.", out error);

            var globalTx = pivotMode == PointCorrectionPivotMode.Origin
                ? correctionXPixel
                : CanonicalZero(referencePoint.X - ((cos * detectedPoint.X) - (sin * detectedPoint.Y)));
            var globalTy = pivotMode == PointCorrectionPivotMode.Origin
                ? correctionYPixel
                : CanonicalZero(referencePoint.Y - ((sin * detectedPoint.X) + (cos * detectedPoint.Y)));

            if (!double.IsFinite(globalTx) || !double.IsFinite(globalTy))
                return Fail("Global 2x3 pixel transform matrix translation overflowed finite double precision.", out error);

            matrix = [[cos, CanonicalZero(-sin), globalTx], [sin, cos, globalTy]];
        }

        var correctionX = outputUnit == PointCorrectionOutputUnit.Millimeter
            ? CanonicalZero(correctionXPixel * pixelSize)
            : correctionXPixel;
        var correctionY = outputUnit == PointCorrectionOutputUnit.Millimeter
            ? CanonicalZero(correctionYPixel * pixelSize)
            : correctionYPixel;

        if (!double.IsFinite(correctionX) || !double.IsFinite(correctionY))
            return Fail("Scaled correction output overflowed finite double precision.", out error);

        if (!TryTransformOptionalTargetPoints(inputs, mode, detectedPoint, referencePoint, cos, sin, out var correctedPoints, out error, cancellationToken))
            return false;

        result = new PointCorrectionResult(
            mode,
            outputUnit,
            pivotMode,
            pivotSource,
            detectedPoint,
            referencePoint,
            effectivePivot,
            pixelDistance,
            distanceForThreshold,
            correctionXPixel,
            correctionYPixel,
            correctionX,
            correctionY,
            correctionAngle,
            matrix,
            PixelUnitName,
            correctedPoints);
        error = string.Empty;
        return true;
    }

    public static PointCorrectionPoint2D TransformPointAnchored(
        PointCorrectionPoint2D point,
        PointCorrectionMode mode,
        PointCorrectionPoint2D detectedPoint,
        PointCorrectionPoint2D referencePoint,
        double cos,
        double sin)
    {
        if (mode == PointCorrectionMode.TranslationOnly)
        {
            var dx = referencePoint.X - detectedPoint.X;
            var dy = referencePoint.Y - detectedPoint.Y;
            var relX = point.X - detectedPoint.X;
            var relY = point.Y - detectedPoint.Y;
            var tx = Math.Abs(relX) <= Math.Abs(dx) ? relX + referencePoint.X : point.X + dx;
            var ty = Math.Abs(relY) <= Math.Abs(dy) ? relY + referencePoint.Y : point.Y + dy;
            return new PointCorrectionPoint2D(CanonicalZero(tx), CanonicalZero(ty));
        }

        // 以 DetectedPoint 为局部锚点计算 R * (p - det) + ref，避免大坐标下 R*p + (ref - R*det) 产生灾难性浮点相消
        var localX = point.X - detectedPoint.X;
        var localY = point.Y - detectedPoint.Y;
        return new PointCorrectionPoint2D(
            CanonicalZero(referencePoint.X + ((cos * localX) - (sin * localY))),
            CanonicalZero(referencePoint.Y + ((sin * localX) + (cos * localY))));
    }

    public static double NormalizeAngle(double angleDegrees)
    {
        if (!double.IsFinite(angleDegrees))
            throw new ArgumentOutOfRangeException(nameof(angleDegrees), angleDegrees, "Angle must be a finite number.");

        var normalized = angleDegrees % 360.0;
        if (normalized >= 180.0)
            normalized -= 360.0;
        else if (normalized < -180.0)
            normalized += 360.0;

        // 后置 IEEE-754 严格边界复核：确保任意有限输入严格落入 [-180.0, 180.0)，+180.0 -> -180.0，-0.0 -> +0.0
        if (normalized >= 180.0 || normalized < -180.0)
            normalized = -180.0;
        else if (normalized == 0.0)
            normalized = 0.0;

        return normalized;
    }

    public static bool TryResolveCorrectionMode(Operator @operator, out PointCorrectionMode mode, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        mode = PointCorrectionMode.TranslationOnly;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "CorrectionMode", out var raw))
            return true;

        var text = ExtractTrimmedString(raw);
        if (string.Equals(text, TranslationOnlyModeName, StringComparison.OrdinalIgnoreCase))
        {
            mode = PointCorrectionMode.TranslationOnly;
            return true;
        }

        if (string.Equals(text, TranslationRotationModeName, StringComparison.OrdinalIgnoreCase))
        {
            mode = PointCorrectionMode.TranslationRotation;
            return true;
        }

        return Fail("CorrectionMode must be TranslationOnly or TranslationRotation", out error);
    }

    public static bool TryResolveOutputUnit(Operator @operator, out PointCorrectionOutputUnit outputUnit, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        outputUnit = PointCorrectionOutputUnit.Pixel;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "OutputUnit", out var raw))
            return true;

        var text = ExtractTrimmedString(raw);
        if (string.Equals(text, PixelUnitName, StringComparison.OrdinalIgnoreCase))
        {
            outputUnit = PointCorrectionOutputUnit.Pixel;
            return true;
        }

        if (string.Equals(text, MillimeterUnitName, StringComparison.OrdinalIgnoreCase))
        {
            outputUnit = PointCorrectionOutputUnit.Millimeter;
            return true;
        }

        return Fail("OutputUnit must be Pixel or mm", out error);
    }

    public static bool TryResolvePivotMode(Operator @operator, out PointCorrectionPivotMode pivotMode, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        pivotMode = PointCorrectionPivotMode.Origin;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "RotationCenterMode", out var raw))
            return true;

        var text = ExtractTrimmedString(raw);
        if (string.Equals(text, OriginPivotName, StringComparison.OrdinalIgnoreCase))
        {
            pivotMode = PointCorrectionPivotMode.Origin;
            return true;
        }

        if (string.Equals(text, DetectedPointPivotName, StringComparison.OrdinalIgnoreCase))
        {
            pivotMode = PointCorrectionPivotMode.DetectedPoint;
            return true;
        }

        if (string.Equals(text, ReferencePointPivotName, StringComparison.OrdinalIgnoreCase))
        {
            pivotMode = PointCorrectionPivotMode.ReferencePoint;
            return true;
        }

        if (string.Equals(text, CustomPivotName, StringComparison.OrdinalIgnoreCase))
        {
            pivotMode = PointCorrectionPivotMode.Custom;
            return true;
        }

        return Fail("RotationCenterMode must be Origin, DetectedPoint, ReferencePoint, or Custom", out error);
    }

    public static bool TryParsePoint(object? raw, string sourceName, out PointCorrectionPoint2D point, out string error)
    {
        point = new PointCorrectionPoint2D(0.0, 0.0);
        error = string.Empty;

        if (IsNullPayload(raw))
            return Fail($"Input '{sourceName}' is missing or null.", out error);

        switch (raw!)
        {
            case PointCorrectionPoint2D typedPt:
                return TryCreateFinitePoint(typedPt.X, typedPt.Y, sourceName, out point, out error);
            case Position pos:
                return TryCreateFinitePoint(pos.X, pos.Y, sourceName, out point, out error);
            case Point cvPoint:
                point = new PointCorrectionPoint2D(cvPoint.X, cvPoint.Y);
                return true;
            case Point2f cvPoint2F:
                return TryCreateFinitePoint(cvPoint2F.X, cvPoint2F.Y, sourceName, out point, out error);
            case Point2d cvPoint2D:
                return TryCreateFinitePoint(cvPoint2D.X, cvPoint2D.Y, sourceName, out point, out error);
            case Vector2 vec2:
                return TryCreateFinitePoint(vec2.X, vec2.Y, sourceName, out point, out error);
            case (double tx, double ty):
                return TryCreateFinitePoint(tx, ty, sourceName, out point, out error);
            case (float fx, float fy):
                return TryCreateFinitePoint(fx, fy, sourceName, out point, out error);
            case (int ix, int iy):
                point = new PointCorrectionPoint2D(ix, iy);
                return true;
            case double[] { Length: 2 } da:
                return TryCreateFinitePoint(da[0], da[1], sourceName, out point, out error);
            case float[] { Length: 2 } fa:
                return TryCreateFinitePoint(fa[0], fa[1], sourceName, out point, out error);
            case int[] { Length: 2 } ia:
                point = new PointCorrectionPoint2D(ia[0], ia[1]);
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
            return true;

        return isDictionary ? false : Fail($"Input '{sourceName}' is invalid and cannot be parsed as a 2D point.", out error);
    }

    public static bool TryParsePointList(
        object? raw,
        string sourceName,
        out List<PointCorrectionPoint2D> points,
        out string error,
        CancellationToken cancellationToken = default)
    {
        points = [];
        error = string.Empty;

        if (IsNullPayload(raw))
            return Fail($"Input '{sourceName}' is null.", out error);

        switch (raw!)
        {
            case string jsonText:
            {
                var trimmed = jsonText.AsSpan().Trim();
                if (trimmed.Length < 2 || trimmed[0] != '[' || trimmed[^1] != ']')
                    return Fail($"Input '{sourceName}' must be a valid point collection or JSON point array.", out error);

                try
                {
                    using var doc = JsonDocument.Parse(jsonText);
                    return TryParsePointListFromJsonArray(doc.RootElement, sourceName, out points, out error, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Fail($"Input '{sourceName}' is not a valid JSON point array: {ex.Message}", out error);
                }
            }

            case JsonElement jsonElement:
                return jsonElement.ValueKind == JsonValueKind.Array
                    ? TryParsePointListFromJsonArray(jsonElement, sourceName, out points, out error, cancellationToken)
                    : Fail($"Input '{sourceName}' JSON payload must be an array of 2D points.", out error);
        }

        if (raw is IDictionary or IEnumerable<KeyValuePair<string, object>> or IEnumerable<KeyValuePair<string, object?>>)
            return Fail($"Input '{sourceName}' must be a list of 2D points, not a single point dictionary.", out error);

        if (raw is not IEnumerable enumerable)
            return Fail($"Input '{sourceName}' must be an enumerable point collection.", out error);

        var index = 0;
        foreach (var item in enumerable)
        {
            if ((index & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (!TryParsePoint(item, $"{sourceName}[{index}]", out var parsedPoint, out var itemError))
            {
                points = [];
                return Fail(itemError, out error);
            }

            points.Add(parsedPoint);
            index++;
        }

        return true;
    }

    public static bool TryParseFiniteDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (IsNullPayload(raw))
            return false;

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
                    return false;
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

    private static bool TryCreateFinitePoint(double x, double y, string sourceName, out PointCorrectionPoint2D point, out string error)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            point = new PointCorrectionPoint2D(0.0, 0.0);
            return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
        }

        point = new PointCorrectionPoint2D(CanonicalZero(x), CanonicalZero(y));
        error = string.Empty;
        return true;
    }

    private static bool TryResolveEffectivePivot(
        Operator @operator,
        IReadOnlyDictionary<string, object> inputs,
        PointCorrectionPivotMode pivotMode,
        PointCorrectionPoint2D detectedPoint,
        PointCorrectionPoint2D referencePoint,
        out PointCorrectionPoint2D effectivePivot,
        out PointCorrectionPivotSource pivotSource,
        out string error)
    {
        error = string.Empty;
        switch (pivotMode)
        {
            case PointCorrectionPivotMode.Origin:
                effectivePivot = new PointCorrectionPoint2D(0.0, 0.0);
                pivotSource = PointCorrectionPivotSource.Origin;
                return true;
            case PointCorrectionPivotMode.DetectedPoint:
                effectivePivot = detectedPoint;
                pivotSource = PointCorrectionPivotSource.DetectedPoint;
                return true;
            case PointCorrectionPivotMode.ReferencePoint:
                effectivePivot = referencePoint;
                pivotSource = PointCorrectionPivotSource.ReferencePoint;
                return true;
            default:
                if (TryGetExplicitInput(inputs, "RotationCenter", out var rawRotationCenter) && !IsNullPayload(rawRotationCenter))
                {
                    pivotSource = PointCorrectionPivotSource.CustomInputPort;
                    return TryParsePoint(rawRotationCenter, "RotationCenter", out effectivePivot, out error);
                }

                effectivePivot = new PointCorrectionPoint2D(DefaultRotationCenterCoordinate, DefaultRotationCenterCoordinate);
                pivotSource = PointCorrectionPivotSource.CustomParameters;
                if (!TryReadFiniteCoordinateParameter(@operator, "RotationCenterX", DefaultRotationCenterCoordinate, out var cx, out error) ||
                    !TryReadFiniteCoordinateParameter(@operator, "RotationCenterY", DefaultRotationCenterCoordinate, out var cy, out error))
                {
                    return false;
                }

                effectivePivot = new PointCorrectionPoint2D(cx, cy);
                return true;
        }
    }

    private static bool TryTransformOptionalTargetPoints(
        IReadOnlyDictionary<string, object> inputs,
        PointCorrectionMode mode,
        PointCorrectionPoint2D detectedPoint,
        PointCorrectionPoint2D referencePoint,
        double cos,
        double sin,
        out List<Position> correctedPoints,
        out string error,
        CancellationToken cancellationToken)
    {
        correctedPoints = [];
        error = string.Empty;

        if (!TryGetExplicitInput(inputs, "TargetPoints", out var rawTargetPoints) || IsNullPayload(rawTargetPoints))
            return true;

        if (!TryParsePointList(rawTargetPoints, "TargetPoints", out var sourcePoints, out error, cancellationToken))
            return false;

        correctedPoints = new List<Position>(sourcePoints.Count);
        for (var i = 0; i < sourcePoints.Count; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var mapped = TransformPointAnchored(sourcePoints[i], mode, detectedPoint, referencePoint, cos, sin);
            if (!double.IsFinite(mapped.X) || !double.IsFinite(mapped.Y))
            {
                correctedPoints = [];
                return Fail($"Transformed coordinate for 'TargetPoints[{i}]' overflowed finite double precision.", out error);
            }

            correctedPoints.Add(mapped.ToPosition());
        }

        return true;
    }

    private static bool TryReadPixelSizeParameter(Operator @operator, out double pixelSize, out string error)
    {
        pixelSize = DefaultPixelSize;
        error = string.Empty;
        if (!HasExplicitParameterValue(@operator, "PixelSize", out var raw))
            return true;
        return TryParseFiniteDouble(raw, out pixelSize) && pixelSize > 0.0
            ? true
            : Fail("PixelSize must be a positive finite number", out error);
    }

    private static bool TryReadMaxAllowedDistanceParameter(Operator @operator, out double maxAllowedDistance, out string error)
    {
        maxAllowedDistance = DefaultMaxAllowedDistance;
        error = string.Empty;
        if (!HasExplicitParameterValue(@operator, "MaxAllowedDistance", out var raw))
            return true;
        return TryParseFiniteDouble(raw, out maxAllowedDistance) && maxAllowedDistance >= 0.0
            ? true
            : Fail("MaxAllowedDistance must be a finite number greater than or equal to 0", out error);
    }

    private static bool TryReadFiniteCoordinateParameter(Operator @operator, string parameterName, double defaultValue, out double coordinate, out string error)
    {
        coordinate = defaultValue;
        error = string.Empty;
        if (!HasExplicitParameterValue(@operator, parameterName, out var raw))
            return true;
        return TryParseFiniteDouble(raw, out coordinate)
            ? true
            : Fail($"{parameterName} must be a finite number", out error);
    }

    private static bool TryResolveFiniteInputOrParameter(
        IReadOnlyDictionary<string, object> inputs,
        Operator @operator,
        string key,
        double fallback,
        out double value,
        out string error)
    {
        value = fallback;
        error = string.Empty;

        if (TryGetExplicitInput(inputs, key, out var inputRaw))
        {
            return TryParseFiniteDouble(inputRaw, out value)
                ? true
                : Fail($"{key} must be a finite number", out error);
        }

        if (!HasExplicitParameterValue(@operator, key, out var paramValue))
            return true;

        return TryParseFiniteDouble(paramValue, out value)
            ? true
            : Fail($"{key} must be a finite number", out error);
    }

    private static bool TryParsePointListFromJsonArray(
        JsonElement arrayElement,
        string sourceName,
        out List<PointCorrectionPoint2D> points,
        out string error,
        CancellationToken cancellationToken)
    {
        points = new List<PointCorrectionPoint2D>(arrayElement.GetArrayLength());
        error = string.Empty;
        var index = 0;

        foreach (var element in arrayElement.EnumerateArray())
        {
            if ((index & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (!TryParsePoint(element, $"{sourceName}[{index}]", out var pt, out var itemError))
            {
                points = [];
                return Fail(itemError, out error);
            }

            points.Add(pt);
            index++;
        }

        return true;
    }

    private static bool TryParsePointJsonObject(JsonElement element, string sourceName, out PointCorrectionPoint2D point, out string error)
    {
        point = new PointCorrectionPoint2D(0.0, 0.0);
        bool hasX = false, hasY = false;
        double x = 0.0, y = 0.0;

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                if (hasX) return Fail($"Input '{sourceName}' JSON object contains duplicate 'X' keys.", out error);
                if (!TryParseFiniteDouble(prop.Value, out x)) return Fail($"Input '{sourceName}' JSON field 'X' must be a finite number.", out error);
                hasX = true;
            }
            else if (prop.Name.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                if (hasY) return Fail($"Input '{sourceName}' JSON object contains duplicate 'Y' keys.", out error);
                if (!TryParseFiniteDouble(prop.Value, out y)) return Fail($"Input '{sourceName}' JSON field 'Y' must be a finite number.", out error);
                hasY = true;
            }
        }

        if (!hasX || !hasY)
            return Fail($"Input '{sourceName}' JSON object must contain both 'X' and 'Y' fields.", out error);

        point = new PointCorrectionPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointJsonArray(JsonElement element, string sourceName, out PointCorrectionPoint2D point, out string error)
    {
        point = new PointCorrectionPoint2D(0.0, 0.0);
        if (element.GetArrayLength() != 2)
            return Fail($"Input '{sourceName}' JSON point array must contain exactly 2 elements.", out error);

        using var enumerator = element.EnumerateArray();
        enumerator.MoveNext();
        var first = enumerator.Current;
        enumerator.MoveNext();
        var second = enumerator.Current;

        if (!TryParseFiniteDouble(first, out var x) || !TryParseFiniteDouble(second, out var y))
            return Fail($"Input '{sourceName}' JSON point array elements must be finite numbers.", out error);

        point = new PointCorrectionPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(string? rawText, string sourceName, out PointCorrectionPoint2D point, out string error)
    {
        point = new PointCorrectionPoint2D(0.0, 0.0);
        if (string.IsNullOrWhiteSpace(rawText))
            return Fail($"Input '{sourceName}' coordinate text is empty.", out error);

        var trimmed = rawText.AsSpan().Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '{' && trimmed[^1] == '}')
        {
            try
            {
                using var doc = JsonDocument.Parse(rawText);
                return TryParsePointJsonObject(doc.RootElement, sourceName, out point, out error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Fail($"Input '{sourceName}' JSON coordinate text is invalid: {ex.Message}", out error);
            }
        }

        if (trimmed.Length >= 2)
        {
            var first = trimmed[0];
            var last = trimmed[^1];
            if ((first == '(' && last == ')') || (first == '[' && last == ']'))
                trimmed = trimmed[1..^1].Trim();
            else if (first is '(' or '[' || last is ')' or ']')
                return Fail($"Input '{sourceName}' coordinate text has mismatched brackets.", out error);
        }

        var body = trimmed.ToString();
        if (body.IndexOfAny(['(', ')', '[', ']']) >= 0)
            return Fail($"Input '{sourceName}' coordinate text contains unexpected brackets.", out error);

        var parts = body.Split(',');
        if (parts.Length != 2 || !TryParseInvariantDoubleString(parts[0], out var x) || !TryParseInvariantDoubleString(parts[1], out var y))
            return Fail($"Input '{sourceName}' coordinate text must contain two finite InvariantCulture comma-separated numbers.", out error);

        point = new PointCorrectionPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryExtractDictionaryCoordinates(object raw, string sourceName, out PointCorrectionPoint2D point, out bool isDictionary, out string error)
    {
        point = new PointCorrectionPoint2D(0.0, 0.0);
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
                    return false;
            }
        }
        else if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            isDictionary = true;
            foreach (var kvp in nullablePairs)
            {
                if (!AccumulatePointEntry(kvp.Key, kvp.Value, sourceName, ref hasX, ref rawX, ref hasY, ref rawY, out error))
                    return false;
            }
        }
        else if (raw is IDictionary legacyDict)
        {
            isDictionary = true;
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key as string ?? Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(key) &&
                    !AccumulatePointEntry(key, entry.Value, sourceName, ref hasX, ref rawX, ref hasY, ref rawY, out error))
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
            return Fail($"Input '{sourceName}' dictionary must contain both 'X' and 'Y' fields.", out error);
        if (!TryParseFiniteDouble(rawX, out var x) || !TryParseFiniteDouble(rawY, out var y))
            return Fail($"Input '{sourceName}' dictionary 'X' and 'Y' fields must be non-null finite numbers.", out error);

        point = new PointCorrectionPoint2D(x, y);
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
            return true;

        if (key.Equals("X", StringComparison.OrdinalIgnoreCase))
        {
            if (hasX) return Fail($"Input '{sourceName}' dictionary contains duplicate 'X' keys.", out error);
            hasX = true;
            rawX = value;
        }
        else if (key.Equals("Y", StringComparison.OrdinalIgnoreCase))
        {
            if (hasY) return Fail($"Input '{sourceName}' dictionary contains duplicate 'Y' keys.", out error);
            hasY = true;
            rawY = value;
        }

        return true;
    }

    private static string? ExtractTrimmedString(object raw) =>
        raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            PointCorrectionMode typedMode => typedMode == PointCorrectionMode.TranslationRotation
                ? TranslationRotationModeName
                : TranslationOnlyModeName,
            PointCorrectionOutputUnit typedUnit => typedUnit == PointCorrectionOutputUnit.Millimeter
                ? MillimeterUnitName
                : PixelUnitName,
            PointCorrectionPivotMode typedPivot => typedPivot switch
            {
                PointCorrectionPivotMode.DetectedPoint => DetectedPointPivotName,
                PointCorrectionPivotMode.ReferencePoint => ReferencePointPivotName,
                PointCorrectionPivotMode.Custom => CustomPivotName,
                _ => OriginPivotName
            },
            _ => null
        };

    private static bool TryGetExplicitInput(IReadOnlyDictionary<string, object>? inputs, string portName, out object? rawValue)
    {
        rawValue = null;
        if (inputs is null)
            return false;
        if (inputs.TryGetValue(portName, out rawValue))
            return true;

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
            return false;

        // 严禁包含 NumberStyles.AllowThousands，防止 "12,345"（欧式逗号小数）在 InvariantCulture 下被误解析为 12345.0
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

    private static double CanonicalZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
