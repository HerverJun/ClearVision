// BlobLabelingCore.cs
// Blob 分类标注算子纯托管核心逻辑与图像输入契约（零 OpenCV 原生依赖）

using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum BlobLabelByKind
{
    Area,
    Circularity,
    AspectRatio,
    Position
}

internal enum BlobLabelingThresholdModeKind
{
    Bypassed,
    Otsu,
    InputBinary
}

internal readonly record struct BlobBoundingBox(int X, int Y, int Width, int Height);

internal readonly record struct BlobPoint2D(double X, double Y);

internal readonly record struct BlobBgrColor(byte B, byte G, byte R);

internal sealed record BlobLabelThreshold(string Name, double Min, double Max);

internal sealed record BlobLabelCandidate(
    BlobBoundingBox BoundingBox,
    BlobPoint2D Center,
    double Area,
    double Circularity,
    double AspectRatio,
    int ContourIndex = -1);

internal sealed record EvaluatedBlobLabel(
    int Index,
    string Label,
    BlobLabelCandidate Candidate,
    BlobBgrColor Color);

internal sealed record BlobLabelingParameters(
    BlobLabelByKind LabelBy,
    string CanonicalLabelBy,
    bool DrawLabels,
    IReadOnlyList<BlobLabelThreshold> Thresholds,
    BlobLabelingThresholdModeKind ThresholdMode,
    string CanonicalThresholdMode);

internal static class BlobLabelingCore
{
    public const string DefaultLabelBy = "Area";
    public const string DefaultThresholds = "[]";
    public const bool DefaultDrawLabels = true;
    public const string DefaultThresholdMode = "Otsu";

    private const double ZeroMomentEpsilon = 1e-9;
    private const double MinPerimeterEpsilon = 1e-6;
    private const double MaxPixelCoordinate = 1_000_000_000.0;

    public delegate (bool Handled, bool IsValid, BlobLabelCandidate? Candidate) CustomBlobItemParser(object item);

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        // ThresholdMode 声明了 SatisfiedByInputPorts = ["Blobs"]；静态校验阶段无连接上下文，
        // 故仅校验无条件生效的 LabelBy、DrawLabels 与 Thresholds，将 ThresholdMode 延后至未连入 Blobs 端口的执行期闭环。
        return TryResolveParameters(@operator, hasBlobsInput: true, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryGetBlobsInput(IReadOnlyDictionary<string, object>? inputs, out object? rawBlobsInput)
    {
        if (inputs is null)
        {
            rawBlobsInput = null;
            return false;
        }

        if (inputs.TryGetValue("Blobs", out rawBlobsInput))
        {
            return true;
        }

        foreach (var pair in inputs)
        {
            if (pair.Key.Equals("Blobs", StringComparison.OrdinalIgnoreCase))
            {
                rawBlobsInput = pair.Value;
                return true;
            }
        }

        rawBlobsInput = null;
        return false;
    }

    public static bool TryResolveParameters(
        Operator @operator,
        bool hasBlobsInput,
        out BlobLabelingParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "LabelBy", DefaultLabelBy, out var rawLabelBy) ||
            !TryParseLabelBy(rawLabelBy, out var labelBy, out var canonicalLabelBy))
        {
            return Fail("LabelBy must be Area, Circularity, AspectRatio or Position.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "DrawLabels", DefaultDrawLabels, out var drawLabels))
        {
            return Fail("DrawLabels must be a boolean value.", out error);
        }

        if (!TryResolveThresholdsParam(@operator, out var thresholds, out error))
        {
            return false;
        }

        BlobLabelingThresholdModeKind thresholdMode;
        string canonicalThresholdMode;
        if (hasBlobsInput)
        {
            // Blobs 端口显式连入时彻底隔离 ThresholdMode 参数，不读取也不校验。
            thresholdMode = BlobLabelingThresholdModeKind.Bypassed;
            canonicalThresholdMode = "Bypassed";
        }
        else
        {
            if (!TryReadStrictStringParam(@operator, "ThresholdMode", DefaultThresholdMode, out var rawThresholdMode) ||
                !TryParseThresholdMode(rawThresholdMode, out thresholdMode, out canonicalThresholdMode))
            {
                return Fail("ThresholdMode must be Otsu or InputBinary.", out error);
            }
        }

        parameters = new BlobLabelingParameters(
            labelBy,
            canonicalLabelBy,
            drawLabels,
            thresholds,
            thresholdMode,
            canonicalThresholdMode);
        error = string.Empty;
        return true;
    }

    public static bool TryParseThresholds(string? json, out List<BlobLabelThreshold> thresholds, out string error)
    {
        thresholds = new List<BlobLabelThreshold>();
        if (string.IsNullOrWhiteSpace(json))
        {
            error = string.Empty;
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Fail("Thresholds must be a valid JSON array of { Name, Min, Max } objects.", out error);
            }

            return TryParseThresholdsFromJsonArray(document.RootElement, out thresholds, out error);
        }
        catch (JsonException)
        {
            thresholds = new List<BlobLabelThreshold>();
            return Fail("Thresholds must be a valid JSON array.", out error);
        }
    }

    public static bool TryCreateContourMeasurement(
        double area,
        double perimeter,
        BlobBoundingBox boundingBox,
        double m00,
        double m10,
        double m01,
        IReadOnlyList<Position>? contourPoints,
        int contourIndex,
        out BlobLabelCandidate candidate)
    {
        if (!double.IsFinite(area) ||
            area <= 0.0 ||
            boundingBox.Width <= 0 ||
            boundingBox.Height <= 0)
        {
            candidate = null!;
            return false;
        }

        var circularity = ComputeCircularity(area, perimeter);
        var aspectRatio = ComputeAspectRatio(boundingBox.Width, boundingBox.Height);
        if (aspectRatio <= 0.0)
        {
            candidate = null!;
            return false;
        }

        var center = ComputeSafeCentroid(m00, m10, m01, contourPoints, boundingBox);
        candidate = new BlobLabelCandidate(
            boundingBox,
            center,
            area,
            circularity,
            aspectRatio,
            contourIndex);
        return true;
    }

    public static double ComputeCircularity(double area, double perimeter)
    {
        if (!double.IsFinite(area) ||
            area <= 0.0 ||
            !double.IsFinite(perimeter) ||
            perimeter <= MinPerimeterEpsilon)
        {
            return 0.0;
        }

        var denom = perimeter * perimeter;
        if (!double.IsFinite(denom) || denom <= 0.0)
        {
            return 0.0;
        }

        var circularity = 4.0 * Math.PI * area / denom;
        return double.IsFinite(circularity) && circularity >= 0.0 ? circularity : 0.0;
    }

    public static double ComputeAspectRatio(double width, double height)
    {
        if (!double.IsFinite(width) ||
            !double.IsFinite(height) ||
            width <= 0.0 ||
            height <= 0.0)
        {
            return 0.0;
        }

        var ratio = width / height;
        return double.IsFinite(ratio) && ratio > 0.0 ? ratio : 0.0;
    }

    public static BlobPoint2D ComputeSafeCentroid(
        double m00,
        double m10,
        double m01,
        IReadOnlyList<Position>? contourPoints,
        BlobBoundingBox boundingBox)
    {
        if (double.IsFinite(m00) &&
            Math.Abs(m00) > ZeroMomentEpsilon &&
            double.IsFinite(m10) &&
            double.IsFinite(m01))
        {
            var cx = m10 / m00;
            var cy = m01 / m00;
            if (double.IsFinite(cx) && double.IsFinite(cy))
            {
                return new BlobPoint2D(cx, cy);
            }
        }

        if (contourPoints is { Count: > 0 })
        {
            double sumX = 0.0;
            double sumY = 0.0;
            var validCount = 0;
            for (var i = 0; i < contourPoints.Count; i++)
            {
                var pt = contourPoints[i];
                if (double.IsFinite(pt.X) && double.IsFinite(pt.Y))
                {
                    sumX += pt.X;
                    sumY += pt.Y;
                    validCount++;
                }
            }

            if (validCount > 0)
            {
                var meanX = sumX / validCount;
                var meanY = sumY / validCount;
                if (double.IsFinite(meanX) && double.IsFinite(meanY))
                {
                    return new BlobPoint2D(meanX, meanY);
                }
            }
        }

        return new BlobPoint2D(
            boundingBox.X + (boundingBox.Width * 0.5),
            boundingBox.Y + (boundingBox.Height * 0.5));
    }

    public static bool TryParseBlobInput(
        object? raw,
        out List<BlobLabelCandidate> blobs,
        out string error,
        CustomBlobItemParser? customItemParser = null)
    {
        blobs = new List<BlobLabelCandidate>();
        if (raw is null or string or JsonElement
            {
                ValueKind: JsonValueKind.Null
                    or JsonValueKind.Undefined
                    or JsonValueKind.String
                    or JsonValueKind.Number
                    or JsonValueKind.True
                    or JsonValueKind.False
            })
        {
            return Fail("Input 'Blobs' is present but null or not a valid blob collection.", out error);
        }

        if (customItemParser is not null)
        {
            var customTop = customItemParser(raw);
            if (customTop.Handled)
            {
                if (!customTop.IsValid || customTop.Candidate is null)
                {
                    return Fail("Input 'Blobs' contour item is degenerate or invalid.", out error);
                }

                blobs.Add(customTop.Candidate);
                error = string.Empty;
                return true;
            }
        }

        if (IsSingleDictionaryLikeItem(raw))
        {
            if (!TryParseBlobItem(raw, out var singleCandidate, out error, customItemParser))
            {
                return false;
            }

            blobs.Add(singleCandidate);
            error = string.Empty;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
        {
            var index = 0;
            foreach (var element in jsonArray.EnumerateArray())
            {
                if (!TryParseBlobItem(element, out var candidate, out var itemError, customItemParser))
                {
                    blobs.Clear();
                    return Fail($"Input 'Blobs' item[{index}] is invalid: {itemError}", out error);
                }

                blobs.Add(candidate);
                index++;
            }

            error = string.Empty;
            return true;
        }

        if (raw is IEnumerable enumerable)
        {
            var index = 0;
            foreach (var item in enumerable)
            {
                if (!TryParseBlobItem(item, out var candidate, out var itemError, customItemParser))
                {
                    blobs.Clear();
                    return Fail($"Input 'Blobs' item[{index}] is invalid: {itemError}", out error);
                }

                blobs.Add(candidate);
                index++;
            }

            error = string.Empty;
            return true;
        }

        return Fail("Input 'Blobs' is present but has an unsupported format.", out error);
    }

    public static bool TryParseBlobDictionary(
        IReadOnlyDictionary<string, object?> dict,
        out BlobLabelCandidate blob,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(dict);
        blob = null!;

        if (!TryReadRequiredFiniteField(dict, "X", out var x) ||
            !TryReadRequiredFiniteField(dict, "Y", out var y) ||
            !TryReadRequiredFiniteField(dict, "Width", out var width) ||
            !TryReadRequiredFiniteField(dict, "Height", out var height))
        {
            return Fail("Blob dictionary requires finite X, Y, Width, and Height.", out error);
        }

        if (width <= 0.0 ||
            height <= 0.0 ||
            width > MaxPixelCoordinate ||
            height > MaxPixelCoordinate ||
            Math.Abs(x) > MaxPixelCoordinate ||
            Math.Abs(y) > MaxPixelCoordinate)
        {
            return Fail("Blob dictionary requires positive Width/Height and bounded pixel coordinates.", out error);
        }

        var rect = new BlobBoundingBox(
            (int)Math.Round(x, MidpointRounding.AwayFromZero),
            (int)Math.Round(y, MidpointRounding.AwayFromZero),
            Math.Max(1, (int)Math.Round(width, MidpointRounding.AwayFromZero)),
            Math.Max(1, (int)Math.Round(height, MidpointRounding.AwayFromZero)));

        double area;
        if (TryFindField(dict, "Area", out var rawArea))
        {
            if (!TryConvertFiniteDouble(rawArea, out area) || area <= 0.0)
            {
                return Fail("Blob dictionary Area must be a finite positive number.", out error);
            }
        }
        else
        {
            area = width * height;
            if (!double.IsFinite(area) || area <= 0.0)
            {
                return Fail("Computed blob Area must be finite and positive.", out error);
            }
        }

        double circularity;
        if (TryFindField(dict, "Circularity", out var rawCircularity))
        {
            if (!TryConvertFiniteDouble(rawCircularity, out circularity) || circularity < 0.0)
            {
                return Fail("Blob dictionary Circularity must be a finite non-negative number.", out error);
            }
        }
        else
        {
            circularity = EstimateRectangularCircularity(width, height);
        }

        double aspectRatio;
        if (TryFindField(dict, "AspectRatio", out var rawAspectRatio))
        {
            if (!TryConvertFiniteDouble(rawAspectRatio, out aspectRatio) || aspectRatio <= 0.0)
            {
                return Fail("Blob dictionary AspectRatio must be a finite positive number.", out error);
            }
        }
        else
        {
            aspectRatio = ComputeAspectRatio(width, height);
            if (aspectRatio <= 0.0)
            {
                return Fail("Computed blob AspectRatio must be finite and positive.", out error);
            }
        }

        double centerX;
        if (TryFindField(dict, "CenterX", out var rawCenterX))
        {
            if (!TryConvertFiniteDouble(rawCenterX, out centerX))
            {
                return Fail("Blob dictionary CenterX must be a finite number.", out error);
            }
        }
        else
        {
            centerX = rect.X + (rect.Width * 0.5);
        }

        double centerY;
        if (TryFindField(dict, "CenterY", out var rawCenterY))
        {
            if (!TryConvertFiniteDouble(rawCenterY, out centerY))
            {
                return Fail("Blob dictionary CenterY must be a finite number.", out error);
            }
        }
        else
        {
            centerY = rect.Y + (rect.Height * 0.5);
        }

        blob = new BlobLabelCandidate(
            rect,
            new BlobPoint2D(centerX, centerY),
            area,
            circularity,
            aspectRatio);
        error = string.Empty;
        return true;
    }

    public static List<EvaluatedBlobLabel> EvaluateBlobs(
        IReadOnlyList<BlobLabelCandidate> candidates,
        BlobLabelByKind labelBy,
        int imageHeight,
        IReadOnlyList<BlobLabelThreshold> thresholds)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(thresholds);

        var evaluated = new List<EvaluatedBlobLabel>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var blob = candidates[i];
            if (!double.IsFinite(blob.Area) ||
                blob.Area <= 0.0 ||
                !double.IsFinite(blob.Circularity) ||
                blob.Circularity < 0.0 ||
                !double.IsFinite(blob.AspectRatio) ||
                blob.AspectRatio <= 0.0 ||
                !double.IsFinite(blob.Center.X) ||
                !double.IsFinite(blob.Center.Y))
            {
                continue;
            }

            var feature = SelectFeature(blob, labelBy);
            var label = ResolveLabel(labelBy, feature, blob.Center, imageHeight, thresholds);
            var color = ComputeLabelColor(label);
            var contiguousIndex = evaluated.Count + 1;
            evaluated.Add(new EvaluatedBlobLabel(contiguousIndex, label, blob, color));
        }

        return evaluated;
    }

    public static Dictionary<string, object> ToLabelDictionary(EvaluatedBlobLabel evaluated)
    {
        ArgumentNullException.ThrowIfNull(evaluated);
        return new Dictionary<string, object>
        {
            { "Index", evaluated.Index },
            { "Label", evaluated.Label },
            { "Area", evaluated.Candidate.Area },
            { "Circularity", evaluated.Candidate.Circularity },
            { "AspectRatio", evaluated.Candidate.AspectRatio },
            { "CenterX", evaluated.Candidate.Center.X },
            { "CenterY", evaluated.Candidate.Center.Y }
        };
    }

    public static double SelectFeature(BlobLabelCandidate blob, BlobLabelByKind labelBy) =>
        labelBy switch
        {
            BlobLabelByKind.Circularity => blob.Circularity,
            BlobLabelByKind.AspectRatio => blob.AspectRatio,
            BlobLabelByKind.Position => blob.Center.Y,
            _ => blob.Area
        };

    public static string ResolveLabel(
        BlobLabelByKind labelBy,
        double feature,
        BlobPoint2D center,
        int imageHeight,
        IReadOnlyList<BlobLabelThreshold> thresholds)
    {
        if (thresholds.Count > 0)
        {
            for (var i = 0; i < thresholds.Count; i++)
            {
                var threshold = thresholds[i];
                if (feature >= threshold.Min && feature <= threshold.Max)
                {
                    return threshold.Name;
                }
            }

            return "Unclassified";
        }

        switch (labelBy)
        {
            case BlobLabelByKind.Circularity:
                return feature > 0.8 ? "Round" : "Irregular";
            case BlobLabelByKind.AspectRatio:
                if (feature > 1.3)
                {
                    return "Wide";
                }

                if (feature < 0.7)
                {
                    return "Tall";
                }

                return "SquareLike";
            case BlobLabelByKind.Position:
                if (center.Y < imageHeight / 3.0)
                {
                    return "Top";
                }

                if (center.Y < imageHeight * 2.0 / 3.0)
                {
                    return "Middle";
                }

                return "Bottom";
            default:
                if (feature < 200.0)
                {
                    return "Small";
                }

                if (feature < 1500.0)
                {
                    return "Medium";
                }

                return "Large";
        }
    }

    public static uint ComputeFnv1a32(string? text)
    {
        const uint offsetBasis = 2166136261u;
        const uint prime = 16777619u;

        if (string.IsNullOrEmpty(text))
        {
            return offsetBasis;
        }

        var maxByteCount = Encoding.UTF8.GetMaxByteCount(text.Length);
        Span<byte> buffer = maxByteCount <= 256
            ? stackalloc byte[256]
            : new byte[maxByteCount];
        var written = Encoding.UTF8.GetBytes(text.AsSpan(), buffer);

        var hash = offsetBasis;
        for (var i = 0; i < written; i++)
        {
            hash ^= buffer[i];
            hash *= prime;
        }

        return hash;
    }

    public static BlobBgrColor ComputeLabelColor(string? label)
    {
        var hash = ComputeFnv1a32(label);
        var b = (byte)(50u + (hash % 180u));
        var g = (byte)(50u + ((hash / 3u) % 180u));
        var r = (byte)(50u + ((hash / 7u) % 180u));
        return new BlobBgrColor(b, g, r);
    }

    public const int SafeFixedPointDrawLimit = 16_384;

    public static bool TryClipBoxForDrawing(
        BlobBoundingBox box,
        int imageWidth,
        int imageHeight,
        out BlobBoundingBox clippedBox)
    {
        clippedBox = default;
        if (imageWidth <= 0 || imageHeight <= 0 || box.Width <= 0 || box.Height <= 0)
        {
            return false;
        }

        var minX = Math.Max(-64L, -SafeFixedPointDrawLimit);
        var minY = Math.Max(-64L, -SafeFixedPointDrawLimit);
        var maxX = Math.Min((long)imageWidth + 64L, SafeFixedPointDrawLimit);
        var maxY = Math.Min((long)imageHeight + 64L, SafeFixedPointDrawLimit);

        var boxLeft = (long)box.X;
        var boxTop = (long)box.Y;
        var boxRight = boxLeft + box.Width;
        var boxBottom = boxTop + box.Height;

        if (boxRight <= 0 || boxBottom <= 0 || boxLeft >= imageWidth || boxTop >= imageHeight)
        {
            return false;
        }

        var left = (int)Math.Clamp(boxLeft, minX, maxX);
        var top = (int)Math.Clamp(boxTop, minY, maxY);
        var right = (int)Math.Clamp(boxRight, minX, maxX);
        var bottom = (int)Math.Clamp(boxBottom, minY, maxY);
        if (right <= left || bottom <= top)
        {
            return false;
        }

        clippedBox = new BlobBoundingBox(left, top, right - left, bottom - top);
        return true;
    }

    public static bool TryResolveLabelTextAnchor(
        BlobBoundingBox box,
        int imageWidth,
        int imageHeight,
        out (int X, int Y) anchor)
    {
        anchor = default;
        if (!TryClipBoxForDrawing(box, imageWidth, imageHeight, out var clipped))
        {
            return false;
        }

        var maxDrawX = Math.Min(Math.Max(0, imageWidth - 1), SafeFixedPointDrawLimit);
        var maxDrawY = Math.Min(Math.Max(0, imageHeight - 1), SafeFixedPointDrawLimit);
        var minDrawY = Math.Min(15, maxDrawY);

        var x = Math.Clamp(clipped.X, 0, maxDrawX);
        var y = Math.Clamp((long)clipped.Y - 4L, minDrawY, maxDrawY);
        anchor = (x, (int)y);
        return true;
    }

    public static double EstimateRectangularCircularity(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0.0 || height <= 0.0)
        {
            return 0.0;
        }

        var area = width * height;
        var perimeter = 2.0 * (width + height);
        return ComputeCircularity(area, perimeter);
    }

    private static bool TryResolveThresholdsParam(
        Operator @operator,
        out List<BlobLabelThreshold> thresholds,
        out string error)
    {
        var raw = FindRaw(@operator, "Thresholds");
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            thresholds = new List<BlobLabelThreshold>();
            error = string.Empty;
            return true;
        }

        if (raw is string json)
        {
            return TryParseThresholds(json, out thresholds, out error);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } jsonString)
        {
            return TryParseThresholds(jsonString.GetString(), out thresholds, out error);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
        {
            return TryParseThresholdsFromJsonArray(jsonArray, out thresholds, out error);
        }

        thresholds = new List<BlobLabelThreshold>();
        return Fail("Thresholds must be a valid JSON array of { Name, Min, Max } objects.", out error);
    }

    private static bool TryParseThresholdsFromJsonArray(
        JsonElement arrayElement,
        out List<BlobLabelThreshold> thresholds,
        out string error)
    {
        thresholds = new List<BlobLabelThreshold>();
        foreach (var element in arrayElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                thresholds.Clear();
                return Fail("Thresholds items must be JSON objects containing Name, Min, and Max.", out error);
            }

            var nameCount = 0;
            var minCount = 0;
            var maxCount = 0;
            JsonElement nameElement = default;
            JsonElement minElement = default;
            JsonElement maxElement = default;

            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Name.Equals("Name", StringComparison.OrdinalIgnoreCase))
                {
                    nameCount++;
                    nameElement = prop.Value;
                }
                else if (prop.Name.Equals("Min", StringComparison.OrdinalIgnoreCase))
                {
                    minCount++;
                    minElement = prop.Value;
                }
                else if (prop.Name.Equals("Max", StringComparison.OrdinalIgnoreCase))
                {
                    maxCount++;
                    maxElement = prop.Value;
                }
            }

            if (nameCount != 1 || minCount != 1 || maxCount != 1)
            {
                thresholds.Clear();
                return Fail("Each threshold object must explicitly provide unique Name, Min, and Max fields.", out error);
            }

            if (nameElement.ValueKind != JsonValueKind.String)
            {
                thresholds.Clear();
                return Fail("Threshold Name must be a non-empty string.", out error);
            }

            var name = nameElement.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                thresholds.Clear();
                return Fail("Threshold Name must not be empty or whitespace.", out error);
            }

            if (!TryParseJsonFiniteDouble(minElement, out var min) ||
                !TryParseJsonFiniteDouble(maxElement, out var max) ||
                min > max)
            {
                thresholds.Clear();
                return Fail("Thresholds must specify finite Min and Max values with Min <= Max.", out error);
            }

            thresholds.Add(new BlobLabelThreshold(name, min, max));
        }

        error = string.Empty;
        return true;
    }

    private static bool TryParseJsonFiniteDouble(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value))
        {
            return double.IsFinite(value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString()?.Trim();
            if (!string.IsNullOrEmpty(text) &&
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return double.IsFinite(value);
            }
        }

        value = double.NaN;
        return false;
    }

    private static bool IsSingleDictionaryLikeItem(object raw) =>
        raw is IDictionary<string, object>
            or IReadOnlyDictionary<string, object?>
            or IReadOnlyDictionary<string, object>
            or IDictionary
            or JsonElement { ValueKind: JsonValueKind.Object };

    private static bool TryParseBlobItem(
        object? raw,
        out BlobLabelCandidate candidate,
        out string error,
        CustomBlobItemParser? customItemParser)
    {
        candidate = null!;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return Fail("Blob item cannot be null.", out error);
        }

        if (customItemParser is not null)
        {
            var custom = customItemParser(raw);
            if (custom.Handled)
            {
                if (!custom.IsValid || custom.Candidate is null)
                {
                    return Fail("Blob contour item is degenerate or invalid.", out error);
                }

                candidate = custom.Candidate;
                error = string.Empty;
                return true;
            }
        }

        if (raw is IReadOnlyDictionary<string, object?> nullableReadOnlyDict)
        {
            return TryParseBlobDictionary(nullableReadOnlyDict, out candidate, out error);
        }

        if (raw is IDictionary<string, object> typedDict)
        {
            var normalized = new Dictionary<string, object?>(typedDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in typedDict)
            {
                normalized[pair.Key] = pair.Value;
            }

            return TryParseBlobDictionary(normalized, out candidate, out error);
        }

        if (raw is IReadOnlyDictionary<string, object> readOnlyDict)
        {
            var normalized = new Dictionary<string, object?>(readOnlyDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in readOnlyDict)
            {
                normalized[pair.Key] = pair.Value;
            }

            return TryParseBlobDictionary(normalized, out candidate, out error);
        }

        if (raw is IDictionary legacyDict)
        {
            var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in legacyDict)
            {
                if (entry.Key is null)
                {
                    continue;
                }

                var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(key))
                {
                    normalized[key] = entry.Value;
                }
            }

            return TryParseBlobDictionary(normalized, out candidate, out error);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Object } jsonObject)
        {
            var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in jsonObject.EnumerateObject())
            {
                normalized[prop.Name] = prop.Value;
            }

            return TryParseBlobDictionary(normalized, out candidate, out error);
        }

        return Fail($"Unsupported blob item type '{raw.GetType().Name}'.", out error);
    }

    private static bool TryReadRequiredFiniteField(
        IReadOnlyDictionary<string, object?> dict,
        string key,
        out double value)
    {
        if (!TryFindField(dict, key, out var raw))
        {
            value = double.NaN;
            return false;
        }

        return TryConvertFiniteDouble(raw, out value);
    }

    private static bool TryFindField(
        IReadOnlyDictionary<string, object?> dict,
        string key,
        out object? value)
    {
        if (dict.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in dict)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    public static bool TryConvertFiniteDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case null:
                value = double.NaN;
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
            case string str:
            {
                var trimmed = str.Trim();
                if (trimmed.Length == 0 ||
                    !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    value = double.NaN;
                    return false;
                }

                return double.IsFinite(value);
            }
            case JsonElement je:
                return TryParseJsonFiniteDouble(je, out value);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            var trimmed = parameter.Name.Trim();
            if (!seen.Add(trimmed))
            {
                error = $"Duplicate or case-conflicting parameter '{trimmed}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s when bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je:
                value = je.GetBoolean();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je
                when bool.TryParse(je.GetString()?.Trim(), out var parsedJsonBool):
                value = parsedJsonBool;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string text)
        {
            value = text.Trim();
            return value.Length > 0;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = (je.GetString() ?? string.Empty).Trim();
            return value.Length > 0;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryParseLabelBy(string raw, out BlobLabelByKind kind, out string canonical)
    {
        (var ok, kind, canonical) = raw.ToLowerInvariant() switch
        {
            "area" => (true, BlobLabelByKind.Area, "Area"),
            "circularity" => (true, BlobLabelByKind.Circularity, "Circularity"),
            "aspectratio" => (true, BlobLabelByKind.AspectRatio, "AspectRatio"),
            "position" => (true, BlobLabelByKind.Position, "Position"),
            _ => (false, default, string.Empty)
        };
        return ok;
    }

    private static bool TryParseThresholdMode(string raw, out BlobLabelingThresholdModeKind mode, out string canonical)
    {
        (var ok, mode, canonical) = raw.ToLowerInvariant() switch
        {
            "otsu" => (true, BlobLabelingThresholdModeKind.Otsu, "Otsu"),
            "inputbinary" => (true, BlobLabelingThresholdModeKind.InputBinary, "InputBinary"),
            _ => (false, default, string.Empty)
        };
        return ok;
    }

    private static object? FindRaw(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class BlobLabelingImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Input serves as visualization base and (when Blobs port is disconnected) is converted to single-channel grayscale for Otsu quantization or non-zero binary mask extraction.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && channels == 3
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    "C1/C4 -> CV_8UC3 visualization canvas; non-8U gray -> per-image affine range quantization to CV_8UC1 for Otsu (InputBinary compares exact non-zero foreground).",
                    "Visualization Image output is always CV_8UC3; Labels and Count are geometric classification summaries.",
                    "8-bit 0..255 working domain for Otsu segmentation and visualization; InputBinary treats any non-zero pixel as foreground.",
                    depth == "CV_32F"
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout for blob classification and BGR visualization.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    "Unsupported bit depth for blob segmentation and 8-bit BGR label rendering.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return imageInputPorts
            .Select(port => new ImageInputContract(
                port,
                AllowedDepths,
                [1, 3, 4],
                ["CV_8U"],
                "Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs.",
                "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 for Otsu segmentation and CV_8UC3 visualization.",
                "Visualization Image output is always CV_8UC3.",
                "8-bit 0..255 working domain for Otsu; exact non-zero foreground comparison for InputBinary.",
                variants,
                "RejectNaNAndInfinityForFloatingVariants",
                "IMAGE_DEPTH_UNSUPPORTED",
                OperatorImageContractResolver.ContractVersion))
            .ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before native OpenCV processing.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
