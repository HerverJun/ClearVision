// ImageComposeOperator.cs
// 图像拼接合成算子
// 按布局规则将多张图像组合为一张输出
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
    KnownLimitations = new[] { "Horizontal/Vertical/Grid 模式固定创建 CV_8UC3 画布，1 通道或 4 通道输入会自动转换为 3 通道 BGR（丢弃 Alpha 通道）", "ChannelMerge 模式要求参与合并的图像尺寸严格一致，最多只取前 3 幅输入（忽略 Image4）；同位深输入无损保留原始位深（如 CV_16UC3），仅当多幅输入位深混用不一致时统一经线性动态范围缩放归一化至 8 位（CV_8UC3），不足 3 幅时按合并位深填充全零黑通道", "输出画布受单边 32768 像素与总像素 100000000 上限门禁保护；BackgroundColor 采用严格的 #RRGGBB 或 #RRGGBBAA 十六进制格式（空串或 null 回退默认 #000000，其余非法值失败关闭）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ImageComposeExactImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageComposeCore))]
[OperatorGenerationDependency(typeof(ImageComposeExactImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image1", "输入图像1", PortDataType.Image, IsRequired = true, Description = "参与排版或作为合并第 1 通道（B 通道）的首幅必填输入图像（支持 8U/16U/32F 1/3/4 通道）。")]
[InputPort("Image2", "输入图像2", PortDataType.Image, IsRequired = true, Description = "参与排版或作为合并第 2 通道（G 通道）的第二幅必填输入图像（通道合并时尺寸须与图像1一致）。")]
[InputPort("Image3", "输入图像3", PortDataType.Image, IsRequired = false, Description = "可选的第三幅输入图像；在通道合并模式下作为第 3 通道（R 通道），未提供时自动补全黑通道。")]
[InputPort("Image4", "输入图像4", PortDataType.Image, IsRequired = false, Description = "可选的第四幅输入图像，参与水平、垂直或 2×2 网格排版；在 ChannelMerge 模式下被忽略。")]
[OutputPort("Image", "组合图像", PortDataType.Image, Description = "按所选布局模式排版拼接（CV_8UC3）或多通道合并（同位深输入无损保留原始位深的 3 通道图像，混用位深时输出 CV_8UC3）生成的输出图像。")]
[OperatorParam("Mode", "Mode", "enum", Description = "组合布局方式：Horizontal 水平并排，Vertical 垂直堆叠，Grid 固定 2 列网格排列，ChannelMerge 取前 3 幅灰度合并为 BGR。", DefaultValue = "Horizontal", Options = new[] { "Horizontal|水平拼接", "Vertical|垂直拼接", "Grid|双列网格", "ChannelMerge|多通道合并" })]
[OperatorParam("Padding", "Padding", "int", Description = "水平、垂直或网格排版模式下相邻子图像之间的间隔像素宽度（单位 px，范围 0~1000；ChannelMerge 模式下忽略）。", DefaultValue = 0, Min = 0, Max = 1000)]
[OperatorParameterRule(
    "Padding",
    DisabledWhenAll = new[] { "Mode==ChannelMerge" },
    HiddenWhenAll = new[] { "Mode==ChannelMerge" },
    IgnoredWhenAll = new[] { "Mode==ChannelMerge" },
    ReasonCode = ImageComposeCore.PaddingRuleReasonCode)]
[OperatorParam("BackgroundColor", "Background Color", "string", Description = "空间排版模式下间隔区域与尺寸留白处的填充颜色，采用严格的 #RRGGBB 或 #RRGGBBAA 十六进制格式（默认 #000000 黑色；空串或 null 回退默认；ChannelMerge 模式下忽略）。", DefaultValue = "#000000", IsRequired = false)]
[OperatorParameterRule(
    "BackgroundColor",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Mode==ChannelMerge" },
    HiddenWhenAll = new[] { "Mode==ChannelMerge" },
    IgnoredWhenAll = new[] { "Mode==ChannelMerge" },
    ReasonCode = ImageComposeCore.BackgroundColorRuleReasonCode)]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageComposeCore.TryNormalizeInputPorts(inputs, out var portError))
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

        if (!ImageComposeCore.TryResolveParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        if (!TryGetInputImage(inputs, ImageComposeCore.Image1Port, out var image1) || image1 == null ||
            !TryGetInputImage(inputs, ImageComposeCore.Image2Port, out var image2) || image2 == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image1 and Image2 are required"));
        }

        var images = new List<Mat>(4) { image1.GetMat(), image2.GetMat() };
        if (TryGetInputImage(inputs, ImageComposeCore.Image3Port, out var image3) && image3 != null)
        {
            images.Add(image3.GetMat());
        }

        if (TryGetInputImage(inputs, ImageComposeCore.Image4Port, out var image4) && image4 != null)
        {
            images.Add(image4.GetMat());
        }

        var specs = new List<ImageComposeImageSpec>(images.Count);
        for (var i = 0; i < images.Count; i++)
        {
            var mat = images[i];
            if (mat.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"One or more input images are invalid (Image{i + 1} is empty)."));
            }

            var depth = mat.Depth();
            var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
            if (depth == MatType.CV_32F && !Cv2.CheckRange(mat, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageComposeCore.FailureCodeNonFiniteInput}: Input Image{i + 1} ({depthName}) contains NaN or Infinity values."));
            }

            specs.Add(new ImageComposeImageSpec(mat.Cols, mat.Rows, depthName, mat.Channels()));
        }

        if (!ImageComposeCore.TryBuildLayoutPlan(parameters, specs, out var plan, out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        var bg = new Scalar(
            parameters.BackgroundColor.B,
            parameters.BackgroundColor.G,
            parameters.BackgroundColor.R);

        Mat? result = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            result = parameters.Mode == ImageComposeMode.ChannelMerge
                ? ComposeChannels(images, plan, cancellationToken)
                : ComposeSpatial(images, plan, bg, cancellationToken);

            if (result.Depth() == MatType.CV_32F && !Cv2.CheckRange(result, quiet: true))
            {
                var overflowType = result.Type();
                result.Dispose();
                result = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageComposeCore.FailureCodeNonFiniteOutput}: Composed output ({overflowType}) contains NaN or Infinity values."));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var output = CreateImageOutput(result);
            result = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            result?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageComposeCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static Mat ComposeSpatial(
        IReadOnlyList<Mat> images,
        ImageComposeLayoutPlan plan,
        Scalar bg,
        CancellationToken cancellationToken)
    {
        Mat? result = new Mat(plan.OutputHeight, plan.OutputWidth, MatType.CV_8UC3, bg);
        try
        {
            foreach (var placement in plan.Placements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var bgr = EnsureBgr(images[placement.SourceIndex]);
                using var roi = new Mat(result, new Rect(placement.X, placement.Y, placement.Width, placement.Height));
                bgr.CopyTo(roi);
            }

            var output = result;
            result = null;
            return output;
        }
        finally
        {
            result?.Dispose();
        }
    }

    private static Mat ComposeChannels(
        IReadOnlyList<Mat> images,
        ImageComposeLayoutPlan plan,
        CancellationToken cancellationToken)
    {
        var channels = new List<Mat>(3);
        Mat? merged = null;
        try
        {
            foreach (var placement in plan.Placements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                channels.Add(OperatorImageDepthHelper.EnsureSingleChannelGray(images[placement.SourceIndex]));
            }

            var firstDepth = channels[0].Depth();
            var hasMixedDepths = channels.Any(c => c.Depth() != firstDepth);
            var targetDepth = hasMixedDepths ? MatType.CV_8U : firstDepth;

            if (hasMixedDepths)
            {
                for (var i = 0; i < channels.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (channels[i].Depth() != MatType.CV_8U)
                    {
                        var converted = ConvertSingleChannelToBytePreserveFlat(channels[i]);
                        channels[i].Dispose();
                        channels[i] = converted;
                    }
                }
            }

            var zeroChannelType = MatType.MakeType(targetDepth, 1);
            while (channels.Count < 3)
            {
                cancellationToken.ThrowIfCancellationRequested();
                channels.Add(new Mat(plan.OutputHeight, plan.OutputWidth, zeroChannelType, Scalar.All(0)));
            }

            merged = new Mat();
            Cv2.Merge(channels.ToArray(), merged);

            var output = merged;
            merged = null;
            return output;
        }
        finally
        {
            merged?.Dispose();
            foreach (var c in channels)
            {
                c.Dispose();
            }
        }
    }

    private static Mat EnsureBgr(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgrColor(src);
        }

        using var bgr = OperatorImageDepthHelper.EnsureBgrColor(src);
        var (minVal, maxVal) = GetGlobalMinMax(bgr);
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal))
        {
            throw new InvalidOperationException("Image contains non-finite values and cannot be normalized to 8-bit.");
        }

        var result = new Mat();
        try
        {
            if (maxVal <= minVal)
            {
                var flatByte = ResolveFlatConstantByte(src.Depth(), minVal);
                result.Create(bgr.Rows, bgr.Cols, MatType.CV_8UC3);
                result.SetTo(new Scalar(flatByte, flatByte, flatByte));
                return result;
            }

            var scale = 255.0 / (maxVal - minVal);
            var shift = -minVal * scale;
            bgr.ConvertTo(result, MatType.CV_8UC3, scale, shift);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Mat ConvertSingleChannelToBytePreserveFlat(Mat singleChannel)
    {
        if (singleChannel.Depth() == MatType.CV_8U)
        {
            return singleChannel.Clone();
        }

        Cv2.MinMaxLoc(singleChannel, out double minVal, out double maxVal);
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal))
        {
            throw new InvalidOperationException("Image contains non-finite values and cannot be normalized to 8-bit.");
        }

        var converted = new Mat();
        try
        {
            if (maxVal <= minVal)
            {
                var flatByte = ResolveFlatConstantByte(singleChannel.Depth(), minVal);
                converted.Create(singleChannel.Rows, singleChannel.Cols, MatType.CV_8UC1);
                converted.SetTo(new Scalar(flatByte));
                return converted;
            }

            var scale = 255.0 / (maxVal - minVal);
            var shift = -minVal * scale;
            singleChannel.ConvertTo(converted, MatType.CV_8UC1, scale, shift);
            return converted;
        }
        catch
        {
            converted.Dispose();
            throw;
        }
    }

    private static (double Min, double Max) GetGlobalMinMax(Mat mat)
    {
        if (mat.Channels() == 1)
        {
            Cv2.MinMaxLoc(mat, out double minValue, out double maxValue);
            return (minValue, maxValue);
        }

        Cv2.Split(mat, out var channels);
        try
        {
            var minVal = double.PositiveInfinity;
            var maxVal = double.NegativeInfinity;
            foreach (var ch in channels)
            {
                Cv2.MinMaxLoc(ch, out double chMin, out double chMax);
                if (chMin < minVal) minVal = chMin;
                if (chMax > maxVal) maxVal = chMax;
            }

            return (minVal, maxVal);
        }
        finally
        {
            foreach (var ch in channels)
            {
                ch.Dispose();
            }
        }
    }

    private static byte ResolveFlatConstantByte(int depth, double value)
    {
        var scaled = depth switch
        {
            MatType.CV_16U => value * 255.0 / 65535.0,
            MatType.CV_32F or MatType.CV_64F when value >= 0.0 && value <= 1.0 => value * 255.0,
            _ => value
        };
        return (byte)Math.Clamp(Math.Round(scaled, MidpointRounding.AwayFromZero), 0.0, 255.0);
    }
}
