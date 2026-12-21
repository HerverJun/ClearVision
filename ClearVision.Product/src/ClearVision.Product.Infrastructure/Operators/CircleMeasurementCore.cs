using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum CircleMeasurementMethod
{
    HoughCircle = 0,
    FitEllipse = 1,
    CaliperFitV2 = 2
}

internal enum CircleMeasurementSearchCenterMode
{
    ImageCenter = 0,
    Explicit = 1
}

internal readonly record struct CircleMeasurementLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct CircleMeasurementHoughParams(
    int MinRadius,
    int MaxRadius,
    double Dp,
    double MinDist,
    double Param1,
    double Param2);

internal readonly record struct CircleMeasurementEllipseParams(
    int MinRadius,
    int MaxRadius);

internal readonly record struct CircleMeasurementV2Params(
    double SearchCenterX,
    double SearchCenterY,
    int MinRadius,
    int MaxRadius,
    double NominalRadius,
    int CaliperCount,
    double AveragingThickness,
    int ProfileSampleCount,
    double GaussianSigma,
    CircleCaliperFitV2EdgePolarity EdgePolarity,
    double EdgeThreshold,
    double MinEdgeStrength,
    int MinValidCalipers,
    double MinCoverageRatio,
    double MinAngularCoverageDegrees,
    CircleCaliperFitV2OutlierMode OutlierMode,
    CircleCaliperFitV2RefinementLoss RefinementLoss,
    double OutlierThreshold,
    int MaxOutlierIterations,
    double MaxResidualRmse);

internal static class CircleMeasurementCore
{
    public const string ImageInputPort = "Image";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public const int MaxSupportedCanvasDimension = 32768;
    public const int LineBisectMaxSpan = 8192;
    public const int DirectDrawSafeCoordinateLimit = 8192;

    private static readonly string[] DeclaredInputPorts = [ImageInputPort];

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            List<string>? matches = null;
            foreach (var key in inputs.Keys)
            {
                if (string.Equals(key, canonicalPort, StringComparison.OrdinalIgnoreCase))
                {
                    matches ??= new List<string>(2);
                    matches.Add(key);
                }
            }

            if (matches is null || matches.Count == 0)
            {
                continue;
            }

            if (matches.Count > 1)
            {
                error = $"Conflicting case-insensitive keys for input port '{canonicalPort}': {string.Join(", ", matches)}.";
                return false;
            }

            var existingKey = matches[0];
            if (!string.Equals(existingKey, canonicalPort, StringComparison.Ordinal))
            {
                var value = inputs[existingKey];
                inputs.Remove(existingKey);
                inputs[canonicalPort] = value;
            }
        }

        return true;
    }

    public static bool ValidateCanvasDimensions(int width, int height, out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = "Input image dimensions must be positive.";
            return false;
        }

        if (width > MaxSupportedCanvasDimension || height > MaxSupportedCanvasDimension)
        {
            error = $"Input image dimensions ({width}x{height}) exceed maximum supported size ({MaxSupportedCanvasDimension}px)";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryReadStrictStringParam(Operator @operator, string name, string defaultValue, out string value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string s:
                value = s;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                value = je.GetString() ?? defaultValue;
                return true;
            default:
                value = defaultValue;
                return false;
        }
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryParseDefinedEnum<TEnum>(string raw, out TEnum value)
        where TEnum : struct, Enum
    {
        return Enum.TryParse(raw.Trim(), ignoreCase: true, out value) && Enum.IsDefined(value);
    }

    public static bool TryParseMethod(Operator @operator, out CircleMeasurementMethod method, out string normalizedMethod)
    {
        if (!TryReadStrictStringParam(@operator, "Method", "HoughCircle", out var raw))
        {
            method = default;
            normalizedMethod = string.Empty;
            return false;
        }

        normalizedMethod = raw.Trim();
        if (normalizedMethod.Equals("HoughCircle", StringComparison.OrdinalIgnoreCase))
        {
            method = CircleMeasurementMethod.HoughCircle;
            return true;
        }

        if (normalizedMethod.Equals("FitEllipse", StringComparison.OrdinalIgnoreCase))
        {
            method = CircleMeasurementMethod.FitEllipse;
            return true;
        }

        if (normalizedMethod.Equals("CaliperFitV2", StringComparison.OrdinalIgnoreCase))
        {
            method = CircleMeasurementMethod.CaliperFitV2;
            return true;
        }

        method = default;
        return false;
    }

    public static bool TryParseHoughParams(Operator @operator, out CircleMeasurementHoughParams result, out string error)
    {
        result = default;
        if (!TryReadStrictIntParam(@operator, "MinRadius", 10, out var minRadius) ||
            !TryReadStrictIntParam(@operator, "MaxRadius", 200, out var maxRadius))
        {
            error = "最小半径与最大半径必须是有效整数";
            return false;
        }

        if (minRadius < 0)
        {
            error = "最小半径不能为负数";
            return false;
        }

        if (maxRadius <= minRadius)
        {
            error = "最大半径必须大于最小半径";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Dp", 1.0, out var dp) || dp < 0.5 || dp > 4.0)
        {
            error = "分辨率比必须在 0.5-4.0 之间";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "MinDist", 50.0, out var minDist) || minDist < 1.0)
        {
            error = "最小圆距必须大于等于 1";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Param1", 100.0, out var param1) || param1 < 0 || param1 > 255)
        {
            error = "Canny阈值必须在 0-255 之间";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Param2", 30.0, out var param2) || param2 < 0 || param2 > 255)
        {
            error = "累加器阈值必须在 0-255 之间";
            return false;
        }

        result = new CircleMeasurementHoughParams(minRadius, maxRadius, dp, minDist, param1, param2);
        error = string.Empty;
        return true;
    }

    public static bool TryParseEllipseParams(Operator @operator, out CircleMeasurementEllipseParams result, out string error)
    {
        result = default;
        if (!TryReadStrictIntParam(@operator, "MinRadius", 10, out var minRadius) ||
            !TryReadStrictIntParam(@operator, "MaxRadius", 200, out var maxRadius))
        {
            error = "最小半径与最大半径必须是有效整数";
            return false;
        }

        if (minRadius < 0)
        {
            error = "最小半径不能为负数";
            return false;
        }

        if (maxRadius <= minRadius)
        {
            error = "最大半径必须大于最小半径";
            return false;
        }

        result = new CircleMeasurementEllipseParams(minRadius, maxRadius);
        error = string.Empty;
        return true;
    }

    public static bool TryParseCaliperFitV2Params(
        Operator @operator,
        int imageWidth,
        int imageHeight,
        out CircleMeasurementV2Params result,
        out string error)
    {
        result = default;

        if (!TryReadStrictIntParam(@operator, "MinRadius", 10, out var minRadius) ||
            !TryReadStrictIntParam(@operator, "MaxRadius", 200, out var maxRadius))
        {
            error = "MinRadius and MaxRadius must be valid integers";
            return false;
        }

        if (minRadius < 1)
        {
            error = "CaliperFitV2 最小半径必须大于等于 1";
            return false;
        }

        if (maxRadius <= minRadius)
        {
            error = "最大半径必须大于最小半径";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "SearchCenterMode", "ImageCenter", out var rawSearchCenterMode))
        {
            error = "SearchCenterMode must be ImageCenter or Explicit";
            return false;
        }

        var searchCenterMode = rawSearchCenterMode.Trim();
        double searchCenterX;
        double searchCenterY;
        if (searchCenterMode.Equals("ImageCenter", StringComparison.OrdinalIgnoreCase))
        {
            searchCenterX = (imageWidth - 1) * 0.5;
            searchCenterY = (imageHeight - 1) * 0.5;
        }
        else if (searchCenterMode.Equals("Explicit", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadStrictDoubleParam(@operator, "SearchCenterX", 0.0, out searchCenterX) ||
                !TryReadStrictDoubleParam(@operator, "SearchCenterY", 0.0, out searchCenterY))
            {
                error = "SearchCenterX and SearchCenterY must be finite numbers";
                return false;
            }
        }
        else
        {
            error = "SearchCenterMode must be ImageCenter or Explicit";
            return false;
        }

        if (!TryParseEnumParam(@operator, "EdgePolarity", CircleCaliperFitV2EdgePolarity.Auto, out CircleCaliperFitV2EdgePolarity edgePolarity, out error) ||
            !TryParseEnumParam(@operator, "OutlierMode", CircleCaliperFitV2OutlierMode.Mad, out CircleCaliperFitV2OutlierMode outlierMode, out error) ||
            !TryParseEnumParam(@operator, "RefinementLoss", CircleCaliperFitV2RefinementLoss.Legacy, out CircleCaliperFitV2RefinementLoss refinementLoss, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "NominalRadius", 100.0, out var nominalRadius) ||
            !TryReadStrictDoubleParam(@operator, "AveragingThickness", 5.0, out var averagingThickness) ||
            !TryReadStrictDoubleParam(@operator, "GaussianSigma", 1.2, out var gaussianSigma) ||
            !TryReadStrictDoubleParam(@operator, "EdgeThreshold", 0.0, out var edgeThreshold) ||
            !TryReadStrictDoubleParam(@operator, "MinEdgeStrength", 4.0, out var minEdgeStrength) ||
            !TryReadStrictDoubleParam(@operator, "MinCoverageRatio", 0.35, out var minCoverageRatio) ||
            !TryReadStrictDoubleParam(@operator, "MinAngularCoverageDegrees", 180.0, out var minAngularCoverageDegrees) ||
            !TryReadStrictDoubleParam(@operator, "MaxResidualRmse", 2.0, out var maxResidualRmse))
        {
            error = "CaliperFitV2 numeric parameters must be finite";
            return false;
        }

        var outlierThreshold = 3.5;
        if (outlierMode != CircleCaliperFitV2OutlierMode.None &&
            !TryReadStrictDoubleParam(@operator, "OutlierThreshold", 3.5, out outlierThreshold))
        {
            error = "OutlierThreshold must be a finite number";
            return false;
        }

        if (nominalRadius < minRadius || nominalRadius > maxRadius)
        {
            error = "NominalRadius must be inside MinRadius and MaxRadius";
            return false;
        }

        if (averagingThickness < 1.0 || averagingThickness > 128.0 ||
            gaussianSigma < 0.0 || gaussianSigma > 12.0 ||
            edgeThreshold < 0.0 || edgeThreshold > 255.0 ||
            minEdgeStrength < 0.0 || minEdgeStrength > 255.0 ||
            minCoverageRatio < 0.0 || minCoverageRatio > 1.0 ||
            minAngularCoverageDegrees < 0.0 || minAngularCoverageDegrees > 360.0 ||
            (outlierMode != CircleCaliperFitV2OutlierMode.None && (outlierThreshold <= 0.0 || outlierThreshold > 20.0)) ||
            maxResidualRmse <= 0.0 || maxResidualRmse > 128.0)
        {
            error = "CaliperFitV2 numeric parameters are outside supported limits";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "CaliperCount", 96, out var caliperCount) ||
            !TryReadStrictIntParam(@operator, "ProfileSampleCount", 129, out var profileSampleCount) ||
            !TryReadStrictIntParam(@operator, "MinValidCalipers", 24, out var minValidCalipers) ||
            !TryReadStrictIntParam(@operator, "MaxOutlierIterations", 3, out var maxOutlierIterations))
        {
            error = "CaliperFitV2 integer parameters must be valid integers";
            return false;
        }

        if (caliperCount < 3 || caliperCount > CircleCaliperFitV2Request.MaxCaliperCountLimit ||
            profileSampleCount < 16 || profileSampleCount > CircleCaliperFitV2Request.MaxProfileSampleCountLimit ||
            minValidCalipers < 3 || minValidCalipers > caliperCount ||
            maxOutlierIterations < 0 || maxOutlierIterations > 20)
        {
            error = "CaliperFitV2 bounded collection parameters are invalid";
            return false;
        }

        checked
        {
            var polarityMultiplier = edgePolarity == CircleCaliperFitV2EdgePolarity.Auto ? 2L : 1L;
            var workUnits = polarityMultiplier *
                caliperCount *
                profileSampleCount *
                (long)Math.Ceiling(Math.Max(1.0, averagingThickness));
            if (workUnits > CircleCaliperFitV2Request.MaxSamplingWorkUnits)
            {
                error = $"CaliperFitV2 sampling work units exceed {CircleCaliperFitV2Request.MaxSamplingWorkUnits}";
                return false;
            }
        }

        result = new CircleMeasurementV2Params(
            searchCenterX,
            searchCenterY,
            minRadius,
            maxRadius,
            nominalRadius,
            caliperCount,
            averagingThickness,
            profileSampleCount,
            gaussianSigma,
            edgePolarity,
            edgeThreshold,
            minEdgeStrength,
            minValidCalipers,
            minCoverageRatio,
            minAngularCoverageDegrees,
            outlierMode,
            refinementLoss,
            outlierThreshold,
            maxOutlierIterations,
            maxResidualRmse);
        error = string.Empty;
        return true;
    }

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        if (!TryParseMethod(@operator, out var method, out _))
        {
            return ValidationResult.Invalid("Method must be HoughCircle, FitEllipse or CaliperFitV2");
        }

        return method switch
        {
            CircleMeasurementMethod.HoughCircle => TryParseHoughParams(@operator, out _, out var houghError)
                ? ValidationResult.Valid()
                : ValidationResult.Invalid(houghError),
            CircleMeasurementMethod.FitEllipse => TryParseEllipseParams(@operator, out _, out var ellipseError)
                ? ValidationResult.Valid()
                : ValidationResult.Invalid(ellipseError),
            CircleMeasurementMethod.CaliperFitV2 => TryParseCaliperFitV2Params(@operator, 1024, 1024, out _, out var v2Error)
                ? ValidationResult.Valid()
                : ValidationResult.Invalid(v2Error),
            _ => ValidationResult.Invalid("Method must be HoughCircle, FitEllipse or CaliperFitV2")
        };
    }

    public static IReadOnlyList<CircleMeasurementLineSegment> BisectLineSegment(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan = LineBisectMaxSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<CircleMeasurementLineSegment>();
        BisectLineSegmentRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    public static IReadOnlyList<CircleMeasurementLineSegment> SampleCircleSegments(
        double centerX,
        double centerY,
        double radius,
        int maxChordLength = 64,
        int maxSegments = 512)
    {
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !double.IsFinite(radius) || radius <= 0.0)
        {
            return Array.Empty<CircleMeasurementLineSegment>();
        }

        var safeChord = Math.Max(4.0, maxChordLength);
        var circumference = 2.0 * Math.PI * radius;
        var segmentCount = Math.Clamp((int)Math.Ceiling(circumference / safeChord), 16, Math.Max(16, maxSegments));

        var result = new List<CircleMeasurementLineSegment>(segmentCount);
        var step = (2.0 * Math.PI) / segmentCount;
        var prevX = ClampToInt(centerX + radius);
        var prevY = ClampToInt(centerY);

        for (var i = 1; i <= segmentCount; i++)
        {
            var angle = i == segmentCount ? 0.0 : i * step;
            var nextX = ClampToInt(centerX + (radius * Math.Cos(angle)));
            var nextY = ClampToInt(centerY + (radius * Math.Sin(angle)));
            var parts = BisectLineSegment(prevX, prevY, nextX, nextY);
            for (var p = 0; p < parts.Count; p++)
            {
                result.Add(parts[p]);
            }

            prevX = nextX;
            prevY = nextY;
        }

        return result;
    }

    public static IReadOnlyList<CircleMeasurementLineSegment> SampleEllipseSegments(
        double centerX,
        double centerY,
        double width,
        double height,
        double angleDegrees,
        int maxChordLength = 64,
        int maxSegments = 512)
    {
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            !double.IsFinite(angleDegrees) || width <= 0.0 || height <= 0.0)
        {
            return Array.Empty<CircleMeasurementLineSegment>();
        }

        var a = width * 0.5;
        var b = height * 0.5;
        var approxCircumference = Math.PI * (3.0 * (a + b) - Math.Sqrt(Math.Max(0.0, ((3.0 * a) + b) * (a + (3.0 * b)))));
        var safeChord = Math.Max(4.0, maxChordLength);
        var segmentCount = Math.Clamp((int)Math.Ceiling(approxCircumference / safeChord), 16, Math.Max(16, maxSegments));

        var rotRad = angleDegrees * Math.PI / 180.0;
        var cosRot = Math.Cos(rotRad);
        var sinRot = Math.Sin(rotRad);

        var result = new List<CircleMeasurementLineSegment>(segmentCount);
        var step = (2.0 * Math.PI) / segmentCount;
        var prevX = ClampToInt(centerX + (a * cosRot));
        var prevY = ClampToInt(centerY + (a * sinRot));

        for (var i = 1; i <= segmentCount; i++)
        {
            var t = i == segmentCount ? 0.0 : i * step;
            var lx = a * Math.Cos(t);
            var ly = b * Math.Sin(t);
            var nextX = ClampToInt(centerX + (lx * cosRot) - (ly * sinRot));
            var nextY = ClampToInt(centerY + (lx * sinRot) + (ly * cosRot));
            var parts = BisectLineSegment(prevX, prevY, nextX, nextY);
            for (var p = 0; p < parts.Count; p++)
            {
                result.Add(parts[p]);
            }

            prevX = nextX;
            prevY = nextY;
        }

        return result;
    }

    private static int ClampToInt(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }

        return (int)Math.Clamp(Math.Round(value), -1_000_000.0, 1_000_000.0);
    }

    private static void BisectLineSegmentRecursive(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan,
        List<CircleMeasurementLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new CircleMeasurementLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectLineSegmentRecursive(x1, y1, mx, my, maxSpan, output);
        BisectLineSegmentRecursive(mx, my, x2, y2, maxSpan, output);
    }

    private static bool TryParseEnumParam<TEnum>(
        Operator @operator,
        string parameterName,
        TEnum defaultValue,
        out TEnum value,
        out string error)
        where TEnum : struct, Enum
    {
        if (!TryReadStrictStringParam(@operator, parameterName, defaultValue.ToString(), out var raw))
        {
            value = default;
            error = $"{parameterName} must be one of: {string.Join(", ", Enum.GetNames<TEnum>())}";
            return false;
        }

        if (TryParseDefinedEnum(raw, out value))
        {
            error = string.Empty;
            return true;
        }

        error = $"{parameterName} must be one of: {string.Join(", ", Enum.GetNames<TEnum>())}";
        return false;
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            raw = null!;
            return false;
        }

        if (parameter.Value is JsonElement je && je.ValueKind == JsonValueKind.Null)
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }

    private static bool TryParseStrictInt(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case bool:
                return false;
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case byte b:
                value = b;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f);
                return true;
            case string s:
                return int.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetInt32(out var jsonInt))
                {
                    value = jsonInt;
                    return true;
                }

                if (jsonElement.ValueKind == JsonValueKind.String &&
                    int.TryParse(jsonElement.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedJsonInt))
                {
                    value = parsedJsonInt;
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static bool TryParseStrictDouble(object raw, out double value)
    {
        value = double.NaN;
        switch (raw)
        {
            case bool:
                return false;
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
            case byte b:
                value = b;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s:
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetDouble(out var jd))
                {
                    value = jd;
                    return double.IsFinite(jd);
                }

                if (jsonElement.ValueKind == JsonValueKind.String &&
                    double.TryParse(jsonElement.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd))
                {
                    value = jsd;
                    return double.IsFinite(jsd);
                }

                return false;
            default:
                return false;
        }
    }
}

public sealed class CircleMeasurementImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var targetPorts = imageInputPorts is { Count: > 0 } ? imageInputPorts : [CircleMeasurementCore.ImageInputPort];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            CircleMeasurementCore.AdmittedDepths,
            CircleMeasurementCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for HoughCircle, FitEllipse, and CaliperFitV2 circle measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow.",
            static (depth, channels) =>
                depth == CircleMeasurementCore.DepthCv8U && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
            "Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling.",
            "Output Image is a CV_8UC3 visualization canvas with fitted circles, centers, and V2 caliper diagnostics overlaid using safe local SubMat drawing.",
            "Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT.",
            evidence,
            failureCode: CircleMeasurementCore.FailureCodeNonFiniteInput,
            inputValuePolicy: static depth =>
                depth is CircleMeasurementCore.DepthCv32F or CircleMeasurementCore.DepthCv64F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            CircleMeasurementCore.AdmittedDepths,
            CircleMeasurementCore.RejectedChannels,
            "Two-channel images are outside the supported CircleMeasurement input contract (supported channels: 1, 3, 4).",
            CircleMeasurementCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            CircleMeasurementCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not supported for CircleMeasurement input images.",
            CircleMeasurementCore.FailureCodeDepthUnsupported,
            evidence));

        return targetPorts.Select(port => new ImageInputContract(
            port,
            CircleMeasurementCore.AdmittedDepths,
            CircleMeasurementCore.AdmittedChannels,
            [CircleMeasurementCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling.",
            "Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px.",
            "Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F",
            CircleMeasurementCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
