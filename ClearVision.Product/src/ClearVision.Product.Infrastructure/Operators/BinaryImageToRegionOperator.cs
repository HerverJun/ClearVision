using System.Buffers;
using System.Runtime.InteropServices;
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
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "二值掩膜转游程编码区域",
    CoreApi = "EnsureSingleChannelGray -> Cv2.CheckRange(32F/64F) -> Cv2.Compare(CV_8UC1) -> Cv2.BitwiseNot(可选) -> BinaryImageToRegionCore.BuildRegionFromBinaryMask8U -> EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "通过纯托管 BinaryImageToRegionCore 严格解析 ForegroundMode/Invert 并在 NonZero 模式下物理隔离忽略 Threshold；运行时校验 28 变体精确图像契约并对 CV_32F/CV_64F 执行 Cv2.CheckRange 拦截非有限值；使用 Cv2.Compare 在 8U/16U/32F/64F 全位深上直接生成标准 CV_8UC1 二值掩膜，经 ArrayPool 租借缓冲单遍线性扫描编码为 RLE Region，并基于 8 位 BGR 可视化画布叠加半透明绿色预览图。",
    TimeComplexity = "O(W*H)",
    TypicalLatency = "1080p 图像通常 2~5 ms（含彩色可视化叠加）",
    SpaceComplexity = "O(W*H + R)（R 为水平游程数量）",
    SuitableUseCases = new[] { "将上游阈值分割、边缘或掩膜图像转换为紧凑的 RLE Region，供区域形态学与区域布尔运算使用。", "需要精确统计前景像素面积并获取可视化区域覆盖预览的桥接节点。" },
    UnsuitableUseCases = new[] { "未经平滑的强椒盐噪声图像（会产生大量零散单像素游程，增加下游区域运算开销）。", "需要直接输出多连通域独立特征列表的场景（应改用 BlobAnalysis 算子）。" },
    KnownLimitations = new[] { "Threshold 参数仅在 ForegroundMode=Threshold 时生效；高深位图像按源值域比例映射阈值并直接输出 CV_8UC1 掩膜。", "每次执行均会绘制 CV_8UC3 彩色叠加可视化图，纯后台无界面链路仍有可视化分配开销。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(BinaryImageToRegionImageContractProvider))]
[OperatorGenerationDependency(typeof(BinaryImageToRegionCore))]
[OperatorGenerationDependency(typeof(BinaryImageToRegionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs")]
[InputPort("Image", "二值图/掩膜", PortDataType.Image, IsRequired = true, Description = "待转换的二值图、掩膜或灰度阈值图像。")]
[OutputPort("Region", "像素区域", PortDataType.Region, Description = "由前景像素生成的 Region/像素区域，可直接连接区域形态学算子。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "Region 叠加显示结果，仅用于预览与参考。")]
[OutputPort("Area", "区域面积", PortDataType.Integer, Description = "Region 包含的前景像素数量。")]
[OperatorParam("ForegroundMode", "Foreground Mode", "enum", DefaultValue = "NonZero", Options = new[] { "NonZero|非零像素", "Threshold|大于等于阈值" }, Description = "前景判定模式：NonZero 将所有灰度 > 0 的像素视为前景，Threshold 将灰度 >= Threshold 的像素视为前景。")]
[OperatorParam("Threshold", "Threshold", "int", DefaultValue = 1, Min = 0, Max = 255, Description = "在 Threshold 模式下生效的前景最小灰度阈值（0~255，灰度 >= 该值的像素归入区域；设为 0 时全图像素均归入前景）。")]
[OperatorParam("Invert", "Invert Foreground", "bool", DefaultValue = false, Description = "是否在生成游程编码 Region 前反转前景与背景极性（开启后提取原背景像素构成区域）。")]
[OperatorParameterRule(
    "Threshold",
    DisabledWhenAll = new[] { "ForegroundMode!=Threshold" },
    HiddenWhenAll = new[] { "ForegroundMode!=Threshold" },
    IgnoredWhenAll = new[] { "ForegroundMode!=Threshold" },
    ReasonCode = BinaryImageToRegionCore.ThresholdRuleReasonCode)]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!BinaryImageToRegionCore.TryNormalizeInputImagePort(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        if (!BinaryImageToRegionCore.TryResolveParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        if (!TryGetInputImage(inputs, BinaryImageToRegionCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("BinaryImageToRegion 需要 Image/图像输入。"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is empty."));
        }

        if (!BinaryImageToRegionCore.TryValidateImageDimensions(src.Cols, src.Rows, out var pixelCount, out var dimError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(dimError));
        }

        var depth = src.Depth();
        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_NONFINITE_INPUT: Input {depthName} image contains NaN or Infinity values."));
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var gray = EnsureDepthSafeSingleChannelGray(src);
        if ((gray.Depth() == MatType.CV_32F || gray.Depth() == MatType.CV_64F) && !Cv2.CheckRange(gray, quiet: true))
        {
            var grayDepthName = ImageInputRuntimeContractEvaluator.ToDepthName(gray.Depth());
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_NONFINITE_INPUT: Converted {grayDepthName} grayscale image contains NaN or Infinity values."));
        }

        using var binary = new Mat();
        if (parameters.ForegroundMode == BinaryImageToRegionForegroundMode.Threshold)
        {
            if (parameters.Threshold == 0)
            {
                binary.Create(gray.Rows, gray.Cols, MatType.CV_8UC1);
                binary.SetTo(Scalar.All(255));
            }
            else
            {
                var grayDepth = gray.Depth();
                var grayDepthName = ImageInputRuntimeContractEvaluator.ToDepthName(grayDepth);
                double observedMin = 0.0;
                double observedMax = 1.0;
                if (grayDepth == MatType.CV_32F || grayDepth == MatType.CV_64F)
                {
                    Cv2.MinMaxLoc(gray, out observedMin, out observedMax);
                }

                var nativeThreshold = BinaryImageToRegionCore.ResolveNativeThreshold(
                    grayDepthName,
                    parameters.Threshold,
                    observedMin,
                    observedMax);
                Cv2.Compare(gray, new Scalar(nativeThreshold), binary, CmpType.GE);
            }
        }
        else
        {
            Cv2.Compare(gray, new Scalar(0.0), binary, CmpType.GT);
        }

        if (parameters.Invert)
        {
            Cv2.BitwiseNot(binary, binary);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var region = ExtractRegionFromBinaryMask8U(binary, pixelCount);
        Mat? visualization = CreateVisualization(src, binary, region);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = CreateImageOutput(visualization, new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Area"] = region.Area,
                ["RunCount"] = region.RunLengths.Count,
                ["ForegroundMode"] = parameters.ForegroundModeName,
                ["Threshold"] = parameters.Threshold,
                ["Invert"] = parameters.Invert
            });
            visualization = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            visualization?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        BinaryImageToRegionCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static Region ExtractRegionFromBinaryMask8U(Mat binary, int pixelCount)
    {
        var width = binary.Cols;
        var height = binary.Rows;
        var buffer = ArrayPool<byte>.Shared.Rent(pixelCount);
        try
        {
            if (binary.IsContinuous())
            {
                Marshal.Copy(binary.Data, buffer, 0, pixelCount);
            }
            else
            {
                for (var row = 0; row < height; row++)
                {
                    Marshal.Copy(binary.Ptr(row), buffer, row * width, width);
                }
            }

            return BinaryImageToRegionCore.BuildRegionFromBinaryMask8U(buffer.AsSpan(0, pixelCount), width, height);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static Mat CreateVisualization(Mat src, Mat binary, Region region)
    {
        using var color = EnsureDepthSafeBgr8Canvas(src);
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

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        using var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
        }
        else
        {
            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
            }
            else
            {
                using var half = new Mat();
                luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
                var halfMin = minVal * 0.5;
                var halfRange = (maxVal * 0.5) - halfMin;
                var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
                if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
                {
                    half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                }
                else
                {
                    Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
                }
            }
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }
}
