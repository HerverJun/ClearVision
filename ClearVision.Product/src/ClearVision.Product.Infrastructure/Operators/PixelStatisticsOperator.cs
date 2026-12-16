// PixelStatisticsOperator.cs
// 像素统计算子
// 统计图像像素均值、方差与分位数指标
// 作者：蘅芜君
using System.Buffers;
using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "像素统计",
    Description = "计算 ROI 或掩码区域内的像素级统计信息。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "pixel-stats",
    Keywords = new[] { "pixel statistics", "mean", "stddev", "min max", "non-zero" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "全位深掩码像素统计与8位直方图/三路快选稳健分位数计算",
    CoreApi = "MeasurementRoiHelper.ResolveRoi -> ResolveMask -> Compute8BitStatistics(256桶直方图O(N)精确中位数与MAD) / SelectKth(ArrayPool三路分区快速选择)",
    ImplementationStrategy = "裁剪目标 ROI 并对齐可选掩码：针对最常见的 8 位单通道及 3/4 通道 All 模式开辟 256 桶直方图快速通道，单遍指针遍历同步完成均值、方差、极值、精确中位数及 0.5 步长 MAD 计算；针对 16 位/32 位整型与浮点高深位图像，通过 ArrayPool 租借双精度缓冲并采用原地三路分区快速选择（Quickselect）求解精确中位数与 MAD。",
    TimeComplexity = "8 位图像为严格线性 O(N)；高深位/浮点图像平均线性 O(N)（N 为有效样本数）",
    TypicalLatency = "1080p 8 位图像直方图快径约 1~4 ms；浮点或 16 位图像快选路径约 5~15 ms",
    SpaceComplexity = "8 位快径为 O(1)（固定 256/511 整型桶）；高深位路径通过 ArrayPool 租借 O(N) 临时数组",
    SuitableUseCases = new[] { "结合任意掩码或矩形 ROI 的高深位/8 位图像亮度均值、对比度标准差、极值动态范围及非零像素计数测量。", "存在离群坏点或局部反光干扰时利用中位数（Median）与中位绝对偏差（MAD）进行稳健背景强度估计。" },
    UnsuitableUseCases = new[] { "需要获取多峰分布峰值、双峰谷底阈值或可视化频率分布曲线图的场景（应改用 HistogramAnalysis 算子）。" },
    KnownLimitations = new[] { "掩码二值化内部采用阈值 > 1（Cv2.Threshold 阈值为 1），因此灰度值恰为 1 的掩码像素会被归为背景（建议使用 0/255 标准二值掩码）。", "单通道模式下仅输出顶层聚合统计字段，ChannelStats 分通道字典仅在多通道 All 模式下生成。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(PixelStatisticsImageContractProvider))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待计算像素级统计量的输入图像（支持 8U/8S/16U/16S/32S/32F/64F 位深及单通道或多通道图像）。")]
[InputPort("Mask", "统计掩码", PortDataType.Image, IsRequired = false, Description = "可选二值或灰度掩码图像（尺寸须等于原图或裁剪后 ROI 尺寸，仅统计掩码像素值 > 1 的非零前景区域）。")]
[OutputPort("Mean", "Mean", PortDataType.Float, Description = "有效样本像素的算术平均强度值。")]
[OutputPort("StdDev", "标准差", PortDataType.Float, Description = "有效样本像素的总体标准差，表征强度波动与局部对比度幅度。")]
[OutputPort("Min", "最小值", PortDataType.Float, Description = "有效样本像素中的最小强度值（无有效样本时为 0）。")]
[OutputPort("Max", "最大值", PortDataType.Float, Description = "有效样本像素中的最大强度值（无有效样本时为 0）。")]
[OutputPort("Median", "Median", PortDataType.Float, Description = "有效样本像素排序后的 50% 分位中位数强度（抗极端噪点干扰的稳健中心趋势指标）。")]
[OutputPort("Range", "极差", PortDataType.Float, Description = "有效样本像素最大强度与最小强度之差（Max - Min）。")]
[OutputPort("MedianAbsoluteDeviation", "中位绝对偏差", PortDataType.Float, Description = "样本偏离中位数绝对值的中位数（MAD = median(|x - Median|)），对离群异常亮暗点高度稳健的离散度指标。")]
[OutputPort("StdError", "标准误", PortDataType.Float, Description = "样本均值估计的标准误差（StdDev / sqrt(SampleCount)），同时作为测量置信度评估依据。")]
[OutputPort("NonZeroCount", "非零样本数", PortDataType.Integer, Description = "有效统计区域（ROI ∩ Mask）内像素数值不等于 0 的样本总个数。")]
[OutputPort("SampleCount", "Sample Count", PortDataType.Integer, Description = "纳入本次统计的有效像素（或 All 多通道展平后通道样本）总个数。")]
[OutputPort("SelectedChannel", "所选通道", PortDataType.String, Description = "算子参数实际请求的目标通道标识字符串（Gray、R、G、B 或 All）。")]
[OutputPort("ChannelsAnalyzed", "实际分析通道", PortDataType.Any, Description = "本次实际参与统计的通道名称字符串数组（string[]，如单通道回退为 [Gray]，3通道 All 模式为 [B, G, R]）。")]
[OutputPort("AggregationMode", "聚合模式", PortDataType.String, Description = "多通道统计聚合方式标识（单通道分析为 SingleChannel，多通道 All 展平合并统计为 FlattenedChannels）。")]
[OutputPort("ChannelStats", "分通道统计明细", PortDataType.Any, Description = "多通道 All 模式下以各通道名（B/G/R/A）为键、各自十项统计指标字典为值的嵌套字典（单通道模式下不填充该键）。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = 0, Description = "像素统计 ROI 左上角水平像素坐标（px，>= 0）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = 0, Description = "像素统计 ROI 左上角垂直像素坐标（px，>= 0）。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Min = 0, Description = "像素统计 ROI 水平像素宽度（px，设为 0 时默认延伸至图像右边界）。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Min = 0, Description = "像素统计 ROI 垂直像素高度（px，设为 0 时默认延伸至图像底边界）。")]
[OperatorParam("Channel", "Channel", "enum", DefaultValue = "Gray", Options = new[] { "Gray|灰度强度", "R|R红色通道", "G|G绿色通道", "B|B蓝色通道", "All|全部通道展平与分通道统计" }, Description = "目标统计通道：Gray 自动转灰度，R/G/B 提取单色通道，All 同时输出所有通道展平总体统计与分通道明细字典。")]
public class PixelStatisticsOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PixelStatistics;

    public PixelStatisticsOperator(ILogger<PixelStatisticsOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var channel = GetStringParam(@operator, "Channel", "Gray");
        var roi = MeasurementRoiHelper.ResolveRoi(@operator, src.Width, src.Height);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid"));
        }

        using var roiMat = new Mat(src, roi);
        using var mask = ResolveMask(inputs, roi, src.Size(), out var maskError);
        if (maskError != null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(maskError));
        }

        if (channel.Equals("All", StringComparison.OrdinalIgnoreCase) &&
            TryComputeAll8BitStatistics(roiMat, mask, out var aggregate8BitStats, out var per8BitChannelStats, out var channelNames))
        {
            var output = CreateStatisticsDictionary(aggregate8BitStats);
            output["SelectedChannel"] = channel;
            output["ChannelsAnalyzed"] = channelNames;
            output["AggregationMode"] = "FlattenedChannels";
            output["ChannelStats"] = CreateChannelStatsDictionary(per8BitChannelStats);
            output["StatusCode"] = "OK";
            output["StatusMessage"] = "Success";
            output["Confidence"] = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(aggregate8BitStats.StdError);
            output["UncertaintyPx"] = aggregate8BitStats.StdError;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }

        var analysisChannels = ResolveAnalysisChannels(roiMat, channel);
        try
        {
            var perChannelStats = new Dictionary<string, StatisticsSummary>(StringComparer.OrdinalIgnoreCase);
            StatisticsSummary aggregateStats;

            if (analysisChannels.Count == 1)
            {
                aggregateStats = ComputeStatistics(analysisChannels[0].Data, mask);
                perChannelStats[analysisChannels[0].Name] = aggregateStats;
            }
            else
            {
                aggregateStats = ComputeFlattenedStatistics(analysisChannels, mask, perChannelStats);
            }

            var output = CreateStatisticsDictionary(aggregateStats);
            output["SelectedChannel"] = channel;
            output["ChannelsAnalyzed"] = CreateChannelNameArray(analysisChannels);
            output["AggregationMode"] = analysisChannels.Count == 1 ? "SingleChannel" : "FlattenedChannels";

            if (analysisChannels.Count > 1)
            {
                output["ChannelStats"] = CreateChannelStatsDictionary(perChannelStats);
            }

            output["StatusCode"] = "OK";
            output["StatusMessage"] = "Success";
            output["Confidence"] = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(aggregateStats.StdError);
            output["UncertaintyPx"] = aggregateStats.StdError;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            foreach (var analysisChannel in analysisChannels)
            {
                analysisChannel.Dispose();
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var channel = GetStringParam(@operator, "Channel", "Gray");
        if (!channel.Equals("Gray", StringComparison.OrdinalIgnoreCase) &&
            !channel.Equals("R", StringComparison.OrdinalIgnoreCase) &&
            !channel.Equals("G", StringComparison.OrdinalIgnoreCase) &&
            !channel.Equals("B", StringComparison.OrdinalIgnoreCase) &&
            !channel.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Channel must be Gray, R, G, B or All");
        }

        return ValidationResult.Valid();
    }

    private static List<AnalysisChannel> ResolveAnalysisChannels(Mat src, string channel)
    {
        if (channel.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (src.Channels() == 1)
            {
                return new List<AnalysisChannel> { new("Gray", CreateSharedImageHeader(src)) };
            }

            var channels = src.Split();
            var channelNames = new[] { "B", "G", "R", "A" };
            var results = new List<AnalysisChannel>(channels.Length);
            for (var i = 0; i < channels.Length; i++)
            {
                var name = i < channelNames.Length ? channelNames[i] : $"C{i}";
                results.Add(new AnalysisChannel(name, channels[i]));
            }

            return results;
        }

        if (channel.Equals("Gray", StringComparison.OrdinalIgnoreCase))
        {
            return new List<AnalysisChannel> { new("Gray", ExtractGray(src)) };
        }

        if (src.Channels() == 1)
        {
            return new List<AnalysisChannel> { new("Gray", CreateSharedImageHeader(src)) };
        }

        if (src.Channels() is not (3 or 4))
        {
            throw new InvalidOperationException($"Unsupported image channel count: {src.Channels()}. Expected 1, 3, or 4 channels.");
        }

        var selectedIndex = channel.ToUpperInvariant() switch
        {
            "R" => 2,
            "G" => 1,
            "B" => 0,
            _ => 0
        };

        var selected = new Mat();
        Cv2.ExtractChannel(src, selected, selectedIndex);
        return new List<AnalysisChannel> { new(channel.ToUpperInvariant(), selected) };
    }

    private static Mat CreateSharedImageHeader(Mat src)
    {
        return new Mat(src, new Rect(0, 0, src.Width, src.Height));
    }

    private static bool TryComputeAll8BitStatistics(
        Mat analysis,
        Mat mask,
        out StatisticsSummary aggregateStats,
        out Dictionary<string, StatisticsSummary> perChannelStats,
        out string[] channelNames)
    {
        aggregateStats = EmptyStatisticsSummary();
        perChannelStats = new Dictionary<string, StatisticsSummary>(StringComparer.OrdinalIgnoreCase);
        channelNames = Array.Empty<string>();

        var channelCount = analysis.Channels();
        if (analysis.Depth() != MatType.CV_8U || (channelCount != 3 && channelCount != 4))
        {
            return false;
        }

        channelNames = CreateChannelNames(channelCount);
        var histograms = new int[channelCount][];
        var sampleCounts = new long[channelCount];
        var nonZeroCounts = new int[channelCount];
        var sums = new double[channelCount];
        var sumSquares = new double[channelCount];
        for (var i = 0; i < channelCount; i++)
        {
            histograms[i] = new int[256];
        }

        var aggregateHistogram = new int[256];
        var aggregateSampleCount = 0L;
        var aggregateNonZeroCount = 0;
        var aggregateSum = 0.0;
        var aggregateSumSquares = 0.0;
        var hasMask = !mask.Empty();
        var maskIndex = hasMask ? mask.GetGenericIndexer<byte>() : null;

        if (channelCount == 3)
        {
            var source = analysis.GetGenericIndexer<Vec3b>();
            for (var y = 0; y < analysis.Rows; y++)
            {
                for (var x = 0; x < analysis.Cols; x++)
                {
                    if (maskIndex != null && maskIndex[y, x] == 0)
                    {
                        continue;
                    }

                    var pixel = source[y, x];
                    Add8BitValue(pixel.Item0, histograms[0], ref sampleCounts[0], ref sums[0], ref sumSquares[0], ref nonZeroCounts[0]);
                    Add8BitValue(pixel.Item1, histograms[1], ref sampleCounts[1], ref sums[1], ref sumSquares[1], ref nonZeroCounts[1]);
                    Add8BitValue(pixel.Item2, histograms[2], ref sampleCounts[2], ref sums[2], ref sumSquares[2], ref nonZeroCounts[2]);
                    Add8BitValue(pixel.Item0, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                    Add8BitValue(pixel.Item1, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                    Add8BitValue(pixel.Item2, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                }
            }
        }
        else
        {
            var source = analysis.GetGenericIndexer<Vec4b>();
            for (var y = 0; y < analysis.Rows; y++)
            {
                for (var x = 0; x < analysis.Cols; x++)
                {
                    if (maskIndex != null && maskIndex[y, x] == 0)
                    {
                        continue;
                    }

                    var pixel = source[y, x];
                    Add8BitValue(pixel.Item0, histograms[0], ref sampleCounts[0], ref sums[0], ref sumSquares[0], ref nonZeroCounts[0]);
                    Add8BitValue(pixel.Item1, histograms[1], ref sampleCounts[1], ref sums[1], ref sumSquares[1], ref nonZeroCounts[1]);
                    Add8BitValue(pixel.Item2, histograms[2], ref sampleCounts[2], ref sums[2], ref sumSquares[2], ref nonZeroCounts[2]);
                    Add8BitValue(pixel.Item3, histograms[3], ref sampleCounts[3], ref sums[3], ref sumSquares[3], ref nonZeroCounts[3]);
                    Add8BitValue(pixel.Item0, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                    Add8BitValue(pixel.Item1, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                    Add8BitValue(pixel.Item2, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                    Add8BitValue(pixel.Item3, aggregateHistogram, ref aggregateSampleCount, ref aggregateSum, ref aggregateSumSquares, ref aggregateNonZeroCount);
                }
            }
        }

        for (var i = 0; i < channelCount; i++)
        {
            perChannelStats[channelNames[i]] = Create8BitStatisticsSummary(
                histograms[i],
                sampleCounts[i],
                sums[i],
                sumSquares[i],
                nonZeroCounts[i]);
        }

        aggregateStats = Create8BitStatisticsSummary(
            aggregateHistogram,
            aggregateSampleCount,
            aggregateSum,
            aggregateSumSquares,
            aggregateNonZeroCount);
        return true;
    }

    private static Mat ResolveMask(Dictionary<string, object>? inputs, Rect roi, Size sourceSize, out string? error)
    {
        error = null;
        if (inputs == null ||
            !ImageWrapper.TryGetFromInputs(inputs, "Mask", out var maskWrapper) ||
            maskWrapper == null)
        {
            return new Mat();
        }

        var maskSrc = maskWrapper.GetMat();
        if (maskSrc.Empty())
        {
            return new Mat();
        }

        var grayMask = new Mat();
        switch (maskSrc.Channels())
        {
            case 1:
                maskSrc.CopyTo(grayMask);
                break;
            case 3:
                Cv2.CvtColor(maskSrc, grayMask, ColorConversionCodes.BGR2GRAY);
                break;
            case 4:
                Cv2.CvtColor(maskSrc, grayMask, ColorConversionCodes.BGRA2GRAY);
                break;
            default:
                grayMask.Dispose();
                error = $"Unsupported mask channel count: {maskSrc.Channels()}. Expected 1, 3, or 4 channels.";
                return new Mat();
        }

        Mat roiMask;
        if (grayMask.Size() == sourceSize)
        {
            if (roi.Right > grayMask.Width || roi.Bottom > grayMask.Height)
            {
                grayMask.Dispose();
                error = "Mask ROI exceeds mask image bounds";
                return new Mat();
            }

            roiMask = new Mat(grayMask, roi).Clone();
            grayMask.Dispose();
            grayMask = roiMask;
        }
        else if (grayMask.Size() != roi.Size)
        {
            grayMask.Dispose();
            error = "Mask must match the full image size or the resolved ROI size";
            return new Mat();
        }

        Cv2.Threshold(grayMask, grayMask, 1, 255, ThresholdTypes.Binary);
        return grayMask;
    }

    private static Mat ExtractGray(Mat src)
    {
        var channels = src.Channels();
        if (channels == 1)
        {
            return CreateSharedImageHeader(src);
        }

        var gray = new Mat();
        if (channels == 3)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            return gray;
        }

        if (channels == 4)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
            return gray;
        }

        gray.Dispose();
        throw new InvalidOperationException($"Unsupported image channel count for grayscale statistics: {channels}. Expected 1, 3, or 4 channels.");
    }

    private static StatisticsSummary ComputeFlattenedStatistics(
        IReadOnlyList<AnalysisChannel> analysisChannels,
        Mat mask,
        Dictionary<string, StatisticsSummary> perChannelStats)
    {
        var maxChannelSampleCount = checked(analysisChannels[0].Data.Rows * analysisChannels[0].Data.Cols);
        var aggregateCapacity = checked(maxChannelSampleCount * analysisChannels.Count);
        var aggregateValues = ArrayPool<double>.Shared.Rent(aggregateCapacity);
        var channelValues = ArrayPool<double>.Shared.Rent(maxChannelSampleCount);
        var aggregateCount = 0;

        try
        {
            foreach (var analysisChannel in analysisChannels)
            {
                var channelCount = CopyScalarValues(analysisChannel.Data, mask, channelValues);
                Array.Copy(channelValues, 0, aggregateValues, aggregateCount, channelCount);
                aggregateCount += channelCount;
                perChannelStats[analysisChannel.Name] = ComputeStatistics(channelValues, channelCount);
            }

            return ComputeStatistics(aggregateValues, aggregateCount);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(channelValues);
            ArrayPool<double>.Shared.Return(aggregateValues);
        }
    }

    private static int CopyScalarValues(Mat analysis, Mat mask, double[] destination)
    {
        var hasMask = !mask.Empty();
        var maskIndex = hasMask ? mask.GetGenericIndexer<byte>() : null;

        return analysis.Depth() switch
        {
            MatType.CV_8U => CopyScalarValues<byte>(analysis, maskIndex, destination),
            MatType.CV_8S => CopyScalarValues<sbyte>(analysis, maskIndex, destination),
            MatType.CV_16U => CopyScalarValues<ushort>(analysis, maskIndex, destination),
            MatType.CV_16S => CopyScalarValues<short>(analysis, maskIndex, destination),
            MatType.CV_32S => CopyScalarValues<int>(analysis, maskIndex, destination),
            MatType.CV_32F => CopyScalarValues<float>(analysis, maskIndex, destination),
            MatType.CV_64F => CopyScalarValues<double>(analysis, maskIndex, destination),
            _ => throw new NotSupportedException($"Unsupported image depth for pixel statistics: {analysis.Depth()}.")
        };
    }

    private static int CopyScalarValues<T>(Mat analysis, MatIndexer<byte>? maskIndex, double[] destination)
        where T : unmanaged, INumberBase<T>
    {
        var source = analysis.GetGenericIndexer<T>();
        var count = 0;

        if (maskIndex == null)
        {
            for (var y = 0; y < analysis.Rows; y++)
            {
                for (var x = 0; x < analysis.Cols; x++)
                {
                    destination[count++] = double.CreateChecked(source[y, x]);
                }
            }

            return count;
        }

        for (var y = 0; y < analysis.Rows; y++)
        {
            for (var x = 0; x < analysis.Cols; x++)
            {
                if (maskIndex[y, x] == 0)
                {
                    continue;
                }

                destination[count++] = double.CreateChecked(source[y, x]);
            }
        }

        return count;
    }

    private static StatisticsSummary ComputeStatistics(double[] values, int count)
    {
        if (count == 0)
        {
            return EmptyStatisticsSummary();
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var sum = 0.0;
        var sumSquares = 0.0;
        var nonZeroCount = 0;

        for (var i = 0; i < count; i++)
        {
            var value = values[i];
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            sum += value;
            sumSquares += value * value;
            if (value != 0.0)
            {
                nonZeroCount++;
            }
        }

        var mean = sum / count;
        var variance = Math.Max(0.0, (sumSquares / count) - (mean * mean));
        var stdDev = Math.Sqrt(variance);
        var median = ComputeMedianInPlace(values, count);
        for (var i = 0; i < count; i++)
        {
            values[i] = Math.Abs(values[i] - median);
        }

        var medianAbsoluteDeviation = ComputeMedianInPlace(values, count);
        var stdError = MeasurementStatisticsHelper.ComputeStandardError(stdDev, count);

        return new StatisticsSummary(
            mean,
            stdDev,
            min,
            max,
            median,
            max - min,
            medianAbsoluteDeviation,
            stdError,
            nonZeroCount,
            count);
    }

    private static StatisticsSummary ComputeStatistics(Mat analysis, Mat mask)
    {
        if (analysis.Depth() == MatType.CV_8U && analysis.Channels() == 1)
        {
            return Compute8BitStatistics(analysis, mask);
        }

        var maxSampleCount = checked(analysis.Rows * analysis.Cols);
        var values = ArrayPool<double>.Shared.Rent(maxSampleCount);
        try
        {
            var count = CopyScalarValues(analysis, mask, values);
            return ComputeStatistics(values, count);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(values);
        }
    }

    private static double ComputeMedianInPlace(double[] values, int count)
    {
        if (count == 0)
        {
            return 0.0;
        }

        var lowerIndex = (count - 1) / 2;
        var upperIndex = count / 2;
        var lower = SelectKth(values, count, lowerIndex);
        if (lowerIndex == upperIndex)
        {
            return lower;
        }

        var upper = SelectKth(values, count, upperIndex);
        return (lower + upper) * 0.5;
    }

    private static double SelectKth(double[] values, int count, int k)
    {
        var left = 0;
        var right = count - 1;

        while (true)
        {
            if (left == right)
            {
                return values[left];
            }

            var pivot = values[left + ((right - left) / 2)];
            var (equalStart, equalEnd) = Partition(values, left, right, pivot);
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

    private static (int EqualStart, int EqualEnd) Partition(double[] values, int left, int right, double pivot)
    {
        var equalStart = left;
        var current = left;
        var equalEnd = right;

        while (current <= equalEnd)
        {
            var comparison = values[current].CompareTo(pivot);
            if (comparison < 0)
            {
                Swap(values, equalStart, current);
                equalStart++;
                current++;
            }
            else if (comparison > 0)
            {
                Swap(values, current, equalEnd);
                equalEnd--;
            }
            else
            {
                current++;
            }
        }

        return (equalStart, equalEnd);
    }

    private static void Swap(double[] values, int left, int right)
    {
        if (left == right)
        {
            return;
        }

        (values[left], values[right]) = (values[right], values[left]);
    }

    private static StatisticsSummary Compute8BitStatistics(Mat analysis, Mat mask)
    {
        var hasMask = !mask.Empty();
        var histogram = new int[256];
        long sampleCount = 0;
        var nonZeroCount = 0;
        var sum = 0.0;
        var sumSquares = 0.0;

        unsafe
        {
            var sourceBase = (byte*)analysis.DataPointer;
            var sourceStep = (int)analysis.Step();

            if (!hasMask)
            {
                for (var y = 0; y < analysis.Rows; y++)
                {
                    var sourceRow = sourceBase + y * sourceStep;
                    for (var x = 0; x < analysis.Cols; x++)
                    {
                        Add8BitValue(sourceRow[x], histogram, ref sampleCount, ref sum, ref sumSquares, ref nonZeroCount);
                    }
                }

                return Create8BitStatisticsSummary(histogram, sampleCount, sum, sumSquares, nonZeroCount);
            }

            var maskBase = (byte*)mask.DataPointer;
            var maskStep = (int)mask.Step();
            for (var y = 0; y < analysis.Rows; y++)
            {
                var sourceRow = sourceBase + y * sourceStep;
                var maskRow = maskBase + y * maskStep;
                for (var x = 0; x < analysis.Cols; x++)
                {
                    if (maskRow[x] == 0)
                    {
                        continue;
                    }

                    Add8BitValue(sourceRow[x], histogram, ref sampleCount, ref sum, ref sumSquares, ref nonZeroCount);
                }
            }
        }

        return Create8BitStatisticsSummary(histogram, sampleCount, sum, sumSquares, nonZeroCount);
    }

    private static void Add8BitValue(
        byte value,
        int[] histogram,
        ref long sampleCount,
        ref double sum,
        ref double sumSquares,
        ref int nonZeroCount)
    {
        histogram[value]++;
        sampleCount++;
        sum += value;
        sumSquares += value * value;
        if (value != 0)
        {
            nonZeroCount++;
        }
    }

    private static StatisticsSummary Create8BitStatisticsSummary(
        IReadOnlyList<int> histogram,
        long sampleCount,
        double sum,
        double sumSquares,
        int nonZeroCount)
    {
        if (sampleCount == 0)
        {
            return EmptyStatisticsSummary();
        }

        var min = FirstHistogramValue(histogram);
        var max = LastHistogramValue(histogram);
        var mean = sum / sampleCount;
        var variance = Math.Max(0.0, (sumSquares / sampleCount) - (mean * mean));
        var stdDev = Math.Sqrt(variance);
        var median = MedianFromHistogram(histogram, sampleCount);
        var medianAbsoluteDeviation = MedianAbsoluteDeviationFromHistogram(histogram, sampleCount, median);
        var stdError = MeasurementStatisticsHelper.ComputeStandardError(stdDev, (int)sampleCount);

        return new StatisticsSummary(
            mean,
            stdDev,
            min,
            max,
            median,
            max - min,
            medianAbsoluteDeviation,
            stdError,
            nonZeroCount,
            (int)sampleCount);
    }

    private static StatisticsSummary EmptyStatisticsSummary()
    {
        return new StatisticsSummary(0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0, 0);
    }

    private static int FirstHistogramValue(IReadOnlyList<int> histogram)
    {
        for (var i = 0; i < histogram.Count; i++)
        {
            if (histogram[i] > 0)
            {
                return i;
            }
        }

        return 0;
    }

    private static int LastHistogramValue(IReadOnlyList<int> histogram)
    {
        for (var i = histogram.Count - 1; i >= 0; i--)
        {
            if (histogram[i] > 0)
            {
                return i;
            }
        }

        return 0;
    }

    private static double MedianFromHistogram(IReadOnlyList<int> histogram, long sampleCount)
    {
        var lowerTarget = (sampleCount - 1) / 2;
        var upperTarget = sampleCount / 2;
        var seen = 0L;
        int? lower = null;
        int? upper = null;

        for (var i = 0; i < histogram.Count; i++)
        {
            seen += histogram[i];
            if (lower == null && seen > lowerTarget)
            {
                lower = i;
            }

            if (seen > upperTarget)
            {
                upper = i;
                break;
            }
        }

        return ((lower ?? 0) + (upper ?? lower ?? 0)) * 0.5;
    }

    private static double MedianAbsoluteDeviationFromHistogram(IReadOnlyList<int> histogram, long sampleCount, double median)
    {
        var deviationHistogram = new int[511];
        for (var value = 0; value < histogram.Count; value++)
        {
            var count = histogram[value];
            if (count == 0)
            {
                continue;
            }

            var deviationKey = (int)Math.Round(Math.Abs(value - median) * 2.0, MidpointRounding.AwayFromZero);
            deviationHistogram[deviationKey] += count;
        }

        return MedianFromHistogram(deviationHistogram, sampleCount) * 0.5;
    }

    private static Dictionary<string, object> CreateStatisticsDictionary(StatisticsSummary stats)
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

    private static Dictionary<string, object> CreateChannelStatsDictionary(Dictionary<string, StatisticsSummary> stats)
    {
        var result = new Dictionary<string, object>(stats.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, summary) in stats)
        {
            result[name] = CreateStatisticsDictionary(summary);
        }

        return result;
    }

    private static string[] CreateChannelNameArray(IReadOnlyList<AnalysisChannel> channels)
    {
        var names = new string[channels.Count];
        for (var i = 0; i < channels.Count; i++)
        {
            names[i] = channels[i].Name;
        }

        return names;
    }

    private static string[] CreateChannelNames(int channelCount)
    {
        var names = new string[channelCount];
        for (var i = 0; i < channelCount; i++)
        {
            names[i] = i switch
            {
                0 => "B",
                1 => "G",
                2 => "R",
                3 => "A",
                _ => $"C{i}"
            };
        }

        return names;
    }

    private sealed record AnalysisChannel(string Name, Mat Data) : IDisposable
    {
        public void Dispose()
        {
            Data.Dispose();
        }
    }

    private sealed record StatisticsSummary(
        double Mean,
        double StdDev,
        double Min,
        double Max,
        double Median,
        double Range,
        double MedianAbsoluteDeviation,
        double StdError,
        int NonZeroCount,
        int SampleCount);
}
