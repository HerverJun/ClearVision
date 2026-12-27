// PolarUnwrapCore.cs
// 极坐标展开算子纯托管核心与图像输入契约提供器（零 OpenCV Mat 原生依赖）

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PolarCenterSource
{
    Parameters = 0,
    InputPort = 1
}

internal readonly record struct PolarUnwrapParameters(
    int InnerRadius,
    int OuterRadius,
    double StartAngle,
    double EndAngle,
    double AngleSpan,
    bool IsFullCircle,
    int RequestedOutputWidth,
    int ResolvedWidth,
    int ResolvedHeight,
    bool UseWarpPolar);

internal readonly record struct PolarUnwrapRuntimeSettings(
    PolarUnwrapParameters Parameters,
    Position Center,
    PolarCenterSource CenterSource);

internal static class PolarUnwrapCore
{
    public const int DefaultCenterX = 0;
    public const int DefaultCenterY = 0;
    public const int DefaultInnerRadius = 0;
    public const int MinInnerRadius = 0;
    public const int DefaultOuterRadius = 100;
    public const int MinOuterRadius = 1;
    public const int MaxRadius = 100_000;

    public const double DefaultStartAngle = 0.0;
    public const double DefaultEndAngle = 360.0;
    public const double MinAngle = -3600.0;
    public const double MaxAngle = 3600.0;
    public const double FullCircleDegrees = 360.0;
    public const double MinAngleSpanDegrees = 1e-6;
    public const double FullCircleTolerance = 1e-7;

    public const int DefaultOutputWidth = 0;
    public const int MinOutputWidth = 0;
    public const int MaxOutputDimension = 20_000;
    public const long MaxOutputPixels = 67_108_864L; // 64M pixels (8192x8192) OOM protection

    public const bool DefaultUseWarpPolar = true;
    public const long MaxWarpPolarBufferPixels = 16_777_216L;
    public const long MaxWarpPolarThinRingBufferPixels = 1_048_576L;
    public const double MaxWarpPolarSafeCenterCoord = 16_384.0;
    public const double MaxCenterCoordinate = 1e8;
    public const double WarpPolarRowAlignmentTolerance = 1e-6;

    public const string CenterFallbackRuleReasonCode = "POLAR_UNWRAP_CENTER_OVERRIDDEN_BY_INPUT_PORT";

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        // 静态参数校验无连线拓扑与运行时 inputs 上下文；CenterX/CenterY 已声明 SatisfiedByInputPorts = ["Center"]，
        // 当流程通过 Center 端口动态供电时执行期会彻底隔离静态圆心参数，故此处严禁校验 CenterX/CenterY，
        // 仅严格校验无条件生效的半径、角度跨度、输出尺寸、像素预算与布尔开关。
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out PolarUnwrapParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "InnerRadius", DefaultInnerRadius, out var innerRadius) ||
            innerRadius < MinInnerRadius || innerRadius > MaxRadius)
        {
            return Fail($"InnerRadius must be an integer between {MinInnerRadius} and {MaxRadius}.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "OuterRadius", DefaultOuterRadius, out var outerRadius) ||
            outerRadius < MinOuterRadius || outerRadius > MaxRadius)
        {
            return Fail($"OuterRadius must be an integer between {MinOuterRadius} and {MaxRadius}.", out error);
        }

        if (outerRadius <= innerRadius)
        {
            return Fail("OuterRadius must be greater than InnerRadius.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "StartAngle", DefaultStartAngle, out var startAngle) ||
            startAngle < MinAngle || startAngle > MaxAngle)
        {
            return Fail($"StartAngle must be a finite number between {MinAngle:F0} and {MaxAngle:F0}.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "EndAngle", DefaultEndAngle, out var endAngle) ||
            endAngle < MinAngle || endAngle > MaxAngle)
        {
            return Fail($"EndAngle must be a finite number between {MinAngle:F0} and {MaxAngle:F0}.", out error);
        }

        if (!TryResolveAngleSpan(startAngle, endAngle, out var angleSpan, out var isFullCircle, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "OutputWidth", DefaultOutputWidth, out var requestedOutputWidth) ||
            requestedOutputWidth < MinOutputWidth || requestedOutputWidth > MaxOutputDimension)
        {
            return Fail($"OutputWidth must be an integer between {MinOutputWidth} and {MaxOutputDimension}.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "UseWarpPolar", DefaultUseWarpPolar, out var useWarpPolar))
        {
            return Fail("UseWarpPolar must be a valid boolean.", out error);
        }

        if (!TryResolveOutputDimensions(
                innerRadius,
                outerRadius,
                angleSpan,
                requestedOutputWidth,
                out var resolvedWidth,
                out var resolvedHeight,
                out error))
        {
            return false;
        }

        parameters = new PolarUnwrapParameters(
            innerRadius,
            outerRadius,
            startAngle,
            endAngle,
            angleSpan,
            isFullCircle,
            requestedOutputWidth,
            resolvedWidth,
            resolvedHeight,
            useWarpPolar);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveRuntimeSettings(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PolarUnwrapRuntimeSettings settings,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = default;

        if (!TryResolveParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        if (!TryResolveCenter(@operator, inputs, out var center, out var centerSource, out error))
        {
            return false;
        }

        settings = new PolarUnwrapRuntimeSettings(parameters, center, centerSource);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveCenter(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out Position center,
        out PolarCenterSource centerSource,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        center = new Position(DefaultCenterX, DefaultCenterY);
        centerSource = PolarCenterSource.Parameters;

        if (!TryGetInputEntry(inputs, "Center", out var hasCenterKey, out var rawCenter, out error))
        {
            return false;
        }

        if (hasCenterKey && !IsNullPayload(rawCenter))
        {
            if (!TryParseCenterPoint(rawCenter, out center, out error))
            {
                return false;
            }

            centerSource = PolarCenterSource.InputPort;
            return true;
        }

        if (!TryReadCoordinateParam(@operator, "CenterX", DefaultCenterX, out var cx, out error) ||
            !TryReadCoordinateParam(@operator, "CenterY", DefaultCenterY, out var cy, out error))
        {
            return false;
        }

        center = new Position(cx, cy);
        centerSource = PolarCenterSource.Parameters;
        error = string.Empty;
        return true;
    }

    public static bool TryResolveAngleSpan(
        double startAngle,
        double endAngle,
        out double angleSpan,
        out bool isFullCircle,
        out string error)
    {
        angleSpan = 0.0;
        isFullCircle = false;

        if (!double.IsFinite(startAngle) || !double.IsFinite(endAngle))
        {
            return Fail("StartAngle and EndAngle must be finite numbers.", out error);
        }

        var rawDiff = endAngle - startAngle;
        if (!double.IsFinite(rawDiff))
        {
            return Fail("Angle difference overflowed.", out error);
        }

        if (Math.Abs(rawDiff) < MinAngleSpanDegrees)
        {
            return Fail("StartAngle and EndAngle cannot be equal.", out error);
        }

        if (rawDiff > FullCircleDegrees)
        {
            return Fail("EndAngle - StartAngle cannot exceed 360 degrees.", out error);
        }

        if (rawDiff <= -FullCircleDegrees)
        {
            return Fail("EndAngle - StartAngle cannot be less than or equal to -360 degrees.", out error);
        }

        var resolved = rawDiff < 0.0 ? rawDiff + FullCircleDegrees : rawDiff;
        if (resolved < MinAngleSpanDegrees)
        {
            return Fail("Resolved clockwise angle span cannot be zero.", out error);
        }

        isFullCircle = Math.Abs(resolved - FullCircleDegrees) <= FullCircleTolerance;
        angleSpan = isFullCircle ? FullCircleDegrees : Math.Min(resolved, FullCircleDegrees);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveOutputDimensions(
        int innerRadius,
        int outerRadius,
        double angleSpan,
        int requestedOutputWidth,
        out int outputWidth,
        out int outputHeight,
        out string error)
    {
        outputWidth = 0;
        outputHeight = 0;

        if (innerRadius < MinInnerRadius || outerRadius <= innerRadius)
        {
            return Fail("OuterRadius must be greater than InnerRadius and InnerRadius must be >= 0.", out error);
        }

        if (!double.IsFinite(angleSpan) || angleSpan < MinAngleSpanDegrees || angleSpan > FullCircleDegrees)
        {
            return Fail("Angle span must be within (0, 360] degrees.", out error);
        }

        outputHeight = outerRadius - innerRadius;
        if (outputHeight < 1 || outputHeight > MaxOutputDimension)
        {
            return Fail(
                $"Resolved OutputHeight ({outputHeight} = OuterRadius - InnerRadius) must be between 1 and {MaxOutputDimension}.",
                out error);
        }

        if (requestedOutputWidth < 0 || requestedOutputWidth > MaxOutputDimension)
        {
            return Fail($"OutputWidth must be between 0 and {MaxOutputDimension}.", out error);
        }

        if (requestedOutputWidth > 0)
        {
            outputWidth = requestedOutputWidth;
        }
        else
        {
            var rawArcLength = (2.0 * Math.PI * outerRadius) * (angleSpan / FullCircleDegrees);
            if (!double.IsFinite(rawArcLength) || rawArcLength < 0.0)
            {
                return Fail("Auto-derived OutputWidth is non-finite.", out error);
            }

            var rounded = Math.Round(rawArcLength);
            if (rounded > MaxOutputDimension)
            {
                return Fail(
                    $"Auto-derived OutputWidth ({rounded:F0}) exceeds maximum limit {MaxOutputDimension}; specify OutputWidth explicitly or reduce OuterRadius.",
                    out error);
            }

            outputWidth = Math.Max(1, (int)rounded);
        }

        var totalPixels = (long)outputWidth * outputHeight;
        if (totalPixels <= 0 || totalPixels > MaxOutputPixels)
        {
            return Fail(
                $"Resolved unwrapped image size {outputWidth}x{outputHeight} ({totalPixels} pixels) exceeds safe pixel budget ({MaxOutputPixels}).",
                out error);
        }

        error = string.Empty;
        return true;
    }

    public static bool CanUseExactWarpPolar(
        PolarUnwrapRuntimeSettings settings,
        out int alignedStartRow,
        out string fallbackReason)
    {
        alignedStartRow = 0;
        fallbackReason = string.Empty;
        var p = settings.Parameters;

        if (!p.UseWarpPolar)
        {
            fallbackReason = "UseWarpPolar is false.";
            return false;
        }

        if (!p.IsFullCircle)
        {
            fallbackReason = "Partial-arc unwrap uses direct single-pass Remap to avoid WarpPolar row quantization and secondary Resize blur.";
            return false;
        }

        if (p.OuterRadius > MaxOutputDimension)
        {
            fallbackReason = "OuterRadius exceeds WarpPolar single-axis dimension limit; using direct annular Remap.";
            return false;
        }

        var polarBufferPixels = (long)p.OuterRadius * p.ResolvedWidth;
        if (polarBufferPixels > MaxWarpPolarBufferPixels ||
            (p.InnerRadius > 0 &&
             p.OuterRadius > 4L * p.ResolvedHeight &&
             polarBufferPixels > MaxWarpPolarThinRingBufferPixels))
        {
            fallbackReason = "Annular inner-radius overhead exceeds WarpPolar fast-path budget; using direct annular Remap.";
            return false;
        }

        if (Math.Abs(settings.Center.X) > MaxWarpPolarSafeCenterCoord ||
            Math.Abs(settings.Center.Y) > MaxWarpPolarSafeCenterCoord)
        {
            fallbackReason = "Center coordinate magnitude exceeds Point2f precision threshold; using double-precision Remap table construction.";
            return false;
        }

        var normalizedStart = NormalizeAngle(p.StartAngle);
        var exactRow = (normalizedStart / FullCircleDegrees) * p.ResolvedWidth;
        var roundedRow = Math.Round(exactRow);
        if (Math.Abs(exactRow - roundedRow) > WarpPolarRowAlignmentTolerance)
        {
            fallbackReason = "Non-zero StartAngle falls between discrete WarpPolar angular rows; using direct Remap for exact phase alignment.";
            return false;
        }

        alignedStartRow = ((int)roundedRow) % p.ResolvedWidth;
        if (alignedStartRow < 0)
        {
            alignedStartRow += p.ResolvedWidth;
        }

        return true;
    }

    public static double NormalizeAngle(double angle)
    {
        if (!double.IsFinite(angle))
        {
            return 0.0;
        }

        var normalized = angle % FullCircleDegrees;
        if (normalized < 0.0)
        {
            normalized += FullCircleDegrees;
        }

        if (normalized >= FullCircleDegrees || normalized < 0.0 || normalized == 0.0)
        {
            normalized = 0.0;
        }

        return normalized;
    }

    public static double ComputeSampleAngleDegrees(
        double startAngle,
        double angleSpan,
        bool isFullCircle,
        int x,
        int outputWidth)
    {
        if (outputWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(outputWidth));
        }

        if (x < 0 || x >= outputWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        double rawAngle;
        if (isFullCircle)
        {
            rawAngle = startAngle + ((FullCircleDegrees * x) / outputWidth);
        }
        else if (outputWidth == 1)
        {
            rawAngle = startAngle;
        }
        else
        {
            rawAngle = startAngle + ((angleSpan * x) / (outputWidth - 1));
        }

        return NormalizeAngle(rawAngle);
    }

    public static (double SrcX, double SrcY) ComputeSourceCoordinate(
        Position center,
        double radius,
        double angleDegrees)
    {
        var rad = NormalizeAngle(angleDegrees) * (Math.PI / 180.0);
        var (sin, cos) = Math.SinCos(rad);
        return (center.X + (radius * cos), center.Y + (radius * sin));
    }

    public static void BuildRemapTables(
        PolarUnwrapRuntimeSettings settings,
        out float[] mapX,
        out float[] mapY,
        CancellationToken cancellationToken = default)
    {
        var p = settings.Parameters;
        BuildRemapTables(
            settings.Center,
            p.InnerRadius,
            p.OuterRadius,
            p.StartAngle,
            p.AngleSpan,
            p.IsFullCircle,
            p.ResolvedWidth,
            out mapX,
            out mapY,
            cancellationToken);
    }

    public static void BuildRemapTables(
        Position center,
        int innerRadius,
        int outerRadius,
        double startAngle,
        double angleSpan,
        bool isFullCircle,
        int outputWidth,
        out float[] mapX,
        out float[] mapY,
        CancellationToken cancellationToken = default)
    {
        if (innerRadius < 0 || outerRadius <= innerRadius)
        {
            throw new ArgumentOutOfRangeException(nameof(outerRadius), "OuterRadius must be greater than InnerRadius >= 0.");
        }

        if (outputWidth <= 0 || outputWidth > MaxOutputDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(outputWidth));
        }

        var outputHeight = outerRadius - innerRadius;
        if (outputHeight <= 0 || outputHeight > MaxOutputDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(outerRadius), $"OutputHeight must not exceed {MaxOutputDimension}.");
        }

        var totalPixelsLong = (long)outputWidth * outputHeight;
        if (totalPixelsLong <= 0 || totalPixelsLong > MaxOutputPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(outputWidth), $"Total output pixels exceed budget {MaxOutputPixels}.");
        }

        var cosTable = new double[outputWidth];
        var sinTable = new double[outputWidth];
        for (var x = 0; x < outputWidth; x++)
        {
            var angleDeg = ComputeSampleAngleDegrees(startAngle, angleSpan, isFullCircle, x, outputWidth);
            var rad = angleDeg * (Math.PI / 180.0);
            var (sin, cos) = Math.SinCos(rad);
            cosTable[x] = cos;
            sinTable[x] = sin;
        }

        var totalPixels = (int)totalPixelsLong;
        mapX = new float[totalPixels];
        mapY = new float[totalPixels];

        var centerX = center.X;
        var centerY = center.Y;
        for (var y = 0; y < outputHeight; y++)
        {
            if ((y & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var radius = (double)(innerRadius + y);
            var rowOffset = y * outputWidth;
            for (var x = 0; x < outputWidth; x++)
            {
                mapX[rowOffset + x] = (float)(centerX + (radius * cosTable[x]));
                mapY[rowOffset + x] = (float)(centerY + (radius * sinTable[x]));
            }
        }
    }

    public static bool TryParseCenterPoint(object? raw, out Position center, out string error)
    {
        center = new Position(0.0, 0.0);
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail("Center input cannot be null.", out error);
        }

        switch (raw)
        {
            case Position pos:
                return ValidateCenterCoordinates(pos.X, pos.Y, "Center", out center, out error);
            case Point intPoint:
                return ValidateCenterCoordinates(intPoint.X, intPoint.Y, "Center", out center, out error);
            case Point2f floatPoint:
                return ValidateCenterCoordinates(floatPoint.X, floatPoint.Y, "Center", out center, out error);
            case Point2d doublePoint:
                return ValidateCenterCoordinates(doublePoint.X, doublePoint.Y, "Center", out center, out error);
            case (double tx, double ty):
                return ValidateCenterCoordinates(tx, ty, "Center", out center, out error);
            case (float fx, float fy):
                return ValidateCenterCoordinates(fx, fy, "Center", out center, out error);
            case (int ix, int iy):
                return ValidateCenterCoordinates(ix, iy, "Center", out center, out error);
            case bool:
                return Fail("Center input cannot be a boolean.", out error);
            case JsonElement jsonElement:
                return TryParseCenterJsonElement(jsonElement, out center, out error);
            case string text:
                return TryParseCenterString(text, out center, out error);
        }

        if (TryExtractDictionaryCoordinates(raw!, out var dictMatched, out var dx, out var dy, out error))
        {
            return ValidateCenterCoordinates(dx, dy, "Center", out center, out error);
        }

        if (dictMatched)
        {
            return false;
        }

        if (raw is IEnumerable sequence && raw is not (string or IDictionary))
        {
            var items = new List<object?>(3);
            foreach (var item in sequence)
            {
                if (items.Count >= 2)
                {
                    return Fail("Center sequence input must contain exactly 2 coordinates [X, Y].", out error);
                }

                items.Add(item);
            }

            if (items.Count != 2)
            {
                return Fail("Center sequence input must contain exactly 2 coordinates [X, Y].", out error);
            }

            if (!TryParseStrictDouble(items[0], out var sx) || !TryParseStrictDouble(items[1], out var sy))
            {
                return Fail("Center sequence input contains invalid or non-finite coordinates.", out error);
            }

            return ValidateCenterCoordinates(sx, sy, "Center", out center, out error);
        }

        if (TryReadReflectionCoordinates(raw!, out var rx, out var ry))
        {
            return ValidateCenterCoordinates(rx, ry, "Center", out center, out error);
        }

        return Fail("Center input port payload could not be parsed as a valid finite 2D point.", out error);
    }

    private static bool TryParseCenterJsonElement(JsonElement element, out Position center, out string error)
    {
        center = new Position(0.0, 0.0);
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var hasX = false;
                var hasY = false;
                var x = 0.0;
                var y = 0.0;
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Equals("X", StringComparison.OrdinalIgnoreCase))
                    {
                        if (hasX || !TryParseStrictDouble(prop.Value, out x))
                        {
                            return Fail("Center JSON object contains duplicate, invalid, or non-finite 'X' coordinate.", out error);
                        }

                        hasX = true;
                    }
                    else if (prop.Name.Equals("Y", StringComparison.OrdinalIgnoreCase))
                    {
                        if (hasY || !TryParseStrictDouble(prop.Value, out y))
                        {
                            return Fail("Center JSON object contains duplicate, invalid, or non-finite 'Y' coordinate.", out error);
                        }

                        hasY = true;
                    }
                }

                if (!hasX || !hasY)
                {
                    return Fail("Center JSON object must contain both 'X' and 'Y' coordinates.", out error);
                }

                return ValidateCenterCoordinates(x, y, "Center", out center, out error);

            case JsonValueKind.Array:
                if (element.GetArrayLength() != 2 ||
                    !TryParseStrictDouble(element[0], out var ax) ||
                    !TryParseStrictDouble(element[1], out var ay))
                {
                    return Fail("Center JSON array must contain exactly 2 finite numeric coordinates [X, Y].", out error);
                }

                return ValidateCenterCoordinates(ax, ay, "Center", out center, out error);

            case JsonValueKind.String:
                return TryParseCenterString(element.GetString(), out center, out error);

            default:
                return Fail("Center JSON payload must be an object, 2-element array, or coordinate string.", out error);
        }
    }

    private static bool TryParseCenterString(string? text, out Position center, out string error)
    {
        center = new Position(0.0, 0.0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail("Center coordinate string cannot be empty.", out error);
        }

        var trimmed = text.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return TryParseCenterJsonElement(doc.RootElement, out center, out error);
            }
            catch (JsonException)
            {
                return Fail("Center JSON string is malformed.", out error);
            }
        }

        if (trimmed.StartsWith('(') && trimmed.EndsWith(')'))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        var parts = trimmed.Split(',');
        if (parts.Length != 2 ||
            !TryParseStrictDoubleString(parts[0], out var x) ||
            !TryParseStrictDoubleString(parts[1], out var y))
        {
            return Fail("Center coordinate string must contain two comma-separated InvariantCulture finite numbers.", out error);
        }

        return ValidateCenterCoordinates(x, y, "Center", out center, out error);
    }

    private static bool TryExtractDictionaryCoordinates(
        object raw,
        out bool isDictionaryType,
        out double x,
        out double y,
        out string error)
    {
        isDictionaryType = false;
        x = 0.0;
        y = 0.0;
        error = string.Empty;

        var entries = new List<(string Key, object? Value)>();
        if (raw is IDictionary legacyDict)
        {
            isDictionaryType = true;
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key != null ? Convert.ToString(entry.Key, CultureInfo.InvariantCulture) : null;
                if (!string.IsNullOrEmpty(key))
                {
                    entries.Add((key, entry.Value));
                }
            }
        }
        else if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            isDictionaryType = true;
            foreach (var kvp in typedPairs)
            {
                entries.Add((kvp.Key, kvp.Value));
            }
        }
        else if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            isDictionaryType = true;
            foreach (var kvp in nullablePairs)
            {
                entries.Add((kvp.Key, kvp.Value));
            }
        }
        else
        {
            return false;
        }

        var hasX = false;
        var hasY = false;
        foreach (var (key, val) in entries)
        {
            if (key.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                if (hasX || !TryParseStrictDouble(val, out x))
                {
                    return Fail("Center dictionary contains duplicate, missing, or non-finite 'X' coordinate.", out error);
                }

                hasX = true;
            }
            else if (key.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                if (hasY || !TryParseStrictDouble(val, out y))
                {
                    return Fail("Center dictionary contains duplicate, missing, or non-finite 'Y' coordinate.", out error);
                }

                hasY = true;
            }
        }

        if (!hasX || !hasY)
        {
            return Fail("Center dictionary must contain non-null 'X' and 'Y' coordinates.", out error);
        }

        return true;
    }

    private static bool TryReadReflectionCoordinates(object instance, out double x, out double y)
    {
        x = double.NaN;
        y = double.NaN;
        if (instance is ValueType && instance.GetType().IsPrimitive)
        {
            return false;
        }

        var type = instance.GetType();
        return TryReadNumericMember(type, instance, "X", out x) &&
               TryReadNumericMember(type, instance, "Y", out y);
    }

    private static bool TryReadNumericMember(Type type, object instance, string memberName, out double value)
    {
        value = double.NaN;
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.CanRead &&
                prop.GetIndexParameters().Length == 0 &&
                prop.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseStrictDouble(prop.GetValue(instance), out value);
            }
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseStrictDouble(field.GetValue(instance), out value);
            }
        }

        return false;
    }

    private static bool TryReadCoordinateParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out double value,
        out string error)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        if (!TryParseStrictDouble(raw, out value))
        {
            return Fail($"Parameter '{paramName}' must be a valid finite InvariantCulture number.", out error);
        }

        if (Math.Abs(value) > MaxCenterCoordinate)
        {
            return Fail($"Parameter '{paramName}' magnitude cannot exceed {MaxCenterCoordinate:G}.", out error);
        }

        error = string.Empty;
        return true;
    }

    private static bool ValidateCenterCoordinates(
        double x,
        double y,
        string sourceLabel,
        out Position center,
        out string error)
    {
        center = new Position(0.0, 0.0);
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return Fail($"{sourceLabel} contains non-finite coordinates (NaN or Infinity).", out error);
        }

        if (Math.Abs(x) > MaxCenterCoordinate || Math.Abs(y) > MaxCenterCoordinate)
        {
            return Fail($"{sourceLabel} coordinate magnitude exceeds maximum safe limit ({MaxCenterCoordinate:G}).", out error);
        }

        center = new Position(x, y);
        error = string.Empty;
        return true;
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictBool(raw, out value);
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case long l and >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case uint ui and <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul and <= int.MaxValue:
                value = (int)ul;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case bool:
                return false;
            case JsonElement { ValueKind: JsonValueKind.Number } jn:
                if (jn.TryGetInt32(out value))
                {
                    return true;
                }

                if (jn.TryGetDouble(out var jd) &&
                    double.IsFinite(jd) &&
                    jd is >= int.MinValue and <= int.MaxValue &&
                    jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }

                return false;
            case string str:
                return TryParseStrictIntString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.String } js:
                return TryParseStrictIntString(js.GetString(), out value);
            default:
                return false;
        }
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case bool:
                return false;
            case JsonElement { ValueKind: JsonValueKind.Number } jn when jn.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case string str:
                return TryParseStrictDoubleString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.String } js:
                return TryParseStrictDoubleString(js.GetString(), out value);
            default:
                return false;
        }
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
            case string str:
                return bool.TryParse(str.Trim(), out value);
            case JsonElement { ValueKind: JsonValueKind.String } js:
                var text = js.GetString();
                return text != null && bool.TryParse(text.Trim(), out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble) &&
            double.IsFinite(parsedDouble) &&
            parsedDouble is >= int.MinValue and <= int.MaxValue &&
            parsedDouble == Math.Truncate(parsedDouble))
        {
            value = (int)parsedDouble;
            return true;
        }

        return false;
    }

    private static bool TryParseStrictDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool found,
        out object? rawValue,
        out string error)
    {
        found = false;
        rawValue = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var kvp in inputs)
        {
            if (!kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous case-conflicting input keys '{matchedKey}' and '{kvp.Key}' for port '{portName}'.";
                return false;
            }

            matchedKey = kvp.Key;
            rawValue = kvp.Value;
            found = true;
        }

        return true;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class PolarUnwrapImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Cv2.WarpPolar and Cv2.Remap linear interpolation resample 1/3/4-channel images natively while preserving source depth and channel count.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero.",
            "E2_OPERATOR_AND_PACKAGE_TESTS"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout; expected 1, 3, or 4 channels.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_OPERATOR_AND_PACKAGE_TESTS"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Unsupported bit depth for polar annular unwrap resampling; admitted depths are CV_8U, CV_16U, and CV_32F.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_OPERATOR_AND_PACKAGE_TESTS"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, and CV_32F images for 1, 3, and 4 channels with native precision preservation.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
