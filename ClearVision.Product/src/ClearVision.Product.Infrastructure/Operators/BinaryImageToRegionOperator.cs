using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "二值图转区域",
    Description = "将二值图、掩膜或灰度阈值结果转换为像素区域 Region，供区域形态学和区域布尔算子使用。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "binary-image-to-region",
    Keywords = new[] { "二值图转区域", "图像转区域", "掩膜", "Region", "mask", "binary", "image-to-region", "RLE" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二值掩膜转游程编码区域",
    CoreApi = "Cv2.Threshold -> Cv2.BitwiseNot(可选) -> Region.FromMat -> Region.MergeAdjacentRuns",
    ImplementationStrategy = "将输入图像转为单通道灰度后按非零或指定阈值二值化（可选极性反转），扫描前景像素构建水平游程编码（RLE）Region 并合并相邻游程，同时生成半透明绿色叠加预览图。",
    TimeComplexity = "O(W*H)",
    TypicalLatency = "1080p 图像通常 2~5 ms（含彩色可视化叠加）",
    SpaceComplexity = "O(W*H + R)（R 为水平游程数量）",
    SuitableUseCases = new[] { "将上游阈值分割、边缘或掩膜图像转换为紧凑的 RLE Region，供区域形态学与区域布尔运算使用。", "需要精确统计前景像素面积并获取可视化区域覆盖预览的桥接节点。" },
    UnsuitableUseCases = new[] { "未经平滑的强椒盐噪声图像（会产生大量零散单像素游程，增加下游区域运算开销）。", "需要直接输出多连通域独立特征列表的场景（应改用 BlobAnalysis 算子）。" },
    KnownLimitations = new[] { "Threshold 模式内部调用 8 位阈值截断，非单通道图像会先按 BGR/BGRA 转灰度或提取首通道。", "每次执行均会克隆并绘制彩色叠加可视化图，纯后台无界面链路仍有可视化分配开销。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "二值图/掩膜", PortDataType.Image, IsRequired = true, Description = "待转换的二值图、掩膜或灰度阈值图像。")]
[OutputPort("Region", "像素区域", PortDataType.Region, Description = "由前景像素生成的 Region/像素区域，可直接连接区域形态学算子。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "Region 叠加显示结果，仅用于预览与参考。")]
[OutputPort("Area", "区域面积", PortDataType.Integer, Description = "Region 包含的前景像素数量。")]
[OperatorParam("ForegroundMode", "Foreground Mode", "enum", DefaultValue = "NonZero", Options = new[] { "NonZero|非零像素", "Threshold|大于等于阈值" }, Description = "前景判定模式：NonZero 将所有灰度 > 0 的像素视为前景，Threshold 将灰度 >= Threshold 的像素视为前景。")]
[OperatorParam("Threshold", "Threshold", "int", DefaultValue = 1, Min = 0, Max = 255, Description = "在 Threshold 模式下生效的前景最小灰度阈值（0~255，灰度 >= 该值的像素归入区域；设为 0 时全图像素均归入前景）。")]
[OperatorParam("Invert", "Invert Foreground", "bool", DefaultValue = false, Description = "是否在生成游程编码 Region 前反转前景与背景极性（开启后提取原背景像素构成区域）。")]
public sealed class BinaryImageToRegionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BinaryImageToRegion;

    public BinaryImageToRegionOperator(ILogger<BinaryImageToRegionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("BinaryImageToRegion 需要 Image/图像输入。"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is empty."));
        }

        var foregroundMode = NormalizeForegroundMode(GetStringParam(@operator, "ForegroundMode", "NonZero"));
        var threshold = GetIntParam(@operator, "Threshold", 1, 0, 255);
        var invert = GetBoolParam(@operator, "Invert", false);

        using var gray = CreateGrayMat(src);
        using var binary = new Mat();
        if (foregroundMode.Equals("Threshold", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.Threshold(gray, binary, threshold - 1, 255, ThresholdTypes.Binary);
        }
        else
        {
            Cv2.Threshold(gray, binary, 0, 255, ThresholdTypes.Binary);
        }

        if (invert)
        {
            Cv2.BitwiseNot(binary, binary);
        }

        var region = Region.FromMat(binary, threshold: 1).MergeAdjacentRuns();
        var visualization = CreateVisualization(src, binary, region);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Area"] = region.Area,
            ["RunCount"] = region.RunLengths.Count,
            ["ForegroundMode"] = foregroundMode,
            ["Threshold"] = threshold,
            ["Invert"] = invert
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var foregroundMode = GetStringParam(@operator, "ForegroundMode", "NonZero");
        if (!IsSupportedForegroundMode(foregroundMode))
        {
            return ValidationResult.Invalid("ForegroundMode must be NonZero or Threshold.");
        }

        var threshold = GetIntParam(@operator, "Threshold", 1);
        if (threshold is < 0 or > 255)
        {
            return ValidationResult.Invalid("Threshold must be between 0 and 255.");
        }

        return ValidationResult.Valid();
    }

    private static string NormalizeForegroundMode(string? value)
    {
        return string.Equals(value?.Trim(), "Threshold", StringComparison.OrdinalIgnoreCase)
            ? "Threshold"
            : "NonZero";
    }

    private static bool IsSupportedForegroundMode(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ||
            normalized.Equals("NonZero", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Threshold", StringComparison.OrdinalIgnoreCase);
    }

    private static Mat CreateGrayMat(Mat src)
    {
        var gray = new Mat();
        var channels = src.Channels();
        if (channels == 1)
        {
            src.CopyTo(gray);
        }
        else if (channels == 3)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }
        else if (channels == 4)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
        }
        else
        {
            Cv2.ExtractChannel(src, gray, 0);
        }

        return gray;
    }

    private static Mat CreateVisualization(Mat src, Mat binary, Region region)
    {
        using var color = CreateColorMat(src);
        var visualization = color.Clone();
        using var overlay = color.Clone();
        overlay.SetTo(new Scalar(0, 255, 0), binary);
        Cv2.AddWeighted(overlay, 0.35, visualization, 0.65, 0, visualization);
        Cv2.PutText(
            visualization,
            $"Region area: {region.Area}",
            new Point(10, 30),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(0, 255, 0),
            2);
        return visualization;
    }

    private static Mat CreateColorMat(Mat src)
    {
        var color = new Mat();
        var channels = src.Channels();
        if (channels == 1)
        {
            Cv2.CvtColor(src, color, ColorConversionCodes.GRAY2BGR);
        }
        else if (channels == 3)
        {
            src.CopyTo(color);
        }
        else if (channels == 4)
        {
            Cv2.CvtColor(src, color, ColorConversionCodes.BGRA2BGR);
        }
        else
        {
            using var gray = new Mat();
            Cv2.ExtractChannel(src, gray, 0);
            Cv2.CvtColor(gray, color, ColorConversionCodes.GRAY2BGR);
        }

        return color;
    }
}
