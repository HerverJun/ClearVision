using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "Laws纹理滤波",
    Description = "应用 5x5 Laws 纹理滤波并计算局部能量。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "texture",
    Keywords = new[] { "Texture", "Laws", "Energy", "Filter", "GLCM" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(LawsTextureFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(LawsTextureFilterCore))]
[OperatorGenerationDependency(typeof(LawsTextureFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(LawsTextureFilter))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "Laws 5x5 二维外积微纹理滤波与局部平方能量计算",
    CoreApi = "EnsureSingleChannelGray + 固定标称线性归一化([0,1] CV_32FC1) -> LawsTextureFilter.Apply(可选局部均值扣除 -> 5x5 Laws外积核 Cv2.Filter2D) -> LawsTextureFilter.ComputeEnergy(局部平方响应均值) -> Cv2.Mean",
    ImplementationStrategy = "将 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入图像转换为单通道灰度并按固定标称满量程比例（8U×1/255、16U×1/65535、32F×1.0）线性对齐至 [0.0, 1.0] CV_32FC1 工作域，可选减去局部滑动窗口平均照度以消除低频光照趋势，施加所选 5×5 Laws 二维外积微纹理核（L5/E5/S5/W5/R5 共 25 种有序组合），随后在局部能量窗口内计算平方滤波响应的算术均值能量图与全图平均能量。",
    TimeComplexity = "O(W*H*K^2)（K=5，局部均值与能量平滑利用 OpenCV 盒式积分滤波优化后为 O(W*H)）",
    TypicalLatency = "尚无独立黄金基准实测数据；已由纹理单元与集成测试覆盖（1080p 图像通常 2~7 ms）",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "突出材料表面斑点、边缘、波纹或周期微结构的局部纹理能量分布，用于表面缺陷预筛选。", "对比不同 5 抽头 Laws 基核组合（如 E5E5、E5L5、L5E5、S5S5、W5W5、R5R5）的方向或频率纹理响应。" },
    UnsuitableUseCases = new[] { "不接下游阈值分割或统计分类器时的端到端语义纹理缺陷分类。", "存在剧烈局部镜面高光突变、仅靠局部均值扣除无法校正照明失真的表面。" },
    KnownLimitations = new[] { "核组合编码严格限制为 4 字符格式（第 2、4 位固定为 5，第 1、3 位取自 L/E/S/W/R，第 1 位为垂直行向量 kY、第 3 位为水平列向量 kX）；3~101 范围内的偶数窗口边长将自动提升为紧邻奇数（v+1）以保持对称中心锚点。", "CV_32F 输入假定已处于 [0.0, 1.0] 标称归一化浮点域（比例因子 1.0），输出的能量绝对数值与所选窗口尺寸及相机增益相关，跨不同采集工位不可直接横向套用同一固定能量阈值。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行微纹理滤波的灰度或彩色图像（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入，内部线性归一化至 [0.0, 1.0] CV_32FC1 计算）。")]
[OutputPort("FilteredImage", "滤波响应图", PortDataType.Image, Description = "经 5×5 Laws 纹理核卷积后的有符号浮点滤波响应图（CV_32FC1，包装为 ImageWrapper）。")]
[OutputPort("EnergyImage", "纹理能量图", PortDataType.Image, Description = "对滤波响应取平方能量后经局部窗口平滑得到的非负浮点纹理能量分布图（CV_32FC1，包装为 ImageWrapper）。")]
[OutputPort("MeanEnergy", "平均纹理能量", PortDataType.Float, Description = "纹理能量图在全图范围内的算术平均标量值，表征整体目标频段微纹理活跃度。")]
[OperatorParam("KernelCombo", "Kernel Combo", "string", DefaultValue = "E5E5", Description = "4 字符 5×5 Laws 纹理核组合编码（如 E5E5、E5L5、L5E5、S5S5、R5R5；L=均值、E=边缘、S=斑点、W=波纹、R=涟漪）。")]
[OperatorParam("SubtractLocalMean", "Subtract Local Mean", "bool", DefaultValue = true, Description = "卷积前是否先减去局部滑动窗口的灰度均值（开启可消除低频光照不均对高频纹理响应的干扰）。")]
[OperatorParam("LocalMeanWindowSize", "Local Mean Window Size", "int", DefaultValue = 15, Min = 3, Max = 101, Description = "开启局部均值扣除时的滑动平均窗口边长（3~101 px）。")]
[OperatorParam("EnergyWindowSize", "Energy Window Size", "int", DefaultValue = 15, Min = 3, Max = 101, Description = "对滤波响应聚集计算局部平均纹理能量的平滑窗口边长（3~101 px，窗口越大能量包络越平滑）。")]
[OperatorParam(
    "BorderType",
    "Border Type",
    "enum",
    DefaultValue = "1",
    Options = new[] { "1|Replicate (复制边缘像素)", "2|Reflect (镜像反射边界)", "4|Default (默认对称反射)" },
    Description = "图像边界外推填充模式，用于抑制卷积与局部能量窗口在画面四周产生的边界伪影。"
)]
[OperatorParameterRule(
    "LocalMeanWindowSize",
    DisabledWhenAll = new[] { "SubtractLocalMean==false" },
    HiddenWhenAll = new[] { "SubtractLocalMean==false" },
    IgnoredWhenAll = new[] { "SubtractLocalMean==false" },
    ReasonCode = "LAWS_LOCAL_MEAN_WINDOW_ONLY_WHEN_SUBTRACT_ENABLED"
)]
public sealed class LawsTextureFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LawsTextureFilter;

    public LawsTextureFilterOperator(ILogger<LawsTextureFilterOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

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
        if (!LawsTextureFilterCore.IsSupportedImageLayout(depthName, src.Channels(), out _, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (depthName == LawsTextureFilterCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values."));
        }

        if (!LawsTextureFilterCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        Mat? filtered = null;
        Mat? energy = null;
        ImageWrapper? filteredWrapper = null;
        ImageWrapper? energyWrapper = null;
        try
        {
            filtered = LawsTextureFilter.Apply(
                src,
                kernelCombo: parameters.CanonicalKernelCombo,
                subtractLocalMean: parameters.SubtractLocalMean,
                localMeanWindowSize: parameters.EffectiveLocalMeanWindowSize,
                borderType: parameters.OpenCvBorderType);

            cancellationToken.ThrowIfCancellationRequested();

            energy = LawsTextureFilter.ComputeEnergy(
                filtered,
                windowSize: parameters.EffectiveEnergyWindowSize,
                borderType: parameters.OpenCvBorderType);

            cancellationToken.ThrowIfCancellationRequested();

            var meanEnergy = Cv2.Mean(energy).Val0;
            if (!double.IsFinite(meanEnergy))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    "IMAGE_NONFINITE_OUTPUT: Laws texture energy overflowed to a non-finite value."));
            }

            filteredWrapper = new ImageWrapper(filtered);
            filtered = null;

            energyWrapper = new ImageWrapper(energy);
            energy = null;

            var output = new Dictionary<string, object>
            {
                ["FilteredImage"] = filteredWrapper,
                ["EnergyImage"] = energyWrapper,
                ["MeanEnergy"] = meanEnergy
            };
            filteredWrapper = null;
            energyWrapper = null;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Laws texture filtering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Laws texture filtering failed: {ex.Message}"));
        }
        finally
        {
            energyWrapper?.Dispose();
            filteredWrapper?.Dispose();
            energy?.Dispose();
            filtered?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return LawsTextureFilterCore.TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
