using System.Globalization;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct SharpnessRoiBounds(int X, int Y, int Width, int Height);

internal readonly record struct SharpnessValidatedParameters(
    string Method, string ThresholdMode, double ThresholdUsed, string OutputImagePolicy, int RoiX, int RoiY, int RoiW, int RoiH);

internal readonly record struct SharpnessDecisionEvaluation(
    bool DecisionReady, double ThresholdUsed, bool? IsSharp, double MarginToThreshold, double NormalizedScore, string ScoreUnit, string ThresholdCalibration);

internal static class SharpnessEvaluationCore
{
    private static readonly IReadOnlyDictionary<string, double> DefaultThresholds8U =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["Laplacian"] = 100.0,
            ["Brenner"] = 30.0,
            ["Tenengrad"] = 800.0,
            ["SMD"] = 10.0
        };

    public static string? ResolveMethod(string? raw) =>
        MatchCanonical(raw, "Laplacian", "Brenner", "Tenengrad", "SMD");

    public static string? ResolveThresholdMode(string? raw) =>
        MatchCanonical(raw, "PerMethodDefault", "Manual");

    public static string? ResolveOutputImagePolicy(string? raw) =>
        MatchCanonical(raw, "FullOverlay", "Passthrough", "None");

    public static string BuildContractMode(string method, string thresholdMode, string outputImagePolicy) =>
        $"{method}:{thresholdMode}:{outputImagePolicy}";

    public static bool TryGetDefaultThreshold8U(string method, out double threshold) =>
        DefaultThresholds8U.TryGetValue(method, out threshold);

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw is null or bool) return false;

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
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd))
                {
                    value = jd;
                    return double.IsFinite(jd);
                }

                return je.ValueKind == JsonValueKind.String
                    && double.TryParse(je.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
            case string str:
                return double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
            default:
                return double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
        }
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        if (raw is null or bool) return false;

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case byte b:
                value = b;
                return true;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out value)) return true;
                return je.ValueKind == JsonValueKind.String
                    && int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            case string str:
                return int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }

    public static bool TryValidateStaticRoiParameters(int roiX, int roiY, int roiW, int roiH, string method, out string error)
    {
        if (roiX < 0 || roiY < 0 || roiW < 0 || roiH < 0)
        {
            error = "RoiX, RoiY, RoiW, and RoiH must be >= 0";
            return false;
        }

        if (method.Equals("Brenner", StringComparison.OrdinalIgnoreCase) && roiW is > 0 and < 3)
        {
            error = "Brenner method requires RoiW == 0 (full width) or RoiW >= 3";
            return false;
        }

        if (method.Equals("SMD", StringComparison.OrdinalIgnoreCase) && ((roiW is > 0 and < 2) || (roiH is > 0 and < 2)))
        {
            error = "SMD method requires non-zero RoiW and RoiH to be >= 2";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryClipRoi(int imageWidth, int imageHeight, int roiX, int roiY, int roiW, int roiH, out SharpnessRoiBounds clipped, out string error)
    {
        clipped = default;
        if (imageWidth <= 0 || imageHeight <= 0 || roiX < 0 || roiY < 0 || roiW < 0 || roiH < 0)
        {
            error = "ROI is invalid";
            return false;
        }

        var right = roiW == 0 ? imageWidth : Math.Min(imageWidth, (long)roiX + roiW);
        var bottom = roiH == 0 ? imageHeight : Math.Min(imageHeight, (long)roiY + roiH);
        if (right <= roiX || bottom <= roiY)
        {
            error = "ROI is invalid";
            return false;
        }

        clipped = new SharpnessRoiBounds(roiX, roiY, (int)(right - roiX), (int)(bottom - roiY));
        error = string.Empty;
        return true;
    }

    public static bool TryValidateEffectiveRoiSize(int effectiveWidth, int effectiveHeight, string method, out string diagnostic)
    {
        if (effectiveWidth <= 0 || effectiveHeight <= 0)
        {
            diagnostic = "ROI is invalid.";
            return false;
        }

        if ((method.Equals("Brenner", StringComparison.OrdinalIgnoreCase) && effectiveWidth < 3) ||
            (method.Equals("SMD", StringComparison.OrdinalIgnoreCase) && (effectiveWidth < 2 || effectiveHeight < 2)))
        {
            diagnostic = "ROI is too small for the selected sharpness method.";
            return false;
        }

        diagnostic = string.Empty;
        return true;
    }

    public static SharpnessRoiBounds[] BuildTileBounds(int width, int height)
    {
        if (width <= 0 || height <= 0) return [];
        var tilesX = Math.Clamp(width / 32, 1, 4);
        var tilesY = Math.Clamp(height / 32, 1, 4);
        var tiles = new SharpnessRoiBounds[tilesX * tilesY];
        var index = 0;

        for (var tileY = 0; tileY < tilesY; tileY++)
        {
            var y0 = tileY * height / tilesY;
            var y1 = (tileY + 1) * height / tilesY;
            for (var tileX = 0; tileX < tilesX; tileX++)
            {
                var x0 = tileX * width / tilesX;
                var x1 = (tileX + 1) * width / tilesX;
                tiles[index++] = new SharpnessRoiBounds(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
            }
        }

        return tiles;
    }

    public static SharpnessDecisionEvaluation EvaluateDecision(
        double score, string method, string thresholdMode, double thresholdUsed, bool is8BitDepth)
    {
        var usesManualThreshold = thresholdMode.Equals("Manual", StringComparison.OrdinalIgnoreCase);
        var decisionReady = usesManualThreshold || is8BitDepth;
        var isSharp = decisionReady ? score >= thresholdUsed : (bool?)null;
        var marginToThreshold = decisionReady ? score - thresholdUsed : double.NaN;
        var normalizedScore = decisionReady && thresholdUsed > 1e-9 ? score / thresholdUsed : double.NaN;
        var scoreUnit = method.Equals("SMD", StringComparison.OrdinalIgnoreCase) ? "NativeIntensity" : "NativeIntensitySquared";
        var thresholdCalibration = usesManualThreshold
            ? "ManualNativeScoreUnit"
            : is8BitDepth ? "PerMethodDefault8U" : "PerMethodDefault8UOnly_NotCalibratedForInputDepth";

        return new SharpnessDecisionEvaluation(
            decisionReady, thresholdUsed, isSharp, marginToThreshold, normalizedScore, scoreUnit, thresholdCalibration);
    }

    public static double ComputeBrennerScore(ReadOnlySpan<double> buffer, int stride, int offsetX, int offsetY, int width, int height)
    {
        if (offsetX < 0 || offsetY < 0 || width < 3 || height < 1 || stride < offsetX + width || buffer.Length < ((long)(offsetY + height - 1) * stride) + offsetX + width)
        {
            return double.NaN;
        }

        var sum = 0.0;
        for (var y = 0; y < height; y++)
        {
            var rowBase = ((offsetY + y) * stride) + offsetX;
            for (var x = 0; x < width - 2; x++)
            {
                var diff = buffer[rowBase + x + 2] - buffer[rowBase + x];
                sum += diff * diff;
            }
        }

        return sum / ((width - 2L) * height);
    }

    public static double ComputeSmdScore(ReadOnlySpan<double> buffer, int stride, int offsetX, int offsetY, int width, int height)
    {
        if (offsetX < 0 || offsetY < 0 || width < 2 || height < 2 || stride < offsetX + width || buffer.Length < ((long)(offsetY + height - 1) * stride) + offsetX + width)
        {
            return double.NaN;
        }

        var sum = 0.0;
        for (var y = 0; y < height - 1; y++)
        {
            var rowBase = ((offsetY + y) * stride) + offsetX;
            var nextRowBase = rowBase + stride;
            for (var x = 0; x < width - 1; x++)
            {
                var current = buffer[rowBase + x];
                sum += Math.Abs(current - buffer[rowBase + x + 1]) + Math.Abs(current - buffer[nextRowBase + x]);
            }
        }

        return sum / ((width - 1L) * (height - 1L));
    }

    private static string? MatchCanonical(string? raw, params string[] candidates)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        foreach (var candidate in candidates)
        {
            if (candidate.Equals(raw, StringComparison.OrdinalIgnoreCase)) return candidate;
        }

        return null;
    }
}
