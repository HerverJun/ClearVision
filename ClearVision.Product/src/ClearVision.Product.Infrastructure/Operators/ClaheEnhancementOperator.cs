using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "CLAHE增强",
    Description = "使用自适应直方图均衡提升局部对比度，适合低对比或光照不均的图像。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "clahe"
)]
[AlgorithmInfo(
    Name = "限制对比度自适应直方图均衡化（CLAHE）",
    CoreApi = "Cv2.CreateCLAHE / CLAHE.Apply / Cv2.CvtColor / Cv2.Split / Cv2.Merge",
    ImplementationStrategy = "将图像划分为 TileWidth×TileHeight 局部网格，在指定颜色空间的亮度通道（Lab-L、HSV-V、YCrCb-Y）、灰度图或全通道上对局部直方图做 ClipLimit 限幅裁剪与重分布，再经双线性插值消除网格块边界。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "百万像素级单通道或亮度通道增强通常在数毫秒内完成，彩色图含色彩空间往返转换开销",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "背光不均、反光或阴影遮挡场景下的工件表面低对比度划痕、字符与纹理细节增强", "内窥或暗场照明图像的局部动态范围拉伸且避免全局直方图均衡导致的过曝噪声" },
    UnsuitableUseCases = new[] { "依赖绝对灰度值进行光度立体或辐射定标测量的定量灰度分析任务", "大面积纯色极低信噪比背景（ClipLimit 偏大时仍会将传感器底噪放大为伪纹理）" },
    KnownLimitations = new[] { "底层 OpenCV CLAHE 仅支持 8 位无符号（CV_8U）和 16 位无符号（CV_16U）图像，不支持浮点型 Mat", "当彩色图像选择 ColorSpace=Gray（且 Channel=Auto）时，输出将转换为单通道灰度图像而非三通道彩色图像" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待增强局部对比度的输入图像，支持 CV_8U 或 CV_16U 位深的单通道灰度图或三通道 BGR 彩色图。")]
[OutputPort("Image", "增强图像", PortDataType.Image, Description = "完成局部自适应对比度增强后的输出图像；除 Gray 模式输出单通道灰度图外，其余模式保持原通道数。")]
[OperatorParam("ClipLimit", "裁剪限制", "double", Description = "局部直方图对比度放大限幅阈值（范围 0~40），用于截断过高直方图峰值以抑制平坦区域噪声过度放大。", DefaultValue = 2.0, Min = 0, Max = 40)]
[OperatorParam("TileWidth", "网格宽度", "int", Description = "水平方向划分的局部上下文网格列数（范围 2~64），决定单个均衡化子块的水平尺寸。", DefaultValue = 8, Min = 2, Max = 64)]
[OperatorParam("TileHeight", "网格高度", "int", Description = "垂直方向划分的局部上下文网格行数（范围 2~64），决定单个均衡化子块的垂直尺寸。", DefaultValue = 8, Min = 2, Max = 64)]
[OperatorParam("ColorSpace", "颜色空间", "enum", Description = "Channel 设为 Auto 时彩色图像的转换空间：Lab/HSV 仅增强亮度分量以保持色调，Gray 转灰度增强，All 逐通道增强。", DefaultValue = "Lab", Options = new[] { "Lab|Lab - L通道", "HSV|HSV - V通道", "Gray|灰度", "All|所有通道" })]
[OperatorParam("Channel", "目标通道", "enum", Options = new[] { "Auto|自动", "L|L通道", "V|V通道", "Y|Y通道", "All|所有通道" }, DefaultValue = "Auto", Description = "指定均衡化处理分支：Auto 遵循颜色空间参数，L/V/Y 分别强制在 Lab/HSV/YCrCb 亮度通道处理，All 对 BGR 全通道独立处理。")]
public class ClaheEnhancementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ClaheEnhancement;

    public ClaheEnhancementOperator(ILogger<ClaheEnhancementOperator> logger) : base(logger)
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

        var clipLimit = GetDoubleParam(@operator, "ClipLimit", 2.0, min: 0, max: 40);
        var tileWidth = GetIntParam(@operator, "TileWidth", 8, min: 2, max: 64);
        var tileHeight = GetIntParam(@operator, "TileHeight", 8, min: 2, max: 64);
        var colorSpace = GetStringParam(@operator, "ColorSpace", "Lab");
        var channel = GetStringParam(@operator, "Channel", "Auto");

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tileWidth, tileHeight));
        var resolution = ResolveEnhancementMode(src, colorSpace, channel);
        var dst = resolution.Mode switch
        {
            "Gray" => ApplyClaheToGray(src, clahe),
            "All" => ApplyClaheToAllChannels(src, clahe),
            "Lab" => ApplyClaheToSingleChannel(src, clahe, ColorConversionCodes.BGR2Lab, ColorConversionCodes.Lab2BGR, 0),
            "HSV" => ApplyClaheToSingleChannel(src, clahe, ColorConversionCodes.BGR2HSV, ColorConversionCodes.HSV2BGR, 2),
            "YCrCb" => ApplyClaheToSingleChannel(src, clahe, ColorConversionCodes.BGR2YCrCb, ColorConversionCodes.YCrCb2BGR, 0),
            _ => throw new InvalidOperationException($"Unsupported CLAHE mode: {resolution.Mode}")
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "ClipLimit", clipLimit },
            { "TileSize", $"{tileWidth}x{tileHeight}" },
            { "ColorSpace", colorSpace },
            { "Channel", channel },
            { "ResolvedColorSpace", resolution.ResolvedColorSpace },
            { "ResolvedChannel", resolution.ResolvedChannel }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var clipLimit = GetDoubleParam(@operator, "ClipLimit", 2.0);
        if (clipLimit < 0 || clipLimit > 40)
        {
            return ValidationResult.Invalid("ClipLimit must be between 0 and 40.");
        }

        var tileWidth = GetIntParam(@operator, "TileWidth", 8);
        if (tileWidth < 2 || tileWidth > 64)
        {
            return ValidationResult.Invalid("TileWidth must be between 2 and 64.");
        }

        var tileHeight = GetIntParam(@operator, "TileHeight", 8);
        if (tileHeight < 2 || tileHeight > 64)
        {
            return ValidationResult.Invalid("TileHeight must be between 2 and 64.");
        }

        var colorSpace = GetStringParam(@operator, "ColorSpace", "Lab").ToLowerInvariant();
        var validSpaces = new[] { "lab", "hsv", "gray", "all" };
        if (!validSpaces.Contains(colorSpace))
        {
            return ValidationResult.Invalid($"Unsupported color space: {colorSpace}");
        }

        var channel = GetStringParam(@operator, "Channel", "Auto").ToLowerInvariant();
        var validChannels = new[] { "auto", "l", "v", "y", "all" };
        if (!validChannels.Contains(channel))
        {
            return ValidationResult.Invalid($"Unsupported channel: {channel}");
        }

        return ValidationResult.Valid();
    }

    private static (string Mode, string ResolvedColorSpace, string ResolvedChannel) ResolveEnhancementMode(
        Mat src,
        string colorSpace,
        string channel)
    {
        if (src.Channels() == 1)
        {
            return ("Gray", "Gray", "Gray");
        }

        if (!channel.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            return channel.ToLowerInvariant() switch
            {
                "l" => ("Lab", "Lab", "L"),
                "v" => ("HSV", "HSV", "V"),
                "y" => ("YCrCb", "YCrCb", "Y"),
                "all" => ("All", "BGR", "All"),
                _ => throw new InvalidOperationException($"Unsupported channel: {channel}")
            };
        }

        return colorSpace.ToLowerInvariant() switch
        {
            "lab" => ("Lab", "Lab", "L"),
            "hsv" => ("HSV", "HSV", "V"),
            "gray" => ("Gray", "Gray", "Gray"),
            "all" => ("All", "BGR", "All"),
            _ => throw new InvalidOperationException($"Unsupported color space: {colorSpace}")
        };
    }

    private static Mat ApplyClaheToGray(Mat src, CLAHE clahe)
    {
        using var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        var result = new Mat();
        clahe.Apply(gray, result);
        return result;
    }

    private static Mat ApplyClaheToAllChannels(Mat src, CLAHE clahe)
    {
        if (src.Channels() == 1)
        {
            return ApplyClaheToGray(src, clahe);
        }

        Cv2.Split(src, out var channels);
        var processed = new Mat[channels.Length];

        try
        {
            for (var i = 0; i < channels.Length; i++)
            {
                processed[i] = new Mat();
                clahe.Apply(channels[i], processed[i]);
            }

            var merged = new Mat();
            Cv2.Merge(processed, merged);
            return merged;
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

    private static Mat ApplyClaheToSingleChannel(
        Mat src,
        CLAHE clahe,
        ColorConversionCodes toColorSpace,
        ColorConversionCodes fromColorSpace,
        int channelIndex)
    {
        using var converted = new Mat();
        Cv2.CvtColor(src, converted, toColorSpace);
        Cv2.Split(converted, out var channels);

        try
        {
            var enhancedChannel = new Mat();
            clahe.Apply(channels[channelIndex], enhancedChannel);
            channels[channelIndex].Dispose();
            channels[channelIndex] = enhancedChannel;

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
}
