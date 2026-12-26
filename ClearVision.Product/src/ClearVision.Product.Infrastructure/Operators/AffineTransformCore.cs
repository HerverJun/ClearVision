// AffineTransformCore.cs
// 零 OpenCV 依赖的仿射变换纯托管核心与图像输入契约提供器

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum AffineTransformMode { RotateScaleTranslate = 0, ThreePoint = 1 }

internal readonly record struct AffinePoint2D(double X, double Y);

internal sealed record AffineTransformSettings(
    AffineTransformMode Mode, int OutputWidth, int OutputHeight,
    double AngleDegrees, double Scale, double TranslateX, double TranslateY,
    IReadOnlyList<AffinePoint2D> SrcPoints, IReadOnlyList<AffinePoint2D> DstPoints);

internal static class AffineTransformCore
{
    public const string DefaultMode = "RotateScaleTranslate";
    public const string DefaultControlPointsJson = "[[0,0],[100,0],[0,100]]";
    public const double DefaultAngle = 0.0, MinAngle = -3600.0, MaxAngle = 3600.0;
    public const double DefaultScale = 1.0, MinScale = 0.001, MaxScale = 1000.0;
    public const double DefaultTranslate = 0.0, MinTranslate = -100000.0, MaxTranslate = 100000.0;
    public const int DefaultOutputDimension = 0, MinOutputDimension = 0, MaxOutputDimension = 10000;

    private const double CoincidentDistanceSqThreshold = 1e-12;
    private const double MinAbsoluteTwiceArea = 1e-6;
    private const double MinAltitudePx = 1e-6;
    private const double MinSingularDeterminant = 1e-12;

    public static AffineTransformMode? ResolveMode(object? raw)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) return AffineTransformMode.RotateScaleTranslate;
        var text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };
        if (text is null) return null;
        var pipeIdx = text.IndexOf('|', StringComparison.Ordinal);
        if (pipeIdx >= 0) text = text[..pipeIdx];
        return text.Trim().ToLowerInvariant() switch
        {
            "rotatescaletranslate" => AffineTransformMode.RotateScaleTranslate,
            "threepoint" => AffineTransformMode.ThreePoint,
            _ => null
        };
    }

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveSettings(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveSettings(Operator @operator, out AffineTransformSettings settings, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = null!;
        error = string.Empty;

        if (!TryValidateUniqueParameters(@operator, out error))
            return false;

        var resolvedMode = ResolveMode(FindRawParameterValue(@operator, "Mode"));
        if (resolvedMode is null)
            return Fail("Mode must be ThreePoint or RotateScaleTranslate.", out error);

        if (!TryReadStrictIntParam(@operator, "OutputWidth", DefaultOutputDimension, out var outputWidth) ||
            outputWidth < MinOutputDimension || outputWidth > MaxOutputDimension)
            return Fail($"OutputWidth must be an integer between {MinOutputDimension} and {MaxOutputDimension}.", out error);

        if (!TryReadStrictIntParam(@operator, "OutputHeight", DefaultOutputDimension, out var outputHeight) ||
            outputHeight < MinOutputDimension || outputHeight > MaxOutputDimension)
            return Fail($"OutputHeight must be an integer between {MinOutputDimension} and {MaxOutputDimension}.", out error);

        if (resolvedMode.Value == AffineTransformMode.ThreePoint)
        {
            var srcRaw = FindRawParameterValue(@operator, "SrcPoints") ?? DefaultControlPointsJson;
            var dstRaw = FindRawParameterValue(@operator, "DstPoints") ?? DefaultControlPointsJson;

            if (!TryParsePoints(srcRaw, out var srcPoints, out var srcError) || srcPoints.Length < 3)
                return Fail($"SrcPoints must contain at least 3 points. {srcError}".Trim(), out error);

            if (!TryParsePoints(dstRaw, out var dstPoints, out var dstError) || dstPoints.Length < 3)
                return Fail($"DstPoints must contain at least 3 points. {dstError}".Trim(), out error);

            var srcTriplet = new[] { srcPoints[0], srcPoints[1], srcPoints[2] };
            var dstTriplet = new[] { dstPoints[0], dstPoints[1], dstPoints[2] };
            if (!TryBuildThreePointMatrix(srcTriplet, dstTriplet, out _, out error))
                return false;

            settings = new AffineTransformSettings(
                AffineTransformMode.ThreePoint, outputWidth, outputHeight,
                DefaultAngle, DefaultScale, DefaultTranslate, DefaultTranslate, srcTriplet, dstTriplet);
            return true;
        }

        if (!TryReadStrictDoubleParam(@operator, "Angle", DefaultAngle, out var angle) || angle < MinAngle || angle > MaxAngle)
            return Fail($"Angle must be a finite number between {MinAngle} and {MaxAngle}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "Scale", DefaultScale, out var scale))
            return Fail("Scale must be a finite number.", out error);
        if (scale <= 0.0)
            return Fail("Scale must be greater than 0.", out error);
        if (scale < MinScale || scale > MaxScale)
            return Fail($"Scale must be between {MinScale} and {MaxScale}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "TranslateX", DefaultTranslate, out var tx) || tx < MinTranslate || tx > MaxTranslate)
            return Fail($"TranslateX must be a finite number between {MinTranslate} and {MaxTranslate}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "TranslateY", DefaultTranslate, out var ty) || ty < MinTranslate || ty > MaxTranslate)
            return Fail($"TranslateY must be a finite number between {MinTranslate} and {MaxTranslate}.", out error);

        settings = new AffineTransformSettings(
            AffineTransformMode.RotateScaleTranslate, outputWidth, outputHeight,
            angle, scale, tx, ty, Array.Empty<AffinePoint2D>(), Array.Empty<AffinePoint2D>());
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
            int i => AssignInt(i, out value),
            short s => AssignInt(s, out value),
            ushort us => AssignInt(us, out value),
            byte b => AssignInt(b, out value),
            sbyte sb => AssignInt(sb, out value),
            long l when l >= int.MinValue && l <= int.MaxValue => AssignInt((int)l, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je => je.TryGetInt32(out value),
            JsonElement { ValueKind: JsonValueKind.String } je =>
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            string str => int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    public static bool TryParsePoints(object? raw, out AffinePoint2D[] points, out string error)
    {
        points = Array.Empty<AffinePoint2D>();
        error = string.Empty;
        if (raw is null) return Fail("Point input is empty.", out error);

        if (raw is string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return Fail("JSON is empty.", out error);
            try
            {
                using var doc = JsonDocument.Parse(json);
                return TryParseJsonArray(doc.RootElement, out points, out error);
            }
            catch (JsonException ex)
            {
                return Fail($"Invalid point JSON: {ex.Message}", out error);
            }
        }

        if (raw is JsonElement je)
        {
            return je.ValueKind == JsonValueKind.String
                ? TryParsePoints(je.GetString(), out points, out error)
                : TryParseJsonArray(je, out points, out error);
        }

        return raw is IEnumerable enumerable
            ? TryParseSequence(enumerable, out points, out error)
            : Fail("Point input must be a JSON array or point collection.", out error);
    }

    public static bool TryEnsureNonCollinear(IReadOnlyList<AffinePoint2D> points, string label, out string error)
    {
        error = string.Empty;
        if (points is null || points.Count < 3)
            return Fail($"{label} must contain at least 3 points.", out error);

        var (p0, p1, p2) = (points[0], points[1], points[2]);
        if (!double.IsFinite(p0.X) || !double.IsFinite(p0.Y) ||
            !double.IsFinite(p1.X) || !double.IsFinite(p1.Y) ||
            !double.IsFinite(p2.X) || !double.IsFinite(p2.Y))
            return Fail($"{label} contains non-finite coordinates.", out error);

        var (dx01, dy01) = (p1.X - p0.X, p1.Y - p0.Y);
        var (dx02, dy02) = (p2.X - p0.X, p2.Y - p0.Y);
        var (dx12, dy12) = (p2.X - p1.X, p2.Y - p1.Y);
        var (d01Sq, d02Sq, d12Sq) = ((dx01 * dx01) + (dy01 * dy01), (dx02 * dx02) + (dy02 * dy02), (dx12 * dx12) + (dy12 * dy12));
        if (d01Sq <= CoincidentDistanceSqThreshold || d02Sq <= CoincidentDistanceSqThreshold || d12Sq <= CoincidentDistanceSqThreshold)
            return Fail($"{label} contains duplicate or coincident points.", out error);

        var twiceArea = (dx01 * dy02) - (dx02 * dy01);
        var maxEdgeLength = Math.Sqrt(Math.Max(d01Sq, Math.Max(d02Sq, d12Sq)));
        var areaThreshold = Math.Max(MinAbsoluteTwiceArea, MinAltitudePx * maxEdgeLength);
        return double.IsFinite(twiceArea) && double.IsFinite(areaThreshold) && Math.Abs(twiceArea) > areaThreshold
            || Fail($"{label} is degenerate (collinear points).", out error);
    }

    public static bool TryBuildThreePointMatrix(
        IReadOnlyList<AffinePoint2D> srcPoints, IReadOnlyList<AffinePoint2D> dstPoints,
        out double[][] matrix, out string error)
    {
        matrix = Array.Empty<double[]>();
        if (!TryEnsureNonCollinear(srcPoints, "SrcPoints", out error) || !TryEnsureNonCollinear(dstPoints, "DstPoints", out error))
            return false;

        var (s0, s1, s2) = (srcPoints[0], srcPoints[1], srcPoints[2]);
        var (d0, d1, d2) = (dstPoints[0], dstPoints[1], dstPoints[2]);
        var (dx1, dy1, dx2, dy2) = (s1.X - s0.X, s1.Y - s0.Y, s2.X - s0.X, s2.Y - s0.Y);
        var det = (dx1 * dy2) - (dx2 * dy1);
        var (du1, dv1, du2, dv2) = (d1.X - d0.X, d1.Y - d0.Y, d2.X - d0.X, d2.Y - d0.Y);

        var m00 = ((du1 * dy2) - (du2 * dy1)) / det;
        var m01 = ((dx1 * du2) - (dx2 * du1)) / det;
        var m02 = d0.X - (m00 * s0.X) - (m01 * s0.Y);
        var m10 = ((dv1 * dy2) - (dv2 * dy1)) / det;
        var m11 = ((dx1 * dv2) - (dx2 * dv1)) / det;
        var m12 = d0.Y - (m10 * s0.X) - (m11 * s0.Y);

        var candidate = new[] { new[] { m00, m01, m02 }, new[] { m10, m11, m12 } };
        if (!TryValidateAffineMatrix(candidate, out error)) return false;
        matrix = candidate;
        return true;
    }

    public static bool TryBuildRotateScaleTranslateMatrix(
        int sourceWidth, int sourceHeight, double angleDegrees, double scale, double translateX, double translateY,
        out double[][] matrix, out string error)
    {
        matrix = Array.Empty<double[]>();
        if (sourceWidth <= 0 || sourceHeight <= 0 ||
            !double.IsFinite(angleDegrees) || !double.IsFinite(scale) || scale <= 0.0 ||
            !double.IsFinite(translateX) || !double.IsFinite(translateY))
            return Fail("RotateScaleTranslate parameters or source dimensions are invalid.", out error);

        var (centerX, centerY) = (sourceWidth * 0.5, sourceHeight * 0.5);
        var radians = angleDegrees * (Math.PI / 180.0);
        var (alpha, beta) = (Math.Cos(radians) * scale, Math.Sin(radians) * scale);
        var candidate = new[]
        {
            new[] { alpha, beta, ((1.0 - alpha) * centerX) - (beta * centerY) + translateX },
            new[] { -beta, alpha, (beta * centerX) + ((1.0 - alpha) * centerY) + translateY }
        };

        if (!TryValidateAffineMatrix(candidate, out error)) return false;
        matrix = candidate;
        return true;
    }

    public static bool TryValidateAffineMatrix(double[][]? matrix, out string error)
    {
        error = string.Empty;
        if (matrix is not [{ Length: 3 } row0, { Length: 3 } row1])
            return Fail("Affine matrix is invalid.", out error);

        if (!double.IsFinite(row0[0]) || !double.IsFinite(row0[1]) || !double.IsFinite(row0[2]) ||
            !double.IsFinite(row1[0]) || !double.IsFinite(row1[1]) || !double.IsFinite(row1[2]))
            return Fail("Affine matrix contains non-finite values.", out error);

        var det = (row0[0] * row1[1]) - (row0[1] * row1[0]);
        return (double.IsFinite(det) && Math.Abs(det) > MinSingularDeterminant)
            || Fail("Affine matrix is singular or near-singular.", out error);
    }

    private static bool Fail(string message, out string error) { error = message; return false; }

    private static bool TryParseInvariantDoubleString(string? text, out double value) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value);

    private static bool AssignFiniteDouble(double source, out double target) { target = source; return double.IsFinite(source); }
    private static bool AssignInt(int source, out int target) { target = source; return true; }

    private static bool TryValidateUniqueParameters(Operator @operator, out string error)
    {
        error = string.Empty;
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (param is null || string.IsNullOrEmpty(param.Name))
            {
                continue;
            }

            if (seen.TryGetValue(param.Name, out var existing))
            {
                error = $"Duplicate or case-colliding parameter '{existing}' and '{param.Name}'.";
                return false;
            }

            seen[param.Name] = param.Name;
        }

        return true;
    }

    private static object? FindRawParameterValue(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.GetValue();

    private static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var raw = FindRawParameterValue(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        return TryParseStrictInt(raw, out value);
    }

    private static bool TryParseJsonArray(JsonElement root, out AffinePoint2D[] points, out string error)
    {
        points = Array.Empty<AffinePoint2D>();
        return root.ValueKind == JsonValueKind.Array
            ? TryParseSequence(root.EnumerateArray().Cast<object?>(), out points, out error)
            : Fail("JSON root must be an array.", out error);
    }

    private static bool TryParseSequence(IEnumerable items, out AffinePoint2D[] points, out string error)
    {
        points = Array.Empty<AffinePoint2D>();
        error = string.Empty;
        var parsed = new List<AffinePoint2D>();
        var index = 0;
        foreach (var item in items)
        {
            if (!TryParsePointObject(item, index, out var pt, out error)) return false;
            parsed.Add(pt);
            index++;
        }

        if (parsed.Count == 0) return Fail("Point array is empty.", out error);
        points = parsed.ToArray();
        return true;
    }

    private static bool TryParsePointObject(object? item, int index, out AffinePoint2D point, out string error)
    {
        point = default;
        error = string.Empty;
        switch (item)
        {
            case AffinePoint2D ap when double.IsFinite(ap.X) && double.IsFinite(ap.Y):
                point = ap;
                return true;
            case Position pos when double.IsFinite(pos.X) && double.IsFinite(pos.Y):
                point = new AffinePoint2D(pos.X, pos.Y);
                return true;
            case JsonElement { ValueKind: JsonValueKind.Array } je when je.GetArrayLength() >= 2 &&
                TryParseStrictDouble(je[0], out var jx) && TryParseStrictDouble(je[1], out var jy):
                point = new AffinePoint2D(jx, jy);
                return true;
            case JsonElement { ValueKind: JsonValueKind.Object } je when
                TryGetJsonProperty(je, out var ox, "x", "X") && TryGetJsonProperty(je, out var oy, "y", "Y"):
                point = new AffinePoint2D(ox, oy);
                return true;
            case IDictionary dict when
                TryGetDictCoord(dict, out var dx, "x", "X") && TryGetDictCoord(dict, out var dy, "y", "Y"):
                point = new AffinePoint2D(dx, dy);
                return true;
            case IEnumerable nested when item is not (string or JsonElement or IDictionary):
                var coords = nested.Cast<object?>().Take(2).ToArray();
                if (coords.Length >= 2 && TryParseStrictDouble(coords[0], out var ax) && TryParseStrictDouble(coords[1], out var ay))
                {
                    point = new AffinePoint2D(ax, ay);
                    return true;
                }

                break;
            case not null when item is not (string or JsonElement) &&
                TryReadMember(item, out var mx, "X", "x") && TryReadMember(item, out var my, "Y", "y"):
                point = new AffinePoint2D(mx, my);
                return true;
        }

        return Fail($"Point[{index}] is invalid or contains non-finite coordinates.", out error);
    }

    private static bool TryGetJsonProperty(JsonElement obj, out double value, string lower, string upper)
    {
        value = double.NaN;
        return (obj.TryGetProperty(lower, out var p) || obj.TryGetProperty(upper, out p)) && TryParseStrictDouble(p, out value);
    }

    private static bool TryGetDictCoord(IDictionary dict, out double value, string lower, string upper)
    {
        value = double.NaN;
        return dict.Contains(lower)
            ? TryParseStrictDouble(dict[lower], out value)
            : dict.Contains(upper) && TryParseStrictDouble(dict[upper], out value);
    }

    private static bool TryReadMember(object instance, out double value, string upper, string lower)
    {
        value = double.NaN;
        var type = instance.GetType();
        foreach (var name in new[] { upper, lower })
        {
            var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop is { CanRead: true } && prop.GetIndexParameters().Length == 0)
                return TryParseStrictDouble(prop.GetValue(instance), out value);
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field is not null)
                return TryParseStrictDouble(field.GetValue(instance), out value);
        }

        return false;
    }
}

public sealed class AffineTransformImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default", AdmittedDepths, AdmittedChannels,
            "Cv2.WarpAffine resamples 1/3/4-channel images natively while preserving depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport, "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain; out-of-bounds pixels fill with constant zero.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default", ["CV_8S", "CV_32S"], AdmittedChannels,
            "Cv2.WarpAffine linear interpolation does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED", "E2_EXECUTABLE_PROBE"));
        return imageInputPorts.Select(port => new ImageInputContract(
            port, AdmittedDepths, AdmittedChannels, AdmittedDepths,
            "Admits native OpenCvSharp WarpAffine depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels.",
            "None", "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling.",
            variants, "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED", OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
