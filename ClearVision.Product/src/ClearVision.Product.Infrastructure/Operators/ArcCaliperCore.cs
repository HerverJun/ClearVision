// ArcCaliperCore.cs
// 圆弧卡尺算子纯托管核心逻辑与图像契约（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ArcCaliperSelectionMode { Strongest = 0, Innermost = 1, Outermost = 2, ClosestToNominal = 3 }

internal readonly record struct ArcCaliperScanParameters(
    double AngleStep, double SearchHalfLength, double AveragingThickness,
    double MinEdgeContrast, ArcCaliperSelectionMode SelectionMode);

internal readonly record struct ArcCaliperScanInputs(
    int CenterX, int CenterY, int Radius, double NormalizedStartAngle, double ArcSpan, string Polarity);

internal static class ArcCaliperCore
{
    public const double DefaultAngleStep = 1.0, MinAngleStep = 0.1, MaxAngleStep = 90.0;
    public const double DefaultSearchHalfLength = 6.0, MinSearchHalfLength = 2.0, MaxSearchHalfLength = 200.0;
    public const double DefaultAveragingThickness = 5.0, MinAveragingThickness = 1.0, MaxAveragingThickness = 50.0;
    public const double DefaultMinEdgeContrast = 6.0, MinMinEdgeContrast = 1.0, MaxMinEdgeContrast = 255.0;
    public const string DefaultSelectionMode = "Strongest";
    public const double DefaultStartAngle = 0.0, DefaultEndAngle = 360.0;
    public const string DefaultTransition = "all";
    private const double AngleEpsilon = 1e-6;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        if (!TryResolveParameters(@operator, out _, out var error))
            return ValidationResult.Invalid(error);

        if (!TryValidateOptionalGeometryParameters(@operator, out var geomError))
            return ValidationResult.Invalid(geomError);

        return ValidationResult.Valid();
    }

    private static bool TryValidateOptionalGeometryParameters(Operator @operator, out string error)
    {
        error = string.Empty;
        var rawCx = FindRawParameter(@operator, "CenterX");
        if (rawCx is not (null or JsonElement { ValueKind: JsonValueKind.Null }) && !TryParseStrictInt(rawCx, out _))
            return Fail("CenterX must be a finite integer.", out error);

        var rawCy = FindRawParameter(@operator, "CenterY");
        if (rawCy is not (null or JsonElement { ValueKind: JsonValueKind.Null }) && !TryParseStrictInt(rawCy, out _))
            return Fail("CenterY must be a finite integer.", out error);

        var rawRad = FindRawParameter(@operator, "Radius");
        if (rawRad is not (null or JsonElement { ValueKind: JsonValueKind.Null }))
        {
            if (!TryParseStrictInt(rawRad, out var paramRadius) || paramRadius < 0)
                return Fail("Radius must be a non-negative integer (0 for auto fallback).", out error);
        }

        if (!TryReadDouble(FindRawParameter(@operator, "StartAngle"), DefaultStartAngle, out var startAngle) ||
            !TryReadDouble(FindRawParameter(@operator, "EndAngle"), DefaultEndAngle, out var endAngle))
            return Fail("StartAngle and EndAngle must be finite.", out error);

        var arcSpan = ComputePositiveArcSpanDegrees(startAngle, endAngle);
        if (!double.IsFinite(arcSpan) || arcSpan <= AngleEpsilon)
            return Fail("Arc span must be a finite angle greater than zero.", out error);

        if (!TryReadString(FindRawParameter(@operator, "Transition"), DefaultTransition, out var rawTransition) ||
            !TryParseTransitionPolarity(rawTransition, out _))
            return Fail("Transition must be 'all' ('both'), 'positive' ('darktolight'), or 'negative' ('lighttodark').", out error);

        return true;
    }

    public static bool TryResolveParameters(Operator @operator, out ArcCaliperScanParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadDouble(FindRawParameter(@operator, "AngleStep"), DefaultAngleStep, out var angleStep) ||
            angleStep < MinAngleStep || angleStep > MaxAngleStep)
            return Fail("AngleStep must be a finite number within [0.1, 90.0].", out error);

        if (!TryReadDouble(FindRawParameter(@operator, "SearchHalfLength"), DefaultSearchHalfLength, out var searchHalfLength) ||
            searchHalfLength < MinSearchHalfLength || searchHalfLength > MaxSearchHalfLength)
            return Fail("SearchHalfLength must be a finite number within [2.0, 200.0].", out error);

        if (!TryReadDouble(FindRawParameter(@operator, "AveragingThickness"), DefaultAveragingThickness, out var averagingThickness) ||
            averagingThickness < MinAveragingThickness || averagingThickness > MaxAveragingThickness)
            return Fail("AveragingThickness must be a finite number within [1.0, 50.0].", out error);

        if (!TryReadDouble(FindRawParameter(@operator, "MinEdgeContrast"), DefaultMinEdgeContrast, out var minEdgeContrast) ||
            minEdgeContrast < MinMinEdgeContrast || minEdgeContrast > MaxMinEdgeContrast)
            return Fail("MinEdgeContrast must be a finite number within [1.0, 255.0].", out error);

        if (!TryReadString(FindRawParameter(@operator, "SelectionMode"), DefaultSelectionMode, out var rawSelectionMode) ||
            !TryParseSelectionMode(rawSelectionMode, out var selectionMode))
            return Fail("SelectionMode must be Strongest, Innermost, Outermost, or ClosestToNominal.", out error);

        parameters = new ArcCaliperScanParameters(
            angleStep, searchHalfLength, averagingThickness, minEdgeContrast, selectionMode);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveInputs(
        Dictionary<string, object>? inputs, int imageWidth, int imageHeight,
        out ArcCaliperScanInputs resolved, out string error) =>
        TryResolveInputs(@operator: null, inputs, imageWidth, imageHeight, out resolved, out error);

    public static bool TryResolveInputs(
        Operator? @operator, Dictionary<string, object>? inputs, int imageWidth, int imageHeight,
        out ArcCaliperScanInputs resolved, out string error)
    {
        resolved = default;

        var rawRadiusPort = FindRawInput(inputs, "Radius");
        var hasRadiusPort = rawRadiusPort is not (null or JsonElement { ValueKind: JsonValueKind.Null });
        var rawRadiusParam = @operator != null ? FindRawParameter(@operator, "Radius") : null;
        var paramRadius = 0;
        if (rawRadiusParam is not (null or JsonElement { ValueKind: JsonValueKind.Null }))
        {
            if (!TryParseStrictInt(rawRadiusParam, out paramRadius) || paramRadius < 0)
                return Fail("Radius must be a non-negative integer (0 for auto fallback).", out error);
        }

        var useGeometryParams = !hasRadiusPort && paramRadius > 0;

        var rawCx = FindRawInput(inputs, "CenterX");
        var effectiveCxRaw = rawCx is not (null or JsonElement { ValueKind: JsonValueKind.Null })
            ? rawCx
            : (useGeometryParams && @operator != null ? FindRawParameter(@operator, "CenterX") : null);
        if (!TryReadInt(effectiveCxRaw, imageWidth / 2, out var cx))
            return Fail("CenterX must be a finite integer.", out error);

        var rawCy = FindRawInput(inputs, "CenterY");
        var effectiveCyRaw = rawCy is not (null or JsonElement { ValueKind: JsonValueKind.Null })
            ? rawCy
            : (useGeometryParams && @operator != null ? FindRawParameter(@operator, "CenterY") : null);
        if (!TryReadInt(effectiveCyRaw, imageHeight / 2, out var cy))
            return Fail("CenterY must be a finite integer.", out error);

        int radius;
        if (hasRadiusPort)
        {
            if (!TryReadInt(rawRadiusPort, Math.Min(imageWidth, imageHeight) / 4, out radius))
                return Fail("Radius must be a finite integer greater than zero.", out error);
        }
        else if (paramRadius > 0)
        {
            radius = paramRadius;
        }
        else
        {
            radius = Math.Min(imageWidth, imageHeight) / 4;
        }

        if (radius <= 0)
            return Fail("Radius must be greater than zero.", out error);

        var rawStart = FindRawInput(inputs, "StartAngle") ?? (@operator != null ? FindRawParameter(@operator, "StartAngle") : null);
        var rawEnd = FindRawInput(inputs, "EndAngle") ?? (@operator != null ? FindRawParameter(@operator, "EndAngle") : null);
        if (!TryReadDouble(rawStart, DefaultStartAngle, out var startAngle) ||
            !TryReadDouble(rawEnd, DefaultEndAngle, out var endAngle))
            return Fail("StartAngle and EndAngle must be finite.", out error);

        var normalizedStartAngle = NormalizeAngleDegrees(startAngle);
        var arcSpan = ComputePositiveArcSpanDegrees(startAngle, endAngle);
        if (!double.IsFinite(normalizedStartAngle) || !double.IsFinite(arcSpan) || arcSpan <= AngleEpsilon)
            return Fail("Arc span must be a finite angle greater than zero.", out error);

        var rawTrans = FindRawInput(inputs, "Transition") ?? (@operator != null ? FindRawParameter(@operator, "Transition") : null);
        if (!TryReadString(rawTrans, DefaultTransition, out var rawTransition) ||
            !TryParseTransitionPolarity(rawTransition, out var polarity))
            return Fail("Transition must be 'all' ('both'), 'positive' ('darktolight'), or 'negative' ('lighttodark').", out error);

        resolved = new ArcCaliperScanInputs(cx, cy, radius, normalizedStartAngle, arcSpan, polarity);
        error = string.Empty;
        return true;
    }

    public static bool TryParseTransitionPolarity(string? rawTransition, out string polarity)
    {
        polarity = string.Empty;
        if (string.IsNullOrWhiteSpace(rawTransition)) return false;
        var t = rawTransition.Trim();
        if (t.Equals("all", StringComparison.OrdinalIgnoreCase) || t.Equals("both", StringComparison.OrdinalIgnoreCase))
        {
            polarity = "Both";
            return true;
        }
        if (t.Equals("positive", StringComparison.OrdinalIgnoreCase) || t.Equals("darktolight", StringComparison.OrdinalIgnoreCase))
        {
            polarity = "DarkToLight";
            return true;
        }
        if (t.Equals("negative", StringComparison.OrdinalIgnoreCase) || t.Equals("lighttodark", StringComparison.OrdinalIgnoreCase))
        {
            polarity = "LightToDark";
            return true;
        }
        return false;
    }

    public static bool TryParseSelectionMode(string? rawMode, out ArcCaliperSelectionMode mode)
    {
        mode = ArcCaliperSelectionMode.Strongest;
        if (string.IsNullOrWhiteSpace(rawMode)) return false;
        var t = rawMode.Trim();
        if (t.Equals("Strongest", StringComparison.OrdinalIgnoreCase)) { mode = ArcCaliperSelectionMode.Strongest; return true; }
        if (t.Equals("Innermost", StringComparison.OrdinalIgnoreCase)) { mode = ArcCaliperSelectionMode.Innermost; return true; }
        if (t.Equals("Outermost", StringComparison.OrdinalIgnoreCase)) { mode = ArcCaliperSelectionMode.Outermost; return true; }
        if (t.Equals("ClosestToNominal", StringComparison.OrdinalIgnoreCase)) { mode = ArcCaliperSelectionMode.ClosestToNominal; return true; }
        return false;
    }

    public static double NormalizeAngleDegrees(double angle)
    {
        if (!double.IsFinite(angle)) return double.NaN;
        var normalized = angle % 360.0;
        return normalized < 0.0 ? normalized + 360.0 : normalized;
    }

    public static double ComputePositiveArcSpanDegrees(double startAngle, double endAngle)
    {
        if (!double.IsFinite(startAngle) || !double.IsFinite(endAngle)) return double.NaN;
        var rawSpan = endAngle - startAngle;
        if (!double.IsFinite(rawSpan)) return double.NaN;
        if (Math.Abs(rawSpan) <= AngleEpsilon) return 0.0;
        if (Math.Abs(rawSpan) > 360.0)
        {
            rawSpan %= 360.0;
            if (Math.Abs(rawSpan) <= AngleEpsilon) return 360.0;
        }
        while (rawSpan < 0.0) rawSpan += 360.0;
        return rawSpan;
    }

    public static double[] BuildSampleAnglesDegrees(double normalizedStartAngle, double arcSpan, double angleStep)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(arcSpan / angleStep));
        var count = arcSpan >= 360.0 - AngleEpsilon ? steps : steps + 1;
        var angles = new double[count];
        for (var i = 0; i < count; i++)
            angles[i] = normalizedStartAngle + (arcSpan * i / steps);
        return angles;
    }

    public static int ComputeSampleCount(double searchHalfLength) =>
        Math.Max(17, (2 * (int)Math.Ceiling(searchHalfLength * 2.5)) + 3);

    public static (double StartX, double StartY, double EndX, double EndY) ComputeRadialScanEndpoints(
        int cx, int cy, int radius, double angleRadians, double searchHalfLength)
    {
        var dx = Math.Cos(angleRadians);
        var dy = Math.Sin(angleRadians);
        var px = cx + (radius * dx);
        var py = cy + (radius * dy);
        return (px - (dx * searchHalfLength), py - (dy * searchHalfLength),
                px + (dx * searchHalfLength), py + (dy * searchHalfLength));
    }

    public static bool IsBandWithinImage(
        int width, int height, double startX, double startY, double endX, double endY, double averagingThickness)
    {
        if (width <= 0 || height <= 0 ||
            !double.IsFinite(startX) || !double.IsFinite(startY) ||
            !double.IsFinite(endX) || !double.IsFinite(endY) ||
            !double.IsFinite(averagingThickness) || averagingThickness < 0.0)
            return false;

        var dx = endX - startX;
        var dy = endY - startY;
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        if (length <= 1e-9) return IsPointWithinImage(width, height, startX, startY);

        var halfThickness = averagingThickness > 1.0 ? averagingThickness * 0.5 : 0.0;
        var offsetX = (-dy / length) * halfThickness;
        var offsetY = (dx / length) * halfThickness;

        return IsPointWithinImage(width, height, startX + offsetX, startY + offsetY) &&
               IsPointWithinImage(width, height, startX - offsetX, startY - offsetY) &&
               IsPointWithinImage(width, height, endX + offsetX, endY + offsetY) &&
               IsPointWithinImage(width, height, endX - offsetX, endY - offsetY);
    }

    public static bool TrySelectEdge(
        IReadOnlyList<IndustrialCaliperEdge> edges, ArcCaliperSelectionMode selectionMode,
        int sampleCount, out IndustrialCaliperEdge selected)
    {
        if (edges.Count == 0) { selected = default; return false; }

        var nominalPosition = (Math.Max(sampleCount, 2) - 1) * 0.5;
        selected = edges[0];
        for (var i = 1; i < edges.Count; i++)
        {
            var c = edges[i];
            var take = selectionMode switch
            {
                ArcCaliperSelectionMode.Innermost =>
                    c.Position < selected.Position - 1e-12 ||
                    (Math.Abs(c.Position - selected.Position) <= 1e-12 && c.Strength > selected.Strength),
                ArcCaliperSelectionMode.Outermost =>
                    c.Position > selected.Position + 1e-12 ||
                    (Math.Abs(c.Position - selected.Position) <= 1e-12 && c.Strength > selected.Strength),
                ArcCaliperSelectionMode.ClosestToNominal =>
                    Math.Abs(c.Position - nominalPosition) < Math.Abs(selected.Position - nominalPosition) - 1e-12 ||
                    (Math.Abs(Math.Abs(c.Position - nominalPosition) - Math.Abs(selected.Position - nominalPosition)) <= 1e-12 &&
                     c.Strength > selected.Strength),
                _ =>
                    c.Strength > selected.Strength + 1e-12 ||
                    (Math.Abs(c.Strength - selected.Strength) <= 1e-12 &&
                     Math.Abs(c.Position - nominalPosition) < Math.Abs(selected.Position - nominalPosition))
            };
            if (take) selected = c;
        }
        return true;
    }

    public static bool TrySelectEdge(
        IReadOnlyList<CaliperDetectedEdge> edges, ArcCaliperSelectionMode selectionMode,
        int sampleCount, out CaliperDetectedEdge selected)
    {
        if (edges.Count == 0) { selected = default; return false; }

        var nominalPosition = (Math.Max(sampleCount, 2) - 1) * 0.5;
        selected = edges[0];
        for (var i = 1; i < edges.Count; i++)
        {
            var c = edges[i];
            var take = selectionMode switch
            {
                ArcCaliperSelectionMode.Innermost =>
                    c.SamplePosition < selected.SamplePosition - 1e-12 ||
                    (Math.Abs(c.SamplePosition - selected.SamplePosition) <= 1e-12 && c.Strength > selected.Strength),
                ArcCaliperSelectionMode.Outermost =>
                    c.SamplePosition > selected.SamplePosition + 1e-12 ||
                    (Math.Abs(c.SamplePosition - selected.SamplePosition) <= 1e-12 && c.Strength > selected.Strength),
                ArcCaliperSelectionMode.ClosestToNominal =>
                    Math.Abs(c.SamplePosition - nominalPosition) < Math.Abs(selected.SamplePosition - nominalPosition) - 1e-12 ||
                    (Math.Abs(Math.Abs(c.SamplePosition - nominalPosition) - Math.Abs(selected.SamplePosition - nominalPosition)) <= 1e-12 &&
                     c.Strength > selected.Strength),
                _ =>
                    c.Strength > selected.Strength + 1e-12 ||
                    (Math.Abs(c.Strength - selected.Strength) <= 1e-12 &&
                     Math.Abs(c.SamplePosition - nominalPosition) < Math.Abs(selected.SamplePosition - nominalPosition))
            };
            if (take) selected = c;
        }
        return true;
    }

    public static bool TryDetectAndSelectEdge(
        IReadOnlyList<double> profile,
        double searchHalfLength,
        string polarity,
        ArcCaliperScanParameters scanParams,
        CancellationToken cancellationToken,
        out CaliperDetectedEdge selectedEdge)
    {
        selectedEdge = default;
        if (profile.Count < 5 || !double.IsFinite(searchHalfLength) || searchHalfLength <= 0.0)
        {
            return false;
        }

        var samplePitchPx = (2.0 * searchHalfLength) / Math.Max(profile.Count - 1, 1);
        var adaptiveFloor = Math.Min(4.0, scanParams.MinEdgeContrast);
        var threshold = Math.Max(
            scanParams.MinEdgeContrast,
            CaliperMeasurementEngine.EstimateStepEdgeThreshold(profile, samplePitchPx, sigmaPx: 1.2, minimumThreshold: adaptiveFloor));

        var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(
                EdgeThreshold: threshold,
                Polarity: polarity,
                SigmaPx: 1.2,
                SamplePitchPx: samplePitchPx),
            cancellationToken);

        return TrySelectEdge(edges, scanParams.SelectionMode, profile.Count, out selectedEdge);
    }

    public static double ComputeMeasuredRadius(double centerX, double centerY, double pointX, double pointY)
    {
        var dx = pointX - centerX;
        var dy = pointY - centerY;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public static (double Scale, double Shift) ComputeWorkingDomainTransform(double minValue, double maxValue)
    {
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
            throw new InvalidOperationException("Image contains non-finite pixel values.");
        if (maxValue <= minValue) return (0.0, 0.0);
        var scale = 255.0 / (maxValue - minValue);
        return (scale, -minValue * scale);
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        switch (raw)
        {
            case int i: value = i; return true;
            case short s: value = s; return true;
            case sbyte sb: value = sb; return true;
            case byte b: value = b; return true;
            case ushort us: value = us; return true;
            case uint ui when ui <= int.MaxValue: value = (int)ui; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case ulong ul when ul <= int.MaxValue: value = (int)ul; return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d; return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f; return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec; return true;
            case string str when int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value)) return true;
                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }
                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi; return true;
            default: value = default; return false;
        }
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s: value = s; return true;
            case sbyte sb: value = sb; return true;
            case byte b: value = b; return true;
            case ushort us: value = us; return true;
            case uint ui: value = ui; return true;
            case ulong ul: value = ul; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd; return double.IsFinite(jsd);
            default: value = double.NaN; return false;
        }
    }

    private static bool TryReadInt(object? raw, int defaultValue, out int value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        return TryParseStrictInt(raw, out value);
    }

    private static bool TryReadDouble(object? raw, double defaultValue, out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryReadString(object? raw, string defaultValue, out string value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        if (raw is string text) { value = text.Trim(); return value.Length > 0; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = (je.GetString() ?? string.Empty).Trim(); return value.Length > 0; }
        value = string.Empty;
        return false;
    }

    private static object? FindRawInput(Dictionary<string, object>? inputs, string key) =>
        inputs != null && inputs.TryGetValue(key, out var raw) ? raw : null;

    private static object? FindRawParameter(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool IsPointWithinImage(int width, int height, double x, double y) =>
        x >= 0.0 && x <= width - 1.0 && y >= 0.0 && y <= height - 1.0;

    private static bool Fail(string message, out string error) { error = message; return false; }
}

public sealed class ArcCaliperImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default", depth, ch,
                    "8U C1 samples native CV_8UC1 directly; C3/C4 convert to grayscale; 16U/32F scale affinely to [0, 255] CV_32FC1 working domain.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && ch == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; 16U/32F gray -> per-image affine range scaling to [0, 255] CV_32FC1 (constant image maps to 0f).",
                    "Visualization Image output is always CV_8UC3; Points coordinates and Radius are subpixel geometry.",
                    "0..255 edge contrast working domain across CV_8UC1 and CV_32FC1.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout; expected 1, 3, or 4 channels.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var ch in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, ch, "Unsupported bit depth for arc caliper radial profile sampling.", "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA images.",
            "Explicit color-to-gray conversion (BGR/BGRA -> Gray); CV_8U remains native CV_8UC1 while CV_16U and CV_32F convert via per-image affine range scaling to [0, 255] CV_32FC1.",
            "Visualization Image output is always CV_8UC3.",
            "0..255 edge contrast working domain across CV_8UC1 and CV_32FC1.",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before native execution.",
            "Not applicable.", ImageContractInputValuePolicy.Any, code, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
