// ContourMeasurementCore.cs
// 轮廓测量算子纯托管核心逻辑（零 OpenCV 原生依赖）

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ContourMeasurementSortBy { Area, Perimeter }
internal enum ContourPixelDepthKind { UInt8, UInt16, Float32 }

internal readonly record struct ContourMeasurementParameters(
    double Threshold, int MinArea, int MaxArea, ContourMeasurementSortBy SortBy, string CanonicalSortBy);

internal readonly record struct ContourThresholdDomain(
    double DomainMin, double DomainMax, double NativeThreshold, double BackgroundBaseline);

internal readonly record struct ContourRoiBounds(int X, int Y, int Width, int Height);
internal readonly record struct ContourPoint2D(double X, double Y);

internal readonly record struct ContourMeasurementItem(
    int Index, double Area, double GeometricArea, double WeightedArea, double Perimeter,
    double CenterX, double CenterY, ContourRoiBounds BoundingRect, double Circularity,
    double Extent, int ContourPointCount, double EquivalentDiameter, double UncertaintyPx);

internal static class ContourMeasurementCore
{
    public const double DefaultThreshold = 127.0;
    public const int DefaultMinArea = 100;
    public const int DefaultMaxArea = 100000;
    public const string DefaultSortBy = "Area";
    public const double ContrastEpsilon = 1e-9;
    public const double WeightEpsilon = 1e-9;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(Operator @operator, out ContourMeasurementParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictDoubleParam(@operator, "Threshold", DefaultThreshold, out var threshold) || threshold is < 0.0 or > 255.0)
            return Fail("Threshold must be a finite number within [0, 255].", out error);
        if (!TryReadStrictIntParam(@operator, "MinArea", DefaultMinArea, out var minArea))
            return Fail("MinArea must be a finite integer value.", out error);
        if (minArea < 0)
            return Fail("MinArea must be non-negative.", out error);
        if (!TryReadStrictIntParam(@operator, "MaxArea", DefaultMaxArea, out var maxArea))
            return Fail("MaxArea must be a finite integer value.", out error);
        if (maxArea < 0)
            return Fail("MaxArea must be non-negative.", out error);
        if (minArea > maxArea)
            return Fail("MaxArea must be greater than or equal to MinArea.", out error);
        if (!TryReadStrictStringParam(@operator, "SortBy", DefaultSortBy, out var rawSortBy) ||
            !TryParseSortBy(rawSortBy, out var sortBy, out var canonicalSortBy))
            return Fail("SortBy must be Area or Perimeter.", out error);

        parameters = new ContourMeasurementParameters(threshold, minArea, maxArea, sortBy, canonicalSortBy);
        error = string.Empty;
        return true;
    }

    public static bool TryParseSortBy(string? raw, out ContourMeasurementSortBy sortBy, out string canonical)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "area":
                    sortBy = ContourMeasurementSortBy.Area;
                    canonical = "Area";
                    return true;
                case "perimeter":
                    sortBy = ContourMeasurementSortBy.Perimeter;
                    canonical = "Perimeter";
                    return true;
            }
        }

        sortBy = default;
        canonical = string.Empty;
        return false;
    }

    public static bool TryResolveThresholdDomain(
        ContourPixelDepthKind depth, double byteThreshold, double observedMin, double observedMax,
        out ContourThresholdDomain domain, out string error)
    {
        domain = default;
        if (!double.IsFinite(byteThreshold) || byteThreshold is < 0.0 or > 255.0)
            return Fail("Threshold must be a finite number within [0, 255].", out error);
        if (!double.IsFinite(observedMin) || !double.IsFinite(observedMax))
            return Fail("IMAGE_NONFINITE_INPUT: Input image contains NaN or Infinity.", out error);
        if (observedMax < observedMin)
            return Fail("Observed maximum intensity cannot be less than observed minimum intensity.", out error);

        var ratio = byteThreshold / 255.0;
        switch (depth)
        {
            case ContourPixelDepthKind.UInt8:
                domain = new ContourThresholdDomain(0.0, 255.0, byteThreshold, 0.0);
                break;
            case ContourPixelDepthKind.UInt16:
                domain = new ContourThresholdDomain(0.0, ushort.MaxValue, ratio * ushort.MaxValue, 0.0);
                break;
            case ContourPixelDepthKind.Float32:
                if (observedMin >= 0.0 && observedMax <= 1.0)
                    domain = new ContourThresholdDomain(0.0, 1.0, (float)ratio, 0.0);
                else if (observedMin >= 0.0 && observedMax <= 255.0)
                    domain = new ContourThresholdDomain(0.0, 255.0, (float)byteThreshold, 0.0);
                else if (observedMax > observedMin)
                    domain = new ContourThresholdDomain(observedMin, observedMax, (float)(observedMin + (ratio * (observedMax - observedMin))), observedMin);
                else if (observedMax > 255.0)
                    domain = new ContourThresholdDomain(0.0, observedMax, (float)(ratio * observedMax), observedMax);
                else
                    domain = new ContourThresholdDomain(observedMin, observedMax, 0.0, observedMin);
                break;
            default:
                return Fail($"Unsupported pixel depth kind: {depth}.", out error);
        }

        error = string.Empty;
        return true;
    }

    public static bool TryThresholdBuffer(
        double[,] grayBuffer, ContourPixelDepthKind depth, double byteThreshold,
        out byte[,] binaryMask, out ContourThresholdDomain domain, out string error)
    {
        ArgumentNullException.ThrowIfNull(grayBuffer);
        binaryMask = new byte[0, 0];
        domain = default;

        int rows = grayBuffer.GetLength(0), cols = grayBuffer.GetLength(1);
        if (rows <= 0 || cols <= 0)
            return Fail("Input grayscale buffer cannot be empty.", out error);

        double minVal = double.PositiveInfinity, maxVal = double.NegativeInfinity;
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var v = grayBuffer[r, c];
                if (!double.IsFinite(v))
                    return Fail("IMAGE_NONFINITE_INPUT: Input grayscale buffer contains NaN or Infinity.", out error);
                if (v < minVal) minVal = v;
                if (v > maxVal) maxVal = v;
            }
        }

        if (!TryResolveThresholdDomain(depth, byteThreshold, minVal, maxVal, out domain, out error))
            return false;

        binaryMask = new byte[rows, cols];
        if (depth == ContourPixelDepthKind.Float32)
        {
            var tf = (float)domain.NativeThreshold;
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                    binaryMask[r, c] = (float)grayBuffer[r, c] > tf ? (byte)255 : (byte)0;
        }
        else
        {
            var t = domain.NativeThreshold;
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                    binaryMask[r, c] = grayBuffer[r, c] > t ? (byte)255 : (byte)0;
        }

        return true;
    }

    public static ContourRoiBounds ClampRoiToImage(
        int rectX, int rectY, int rectWidth, int rectHeight, int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || rectWidth <= 0 || rectHeight <= 0)
            return new ContourRoiBounds(0, 0, 0, 0);

        var x0 = Math.Clamp(rectX, 0, imageWidth);
        var y0 = Math.Clamp(rectY, 0, imageHeight);
        var x1 = (int)Math.Clamp((long)rectX + rectWidth, x0, imageWidth);
        var y1 = (int)Math.Clamp((long)rectY + rectHeight, y0, imageHeight);
        return new ContourRoiBounds(x0, y0, x1 - x0, y1 - y0);
    }

    public static (double SignedArea, double M00, double M10, double M01) ComputePolygonMoments(
        IReadOnlyList<ContourPoint2D>? contourPoints)
    {
        if (contourPoints is null || contourPoints.Count < 3)
            return (0.0, 0.0, 0.0, 0.0);

        double crossSum = 0.0, cxAccum = 0.0, cyAccum = 0.0;
        var count = contourPoints.Count;
        for (var i = 0; i < count; i++)
        {
            var cur = contourPoints[i];
            var nxt = contourPoints[(i + 1) % count];
            if (!double.IsFinite(cur.X) || !double.IsFinite(cur.Y) || !double.IsFinite(nxt.X) || !double.IsFinite(nxt.Y))
                return (0.0, 0.0, 0.0, 0.0);

            var cross = (cur.X * nxt.Y) - (nxt.X * cur.Y);
            crossSum += cross;
            cxAccum += (cur.X + nxt.X) * cross;
            cyAccum += (cur.Y + nxt.Y) * cross;
        }

        var signedArea = 0.5 * crossSum;
        var absArea = Math.Abs(signedArea);
        if (absArea <= WeightEpsilon)
            return (signedArea, 0.0, 0.0, 0.0);

        var sign = signedArea >= 0.0 ? 1.0 : -1.0;
        return (signedArea, absArea, sign * (cxAccum / 6.0), sign * (cyAccum / 6.0));
    }

    public static ContourPoint2D ResolveFallbackCentroid(
        double geomM00, double geomM10, double geomM01, IReadOnlyList<ContourPoint2D>? contourPoints, ContourRoiBounds roi)
    {
        double cx, cy;
        if (double.IsFinite(geomM00) && Math.Abs(geomM00) > WeightEpsilon && double.IsFinite(geomM10) && double.IsFinite(geomM01))
        {
            cx = geomM10 / geomM00;
            cy = geomM01 / geomM00;
        }
        else if (TryComputeVertexMean(contourPoints, out var meanX, out var meanY))
        {
            cx = meanX;
            cy = meanY;
        }
        else
        {
            cx = roi.X + (Math.Max(0, roi.Width - 1) * 0.5);
            cy = roi.Y + (Math.Max(0, roi.Height - 1) * 0.5);
        }

        return ClampCentroidToRoiEnvelope(cx, cy, roi);
    }

    public static bool TryComputeRobustRoiMetricsFrom2D(
        double[,] imageGray, byte[,] fullOrRoiMask, bool maskIsFullImage, ContourRoiBounds rawRoi,
        double backgroundBaseline, double domainSpan, double geometricArea, double perimeter,
        IReadOnlyList<ContourPoint2D>? contourPoints, int contourIndex,
        out ContourMeasurementItem item, out string error)
    {
        ArgumentNullException.ThrowIfNull(imageGray);
        ArgumentNullException.ThrowIfNull(fullOrRoiMask);
        item = default;

        int imgHeight = imageGray.GetLength(0), imgWidth = imageGray.GetLength(1);
        var roi = ClampRoiToImage(rawRoi.X, rawRoi.Y, rawRoi.Width, rawRoi.Height, imgWidth, imgHeight);
        if (roi.Width <= 0 || roi.Height <= 0)
            return Fail("Clamped ROI is empty.", out error);
        if (!maskIsFullImage && (fullOrRoiMask.GetLength(0) < roi.Height || fullOrRoiMask.GetLength(1) < roi.Width))
            return Fail("ROI mask dimensions are smaller than clamped ROI bounds.", out error);
        if (maskIsFullImage && (fullOrRoiMask.GetLength(0) < imgHeight || fullOrRoiMask.GetLength(1) < imgWidth))
            return Fail("Full-image mask dimensions do not match image dimensions.", out error);

        var pixelCount = roi.Width * roi.Height;
        var intensities = ArrayPool<double>.Shared.Rent(pixelCount);
        var mask = ArrayPool<byte>.Shared.Rent(pixelCount);
        try
        {
            var k = 0;
            for (var r = 0; r < roi.Height; r++)
            {
                int imgRow = roi.Y + r, maskRow = maskIsFullImage ? imgRow : r;
                for (var c = 0; c < roi.Width; c++)
                {
                    int imgCol = roi.X + c, maskCol = maskIsFullImage ? imgCol : c;
                    intensities[k] = imageGray[imgRow, imgCol];
                    mask[k] = fullOrRoiMask[maskRow, maskCol];
                    k++;
                }
            }

            var (_, m00, m10, m01) = ComputePolygonMoments(contourPoints);
            return TryComputeRobustRoiMetrics(
                intensities.AsSpan(0, pixelCount), mask.AsSpan(0, pixelCount), roi,
                backgroundBaseline, domainSpan, geometricArea, perimeter,
                contourPoints?.Count ?? 0, m00, m10, m01, contourPoints, contourIndex,
                out item, out error);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(intensities);
            ArrayPool<byte>.Shared.Return(mask);
        }
    }

    public static bool TryComputeRobustRoiMetrics(
        ReadOnlySpan<double> roiIntensities, ReadOnlySpan<byte> roiMask, ContourRoiBounds roi,
        double backgroundBaseline, double domainSpan, double geometricArea, double perimeter,
        int contourPointCount, double geomM00, double geomM10, double geomM01,
        IReadOnlyList<ContourPoint2D>? contourPoints, int contourIndex,
        out ContourMeasurementItem item, out string error)
    {
        item = default;
        if (roi.Width <= 0 || roi.Height <= 0)
            return Fail("ROI dimensions must be positive.", out error);

        var expectedLength = (long)roi.Width * roi.Height;
        if (expectedLength > int.MaxValue || roiIntensities.Length != (int)expectedLength || roiMask.Length != (int)expectedLength)
            return Fail("ROI buffer length does not match ROI dimensions.", out error);
        if (!double.IsFinite(backgroundBaseline) || !double.IsFinite(domainSpan))
            return Fail("Background baseline and domain span must be finite.", out error);

        int totalPixels = (int)expectedLength, maskedCount = 0;
        for (var i = 0; i < totalPixels; i++)
        {
            if (!double.IsFinite(roiIntensities[i]))
                return Fail("IMAGE_NONFINITE_INPUT: ROI contains NaN or Infinity pixel intensity.", out error);
            if (roiMask[i] != 0)
                maskedCount++;
        }

        var safeGeometricArea = double.IsFinite(geometricArea) && geometricArea > 0.0 ? geometricArea : 0.0;
        var safePerimeter = double.IsFinite(perimeter) && perimeter > 0.0 ? perimeter : 0.0;
        var rectArea = (double)roi.Width * roi.Height;
        double area, weightedArea, centerX, centerY;

        if (maskedCount == 0)
        {
            area = safeGeometricArea;
            weightedArea = 0.0;
            var fallback = ResolveFallbackCentroid(geomM00, geomM10, geomM01, contourPoints, roi);
            (centerX, centerY) = (fallback.X, fallback.Y);
        }
        else
        {
            var scratch = ArrayPool<double>.Shared.Rent(maskedCount);
            double p95;
            try
            {
                var writeIdx = 0;
                for (var i = 0; i < totalPixels; i++)
                    if (roiMask[i] != 0)
                        scratch[writeIdx++] = roiIntensities[i];

                var targetRank = Math.Clamp((int)Math.Ceiling(maskedCount * 0.95) - 1, 0, maskedCount - 1);
                p95 = SelectOrderStatisticInPlace(scratch.AsSpan(0, maskedCount), targetRank);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(scratch);
            }

            var contrast = p95 - backgroundBaseline;
            if (!double.IsFinite(contrast) || contrast <= ContrastEpsilon)
            {
                area = safeGeometricArea > 0.0 ? safeGeometricArea : maskedCount;
                if (domainSpan > ContrastEpsilon)
                {
                    double sumDomainW = 0.0;
                    for (var i = 0; i < totalPixels; i++)
                        if (roiMask[i] != 0)
                            sumDomainW += Math.Clamp((roiIntensities[i] - backgroundBaseline) / domainSpan, 0.0, 1.0);
                    weightedArea = sumDomainW > WeightEpsilon ? sumDomainW : area;
                }
                else
                {
                    weightedArea = area;
                }

                var fallback = ResolveFallbackCentroid(geomM00, geomM10, geomM01, contourPoints, roi);
                (centerX, centerY) = (fallback.X, fallback.Y);
            }
            else
            {
                double sumW = 0.0, sumWX = 0.0, sumWY = 0.0, sumDomainW = 0.0;
                var hasDomainSpan = domainSpan > ContrastEpsilon;
                var idx = 0;
                for (var r = 0; r < roi.Height; r++)
                {
                    for (var c = 0; c < roi.Width; c++)
                    {
                        if (roiMask[idx] != 0)
                        {
                            var delta = roiIntensities[idx] - backgroundBaseline;
                            var w = Math.Clamp(delta / contrast, 0.0, 1.0);
                            sumW += w;
                            sumWX += c * w;
                            sumWY += r * w;
                            sumDomainW += hasDomainSpan ? Math.Clamp(delta / domainSpan, 0.0, 1.0) : w;
                        }
                        idx++;
                    }
                }

                if (double.IsFinite(sumW) && sumW > WeightEpsilon && double.IsFinite(sumWX) && double.IsFinite(sumWY))
                {
                    area = sumW;
                    weightedArea = double.IsFinite(sumDomainW) ? sumDomainW : sumW;
                    var clamped = ClampCentroidToRoiEnvelope(roi.X + (sumWX / sumW), roi.Y + (sumWY / sumW), roi);
                    (centerX, centerY) = (clamped.X, clamped.Y);
                }
                else
                {
                    area = safeGeometricArea > 0.0 ? safeGeometricArea : maskedCount;
                    weightedArea = 0.0;
                    var fallback = ResolveFallbackCentroid(geomM00, geomM10, geomM01, contourPoints, roi);
                    (centerX, centerY) = (fallback.X, fallback.Y);
                }
            }
        }

        var extent = rectArea > 0.0 ? Math.Clamp(area / rectArea, 0.0, 1.0) : 0.0;
        var circularity = safePerimeter > WeightEpsilon ? Math.Max(0.0, (4.0 * Math.PI * area) / (safePerimeter * safePerimeter)) : 0.0;
        var equivalentDiameter = area > 0.0 ? Math.Sqrt((4.0 * area) / Math.PI) : 0.0;
        var uncertaintyPx = EstimateContourUncertaintyPx(contourPointCount, safePerimeter);

        item = new ContourMeasurementItem(
            contourIndex, area, safeGeometricArea, weightedArea, safePerimeter,
            centerX, centerY, roi, circularity, extent, Math.Max(0, contourPointCount),
            equivalentDiameter, uncertaintyPx);
        error = string.Empty;
        return true;
    }

    public static IReadOnlyList<ContourMeasurementItem> FilterAndSortContours(
        IEnumerable<ContourMeasurementItem> candidates, ContourMeasurementParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var filtered = candidates.Where(item =>
            double.IsFinite(item.Area) && item.Area >= parameters.MinArea && item.Area <= parameters.MaxArea);

        return parameters.SortBy == ContourMeasurementSortBy.Perimeter
            ? filtered.OrderByDescending(item => item.Perimeter).ThenBy(item => item.Index).ToList()
            : filtered.OrderByDescending(item => item.Area).ThenBy(item => item.Index).ToList();
    }

    public static Dictionary<string, object> BuildContourItemDictionary(ContourMeasurementItem item)
    {
        var rect = item.BoundingRect;
        return new Dictionary<string, object>
        {
            ["Index"] = item.Index,
            ["Area"] = item.Area,
            ["GeometricArea"] = item.GeometricArea,
            ["WeightedArea"] = item.WeightedArea,
            ["Perimeter"] = item.Perimeter,
            ["CenterX"] = item.CenterX,
            ["CenterY"] = item.CenterY,
            ["BoundingRect"] = $"{rect.X},{rect.Y},{rect.Width},{rect.Height}",
            ["Circularity"] = item.Circularity,
            ["Extent"] = item.Extent,
            ["ContourPointCount"] = item.ContourPointCount,
            ["EquivalentDiameter"] = item.EquivalentDiameter,
            ["UncertaintyPx"] = item.UncertaintyPx
        };
    }

    public static Dictionary<string, object> BuildOutputData(IReadOnlyList<ContourMeasurementItem> sortedContours)
    {
        ArgumentNullException.ThrowIfNull(sortedContours);
        var contourList = new List<Dictionary<string, object>>(sortedContours.Count);
        double totalArea = 0.0;
        for (var i = 0; i < sortedContours.Count; i++)
        {
            contourList.Add(BuildContourItemDictionary(sortedContours[i]));
            totalArea += sortedContours[i].Area;
        }

        var hasFeature = sortedContours.Count > 0;
        var primary = hasFeature
            ? sortedContours[0]
            : new ContourMeasurementItem(-1, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, new(0, 0, 0, 0), 0.0, 0.0, 0, 0.0, double.NaN);
        var reportedUncertainty = hasFeature ? primary.UncertaintyPx : double.NaN;
        var rect = primary.BoundingRect;

        return new Dictionary<string, object>
        {
            ["ContourCount"] = sortedContours.Count,
            ["Contours"] = contourList,
            ["TotalArea"] = totalArea,
            ["Index"] = primary.Index,
            ["Area"] = primary.Area,
            ["GeometricArea"] = primary.GeometricArea,
            ["WeightedArea"] = primary.WeightedArea,
            ["Perimeter"] = primary.Perimeter,
            ["CenterX"] = primary.CenterX,
            ["CenterY"] = primary.CenterY,
            ["BoundingRect"] = $"{rect.X},{rect.Y},{rect.Width},{rect.Height}",
            ["Circularity"] = primary.Circularity,
            ["Extent"] = primary.Extent,
            ["ContourPointCount"] = primary.ContourPointCount,
            ["EquivalentDiameter"] = primary.EquivalentDiameter,
            ["UncertaintyPx"] = reportedUncertainty,
            ["StatusCode"] = hasFeature ? "OK" : "NoFeature",
            ["StatusMessage"] = hasFeature ? "Success" : "No contour found",
            ["Confidence"] = hasFeature && double.IsFinite(reportedUncertainty) ? 1.0 / (1.0 + reportedUncertainty) : 0.0
        };
    }

    public static double EstimateContourUncertaintyPx(int contourPointCount, double perimeter)
    {
        var safePerimeter = double.IsFinite(perimeter) ? Math.Max(perimeter, 0.0) : 0.0;
        var perimeterSamples = safePerimeter >= int.MaxValue ? int.MaxValue : (int)Math.Ceiling(safePerimeter);
        var effectiveSamples = Math.Max(contourPointCount, perimeterSamples);
        return effectiveSamples <= 0 ? double.NaN : Math.Clamp(0.5 / Math.Sqrt(effectiveSamples), 0.01, 0.2);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        if (!TryFindRawParameter(@operator, paramName, out var raw) || raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string text: return TryParseFiniteInvariantDouble(text, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseFiniteInvariantDouble(je.GetString(), out value);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        if (!TryFindRawParameter(@operator, paramName, out var raw) || raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i: value = i; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when IsExactInt32Double(d): value = (int)d; return true;
            case float f when IsExactInt32Double(f): value = (int)f; return true;
            case decimal dec when dec == Math.Truncate(dec) && dec >= int.MinValue && dec <= int.MaxValue:
                value = (int)dec;
                return true;
            case string text:
                return TryParseStrictInt32String(text, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji)) { value = ji; return true; }
                if (je.TryGetDouble(out var jd) && IsExactInt32Double(jd)) { value = (int)jd; return true; }
                value = 0;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictInt32String(je.GetString(), out value);
            default:
                value = 0;
                return false;
        }
    }

    public static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        if (!TryFindRawParameter(@operator, paramName, out var raw) || raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string text) { value = text.Trim(); return value.Length > 0; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = (je.GetString() ?? string.Empty).Trim();
            return value.Length > 0;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryParseFiniteInvariantDouble(string? text, out double value)
    {
        value = double.NaN;
        return !string.IsNullOrWhiteSpace(text) &&
               double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private static bool TryParseStrictInt32String(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && IsExactInt32Double(d))
        {
            value = (int)d;
            return true;
        }
        return false;
    }

    private static bool IsExactInt32Double(double d) =>
        double.IsFinite(d) && d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue;

    private static bool TryFindRawParameter(Operator @operator, string name, out object? rawValue)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        rawValue = param?.Value;
        return param is not null;
    }

    private static bool TryComputeVertexMean(IReadOnlyList<ContourPoint2D>? contourPoints, out double meanX, out double meanY)
    {
        meanX = meanY = 0.0;
        if (contourPoints is null || contourPoints.Count == 0) return false;

        double sumX = 0.0, sumY = 0.0;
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

        if (validCount == 0) return false;
        meanX = sumX / validCount;
        meanY = sumY / validCount;
        return double.IsFinite(meanX) && double.IsFinite(meanY);
    }

    private static ContourPoint2D ClampCentroidToRoiEnvelope(double cx, double cy, ContourRoiBounds roi)
    {
        if (roi.Width <= 0 || roi.Height <= 0)
            return new ContourPoint2D(double.IsFinite(cx) ? cx : 0.0, double.IsFinite(cy) ? cy : 0.0);

        var safeX = double.IsFinite(cx) ? cx : roi.X + (Math.Max(0, roi.Width - 1) * 0.5);
        var safeY = double.IsFinite(cy) ? cy : roi.Y + (Math.Max(0, roi.Height - 1) * 0.5);
        return new ContourPoint2D(
            Math.Clamp(safeX, roi.X, roi.X + Math.Max(0.0, roi.Width)),
            Math.Clamp(safeY, roi.Y, roi.Y + Math.Max(0.0, roi.Height)));
    }

    private static double SelectOrderStatisticInPlace(Span<double> values, int k)
    {
        int left = 0, right = values.Length - 1;
        while (left < right)
        {
            var mid = left + ((right - left) >> 1);
            if (values[mid] < values[left]) (values[left], values[mid]) = (values[mid], values[left]);
            if (values[right] < values[left]) (values[left], values[right]) = (values[right], values[left]);
            if (values[right] < values[mid]) (values[mid], values[right]) = (values[right], values[mid]);
            var pivot = values[mid];

            int lt = left, i = left, gt = right;
            while (i <= gt)
            {
                var v = values[i];
                if (v < pivot) { (values[lt], values[i]) = (values[i], values[lt]); lt++; i++; }
                else if (v > pivot) { (values[i], values[gt]) = (values[gt], values[i]); gt--; }
                else { i++; }
            }

            if (k < lt) right = lt - 1;
            else if (k > gt) left = gt + 1;
            else return pivot;
        }

        return values[left];
    }

    private static bool Fail(string message, out string error) { error = message; return false; }
}

public sealed class ContourMeasurementImageContractProvider : IOperatorImageContractProvider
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
                    "Input converts to single-channel grayscale in native depth, thresholds via proportional domain mapping, and integrates P95-normalized subpixel weights.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && ch == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray preserving depth; Threshold maps proportionally to native domain; subpixel area normalizes by foreground P95 contrast.",
                    "Visualization Image output is always CV_8UC3; Area, Perimeter, and Centroid are pixel-domain measurements.",
                    "Depth-invariant px^2 subpixel coverage weights in [0, 1] with zero-contrast geometric fallback.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout; expected 1, 3, or 4 channels.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var ch in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, ch, "Unsupported bit depth for P95 gray-normalized contour measurement.", "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion (BGR/BGRA -> Gray) followed by native-domain thresholding and P95-normalized subpixel area/centroid integration.",
            "Visualization Image output is always CV_8UC3.",
            "0..255 threshold parameter mapped proportionally to native depth domain; subpixel weights clamped to [0, 1].",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before native execution.",
            "Not applicable.", ImageContractInputValuePolicy.Any, code, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
