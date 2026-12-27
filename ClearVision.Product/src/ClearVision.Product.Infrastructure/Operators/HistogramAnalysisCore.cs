// HistogramAnalysisCore.cs
// 直方图分析算子纯托管参数校验、ROI 裁剪、全位深（8U/16U/32F × C1/C3/C4）统计分箱、信息熵/分位数/双峰谷底与画布安全坐标规划内核（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum HistogramAnalysisChannel { Gray = 0, B = 1, G = 2, R = 3 }

internal enum HistogramAnalysisDepth { Cv8U = 0, Cv16U = 1, Cv32F = 2 }

internal readonly record struct HistogramAnalysisParameters(
    HistogramAnalysisChannel Channel, string CanonicalChannelName, int BinCount, int RoiX, int RoiY, int RoiW, int RoiH);

internal readonly record struct HistogramAnalysisRoi(int X, int Y, int Width, int Height);

internal readonly record struct HistogramAnalysisChartSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct HistogramAnalysisStatistics(
    HistogramAnalysisDepth Depth,
    HistogramAnalysisChannel Channel,
    int SampleCount,
    int BinCount,
    long[] BinCounts,
    double HistogramRangeMin,
    double HistogramRangeMax,
    double BinWidth,
    double HistogramMass,
    double Mean,
    double StdDev,
    double Min,
    double Max,
    double Entropy,
    double Mode,
    double Median,
    double Peak,
    double Valley,
    double P10,
    double P25,
    double P75,
    double P90,
    int ModeBinIndex,
    int MedianBinIndex,
    int PeakBinIndex,
    int ValleyBinIndex,
    long ModeCount,
    double UncertaintyPx,
    string RangePolicy,
    string ValueUnit);

internal static class HistogramAnalysisCore
{
    public const string DefaultChannelName = "Gray";
    public const int DefaultBinCount = 256;
    public const int MinBinCount = 2;
    public const int MaxOperatorBinCount = 256;
    public const int MaxCoreBinCount = 65536;

    public const int DefaultChartWidth = 512;
    public const int DefaultChartHeight = 220;
    public const int ChartTopMarginPx = 10;
    public const int OpenCvFixedPointSafeCoordLimit = 16_384;

    public const double Fixed8UDomainMin = 0.0;
    public const double Fixed8UDomainMax = 256.0;
    public const double Fixed16UDomainMin = 0.0;
    public const double Fixed16UDomainMax = 65536.0;

    // ITU-R BT.601 luma weights: Y = 0.114*B + 0.587*G + 0.299*R (114 + 587 + 299 = 1000)
    public const double Bt601BlueWeight = 0.114;
    public const double Bt601GreenWeight = 0.587;
    public const double Bt601RedWeight = 0.299;

    private static readonly double Sqrt12 = Math.Sqrt(12.0);

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(Operator @operator, out HistogramAnalysisParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        var rawChannel = FindRawParameterValue(@operator, "Channel", out var hasChannel);
        HistogramAnalysisChannel channel;
        string canonicalChannel;
        if (!hasChannel || rawChannel is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            channel = HistogramAnalysisChannel.Gray;
            canonicalChannel = DefaultChannelName;
        }
        else if (!TryParseChannel(rawChannel, out channel, out canonicalChannel, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "BinCount", DefaultBinCount, out var binCount) ||
            binCount is < MinBinCount or > MaxOperatorBinCount)
        {
            error = $"IMAGE_DYNAMIC_RANGE_UNDEFINED: OperatorType=HistogramAnalysis; Mode=Fixed8BitDomain; Supported=BinCount[{MinBinCount},{MaxOperatorBinCount}].";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "RoiX", 0, out var roiX) || roiX < 0)
        {
            error = "RoiX must be a finite integer >= 0.";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "RoiY", 0, out var roiY) || roiY < 0)
        {
            error = "RoiY must be a finite integer >= 0.";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "RoiW", 0, out var roiW) || roiW < 0)
        {
            error = "RoiW must be a finite integer >= 0.";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "RoiH", 0, out var roiH) || roiH < 0)
        {
            error = "RoiH must be a finite integer >= 0.";
            return false;
        }

        parameters = new HistogramAnalysisParameters(channel, canonicalChannel, binCount, roiX, roiY, roiW, roiH);
        error = string.Empty;
        return true;
    }

    public static bool TryParseChannel(object? raw, out HistogramAnalysisChannel channel, out string canonicalName, out string error)
    {
        channel = HistogramAnalysisChannel.Gray;
        canonicalName = DefaultChannelName;

        if (raw is HistogramAnalysisChannel enumValue && Enum.IsDefined(enumValue))
        {
            channel = enumValue;
            canonicalName = enumValue.ToString();
            error = string.Empty;
            return true;
        }

        var text = raw switch
        {
            string str => str,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

        if (!string.IsNullOrEmpty(text))
        {
            if (text.Equals("Gray", StringComparison.OrdinalIgnoreCase))
            {
                (channel, canonicalName, error) = (HistogramAnalysisChannel.Gray, "Gray", string.Empty);
                return true;
            }
            if (text.Equals("B", StringComparison.OrdinalIgnoreCase))
            {
                (channel, canonicalName, error) = (HistogramAnalysisChannel.B, "B", string.Empty);
                return true;
            }
            if (text.Equals("G", StringComparison.OrdinalIgnoreCase))
            {
                (channel, canonicalName, error) = (HistogramAnalysisChannel.G, "G", string.Empty);
                return true;
            }
            if (text.Equals("R", StringComparison.OrdinalIgnoreCase))
            {
                (channel, canonicalName, error) = (HistogramAnalysisChannel.R, "R", string.Empty);
                return true;
            }
        }

        canonicalName = string.Empty;
        error = "Channel must be Gray, R, G or B.";
        return false;
    }

    public static bool TryClipRoi(
        int imageWidth, int imageHeight, int roiX, int roiY, int roiW, int roiH,
        out HistogramAnalysisRoi roi, out string error)
    {
        roi = default;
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

        roi = new HistogramAnalysisRoi(roiX, roiY, (int)(right - roiX), (int)(bottom - roiY));
        error = string.Empty;
        return true;
    }

    public static bool TryValidateChannelLayout(int imageChannels, HistogramAnalysisChannel targetChannel, out string error)
    {
        if (imageChannels is not (1 or 3 or 4))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: HistogramAnalysis supports only 1, 3, or 4 channels (received {imageChannels}).";
            return false;
        }

        if (imageChannels == 1 && targetChannel != HistogramAnalysisChannel.Gray)
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: Single-channel input supports Channel=Gray only; {targetChannel} requires C3 or C4 input.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryAnalyzeImage8U(
        ReadOnlySpan<byte> imageBuffer, int imageWidth, int imageHeight, int channels,
        HistogramAnalysisParameters p, out HistogramAnalysisStatistics statistics, out string error)
    {
        statistics = default;
        if (!TryValidate2DBufferAndClipRoi(imageBuffer.Length, imageWidth, imageHeight, channels, p, out var roi, out error))
            return false;

        return IsFullImageRoi(roi, imageWidth, imageHeight)
            ? TryAnalyze8U(imageBuffer, channels, p.Channel, p.BinCount, out statistics, out error)
            : TryAnalyze8U(ExtractRoiBuffer(imageBuffer, imageWidth, channels, roi), channels, p.Channel, p.BinCount, out statistics, out error);
    }

    public static bool TryAnalyzeImage16U(
        ReadOnlySpan<ushort> imageBuffer, int imageWidth, int imageHeight, int channels,
        HistogramAnalysisParameters p, out HistogramAnalysisStatistics statistics, out string error)
    {
        statistics = default;
        if (!TryValidate2DBufferAndClipRoi(imageBuffer.Length, imageWidth, imageHeight, channels, p, out var roi, out error))
            return false;

        return IsFullImageRoi(roi, imageWidth, imageHeight)
            ? TryAnalyze16U(imageBuffer, channels, p.Channel, p.BinCount, out statistics, out error)
            : TryAnalyze16U(ExtractRoiBuffer(imageBuffer, imageWidth, channels, roi), channels, p.Channel, p.BinCount, out statistics, out error);
    }

    public static bool TryAnalyzeImage32F(
        ReadOnlySpan<float> imageBuffer, int imageWidth, int imageHeight, int channels,
        HistogramAnalysisParameters p, out HistogramAnalysisStatistics statistics, out string error,
        double? explicitRangeMin = null, double? explicitRangeMax = null)
    {
        statistics = default;
        if (!TryValidate2DBufferAndClipRoi(imageBuffer.Length, imageWidth, imageHeight, channels, p, out var roi, out error))
            return false;

        if (!ValidateAllFinite(imageBuffer, out error))
            return false;

        return IsFullImageRoi(roi, imageWidth, imageHeight)
            ? TryAnalyze32F(imageBuffer, channels, p.Channel, p.BinCount, out statistics, out error, explicitRangeMin, explicitRangeMax)
            : TryAnalyze32F(ExtractRoiBuffer(imageBuffer, imageWidth, channels, roi), channels, p.Channel, p.BinCount, out statistics, out error, explicitRangeMin, explicitRangeMax);
    }

    public static bool TryAnalyze8U(
        ReadOnlySpan<byte> pixels, int channels, HistogramAnalysisChannel targetChannel, int binCount,
        out HistogramAnalysisStatistics statistics, out string error)
    {
        statistics = default;
        if (!TryValidate1DBuffer(pixels.Length, channels, targetChannel, binCount, MaxCoreBinCount, out var sampleCount, out error))
            return false;

        var binCounts = new long[binCount];
        double mean, stdDev, minVal, maxVal;

        // 单分量直通快径（C1 Gray 或 C3/C4 的 B/G/R）：256 桶精确频数表 O(N) 零浮点单遍统计
        if (channels == 1 || targetChannel != HistogramAnalysisChannel.Gray)
        {
            Span<long> rawCounts = stackalloc long[256];
            rawCounts.Clear();

            if (channels == 1)
            {
                for (var i = 0; i < pixels.Length; i++)
                    rawCounts[pixels[i]]++;
            }
            else
            {
                var offset = GetChannelComponentOffset(targetChannel);
                for (var idx = offset; idx < pixels.Length; idx += channels)
                    rawCounts[pixels[idx]]++;
            }

            int minByte = 255, maxByte = 0;
            double sum = 0.0, cSum = 0.0;
            for (var v = 0; v < 256; v++)
            {
                var count = rawCounts[v];
                if (count <= 0) continue;
                if (v < minByte) minByte = v;
                if (v > maxByte) maxByte = v;
                NeumaierAdd(ref sum, ref cSum, count * (double)v);
                binCounts[Math.Clamp((int)(((long)v * binCount) / 256L), 0, binCount - 1)] += count;
            }

            minVal = minByte;
            maxVal = maxByte;
            if (minByte == maxByte)
            {
                mean = minVal;
                stdDev = 0.0;
            }
            else
            {
                mean = (sum + cSum) / sampleCount;
                double sumSq = 0.0, cSq = 0.0, sumDiff = 0.0, cDiff = 0.0;
                for (var v = minByte; v <= maxByte; v++)
                {
                    var count = rawCounts[v];
                    if (count <= 0) continue;
                    var d = v - mean;
                    NeumaierAdd(ref sumDiff, ref cDiff, count * d);
                    NeumaierAdd(ref sumSq, ref cSq, count * (d * d));
                }
                stdDev = FinalizeCompensatedPopulationStdDev(sumSq + cSq, sumDiff + cDiff, sampleCount);
            }
        }
        else
        {
            // C3/C4 -> ITU-R BT.601 精确灰度 (114*B + 587*G + 299*R) / 1000.0
            minVal = double.PositiveInfinity;
            maxVal = double.NegativeInfinity;
            double sum = 0.0, cSum = 0.0;
            for (var idx = 0; idx < pixels.Length; idx += channels)
            {
                var x = ExtractBt601GrayFromIntegers(pixels[idx], pixels[idx + 1], pixels[idx + 2]);
                if (x < minVal) minVal = x;
                if (x > maxVal) maxVal = x;
                NeumaierAdd(ref sum, ref cSum, x);
            }

            if (minVal == maxVal)
            {
                mean = minVal;
                stdDev = 0.0;
                binCounts[MapFixedPowerOfTwoDomainToBin(minVal, Fixed8UDomainMax, binCount)] = sampleCount;
            }
            else
            {
                mean = (sum + cSum) / sampleCount;
                double sumSq = 0.0, cSq = 0.0, sumDiff = 0.0, cDiff = 0.0;
                for (var idx = 0; idx < pixels.Length; idx += channels)
                {
                    var x = ExtractBt601GrayFromIntegers(pixels[idx], pixels[idx + 1], pixels[idx + 2]);
                    var d = x - mean;
                    NeumaierAdd(ref sumDiff, ref cDiff, d);
                    NeumaierAdd(ref sumSq, ref cSq, d * d);
                    binCounts[MapFixedPowerOfTwoDomainToBin(x, Fixed8UDomainMax, binCount)]++;
                }
                stdDev = FinalizeCompensatedPopulationStdDev(sumSq + cSq, sumDiff + cDiff, sampleCount);
            }
        }

        var binWidth = Fixed8UDomainMax / binCount;
        statistics = BuildStatisticsFromHistogram(
            HistogramAnalysisDepth.Cv8U, targetChannel, sampleCount, binCount, binCounts,
            Fixed8UDomainMin, Fixed8UDomainMax, binWidth, mean, stdDev, minVal, maxVal,
            binWidth / Sqrt12, "Fixed8BitDomain", "InputIntensity8U",
            index => ComputeFixedIntegerDomainBinCenter(index, binCount, Fixed8UDomainMax));
        error = string.Empty;
        return true;
    }

    public static bool TryAnalyze16U(
        ReadOnlySpan<ushort> pixels, int channels, HistogramAnalysisChannel targetChannel, int binCount,
        out HistogramAnalysisStatistics statistics, out string error)
    {
        statistics = default;
        if (!TryValidate1DBuffer(pixels.Length, channels, targetChannel, binCount, MaxCoreBinCount, out var sampleCount, out error))
            return false;

        var binCounts = new long[binCount];
        double minVal = double.PositiveInfinity, maxVal = double.NegativeInfinity, sum = 0.0, cSum = 0.0;
        for (var idx = 0; idx < pixels.Length; idx += channels)
        {
            var x = ExtractSample16U(pixels, idx, channels, targetChannel);
            if (x < minVal) minVal = x;
            if (x > maxVal) maxVal = x;
            NeumaierAdd(ref sum, ref cSum, x);
        }

        double mean, stdDev;
        if (minVal == maxVal)
        {
            mean = minVal;
            stdDev = 0.0;
            binCounts[MapFixedPowerOfTwoDomainToBin(minVal, Fixed16UDomainMax, binCount)] = sampleCount;
        }
        else
        {
            mean = (sum + cSum) / sampleCount;
            double sumSq = 0.0, cSq = 0.0, sumDiff = 0.0, cDiff = 0.0;
            for (var idx = 0; idx < pixels.Length; idx += channels)
            {
                var x = ExtractSample16U(pixels, idx, channels, targetChannel);
                var d = x - mean;
                NeumaierAdd(ref sumDiff, ref cDiff, d);
                NeumaierAdd(ref sumSq, ref cSq, d * d);
                binCounts[MapFixedPowerOfTwoDomainToBin(x, Fixed16UDomainMax, binCount)]++;
            }
            stdDev = FinalizeCompensatedPopulationStdDev(sumSq + cSq, sumDiff + cDiff, sampleCount);
        }

        var binWidth = Fixed16UDomainMax / binCount;
        statistics = BuildStatisticsFromHistogram(
            HistogramAnalysisDepth.Cv16U, targetChannel, sampleCount, binCount, binCounts,
            Fixed16UDomainMin, Fixed16UDomainMax, binWidth, mean, stdDev, minVal, maxVal,
            binWidth / Sqrt12, "Fixed16BitDomain", "InputIntensity16U",
            index => ComputeFixedIntegerDomainBinCenter(index, binCount, Fixed16UDomainMax));
        error = string.Empty;
        return true;
    }

    public static bool TryAnalyze32F(
        ReadOnlySpan<float> pixels, int channels, HistogramAnalysisChannel targetChannel, int binCount,
        out HistogramAnalysisStatistics statistics, out string error,
        double? explicitRangeMin = null, double? explicitRangeMax = null)
    {
        statistics = default;
        if (!TryValidate1DBuffer(pixels.Length, channels, targetChannel, binCount, MaxCoreBinCount, out var sampleCount, out error))
            return false;

        if (explicitRangeMin.HasValue != explicitRangeMax.HasValue)
        {
            error = "Explicit 32F histogram range requires both explicitRangeMin and explicitRangeMax.";
            return false;
        }

        if (explicitRangeMin.HasValue &&
            (!double.IsFinite(explicitRangeMin.Value) || !double.IsFinite(explicitRangeMax!.Value) || explicitRangeMax.Value < explicitRangeMin.Value))
        {
            error = "Explicit 32F histogram range must satisfy finite explicitRangeMin <= explicitRangeMax.";
            return false;
        }

        // 前置全量扫描：任何 NaN 或 ±Infinity 立即失败关闭
        if (!ValidateAllFinite(pixels, out error))
            return false;

        double minVal = double.PositiveInfinity, maxVal = double.NegativeInfinity, sum = 0.0, cSum = 0.0;
        for (var idx = 0; idx < pixels.Length; idx += channels)
        {
            var x = NormalizeNegativeZero(ExtractSample32F(pixels, idx, channels, targetChannel));
            if (x < minVal) minVal = x;
            if (x > maxVal) maxVal = x;
            NeumaierAdd(ref sum, ref cSum, x);
        }

        double mean, stdDev;
        if (minVal == maxVal)
        {
            mean = minVal;
            stdDev = 0.0;
        }
        else
        {
            mean = (sum + cSum) / sampleCount;
            double sumSq = 0.0, cSq = 0.0, sumDiff = 0.0, cDiff = 0.0;
            for (var idx = 0; idx < pixels.Length; idx += channels)
            {
                var x = NormalizeNegativeZero(ExtractSample32F(pixels, idx, channels, targetChannel));
                var d = x - mean;
                NeumaierAdd(ref sumDiff, ref cDiff, d);
                NeumaierAdd(ref sumSq, ref cSq, d * d);
            }
            stdDev = FinalizeCompensatedPopulationStdDev(sumSq + cSq, sumDiff + cDiff, sampleCount);
        }

        var rangeMin = NormalizeNegativeZero(explicitRangeMin ?? minVal);
        var rangeMax = NormalizeNegativeZero(explicitRangeMax ?? maxVal);
        var rangePolicy = explicitRangeMin.HasValue ? "ExplicitFloatDomain" : "AdaptiveMinMaxFloatDomain";

        var binCounts = new long[binCount];
        var rawSpan = rangeMax - rangeMin;
        double binWidth, uncertainty;

        if (rawSpan <= 0.0)
        {
            // 常值平坦图或零跨度显式域：安全归入 bin 0，binWidth = 0，UncertaintyPx = 0
            binCounts[0] = sampleCount;
            binWidth = 0.0;
            uncertainty = 0.0;
        }
        else if (double.IsFinite(rawSpan))
        {
            binWidth = rawSpan / binCount;
            uncertainty = binWidth / Sqrt12;
            for (var idx = 0; idx < pixels.Length; idx += channels)
            {
                var x = NormalizeNegativeZero(ExtractSample32F(pixels, idx, channels, targetChannel));
                binCounts[MapFiniteFloatDomainToBin(x, rangeMin, rangeMax, rawSpan, binCount)]++;
            }
        }
        else
        {
            // 极端显式双精度跨度防溢出半跨度归一化
            double halfMin = rangeMin * 0.5, halfMax = rangeMax * 0.5, halfSpan = halfMax - halfMin;
            binWidth = (halfSpan / binCount) * 2.0;
            uncertainty = binWidth / Sqrt12;
            for (var idx = 0; idx < pixels.Length; idx += channels)
            {
                var x = NormalizeNegativeZero(ExtractSample32F(pixels, idx, channels, targetChannel));
                var bin = x <= rangeMin ? 0 : x >= rangeMax ? binCount - 1
                    : Math.Clamp((int)Math.Floor((((x * 0.5) - halfMin) / halfSpan) * binCount), 0, binCount - 1);
                binCounts[bin]++;
            }
        }

        statistics = BuildStatisticsFromHistogram(
            HistogramAnalysisDepth.Cv32F, targetChannel, sampleCount, binCount, binCounts,
            rangeMin, rangeMax, binWidth, mean, stdDev, minVal, maxVal,
            uncertainty, rangePolicy, "InputIntensity32F",
            index => ComputeContinuousDomainBinCenter(index, binCount, rangeMin, rangeMax, rawSpan, binWidth));
        error = string.Empty;
        return true;
    }

    public static double ComputeFixed8UBinCenterIntensity(int index, int binCount) =>
        ComputeFixedIntegerDomainBinCenter(index, binCount, Fixed8UDomainMax);

    public static double ComputeFixed16UBinCenterIntensity(int index, int binCount) =>
        ComputeFixedIntegerDomainBinCenter(index, binCount, Fixed16UDomainMax);

    public static double ComputeFixedIntegerDomainBinCenter(int index, int binCount, double domainUpperExclusive) =>
        index < 0 || binCount <= 0 ? double.NaN : ((index + 0.5) * (domainUpperExclusive / binCount)) - 0.5;

    public static double ComputeContinuousDomainBinCenter(
        int index, int binCount, double rangeMin, double rangeMax, double rawSpan, double binWidth)
    {
        if (index < 0 || binCount <= 0) return double.NaN;
        if (rawSpan <= 0.0) return rangeMin;
        if (double.IsFinite(rawSpan)) return rangeMin + ((index + 0.5) * binWidth);

        var t = (index + 0.5) / binCount;
        return (rangeMin * (1.0 - t)) + (rangeMax * t);
    }

    public static double ComputeShannonEntropyBits(ReadOnlySpan<long> counts, long totalCount)
    {
        if (counts.Length == 0 || totalCount <= 0) return 0.0;

        var invTotal = 1.0 / totalCount;
        double entropy = 0.0, compensation = 0.0;
        for (var i = 0; i < counts.Length; i++)
        {
            var count = counts[i];
            if (count <= 0) continue;
            if (count >= totalCount) return 0.0;

            var p = count * invTotal;
            var term = -p * Math.Log2(p);
            if (term > 0.0 && double.IsFinite(term))
                NeumaierAdd(ref entropy, ref compensation, term);
        }

        var result = entropy + compensation;
        return result > 0.0 && double.IsFinite(result) ? result : 0.0;
    }

    public static int ComputePercentileBin(ReadOnlySpan<long> counts, long totalCount, int percentilePercent)
    {
        if (counts.Length == 0 || totalCount <= 0) return 0;

        var clampedPercent = Math.Clamp(percentilePercent, 0, 100);
        if (clampedPercent == 0)
        {
            for (var i = 0; i < counts.Length; i++)
            {
                if (counts[i] > 0) return i;
            }
            return 0;
        }

        var target = (Int128)totalCount * clampedPercent;
        long accumulated = 0;
        for (var i = 0; i < counts.Length; i++)
        {
            accumulated += counts[i];
            if ((Int128)accumulated * 100 >= target)
                return i;
        }

        return counts.Length - 1;
    }

    public static int ArgMax(ReadOnlySpan<long> counts)
    {
        if (counts.Length == 0) return 0;

        int bestIndex = 0;
        var bestCount = counts[0];
        for (var i = 1; i < counts.Length; i++)
        {
            if (counts[i] > bestCount)
            {
                bestCount = counts[i];
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    public static bool TryFindValleyBetweenDominantPeaks(ReadOnlySpan<long> counts, out int valleyIndex)
    {
        valleyIndex = -1;
        var length = counts.Length;
        if (length < 3) return false;

        // 1. Merge equal-height plateaus into single strict local peaks (strictly higher than both neighbors).
        //    This prevents flat-top peaks from collapsing into two adjacent indices and rejects monotonic shoulders.
        //    Size peak storage for full input length (e.g. 65536 bins in CV_16U) so dominant peaks beyond index 256 are never dropped.
        var maxPossiblePeaks = (length + 1) / 2;
        Span<int> peakStarts = maxPossiblePeaks <= 256 ? stackalloc int[maxPossiblePeaks] : new int[maxPossiblePeaks];
        Span<int> peakEnds = maxPossiblePeaks <= 256 ? stackalloc int[maxPossiblePeaks] : new int[maxPossiblePeaks];
        var peakCount = 0;
        var primaryPeakIdx = -1;
        long primaryPeakHeight = -1;

        var i = 0;
        while (i < length)
        {
            var value = counts[i];
            var start = i;
            while (i + 1 < length && counts[i + 1] == value)
            {
                i++;
            }
            var end = i;
            i++;

            if (value <= 0) continue;

            var left = start == 0 ? long.MinValue : counts[start - 1];
            var right = end == length - 1 ? long.MinValue : counts[end + 1];
            if (value <= left || value <= right) continue;

            peakStarts[peakCount] = start;
            peakEnds[peakCount] = end;
            if (value > primaryPeakHeight)
            {
                primaryPeakHeight = value;
                primaryPeakIdx = peakCount;
            }
            peakCount++;
        }

        if (peakCount < 2 || primaryPeakIdx < 0) return false;

        // 2. Choose the secondary peak with maximum valley prominence relative to the primary peak,
        //    making bimodal valley detection immune to 1-bin quantization ripples on the primary peak's flank.
        var bestSecondaryIdx = -1;
        long bestProminence = 0;
        long bestSecondaryHeight = -1;

        var primaryStart = peakStarts[primaryPeakIdx];
        var primaryEnd = peakEnds[primaryPeakIdx];

        // Scan peaks to the left of primary
        if (primaryPeakIdx > 0)
        {
            var runningMin = long.MaxValue;
            var cursor = primaryStart - 1;
            for (var p = primaryPeakIdx - 1; p >= 0; p--)
            {
                while (cursor > peakEnds[p])
                {
                    if (counts[cursor] < runningMin) runningMin = counts[cursor];
                    cursor--;
                }

                if (primaryStart - peakEnds[p] >= 2 && runningMin < long.MaxValue)
                {
                    var h = counts[peakStarts[p]];
                    var prominence = Math.Min(primaryPeakHeight, h) - runningMin;
                    if (prominence > bestProminence ||
                        (prominence == bestProminence && prominence > 0 && h > bestSecondaryHeight))
                    {
                        bestProminence = prominence;
                        bestSecondaryHeight = h;
                        bestSecondaryIdx = p;
                    }
                }
            }
        }

        // Scan peaks to the right of primary
        if (primaryPeakIdx + 1 < peakCount)
        {
            var runningMin = long.MaxValue;
            var cursor = primaryEnd + 1;
            for (var p = primaryPeakIdx + 1; p < peakCount; p++)
            {
                while (cursor < peakStarts[p])
                {
                    if (counts[cursor] < runningMin) runningMin = counts[cursor];
                    cursor++;
                }

                if (peakStarts[p] - primaryEnd >= 2 && runningMin < long.MaxValue)
                {
                    var h = counts[peakStarts[p]];
                    var prominence = Math.Min(primaryPeakHeight, h) - runningMin;
                    if (prominence > bestProminence ||
                        (prominence == bestProminence && prominence > 0 && h > bestSecondaryHeight))
                    {
                        bestProminence = prominence;
                        bestSecondaryHeight = h;
                        bestSecondaryIdx = p;
                    }
                }
            }
        }

        if (bestSecondaryIdx < 0 || bestProminence <= 0) return false;

        var leftIdx = Math.Min(primaryPeakIdx, bestSecondaryIdx);
        var rightIdx = Math.Max(primaryPeakIdx, bestSecondaryIdx);
        var valleyStart = peakEnds[leftIdx] + 1;
        var valleyEnd = peakStarts[rightIdx] - 1;
        if (valleyStart > valleyEnd) return false;

        // 3. Find the minimum value inside (leftPeak.End, rightPeak.Start) and select the midpoint
        //    of the widest contiguous minimum-value plateau so flat zero-valleys center cleanly.
        var minVal = counts[valleyStart];
        for (var idx = valleyStart + 1; idx <= valleyEnd; idx++)
        {
            if (counts[idx] < minVal) minVal = counts[idx];
        }

        var leftPeakHeight = counts[peakStarts[leftIdx]];
        var rightPeakHeight = counts[peakStarts[rightIdx]];
        if (minVal >= Math.Min(leftPeakHeight, rightPeakHeight)) return false;

        var bestRunStart = valleyStart;
        var bestRunLength = 0;
        var scan = valleyStart;
        while (scan <= valleyEnd)
        {
            if (counts[scan] != minVal)
            {
                scan++;
                continue;
            }

            var runStart = scan;
            while (scan + 1 <= valleyEnd && counts[scan + 1] == minVal)
            {
                scan++;
            }
            var runLen = scan - runStart + 1;
            if (runLen > bestRunLength)
            {
                bestRunLength = runLen;
                bestRunStart = runStart;
            }
            scan++;
        }

        valleyIndex = bestRunStart + ((bestRunLength - 1) / 2);
        return true;
    }

    public static HistogramAnalysisChartSegment[] BuildChartSegments(
        ReadOnlySpan<long> counts, int width = DefaultChartWidth, int height = DefaultChartHeight)
    {
        if (counts.Length < 2 || width <= 0 || height <= 0) return [];

        int maxSafeX = Math.Min(width - 1, OpenCvFixedPointSafeCoordLimit);
        int maxSafeY = Math.Min(height - 1, OpenCvFixedPointSafeCoordLimit);
        int drawableHeight = Math.Max(0, maxSafeY - Math.Min(ChartTopMarginPx, maxSafeY));

        long maxCount = 0;
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] > maxCount) maxCount = counts[i];
        }

        var segments = new HistogramAnalysisChartSegment[counts.Length - 1];
        var stepX = (maxSafeX + 1) / (double)counts.Length;
        int prevX = ClampToCanvas(0, maxSafeX), prevY = ComputeSafeChartY(counts[0], maxCount, maxSafeY, drawableHeight);

        for (var i = 1; i < counts.Length; i++)
        {
            int currX = ClampToCanvas((int)Math.Round(i * stepX), maxSafeX);
            int currY = ComputeSafeChartY(counts[i], maxCount, maxSafeY, drawableHeight);
            segments[i - 1] = new HistogramAnalysisChartSegment(prevX, prevY, currX, currY);
            prevX = currX;
            prevY = currY;
        }
        return segments;
    }

    public static HistogramAnalysisChartSegment[] BuildChartSegments(
        ReadOnlySpan<double> values, int width = DefaultChartWidth, int height = DefaultChartHeight)
    {
        if (values.Length < 2 || width <= 0 || height <= 0) return [];

        int maxSafeX = Math.Min(width - 1, OpenCvFixedPointSafeCoordLimit);
        int maxSafeY = Math.Min(height - 1, OpenCvFixedPointSafeCoordLimit);
        int drawableHeight = Math.Max(0, maxSafeY - Math.Min(ChartTopMarginPx, maxSafeY));

        var maxVal = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            if (double.IsFinite(values[i]) && values[i] > maxVal) maxVal = values[i];
        }

        var segments = new HistogramAnalysisChartSegment[values.Length - 1];
        var stepX = (maxSafeX + 1) / (double)values.Length;
        int prevX = ClampToCanvas(0, maxSafeX), prevY = ComputeSafeChartYDouble(values[0], maxVal, maxSafeY, drawableHeight);

        for (var i = 1; i < values.Length; i++)
        {
            int currX = ClampToCanvas((int)Math.Round(i * stepX), maxSafeX);
            int currY = ComputeSafeChartYDouble(values[i], maxVal, maxSafeY, drawableHeight);
            segments[i - 1] = new HistogramAnalysisChartSegment(prevX, prevY, currX, currY);
            prevX = currX;
            prevY = currY;
        }
        return segments;
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, name, out var found);
        if (!found || raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }
        return TryParseStrictInt(raw, out value);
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
            case float f when float.IsFinite(f) && (double)f is >= int.MinValue and <= int.MaxValue && (double)f == Math.Truncate(f):
                value = (int)f; return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec; return true;
            case string str:
                return TryParseStrictIntString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value)) return true;
                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }
                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictIntString(je.GetString(), out value);
            default:
                value = default;
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec) &&
            dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec))
        {
            value = (int)dec;
            return true;
        }
        return false;
    }

    private static object? FindRawParameterValue(Operator @operator, string name, out bool found)
    {
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                return parameter.Value;
            }
        }
        found = false;
        return null;
    }

    private static bool IsFullImageRoi(HistogramAnalysisRoi roi, int width, int height) =>
        roi.X == 0 && roi.Y == 0 && roi.Width == width && roi.Height == height;

    private static bool TryValidate1DBuffer(
        int elementCount, int channels, HistogramAnalysisChannel targetChannel,
        int binCount, int maxAllowedBinCount, out int sampleCount, out string error)
    {
        sampleCount = 0;
        if (!TryValidateChannelLayout(channels, targetChannel, out error)) return false;
        if (binCount < MinBinCount || binCount > maxAllowedBinCount)
        {
            error = $"BinCount must be an integer in [{MinBinCount}, {maxAllowedBinCount}].";
            return false;
        }
        if (elementCount <= 0 || elementCount % channels != 0)
        {
            error = "Input pixel buffer is empty or not aligned with channel count.";
            return false;
        }
        sampleCount = elementCount / channels;
        error = string.Empty;
        return true;
    }

    private static bool TryValidate2DBufferAndClipRoi(
        int elementCount, int imageWidth, int imageHeight, int channels,
        HistogramAnalysisParameters p, out HistogramAnalysisRoi roi, out string error)
    {
        roi = default;
        if (!TryValidateChannelLayout(channels, p.Channel, out error)) return false;
        if (p.BinCount is < MinBinCount or > MaxCoreBinCount)
        {
            error = $"BinCount must be an integer in [{MinBinCount}, {MaxCoreBinCount}].";
            return false;
        }
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            error = "Image dimensions must be positive.";
            return false;
        }
        if ((long)imageWidth * imageHeight * channels != elementCount)
        {
            error = $"Input buffer length ({elementCount}) does not match image dimensions ({imageWidth}x{imageHeight}x{channels}).";
            return false;
        }
        return TryClipRoi(imageWidth, imageHeight, p.RoiX, p.RoiY, p.RoiW, p.RoiH, out roi, out error);
    }

    private static T[] ExtractRoiBuffer<T>(ReadOnlySpan<T> imageBuffer, int imageWidth, int channels, HistogramAnalysisRoi roi)
        where T : unmanaged
    {
        int rowElements = roi.Width * channels, fullRowStride = imageWidth * channels;
        var dst = new T[rowElements * roi.Height];
        for (var row = 0; row < roi.Height; row++)
        {
            var srcStart = ((roi.Y + row) * fullRowStride) + (roi.X * channels);
            imageBuffer.Slice(srcStart, rowElements).CopyTo(dst.AsSpan(row * rowElements, rowElements));
        }
        return dst;
    }

    private static bool ValidateAllFinite(ReadOnlySpan<float> values, out string error)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (!float.IsFinite(values[i]))
            {
                error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    private static int GetChannelComponentOffset(HistogramAnalysisChannel channel) =>
        channel switch
        {
            HistogramAnalysisChannel.B => 0,
            HistogramAnalysisChannel.G => 1,
            HistogramAnalysisChannel.R => 2,
            _ => 0
        };

    private static double ExtractBt601GrayFromIntegers(int b, int g, int r) =>
        ((114L * b) + (587L * g) + (299L * r)) / 1000.0;

    private static double ExtractSample16U(ReadOnlySpan<ushort> pixels, int baseIndex, int channels, HistogramAnalysisChannel targetChannel) =>
        channels == 1
            ? pixels[baseIndex]
            : targetChannel switch
            {
                HistogramAnalysisChannel.Gray => ExtractBt601GrayFromIntegers(pixels[baseIndex], pixels[baseIndex + 1], pixels[baseIndex + 2]),
                HistogramAnalysisChannel.B => pixels[baseIndex],
                HistogramAnalysisChannel.G => pixels[baseIndex + 1],
                HistogramAnalysisChannel.R => pixels[baseIndex + 2],
                _ => pixels[baseIndex]
            };

    private static double ExtractSample32F(ReadOnlySpan<float> pixels, int baseIndex, int channels, HistogramAnalysisChannel targetChannel) =>
        channels == 1
            ? pixels[baseIndex]
            : targetChannel switch
            {
                HistogramAnalysisChannel.Gray => pixels[baseIndex] == pixels[baseIndex + 1] && pixels[baseIndex + 1] == pixels[baseIndex + 2]
                    ? pixels[baseIndex]
                    : (Bt601BlueWeight * (double)pixels[baseIndex]) + (Bt601GreenWeight * (double)pixels[baseIndex + 1]) + (Bt601RedWeight * (double)pixels[baseIndex + 2]),
                HistogramAnalysisChannel.B => pixels[baseIndex],
                HistogramAnalysisChannel.G => pixels[baseIndex + 1],
                HistogramAnalysisChannel.R => pixels[baseIndex + 2],
                _ => pixels[baseIndex]
            };

    private static double NormalizeNegativeZero(double value) => value == 0.0 ? 0.0 : value;

    private static int MapFixedPowerOfTwoDomainToBin(double value, double upperExclusive, int binCount) =>
        value <= 0.0 ? 0 : value >= upperExclusive ? binCount - 1
            : Math.Clamp((int)Math.Floor((value * binCount) / upperExclusive), 0, binCount - 1);

    private static int MapFiniteFloatDomainToBin(double value, double rangeMin, double rangeMax, double span, int binCount) =>
        value <= rangeMin ? 0 : value >= rangeMax ? binCount - 1
            : Math.Clamp((int)Math.Floor(((value - rangeMin) / span) * binCount), 0, binCount - 1);

    private static void NeumaierAdd(ref double sum, ref double compensation, double term)
    {
        var t = sum + term;
        compensation += Math.Abs(sum) >= Math.Abs(term) ? (sum - t) + term : (term - t) + sum;
        sum = t;
    }

    private static double FinalizeCompensatedPopulationStdDev(double sumSq, double sumDiff, int sampleCount) =>
        sampleCount <= 0 ? 0.0 : Math.Sqrt(Math.Max(0.0, (sumSq - ((sumDiff * sumDiff) / sampleCount)) / sampleCount));

    private static int ComputeSafeChartY(long count, long maxCount, int maxSafeY, int drawableHeight) =>
        count <= 0 || maxCount <= 0 || drawableHeight <= 0
            ? ClampToCanvas(maxSafeY, maxSafeY)
            : ClampToCanvas(maxSafeY - (int)Math.Round(Math.Clamp(count / (double)maxCount, 0.0, 1.0) * drawableHeight), maxSafeY);

    private static int ComputeSafeChartYDouble(double value, double maxVal, int maxSafeY, int drawableHeight) =>
        !double.IsFinite(value) || value <= 0.0 || !double.IsFinite(maxVal) || maxVal <= 0.0 || drawableHeight <= 0
            ? ClampToCanvas(maxSafeY, maxSafeY)
            : ClampToCanvas(maxSafeY - (int)Math.Round(Math.Clamp(value / maxVal, 0.0, 1.0) * drawableHeight), maxSafeY);

    private static int ClampToCanvas(int coord, int maxCoord) =>
        Math.Clamp(coord, 0, Math.Clamp(maxCoord, 0, OpenCvFixedPointSafeCoordLimit));

    private static HistogramAnalysisStatistics BuildStatisticsFromHistogram(
        HistogramAnalysisDepth depth, HistogramAnalysisChannel channel, int sampleCount, int binCount, long[] binCounts,
        double rangeMin, double rangeMax, double binWidth, double mean, double stdDev, double minVal, double maxVal,
        double uncertaintyPx, string rangePolicy, string valueUnit, Func<int, double> binCenterResolver)
    {
        long totalMass = 0;
        for (var i = 0; i < binCounts.Length; i++) totalMass += binCounts[i];

        var modeBinIndex = ArgMax(binCounts);
        var peakBinIndex = modeBinIndex;
        var medianBinIndex = ComputePercentileBin(binCounts, totalMass, 50);
        var p10BinIndex = ComputePercentileBin(binCounts, totalMass, 10);
        var p25BinIndex = ComputePercentileBin(binCounts, totalMass, 25);
        var p75BinIndex = ComputePercentileBin(binCounts, totalMass, 75);
        var p90BinIndex = ComputePercentileBin(binCounts, totalMass, 90);
        var valleyBinIndex = TryFindValleyBetweenDominantPeaks(binCounts, out var valleyIdx) ? valleyIdx : -1;
        var entropy = ComputeShannonEntropyBits(binCounts, totalMass);

        return new HistogramAnalysisStatistics(
            depth, channel, sampleCount, binCount, binCounts,
            rangeMin, rangeMax, binWidth, totalMass, mean, stdDev, minVal, maxVal, entropy,
            binCenterResolver(modeBinIndex),
            binCenterResolver(medianBinIndex),
            binCenterResolver(peakBinIndex),
            valleyBinIndex >= 0 ? binCenterResolver(valleyBinIndex) : double.NaN,
            binCenterResolver(p10BinIndex),
            binCenterResolver(p25BinIndex),
            binCenterResolver(p75BinIndex),
            binCenterResolver(p90BinIndex),
            modeBinIndex, medianBinIndex, peakBinIndex, valleyBinIndex,
            binCounts[modeBinIndex], uncertaintyPx, rangePolicy, valueUnit);
    }
}
