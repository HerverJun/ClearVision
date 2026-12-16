using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "直方图均衡化",
    Description = "支持全局直方图均衡与 CLAHE，用于增强图像对比度。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "histogram",
    Keywords = new[] { "histogram", "equalization", "contrast", "clahe" }
)]
[AlgorithmInfo(
    Name = "全局直方图均衡化与自适应局部直方图均衡化",
    CoreApi = "Cv2.EqualizeHist / Cv2.CreateCLAHE / CLAHE.Apply / OperatorImageDepthHelper",
    ImplementationStrategy = "通过 OperatorImageDepthHelper 将单通道或分解通道转换至 8 位兼容域，按 Method 执行全局 EqualizeHist 或正方形网格 CLAHE 后还原至输入位深；多通道图像默认仅均衡亮度通道（Global 用 YUV-Y，CLAHE 用 Lab-L，4 通道输入先剥离 Alpha 对 BGR 处理后再合并回原 Alpha），也可开启逐通道独立均衡。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "百万像素单通道或亮度通道均衡耗时约数毫秒；非 8U 位深图像额外包含极值统计与位深往返映射开销",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "整体偏暗、偏亮或动态范围狭窄图像的全局对比度拉伸（Global 模式）", "光照梯度不均场景下兼顾亮部与暗部局部纹理细节增强（CLAHE 模式）" },
    UnsuitableUseCases = new[] { "需要严格保持原始色彩平衡却开启了 ApplyToEachChannel=true 的彩色检测场景（逐通道均衡会引起明显色相偏移）", "依赖像素绝对线性灰度比例的定量光度或密度测量任务" },
    KnownLimitations = new[] { "非 CV_8U 位深输入会先经字节兼容量化在 8 位直方图域完成均衡再映射回原位深，精细灰阶可能存在 8 位桶量化损失", "CLAHE 模式下的网格固定为 TileGridSize×TileGridSize 正方形划分（如需非对称宽高网格可使用 CLAHE增强 算子）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待增强对比度的源图像，支持单通道灰度或 3/4 通道彩色图像（非 8U 位深经字节兼容域处理后恢复原位深）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "直方图均衡化后的输出图像，保持与输入图像相同的分辨率、通道数与位深。")]
[OperatorParam("Method", "方法", "enum", Description = "直方图均衡化算法：Global 执行整图累积分布直方图均衡，CLAHE 执行限幅局部网格自适应直方图均衡。", DefaultValue = "Global", Options = new[] { "Global|全局均衡化", "CLAHE|CLAHE自适应" })]
[OperatorParam("ClipLimit", "裁剪限制", "double", Description = "仅 CLAHE 模式生效的局部直方图对比度裁剪上限（范围 0.0~100.0），用于抑制局部平坦背景的噪声放大。", DefaultValue = 2.0, Min = 0.0, Max = 100.0)]
[OperatorParam("TileGridSize", "网格大小", "int", Description = "仅 CLAHE 模式生效的正方形局部网格行列划分数量（范围 1~64，兼容旧流程 TileSize 参数）。", DefaultValue = 8, Min = 1, Max = 64)]
[OperatorParam("ApplyToEachChannel", "逐通道处理", "bool", Description = "彩色图像处理策略：false 时仅增强亮度分量（Global 在 YUV-Y，CLAHE 在 Lab-L）以保色，true 时对各通道独立均衡。", DefaultValue = false)]
public class HistogramEqualizationOperator : OperatorBase
{
    private const int DefaultTileGridSize = 8;
    private const int MinTileGridSize = 1;
    private const int MaxTileGridSize = 64;

    public override OperatorType OperatorType => OperatorType.HistogramEqualization;

    public HistogramEqualizationOperator(ILogger<HistogramEqualizationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided."));
        }

        var method = GetStringParam(@operator, "Method", "Global");
        var clipLimit = GetDoubleParam(@operator, "ClipLimit", 2.0, min: 0, max: 100);
        var tileGridSize = GetTileGridSize(@operator, clampToRange: true);
        var applyToEachChannel = GetBoolParam(@operator, "ApplyToEachChannel", false);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var dst = method.Equals("CLAHE", StringComparison.OrdinalIgnoreCase)
            ? ApplyClahe(src, clipLimit, tileGridSize, applyToEachChannel)
            : ApplyGlobalEqualization(src, applyToEachChannel);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Method", method },
            { "ClipLimit", clipLimit },
            { "TileGridSize", tileGridSize },
            { "ApplyToEachChannel", applyToEachChannel },
            { "Channels", dst.Channels() }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = GetStringParam(@operator, "Method", "Global").ToLowerInvariant();
        var validMethods = new[] { "global", "clahe" };
        if (!validMethods.Contains(method))
        {
            return ValidationResult.Invalid($"Unsupported histogram equalization method: {method}");
        }

        var clipLimit = GetDoubleParam(@operator, "ClipLimit", 2.0);
        if (clipLimit < 0 || clipLimit > 100)
        {
            return ValidationResult.Invalid("ClipLimit must be between 0 and 100.");
        }

        var tileGridSize = GetTileGridSize(@operator, clampToRange: false);
        if (tileGridSize < MinTileGridSize || tileGridSize > MaxTileGridSize)
        {
            return ValidationResult.Invalid($"TileGridSize must be between {MinTileGridSize} and {MaxTileGridSize}.");
        }

        return ValidationResult.Valid();
    }

    private int GetTileGridSize(Operator @operator, bool clampToRange)
    {
        var tileGridSize = ResolveRawTileGridSize(@operator);
        if (!clampToRange)
        {
            return tileGridSize;
        }

        return Math.Clamp(tileGridSize, MinTileGridSize, MaxTileGridSize);
    }

    private int ResolveRawTileGridSize(Operator @operator)
    {
        var hasTileGridSize = @operator.Parameters.Any(parameter =>
            string.Equals(parameter.Name, "TileGridSize", StringComparison.OrdinalIgnoreCase));
        var hasLegacyTileSize = @operator.Parameters.Any(parameter =>
            string.Equals(parameter.Name, "TileSize", StringComparison.OrdinalIgnoreCase));

        if (hasTileGridSize)
        {
            var tileGridSize = GetIntParam(@operator, "TileGridSize", DefaultTileGridSize);
            if (hasLegacyTileSize && tileGridSize == DefaultTileGridSize)
            {
                // Old flows can carry only TileSize while a default TileGridSize is seeded from metadata.
                return GetIntParam(@operator, "TileSize", DefaultTileGridSize);
            }

            return tileGridSize;
        }

        if (hasLegacyTileSize)
        {
            return GetIntParam(@operator, "TileSize", DefaultTileGridSize);
        }

        return DefaultTileGridSize;
    }

    private static Mat ApplyClahe(Mat src, double clipLimit, int tileGridSize, bool applyToEachChannel)
    {
        using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tileGridSize, tileGridSize));

        if (src.Channels() == 1)
        {
            return ApplySingleChannelByteCompatible(src, channel =>
            {
                var result = new Mat();
                clahe.Apply(channel, result);
                return result;
            });
        }

        if (applyToEachChannel)
        {
            return ApplyPerChannelByteCompatible(src, channel =>
            {
                var result = new Mat();
                clahe.Apply(channel, result);
                return result;
            });
        }

        return ApplyLumaChannelByteCompatible(src, ColorConversionCodes.BGR2Lab, ColorConversionCodes.Lab2BGR, channel =>
        {
            var result = new Mat();
            clahe.Apply(channel, result);
            return result;
        });
    }

    private static Mat ApplyGlobalEqualization(Mat src, bool applyToEachChannel)
    {
        if (src.Channels() == 1)
        {
            return ApplySingleChannelByteCompatible(src, channel =>
            {
                var result = new Mat();
                Cv2.EqualizeHist(channel, result);
                return result;
            });
        }

        if (applyToEachChannel)
        {
            return ApplyPerChannelByteCompatible(src, channel =>
            {
                var result = new Mat();
                Cv2.EqualizeHist(channel, result);
                return result;
            });
        }

        return ApplyLumaChannelByteCompatible(src, ColorConversionCodes.BGR2YUV, ColorConversionCodes.YUV2BGR, channel =>
        {
            var result = new Mat();
            Cv2.EqualizeHist(channel, result);
            return result;
        });
    }

    private static Mat ApplyPerChannelByteCompatible(Mat src, Func<Mat, Mat> processor)
    {
        Cv2.Split(src, out var channels);
        var processed = new Mat[channels.Length];

        try
        {
            for (var i = 0; i < channels.Length; i++)
            {
                processed[i] = ApplySingleChannelByteCompatible(channels[i], processor);
            }

            var result = new Mat();
            Cv2.Merge(processed, result);
            return result;
        }
        finally
        {
            foreach (var mat in channels)
            {
                mat.Dispose();
            }

            foreach (var mat in processed)
            {
                mat?.Dispose();
            }
        }
    }

    private static Mat ApplyLumaChannelByteCompatible(
        Mat src,
        ColorConversionCodes toColorSpace,
        ColorConversionCodes fromColorSpace,
        Func<Mat, Mat> processor)
    {
        if (src.Channels() == 4)
        {
            using var bgr = new Mat();
            Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
            using var alpha = new Mat();
            Cv2.ExtractChannel(src, alpha, 3);
            using var processedBgr = ApplyLumaChannelByteCompatible(bgr, toColorSpace, fromColorSpace, processor);

            Cv2.Split(processedBgr, out var bgrChannels);
            try
            {
                var bgraResult = new Mat();
                Cv2.Merge([bgrChannels[0], bgrChannels[1], bgrChannels[2], alpha], bgraResult);
                return bgraResult;
            }
            finally
            {
                foreach (var mat in bgrChannels)
                {
                    mat.Dispose();
                }
            }
        }

        if (src.Channels() != 3)
        {
            throw new InvalidOperationException($"Unsupported image channel count for luma equalization: {src.Channels()}. Expected 1, 3, or 4 channels.");
        }

        using var converted = new Mat();
        Cv2.CvtColor(src, converted, toColorSpace);
        Cv2.Split(converted, out var channels);

        try
        {
            using var processedLuma = ApplySingleChannelByteCompatible(channels[0], processor);
            channels[0].Dispose();
            channels[0] = processedLuma.Clone();

            using var merged = new Mat();
            Cv2.Merge(channels, merged);

            var result = new Mat();
            Cv2.CvtColor(merged, result, fromColorSpace);
            return result;
        }
        finally
        {
            foreach (var mat in channels)
            {
                mat.Dispose();
            }
        }
    }

    private static Mat ApplySingleChannelByteCompatible(Mat src, Func<Mat, Mat> processor)
    {
        using var byteCompatible = OperatorImageDepthHelper.ConvertSingleChannelToByte(src, out _, out _);
        using var processedByte = processor(byteCompatible);
        return OperatorImageDepthHelper.RestoreByteImageToSourceDepth(processedByte, src);
    }
}
