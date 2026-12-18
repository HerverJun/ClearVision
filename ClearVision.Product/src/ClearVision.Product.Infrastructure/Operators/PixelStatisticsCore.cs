// PixelStatisticsCore.cs
// 像素统计算子纯托管核心引擎（零 OpenCV 依赖）：
// - InvariantCulture 严格参数解析与 ROI / Mask 几何契约校验
// - 8 位 256 桶直方图中心化补偿方差、精确中位数与 0.5 步长整数化 MAD 快速通道
// - 全位深（8U/8S/16U/16S/32S/32F/64F）双遍 Neumaier 补偿中心化方差（Chan 残差修正）
// - 防退化 Tukey Ninther / Median-of-Three 三路分区快速选择（Quickselect）与非有限值前置拦截

using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PixelStatisticsChannel
{
    Gray = 0,
    R = 1,
    G = 2,
    B = 3,
    All = 4
}

internal enum PixelStatisticsDepth
{
    Cv8U = 0,
    Cv8S = 1,
    Cv16U = 2,
    Cv16S = 3,
    Cv32S = 4,
    Cv32F = 5,
    Cv64F = 6
}

internal enum PixelStatisticsChannelPlanMode
{
    SingleChannelDirect = 0,
    ConvertColorToGray = 1,
    ExtractInterleavedComponent = 2,
    FlattenMultiChannel = 3
}

internal readonly record struct PixelStatisticsChannelPlan(
    PixelStatisticsChannelPlanMode Mode,
    int ComponentIndex,
    string SelectedChannel,
    string[] ChannelsAnalyzed,
    string AggregationMode);

internal readonly record struct PixelStatisticsParameters(
    PixelStatisticsChannel Channel,
    string CanonicalChannelName,
    int RoiX,
    int RoiY,
    int RoiW,
    int RoiH);

internal readonly record struct PixelStatisticsRoi(
    int X,
    int Y,
    int Width,
    int Height);

internal readonly record struct PixelStatisticsSummary(
    double Mean,
    double StdDev,
    double Min,
    double Max,
    double Median,
    double Range,
    double MedianAbsoluteDeviation,
    double StdError,
    int NonZeroCount,
    int SampleCount)
{
    public static PixelStatisticsSummary Empty => new(0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0, 0);
}

internal readonly record struct PixelStatisticsChannelEntry(
    string Name,
    PixelStatisticsSummary Summary);

internal readonly record struct PixelStatisticsAnalysisResult(
    PixelStatisticsSummary Aggregate,
    string SelectedChannel,
    string[] ChannelsAnalyzed,
    string AggregationMode,
    IReadOnlyList<PixelStatisticsChannelEntry>? PerChannelStats);

internal static class PixelStatisticsCore
{
    public const string DefaultChannelName = "Gray";
    public const string SingleChannelAggregationMode = "SingleChannel";
    public const string FlattenedChannelsAggregationMode = "FlattenedChannels";

    public const string RoiXRuleReasonCode = "PIXEL_STATISTICS_ROI_X";
    public const string RoiYRuleReasonCode = "PIXEL_STATISTICS_ROI_Y";
    public const string RoiWRuleReasonCode = "PIXEL_STATISTICS_ROI_W";
    public const string RoiHRuleReasonCode = "PIXEL_STATISTICS_ROI_H";
    public const string ChannelRuleReasonCode = "PIXEL_STATISTICS_CHANNEL";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    private const int InsertionSortThreshold = 16;
    private const int NintherThreshold = 128;

    private static readonly string[] SingleGrayChannelNames = ["Gray"];
    private static readonly string[] SingleBlueChannelNames = ["B"];
    private static readonly string[] SingleGreenChannelNames = ["G"];
    private static readonly string[] SingleRedChannelNames = ["R"];
    private static readonly string[] ThreeChannelNames = ["B", "G", "R"];
    private static readonly string[] FourChannelNames = ["B", "G", "R", "A"];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out PixelStatisticsParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        var rawChannel = FindRawParameterValue(@operator, "Channel", out var hasChannel);
        PixelStatisticsChannel channel;
        string canonicalChannel;
        if (!hasChannel || rawChannel is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            channel = PixelStatisticsChannel.Gray;
            canonicalChannel = DefaultChannelName;
        }
        else if (!TryParseChannel(rawChannel, out channel, out canonicalChannel, out error))
        {
            return false;
        }

        if (!TryReadStrictNonNegativeIntParam(@operator, "RoiX", 0, out var roiX, out error) ||
            !TryReadStrictNonNegativeIntParam(@operator, "RoiY", 0, out var roiY, out error) ||
            !TryReadStrictNonNegativeIntParam(@operator, "RoiW", 0, out var roiW, out error) ||
            !TryReadStrictNonNegativeIntParam(@operator, "RoiH", 0, out var roiH, out error))
        {
            return false;
        }

        parameters = new PixelStatisticsParameters(channel, canonicalChannel, roiX, roiY, roiW, roiH);
        error = string.Empty;
        return true;
    }

    public static bool TryParseChannel(
        object? raw,
        out PixelStatisticsChannel channel,
        out string canonicalName,
        out string error)
    {
        channel = PixelStatisticsChannel.Gray;
        canonicalName = DefaultChannelName;

        if (raw is PixelStatisticsChannel enumValue && Enum.IsDefined(enumValue))
        {
            channel = enumValue;
            canonicalName = enumValue.ToString();
            error = string.Empty;
            return true;
        }

        var rawText = raw switch
        {
            string str => str,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

        if (TryExtractEnumToken(rawText, out var text))
        {
            if (text.Equals("Gray", StringComparison.OrdinalIgnoreCase))
            {
                channel = PixelStatisticsChannel.Gray;
                canonicalName = "Gray";
                error = string.Empty;
                return true;
            }

            if (text.Equals("R", StringComparison.OrdinalIgnoreCase))
            {
                channel = PixelStatisticsChannel.R;
                canonicalName = "R";
                error = string.Empty;
                return true;
            }

            if (text.Equals("G", StringComparison.OrdinalIgnoreCase))
            {
                channel = PixelStatisticsChannel.G;
                canonicalName = "G";
                error = string.Empty;
                return true;
            }

            if (text.Equals("B", StringComparison.OrdinalIgnoreCase))
            {
                channel = PixelStatisticsChannel.B;
                canonicalName = "B";
                error = string.Empty;
                return true;
            }

            if (text.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                channel = PixelStatisticsChannel.All;
                canonicalName = "All";
                error = string.Empty;
                return true;
            }
        }

        canonicalName = string.Empty;
        error = "Channel must be Gray, R, G, B or All.";
        return false;
    }

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrEmpty(raw) || char.IsWhiteSpace(raw[0]) || char.IsWhiteSpace(raw[^1]))
        {
            return false;
        }

        var pipeIdx = raw.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = raw;
            return true;
        }

        if (pipeIdx == 0 || raw.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var label = raw[(pipeIdx + 1)..];
        var candidate = raw[..pipeIdx];
        if (string.IsNullOrWhiteSpace(label) ||
            string.IsNullOrEmpty(candidate) ||
            char.IsWhiteSpace(candidate[0]) ||
            char.IsWhiteSpace(candidate[^1]))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    public static bool TryParseStrictNonNegativeInt(object? raw, out int value)
    {
        value = default;
        if (raw is null or bool or JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return false;
        }

        int parsed;
        bool ok;
        switch (raw)
        {
            case int i32:
                parsed = i32;
                ok = true;
                break;
            case short i16:
                parsed = i16;
                ok = true;
                break;
            case sbyte i8:
                parsed = i8;
                ok = true;
                break;
            case byte u8:
                parsed = u8;
                ok = true;
                break;
            case ushort u16:
                parsed = u16;
                ok = true;
                break;
            case long i64 when i64 is >= int.MinValue and <= int.MaxValue:
                parsed = (int)i64;
                ok = true;
                break;
            case uint u32 when u32 <= int.MaxValue:
                parsed = (int)u32;
                ok = true;
                break;
            case ulong u64 when u64 <= int.MaxValue:
                parsed = (int)u64;
                ok = true;
                break;
            case float f32:
                ok = TryConvertExactIntegralDouble(f32, out parsed);
                break;
            case double f64:
                ok = TryConvertExactIntegralDouble(f64, out parsed);
                break;
            case decimal dec:
                ok = TryConvertExactIntegralDecimal(dec, out parsed);
                break;
            case string str:
                ok = TryParseStrictIntegralString(str, out parsed);
                break;
            case JsonElement { ValueKind: JsonValueKind.Number } jsonNum:
                if (jsonNum.TryGetInt32(out parsed))
                {
                    ok = true;
                }
                else if (jsonNum.TryGetDecimal(out var jsonDec))
                {
                    ok = TryConvertExactIntegralDecimal(jsonDec, out parsed);
                }
                else if (jsonNum.TryGetDouble(out var jsonDbl))
                {
                    ok = TryConvertExactIntegralDouble(jsonDbl, out parsed);
                }
                else
                {
                    ok = false;
                }
                break;
            case JsonElement { ValueKind: JsonValueKind.String } jsonStr:
                ok = TryParseStrictIntegralString(jsonStr.GetString() ?? string.Empty, out parsed);
                break;
            default:
                parsed = default;
                ok = false;
                break;
        }

        if (!ok || parsed < 0)
        {
            value = default;
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        out PixelStatisticsDepth depth,
        out string error)
    {
        depth = PixelStatisticsDepth.Cv8U;
        switch (depthName)
        {
            case DepthCv8U:
                depth = PixelStatisticsDepth.Cv8U;
                if (channels is 1 or 3 or 4)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            case DepthCv16U:
                depth = PixelStatisticsDepth.Cv16U;
                if (channels is 1 or 3 or 4)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            case DepthCv32F:
                depth = PixelStatisticsDepth.Cv32F;
                if (channels is 1 or 3 or 4)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            case DepthCv8S:
                depth = PixelStatisticsDepth.Cv8S;
                if (channels == 1)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            case DepthCv16S:
                depth = PixelStatisticsDepth.Cv16S;
                if (channels == 1)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            case DepthCv32S:
                depth = PixelStatisticsDepth.Cv32S;
                if (channels == 1)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            case DepthCv64F:
                depth = PixelStatisticsDepth.Cv64F;
                if (channels == 1)
                {
                    error = string.Empty;
                    return true;
                }
                break;
            default:
                error = $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depthName ?? "null"}' for PixelStatistics.";
                return false;
        }

        error =
            $"IMAGE_COMBINATION_UNDECLARED: Unsupported image layout Depth={depthName}, Channels={channels} for PixelStatistics.";
        return false;
    }

    public static bool TryValidateMaskLayout(
        string? depthName,
        int channels,
        out string error)
    {
        if (!string.Equals(depthName, DepthCv8U, StringComparison.Ordinal))
        {
            error = $"IMAGE_DEPTH_UNSUPPORTED: Mask must have CV_8U depth (received '{depthName ?? "null"}').";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported Mask channel count {channels}. Expected 1, 3, or 4 channels.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryResolveRoi(
        PixelStatisticsParameters parameters,
        int imageWidth,
        int imageHeight,
        out PixelStatisticsRoi resolvedRoi,
        out string error) =>
        TryResolveRoi(
            parameters.RoiX,
            parameters.RoiY,
            parameters.RoiW,
            parameters.RoiH,
            imageWidth,
            imageHeight,
            out resolvedRoi,
            out error);

    public static bool TryResolveRoi(
        int roiX,
        int roiY,
        int roiW,
        int roiH,
        int imageWidth,
        int imageHeight,
        out PixelStatisticsRoi resolvedRoi,
        out string error)
    {
        resolvedRoi = default;

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            error = $"Image dimensions ({imageWidth}x{imageHeight}) must be positive.";
            return false;
        }

        if (roiX < 0 || roiY < 0 || roiW < 0 || roiH < 0)
        {
            error = $"ROI is invalid: parameters must be >= 0 (received X={roiX}, Y={roiY}, W={roiW}, H={roiH}).";
            return false;
        }

        if (roiX >= imageWidth || roiY >= imageHeight)
        {
            error = $"ROI is invalid: origin ({roiX}, {roiY}) lies outside image bounds ({imageWidth}x{imageHeight}).";
            return false;
        }

        if ((roiW > 0 && (long)roiX + roiW > imageWidth) ||
            (roiH > 0 && (long)roiY + roiH > imageHeight))
        {
            error =
                $"ROI is invalid: rectangle (X={roiX}, Y={roiY}, W={roiW}, H={roiH}) exceeds image bounds ({imageWidth}x{imageHeight}).";
            return false;
        }

        var resolvedWidth = roiW == 0 ? imageWidth - roiX : roiW;
        var resolvedHeight = roiH == 0 ? imageHeight - roiY : roiH;
        if (resolvedWidth <= 0 || resolvedHeight <= 0)
        {
            error = "ROI is invalid: resolved area must be positive.";
            return false;
        }

        resolvedRoi = new PixelStatisticsRoi(roiX, roiY, resolvedWidth, resolvedHeight);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveMaskCrop(
        int maskWidth,
        int maskHeight,
        int imageWidth,
        int imageHeight,
        PixelStatisticsRoi resolvedRoi,
        out PixelStatisticsRoi maskCrop,
        out string error)
    {
        maskCrop = default;
        if (maskWidth <= 0 || maskHeight <= 0)
        {
            error = "Mask image is empty or invalid.";
            return false;
        }

        if (maskWidth == resolvedRoi.Width && maskHeight == resolvedRoi.Height)
        {
            maskCrop = new PixelStatisticsRoi(0, 0, resolvedRoi.Width, resolvedRoi.Height);
            error = string.Empty;
            return true;
        }

        if (maskWidth == imageWidth && maskHeight == imageHeight)
        {
            if ((long)resolvedRoi.X + resolvedRoi.Width > maskWidth ||
                (long)resolvedRoi.Y + resolvedRoi.Height > maskHeight)
            {
                error = "Mask ROI exceeds mask image bounds.";
                return false;
            }

            maskCrop = resolvedRoi;
            error = string.Empty;
            return true;
        }

        error = "Mask must match the full image size or the resolved ROI size.";
        return false;
    }

    public static bool TryBuildChannelPlan(
        int imageChannels,
        PixelStatisticsChannel requestedChannel,
        string canonicalChannelName,
        out PixelStatisticsChannelPlan plan,
        out string error)
    {
        plan = default;
        if (imageChannels is not (1 or 3 or 4))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count {imageChannels}. Expected 1, 3, or 4 channels.";
            return false;
        }

        var selectedName = string.IsNullOrEmpty(canonicalChannelName)
            ? requestedChannel.ToString()
            : canonicalChannelName;

        if (imageChannels == 1)
        {
            // 单通道输入在所有合法 Channel 参数下均分析单通道强度并标记 ChannelsAnalyzed = ["Gray"]。
            plan = new PixelStatisticsChannelPlan(
                PixelStatisticsChannelPlanMode.SingleChannelDirect,
                ComponentIndex: 0,
                SelectedChannel: selectedName,
                ChannelsAnalyzed: ["Gray"],
                AggregationMode: SingleChannelAggregationMode);
            error = string.Empty;
            return true;
        }

        switch (requestedChannel)
        {
            case PixelStatisticsChannel.Gray:
                plan = new PixelStatisticsChannelPlan(
                    PixelStatisticsChannelPlanMode.ConvertColorToGray,
                    ComponentIndex: 0,
                    SelectedChannel: selectedName,
                    ChannelsAnalyzed: ["Gray"],
                    AggregationMode: SingleChannelAggregationMode);
                error = string.Empty;
                return true;

            case PixelStatisticsChannel.B:
                plan = new PixelStatisticsChannelPlan(
                    PixelStatisticsChannelPlanMode.ExtractInterleavedComponent,
                    ComponentIndex: 0,
                    SelectedChannel: selectedName,
                    ChannelsAnalyzed: ["B"],
                    AggregationMode: SingleChannelAggregationMode);
                error = string.Empty;
                return true;

            case PixelStatisticsChannel.G:
                plan = new PixelStatisticsChannelPlan(
                    PixelStatisticsChannelPlanMode.ExtractInterleavedComponent,
                    ComponentIndex: 1,
                    SelectedChannel: selectedName,
                    ChannelsAnalyzed: ["G"],
                    AggregationMode: SingleChannelAggregationMode);
                error = string.Empty;
                return true;

            case PixelStatisticsChannel.R:
                plan = new PixelStatisticsChannelPlan(
                    PixelStatisticsChannelPlanMode.ExtractInterleavedComponent,
                    ComponentIndex: 2,
                    SelectedChannel: selectedName,
                    ChannelsAnalyzed: ["R"],
                    AggregationMode: SingleChannelAggregationMode);
                error = string.Empty;
                return true;

            case PixelStatisticsChannel.All:
                var names = imageChannels == 3
                    ? (string[])ThreeChannelNames.Clone()
                    : (string[])FourChannelNames.Clone();
                plan = new PixelStatisticsChannelPlan(
                    PixelStatisticsChannelPlanMode.FlattenMultiChannel,
                    ComponentIndex: -1,
                    SelectedChannel: selectedName,
                    ChannelsAnalyzed: names,
                    AggregationMode: FlattenedChannelsAggregationMode);
                error = string.Empty;
                return true;

            default:
                error = "Channel must be Gray, R, G, B or All.";
                return false;
        }
    }

    public static int GetElementSizeBytes(PixelStatisticsDepth depth) =>
        depth switch
        {
            PixelStatisticsDepth.Cv8U or PixelStatisticsDepth.Cv8S => 1,
            PixelStatisticsDepth.Cv16U or PixelStatisticsDepth.Cv16S => 2,
            PixelStatisticsDepth.Cv32S or PixelStatisticsDepth.Cv32F => 4,
            PixelStatisticsDepth.Cv64F => 8,
            _ => throw new ArgumentOutOfRangeException(nameof(depth), depth, "Unsupported pixel statistics depth.")
        };

    public static bool TryCompute8BitStatisticsFromHistogram(
        ReadOnlySpan<long> histogram,
        out PixelStatisticsSummary summary,
        out string error)
    {
        summary = PixelStatisticsSummary.Empty;
        if (histogram.Length != 256)
        {
            error = $"8-bit histogram must contain exactly 256 bins (received {histogram.Length}).";
            return false;
        }

        long sampleCount = 0;
        long weightedSum = 0;
        var min = -1;
        var max = -1;

        for (var v = 0; v < 256; v++)
        {
            var count = histogram[v];
            if (count < 0)
            {
                error = $"Histogram bin {v} cannot have a negative count ({count}).";
                return false;
            }

            if (count == 0)
            {
                continue;
            }

            if (min < 0)
            {
                min = v;
            }

            max = v;
            sampleCount = checked(sampleCount + count);
            weightedSum = checked(weightedSum + (count * v));
        }

        if (sampleCount == 0)
        {
            error = string.Empty;
            return true;
        }

        if (sampleCount > int.MaxValue)
        {
            error = $"SampleCount ({sampleCount}) exceeds Int32.MaxValue.";
            return false;
        }

        var sampleCountInt = (int)sampleCount;
        var nonZeroCount = (int)(sampleCount - histogram[0]);

        if (min == max)
        {
            double constantValue = min;
            summary = new PixelStatisticsSummary(
                Mean: constantValue,
                StdDev: 0.0,
                Min: constantValue,
                Max: constantValue,
                Median: constantValue,
                Range: 0.0,
                MedianAbsoluteDeviation: 0.0,
                StdError: 0.0,
                NonZeroCount: nonZeroCount,
                SampleCount: sampleCountInt);
            error = string.Empty;
            return true;
        }

        var mean = (double)weightedSum / sampleCount;

        // 基于 256 桶频数的中心化补偿方差（Chan 残差修正），彻底避免百万像素 sumSquares - N*mean^2 灾难性相消
        var m2 = 0.0;
        var residual = 0.0;
        for (var v = min; v <= max; v++)
        {
            var count = histogram[v];
            if (count == 0)
            {
                continue;
            }

            var diff = v - mean;
            m2 += count * (diff * diff);
            residual += count * diff;
        }

        var correctedM2 = m2 - ((residual * residual) / sampleCount);
        var variance = correctedM2 > 0.0 ? correctedM2 / sampleCount : 0.0;
        var stdDev = Math.Sqrt(variance);

        var (lowerMedianBin, upperMedianBin) = FindHistogramMedianBounds(histogram, sampleCount);
        var twiceMedian = lowerMedianBin + upperMedianBin;
        var median = twiceMedian * 0.5;

        // 2 * |v - median| = |2*v - twiceMedian| 恒为 [0, 510] 精确整数，零浮点舍入偏差
        Span<long> twiceDeviationHistogram = stackalloc long[511];
        for (var v = min; v <= max; v++)
        {
            var count = histogram[v];
            if (count == 0)
            {
                continue;
            }

            var deviationKey = Math.Abs((v * 2) - twiceMedian);
            twiceDeviationHistogram[deviationKey] += count;
        }

        var (lowerMadBin, upperMadBin) = FindHistogramMedianBounds(twiceDeviationHistogram, sampleCount);
        var mad = (lowerMadBin + upperMadBin) * 0.25;
        var stdError = MeasurementStatisticsHelper.ComputeStandardError(stdDev, sampleCountInt);

        summary = new PixelStatisticsSummary(
            Mean: NormalizeZero(mean),
            StdDev: NormalizeZero(stdDev),
            Min: min,
            Max: max,
            Median: NormalizeZero(median),
            Range: max - min,
            MedianAbsoluteDeviation: NormalizeZero(mad),
            StdError: NormalizeZero(stdError),
            NonZeroCount: nonZeroCount,
            SampleCount: sampleCountInt);
        error = string.Empty;
        return true;
    }

    public static bool TryAnalyze8BitSingleChannel(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        out PixelStatisticsSummary summary,
        out string error)
    {
        summary = PixelStatisticsSummary.Empty;
        if (!TryValidateStridedGeometry(roiBytes.Length, width, height, sourceStrideBytes, rowMinBytes: width, hasMask, binaryMaskBytes.Length, maskStrideBytes, out error))
        {
            return false;
        }

        Span<long> histogram = stackalloc long[256];
        if (!hasMask)
        {
            for (var y = 0; y < height; y++)
            {
                var row = roiBytes.Slice(y * sourceStrideBytes, width);
                for (var x = 0; x < width; x++)
                {
                    histogram[row[x]]++;
                }
            }
        }
        else
        {
            for (var y = 0; y < height; y++)
            {
                var row = roiBytes.Slice(y * sourceStrideBytes, width);
                var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                for (var x = 0; x < width; x++)
                {
                    if (maskRow[x] != 0)
                    {
                        histogram[row[x]]++;
                    }
                }
            }
        }

        return TryCompute8BitStatisticsFromHistogram(histogram, out summary, out error);
    }

    public static bool TryAnalyze8BitInterleavedChannel(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        int channels,
        int componentIndex,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        out PixelStatisticsSummary summary,
        out string error)
    {
        summary = PixelStatisticsSummary.Empty;
        if (channels is not (3 or 4) || componentIndex < 0 || componentIndex >= channels)
        {
            error = $"Invalid interleaved channel selection (channels={channels}, componentIndex={componentIndex}).";
            return false;
        }

        var rowMinBytes = checked(width * channels);
        if (!TryValidateStridedGeometry(roiBytes.Length, width, height, sourceStrideBytes, rowMinBytes, hasMask, binaryMaskBytes.Length, maskStrideBytes, out error))
        {
            return false;
        }

        Span<long> histogram = stackalloc long[256];
        if (!hasMask)
        {
            for (var y = 0; y < height; y++)
            {
                var row = roiBytes.Slice(y * sourceStrideBytes, rowMinBytes);
                var offset = componentIndex;
                for (var x = 0; x < width; x++, offset += channels)
                {
                    histogram[row[offset]]++;
                }
            }
        }
        else
        {
            for (var y = 0; y < height; y++)
            {
                var row = roiBytes.Slice(y * sourceStrideBytes, rowMinBytes);
                var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                var offset = componentIndex;
                for (var x = 0; x < width; x++, offset += channels)
                {
                    if (maskRow[x] != 0)
                    {
                        histogram[row[offset]]++;
                    }
                }
            }
        }

        return TryCompute8BitStatisticsFromHistogram(histogram, out summary, out error);
    }

    public static bool TryAnalyze8BitMultiChannelAll(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        int channels,
        string selectedChannel,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        out PixelStatisticsAnalysisResult result,
        out string error)
    {
        result = default;
        if (channels is not (3 or 4))
        {
            error = $"8-bit flattened multi-channel statistics require 3 or 4 channels (received {channels}).";
            return false;
        }

        var rowMinBytes = checked(width * channels);
        if (!TryValidateStridedGeometry(roiBytes.Length, width, height, sourceStrideBytes, rowMinBytes, hasMask, binaryMaskBytes.Length, maskStrideBytes, out error))
        {
            return false;
        }

        Span<long> channelHistograms = stackalloc long[4 * 256];
        var hist0 = channelHistograms.Slice(0, 256);
        var hist1 = channelHistograms.Slice(256, 256);
        var hist2 = channelHistograms.Slice(512, 256);
        var hist3 = channelHistograms.Slice(768, 256);

        if (channels == 3)
        {
            for (var y = 0; y < height; y++)
            {
                var row = roiBytes.Slice(y * sourceStrideBytes, rowMinBytes);
                if (!hasMask)
                {
                    for (var offset = 0; offset < rowMinBytes; offset += 3)
                    {
                        hist0[row[offset]]++;
                        hist1[row[offset + 1]]++;
                        hist2[row[offset + 2]]++;
                    }
                }
                else
                {
                    var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                    for (int x = 0, offset = 0; x < width; x++, offset += 3)
                    {
                        if (maskRow[x] == 0)
                        {
                            continue;
                        }

                        hist0[row[offset]]++;
                        hist1[row[offset + 1]]++;
                        hist2[row[offset + 2]]++;
                    }
                }
            }
        }
        else
        {
            for (var y = 0; y < height; y++)
            {
                var row = roiBytes.Slice(y * sourceStrideBytes, rowMinBytes);
                if (!hasMask)
                {
                    for (var offset = 0; offset < rowMinBytes; offset += 4)
                    {
                        hist0[row[offset]]++;
                        hist1[row[offset + 1]]++;
                        hist2[row[offset + 2]]++;
                        hist3[row[offset + 3]]++;
                    }
                }
                else
                {
                    var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                    for (int x = 0, offset = 0; x < width; x++, offset += 4)
                    {
                        if (maskRow[x] == 0)
                        {
                            continue;
                        }

                        hist0[row[offset]]++;
                        hist1[row[offset + 1]]++;
                        hist2[row[offset + 2]]++;
                        hist3[row[offset + 3]]++;
                    }
                }
            }
        }

        Span<long> aggregateHistogram = stackalloc long[256];
        for (var v = 0; v < 256; v++)
        {
            aggregateHistogram[v] = hist0[v] + hist1[v] + hist2[v] + (channels == 4 ? hist3[v] : 0L);
        }

        if (!TryCompute8BitStatisticsFromHistogram(aggregateHistogram, out var aggregateSummary, out error))
        {
            return false;
        }

        var channelNames = channels == 3
            ? (string[])ThreeChannelNames.Clone()
            : (string[])FourChannelNames.Clone();
        var perChannel = new PixelStatisticsChannelEntry[channels];

        for (var c = 0; c < channels; c++)
        {
            var slice = channelHistograms.Slice(c * 256, 256);
            if (!TryCompute8BitStatisticsFromHistogram(slice, out var chSummary, out error))
            {
                return false;
            }

            perChannel[c] = new PixelStatisticsChannelEntry(channelNames[c], chSummary);
        }

        result = new PixelStatisticsAnalysisResult(
            Aggregate: aggregateSummary,
            SelectedChannel: selectedChannel,
            ChannelsAnalyzed: channelNames,
            AggregationMode: FlattenedChannelsAggregationMode,
            PerChannelStats: perChannel);
        error = string.Empty;
        return true;
    }

    public static bool TryComputeStatistics(
        ReadOnlySpan<double> samples,
        out PixelStatisticsSummary summary,
        out string error)
    {
        if (samples.IsEmpty)
        {
            summary = PixelStatisticsSummary.Empty;
            error = string.Empty;
            return true;
        }

        var rented = ArrayPool<double>.Shared.Rent(samples.Length);
        try
        {
            var work = rented.AsSpan(0, samples.Length);
            samples.CopyTo(work);
            return TryComputeSampleStatisticsInPlace(work, out summary, out error);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// 原地计算任意双精度有限样本集的精确统计指标（会重排并覆写 <paramref name="samples"/> 用于中位数与 MAD 快速选择）。
    /// 采用两遍 Neumaier 补偿中心化方差（附 Chan 残差修正）消除高均值低方差灾难性相消，并对任何 NaN / ±Infinity 前置失败关闭。
    /// </summary>
    public static bool TryComputeSampleStatisticsInPlace(
        Span<double> samples,
        out PixelStatisticsSummary summary,
        out string error)
    {
        var count = samples.Length;
        if (count == 0)
        {
            summary = PixelStatisticsSummary.Empty;
            error = string.Empty;
            return true;
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var sum = 0.0;
        var sumComp = 0.0;
        var nonZeroCount = 0;

        for (var i = 0; i < count; i++)
        {
            var v = samples[i];
            if (!double.IsFinite(v))
            {
                summary = default;
                error = "IMAGE_NONFINITE_INPUT: Input floating-point image contains NaN or Infinity values.";
                return false;
            }

            if (v < min)
            {
                min = v;
            }

            if (v > max)
            {
                max = v;
            }

            if (v != 0.0)
            {
                nonZeroCount++;
            }

            NeumaierAdd(ref sum, ref sumComp, v);
        }

        if (min == max)
        {
            var constant = NormalizeZero(min);
            summary = new PixelStatisticsSummary(
                Mean: constant,
                StdDev: 0.0,
                Min: constant,
                Max: constant,
                Median: constant,
                Range: 0.0,
                MedianAbsoluteDeviation: 0.0,
                StdError: 0.0,
                NonZeroCount: nonZeroCount,
                SampleCount: count);
            error = string.Empty;
            return true;
        }

        var totalSum = sum + sumComp;
        double mean;
        if (double.IsFinite(totalSum))
        {
            mean = totalSum / count;
        }
        else
        {
            var scaledSum = 0.0;
            var scaledComp = 0.0;
            for (var i = 0; i < count; i++)
            {
                NeumaierAdd(ref scaledSum, ref scaledComp, samples[i] / count);
            }

            mean = scaledSum + scaledComp;
        }

        var m2 = 0.0;
        var m2Comp = 0.0;
        var residual = 0.0;
        var residualComp = 0.0;

        for (var i = 0; i < count; i++)
        {
            var diff = samples[i] - mean;
            NeumaierAdd(ref residual, ref residualComp, diff);
            NeumaierAdd(ref m2, ref m2Comp, diff * diff);
        }

        var totalM2 = m2 + m2Comp;
        var totalResidual = residual + residualComp;

        double stdDev;
        if (double.IsFinite(totalM2) && totalM2 > 0.0 && double.IsFinite(totalResidual * totalResidual))
        {
            mean += totalResidual / count;
            var correctedM2 = totalM2 - ((totalResidual * totalResidual) / count);
            var variance = correctedM2 > 0.0 ? correctedM2 / count : 0.0;
            stdDev = Math.Sqrt(variance);
        }
        else
        {
            // 极端接近 double.MaxValue（平方上溢）或极小次正规尺度（平方下溢为 0）样本的缩放防溢出/下溢回退
            var scale = Math.Max(Math.Abs(min), Math.Abs(max));
            var scaledMean = mean / scale;
            var sM2 = 0.0;
            var sM2Comp = 0.0;
            var sRes = 0.0;
            var sResComp = 0.0;

            for (var i = 0; i < count; i++)
            {
                var diffScaled = (samples[i] / scale) - scaledMean;
                NeumaierAdd(ref sRes, ref sResComp, diffScaled);
                NeumaierAdd(ref sM2, ref sM2Comp, diffScaled * diffScaled);
            }

            var totalSM2 = sM2 + sM2Comp;
            var totalSRes = sRes + sResComp;
            var refinedMean = mean + ((totalSRes / count) * scale);
            if (double.IsFinite(refinedMean))
            {
                mean = refinedMean;
            }

            var correctedSM2 = totalSM2 - ((totalSRes * totalSRes) / count);
            var scaledVariance = correctedSM2 > 0.0 ? Math.Min(correctedSM2 / count, 1.0) : 0.0;
            stdDev = Math.Sqrt(scaledVariance) * scale;
        }

        var median = ComputeMedianInPlace(samples);
        for (var i = 0; i < count; i++)
        {
            var deviation = Math.Abs(samples[i] - median);
            samples[i] = double.IsFinite(deviation) ? deviation : double.MaxValue;
        }

        var mad = ComputeMedianInPlace(samples);
        var stdError = MeasurementStatisticsHelper.ComputeStandardError(stdDev, count);
        var rawRange = max - min;
        var range = double.IsFinite(rawRange) ? NormalizeZero(rawRange) : double.MaxValue;

        summary = new PixelStatisticsSummary(
            Mean: NormalizeZero(mean),
            StdDev: NormalizeZero(stdDev),
            Min: NormalizeZero(min),
            Max: NormalizeZero(max),
            Median: NormalizeZero(median),
            Range: range,
            MedianAbsoluteDeviation: NormalizeZero(mad),
            StdError: NormalizeZero(stdError),
            NonZeroCount: nonZeroCount,
            SampleCount: count);
        error = string.Empty;
        return true;
    }

    public static bool TryAnalyzeSingleChannelBuffer(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        PixelStatisticsDepth depth,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        out PixelStatisticsSummary summary,
        out string error)
    {
        if (depth == PixelStatisticsDepth.Cv8U)
        {
            return TryAnalyze8BitSingleChannel(
                roiBytes,
                width,
                height,
                sourceStrideBytes,
                hasMask,
                binaryMaskBytes,
                maskStrideBytes,
                out summary,
                out error);
        }

        summary = PixelStatisticsSummary.Empty;
        var elemSize = GetElementSizeBytes(depth);
        var rowMinBytes = checked(width * elemSize);
        if (!TryValidateStridedGeometry(roiBytes.Length, width, height, sourceStrideBytes, rowMinBytes, hasMask, binaryMaskBytes.Length, maskStrideBytes, out error))
        {
            return false;
        }

        var maxSamples = checked(width * height);
        var rented = ArrayPool<double>.Shared.Rent(maxSamples);
        try
        {
            if (!TryExtractSingleChannelSamples(
                    roiBytes,
                    width,
                    height,
                    sourceStrideBytes,
                    depth,
                    hasMask,
                    binaryMaskBytes,
                    maskStrideBytes,
                    rented,
                    out var count,
                    out error))
            {
                return false;
            }

            return TryComputeSampleStatisticsInPlace(rented.AsSpan(0, count), out summary, out error);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rented);
        }
    }

    public static bool TryAnalyzeInterleavedChannelBuffer(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        PixelStatisticsDepth depth,
        int channels,
        int componentIndex,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        out PixelStatisticsSummary summary,
        out string error)
    {
        if (depth == PixelStatisticsDepth.Cv8U)
        {
            return TryAnalyze8BitInterleavedChannel(
                roiBytes,
                width,
                height,
                sourceStrideBytes,
                channels,
                componentIndex,
                hasMask,
                binaryMaskBytes,
                maskStrideBytes,
                out summary,
                out error);
        }

        summary = PixelStatisticsSummary.Empty;
        if (channels is not (3 or 4) || componentIndex < 0 || componentIndex >= channels)
        {
            error = $"Invalid interleaved channel selection (channels={channels}, componentIndex={componentIndex}).";
            return false;
        }

        if (depth is not (PixelStatisticsDepth.Cv16U or PixelStatisticsDepth.Cv32F))
        {
            error = $"Multi-channel interleaved statistics do not support depth {depth}.";
            return false;
        }

        var elemSize = GetElementSizeBytes(depth);
        var rowMinBytes = checked(width * channels * elemSize);
        if (!TryValidateStridedGeometry(roiBytes.Length, width, height, sourceStrideBytes, rowMinBytes, hasMask, binaryMaskBytes.Length, maskStrideBytes, out error))
        {
            return false;
        }

        var maxSamples = checked(width * height);
        var rented = ArrayPool<double>.Shared.Rent(maxSamples);
        try
        {
            var count = 0;
            if (depth == PixelStatisticsDepth.Cv16U)
            {
                var rowElements = width * channels;
                for (var y = 0; y < height; y++)
                {
                    var typedRow = MemoryMarshal.Cast<byte, ushort>(roiBytes.Slice(y * sourceStrideBytes, rowMinBytes));
                    if (!hasMask)
                    {
                        for (var offset = componentIndex; offset < rowElements; offset += channels)
                        {
                            rented[count++] = typedRow[offset];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (int x = 0, offset = componentIndex; x < width; x++, offset += channels)
                        {
                            if (maskRow[x] != 0)
                            {
                                rented[count++] = typedRow[offset];
                            }
                        }
                    }
                }
            }
            else
            {
                var rowElements = width * channels;
                for (var y = 0; y < height; y++)
                {
                    var typedRow = MemoryMarshal.Cast<byte, float>(roiBytes.Slice(y * sourceStrideBytes, rowMinBytes));
                    for (var idx = 0; idx < rowElements; idx++)
                    {
                        if (!float.IsFinite(typedRow[idx]))
                        {
                            error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
                            return false;
                        }
                    }

                    if (!hasMask)
                    {
                        for (var offset = componentIndex; offset < rowElements; offset += channels)
                        {
                            rented[count++] = typedRow[offset];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (int x = 0, offset = componentIndex; x < width; x++, offset += channels)
                        {
                            if (maskRow[x] != 0)
                            {
                                rented[count++] = typedRow[offset];
                            }
                        }
                    }
                }
            }

            return TryComputeSampleStatisticsInPlace(rented.AsSpan(0, count), out summary, out error);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rented);
        }
    }

    public static bool TryAnalyzeMultiChannelAllBuffer(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        PixelStatisticsDepth depth,
        int channels,
        string selectedChannel,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        out PixelStatisticsAnalysisResult result,
        out string error)
    {
        if (depth == PixelStatisticsDepth.Cv8U)
        {
            return TryAnalyze8BitMultiChannelAll(
                roiBytes,
                width,
                height,
                sourceStrideBytes,
                channels,
                selectedChannel,
                hasMask,
                binaryMaskBytes,
                maskStrideBytes,
                out result,
                out error);
        }

        result = default;
        if (channels is not (3 or 4))
        {
            error = $"Flattened multi-channel statistics require 3 or 4 channels (received {channels}).";
            return false;
        }

        if (depth is not (PixelStatisticsDepth.Cv16U or PixelStatisticsDepth.Cv32F))
        {
            error = $"Multi-channel flattened statistics do not support depth {depth}.";
            return false;
        }

        var elemSize = GetElementSizeBytes(depth);
        var rowMinBytes = checked(width * channels * elemSize);
        if (!TryValidateStridedGeometry(roiBytes.Length, width, height, sourceStrideBytes, rowMinBytes, hasMask, binaryMaskBytes.Length, maskStrideBytes, out error))
        {
            return false;
        }

        var maxChannelSamples = checked(width * height);
        var aggregateCapacityLong = (long)maxChannelSamples * channels;
        if (aggregateCapacityLong > Array.MaxLength)
        {
            error = $"Flattened sample count ({aggregateCapacityLong}) exceeds maximum supported array capacity.";
            return false;
        }

        var aggregateCapacity = (int)aggregateCapacityLong;
        var aggregateBuffer = ArrayPool<double>.Shared.Rent(aggregateCapacity);
        var channelBuffer = ArrayPool<double>.Shared.Rent(maxChannelSamples);
        try
        {
            if (depth == PixelStatisticsDepth.Cv32F)
            {
                var rowElements = width * channels;
                for (var y = 0; y < height; y++)
                {
                    var typedRow = MemoryMarshal.Cast<byte, float>(roiBytes.Slice(y * sourceStrideBytes, rowMinBytes));
                    for (var idx = 0; idx < rowElements; idx++)
                    {
                        if (!float.IsFinite(typedRow[idx]))
                        {
                            error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
                            return false;
                        }
                    }
                }
            }

            var channelNames = channels == 3
                ? (string[])ThreeChannelNames.Clone()
                : (string[])FourChannelNames.Clone();
            var perChannel = new PixelStatisticsChannelEntry[channels];
            var aggregateCount = 0;

            for (var c = 0; c < channels; c++)
            {
                var channelCount = 0;
                var rowElements = width * channels;

                if (depth == PixelStatisticsDepth.Cv16U)
                {
                    for (var y = 0; y < height; y++)
                    {
                        var typedRow = MemoryMarshal.Cast<byte, ushort>(roiBytes.Slice(y * sourceStrideBytes, rowMinBytes));
                        if (!hasMask)
                        {
                            for (var offset = c; offset < rowElements; offset += channels)
                            {
                                var val = (double)typedRow[offset];
                                channelBuffer[channelCount++] = val;
                                aggregateBuffer[aggregateCount++] = val;
                            }
                        }
                        else
                        {
                            var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                            for (int x = 0, offset = c; x < width; x++, offset += channels)
                            {
                                if (maskRow[x] == 0)
                                {
                                    continue;
                                }

                                var val = (double)typedRow[offset];
                                channelBuffer[channelCount++] = val;
                                aggregateBuffer[aggregateCount++] = val;
                            }
                        }
                    }
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        var typedRow = MemoryMarshal.Cast<byte, float>(roiBytes.Slice(y * sourceStrideBytes, rowMinBytes));
                        if (!hasMask)
                        {
                            for (var offset = c; offset < rowElements; offset += channels)
                            {
                                var val = (double)typedRow[offset];
                                channelBuffer[channelCount++] = val;
                                aggregateBuffer[aggregateCount++] = val;
                            }
                        }
                        else
                        {
                            var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                            for (int x = 0, offset = c; x < width; x++, offset += channels)
                            {
                                if (maskRow[x] == 0)
                                {
                                    continue;
                                }

                                var val = (double)typedRow[offset];
                                channelBuffer[channelCount++] = val;
                                aggregateBuffer[aggregateCount++] = val;
                            }
                        }
                    }
                }

                if (!TryComputeSampleStatisticsInPlace(channelBuffer.AsSpan(0, channelCount), out var chSummary, out error))
                {
                    return false;
                }

                perChannel[c] = new PixelStatisticsChannelEntry(channelNames[c], chSummary);
            }

            if (!TryComputeSampleStatisticsInPlace(aggregateBuffer.AsSpan(0, aggregateCount), out var aggregateSummary, out error))
            {
                return false;
            }

            result = new PixelStatisticsAnalysisResult(
                Aggregate: aggregateSummary,
                SelectedChannel: selectedChannel,
                ChannelsAnalyzed: channelNames,
                AggregationMode: FlattenedChannelsAggregationMode,
                PerChannelStats: perChannel);
            error = string.Empty;
            return true;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(channelBuffer);
            ArrayPool<double>.Shared.Return(aggregateBuffer);
        }
    }

    public static PixelStatisticsAnalysisResult BuildSingleChannelResult(
        PixelStatisticsSummary summary,
        in PixelStatisticsChannelPlan plan)
    {
        var channelNames = plan.ChannelsAnalyzed.Length switch
        {
            1 when plan.ChannelsAnalyzed[0] == "Gray" => (string[])SingleGrayChannelNames.Clone(),
            1 when plan.ChannelsAnalyzed[0] == "B" => (string[])SingleBlueChannelNames.Clone(),
            1 when plan.ChannelsAnalyzed[0] == "G" => (string[])SingleGreenChannelNames.Clone(),
            1 when plan.ChannelsAnalyzed[0] == "R" => (string[])SingleRedChannelNames.Clone(),
            _ => plan.ChannelsAnalyzed.ToArray()
        };

        return new PixelStatisticsAnalysisResult(
            Aggregate: summary,
            SelectedChannel: plan.SelectedChannel,
            ChannelsAnalyzed: channelNames,
            AggregationMode: SingleChannelAggregationMode,
            PerChannelStats: null);
    }

    public static Dictionary<string, object> CreateOutputDictionary(in PixelStatisticsAnalysisResult analysis)
    {
        var output = CreateStatisticsDictionary(analysis.Aggregate);
        output["SelectedChannel"] = analysis.SelectedChannel;
        output["ChannelsAnalyzed"] = analysis.ChannelsAnalyzed;
        output["AggregationMode"] = analysis.AggregationMode;

        if (analysis.PerChannelStats is { Count: > 1 })
        {
            var channelStats = new Dictionary<string, object>(analysis.PerChannelStats.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < analysis.PerChannelStats.Count; i++)
            {
                var entry = analysis.PerChannelStats[i];
                channelStats[entry.Name] = CreateStatisticsDictionary(entry.Summary);
            }

            output["ChannelStats"] = channelStats;
        }

        output["StatusCode"] = "OK";
        output["StatusMessage"] = "Success";
        output["Confidence"] = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(analysis.Aggregate.StdError);
        output["UncertaintyPx"] = analysis.Aggregate.StdError;
        return output;
    }

    public static Dictionary<string, object> CreateStatisticsDictionary(in PixelStatisticsSummary stats)
    {
        return new Dictionary<string, object>
        {
            { "Mean", stats.Mean },
            { "StdDev", stats.StdDev },
            { "Min", stats.Min },
            { "Max", stats.Max },
            { "Median", stats.Median },
            { "Range", stats.Range },
            { "MedianAbsoluteDeviation", stats.MedianAbsoluteDeviation },
            { "StdError", stats.StdError },
            { "NonZeroCount", stats.NonZeroCount },
            { "SampleCount", stats.SampleCount }
        };
    }

    /// <summary>
    /// 纯托管二值化掩码辅助（与 OpenCV BGR2GRAY/BGRA2GRAY + Threshold(>1 -> 255) 语义对齐，供纯托管测试与无 OpenCV 场景复用）。
    /// </summary>
    public static bool TryBuildBinaryRoiMask8U(
        ReadOnlySpan<byte> maskBytes,
        int maskWidth,
        int maskHeight,
        int maskChannels,
        int maskStrideBytes,
        int imageWidth,
        int imageHeight,
        PixelStatisticsRoi resolvedRoi,
        Span<byte> destinationBinaryMask,
        out string error)
    {
        if (!TryValidateMaskLayout(DepthCv8U, maskChannels, out error))
        {
            return false;
        }

        if (!TryResolveMaskCrop(maskWidth, maskHeight, imageWidth, imageHeight, resolvedRoi, out var maskCrop, out error))
        {
            return false;
        }

        var rowMinBytes = checked(maskWidth * maskChannels);
        if (!TryValidateStridedGeometry(maskBytes.Length, maskWidth, maskHeight, maskStrideBytes, rowMinBytes, hasMask: false, 0, 0, out error))
        {
            return false;
        }

        var requiredLength = checked(resolvedRoi.Width * resolvedRoi.Height);
        if (destinationBinaryMask.Length < requiredLength)
        {
            error = $"Destination binary mask buffer is too small (need {requiredLength}, got {destinationBinaryMask.Length}).";
            return false;
        }

        for (var y = 0; y < resolvedRoi.Height; y++)
        {
            var srcRow = maskBytes.Slice((maskCrop.Y + y) * maskStrideBytes, rowMinBytes);
            var dstRow = destinationBinaryMask.Slice(y * resolvedRoi.Width, resolvedRoi.Width);

            if (maskChannels == 1)
            {
                for (var x = 0; x < resolvedRoi.Width; x++)
                {
                    dstRow[x] = srcRow[maskCrop.X + x] > 1 ? (byte)255 : (byte)0;
                }
            }
            else
            {
                for (var x = 0; x < resolvedRoi.Width; x++)
                {
                    var offset = (maskCrop.X + x) * maskChannels;
                    var b = srcRow[offset];
                    var g = srcRow[offset + 1];
                    var r = srcRow[offset + 2];
                    var gray = (byte)(((1868 * b) + (9617 * g) + (4899 * r) + 8192) >> 14);
                    dstRow[x] = gray > 1 ? (byte)255 : (byte)0;
                }
            }
        }

        error = string.Empty;
        return true;
    }

    public static double ComputeMedianInPlace(Span<double> values)
    {
        var count = values.Length;
        if (count == 0)
        {
            return 0.0;
        }

        var lowerIndex = (count - 1) / 2;
        var upperIndex = count / 2;
        var lower = SelectKth(values, lowerIndex);
        if (lowerIndex == upperIndex)
        {
            return lower;
        }

        // SelectKth 保证所有下标 > lowerIndex 的元素均 >= values[lowerIndex]，
        // 因此第 upperIndex (= lowerIndex + 1) 小元素即右半区间最小值，单遍 O(N) 顺序扫描即可求得。
        var upper = values[upperIndex];
        for (var i = upperIndex + 1; i < count; i++)
        {
            if (values[i] < upper)
            {
                upper = values[i];
            }
        }

        return ComputeMidpoint(lower, upper);
    }

    private static double ComputeMidpoint(double lower, double upper)
    {
        if (lower == upper)
        {
            return lower;
        }

        // 异号区间（lower < 0 <= upper）：lower + upper 严格落在 [lower, upper] 内绝不上溢且无次正规半步截断；
        // 同号区间：upper - lower 幅值不超过 max(|lower|, |upper|) 绝不上溢。
        return (lower < 0.0) != (upper < 0.0)
            ? (lower + upper) * 0.5
            : lower + ((upper - lower) * 0.5);
    }

    /// <summary>
    /// 原地三路分区快速选择（Dutch National Flag Quickselect）：
    /// 小区间切换插入排序，中等区间采用 Median-of-Three，大区间采用 Tukey Ninther 九点中值枢轴防止恶意序列退化为 O(N^2)。
    /// </summary>
    public static double SelectKth(Span<double> values, int k)
    {
        if ((uint)k >= (uint)values.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(k), k, $"Order statistic index k must be within [0, {values.Length - 1}].");
        }

        var left = 0;
        var right = values.Length - 1;

        while (true)
        {
            var spanLen = right - left;
            if (spanLen <= InsertionSortThreshold)
            {
                InsertionSort(values.Slice(left, spanLen + 1));
                return values[k];
            }

            var pivotIndex = ChoosePivotIndex(values, left, right);
            var pivot = values[pivotIndex];
            var (equalStart, equalEnd) = PartitionThreeWay(values, left, right, pivot);

            if (k < equalStart)
            {
                right = equalStart - 1;
            }
            else if (k > equalEnd)
            {
                left = equalEnd + 1;
            }
            else
            {
                return values[k];
            }
        }
    }

    private static int ChoosePivotIndex(ReadOnlySpan<double> values, int left, int right)
    {
        var length = right - left + 1;
        var mid = left + ((right - left) >> 1);
        if (length <= NintherThreshold)
        {
            return MedianOfThreeIndex(values, left, mid, right);
        }

        var step = length >> 3;
        var m1 = MedianOfThreeIndex(values, left, left + step, left + (step * 2));
        var m2 = MedianOfThreeIndex(values, mid - step, mid, mid + step);
        var m3 = MedianOfThreeIndex(values, right - (step * 2), right - step, right);
        return MedianOfThreeIndex(values, m1, m2, m3);
    }

    private static int MedianOfThreeIndex(ReadOnlySpan<double> values, int a, int b, int c)
    {
        var va = values[a];
        var vb = values[b];
        var vc = values[c];

        if (va < vb)
        {
            if (vb < vc)
            {
                return b;
            }

            return va < vc ? c : a;
        }

        if (va < vc)
        {
            return a;
        }

        return vb < vc ? c : b;
    }

    private static (int EqualStart, int EqualEnd) PartitionThreeWay(
        Span<double> values,
        int left,
        int right,
        double pivot)
    {
        var equalStart = left;
        var current = left;
        var equalEnd = right;

        while (current <= equalEnd)
        {
            var val = values[current];
            if (val < pivot)
            {
                (values[equalStart], values[current]) = (values[current], values[equalStart]);
                equalStart++;
                current++;
            }
            else if (val > pivot)
            {
                (values[current], values[equalEnd]) = (values[equalEnd], values[current]);
                equalEnd--;
            }
            else
            {
                current++;
            }
        }

        return (equalStart, equalEnd);
    }

    private static void InsertionSort(Span<double> slice)
    {
        for (var i = 1; i < slice.Length; i++)
        {
            var key = slice[i];
            var j = i - 1;
            while (j >= 0 && slice[j] > key)
            {
                slice[j + 1] = slice[j];
                j--;
            }

            slice[j + 1] = key;
        }
    }

    private static bool TryExtractSingleChannelSamples(
        ReadOnlySpan<byte> roiBytes,
        int width,
        int height,
        int sourceStrideBytes,
        PixelStatisticsDepth depth,
        bool hasMask,
        ReadOnlySpan<byte> binaryMaskBytes,
        int maskStrideBytes,
        double[] destination,
        out int count,
        out string error)
    {
        count = 0;
        error = string.Empty;

        switch (depth)
        {
            case PixelStatisticsDepth.Cv8U:
                for (var y = 0; y < height; y++)
                {
                    var row = roiBytes.Slice(y * sourceStrideBytes, width);
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            destination[count++] = row[x];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            if (maskRow[x] != 0)
                            {
                                destination[count++] = row[x];
                            }
                        }
                    }
                }
                return true;

            case PixelStatisticsDepth.Cv8S:
                for (var y = 0; y < height; y++)
                {
                    var row = MemoryMarshal.Cast<byte, sbyte>(roiBytes.Slice(y * sourceStrideBytes, width));
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            destination[count++] = row[x];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            if (maskRow[x] != 0)
                            {
                                destination[count++] = row[x];
                            }
                        }
                    }
                }
                return true;

            case PixelStatisticsDepth.Cv16U:
                for (var y = 0; y < height; y++)
                {
                    var row = MemoryMarshal.Cast<byte, ushort>(roiBytes.Slice(y * sourceStrideBytes, width * sizeof(ushort)));
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            destination[count++] = row[x];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            if (maskRow[x] != 0)
                            {
                                destination[count++] = row[x];
                            }
                        }
                    }
                }
                return true;

            case PixelStatisticsDepth.Cv16S:
                for (var y = 0; y < height; y++)
                {
                    var row = MemoryMarshal.Cast<byte, short>(roiBytes.Slice(y * sourceStrideBytes, width * sizeof(short)));
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            destination[count++] = row[x];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            if (maskRow[x] != 0)
                            {
                                destination[count++] = row[x];
                            }
                        }
                    }
                }
                return true;

            case PixelStatisticsDepth.Cv32S:
                for (var y = 0; y < height; y++)
                {
                    var row = MemoryMarshal.Cast<byte, int>(roiBytes.Slice(y * sourceStrideBytes, width * sizeof(int)));
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            destination[count++] = row[x];
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            if (maskRow[x] != 0)
                            {
                                destination[count++] = row[x];
                            }
                        }
                    }
                }
                return true;

            case PixelStatisticsDepth.Cv32F:
                for (var y = 0; y < height; y++)
                {
                    var row = MemoryMarshal.Cast<byte, float>(roiBytes.Slice(y * sourceStrideBytes, width * sizeof(float)));
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            var v = row[x];
                            if (!float.IsFinite(v))
                            {
                                error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
                                return false;
                            }

                            destination[count++] = v;
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            var v = row[x];
                            if (!float.IsFinite(v))
                            {
                                error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
                                return false;
                            }

                            if (maskRow[x] != 0)
                            {
                                destination[count++] = v;
                            }
                        }
                    }
                }
                return true;

            case PixelStatisticsDepth.Cv64F:
                for (var y = 0; y < height; y++)
                {
                    var row = MemoryMarshal.Cast<byte, double>(roiBytes.Slice(y * sourceStrideBytes, width * sizeof(double)));
                    if (!hasMask)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            var v = row[x];
                            if (!double.IsFinite(v))
                            {
                                error = "IMAGE_NONFINITE_INPUT: Input CV_64F image contains NaN or Infinity values.";
                                return false;
                            }

                            destination[count++] = v;
                        }
                    }
                    else
                    {
                        var maskRow = binaryMaskBytes.Slice(y * maskStrideBytes, width);
                        for (var x = 0; x < width; x++)
                        {
                            var v = row[x];
                            if (!double.IsFinite(v))
                            {
                                error = "IMAGE_NONFINITE_INPUT: Input CV_64F image contains NaN or Infinity values.";
                                return false;
                            }

                            if (maskRow[x] != 0)
                            {
                                destination[count++] = v;
                            }
                        }
                    }
                }
                return true;

            default:
                error = $"Unsupported image depth for pixel statistics: {depth}.";
                return false;
        }
    }

    private static bool TryValidateStridedGeometry(
        int sourceBufferLength,
        int width,
        int height,
        int sourceStrideBytes,
        int rowMinBytes,
        bool hasMask,
        int maskBufferLength,
        int maskStrideBytes,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = $"ROI dimensions ({width}x{height}) must be positive.";
            return false;
        }

        if (sourceStrideBytes < rowMinBytes)
        {
            error = $"Source stride ({sourceStrideBytes}) cannot be smaller than row byte width ({rowMinBytes}).";
            return false;
        }

        var requiredSourceLength = ((long)(height - 1) * sourceStrideBytes) + rowMinBytes;
        if (sourceBufferLength < requiredSourceLength)
        {
            error = $"Source buffer length ({sourceBufferLength}) is smaller than required ({requiredSourceLength}).";
            return false;
        }

        if (hasMask)
        {
            if (maskStrideBytes < width)
            {
                error = $"Mask stride ({maskStrideBytes}) cannot be smaller than ROI width ({width}).";
                return false;
            }

            var requiredMaskLength = ((long)(height - 1) * maskStrideBytes) + width;
            if (maskBufferLength < requiredMaskLength)
            {
                error = $"Mask buffer length ({maskBufferLength}) is smaller than required ({requiredMaskLength}).";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static (int LowerBin, int UpperBin) FindHistogramMedianBounds(
        ReadOnlySpan<long> histogram,
        long sampleCount)
    {
        var lowerTarget = (sampleCount - 1) / 2;
        var upperTarget = sampleCount / 2;
        var seen = 0L;
        var lower = -1;
        var upper = -1;

        for (var i = 0; i < histogram.Length; i++)
        {
            seen += histogram[i];
            if (lower < 0 && seen > lowerTarget)
            {
                lower = i;
            }

            if (seen > upperTarget)
            {
                upper = i;
                break;
            }
        }

        var resolvedLower = lower >= 0 ? lower : 0;
        var resolvedUpper = upper >= 0 ? upper : resolvedLower;
        return (resolvedLower, resolvedUpper);
    }

    private static void NeumaierAdd(ref double sum, ref double compensation, double value)
    {
        var t = sum + value;
        if (Math.Abs(sum) >= Math.Abs(value))
        {
            compensation += (sum - t) + value;
        }
        else
        {
            compensation += (value - t) + sum;
        }

        sum = t;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool TryReadStrictNonNegativeIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        var raw = FindRawParameterValue(@operator, paramName, out var found);
        if (!found || raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        if (!TryParseStrictNonNegativeInt(raw, out value))
        {
            error = $"Parameter '{paramName}' must be a finite integer >= 0.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName, out bool found)
    {
        for (var i = 0; i < @operator.Parameters.Count; i++)
        {
            var param = @operator.Parameters[i];
            if (param != null && param.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                return param.Value;
            }
        }

        found = false;
        return null;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            result = default;
            return false;
        }

        return int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryConvertExactIntegralDecimal(decimal candidate, out int result)
    {
        if (candidate == decimal.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }
}
