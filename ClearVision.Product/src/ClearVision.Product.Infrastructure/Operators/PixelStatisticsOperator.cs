// PixelStatisticsOperator.cs
// 像素统计算子
// 统计图像像素均值、方差与分位数指标

using System.Text.Json;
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
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "全位深数值稳定掩码像素统计与8位直方图/防退化三路快选稳健分位数计算",
    CoreApi = "PixelStatisticsCore(TryResolveParameters -> TryResolveRoi -> TryAnalyze8Bit* 256桶中心化补偿方差与0.5步长精确MAD / TryComputeSampleStatisticsInPlace 两遍Neumaier补偿Chan方差与Tukey-Ninther三路快选)",
    ImplementationStrategy = "首步按 InvariantCulture 严格校验 ROI 与 Channel 参数并拦截浮点 NaN/Infinity、越界 ROI 及失配掩码；针对 8 位单通道、分通道提取及 3/4 通道 All 模式开辟零堆分配 256 桶直方图快速通道，基于精确 64 位频数加权和与中心化桶偏差计算均值、总体标准差、极值、精确中位数及 0.5 步长 MAD；针对 8S/16U/16S/32S/32F/64F 图像，通过 ArrayPool 租借双精度缓冲，采用两遍 Neumaier 补偿中心化方差（附 Chan 残差修正）彻底消除高均值低方差灾难性相消，并以 Tukey Ninther / Median-of-Three 防退化三路分区快速选择（Quickselect）求解精确中位数与 MAD。",
    TimeComplexity = "8 位图像为严格线性 O(N)；高深位/浮点图像平均线性 O(N)（N 为有效样本数，Ninther 枢轴抑制极端序列退化）",
    TypicalLatency = "1080p 8 位图像直方图快径约 1~3 ms；浮点或 16 位图像快选路径约 4~12 ms",
    SpaceComplexity = "8 位快径为 O(1)（栈上固定 256/511 桶）；高深位路径通过 ArrayPool 租借 O(N) 临时数组",
    SuitableUseCases = new[] { "结合任意掩码或矩形 ROI 的高深位/8 位图像亮度均值、高均值微弱波动对比度标准差、极值动态范围及非零像素计数测量。", "存在离群坏点或局部反光干扰时利用中位数（Median）与中位绝对偏差（MAD）进行稳健背景强度估计。" },
    UnsuitableUseCases = new[] { "需要获取多峰分布峰值、双峰谷底阈值或可视化频率分布曲线图的场景（应改用 HistogramAnalysis 算子）。" },
    KnownLimitations = new[] { "掩码二值化内部采用阈值 > 1（Cv2.Threshold 阈值为 1），因此灰度值恰为 1 的掩码像素会被归为背景（建议使用 0/255 标准二值掩码）。", "单通道模式下仅输出顶层聚合统计字段，ChannelStats 分通道字典仅在多通道 All 模式下生成。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(PixelStatisticsImageContractProvider))]
[OperatorGenerationDependency(typeof(PixelStatisticsCore))]
[OperatorGenerationDependency(typeof(PixelStatisticsImageContractProvider))]
[OperatorGenerationDependency(typeof(MeasurementRoiHelper))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorParameterRule("RoiX", ReasonCode = PixelStatisticsCore.RoiXRuleReasonCode)]
[OperatorParameterRule("RoiY", ReasonCode = PixelStatisticsCore.RoiYRuleReasonCode)]
[OperatorParameterRule("RoiW", ReasonCode = PixelStatisticsCore.RoiWRuleReasonCode)]
[OperatorParameterRule("RoiH", ReasonCode = PixelStatisticsCore.RoiHRuleReasonCode)]
[OperatorParameterRule("Channel", ReasonCode = PixelStatisticsCore.ChannelRuleReasonCode)]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!PixelStatisticsCore.TryResolveParameters(@operator, out var parameters, out var parameterError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(parameterError));
        }

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.MatReadOnly;
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!PixelStatisticsCore.TryValidateImageLayout(depthName, src.Channels(), out var imageDepth, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (imageDepth is PixelStatisticsDepth.Cv32F or PixelStatisticsDepth.Cv64F &&
            !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input floating-point image contains NaN or Infinity values."));
        }

        if (!PixelStatisticsCore.TryResolveRoi(parameters, src.Width, src.Height, out var resolvedRoi, out var roiError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));
        }

        var roi = MeasurementRoiHelper.ClipToImage(
            resolvedRoi.X,
            resolvedRoi.Y,
            resolvedRoi.Width,
            resolvedRoi.Height,
            src.Width,
            src.Height);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid"));
        }

        if (!PixelStatisticsCore.TryBuildChannelPlan(
                src.Channels(),
                parameters.Channel,
                parameters.CanonicalChannelName,
                out var channelPlan,
                out var channelError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(channelError));
        }

        try
        {
            if (!TryResolveBinaryMask(inputs, resolvedRoi, src.Width, src.Height, out var roiMask, out var maskError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(maskError));
            }

            using (roiMask)
            using (var roiMat = new Mat(src, roi))
            {
                cancellationToken.ThrowIfCancellationRequested();

                PixelStatisticsAnalysisResult analysisResult;
                string analysisError;
                bool ok;

                switch (channelPlan.Mode)
                {
                    case PixelStatisticsChannelPlanMode.SingleChannelDirect:
                        ok = TryAnalyzeMatSingleChannel(roiMat, imageDepth, roiMask, out var directSummary, out analysisError);
                        analysisResult = ok ? PixelStatisticsCore.BuildSingleChannelResult(directSummary, channelPlan) : default;
                        break;

                    case PixelStatisticsChannelPlanMode.ConvertColorToGray:
                        using (var grayMat = new Mat())
                        {
                            var conversion = roiMat.Channels() == 3
                                ? ColorConversionCodes.BGR2GRAY
                                : ColorConversionCodes.BGRA2GRAY;
                            Cv2.CvtColor(roiMat, grayMat, conversion);
                            ok = TryAnalyzeMatSingleChannel(grayMat, imageDepth, roiMask, out var graySummary, out analysisError);
                            analysisResult = ok ? PixelStatisticsCore.BuildSingleChannelResult(graySummary, channelPlan) : default;
                        }
                        break;

                    case PixelStatisticsChannelPlanMode.ExtractInterleavedComponent:
                        ok = TryAnalyzeMatInterleavedChannel(
                            roiMat,
                            imageDepth,
                            channelPlan.ComponentIndex,
                            roiMask,
                            out var compSummary,
                            out analysisError);
                        analysisResult = ok ? PixelStatisticsCore.BuildSingleChannelResult(compSummary, channelPlan) : default;
                        break;

                    case PixelStatisticsChannelPlanMode.FlattenMultiChannel:
                        ok = TryAnalyzeMatMultiChannelAll(
                            roiMat,
                            imageDepth,
                            channelPlan.SelectedChannel,
                            roiMask,
                            out analysisResult,
                            out analysisError);
                        break;

                    default:
                        return Task.FromResult(OperatorExecutionOutput.Failure("Unsupported channel analysis mode."));
                }

                if (!ok)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(analysisError));
                }

                var output = PixelStatisticsCore.CreateOutputDictionary(analysisResult);
                return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "PixelStatistics execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Pixel statistics failed: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PixelStatisticsCore.ValidateParameters(@operator);

    private bool TryResolveBinaryMask(
        Dictionary<string, object>? inputs,
        PixelStatisticsRoi resolvedRoi,
        int sourceWidth,
        int sourceHeight,
        out Mat? binaryMask,
        out string error)
    {
        binaryMask = null;
        error = string.Empty;

        if (inputs == null)
        {
            return true;
        }

        if (!TryLookupInputCaseInsensitive(inputs, "Mask", out var matchedKey, out var rawMask, out var hasConflict, out var conflictKeys))
        {
            if (hasConflict)
            {
                error = $"Mask input key conflict with differing casing: {conflictKeys}.";
                return false;
            }

            return true;
        }

        if (rawMask is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        if (!TryGetInputImage(inputs, matchedKey, out var maskWrapper) || maskWrapper == null)
        {
            error = "Mask input is invalid.";
            return false;
        }

        var maskSrc = maskWrapper.MatReadOnly;
        if (maskSrc.Empty())
        {
            error = "Mask image is empty or invalid.";
            return false;
        }

        var maskDepthName = ImageInputRuntimeContractEvaluator.ToDepthName(maskSrc.Depth());
        if (!PixelStatisticsCore.TryValidateMaskLayout(maskDepthName, maskSrc.Channels(), out error))
        {
            return false;
        }

        if (!PixelStatisticsCore.TryResolveMaskCrop(
                maskSrc.Width,
                maskSrc.Height,
                sourceWidth,
                sourceHeight,
                resolvedRoi,
                out var maskCrop,
                out error))
        {
            return false;
        }

        using var maskView = new Mat(maskSrc, new Rect(maskCrop.X, maskCrop.Y, maskCrop.Width, maskCrop.Height));
        var grayMask = new Mat();
        try
        {
            switch (maskView.Channels())
            {
                case 1:
                    maskView.CopyTo(grayMask);
                    break;
                case 3:
                    Cv2.CvtColor(maskView, grayMask, ColorConversionCodes.BGR2GRAY);
                    break;
                case 4:
                    Cv2.CvtColor(maskView, grayMask, ColorConversionCodes.BGRA2GRAY);
                    break;
                default:
                    grayMask.Dispose();
                    error = $"Unsupported Mask channel count: {maskView.Channels()}. Expected 1, 3, or 4 channels.";
                    return false;
            }

            Cv2.Threshold(grayMask, grayMask, 1, 255, ThresholdTypes.Binary);
            binaryMask = grayMask;
            grayMask = null!;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            grayMask?.Dispose();
            error = $"Mask processing failed: {ex.Message}";
            return false;
        }
    }

    private static bool TryAnalyzeMatSingleChannel(
        Mat singleChannelMat,
        PixelStatisticsDepth depth,
        Mat? binaryMask,
        out PixelStatisticsSummary summary,
        out string error)
    {
        var width = singleChannelMat.Cols;
        var height = singleChannelMat.Rows;
        var elemSize = PixelStatisticsCore.GetElementSizeBytes(depth);
        var rowBytes = checked(width * elemSize);

        if (!TryGetStridedSpanLength(height, singleChannelMat.Step(), rowBytes, out var srcStride, out var srcLen, out error))
        {
            summary = PixelStatisticsSummary.Empty;
            return false;
        }

        var hasMask = binaryMask != null && !binaryMask.Empty();
        var maskStride = 0;
        var maskLen = 0;
        if (hasMask && !TryGetStridedSpanLength(height, binaryMask!.Step(), width, out maskStride, out maskLen, out error))
        {
            summary = PixelStatisticsSummary.Empty;
            return false;
        }

        unsafe
        {
            var srcSpan = new ReadOnlySpan<byte>((void*)singleChannelMat.DataPointer, srcLen);
            var maskSpan = hasMask
                ? new ReadOnlySpan<byte>((void*)binaryMask!.DataPointer, maskLen)
                : ReadOnlySpan<byte>.Empty;
            return PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                srcSpan,
                width,
                height,
                srcStride,
                depth,
                hasMask,
                maskSpan,
                maskStride,
                out summary,
                out error);
        }
    }

    private static bool TryAnalyzeMatInterleavedChannel(
        Mat multiChannelMat,
        PixelStatisticsDepth depth,
        int componentIndex,
        Mat? binaryMask,
        out PixelStatisticsSummary summary,
        out string error)
    {
        var width = multiChannelMat.Cols;
        var height = multiChannelMat.Rows;
        var channels = multiChannelMat.Channels();
        var elemSize = PixelStatisticsCore.GetElementSizeBytes(depth);
        var rowBytes = checked(width * channels * elemSize);

        if (!TryGetStridedSpanLength(height, multiChannelMat.Step(), rowBytes, out var srcStride, out var srcLen, out error))
        {
            summary = PixelStatisticsSummary.Empty;
            return false;
        }

        var hasMask = binaryMask != null && !binaryMask.Empty();
        var maskStride = 0;
        var maskLen = 0;
        if (hasMask && !TryGetStridedSpanLength(height, binaryMask!.Step(), width, out maskStride, out maskLen, out error))
        {
            summary = PixelStatisticsSummary.Empty;
            return false;
        }

        unsafe
        {
            var srcSpan = new ReadOnlySpan<byte>((void*)multiChannelMat.DataPointer, srcLen);
            var maskSpan = hasMask
                ? new ReadOnlySpan<byte>((void*)binaryMask!.DataPointer, maskLen)
                : ReadOnlySpan<byte>.Empty;
            return PixelStatisticsCore.TryAnalyzeInterleavedChannelBuffer(
                srcSpan,
                width,
                height,
                srcStride,
                depth,
                channels,
                componentIndex,
                hasMask,
                maskSpan,
                maskStride,
                out summary,
                out error);
        }
    }

    private static bool TryAnalyzeMatMultiChannelAll(
        Mat multiChannelMat,
        PixelStatisticsDepth depth,
        string selectedChannel,
        Mat? binaryMask,
        out PixelStatisticsAnalysisResult result,
        out string error)
    {
        var width = multiChannelMat.Cols;
        var height = multiChannelMat.Rows;
        var channels = multiChannelMat.Channels();
        var elemSize = PixelStatisticsCore.GetElementSizeBytes(depth);
        var rowBytes = checked(width * channels * elemSize);

        if (!TryGetStridedSpanLength(height, multiChannelMat.Step(), rowBytes, out var srcStride, out var srcLen, out error))
        {
            result = default;
            return false;
        }

        var hasMask = binaryMask != null && !binaryMask.Empty();
        var maskStride = 0;
        var maskLen = 0;
        if (hasMask && !TryGetStridedSpanLength(height, binaryMask!.Step(), width, out maskStride, out maskLen, out error))
        {
            result = default;
            return false;
        }

        unsafe
        {
            var srcSpan = new ReadOnlySpan<byte>((void*)multiChannelMat.DataPointer, srcLen);
            var maskSpan = hasMask
                ? new ReadOnlySpan<byte>((void*)binaryMask!.DataPointer, maskLen)
                : ReadOnlySpan<byte>.Empty;
            return PixelStatisticsCore.TryAnalyzeMultiChannelAllBuffer(
                srcSpan,
                width,
                height,
                srcStride,
                depth,
                channels,
                selectedChannel,
                hasMask,
                maskSpan,
                maskStride,
                out result,
                out error);
        }
    }

    private static bool TryGetStridedSpanLength(
        int height,
        long stepBytes,
        int rowMinBytes,
        out int stride,
        out int spanLength,
        out string error)
    {
        stride = 0;
        spanLength = 0;

        if (height <= 0 || rowMinBytes <= 0 || stepBytes < rowMinBytes || stepBytes > int.MaxValue)
        {
            error = $"Invalid Mat stride geometry (height={height}, step={stepBytes}, rowBytes={rowMinBytes}).";
            return false;
        }

        var totalBytes = ((long)(height - 1) * stepBytes) + rowMinBytes;
        if (totalBytes > int.MaxValue)
        {
            error = $"Mat ROI byte span ({totalBytes}) exceeds single Span<byte> 2 GB limit.";
            return false;
        }

        stride = (int)stepBytes;
        spanLength = (int)totalBytes;
        error = string.Empty;
        return true;
    }
}
