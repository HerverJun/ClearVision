using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "直方图分析",
    Description = "统计指定通道的直方图及灰度/强度分布指标。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "histogram",
    Keywords = new[] { "histogram", "distribution", "peak", "median" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "8位固定值域通道直方图与双峰谷底分布分析",
    CoreApi = "MeasurementRoiHelper.ResolveRoi -> ExtractChannel -> Cv2.MeanStdDev -> Cv2.CalcHist([0,256)) -> 双峰谷底搜索与折线图绘制",
    ImplementationStrategy = "裁剪目标 ROI 并提取指定通道（Gray/R/G/B），在固定 8 位 [0, 256) 值域内按指定分箱数计算一维直方图与精确均值/标准差，定位众数箱、中位数箱及前四大局部峰中最高双峰间的谷底箱，换算箱中心强度并渲染 512×220 直方图曲线图。",
    TimeComplexity = "O(W_roi*H_roi + B)（B 为离散分箱数 BinCount）",
    TypicalLatency = "1080p 图像通常 1~3 ms",
    SpaceComplexity = "O(W_roi*H_roi + B)（外加固定 512×220×3 曲线图缓冲）",
    SuitableUseCases = new[] { "相机曝光度、背光稳定性、对比度分布监控，以及为下游全局阈值分割提取双峰直方图的谷底（Valley）参考阈值。" },
    UnsuitableUseCases = new[] { "超出 [0, 256) 强度值域的 16 位高动态原始图像或浮点物理量图像的原生全量程直方图统计。" },
    KnownLimitations = new[] { "直方图统计区间固定为 8U 原生域 [0, 256)，众数、中位数、峰值与谷底均受分箱宽度（256/BinCount）的均匀量化不确定度影响。", "当直方图为严格单峰或最高两处局部峰相邻（箱间距 < 2）时，Valley 输出为 NaN 且 ValleyBinIndex 为 -1。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(HistogramImageContractProvider))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待统计 8 位强度分布的单通道灰度图（仅支持 Gray 通道）或 3/4 通道彩色图像。")]
[OutputPort("Image", "直方图曲线图", PortDataType.Image, Description = "绘制了归一化黄色折线频率分布曲线的 512×220 黑底 8 位 BGR 可视化图像。")]
[OutputPort("Mean", "Mean", PortDataType.Float, Description = "选定通道在有效 ROI 内的精确算术平均强度值（0~255）。")]
[OutputPort("StdDev", "标准差", PortDataType.Float, Description = "选定通道在有效 ROI 内的像素强度标准差，反映局部对比度离散程度。")]
[OutputPort("Mode", "Mode", PortDataType.Float, Description = "直方图最高频数分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("Median", "Median", PortDataType.Float, Description = "累积频数达到总样本数 50% 所在分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("Peak", "主峰值强度", PortDataType.Float, Description = "直方图全局最大频数峰值分箱对应的箱中心灰度强度值（与众数箱一致）。")]
[OutputPort("Valley", "双峰谷底强度", PortDataType.Float, Description = "前两大局部主导峰之间最低频数谷底分箱的箱中心强度值（未检出间隔>=2的双峰时为 NaN）。")]
[OutputPort("ModeBinIndex", "众数箱索引", PortDataType.Integer, Description = "像素频数最高的直方图分箱下标索引（0 ~ BinCount-1）。")]
[OutputPort("MedianBinIndex", "中位数箱索引", PortDataType.Integer, Description = "累积像素数首次达到或超过 50% 处的直方图分箱下标索引（0 ~ BinCount-1）。")]
[OutputPort("PeakBinIndex", "主峰箱索引", PortDataType.Integer, Description = "直方图全局最高峰对应的分箱下标索引（0 ~ BinCount-1）。")]
[OutputPort("ValleyBinIndex", "谷底箱索引", PortDataType.Integer, Description = "前两大主导局部峰值之间的最低谷底分箱下标索引（不存在有效双峰谷底时输出 -1）。")]
[OperatorParam("Channel", "Channel", "enum", DefaultValue = "Gray", Options = new[] { "Gray|灰度强度", "R|R红色通道", "G|G绿色通道", "B|B蓝色通道" }, Description = "待统计的色彩或灰度通道：Gray 对多通道图先转灰度，R/G/B 提取对应色彩分量（单通道输入仅回退克隆原通道）。")]
[OperatorParam("BinCount", "Bin Count", "int", Description = "8U 原生域的离散直方图箱数。", DefaultValue = 256, Min = 2, Max = 256)]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = 0, Description = "直方图统计 ROI 左上角水平像素坐标（px，>= 0）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = 0, Description = "直方图统计 ROI 左上角垂直像素坐标（px，>= 0）。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Min = 0, Description = "直方图统计 ROI 水平像素宽度（px，设为 0 时默认延伸至图像右边界）。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Min = 0, Description = "直方图统计 ROI 垂直像素高度（px，设为 0 时默认延伸至图像底边界）。")]
public class HistogramAnalysisOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.HistogramAnalysis;

    public HistogramAnalysisOperator(ILogger<HistogramAnalysisOperator> logger) : base(logger)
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

        var channelName = GetStringParam(@operator, "Channel", "Gray");
        var binCount = GetIntParam(@operator, "BinCount", 256);
        if (binCount is < 2 or > 256)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_DYNAMIC_RANGE_UNDEFINED: OperatorType=HistogramAnalysis; Mode=Fixed8BitDomain; Supported=BinCount[2,256]."));
        }
        var roi = MeasurementRoiHelper.ResolveRoi(@operator, src.Width, src.Height);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid"));
        }

        using var roiMat = new Mat(src, roi);
        using var channelMat = ExtractChannel(roiMat, channelName);
        Cv2.MeanStdDev(channelMat, out var mean, out var stddev);

        using var hist = new Mat();
        Cv2.CalcHist(
            new[] { channelMat },
            new[] { 0 },
            null,
            hist,
            1,
            new[] { binCount },
            new[] { new Rangef(0, 256) });

        var values = new float[binCount];
        for (var i = 0; i < binCount; i++)
        {
            values[i] = hist.At<float>(i);
        }

        var total = values.Sum(value => (double)value);
        var modeBinIndex = ArgMax(values);
        var peakBinIndex = modeBinIndex;
        var medianBinIndex = ComputeMedianBin(values, total);
        var valleyBinIndex = TryFindValleyBetweenDominantPeaks(values, out var valleyIndex) ? valleyIndex : -1;
        var binWidth = 256.0 / binCount;
        var quantizationUncertainty = binWidth / Math.Sqrt(12.0);

        var output = new Dictionary<string, object>
        {
            { "Mean", mean.Val0 },
            { "StdDev", stddev.Val0 },
            { "Mode", BinCenterIntensity(modeBinIndex, binCount) },
            { "Median", BinCenterIntensity(medianBinIndex, binCount) },
            { "Peak", BinCenterIntensity(peakBinIndex, binCount) },
            { "Valley", valleyBinIndex >= 0 ? BinCenterIntensity(valleyBinIndex, binCount) : double.NaN },
            { "ModeBinIndex", modeBinIndex },
            { "MedianBinIndex", medianBinIndex },
            { "PeakBinIndex", peakBinIndex },
            { "ValleyBinIndex", valleyBinIndex },
            { "BinWidth", binWidth },
            { "HistogramMass", total },
            { "ModeCount", values[modeBinIndex] },
            { "SampleCount", roi.Width * roi.Height },
            { "HistogramRangeMin", 0.0 },
            { "HistogramRangeMax", 256.0 },
            { "RangePolicy", "Fixed8BitDomain" },
            { "ValueUnit", "InputIntensity8U" },
            { "OutputMatType", MatType.CV_8UC3.ToString() },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(quantizationUncertainty) },
            { "UncertaintyPx", quantizationUncertainty }
        };

        var chart = DrawHistogram(values, 512, 220);
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(chart, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var channel = GetStringParam(@operator, "Channel", "Gray");
        var validChannels = new[] { "Gray", "R", "G", "B" };
        if (!validChannels.Contains(channel, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Channel must be Gray, R, G or B");
        }

        var binCount = GetIntParam(@operator, "BinCount", 256);
        if (binCount is < 2 or > 256)
        {
            return ValidationResult.Invalid("BinCount must be in [2, 256] for the fixed 8U histogram domain");
        }

        return ValidationResult.Valid();
    }

    private static Mat ExtractChannel(Mat src, string channelName)
    {
        if (channelName.Equals("Gray", StringComparison.OrdinalIgnoreCase))
        {
            if (src.Channels() == 1)
            {
                return src.Clone();
            }

            var gray = new Mat();
            Cv2.CvtColor(
                src,
                gray,
                src.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            return gray;
        }

        if (src.Channels() == 1)
        {
            return src.Clone();
        }

        var channels = src.Split();
        try
        {
            return channelName.ToUpperInvariant() switch
            {
                "R" => channels[2].Clone(),
                "G" => channels[1].Clone(),
                "B" => channels[0].Clone(),
                _ => channels[0].Clone()
            };
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static int ArgMax(IReadOnlyList<float> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var idx = 0;
        var best = values[0];
        for (var i = 1; i < values.Count; i++)
        {
            if (values[i] > best)
            {
                best = values[i];
                idx = i;
            }
        }

        return idx;
    }

    private static int ComputeMedianBin(IReadOnlyList<float> values, double total)
    {
        if (values.Count == 0 || total <= 0)
        {
            return 0;
        }

        var acc = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            acc += values[i];
            if (acc >= total / 2.0)
            {
                return i;
            }
        }

        return values.Count - 1;
    }

    private static bool TryFindValleyBetweenDominantPeaks(IReadOnlyList<float> values, out int valleyIndex)
    {
        valleyIndex = -1;
        if (values.Count < 3)
        {
            return false;
        }

        var peaks = Enumerable.Range(0, values.Count)
            .Where(index => IsLocalPeak(values, index))
            .OrderByDescending(index => values[index])
            .Take(4)
            .ToList();

        if (peaks.Count < 2)
        {
            return false;
        }

        var leftPeak = Math.Min(peaks[0], peaks[1]);
        var rightPeak = Math.Max(peaks[0], peaks[1]);
        if (rightPeak - leftPeak < 2)
        {
            return false;
        }

        valleyIndex = leftPeak + 1;
        var bestValue = values[valleyIndex];
        for (var i = leftPeak + 1; i < rightPeak; i++)
        {
            if (values[i] < bestValue)
            {
                bestValue = values[i];
                valleyIndex = i;
            }
        }

        return true;
    }

    private static bool IsLocalPeak(IReadOnlyList<float> values, int index)
    {
        var left = index == 0 ? float.MinValue : values[index - 1];
        var right = index == values.Count - 1 ? float.MinValue : values[index + 1];
        return values[index] >= left && values[index] >= right;
    }

    private static double BinCenterIntensity(int index, int binCount)
    {
        if (index < 0)
        {
            return double.NaN;
        }

        var binWidth = 256.0 / binCount;
        return ((index + 0.5) * binWidth) - 0.5;
    }

    private static Mat DrawHistogram(IReadOnlyList<float> values, int width, int height)
    {
        var image = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        if (values.Count == 0)
        {
            return image;
        }

        var max = Math.Max(1e-6f, values.Max());
        var binWidth = width / (double)values.Count;
        for (var i = 1; i < values.Count; i++)
        {
            var x1 = (int)Math.Round((i - 1) * binWidth);
            var y1 = height - (int)Math.Round((values[i - 1] / max) * (height - 10));
            var x2 = (int)Math.Round(i * binWidth);
            var y2 = height - (int)Math.Round((values[i] / max) * (height - 10));
            Cv2.Line(image, new Point(x1, y1), new Point(x2, y2), new Scalar(0, 255, 255), 1);
        }

        return image;
    }

    private static string BuildChannelFailure(Mat src, string channelName)
    {
        var contract = new HistogramImageContractProvider()
            .GetContracts(OperatorType.HistogramAnalysis, ["Image"], OperatorLifecycle.Stable)
            .Single();
        return ImageInputRuntimeContractEvaluator.FormatFailure(
            "IMAGE_CHANNELS_UNSUPPORTED",
            OperatorType.HistogramAnalysis,
            contract,
            src,
            $"Channel={channelName}",
            "Single-channel input supports Channel=Gray only; B/G/R require C3 or C4 input.");
    }
}
