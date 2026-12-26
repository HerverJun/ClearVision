// ImageDiffOperator.cs
// 图像差异率分析算子实现

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像差异率分析算子
/// </summary>
[OperatorMeta(
    DisplayName = "图像差异率分析",
    Description = "计算两幅同尺寸图像的绝对差异图，并输出非零差异像素占比。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "diff",
    Keywords = new[] { "image diff", "difference rate", "absolute difference", "图像对比" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(ImageDiffImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageDiffCore))]
[OperatorGenerationDependency(typeof(ImageDiffImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "逐像素全通道绝对差分与最大通道差异像素率统计",
    CoreApi = "ImageDiffCore.TryNormalizeInputPorts -> ImageDiffCore.TryValidateImagePair -> Cv2.CheckRange -> Cv2.Absdiff -> Cv2.Split/Cv2.Max -> Cv2.CountNonZero",
    ImplementationStrategy = "前置规范化 BaseImage/CompareImage 大小写端口并校验双图尺寸、位深与通道一致性（支持 CV_8U/CV_16U/CV_32F/CV_64F × 1/3/4 通道）；对浮点输入执行前置 Cv2.CheckRange 门禁，执行 Cv2.Absdiff 后对浮点结果执行后置有限值溢出门禁；多通道差图通过 Cv2.Split 与逐通道 Cv2.Max 归约为单通道最大绝对差图后再调用 Cv2.CountNonZero，杜绝 BGR2GRAY 量化死区与 BGRA Alpha 通道漏检。",
    TimeComplexity = "O(W*H*C)（C 为图像通道数）",
    TypicalLatency = "1080p 图像通常 < 2.0 ms",
    SpaceComplexity = "O(W*H*C)",
    SuitableUseCases = new[] { "相机严格固定且无光照波动条件下的帧间异物入侵检测、画面静止/运动判定或渲染回归像素级一致性校验。" },
    UnsuitableUseCases = new[] { "存在相机传感器散粒底噪、微小亚像素机械抖动或环境亮度漂移的工业现场（默认死区阈值为 0.0 时微小噪声会使 DiffRate 接近 1.0，应改用带容差差分或模板对齐差分）。" },
    KnownLimitations = new[] { "要求两幅输入图像的宽高尺寸、通道数与位深完全相同，不匹配时直接失败关闭返回错误。", "仅支持 CV_8U/CV_16U/CV_32F/CV_64F × 1/3/4 通道；浮点输入输出均不允许出现 NaN 或 Infinity。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("BaseImage", "基准图", PortDataType.Image, IsRequired = true, Description = "作为参照标准的基准图像（须与对比图的宽高尺寸、通道数及位深完全一致）。")]
[InputPort("CompareImage", "对比图", PortDataType.Image, IsRequired = true, Description = "待与基准图逐像素做绝对差值比较的实测图像（宽高尺寸、通道数及位深须与基准图一致）。")]
[OutputPort("DiffImage", "差异图", PortDataType.Image, Description = "逐像素、逐通道绝对差值结果图像（|BaseImage - CompareImage|，通道数与位深同输入图像）。")]
[OutputPort("DiffRate", "差异率", PortDataType.Float, Description = "存在任意通道非零（或超过容差）绝对差异的像素数占图像总像素面积的比例（0~1，完全一致时为 0.0）。")]
[OperatorParam("Tolerance", "噪声容差", "double", DefaultValue = 0.0, Min = 0.0, Description = "逐像素全通道最大绝对差的噪声死区阈值（>= 0.0，默认 0.0 表示任何非零差异均计入差异率；大于 0 时仅统计最大通道绝对差严格大于该阈值的像素）。")]
public class ImageDiffOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageDiff;

    public ImageDiffOperator(ILogger<ImageDiffOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageDiffCore.TryNormalizeInputPorts(inputs, out _, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var runtimeContractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(runtimeContractError));
        }

        if (!ImageDiffCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputImage(inputs, ImageDiffCore.BaseImagePortName, out var imgA) || imgA is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("基准图像不能为空"));
        }

        if (!TryGetInputImage(inputs, ImageDiffCore.CompareImagePortName, out var imgB) || imgB is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("对比图像不能为空"));
        }

        var matA = imgA.GetMat();
        var matB = imgB.GetMat();
        if (matA.Empty() || matA.Rows <= 0 || matA.Cols <= 0 ||
            matB.Empty() || matB.Rows <= 0 || matB.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"{ImageDiffCore.FailureCodeInvalidImage}: 输入图像为空或尺寸非法。"));
        }

        var specA = new ImageDiffImageSpec(
            matA.Width,
            matA.Height,
            ImageInputRuntimeContractEvaluator.ToDepthName(matA.Depth()),
            matA.Channels());
        var specB = new ImageDiffImageSpec(
            matB.Width,
            matB.Height,
            ImageInputRuntimeContractEvaluator.ToDepthName(matB.Depth()),
            matB.Channels());

        if (!ImageDiffCore.TryValidateImagePair(specA, specB, out var plan, out var pairError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(pairError));
        }

        var isFloating = ImageDiffCore.IsFloatingDepth(plan.Depth);
        if (isFloating)
        {
            if (!Cv2.CheckRange(matA, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageDiffCore.FailureCodeNonFiniteInput}: 输入端口 {ImageDiffCore.BaseImagePortName} ({matA.Type()}) 包含 NaN 或 Infinity 非有限像素值。"));
            }

            if (!Cv2.CheckRange(matB, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageDiffCore.FailureCodeNonFiniteInput}: 输入端口 {ImageDiffCore.CompareImagePortName} ({matB.Type()}) 包含 NaN 或 Infinity 非有限像素值。"));
            }
        }

        Mat? diff = null;
        Mat? maxChannelDiff = null;
        Mat? thresholdMask = null;
        try
        {
            diff = new Mat();
            Cv2.Absdiff(matA, matB, diff);

            if (isFloating && !Cv2.CheckRange(diff, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageDiffCore.FailureCodeNonFiniteOutput}: 差分结果 ({diff.Type()}) 发生浮点溢出，包含 NaN 或 Infinity 非有限值。"));
            }

            maxChannelDiff = BuildMaxChannelAbsDiff(diff);

            long nonZeroCount;
            if (parameters.Tolerance > 0.0)
            {
                thresholdMask = new Mat();
                Cv2.Compare(maxChannelDiff, new Scalar(parameters.Tolerance), thresholdMask, CmpType.GT);
                nonZeroCount = Cv2.CountNonZero(thresholdMask);
            }
            else
            {
                nonZeroCount = Cv2.CountNonZero(maxChannelDiff);
            }

            var diffRate = ImageDiffCore.ComputeDiffRate(nonZeroCount, plan.TotalPixelCount);

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = diff;
            diff = null;

            var output = CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                ["DiffRate"] = diffRate
            });

            if (output.TryGetValue("Image", out var imgObj) && imgObj is ImageWrapper rootOwner)
            {
                var primaryView = rootOwner.CreateSharedView();
                ImageWrapper? diffView = null;
                try
                {
                    diffView = rootOwner.CreateSharedView();
                    output["Image"] = primaryView;
                    output["DiffImage"] = diffView;
                }
                catch
                {
                    diffView?.Dispose();
                    primaryView.Dispose();
                    throw;
                }
                finally
                {
                    rootOwner.Release();
                }
            }

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "ImageDiff execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"图像差异率分析执行失败: {ex.Message}"));
        }
        finally
        {
            thresholdMask?.Dispose();
            maxChannelDiff?.Dispose();
            diff?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageDiffCore.ValidateParameters(@operator);

    private static Mat BuildMaxChannelAbsDiff(Mat diff)
    {
        if (diff.Channels() == 1)
        {
            return diff.Clone();
        }

        Mat[]? channels = null;
        Mat? acc = null;
        try
        {
            Cv2.Split(diff, out channels);
            acc = channels[0].Clone();
            for (var i = 1; i < channels.Length; i++)
            {
                Cv2.Max(acc, channels[i], acc);
            }

            var result = acc;
            acc = null;
            return result;
        }
        finally
        {
            acc?.Dispose();
            if (channels is not null)
            {
                foreach (var ch in channels)
                {
                    ch?.Dispose();
                }
            }
        }
    }
}
