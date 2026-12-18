using System.Globalization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "GLCM纹理特征",
    Description = "计算灰度共生矩阵（GLCM）纹理特征。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "texture",
    Keywords = new[] { "Texture", "GLCM", "Contrast", "Correlation", "Energy", "Entropy" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(GlcmTextureExactImageContractProvider))]
[OperatorGenerationDependency(typeof(GlcmTextureCore))]
[OperatorGenerationDependency(typeof(GlcmTextureExactImageContractProvider))]
[OperatorGenerationDependency(typeof(GlcmTexture))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "量化灰度共生矩阵（GLCM）多方向纹理统计",
    CoreApi = "GlcmTextureCore(严格参数/ROI/采样对数校验 + 单步高精度灰度量化 + 多方向共生矩阵累加 + 双精度 Haralick 特征) + OperatorImageDepthHelper.EnsureSingleChannelGray",
    ImplementationStrategy = "校验输入图像位深（CV_8U/CV_16U/CV_32F）与通道（1/3/4）并拦截 CV_32F 非有限值，裁剪有效 ROI 后按原生位深转换为单通道灰度（C3 走 BGR2GRAY、C4 走 BGRA2GRAY），直接从 8U [0,256)、16U [0,65536) 或 32F 有限 ROI 区间单步量化至 [0, Levels-1]（消除 16U/32F 经 8U 中间截断的双重阶梯伪影），在有效采样对数 > 0 的前提下构建选定方向集（0°/45°/90°/135°）的共生矩阵（可选对称累加与概率归一化），以双精度稳定计算对比度、相关性、能量、同质性与非负香农信息熵并输出多方向均值及分方向明细。",
    TimeComplexity = "O(W_roi*H_roi + D*(W_roi*H_roi + L^2))（D 为方向数，L 为量化灰阶数 Levels）",
    TypicalLatency = "尚无独立黄金基准实测数据；已由纹理单元与集成测试覆盖（常规 ROI 在 Levels=16 下通常 1~6 ms）",
    SpaceComplexity = "O(W_roi*H_roi + D*L^2)",
    SuitableUseCases = new[] { "金属拉丝、织物编织、涂装橘皮、砂轮磨削或晶圆表面粗糙度等依靠二阶统计纹理特征（对比度、能量、同质性、熵）区分的表面检测。", "8 位/16 位工业相机固定满量程或 32 位浮点滤波响应图下的局部 ROI 材质一致性比对。" },
    UnsuitableUseCases = new[] { "未经方向均值聚合或特征增强的任意角度强旋转不变细粒度纹理分类。", "全幅高分辨率大图叠加高量化阶数（如 Levels=256）且单帧节拍极其严苛的高速流水线。" },
    KnownLimitations = new[] { "当前方向角度仅支持 0°、45°、90°、135°（支持模 360 等价角且禁止重复方向），若 ROI 尺寸相对 Distance 过小导致任一请求方向无有效共生像素对则失败关闭。", "本算子仅提取统计纹理标量与分方向字典（无可视化图像输出端口），缺陷判定需由下游阈值或分类节点完成。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取二阶纹理统计特征的灰度或彩色图像（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入，内部按原生位深单步量化提取 ROI 灰阶）。")]
[OutputPort("Contrast", "对比度", PortDataType.Float, Description = "所选方向上的平均局部灰度反差（Σ|i-j|²·P(i,j)，纹理沟纹越深、反差越大则数值越高）。")]
[OutputPort("Correlation", "相关性", PortDataType.Float, Description = "所选方向上的平均灰度线性相关度（[-1, 1]，反映纹理沿特定方向的周期性延伸一致性）。")]
[OutputPort("Energy", "能量", PortDataType.Float, Description = "所选方向上的平均角二阶矩能量（ΣP(i,j)²，纹理越均匀规则或灰阶分布越集中则数值越大）。")]
[OutputPort("Homogeneity", "同质性", PortDataType.Float, Description = "所选方向上的平均逆差距同质性（ΣP(i,j)/(1+|i-j|)，衡量局部纹理平滑度与对角线集中度）。")]
[OutputPort("Entropy", "信息熵", PortDataType.Float, Description = "所选方向上的平均共生概率香农熵（-ΣP(i,j)·ln P(i,j)，非负，纹理越随机复杂、无序度越高则熵值越大）。")]
[OutputPort("PerDirection", "分方向特征", PortDataType.Any, Description = "以方向角度字符串（如 0、45、90、135）为键、对应五项 Haralick 特征字典为值的嵌套字典。")]
[OperatorParam("Levels", "Quantization Levels", "int", DefaultValue = 16, Min = 2, Max = 256, Description = "构建共生矩阵前的灰度离散量化阶数（2~256；默认 16 兼顾统计稳健性与 O(L²) 计算效率）。")]
[OperatorParam("Distance", "Distance", "int", DefaultValue = 1, Min = 1, Max = 64, Description = "共生像素对的空间采样步长偏移距离（1~64 px，应根据目标纹理基元周期尺度选取）。")]
[OperatorParam("DirectionsDeg", "Directions (deg)", "string", DefaultValue = "0,45,90,135", Description = "以英文逗号分隔的采样方向角度列表（单位 °，仅支持 0、45、90、135 的不重复子集组合，留空默认取全部四方向）。")]
[OperatorParam("Symmetric", "Symmetric", "bool", DefaultValue = true, Description = "是否构建无向对称共生矩阵（开启时同时累加正向与反向像素对 (i,j) 与 (j,i)）。")]
[OperatorParam("Normalize", "Normalize", "bool", DefaultValue = true, Description = "在计算 Haralick 特征前是否将共生频数矩阵归一化为总和等于 1 的联合概率分布矩阵。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = 0, Description = "纹理统计 ROI 左上角水平像素坐标（px，>= 0）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = 0, Description = "纹理统计 ROI 左上角垂直像素坐标（px，>= 0）。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Min = 0, Description = "纹理统计 ROI 水平像素宽度（px，设为 0 表示从 RoiX 延伸至图像右边界）。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Min = 0, Description = "纹理统计 ROI 垂直像素高度（px，设为 0 表示从 RoiY 延伸至图像底边界）。")]
public sealed class GlcmTextureOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.GlcmTexture;

    public GlcmTextureOperator(ILogger<GlcmTextureOperator> logger) : base(logger)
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
        if (!GlcmTextureCore.IsSupportedImageLayout(depthName, src.Channels(), out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (depthName == GlcmTextureCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values."));
        }

        if (!GlcmTextureCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!GlcmTextureCore.TryResolveRoi(parameters, src.Width, src.Height, out var roiRect, out var roiError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));
        }

        if (!GlcmTextureCore.TryValidateSamplingGeometry(
                roiRect.Width,
                roiRect.Height,
                parameters.Distance,
                parameters.Directions,
                out var samplingError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(samplingError));
        }

        GlcmFeatures mean;
        IReadOnlyDictionary<GlcmDirection, GlcmFeatures> perDirection;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var roi = new Rect(roiRect.X, roiRect.Y, roiRect.Width, roiRect.Height);
            using var roiMat = new Mat(src, roi);
            (mean, perDirection) = GlcmTexture.Compute(
                roiMat,
                levels: parameters.Levels,
                distance: parameters.Distance,
                directions: parameters.Directions,
                symmetric: parameters.Symmetric,
                normalize: parameters.Normalize);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "GLCM compute failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"GLCM compute failed: {ex.Message}"));
        }

        var per = perDirection.ToDictionary(
            kvp => kvp.Key.Degrees.ToString(CultureInfo.InvariantCulture),
            kvp => (object)new Dictionary<string, object>
            {
                ["Contrast"] = kvp.Value.Contrast,
                ["Correlation"] = kvp.Value.Correlation,
                ["Energy"] = kvp.Value.Energy,
                ["Homogeneity"] = kvp.Value.Homogeneity,
                ["Entropy"] = kvp.Value.Entropy
            });

        var output = new Dictionary<string, object>
        {
            ["Contrast"] = mean.Contrast,
            ["Correlation"] = mean.Correlation,
            ["Energy"] = mean.Energy,
            ["Homogeneity"] = mean.Homogeneity,
            ["Entropy"] = mean.Entropy,
            ["PerDirection"] = per
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return GlcmTextureCore.TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
