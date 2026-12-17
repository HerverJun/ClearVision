using System.Buffers;
using System.Runtime.InteropServices;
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
    Keywords = new[] { "histogram", "distribution", "peak", "median", "entropy" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "8位固定值域通道直方图、两遍补偿统计、香农信息熵与双峰谷底分布分析",
    CoreApi = "HistogramAnalysisCore.TryResolveParameters -> MeasurementRoiHelper.ClipToImage -> HistogramAnalysisCore.TryAnalyze8U -> HistogramAnalysisCore.BuildChartSegments -> Cv2.Line",
    ImplementationStrategy = "通过纯托管 HistogramAnalysisCore 严格校验参数并裁剪目标 ROI，提取选定通道（单通道 Gray 直通，C3/C4 按精确 ITU-R BT.601 权重 0.114*B+0.587*G+0.299*R 转灰度或提取指定分量），在固定 8 位 [0, 256) 值域内采用两遍补偿法计算精确总体均值与总体标准差，同步统计极值、归一化香农信息熵、分位数（P10/P25/Median/P75/P90）箱中心强度、众数/峰值箱及主导双峰间谷底箱，并基于安全钳位坐标渲染 512×220 直方图曲线图。",
    TimeComplexity = "O(W_roi*H_roi + B)（B 为离散分箱数 BinCount）",
    TypicalLatency = "1080p 图像通常 1~3 ms",
    SpaceComplexity = "O(W_roi*H_roi + B)（ArrayPool 临时行缓冲外加固定 512×220×3 曲线图缓冲）",
    SuitableUseCases = new[] { "相机曝光度、背光稳定性、信息熵丰富度与对比度分布监控，以及为下游全局阈值分割提取双峰直方图的谷底（Valley）或分位数参考阈值。" },
    UnsuitableUseCases = new[] { "超出 [0, 256) 强度值域的 16 位高动态原始图像或浮点物理量图像的算子直接接入（算子对外契约收敛于已验证的 8U 域）。" },
    KnownLimitations = new[] { "算子输入契约固定为 8U 原生域 [0, 256)，众数、中位数、分位数、峰值与谷底均受分箱宽度（256/BinCount）的均匀量化不确定度影响。", "当直方图为严格单峰、平顶无谷底或最高两处局部峰相邻（箱间距 < 2）时，Valley 输出为 NaN 且 ValleyBinIndex 为 -1。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(HistogramImageContractProvider))]
[OperatorGenerationDependency(typeof(HistogramAnalysisCore))]
[OperatorGenerationDependency(typeof(HistogramImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(MeasurementRoiHelper))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待统计 8 位强度分布的单通道灰度图（仅支持 Gray 通道）或 3/4 通道彩色图像。")]
[OutputPort("Image", "直方图曲线图", PortDataType.Image, Description = "绘制了归一化黄色折线频率分布曲线的 512×220 黑底 8 位 BGR 可视化图像。")]
[OutputPort("Mean", "Mean", PortDataType.Float, Description = "选定通道在有效 ROI 内的精确总体算术平均强度值（0~255）。")]
[OutputPort("StdDev", "标准差", PortDataType.Float, Description = "选定通道在有效 ROI 内的像素强度总体标准差，反映局部对比度离散程度。")]
[OutputPort("Mode", "Mode", PortDataType.Float, Description = "直方图最高频数分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("Median", "Median", PortDataType.Float, Description = "累积频数达到总样本数 50% 所在分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("Peak", "主峰值强度", PortDataType.Float, Description = "直方图全局最大频数峰值分箱对应的箱中心灰度强度值（与众数箱一致）。")]
[OutputPort("Valley", "双峰谷底强度", PortDataType.Float, Description = "前两大局部主导峰之间最低频数谷底分箱的箱中心强度值（未检出有效间隔>=2的双峰谷底时为 NaN）。")]
[OutputPort("ModeBinIndex", "众数箱索引", PortDataType.Integer, Description = "像素频数最高的直方图分箱下标索引（0 ~ BinCount-1）。")]
[OutputPort("MedianBinIndex", "中位数箱索引", PortDataType.Integer, Description = "累积像素数首次达到或超过 50% 处的直方图分箱下标索引（0 ~ BinCount-1）。")]
[OutputPort("PeakBinIndex", "主峰箱索引", PortDataType.Integer, Description = "直方图全局最高峰对应的分箱下标索引（0 ~ BinCount-1）。")]
[OutputPort("ValleyBinIndex", "谷底箱索引", PortDataType.Integer, Description = "前两大主导局部峰值之间的最低谷底分箱下标索引（不存在有效双峰谷底时输出 -1）。")]
[OutputPort("Entropy", "信息熵", PortDataType.Float, Description = "基于直方图归一化频率分布计算的香农信息熵（单位 bits，常值平坦图为 0）。")]
[OutputPort("Min", "最小值", PortDataType.Float, Description = "选定通道在有效 ROI 内的最小强度值（0~255）。")]
[OutputPort("Max", "最大值", PortDataType.Float, Description = "选定通道在有效 ROI 内的最大强度值（0~255）。")]
[OutputPort("P10", "10%分位强度", PortDataType.Float, Description = "累积频数首次达到总样本数 10% 所在分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("P25", "25%分位强度", PortDataType.Float, Description = "累积频数首次达到总样本数 25% 所在分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("P75", "75%分位强度", PortDataType.Float, Description = "累积频数首次达到总样本数 75% 所在分箱对应的箱中心灰度强度值（0~255）。")]
[OutputPort("P90", "90%分位强度", PortDataType.Float, Description = "累积频数首次达到总样本数 90% 所在分箱对应的箱中心灰度强度值（0~255）。")]
[OperatorParam("Channel", "Channel", "enum", DefaultValue = "Gray", Options = new[] { "Gray|灰度强度", "R|R红色通道", "G|G绿色通道", "B|B蓝色通道" }, Description = "待统计的色彩或灰度通道：Gray 对多通道图按 ITU-R BT.601 权重转灰度，R/G/B 提取对应色彩分量（单通道输入仅支持 Gray）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.MatReadOnly;
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        if (!HistogramAnalysisCore.TryResolveParameters(@operator, out var parameters, out var parameterError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(parameterError));
        }

        if (src.Depth() != MatType.CV_8U)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BuildDepthFailure(src, parameters.CanonicalChannelName)));
        }

        var channels = src.Channels();
        if (!HistogramAnalysisCore.TryValidateChannelLayout(channels, parameters.Channel, out _))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BuildChannelFailure(src, parameters.CanonicalChannelName)));
        }

        if (!HistogramAnalysisCore.TryClipRoi(
                src.Width,
                src.Height,
                parameters.RoiX,
                parameters.RoiY,
                parameters.RoiW,
                parameters.RoiH,
                out _,
                out var roiError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));
        }

        var roi = MeasurementRoiHelper.ClipToImage(
            parameters.RoiX,
            parameters.RoiY,
            parameters.RoiW,
            parameters.RoiH,
            src.Width,
            src.Height);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid"));
        }

        byte[]? rentedBuffer = null;
        Mat? chart = null;
        try
        {
            using var roiMat = new Mat(src, roi);
            var rowBytes = checked(roi.Width * channels);
            var totalBytes = checked(rowBytes * roi.Height);
            rentedBuffer = ArrayPool<byte>.Shared.Rent(totalBytes);

            if (roiMat.IsContinuous())
            {
                Marshal.Copy(roiMat.Data, rentedBuffer, 0, totalBytes);
            }
            else
            {
                for (var row = 0; row < roi.Height; row++)
                {
                    Marshal.Copy(roiMat.Ptr(row), rentedBuffer, row * rowBytes, rowBytes);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!HistogramAnalysisCore.TryAnalyze8U(
                    rentedBuffer.AsSpan(0, totalBytes),
                    channels,
                    parameters.Channel,
                    parameters.BinCount,
                    out var stats,
                    out var analysisError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(analysisError));
            }

            var output = new Dictionary<string, object>
            {
                { "Mean", stats.Mean },
                { "StdDev", stats.StdDev },
                { "Min", stats.Min },
                { "Max", stats.Max },
                { "Entropy", stats.Entropy },
                { "Mode", stats.Mode },
                { "Median", stats.Median },
                { "Peak", stats.Peak },
                { "Valley", stats.Valley },
                { "P10", stats.P10 },
                { "P25", stats.P25 },
                { "P75", stats.P75 },
                { "P90", stats.P90 },
                { "ModeBinIndex", stats.ModeBinIndex },
                { "MedianBinIndex", stats.MedianBinIndex },
                { "PeakBinIndex", stats.PeakBinIndex },
                { "ValleyBinIndex", stats.ValleyBinIndex },
                { "BinWidth", stats.BinWidth },
                { "HistogramMass", stats.HistogramMass },
                { "ModeCount", (double)stats.ModeCount },
                { "SampleCount", stats.SampleCount },
                { "HistogramRangeMin", stats.HistogramRangeMin },
                { "HistogramRangeMax", stats.HistogramRangeMax },
                { "RangePolicy", stats.RangePolicy },
                { "ValueUnit", stats.ValueUnit },
                { "OutputMatType", MatType.CV_8UC3.ToString() },
                { "StatusCode", "OK" },
                { "StatusMessage", "Success" },
                { "Confidence", MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(stats.UncertaintyPx) },
                { "UncertaintyPx", stats.UncertaintyPx }
            };

            chart = DrawHistogram(stats.BinCounts, HistogramAnalysisCore.DefaultChartWidth, HistogramAnalysisCore.DefaultChartHeight);
            var successOutput = OperatorExecutionOutput.Success(CreateImageOutput(chart, output));
            chart = null;
            return Task.FromResult(successOutput);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            chart?.Dispose();
            return Task.FromResult(OperatorExecutionOutput.Failure($"Histogram analysis failed: {ex.Message}"));
        }
        finally
        {
            if (rentedBuffer != null)
            {
                ArrayPool<byte>.Shared.Return(rentedBuffer);
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        HistogramAnalysisCore.ValidateParameters(@operator);

    private static Mat DrawHistogram(ReadOnlySpan<long> binCounts, int width, int height)
    {
        var image = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        var segments = HistogramAnalysisCore.BuildChartSegments(binCounts, width, height);
        var color = new Scalar(0, 255, 255);

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            Cv2.Line(image, new Point(seg.X1, seg.Y1), new Point(seg.X2, seg.Y2), color, 1);
        }

        return image;
    }

    private static string BuildDepthFailure(Mat src, string channelName)
    {
        var contract = new HistogramImageContractProvider()
            .GetContracts(OperatorType.HistogramAnalysis, ["Image"], OperatorLifecycle.Stable)
            .Single();
        return ImageInputRuntimeContractEvaluator.FormatFailure(
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorType.HistogramAnalysis,
            contract,
            src,
            $"Channel={channelName}",
            "HistogramAnalysis is intentionally restricted to the verified 8-bit domain.");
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
