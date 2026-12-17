// ImageComposeOperator.cs
// 图像拼接合成算子
// 按布局规则将多张图像组合为一张输出
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像组合",
    Description = "通过拼接、网格或通道合并方式组合多张图像。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "compose",
    Keywords = new[] { "compose", "concat", "grid", "merge channels" }
)]
[AlgorithmInfo(
    Name = "多图画布排版拼接与多通道合并",
    CoreApi = "Cv2.CvtColor / Mat.CopyTo / Cv2.Merge",
    ImplementationStrategy = "收集 2~4 幅输入图像：在水平、垂直或 2 列网格模式下分配填充背景色的 CV_8UC3 目标画布，将 1/3/4 通道输入统一转为三通道 BGR 后按间距 ROI 拷贝；在通道合并模式下取前 3 幅同尺寸图像转为单通道灰度（同位深输入无损保留原位深并按同位深补黑通道，仅在输入位深不一致时统一归一化至 CV_8UC1）执行 Cv2.Merge。",
    TimeComplexity = "O(W_out×H_out×3)",
    TypicalLatency = "主要由画布初始化、单/三通道转换及 ROI 内存块拷贝决定，常规多图排版耗时约 1~4 毫秒",
    SpaceComplexity = "O(W_out×H_out×3)",
    SuitableUseCases = new[] { "多工位相机画面、原图与处理结果图的并排（Horizontal/Vertical）或 2×2 四宫格（Grid）检测看板合成", "将不同角度光源或不同波段采集的 2~3 幅同尺寸单通道图像合并为伪彩色三通道图像（ChannelMerge）" },
    UnsuitableUseCases = new[] { "存在重叠视场且需要特征点配准与接缝羽化融合的全景拼接（应使用图像拼接算子）", "16 位或 32 位浮点高精度图像的无损排版或 4 通道输出合并（空间排版画布固定为 CV_8UC3，通道合并固定输出 3 通道）" },
    KnownLimitations = new[] { "Horizontal/Vertical/Grid 模式固定创建 CV_8UC3 画布，1 通道或 4 通道输入会自动转换为 3 通道 BGR（丢弃 Alpha 通道）", "ChannelMerge 模式要求参与合并的图像尺寸严格一致，最多只取前 3 幅输入（忽略 Image4）；同位深输入无损保留原始位深（如 CV_16UC3），仅当多幅输入位深混用不一致时统一按 min-max 归一化至 8 位（CV_8UC3），不足 3 幅时按合并位深填充全零黑通道" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ImageComposeImageContractProvider))]
[InputPort("Image1", "输入图像1", PortDataType.Image, IsRequired = true, Description = "参与排版或作为合并第 1 通道（B 通道）的首幅必填输入图像（支持 8U/16U/32F 1/3/4 通道）。")]
[InputPort("Image2", "输入图像2", PortDataType.Image, IsRequired = true, Description = "参与排版或作为合并第 2 通道（G 通道）的第二幅必填输入图像（通道合并时尺寸须与图像1一致）。")]
[InputPort("Image3", "输入图像3", PortDataType.Image, IsRequired = false, Description = "可选的第三幅输入图像；在通道合并模式下作为第 3 通道（R 通道），未提供时自动补全黑通道。")]
[InputPort("Image4", "输入图像4", PortDataType.Image, IsRequired = false, Description = "可选的第四幅输入图像，参与水平、垂直或 2×2 网格排版；在 ChannelMerge 模式下被忽略。")]
[OutputPort("Image", "组合图像", PortDataType.Image, Description = "按所选布局模式排版拼接（CV_8UC3）或多通道合并（同位深输入无损保留原始位深的 3 通道图像，混用位深时输出 CV_8UC3）生成的输出图像。")]
[OperatorParam("Mode", "Mode", "enum", Description = "组合布局方式：Horizontal 水平并排，Vertical 垂直堆叠，Grid 固定 2 列网格排列，ChannelMerge 取前 3 幅灰度合并为 BGR。", DefaultValue = "Horizontal", Options = new[] { "Horizontal|水平拼接", "Vertical|垂直拼接", "Grid|双列网格", "ChannelMerge|多通道合并" })]
[OperatorParam("Padding", "Padding", "int", Description = "水平、垂直或网格排版模式下相邻子图像之间的间隔像素宽度（单位 px，范围 0~1000；ChannelMerge 模式下忽略）。", DefaultValue = 0, Min = 0, Max = 1000)]
[OperatorParam("BackgroundColor", "Background Color", "string", Description = "空间排版模式下间隔区域与尺寸留白处的填充颜色，采用 #RRGGBB 六位十六进制格式（默认 #000000 黑色）。", DefaultValue = "#000000")]
public class ImageComposeOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageCompose;

    public ImageComposeOperator(ILogger<ImageComposeOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image1", out var image1) || image1 == null ||
            !TryGetInputImage(inputs, "Image2", out var image2) || image2 == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image1 and Image2 are required"));
        }

        var images = new List<Mat> { image1.GetMat(), image2.GetMat() };
        if (TryGetInputImage(inputs, "Image3", out var image3) && image3 != null)
        {
            images.Add(image3.GetMat());
        }

        if (TryGetInputImage(inputs, "Image4", out var image4) && image4 != null)
        {
            images.Add(image4.GetMat());
        }

        if (images.Any(m => m.Empty()))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("One or more input images are invalid"));
        }

        var mode = GetStringParam(@operator, "Mode", "Horizontal");
        var padding = GetIntParam(@operator, "Padding", 0, 0, 1000);
        var bgColor = ParseColor(GetStringParam(@operator, "BackgroundColor", "#000000"));

        Mat result = mode.ToLowerInvariant() switch
        {
            "horizontal" => ComposeHorizontal(images, padding, bgColor),
            "vertical" => ComposeVertical(images, padding, bgColor),
            "grid" => ComposeGrid(images, padding, bgColor),
            "channelmerge" => ComposeChannels(images),
            _ => throw new InvalidOperationException("Unsupported compose mode")
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(result)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "Mode", "Horizontal");
        var validModes = new[] { "Horizontal", "Vertical", "Grid", "ChannelMerge" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Mode must be Horizontal, Vertical, Grid or ChannelMerge");
        }

        var padding = GetIntParam(@operator, "Padding", 0);
        if (padding < 0)
        {
            return ValidationResult.Invalid("Padding must be >= 0");
        }

        return ValidationResult.Valid();
    }

    private static Mat ComposeHorizontal(IReadOnlyList<Mat> images, int padding, Scalar bg)
    {
        var width = images.Sum(i => i.Width) + padding * (images.Count - 1);
        var height = images.Max(i => i.Height);
        var result = new Mat(height, width, MatType.CV_8UC3, bg);

        var x = 0;
        foreach (var img in images)
        {
            using var bgr = EnsureBgr(img);
            using var roi = new Mat(result, new Rect(x, 0, bgr.Width, bgr.Height));
            bgr.CopyTo(roi);
            x += img.Width + padding;
        }

        return result;
    }

    private static Mat ComposeVertical(IReadOnlyList<Mat> images, int padding, Scalar bg)
    {
        var width = images.Max(i => i.Width);
        var height = images.Sum(i => i.Height) + padding * (images.Count - 1);
        var result = new Mat(height, width, MatType.CV_8UC3, bg);

        var y = 0;
        foreach (var img in images)
        {
            using var bgr = EnsureBgr(img);
            using var roi = new Mat(result, new Rect(0, y, bgr.Width, bgr.Height));
            bgr.CopyTo(roi);
            y += img.Height + padding;
        }

        return result;
    }

    private static Mat ComposeGrid(IReadOnlyList<Mat> images, int padding, Scalar bg)
    {
        var cols = 2;
        var rows = (int)Math.Ceiling(images.Count / 2.0);
        var cellW = images.Max(i => i.Width);
        var cellH = images.Max(i => i.Height);

        var width = cols * cellW + padding * (cols - 1);
        var height = rows * cellH + padding * (rows - 1);
        var result = new Mat(height, width, MatType.CV_8UC3, bg);

        for (var i = 0; i < images.Count; i++)
        {
            var r = i / cols;
            var c = i % cols;
            var x = c * (cellW + padding);
            var y = r * (cellH + padding);
            using var bgr = EnsureBgr(images[i]);
            using var roi = new Mat(result, new Rect(x, y, bgr.Width, bgr.Height));
            bgr.CopyTo(roi);
        }

        return result;
    }

    private static Mat ComposeChannels(IReadOnlyList<Mat> images)
    {
        var targetSize = images[0].Size();
        if (images.Take(3).Any(img => img.Size() != targetSize))
        {
            throw new InvalidOperationException("Channel compose requires all input images to have identical dimensions.");
        }

        var channels = new List<Mat>(3);
        try
        {
            foreach (var img in images.Take(3))
            {
                channels.Add(OperatorImageDepthHelper.EnsureSingleChannelGray(img));
            }

            var firstDepth = channels[0].Depth();
            var hasMixedDepths = channels.Any(c => c.Depth() != firstDepth);
            var targetDepth = hasMixedDepths ? MatType.CV_8U : firstDepth;

            if (hasMixedDepths)
            {
                for (var i = 0; i < channels.Count; i++)
                {
                    if (channels[i].Depth() != MatType.CV_8U)
                    {
                        var converted = OperatorImageDepthHelper.ConvertSingleChannelToByte(channels[i], out _, out _);
                        channels[i].Dispose();
                        channels[i] = converted;
                    }
                }
            }

            var zeroChannelType = MatType.MakeType(targetDepth, 1);
            while (channels.Count < 3)
            {
                channels.Add(new Mat(targetSize.Height, targetSize.Width, zeroChannelType, Scalar.All(0)));
            }

            var merged = new Mat();
            Cv2.Merge(channels.ToArray(), merged);
            return merged;
        }
        finally
        {
            foreach (var c in channels)
            {
                c.Dispose();
            }
        }
    }

    private static Mat EnsureBgr(Mat src)
    {
        return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
    }

    private static Scalar ParseColor(string value)
    {
        var text = value?.Trim() ?? "#000000";
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length != 6)
        {
            return Scalar.Black;
        }

        if (!byte.TryParse(text[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) ||
            !byte.TryParse(text[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) ||
            !byte.TryParse(text[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Scalar.Black;
        }

        return new Scalar(b, g, r);
    }
}
