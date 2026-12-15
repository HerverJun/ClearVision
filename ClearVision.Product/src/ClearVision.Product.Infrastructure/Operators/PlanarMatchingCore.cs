// PlanarMatchingCore.cs
// 平面特征匹配算子纯托管核心逻辑与图像契约声明（零 OpenCV 原生依赖）

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct PlanarSearchRoi(int X, int Y, int Width, int Height);

internal readonly record struct PlanarMatchRankingKey(
    bool VerificationPassed, double Score, double VerificationScore, double CandidateScore);

internal sealed record PlanarMatchingParameters(
    string TemplatePath, string DetectorType, int MaxFeatures, double ScaleFactor, int NLevels,
    double MatchRatio, double RansacThreshold, int MinMatchCount, int MinInliers,
    double MinInlierRatio, double ScoreThreshold, bool AllowCenterOnlyProjection,
    bool UseRoi, int RoiX, int RoiY, int RoiWidth, int RoiHeight,
    bool EnableMultiScale, double ScaleRange, bool EnableEarlyExit);

internal static class PlanarMatchingCore
{
    public const string DefaultDetectorType = "ORB";
    public const int DefaultMaxFeatures = 1000;
    public const double DefaultScaleFactor = 1.2;
    public const int DefaultNLevels = 8;
    public const double DefaultMatchRatio = 0.75;
    public const double DefaultRansacThreshold = 3.0;
    public const int DefaultMinMatchCount = 10;
    public const int DefaultMinInliers = 8;
    public const double DefaultMinInlierRatio = 0.25;
    public const double DefaultScoreThreshold = 0.5;
    public const double DefaultScaleRange = 0.2;
    public const int MinRoiOffset = -100000;
    public const int MaxRoiOffset = 100000;
    public const int MaxRoiDimension = 100000;
    public const int MinScaledSearchDimension = 8;

    private static readonly string[] SupportedDetectorTypes = ["ORB", "AKAZE", "BRISK"];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryParseParameters(Operator @operator, out PlanarMatchingParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        if (!TryReadOptionalStringParam(@operator, "TemplatePath", string.Empty, out var templatePath))
            return Fail("TemplatePath must be a string value.", out error);
        if (!TryReadDetectorType(@operator, out var detectorType))
            return Fail("DetectorType must be ORB, AKAZE, or BRISK.", out error);
        if (!TryReadStrictIntParam(@operator, "MaxFeatures", DefaultMaxFeatures, out var maxFeatures) || maxFeatures is < 100 or > 5000)
            return Fail("MaxFeatures must be an integer between 100 and 5000.", out error);

        var scaleFactor = DefaultScaleFactor;
        var nLevels = DefaultNLevels;
        if (string.Equals(detectorType, "ORB", StringComparison.Ordinal))
        {
            if (!TryReadStrictDoubleParam(@operator, "ScaleFactor", DefaultScaleFactor, out scaleFactor) || scaleFactor is < 1.01 or > 2.0)
                return Fail("ScaleFactor must be a finite number between 1.01 and 2.0.", out error);
            if (!TryReadStrictIntParam(@operator, "NLevels", DefaultNLevels, out nLevels) || nLevels is < 1 or > 16)
                return Fail("NLevels must be an integer between 1 and 16.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "MatchRatio", DefaultMatchRatio, out var matchRatio) || matchRatio is < 0.5 or > 0.95)
            return Fail("MatchRatio must be between 0.5 and 0.95.", out error);
        if (!TryReadStrictDoubleParam(@operator, "RansacThreshold", DefaultRansacThreshold, out var ransacThreshold) || ransacThreshold is < 0.5 or > 10.0)
            return Fail("RansacThreshold must be a finite number between 0.5 and 10.0.", out error);
        if (!TryReadStrictIntParam(@operator, "MinMatchCount", DefaultMinMatchCount, out var minMatchCount) || minMatchCount is < 4 or > 100)
            return Fail("MinMatchCount must be between 4 and 100.", out error);
        if (!TryReadStrictIntParam(@operator, "MinInliers", Math.Min(DefaultMinInliers, minMatchCount), out var minInliers) || minInliers is < 4 or > 100)
            return Fail("MinInliers must be between 4 and 100.", out error);
        if (!TryReadStrictDoubleParam(@operator, "MinInlierRatio", DefaultMinInlierRatio, out var minInlierRatio) || minInlierRatio is < 0.1 or > 1.0)
            return Fail("MinInlierRatio must be a finite number between 0.1 and 1.0.", out error);
        if (!TryReadStrictDoubleParam(@operator, "ScoreThreshold", DefaultScoreThreshold, out var scoreThreshold) || scoreThreshold is < 0.0 or > 1.0)
            return Fail("ScoreThreshold must be a finite number between 0.0 and 1.0.", out error);
        if (!TryReadStrictBoolParam(@operator, "AllowCenterOnlyProjection", false, out var allowCenterOnlyProjection))
            return Fail("AllowCenterOnlyProjection must be a boolean value.", out error);
        if (!TryReadStrictBoolParam(@operator, "UseRoi", false, out var useRoi))
            return Fail("UseRoi must be a boolean value.", out error);

        int roiX = 0, roiY = 0, roiWidth = 0, roiHeight = 0;
        if (useRoi)
        {
            if (!TryReadStrictIntParam(@operator, "RoiX", 0, out roiX) || roiX is < MinRoiOffset or > MaxRoiOffset)
                return Fail($"RoiX must be an integer between {MinRoiOffset} and {MaxRoiOffset}.", out error);
            if (!TryReadStrictIntParam(@operator, "RoiY", 0, out roiY) || roiY is < MinRoiOffset or > MaxRoiOffset)
                return Fail($"RoiY must be an integer between {MinRoiOffset} and {MaxRoiOffset}.", out error);
            if (!TryReadStrictIntParam(@operator, "RoiWidth", 0, out roiWidth) || roiWidth is <= 0 or > MaxRoiDimension)
                return Fail($"RoiWidth must be an integer between 1 and {MaxRoiDimension} when UseRoi is enabled.", out error);
            if (!TryReadStrictIntParam(@operator, "RoiHeight", 0, out roiHeight) || roiHeight is <= 0 or > MaxRoiDimension)
                return Fail($"RoiHeight must be an integer between 1 and {MaxRoiDimension} when UseRoi is enabled.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "EnableMultiScale", true, out var enableMultiScale))
            return Fail("EnableMultiScale must be a boolean value.", out error);

        var scaleRange = DefaultScaleRange;
        var enableEarlyExit = false;
        if (enableMultiScale)
        {
            if (!TryReadStrictDoubleParam(@operator, "ScaleRange", DefaultScaleRange, out scaleRange) || scaleRange is < 0.0 or > 1.0)
                return Fail("ScaleRange must be a finite number between 0.0 and 1.0.", out error);
            if (!TryReadStrictBoolParam(@operator, "EnableEarlyExit", false, out enableEarlyExit))
                return Fail("EnableEarlyExit must be a boolean value.", out error);
        }

        parameters = new PlanarMatchingParameters(
            templatePath, detectorType, maxFeatures, scaleFactor, nLevels, matchRatio, ransacThreshold,
            minMatchCount, minInliers, minInlierRatio, scoreThreshold, allowCenterOnlyProjection,
            useRoi, roiX, roiY, roiWidth, roiHeight, enableMultiScale, scaleRange, enableEarlyExit);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeDetectorType(string? detectorType, out string normalizedDetectorType)
    {
        if (string.IsNullOrWhiteSpace(detectorType))
        {
            normalizedDetectorType = string.Empty;
            return false;
        }

        normalizedDetectorType = detectorType.Trim().ToUpperInvariant();
        return SupportedDetectorTypes.Contains(normalizedDetectorType, StringComparer.Ordinal);
    }

    public static double[] BuildScaleCandidates(bool enableMultiScale, double scaleRange)
    {
        if (!enableMultiScale || !double.IsFinite(scaleRange) || scaleRange <= 0.0)
            return [1.0];

        return new[] { 1.0, 1.0 - (scaleRange / 2.0), 1.0 + (scaleRange / 2.0), 1.0 - scaleRange, 1.0 + scaleRange }
            .Where(static scale => scale > 0.1)
            .Distinct()
            .ToArray();
    }

    public static bool TryComputeScaledDimensions(
        int sourceWidth, int sourceHeight, double scale,
        out int scaledWidth, out int scaledHeight, int minDimension = MinScaledSearchDimension)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || !double.IsFinite(scale) || scale <= 0.0)
        {
            scaledWidth = scaledHeight = 0;
            return false;
        }

        var w = Math.Round(sourceWidth / scale, MidpointRounding.ToEven);
        var h = Math.Round(sourceHeight / scale, MidpointRounding.ToEven);
        if (w < minDimension || h < minDimension || w > int.MaxValue || h > int.MaxValue)
        {
            scaledWidth = scaledHeight = 0;
            return false;
        }

        scaledWidth = (int)w;
        scaledHeight = (int)h;
        return true;
    }

    public static (double X, double Y) UnscalePointFromResized(
        double scaledX, double scaledY, int originalWidth, int originalHeight, int scaledWidth, int scaledHeight)
    {
        if (originalWidth <= 0 || originalHeight <= 0 || scaledWidth <= 0 || scaledHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(scaledWidth), "Image dimensions must be positive.");

        return (
            ((scaledX + 0.5) * (originalWidth / (double)scaledWidth)) - 0.5,
            ((scaledY + 0.5) * (originalHeight / (double)scaledHeight)) - 0.5);
    }

    public static bool TryResolveSearchRoi(
        bool useRoi, int roiX, int roiY, int roiWidth, int roiHeight,
        int imageWidth, int imageHeight, out PlanarSearchRoi resolvedRoi, out string error)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            resolvedRoi = default;
            return Fail("Input image dimensions must be positive.", out error);
        }

        if (!useRoi)
        {
            resolvedRoi = new PlanarSearchRoi(0, 0, imageWidth, imageHeight);
            error = string.Empty;
            return true;
        }

        if (roiWidth <= 0 || roiHeight <= 0)
        {
            resolvedRoi = default;
            return Fail("ROI width and height must be greater than 0 when UseRoi is enabled.", out error);
        }

        var left = Math.Max(0L, roiX);
        var top = Math.Max(0L, roiY);
        var right = Math.Min((long)imageWidth, (long)roiX + roiWidth);
        var bottom = Math.Min((long)imageHeight, (long)roiY + roiHeight);
        if (right <= left || bottom <= top)
        {
            resolvedRoi = default;
            return Fail($"Configured ROI ({roiX}, {roiY}, {roiWidth}x{roiHeight}) does not intersect image bounds ({imageWidth}x{imageHeight}).", out error);
        }

        resolvedRoi = new PlanarSearchRoi((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        error = string.Empty;
        return true;
    }

    public static double[][] TranslateHomography(double[][]? homography, double offsetX, double offsetY)
    {
        if (homography is not { Length: 3 } ||
            homography[0] is not { Length: 3 } ||
            homography[1] is not { Length: 3 } ||
            homography[2] is not { Length: 3 })
            return Array.Empty<double[]>();

        return
        [
            [homography[0][0] + (offsetX * homography[2][0]), homography[0][1] + (offsetX * homography[2][1]), homography[0][2] + (offsetX * homography[2][2])],
            [homography[1][0] + (offsetY * homography[2][0]), homography[1][1] + (offsetY * homography[2][1]), homography[1][2] + (offsetY * homography[2][2])],
            [homography[2][0], homography[2][1], homography[2][2]]
        ];
    }

    public static bool TryProjectPoint(double[][]? homography, double x, double y, out Position projected)
    {
        projected = new Position(0.0, 0.0);
        if (homography is not { Length: 3 } ||
            homography[0] is not { Length: 3 } ||
            homography[1] is not { Length: 3 } ||
            homography[2] is not { Length: 3 })
            return false;

        var w = (homography[2][0] * x) + (homography[2][1] * y) + homography[2][2];
        if (!double.IsFinite(w) || Math.Abs(w) < 1e-12)
            return false;

        var px = ((homography[0][0] * x) + (homography[0][1] * y) + homography[0][2]) / w;
        var py = ((homography[1][0] * x) + (homography[1][1] * y) + homography[1][2]) / w;
        if (!double.IsFinite(px) || !double.IsFinite(py))
            return false;

        projected = new Position(px, py);
        return true;
    }

    public static (int CornersInsideCount, bool ProjectedCenterInside) EvaluateGlobalProjectionBounds(
        IReadOnlyList<Position> corners, Position projectedCenter, int imageWidth, int imageHeight)
    {
        var centerInside = IsPointInsideImageBounds(projectedCenter, imageWidth, imageHeight);
        var insideCount = 0;
        for (var i = 0; i < corners.Count; i++)
        {
            if (IsPointInsideImageBounds(corners[i], imageWidth, imageHeight))
                insideCount++;
        }

        return (insideCount, centerInside);
    }

    public static double GetDescriptorDistanceNormalizer(
        string detectorType, int templateDescriptorWidthBytes, int searchDescriptorWidthBytes)
    {
        var descriptorBytes = Math.Max(0, Math.Max(templateDescriptorWidthBytes, searchDescriptorWidthBytes));
        var normalized = (detectorType ?? string.Empty).Trim().ToUpperInvariant();
        return normalized is "ORB" or "AKAZE" or "BRISK"
            ? Math.Max(8.0, descriptorBytes * 8.0)
            : Math.Max(1.0, descriptorBytes);
    }

    public static double CalculateCandidateScore(
        int matchCount, double averageDistance, string detectorType,
        int templateFeatureCount, int searchFeatureCount,
        int templateDescriptorWidthBytes, int searchDescriptorWidthBytes)
    {
        if (matchCount <= 0 || !double.IsFinite(averageDistance))
            return 0.0;

        var maxDistance = GetDescriptorDistanceNormalizer(detectorType, templateDescriptorWidthBytes, searchDescriptorWidthBytes);
        var distanceScore = 1.0 - Math.Clamp(averageDistance / maxDistance, 0.0, 1.0);
        var coverageBase = Math.Max(1, Math.Min(templateFeatureCount, searchFeatureCount));
        var coverageScore = Math.Clamp(matchCount / (double)coverageBase, 0.0, 1.0);
        return Math.Clamp((coverageScore * 0.65) + (distanceScore * 0.35), 0.0, 1.0);
    }

    public static double CombineMatchScore(double candidateScore, double verificationScore) =>
        Math.Clamp((candidateScore * 0.35) + (verificationScore * 0.65), 0.0, 1.0);

    public static string ResolveTopLevelFailureReason(
        bool verificationPassed,
        double score,
        double scoreThreshold,
        string? candidateFailureReason)
    {
        if (verificationPassed && score < scoreThreshold)
            return string.Create(CultureInfo.InvariantCulture, $"Match score below threshold ({score:F3} < {scoreThreshold:F3}).");

        return !string.IsNullOrWhiteSpace(candidateFailureReason)
            ? candidateFailureReason
            : "No valid match found.";
    }

    public static int CompareMatchCandidates(PlanarMatchRankingKey left, PlanarMatchRankingKey right)
    {
        var cmp = left.VerificationPassed.CompareTo(right.VerificationPassed);
        if (cmp != 0) return cmp;
        cmp = left.Score.CompareTo(right.Score);
        if (cmp != 0) return cmp;
        cmp = left.VerificationScore.CompareTo(right.VerificationScore);
        return cmp != 0 ? cmp : left.CandidateScore.CompareTo(right.CandidateScore);
    }

    public static int[] SelectTopFeatureIndices(IReadOnlyList<float> responses, int maxFeatures) =>
        responses.Count == 0 || maxFeatures <= 0
            ? []
            : Enumerable.Range(0, responses.Count)
                .OrderByDescending(index => responses[index])
                .ThenBy(static index => index)
                .Take(maxFeatures)
                .ToArray();

    public static string BuildTemplateCacheKey(
        string fileMetadataKey, ReadOnlySpan<byte> fileBytes,
        string detectorType, int maxFeatures, double scaleFactor, int nLevels)
    {
        var contentHash = Convert.ToHexString(SHA256.HashData(fileBytes));
        var scaleText = scaleFactor.ToString("R", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{fileMetadataKey}|{contentHash}|{detectorType}|{maxFeatures}|{scaleText}|{nLevels}");
    }

    public static Dictionary<string, object> CreateDetectorDiagnostics(string detectorType)
    {
        var isOrb = string.Equals(detectorType, "ORB", StringComparison.Ordinal);
        return new Dictionary<string, object>
        {
            ["DetectorType"] = detectorType,
            ["MaxFeaturesApplied"] = true,
            ["ScaleFactorApplied"] = isOrb,
            ["NLevelsApplied"] = isOrb,
            ["Notes"] = isOrb
                ? "ORB applies MaxFeatures, ScaleFactor, and NLevels."
                : "MaxFeatures is applied by response-based post-filtering. ScaleFactor and NLevels remain ORB-only in phase 1."
        };
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value) =>
        TryReadStrictIntValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value) =>
        TryReadStrictDoubleValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value) =>
        TryReadStrictBoolValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictIntValue(object? raw, int defaultValue, out int value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) { value = defaultValue; return true; }
        switch (raw)
        {
            case int i: value = i; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case uint ui when ui <= int.MaxValue: value = (int)ui; return true;
            case ulong ul when ul <= int.MaxValue: value = (int)ul; return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d; return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f; return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec; return true;
            case string text when int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji)) { value = ji; return true; }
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

    public static bool TryReadStrictDoubleValue(object? raw, double defaultValue, out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) { value = defaultValue; return true; }
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case uint ui: value = ui; return true;
            case ulong ul: value = ul; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string text when double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd; return double.IsFinite(jsd);
            default: value = double.NaN; return false;
        }
    }

    public static bool TryReadStrictBoolValue(object? raw, bool defaultValue, out bool value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) { value = defaultValue; return true; }
        switch (raw)
        {
            case bool b: value = b; return true;
            case string text when bool.TryParse(text.Trim(), out var parsed): value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je: value = je.GetBoolean(); return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jsb):
                value = jsb; return true;
            default: value = default; return false;
        }
    }

    private static bool TryReadOptionalStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) { value = defaultValue; return true; }
        if (raw is string text) { value = text.Trim(); return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = (je.GetString() ?? string.Empty).Trim(); return true; }
        value = string.Empty;
        return false;
    }

    private static bool TryReadDetectorType(Operator @operator, out string detectorType)
    {
        var raw = FindRaw(@operator, "DetectorType");
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) { detectorType = DefaultDetectorType; return true; }
        if (raw is string text) return TryNormalizeDetectorType(text, out detectorType);
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) return TryNormalizeDetectorType(je.GetString(), out detectorType);
        detectorType = string.Empty;
        return false;
    }

    private static bool IsPointInsideImageBounds(Position point, int imageWidth, int imageHeight) =>
        imageWidth > 0 && imageHeight > 0 &&
        double.IsFinite(point.X) && double.IsFinite(point.Y) &&
        point.X >= -1.0 && point.Y >= -1.0 &&
        point.X <= imageWidth + 1.0 && point.Y <= imageHeight + 1.0;

    private static object? FindRaw(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.GetValue();

    private static bool Fail(string message, out string error) { error = message; return false; }
}

public sealed class PlanarMatchingImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];
    private static readonly string[] DefaultPorts = ["Image", "Template"];

    internal static ImageInputContract TemplateContract { get; } =
        new PlanarMatchingImageContractProvider()
            .GetContracts(OperatorType.PlanarMatching, ["Template"], default)
            .Single(static c => c.InputPort == "Template");

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var variants = new List<ImageContractVariant>();
        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new("Default", depth, ch,
                    "Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && ch == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection.",
                    "Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry.",
                    "8-bit 0..255 feature extraction working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var ch in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, ch, "Unsupported bit depth for planar feature matching.", "IMAGE_DEPTH_UNSUPPORTED"));

        return ports.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before feature extraction.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 feature extraction domain.",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before the native image call.",
            "Not applicable.", ImageContractInputValuePolicy.Any, code, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
