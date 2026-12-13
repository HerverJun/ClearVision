// ImageDiffOperator.cs
// 图像差异率分析算子实现
// 作者：蘅芜君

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
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "逐像素绝对差分与非零差异像素率统计",
    CoreApi = "Cv2.Absdiff -> Cv2.CvtColor(多通道转灰度) -> Cv2.CountNonZero",
    ImplementationStrategy = "校验基准图与对比图空间尺寸一致后调用 Cv2.Absdiff 计算逐元素绝对差图像；若为多通道差图则转为单通道灰度后统计非零像素总数，除以总像素数得到整体差异率 DiffRate。",
    TimeComplexity = "O(W*H*C)（C 为图像通道数）",
    TypicalLatency = "1080p 图像通常 < 1.5 ms",
    SpaceComplexity = "O(W*H*C)",
    SuitableUseCases = new[] { "相机严格固定且无光照波动条件下的帧间异物入侵检测、画面静止/运动判定或渲染回归像素级一致性校验。" },
    UnsuitableUseCases = new[] { "存在相机传感器散粒底噪、微小亚像素机械抖动或环境亮度漂移的工业现场（未设噪声容差阈值会导致微小噪声使 DiffRate 接近 1.0，应改用带容差差分或模板对齐差分）。" },
    KnownLimitations = new[] { "未内置差分噪声死区阈值（任何 >= 1 灰阶的微小差异均计入非零差异像素），工业图像建议上游先做平滑滤波。", "要求两幅输入图像的通道数与位深完全相同，否则 Cv2.Absdiff 会抛出矩阵格式不匹配异常。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("BaseImage", "基准图", PortDataType.Image, IsRequired = true, Description = "作为参照标准的基准图像（须与对比图的宽高尺寸、通道数及位深完全一致）。")]
[InputPort("CompareImage", "对比图", PortDataType.Image, IsRequired = true, Description = "待与基准图逐像素做绝对差值比较的实测图像（宽高尺寸等须与基准图一致）。")]
[OutputPort("DiffImage", "差异图", PortDataType.Image, Description = "逐像素、逐通道绝对差值结果图像（|BaseImage - CompareImage|，通道数与位深同输入图像）。")]
[OutputPort("DiffRate", "差异率", PortDataType.Float, Description = "存在非零灰度差异的像素数占图像总像素面积的比例（0~1，完全一致时为 0.0）。")]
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
        if (!TryGetInputImage(inputs, "BaseImage", out var imgA) || imgA == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("基准图像不能为空"));

        if (!TryGetInputImage(inputs, "CompareImage", out var imgB) || imgB == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("对比图像不能为空"));

        var matA = imgA.GetMat();
        var matB = imgB.GetMat();

        if (matA.Size() != matB.Size())
            return Task.FromResult(OperatorExecutionOutput.Failure("算子输入图像尺寸不一致"));

        using var diff = new Mat();
        Cv2.Absdiff(matA, matB, diff);

        using var grayDiff = diff.Channels() > 1 ? diff.CvtColor(ColorConversionCodes.BGR2GRAY) : diff.Clone();
        double diffRate = (double)Cv2.CountNonZero(grayDiff) / (matA.Width * matA.Height);

        var output = CreateImageOutput(diff.Clone());
        output["DiffRate"] = diffRate;

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ValidationResult.Valid();
    }
}
