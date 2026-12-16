// ImageNormalizeOperator.cs
// 图像归一化算子
// 对图像像素进行范围或分布归一化处理
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像归一化",
    Description = "MinMax 映射像素范围；ZScore 返回均值约 0、总体标准差约 1 的浮点标准分。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "normalize",
    Keywords = new[] { "normalize", "minmax", "zscore", "standard score", "equalize" },
    Version = "1.0.3"
)]
[OperatorImageContractProvider(typeof(ImageNormalizeImageContractProvider))]
[OperatorParameterRule("Method", ReasonCode = "IMAGE_NORMALIZE_METHOD")]
[OperatorParameterRule("Alpha", DisabledWhenAll = new[] { "Method!=MinMax" }, HiddenWhenAll = new[] { "Method!=MinMax" }, IgnoredWhenAll = new[] { "Method!=MinMax" }, ReasonCode = "IMAGE_NORMALIZE_RANGE_ONLY_FOR_MINMAX")]
[OperatorParameterRule("Beta", DisabledWhenAll = new[] { "Method!=MinMax" }, HiddenWhenAll = new[] { "Method!=MinMax" }, IgnoredWhenAll = new[] { "Method!=MinMax" }, ReasonCode = "IMAGE_NORMALIZE_RANGE_ONLY_FOR_MINMAX")]
[OperatorParameterRule("ColorMode", ReasonCode = "IMAGE_NORMALIZE_COLOR_MODE")]
[OperatorOutputRule("Image", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("Method", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("ColorMode", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("Channels", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("OutputMatType", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("SigmaDegenerate", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行范围或统计分布归一化的输入图像，支持 1 通道灰度图或 3/4 通道彩色图（ZScore 模式要求所有像素值有限）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "归一化结果图像：MinMax 保留输入位深与通道数，ZScore 输出单精度浮点，Histogram 输出 8 位无符号图像。")]
[OutputPort("Method", "实际归一化方法", PortDataType.String, Description = "本次执行实际采用的归一化算法名称（MinMax、ZScore 或 Histogram）。")]
[OutputPort("ColorMode", "实际颜色模式", PortDataType.String, Description = "实际生效的通道归一化模式：单通道输入固定返回 Gray，多通道彩色输入返回 LumaOnly 或 PerChannel。")]
[OutputPort("Channels", "输出通道数", PortDataType.Integer, Description = "归一化输出图像的通道数量（1、3 或 4）。")]
[OutputPort("OutputMatType", "输出 Mat 类型", PortDataType.String, Description = "输出图像的 OpenCV MatType 类型标识（如 CV_8UC1、CV_8UC4、CV_16UC3、CV_32FC1、CV_32FC3 等）。")]
[OutputPort("SigmaDegenerate", "标准差退化", PortDataType.Boolean, Description = "ZScore 模式下的标准差退化标记：任一处理通道标准差小于等于 1e-6 时输出全零浮点图并标记为 true。")]
[OperatorParam("Method", "Method", "enum", Description = "MinMax 按目标范围映射；ZScore 返回浮点标准分；Histogram 执行 8 位直方图均衡。", DefaultValue = "MinMax", Options = new[] { "MinMax|极值范围映射", "ZScore|标准分归一化", "Histogram|直方图均衡" })]
[OperatorParam("Alpha", "Alpha", "double", Description = "仅用于 MinMax 的目标下界。", DefaultValue = 0.0, Min = -10000.0, Max = 10000.0)]
[OperatorParam("Beta", "Beta", "double", Description = "仅用于 MinMax 的目标上界。", DefaultValue = 255.0, Min = -10000.0, Max = 10000.0)]
[OperatorParam("ColorMode", "Color Mode", "enum", Description = "PerChannel 独立处理各通道；彩色 ZScore 不支持 LumaOnly，需显式选择 PerChannel。", DefaultValue = "LumaOnly", Options = new[] { "LumaOnly|仅亮度通道", "PerChannel|逐通道独立处理" })]
[AlgorithmInfo(
    Name = "极值范围归一化、浮点标准分（Z-Score）与直方图归一化",
    CoreApi = "Cv2.Normalize / Cv2.MeanStdDev / Cv2.Subtract / Cv2.Divide / Cv2.EqualizeHist",
    ImplementationStrategy = "MinMax 调用 Cv2.Normalize 映射至目标区间（默认 0~255 参数下 16U 自动映射 0~65535、浮点自动映射 0~1）；ZScore 先用 Cv2.CheckRange 校验输入有限，再在 CV_32F 域按 z=(x-mean)/sigma 计算（sigma<=1e-6 时输出全零）；Histogram 在 8 位域执行直方图均衡；4 通道输入在 LumaOnly 下先剥离 Alpha 对 BGR 执行 YUV 亮度归一化后再合并回 Alpha。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "百万像素图像单通道或多通道归一化耗时通常在 1~5 毫秒以内",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "将不同曝光、位深或动态范围的图像经 MinMax 映射至统一显示区间或下游固定阈值契约范围", "深度学习推理、相关性度量或浮点特征提取前使用 ZScore 消除全局均值偏移与对比度尺度差异" },
    UnsuitableUseCases = new[] { "画面中存在孤立极亮反光噪点或坏点时的全局 MinMax 归一化（单个异常极值会严重压缩正常灰度区间）", "双通道复数图像输入（当前仅支持 1/3/4 通道图像）" },
    KnownLimitations = new[] { "Histogram 模式会将非 CV_8U 输入量化转换至 8 位无符号域执行直方图均衡，输出降为 8 位深度", "多通道彩色图像在 ZScore 模式下不支持 ColorMode=LumaOnly（因亮度转 CV_32F 后与原 U/V 通道位深不一致），彩色 ZScore 需选择 PerChannel" },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class ImageNormalizeOperator : OperatorBase
{
    private const double SigmaEpsilon = 1e-6;
    private const string NonFiniteZScoreInputError = "IMAGE_NORMALIZE_NONFINITE_INPUT: input contains NaN or Infinity.";

    private readonly record struct NormalizationResult(Mat Image, bool SigmaDegenerate);

    public override OperatorType OperatorType => OperatorType.ImageNormalize;

    public ImageNormalizeOperator(ILogger<ImageNormalizeOperator> logger) : base(logger)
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

        var method = GetStringParam(@operator, "Method", "MinMax");
        var alpha = 0.0;
        var beta = 255.0;
        if (method.Equals("MinMax", StringComparison.OrdinalIgnoreCase))
        {
            alpha = GetDoubleParam(@operator, "Alpha", 0.0, -10000.0, 10000.0);
            beta = GetDoubleParam(@operator, "Beta", 255.0, -10000.0, 10000.0);
        }

        var colorMode = GetStringParam(@operator, "ColorMode", "LumaOnly");

        if (method.Equals("ZScore", StringComparison.OrdinalIgnoreCase) &&
            !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(NonFiniteZScoreInputError));
        }

        NormalizationResult normalization;
        try
        {
            if (src.Channels() == 1)
            {
                normalization = NormalizeSingleChannel(src, method, alpha, beta);
            }
            else if (src.Channels() is 3 or 4)
            {
                normalization = colorMode.Equals("PerChannel", StringComparison.OrdinalIgnoreCase)
                    ? ApplyPerChannel(src, channel => NormalizeSingleChannel(channel, method, alpha, beta))
                    : colorMode.Equals("LumaOnly", StringComparison.OrdinalIgnoreCase)
                        ? ApplyLumaChannel(src, channel => NormalizeSingleChannel(channel, method, alpha, beta))
                        : throw new InvalidOperationException("Unsupported color mode");
            }
            else
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Only 1-channel, 3-channel, and 4-channel images are supported"));
            }
        }
        catch (NonFiniteZScoreInputException)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(NonFiniteZScoreInputError));
        }

        var result = normalization.Image;
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(result, new Dictionary<string, object>
        {
            { "Method", method },
            { "ColorMode", src.Channels() == 1 ? "Gray" : colorMode },
            { "Channels", result.Channels() },
            { "OutputMatType", result.Type().ToString() },
            { "SigmaDegenerate", normalization.SigmaDegenerate }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = GetStringParam(@operator, "Method", "MinMax");
        var validMethods = new[] { "MinMax", "ZScore", "Histogram" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be MinMax, ZScore or Histogram");
        }

        var colorMode = GetStringParam(@operator, "ColorMode", "LumaOnly");
        var validColorModes = new[] { "LumaOnly", "PerChannel" };
        if (!validColorModes.Contains(colorMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ColorMode must be LumaOnly or PerChannel");
        }

        return ValidationResult.Valid();
    }

    private static NormalizationResult NormalizeSingleChannel(Mat src, string method, double alpha, double beta)
    {
        return method.ToLowerInvariant() switch
        {
            "minmax" => NormalizeMinMax(src, alpha, beta),
            "zscore" => NormalizeZScore(src),
            "histogram" => NormalizeHistogram(src),
            _ => throw new InvalidOperationException("Unsupported normalize method")
        };
    }

    private static NormalizationResult NormalizeMinMax(Mat src, double alpha, double beta)
    {
        var (resolvedAlpha, resolvedBeta) = ResolveTargetRange(src, alpha, beta);
        var normalized = new Mat();
        Cv2.Normalize(src, normalized, resolvedAlpha, resolvedBeta, NormTypes.MinMax, GetMatchingSingleChannelType(src));
        return new NormalizationResult(normalized, SigmaDegenerate: false);
    }

    private static NormalizationResult NormalizeZScore(Mat src)
    {
        using var src32 = new Mat();
        src.ConvertTo(src32, MatType.CV_32FC1);
        Cv2.MeanStdDev(src32, out var mean, out var stddev);
        var sigma = stddev.Val0;

        if (!double.IsFinite(mean.Val0) || !double.IsFinite(sigma))
        {
            throw new NonFiniteZScoreInputException();
        }

        if (sigma <= SigmaEpsilon)
        {
            return new NormalizationResult(
                new Mat(src.Rows, src.Cols, MatType.CV_32FC1, Scalar.All(0)),
                SigmaDegenerate: true);
        }

        using var centered = new Mat();
        Cv2.Subtract(src32, new Scalar(mean.Val0), centered);
        var z = new Mat();
        Cv2.Divide(centered, new Scalar(sigma), z);
        return new NormalizationResult(z, SigmaDegenerate: false);
    }

    private sealed class NonFiniteZScoreInputException : Exception
    {
    }

    private static NormalizationResult NormalizeHistogram(Mat src)
    {
        using var byteChannel = ConvertToByteChannel(src);
        var normalized = new Mat();
        Cv2.EqualizeHist(byteChannel, normalized);
        return new NormalizationResult(normalized, SigmaDegenerate: false);
    }

    private static Mat ConvertToByteChannel(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return src.Clone();
        }

        var normalized = new Mat();
        Cv2.Normalize(src, normalized, 0, 255, NormTypes.MinMax, MatType.CV_8UC1);
        return normalized;
    }

    private static NormalizationResult ApplyPerChannel(Mat src, Func<Mat, NormalizationResult> processor)
    {
        Cv2.Split(src, out var channels);
        var processed = new Mat[channels.Length];
        var sigmaDegenerate = false;

        try
        {
            for (var i = 0; i < channels.Length; i++)
            {
                var channelResult = processor(channels[i]);
                processed[i] = channelResult.Image;
                sigmaDegenerate |= channelResult.SigmaDegenerate;
            }

            var result = new Mat();
            Cv2.Merge(processed, result);
            return new NormalizationResult(result, sigmaDegenerate);
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }

            foreach (var channel in processed)
            {
                channel?.Dispose();
            }
        }
    }

    private static NormalizationResult ApplyLumaChannel(Mat src, Func<Mat, NormalizationResult> processor)
    {
        return ApplyLumaChannel(src, processor, allowByteFallback: true);
    }

    private static NormalizationResult ApplyLumaChannel(Mat src, Func<Mat, NormalizationResult> processor, bool allowByteFallback)
    {
        if (src.Channels() == 4)
        {
            using var bgr = new Mat();
            Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
            using var alpha = new Mat();
            Cv2.ExtractChannel(src, alpha, 3);

            var bgrNormalization = ApplyLumaChannel(bgr, processor, allowByteFallback);
            using var processedBgr = bgrNormalization.Image;
            using var compatibleAlpha = processedBgr.Depth() == alpha.Depth()
                ? alpha.Clone()
                : ConvertToByteCompatibleImage(alpha);

            Cv2.Split(processedBgr, out var bgrChannels);
            try
            {
                var bgraResult = new Mat();
                Cv2.Merge([bgrChannels[0], bgrChannels[1], bgrChannels[2], compatibleAlpha], bgraResult);
                return new NormalizationResult(bgraResult, bgrNormalization.SigmaDegenerate);
            }
            finally
            {
                foreach (var channel in bgrChannels)
                {
                    channel.Dispose();
                }
            }
        }

        if (src.Channels() != 3)
        {
            throw new InvalidOperationException($"Unsupported image channel count for luma normalization: {src.Channels()}. Expected 3 or 4 channels.");
        }

        using var yuv = new Mat();
        Cv2.CvtColor(src, yuv, ColorConversionCodes.BGR2YUV);
        Cv2.Split(yuv, out var channels);

        try
        {
            var lumaResult = processor(channels[0]);
            using var processedLuma = lumaResult.Image;
            if (processedLuma.Type() != channels[0].Type())
            {
                if (!allowByteFallback || processedLuma.Depth() != MatType.CV_8U)
                {
                    throw new InvalidOperationException("Luma-only normalization requires matching channel depths before merge.");
                }

                // When luma normalization collapses to 8-bit, re-run on an 8-bit color view so Y/U/V stay merge-compatible.
                using var byteSrc = ConvertToByteCompatibleImage(src);
                return ApplyLumaChannel(byteSrc, processor, allowByteFallback: false);
            }

            channels[0].Dispose();
            channels[0] = processedLuma.Clone();

            using var merged = new Mat();
            Cv2.Merge(channels, merged);

            var result = new Mat();
            Cv2.CvtColor(merged, result, ColorConversionCodes.YUV2BGR);
            return new NormalizationResult(result, lumaResult.SigmaDegenerate);
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static Mat ConvertToByteCompatibleImage(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return src.Clone();
        }

        var converted = new Mat();
        var targetType = MatType.MakeType(MatType.CV_8U, src.Channels());

        switch (src.Depth())
        {
            case MatType.CV_16U:
                src.ConvertTo(converted, targetType, 1.0 / 256.0);
                break;
            case MatType.CV_32F:
            case MatType.CV_64F:
                var (floatMin, floatMax) = GetGlobalMinMax(src);
                if (floatMin >= 0d && floatMax <= 1d)
                {
                    src.ConvertTo(converted, targetType, 255.0);
                }
                else if (floatMin >= 0d && floatMax <= 255d)
                {
                    src.ConvertTo(converted, targetType);
                }
                else
                {
                    ConvertToByteCompatibleImageWithRangeNormalization(src, converted, targetType, floatMin, floatMax);
                }

                break;
            default:
                var (minValue, maxValue) = GetGlobalMinMax(src);
                ConvertToByteCompatibleImageWithRangeNormalization(src, converted, targetType, minValue, maxValue);
                break;
        }

        return converted;
    }

    private static void ConvertToByteCompatibleImageWithRangeNormalization(Mat src, Mat dst, MatType targetType, double minValue, double maxValue)
    {
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
        {
            throw new InvalidOperationException("Input image contains non-finite values and cannot be converted to 8-bit color.");
        }

        if (maxValue <= minValue)
        {
            src.ConvertTo(dst, targetType, 0.0, 0.0);
            return;
        }

        var scale = 255.0 / (maxValue - minValue);
        var shift = -minValue * scale;
        src.ConvertTo(dst, targetType, scale, shift);
    }

    private static (double Min, double Max) GetGlobalMinMax(Mat src)
    {
        if (src.Channels() == 1)
        {
            double minValue;
            double maxValue;
            Cv2.MinMaxLoc(src, out minValue, out maxValue);
            return (minValue, maxValue);
        }

        Cv2.Split(src, out var channels);
        try
        {
            double minValue = double.PositiveInfinity;
            double maxValue = double.NegativeInfinity;

            foreach (var channel in channels)
            {
                double channelMin;
                double channelMax;
                Cv2.MinMaxLoc(channel, out channelMin, out channelMax);
                minValue = Math.Min(minValue, channelMin);
                maxValue = Math.Max(maxValue, channelMax);
            }

            return (minValue, maxValue);
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static (double Alpha, double Beta) ResolveTargetRange(Mat src, double alpha, double beta)
    {
        if (Math.Abs(alpha) > 1e-9 || Math.Abs(beta - 255.0) > 1e-9)
        {
            return (alpha, beta);
        }

        return src.Depth() switch
        {
            MatType.CV_16U => (0.0, ushort.MaxValue),
            MatType.CV_32F or MatType.CV_64F => (0.0, 1.0),
            _ => (alpha, beta)
        };
    }

    private static MatType GetMatchingSingleChannelType(Mat src)
    {
        return src.Depth() switch
        {
            MatType.CV_8U => MatType.CV_8UC1,
            MatType.CV_16U => MatType.CV_16UC1,
            MatType.CV_32F => MatType.CV_32FC1,
            MatType.CV_64F => MatType.CV_64FC1,
            _ => MatType.CV_8UC1
        };
    }
}
