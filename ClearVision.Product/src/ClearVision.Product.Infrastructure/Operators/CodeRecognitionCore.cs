using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ZXing;
using ZXing.Common;
using ZXing.Multi;

namespace ClearVision.Product.Infrastructure.Operators;

public enum CodeRecognitionTargetFormat
{
    All = 0,
    QR = 1,
    Code128 = 2,
    DataMatrix = 3,
    EAN13 = 4,
    Code39 = 5
}

public readonly record struct CodeRecognitionParameters(
    CodeRecognitionTargetFormat CodeType,
    int MaxResults);

public readonly record struct CodeRecognitionPoint2D(float X, float Y);

public sealed record CodeRecognitionDecodedItem(
    string Text,
    string Format,
    IReadOnlyList<CodeRecognitionPoint2D> Points);

public readonly record struct CodeRecognitionClippedSegment(int X1, int Y1, int X2, int Y2);

public static class CodeRecognitionCore
{
    public const string ImageInputPort = "Image";
    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const int DefaultMaxResults = 10;
    public const int MinMaxResults = 1;
    public const int MaxMaxResults = 100;
    public const int MaxImageDimension = 32_768;
    public const long MaxImagePixels = 100_000_000L;
    public const int MaxOpenCvLineCoordinate = 16_384;
    private const double DuplicateCenterTolerancePx = 12.0;

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv16S, DepthCv32S];
    public static readonly string[] AllDepths = [DepthCv8U, DepthCv8S, DepthCv16U, DepthCv16S, DepthCv32S, DepthCv32F, DepthCv64F];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out CodeRecognitionParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadCodeTypeParam(@operator, out var codeType, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "MaxResults", DefaultMaxResults, out var maxResults, out error))
        {
            return false;
        }

        if (maxResults < MinMaxResults || maxResults > MaxMaxResults)
        {
            error = $"MaxResults must be an integer in [{MinMaxResults}, {MaxMaxResults}] (got {maxResults}).";
            return false;
        }

        parameters = new CodeRecognitionParameters(codeType, maxResults);
        error = string.Empty;
        return true;
    }

    public static bool TryParseCodeType(string? raw, out CodeRecognitionTargetFormat format)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            format = CodeRecognitionTargetFormat.All;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "all":
                format = CodeRecognitionTargetFormat.All;
                return true;
            case "qr":
                format = CodeRecognitionTargetFormat.QR;
                return true;
            case "code128":
                format = CodeRecognitionTargetFormat.Code128;
                return true;
            case "datamatrix":
                format = CodeRecognitionTargetFormat.DataMatrix;
                return true;
            case "ean13":
                format = CodeRecognitionTargetFormat.EAN13;
                return true;
            case "code39":
                format = CodeRecognitionTargetFormat.Code39;
                return true;
            default:
                format = default;
                return false;
        }
    }

    public static bool TryNormalizeInputImagePort(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(ImageInputPort, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous input image keys detected: '{matchedKey}' and '{key}'. Provide only a single '{ImageInputPort}' key.";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is not null && !matchedKey.Equals(ImageInputPort, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[ImageInputPort] = value;
        }

        return true;
    }

    public static bool TryValidateImageDimensions(
        int width,
        int height,
        out int pixelCount,
        out string error)
    {
        pixelCount = 0;
        if (width < 1 || height < 1)
        {
            error = $"Input image dimensions must be positive (got {width}x{height}).";
            return false;
        }

        if (width > MaxImageDimension || height > MaxImageDimension)
        {
            error = $"Input image dimensions {width}x{height} exceed the maximum allowed dimension ({MaxImageDimension}px).";
            return false;
        }

        var totalPixels = (long)width * height;
        if (totalPixels > MaxImagePixels)
        {
            error = $"Input image pixel count {totalPixels} exceeds the maximum allowed budget ({MaxImagePixels}).";
            return false;
        }

        pixelCount = (int)totalPixels;
        error = string.Empty;
        return true;
    }

    public static void QuantizeFiniteValuesToGray8(
        ReadOnlySpan<double> values,
        Span<byte> destination,
        double minValue,
        double maxValue)
    {
        if (destination.Length < values.Length)
        {
            throw new ArgumentException("Destination span is smaller than source span.", nameof(destination));
        }

        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue) || maxValue <= minValue)
        {
            destination.Slice(0, values.Length).Clear();
            return;
        }

        var range = maxValue - minValue;
        var scale = 255.0 / range;
        var canUseAffine = double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minValue * scale);

        for (var i = 0; i < values.Length; i++)
        {
            var x = values[i];
            double t;
            if (canUseAffine)
            {
                t = Math.Clamp((x - minValue) * scale, 0.0, 255.0);
            }
            else if (double.IsFinite(range) && range > 0.0)
            {
                t = Math.Clamp((x - minValue) / range, 0.0, 1.0) * 255.0;
            }
            else
            {
                // Huge symmetric finite range where maxValue - minValue overflows double.MaxValue
                var halfMax = maxValue * 0.5;
                var halfMin = minValue * 0.5;
                var halfRange = halfMax - halfMin;
                t = halfRange > 0.0
                    ? Math.Clamp(((x * 0.5) - halfMin) / halfRange, 0.0, 1.0) * 255.0
                    : 0.0;
            }

            destination[i] = (byte)Math.Clamp((int)Math.Round(t, MidpointRounding.AwayFromZero), 0, 255);
        }
    }

    public static List<BarcodeFormat> ResolveBarcodeFormats(CodeRecognitionTargetFormat codeType)
    {
        return codeType switch
        {
            CodeRecognitionTargetFormat.QR => [BarcodeFormat.QR_CODE],
            CodeRecognitionTargetFormat.Code128 => [BarcodeFormat.CODE_128],
            CodeRecognitionTargetFormat.DataMatrix => [BarcodeFormat.DATA_MATRIX],
            CodeRecognitionTargetFormat.EAN13 => [BarcodeFormat.EAN_13],
            CodeRecognitionTargetFormat.Code39 => [BarcodeFormat.CODE_39],
            _ =>
            [
                BarcodeFormat.QR_CODE,
                BarcodeFormat.CODE_128,
                BarcodeFormat.DATA_MATRIX,
                BarcodeFormat.EAN_13,
                BarcodeFormat.CODE_39,
                BarcodeFormat.EAN_8,
                BarcodeFormat.UPC_A,
                BarcodeFormat.UPC_E,
                BarcodeFormat.CODABAR,
                BarcodeFormat.ITF,
                BarcodeFormat.AZTEC,
                BarcodeFormat.PDF_417
            ]
        };
    }

    public static IReadOnlyList<CodeRecognitionDecodedItem> DecodeGray8Buffer(
        byte[] luminance,
        int width,
        int height,
        CodeRecognitionParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(luminance);

        if (!TryValidateImageDimensions(width, height, out var pixelCount, out var dimError))
        {
            throw new ArgumentOutOfRangeException(nameof(width), dimError);
        }

        if (luminance.Length < pixelCount)
        {
            throw new ArgumentException(
                $"Luminance buffer length ({luminance.Length}) is smaller than required pixel count ({pixelCount}).",
                nameof(luminance));
        }

        if (parameters.MaxResults < MinMaxResults || parameters.MaxResults > MaxMaxResults)
        {
            throw new ArgumentOutOfRangeException(
                nameof(parameters),
                $"MaxResults must be in [{MinMaxResults}, {MaxMaxResults}] (got {parameters.MaxResults}).");
        }

        var source = new RGBLuminanceSource(luminance, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        var hints = new Dictionary<DecodeHintType, object>
        {
            { DecodeHintType.TRY_HARDER, true },
            { DecodeHintType.ALSO_INVERTED, true },
            { DecodeHintType.POSSIBLE_FORMATS, ResolveBarcodeFormats(parameters.CodeType) }
        };

        var rawResults = TryDecodeWithBinarizer(new GlobalHistogramBinarizer(source), hints);
        if (rawResults is null || rawResults.Length == 0)
        {
            rawResults = TryDecodeWithBinarizer(new HybridBinarizer(source), hints);
        }

        if (rawResults is null || rawResults.Length == 0)
        {
            return Array.Empty<CodeRecognitionDecodedItem>();
        }

        var candidates = new List<(CodeRecognitionDecodedItem Item, double? CenterX, double? CenterY)>(rawResults.Length);
        foreach (var result in rawResults)
        {
            if (result is null)
            {
                continue;
            }

            var validPoints = FilterFinitePoints(result.ResultPoints);
            var (centerX, centerY) = ComputeCenter(validPoints);
            var item = new CodeRecognitionDecodedItem(
                result.Text ?? string.Empty,
                result.BarcodeFormat.ToString(),
                validPoints);

            candidates.Add((item, centerX, centerY));
        }

        var deduped = new List<(CodeRecognitionDecodedItem Item, double? CenterX, double? CenterY)>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var isDuplicate = false;
            foreach (var existing in deduped)
            {
                if (!string.Equals(existing.Item.Format, candidate.Item.Format, StringComparison.Ordinal) ||
                    !string.Equals(existing.Item.Text, candidate.Item.Text, StringComparison.Ordinal))
                {
                    continue;
                }

                if (existing.CenterX.HasValue && existing.CenterY.HasValue &&
                    candidate.CenterX.HasValue && candidate.CenterY.HasValue)
                {
                    var dx = existing.CenterX.Value - candidate.CenterX.Value;
                    var dy = existing.CenterY.Value - candidate.CenterY.Value;
                    if ((dx * dx) + (dy * dy) <= DuplicateCenterTolerancePx * DuplicateCenterTolerancePx)
                    {
                        isDuplicate = true;
                        break;
                    }
                }
                else
                {
                    isDuplicate = true;
                    break;
                }
            }

            if (!isDuplicate)
            {
                deduped.Add(candidate);
            }
        }

        var ordered = deduped
            .OrderBy(c => c.Item.Format, StringComparer.Ordinal)
            .ThenBy(c => c.Item.Text, StringComparer.Ordinal)
            .ThenBy(c => c.CenterY ?? double.MaxValue)
            .ThenBy(c => c.CenterX ?? double.MaxValue)
            .Take(parameters.MaxResults)
            .Select(c => c.Item)
            .ToArray();

        return ordered;
    }

    public static bool TryClipPolygonSegments(
        IReadOnlyList<CodeRecognitionPoint2D>? points,
        int width,
        int height,
        out IReadOnlyList<CodeRecognitionClippedSegment> segments)
    {
        if (points is null || points.Count < 2 || width < 1 || height < 1)
        {
            segments = Array.Empty<CodeRecognitionClippedSegment>();
            return false;
        }

        var finitePoints = new List<CodeRecognitionPoint2D>(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (float.IsFinite(p.X) && float.IsFinite(p.Y))
            {
                finitePoints.Add(p);
            }
        }

        if (finitePoints.Count < 2)
        {
            segments = Array.Empty<CodeRecognitionClippedSegment>();
            return false;
        }

        var minX = 0.0;
        var minY = 0.0;
        var maxX = Math.Min((double)(width - 1), MaxOpenCvLineCoordinate);
        var maxY = Math.Min((double)(height - 1), MaxOpenCvLineCoordinate);
        var intMaxX = (int)maxX;
        var intMaxY = (int)maxY;

        var edgeCount = finitePoints.Count == 2 ? 1 : finitePoints.Count;
        var clipped = new List<CodeRecognitionClippedSegment>(edgeCount);

        for (var i = 0; i < edgeCount; i++)
        {
            var p1 = finitePoints[i];
            var p2 = finitePoints[(i + 1) % finitePoints.Count];

            if (TryClipSegmentLiangBarsky(
                    p1.X, p1.Y, p2.X, p2.Y,
                    minX, minY, maxX, maxY,
                    out var cx1, out var cy1, out var cx2, out var cy2))
            {
                var x1 = Math.Clamp((int)Math.Round(cx1, MidpointRounding.AwayFromZero), -MaxOpenCvLineCoordinate, intMaxX);
                var y1 = Math.Clamp((int)Math.Round(cy1, MidpointRounding.AwayFromZero), -MaxOpenCvLineCoordinate, intMaxY);
                var x2 = Math.Clamp((int)Math.Round(cx2, MidpointRounding.AwayFromZero), -MaxOpenCvLineCoordinate, intMaxX);
                var y2 = Math.Clamp((int)Math.Round(cy2, MidpointRounding.AwayFromZero), -MaxOpenCvLineCoordinate, intMaxY);
                clipped.Add(new CodeRecognitionClippedSegment(x1, y1, x2, y2));
            }
        }

        segments = clipped;
        return clipped.Count > 0;
    }

    private static Result[]? TryDecodeWithBinarizer(Binarizer binarizer, IDictionary<DecodeHintType, object> hints)
    {
        try
        {
            var bitmap = new BinaryBitmap(binarizer);
            var reader = new MultiFormatReader();
            var multiReader = new GenericMultipleBarcodeReader(reader);
            return multiReader.decodeMultiple(bitmap, hints);
        }
        catch (ReaderException)
        {
            return null;
        }
    }

    private static IReadOnlyList<CodeRecognitionPoint2D> FilterFinitePoints(ResultPoint[]? rawPoints)
    {
        if (rawPoints is null || rawPoints.Length == 0)
        {
            return Array.Empty<CodeRecognitionPoint2D>();
        }

        var filtered = new List<CodeRecognitionPoint2D>(rawPoints.Length);
        for (var i = 0; i < rawPoints.Length; i++)
        {
            var pt = rawPoints[i];
            if (pt is not null && float.IsFinite(pt.X) && float.IsFinite(pt.Y))
            {
                filtered.Add(new CodeRecognitionPoint2D(pt.X, pt.Y));
            }
        }

        return filtered;
    }

    private static (double? CenterX, double? CenterY) ComputeCenter(IReadOnlyList<CodeRecognitionPoint2D> points)
    {
        if (points.Count == 0)
        {
            return (null, null);
        }

        double sumX = 0.0;
        double sumY = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            sumX += points[i].X;
            sumY += points[i].Y;
        }

        return (sumX / points.Count, sumY / points.Count);
    }

    private static bool TryClipSegmentLiangBarsky(
        double x1, double y1,
        double x2, double y2,
        double minX, double minY,
        double maxX, double maxY,
        out double clippedX1, out double clippedY1,
        out double clippedX2, out double clippedY2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var t0 = 0.0;
        var t1 = 1.0;

        if (!ClipTest(-dx, x1 - minX, ref t0, ref t1) ||
            !ClipTest(dx, maxX - x1, ref t0, ref t1) ||
            !ClipTest(-dy, y1 - minY, ref t0, ref t1) ||
            !ClipTest(dy, maxY - y1, ref t0, ref t1))
        {
            clippedX1 = clippedY1 = clippedX2 = clippedY2 = 0.0;
            return false;
        }

        clippedX1 = x1 + (t0 * dx);
        clippedY1 = y1 + (t0 * dy);
        clippedX2 = x1 + (t1 * dx);
        clippedY2 = y1 + (t1 * dy);
        return true;
    }

    private static bool ClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0.0)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (p < 0.0)
        {
            if (r > t1)
            {
                return false;
            }

            if (r > t0)
            {
                t0 = r;
            }
        }
        else
        {
            if (r < t0)
            {
                return false;
            }

            if (r < t1)
            {
                t1 = r;
            }
        }

        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadCodeTypeParam(
        Operator @operator,
        out CodeRecognitionTargetFormat codeType,
        out string error)
    {
        codeType = CodeRecognitionTargetFormat.All;
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("CodeType", StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            error = string.Empty;
            return true;
        }

        string? text;
        if (raw is string s)
        {
            text = s;
        }
        else if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            text = je.GetString();
        }
        else
        {
            error = $"CodeType must be a string enum value (All, QR, Code128, DataMatrix, EAN13, Code39), got {raw.GetType().Name}: '{raw}'.";
            return false;
        }

        if (!TryParseCodeType(text, out codeType))
        {
            error = $"CodeType must be one of All, QR, Code128, DataMatrix, EAN13, or Code39 (got '{text}').";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                error = string.Empty;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                error = string.Empty;
                return true;
            case short s:
                value = s;
                error = string.Empty;
                return true;
            case byte b:
                value = b;
                error = string.Empty;
                return true;
            case string str:
                if (int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    error = string.Empty;
                    return true;
                }

                value = default;
                error = $"{paramName} must be a strict integer (got '{str}').";
                return false;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                var jsonText = je.GetString();
                if (jsonText is not null &&
                    int.TryParse(jsonText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var jsi))
                {
                    value = jsi;
                    error = string.Empty;
                    return true;
                }

                value = default;
                error = $"{paramName} must be a strict integer (got '{jsonText}').";
                return false;
            default:
                value = default;
                error = $"{paramName} must be a strict integer (got {raw.GetType().Name}: '{raw}').";
                return false;
        }
    }
}

public sealed class CodeRecognitionImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            CodeRecognitionCore.AdmittedDepths,
            CodeRecognitionCore.AdmittedChannels,
            "CV_8U is decoded natively; CV_16U, CV_32F, and CV_64F are converted via linear dynamic-range scaling to 8-bit luminance for ZXing decoding.",
            (depth, _) => depth == CodeRecognitionCore.DepthCv8U
                ? ImageContractVerification.VerifiedSupport
                : ImageContractVerification.VerifiedConversion,
            "Single-channel inputs are used directly; 3/4-channel inputs are converted to grayscale luminance. Non-8U depths use linear dynamic-range scaling to 8-bit luminance.",
            "Visualization output is an 8-bit BGR image (CV_8UC3) with clipped green locator boxes; decoded payloads are returned in additional outputs.",
            "Non-finite values (NaN/Infinity) in CV_32F and CV_64F inputs are rejected fail-closed.",
            evidence,
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: depth => depth is CodeRecognitionCore.DepthCv32F or CodeRecognitionCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            CodeRecognitionCore.AllDepths,
            CodeRecognitionCore.RejectedChannels,
            "Two-channel images are outside the supported CodeRecognition contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            CodeRecognitionCore.RejectedDepths,
            CodeRecognitionCore.AdmittedChannels,
            "Signed integer depths (CV_8S, CV_16S, CV_32S) are not supported by CodeRecognition.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            CodeRecognitionCore.AdmittedDepths,
            CodeRecognitionCore.AdmittedChannels,
            CodeRecognitionCore.AdmittedDepths,
            "Exact support for CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown).",
            "3/4-channel inputs convert to grayscale luminance; CV_16U/CV_32F/CV_64F apply linear dynamic-range scaling to 8-bit luminance.",
            "Output visualization image is CV_8UC3 BGR; decoded text, format, count, and locator points are returned in output metadata.",
            "Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
