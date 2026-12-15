using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.ImageProcessing;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct ColorRoi(int X, int Y, int Width, int Height);
internal readonly record struct LabStatistics(CieLab Mean, CieLab StdDev, int SampleCount);
internal readonly record struct DeltaEStatistics(int SampleCount, double Mean, double StdDev, double StdError);
internal readonly record struct HsvStatistics(
    bool HueValid,
    double HueMean,
    double HueCircularStdDeg,
    double HueStdErrorDeg,
    double SaturationMean,
    double ValueMean,
    int SampleCount);

public sealed class ColorMeasurementImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle) =>
        imageInputPorts.Select(port =>
        {
            var variants = new List<ImageContractVariant>();
            variants.AddRange(ImageContractVariantFactory.Allowed(
                "Default", AdmittedDepths, [1, 3, 4],
                "Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-measurement inputs.",
                (_, channels) => channels == 3 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                "C1 -> BGR and C4 -> BGR preserving source depth; physical sRGB scaling (/255 for 8U, /65535 for 16U, [0,1] for 32F).",
                "Passthrough shared view preserves source depth and channels; scalar color metrics are double precision.",
                "CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] sRGB domain.",
                "E2_NUMERICAL_ORACLE"));
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", AdmittedDepths, [2],
                "Two-channel images have no defined BGR/grayscale colorimetric interpretation.",
                "IMAGE_CHANNELS_UNSUPPORTED", "E2_NUMERICAL_ORACLE"));
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", RejectedDepths, [1, 2, 3, 4],
                "Signed integer and 64-bit float depths do not have a verified sRGB colorimetric input contract.",
                "IMAGE_DEPTH_UNSUPPORTED", "E2_NUMERICAL_ORACLE"));

            return new ImageInputContract(
                port, AdmittedDepths, [1, 3, 4], AdmittedDepths,
                "Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale/BGR/BGRA inputs.",
                "C1/C4 convert to 3-channel BGR preserving depth; fixed physical sRGB domain scaling without dynamic range stretching.",
                "Passthrough shared view preserves source depth and channels; color metrics are double precision.",
                "CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] physical sRGB domain.",
                variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
                OperatorImageContractResolver.ContractVersion);
        }).ToArray();
}

internal struct ColorLabStatsAccumulator
{
    private readonly CieLab _reference;
    private readonly bool _useCie76;
    private readonly int _stride;
    private int _count, _ordinal, _nextSampleOrdinal, _sampleCount;
    private double _sumL, _sumA, _sumB, _sumL2, _sumA2, _sumB2, _deltaMean, _deltaM2;

    public ColorLabStatsAccumulator(int totalPixels, CieLab reference, bool useCie76, int maxSamples = ColorMeasurementCore.MaxDeltaEStatisticsSamples)
    {
        _reference = reference;
        _useCie76 = useCie76;
        _stride = Math.Max(1, totalPixels / Math.Max(1, maxSamples));
    }

    public void AddLab(CieLab lab)
    {
        _count++;
        _sumL += lab.L;
        _sumA += lab.A;
        _sumB += lab.B;
        _sumL2 += lab.L * lab.L;
        _sumA2 += lab.A * lab.A;
        _sumB2 += lab.B * lab.B;

        if (_ordinal++ != _nextSampleOrdinal) return;

        _nextSampleOrdinal += _stride;
        var deltaE = _useCie76 ? ColorMeasurementCore.DeltaE76(lab, _reference) : ColorMeasurementCore.DeltaE00(lab, _reference);
        _sampleCount++;
        var delta = deltaE - _deltaMean;
        _deltaMean += delta / _sampleCount;
        _deltaM2 += delta * (deltaE - _deltaMean);
    }

    public readonly (LabStatistics Lab, DeltaEStatistics DeltaE) BuildResult()
    {
        if (_count == 0) return (new LabStatistics(default, default, 0), new DeltaEStatistics(0, 0.0, 0.0, 0.0));

        var mean = new CieLab(_sumL / _count, _sumA / _count, _sumB / _count);
        var stdDev = new CieLab(
            Math.Sqrt(Math.Max(0.0, (_sumL2 / _count) - (mean.L * mean.L))),
            Math.Sqrt(Math.Max(0.0, (_sumA2 / _count) - (mean.A * mean.A))),
            Math.Sqrt(Math.Max(0.0, (_sumB2 / _count) - (mean.B * mean.B))));
        if (_sampleCount == 0) return (new LabStatistics(mean, stdDev, _count), new DeltaEStatistics(0, 0.0, 0.0, 0.0));

        var deltaStdDev = Math.Sqrt(Math.Max(0.0, _deltaM2 / _sampleCount));
        return (
            new LabStatistics(mean, stdDev, _count),
            new DeltaEStatistics(_sampleCount, _deltaMean, deltaStdDev, MeasurementStatisticsHelper.ComputeStandardError(deltaStdDev, _sampleCount)));
    }
}

internal struct ColorHsvStatsAccumulator
{
    private int _totalPixels, _validHueCount;
    private double _saturationSum, _valueSum, _saturationPercentScale, _sinSum, _cosSum;

    public static ColorHsvStatsAccumulator CreateForByteDomain() => new() { _saturationPercentScale = 100.0 / 255.0 };
    public static ColorHsvStatsAccumulator CreateForNormalizedDomain() => new() { _saturationPercentScale = 100.0 };

    public void AddOpenCvByteHsv(byte hueHalfDeg, byte saturationByte, byte valueByte)
    {
        _totalPixels++;
        _saturationSum += saturationByte;
        _valueSum += valueByte;
        if (saturationByte < ColorMeasurementCore.MinHueByteThreshold || valueByte < ColorMeasurementCore.MinHueByteThreshold || hueHalfDeg >= 180)
            return;

        _sinSum += ColorMeasurementCore.HueSinLookup[hueHalfDeg];
        _cosSum += ColorMeasurementCore.HueCosLookup[hueHalfDeg];
        _validHueCount++;
    }

    public void AddNormalizedBgr(double bNorm, double gNorm, double rNorm)
    {
        var (hueDeg, saturation, value) = ColorMeasurementCore.NormalizedBgrToHsv(bNorm, gNorm, rNorm);
        _totalPixels++;
        _saturationSum += saturation;
        _valueSum += value;
        if (saturation < ColorMeasurementCore.MinHueNormalizedThreshold || value < ColorMeasurementCore.MinHueNormalizedThreshold)
            return;

        var radians = hueDeg * (Math.PI / 180.0);
        _sinSum += Math.Sin(radians);
        _cosSum += Math.Cos(radians);
        _validHueCount++;
    }

    public readonly HsvStatistics BuildResult()
    {
        var saturationMean = _totalPixels > 0 ? (_saturationSum / _totalPixels) * _saturationPercentScale : 0.0;
        var valueMean = _totalPixels > 0 ? (_valueSum / _totalPixels) * _saturationPercentScale : 0.0;
        if (_validHueCount == 0)
        {
            return new HsvStatistics(false, double.NaN, double.NaN, double.NaN, saturationMean, valueMean, 0);
        }

        var sinMean = _sinSum / _validHueCount;
        var cosMean = _cosSum / _validHueCount;
        var meanAngle = Math.Atan2(sinMean, cosMean);
        if (meanAngle < 0.0) meanAngle += 2.0 * Math.PI;

        var hueMean = meanAngle * (180.0 / Math.PI);
        if (hueMean is >= 360.0 or < 0.0) hueMean = 0.0;

        var meanResultantLength = Math.Clamp(Math.Sqrt((sinMean * sinMean) + (cosMean * cosMean)), 1e-12, 1.0);
        var hueStdDev = Math.Sqrt(Math.Max(0.0, -2.0 * Math.Log(meanResultantLength))) * (180.0 / Math.PI);
        var hueStdError = MeasurementStatisticsHelper.ComputeStandardError(hueStdDev, _validHueCount);
        return new HsvStatistics(true, hueMean, hueStdDev, hueStdError, saturationMean, valueMean, _validHueCount);
    }
}

internal static class ColorMeasurementCore
{
    internal const double MinHueByteThreshold = 12.0;
    internal const double MinHueNormalizedThreshold = MinHueByteThreshold / 255.0;
    internal const int MaxDeltaEStatisticsSamples = 4096;
    private const double AchromaticChromaEpsilon = 1e-15;
    private const double TwentyFivePow7 = 6103515625.0;

    internal static readonly double[] HueSinLookup = CreateHueLookup(Math.Sin);
    internal static readonly double[] HueCosLookup = CreateHueLookup(Math.Cos);

    public static string? ResolveMeasurementMode(Operator @operator)
    {
        if (HasExplicitParameterValue(@operator, "MeasurementMode", out var rawMode))
        {
            var text = Convert.ToString(rawMode, CultureInfo.InvariantCulture)?.Trim();
            if (string.Equals(text, "LabDeltaE", StringComparison.OrdinalIgnoreCase)) return "LabDeltaE";
            return string.Equals(text, "HsvStats", StringComparison.OrdinalIgnoreCase) ? "HsvStats" : null;
        }

        // Read-only migration path for historical flows storing ColorSpace.
        if (HasExplicitParameterValue(@operator, "ColorSpace", out var rawLegacy))
        {
            var legacy = Convert.ToString(rawLegacy, CultureInfo.InvariantCulture)?.Trim();
            if (string.Equals(legacy, "Lab", StringComparison.OrdinalIgnoreCase)) return "LabDeltaE";
            return string.Equals(legacy, "HSV", StringComparison.OrdinalIgnoreCase) ? "HsvStats" : null;
        }

        return "LabDeltaE";
    }

    public static string? ResolveDeltaEMethod(Operator @operator)
    {
        if (!HasExplicitParameterValue(@operator, "DeltaEMethod", out var rawMethod)) return "CIEDE2000";
        var text = Convert.ToString(rawMethod, CultureInfo.InvariantCulture)?.Trim();
        if (string.Equals(text, "CIE76", StringComparison.OrdinalIgnoreCase)) return "CIE76";
        return string.Equals(text, "CIEDE2000", StringComparison.OrdinalIgnoreCase) ? "CIEDE2000" : null;
    }

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = ResolveMeasurementMode(@operator);
        if (mode == null) return ValidationResult.Invalid("MeasurementMode must be LabDeltaE or HsvStats");
        if (!TryReadRoiParameters(@operator, out _, out _, out _, out _, out var roiError)) return ValidationResult.Invalid(roiError);

        // HsvStats ignores Lab-only parameters (DeltaEMethod, RefL, RefA, RefB).
        if (!string.Equals(mode, "LabDeltaE", StringComparison.Ordinal)) return ValidationResult.Valid();
        if (ResolveDeltaEMethod(@operator) == null) return ValidationResult.Invalid("DeltaEMethod must be CIE76 or CIEDE2000");
        if (!TryReadStrictDoubleParam(@operator, "RefL", 0.0, out var refL) || refL < 0.0 || refL > 100.0)
        {
            return ValidationResult.Invalid("RefL must be a finite number within [0, 100]");
        }

        if (!TryReadStrictDoubleParam(@operator, "RefA", 0.0, out _)) return ValidationResult.Invalid("RefA must be a finite number");
        if (!TryReadStrictDoubleParam(@operator, "RefB", 0.0, out _)) return ValidationResult.Invalid("RefB must be a finite number");
        return ValidationResult.Valid();
    }

    public static bool TryReadRoiParameters(Operator @operator, out int roiX, out int roiY, out int roiW, out int roiH, out string error)
    {
        roiX = roiY = roiW = roiH = 0;
        error = string.Empty;
        if (!TryReadStrictIntParam(@operator, "RoiX", 0, out roiX) ||
            !TryReadStrictIntParam(@operator, "RoiY", 0, out roiY) ||
            !TryReadStrictIntParam(@operator, "RoiW", 0, out roiW) ||
            !TryReadStrictIntParam(@operator, "RoiH", 0, out roiH))
        {
            error = "RoiX/RoiY/RoiW/RoiH must be valid integers";
            return false;
        }

        if (roiW < 0 || roiH < 0)
        {
            error = "RoiW/RoiH must be >= 0";
            return false;
        }

        return true;
    }

    public static bool TryResolveRoi(Operator @operator, int imageWidth, int imageHeight, out ColorRoi roi, out string error)
    {
        roi = default;
        return TryReadRoiParameters(@operator, out var x, out var y, out var w, out var h, out error) &&
               TryClipRoi(x, y, w, h, imageWidth, imageHeight, out roi, out error);
    }

    public static bool TryClipRoi(int x, int y, int w, int h, int imageWidth, int imageHeight, out ColorRoi roi, out string error)
    {
        roi = default;
        if (w < 0 || h < 0) { error = "RoiW/RoiH must be >= 0"; return false; }
        if (imageWidth <= 0 || imageHeight <= 0) { error = "Image dimensions are invalid"; return false; }

        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        var right = w == 0 ? imageWidth : Math.Min(imageWidth, (long)x + w);
        var bottom = h == 0 ? imageHeight : Math.Min(imageHeight, (long)y + h);
        if (right <= left || bottom <= top)
        {
            error = "ROI is invalid";
            return false;
        }

        roi = new ColorRoi(left, top, (int)(right - left), (int)(bottom - top));
        error = string.Empty;
        return true;
    }

    public static bool TryResolveReferenceLab(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out CieLab reference,
        out string error)
    {
        reference = default;
        error = string.Empty;
        object? referenceObj = null;
        var hasReferenceInput = inputs != null && inputs.TryGetValue("ReferenceColor", out referenceObj) && referenceObj != null;

        if (hasReferenceInput)
        {
            if (referenceObj is CieLab cieLab)
            {
                reference = cieLab;
                return ValidateReferenceLabRange(reference, "ReferenceColor", out error);
            }

            if (referenceObj is double[] doubles)
            {
                if (doubles.Length < 3) { error = "ReferenceColor double[] must have at least 3 elements"; return false; }
                reference = new CieLab(doubles[0], doubles[1], doubles[2]);
                return ValidateReferenceLabRange(reference, "ReferenceColor", out error);
            }

            if (referenceObj is float[] floats)
            {
                if (floats.Length < 3) { error = "ReferenceColor float[] must have at least 3 elements"; return false; }
                reference = new CieLab(floats[0], floats[1], floats[2]);
                return ValidateReferenceLabRange(reference, "ReferenceColor", out error);
            }
        }

        double refL = 0.0, refA = 0.0, refB = 0.0;
        bool hasDictL = false, hasDictA = false, hasDictB = false;
        if (hasReferenceInput &&
            !TryReadDictionaryReferenceOverrides(referenceObj!, ref refL, ref refA, ref refB, out hasDictL, out hasDictA, out hasDictB, out error))
        {
            return false;
        }

        if (!hasDictL && !TryReadStrictDoubleParam(@operator, "RefL", 0.0, out refL)) { error = "RefL must be a finite number within [0, 100]"; return false; }
        if (!hasDictA && !TryReadStrictDoubleParam(@operator, "RefA", 0.0, out refA)) { error = "RefA must be a finite number"; return false; }
        if (!hasDictB && !TryReadStrictDoubleParam(@operator, "RefB", 0.0, out refB)) { error = "RefB must be a finite number"; return false; }

        reference = new CieLab(refL, refA, refB);
        return ValidateReferenceLabRange(reference, hasReferenceInput ? "ReferenceColor" : "RefL", out error);
    }

    public static CieLab Bgr8ToLab(byte b, byte g, byte r) => CieLabConverter.BgrToLab(b, g, r);

    public static CieLab Bgr16ToLab(ushort b, ushort g, ushort r)
    {
        const double invMax = 1.0 / ushort.MaxValue;
        return NormalizedBgrToLab(b * invMax, g * invMax, r * invMax);
    }

    public static CieLab NormalizedBgrToLab(double bNorm, double gNorm, double rNorm)
    {
        var rl = SrgbToLinear(Math.Clamp(rNorm, 0.0, 1.0));
        var gl = SrgbToLinear(Math.Clamp(gNorm, 0.0, 1.0));
        var bl = SrgbToLinear(Math.Clamp(bNorm, 0.0, 1.0));
        return CieLabConverter.XyzToLab(
            (0.4124564 * rl) + (0.3575761 * gl) + (0.1804375 * bl),
            (0.2126729 * rl) + (0.7151522 * gl) + (0.0721750 * bl),
            (0.0193339 * rl) + (0.1191920 * gl) + (0.9503041 * bl));
    }

    public static (double HueDeg, double Saturation, double Value) NormalizedBgrToHsv(double bNorm, double gNorm, double rNorm)
    {
        var b = Math.Clamp(bNorm, 0.0, 1.0);
        var g = Math.Clamp(gNorm, 0.0, 1.0);
        var r = Math.Clamp(rNorm, 0.0, 1.0);

        var max = Math.Max(r, Math.Max(g, b));
        var delta = max - Math.Min(r, Math.Min(g, b));
        if (delta <= 0.0) return (0.0, 0.0, max);

        var saturation = max > 0.0 ? delta / max : 0.0;
        var hue = max == r
            ? 60.0 * ((g - b) / delta)
            : (max == g ? 120.0 + (60.0 * ((b - r) / delta)) : 240.0 + (60.0 * ((r - g) / delta)));
        if (hue < 0.0) hue += 360.0;
        return (hue is >= 360.0 or < 0.0 ? 0.0 : hue, saturation, max);
    }

    public static double DeltaE76(CieLab c1, CieLab c2)
    {
        var dl = c2.L - c1.L;
        var da = c2.A - c1.A;
        var db = c2.B - c1.B;
        return Math.Sqrt((dl * dl) + (da * da) + (db * db));
    }

    public static double DeltaE00(CieLab c1, CieLab c2, double kL = 1.0, double kC = 1.0, double kH = 1.0)
    {
        var c1ab = Math.Sqrt((c1.A * c1.A) + (c1.B * c1.B));
        var c2ab = Math.Sqrt((c2.A * c2.A) + (c2.B * c2.B));
        var cBar7 = Math.Pow((c1ab + c2ab) * 0.5, 7.0);
        var g = 0.5 * (1.0 - Math.Sqrt(cBar7 / (cBar7 + TwentyFivePow7)));

        var a1p = (1.0 + g) * c1.A;
        var a2p = (1.0 + g) * c2.A;
        var c1p = Math.Sqrt((a1p * a1p) + (c1.B * c1.B));
        var c2p = Math.Sqrt((a2p * a2p) + (c2.B * c2.B));

        double h1p = 0.0, h2p = 0.0;
        if (c1p <= AchromaticChromaEpsilon) c1p = 0.0; else h1p = ComputeHuePrimeDegrees(c1.B, a1p);
        if (c2p <= AchromaticChromaEpsilon) c2p = 0.0; else h2p = ComputeHuePrimeDegrees(c2.B, a2p);

        double dhp, hpBar;
        if (c1p == 0.0 || c2p == 0.0)
        {
            dhp = 0.0;
            hpBar = h1p + h2p;
        }
        else
        {
            var rawDiff = h2p - h1p;
            dhp = Math.Abs(rawDiff) <= 180.0 ? rawDiff : (rawDiff > 180.0 ? rawDiff - 360.0 : rawDiff + 360.0);
            var hueSum = h1p + h2p;
            hpBar = Math.Abs(h1p - h2p) <= 180.0
                ? hueSum * 0.5
                : (hueSum < 360.0 ? (hueSum + 360.0) * 0.5 : (hueSum - 360.0) * 0.5);
        }

        var dLp = c2.L - c1.L;
        var dCp = c2p - c1p;
        var dHp = 2.0 * Math.Sqrt(c1p * c2p) * Math.Sin(DegToRad(dhp * 0.5));
        var lpBar = (c1.L + c2.L) * 0.5;
        var cpBar = (c1p + c2p) * 0.5;

        var t = 1.0
                - (0.17 * Math.Cos(DegToRad(hpBar - 30.0)))
                + (0.24 * Math.Cos(DegToRad(2.0 * hpBar)))
                + (0.32 * Math.Cos(DegToRad((3.0 * hpBar) + 6.0)))
                - (0.20 * Math.Cos(DegToRad((4.0 * hpBar) - 63.0)));
        var dTheta = 30.0 * Math.Exp(-Math.Pow((hpBar - 275.0) / 25.0, 2.0));
        var cpBar7 = Math.Pow(cpBar, 7.0);
        var rC = 2.0 * Math.Sqrt(cpBar7 / (cpBar7 + TwentyFivePow7));
        var lpOffsetSq = (lpBar - 50.0) * (lpBar - 50.0);
        var sL = 1.0 + ((0.015 * lpOffsetSq) / Math.Sqrt(20.0 + lpOffsetSq));
        var sC = 1.0 + (0.045 * cpBar);
        var sH = 1.0 + (0.015 * cpBar * t);
        var rT = -Math.Sin(DegToRad(2.0 * dTheta)) * rC;

        var dL = dLp / (kL * sL);
        var dC = dCp / (kC * sC);
        var dH = dHp / (kH * sH);
        return Math.Sqrt((dL * dL) + (dC * dC) + (dH * dH) + (rT * dC * dH));
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw)) { value = defaultValue; return true; }
        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw)) { value = defaultValue; return true; }
        return TryParseStrictDouble(raw, out value);
    }

    private static bool ValidateReferenceLabRange(CieLab lab, string sourceName, out string error)
    {
        if (!double.IsFinite(lab.L) || !double.IsFinite(lab.A) || !double.IsFinite(lab.B))
        {
            error = $"{sourceName} contains non-finite Lab values";
            return false;
        }

        if (lab.L is < 0.0 or > 100.0)
        {
            error = $"{sourceName} L* must be within [0, 100]";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadDictionaryReferenceOverrides(
        object referenceObj,
        ref double refL,
        ref double refA,
        ref double refB,
        out bool hasL,
        out bool hasA,
        out bool hasB,
        out string error)
    {
        hasL = hasA = hasB = false;
        error = string.Empty;
        var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        if (referenceObj is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs) normalized[kvp.Key] = kvp.Value;
        }
        else if (referenceObj is IDictionary legacy)
        {
            foreach (DictionaryEntry entry in legacy)
            {
                if (entry.Key != null) normalized[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = entry.Value;
            }
        }
        else
        {
            error = "ReferenceColor must be a Lab dictionary or 3-element array";
            return false;
        }

        if (!TryReadDictComponent(normalized, "L", ref refL, out hasL, out error) ||
            !TryReadDictComponent(normalized, "A", ref refA, out hasA, out error) ||
            !TryReadDictComponent(normalized, "B", ref refB, out hasB, out error))
        {
            return false;
        }

        if (!hasL && !hasA && !hasB)
        {
            error = "ReferenceColor dictionary does not contain L, A, or B keys";
            return false;
        }

        return true;
    }

    private static bool TryReadDictComponent(IReadOnlyDictionary<string, object?> dict, string key, ref double target, out bool present, out string error)
    {
        present = false;
        error = string.Empty;
        if (!dict.TryGetValue(key, out var raw)) return true;
        if (raw == null || !TryParseStrictDouble(raw, out target))
        {
            error = $"ReferenceColor.{key} must be a finite number";
            return false;
        }

        present = true;
        return true;
    }

    private static double SrgbToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double[] CreateHueLookup(Func<double, double> projection)
    {
        var values = new double[180];
        for (var hue = 0; hue < values.Length; hue++) values[hue] = projection(hue * (Math.PI / 90.0));
        return values;
    }

    private static double ComputeHuePrimeDegrees(double b, double ap)
    {
        var hue = Math.Atan2(b, ap) * (180.0 / Math.PI);
        if (hue < 0.0) hue += 360.0;
        return hue >= 360.0 ? 0.0 : hue;
    }

    private static double DegToRad(double deg) => deg * (Math.PI / 180.0);

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null || (parameter.Value is JsonElement je && je.ValueKind == JsonValueKind.Null))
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
            case int i: value = i; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue: value = (int)Math.Round(d); return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue: value = (int)Math.Round(f); return true;
            case string s: return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var jsonInt): value = jsonInt; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je: return int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default: return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }

    private static bool TryParseStrictDouble(object raw, out double value)
    {
        value = double.NaN;
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s: return double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd): value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je: return double.TryParse(je.GetString()?.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            default: return double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }
    }
}
