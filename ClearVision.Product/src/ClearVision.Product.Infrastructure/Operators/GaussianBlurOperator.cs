// GaussianBlurOperator.cs
// 验证参数
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 高斯模糊算子
/// </summary>
[OperatorMeta(
    DisplayName = "滤波",
    Description = "统一空间平滑滤波入口，支持高斯、均值/Box、中值和双边滤波；默认保持历史高斯滤波行为。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "filter",
    Keywords = new[] { "gaussian", "mean", "box", "median", "bilateral", "blur", "filter", "denoise", "滤波" },
    Version = "1.2.0"
)]
[OperatorImageContractProvider(typeof(SpatialFilterImageContractProvider))]
[OperatorParameterRule("FilterMode", ReasonCode = "FILTERING_MODE")]
[OperatorParameterRule("KernelSize", DisabledWhenAll = new[] { "FilterMode==Bilateral" }, HiddenWhenAll = new[] { "FilterMode==Bilateral" }, IgnoredWhenAll = new[] { "FilterMode==Bilateral" }, ReasonCode = "FILTERING_KERNEL_SIZE_NOT_USED_BY_BILATERAL")]
[OperatorParameterRule("SigmaX", DisabledWhenAll = new[] { "FilterMode!=Gaussian" }, HiddenWhenAll = new[] { "FilterMode!=Gaussian" }, IgnoredWhenAll = new[] { "FilterMode!=Gaussian" }, ReasonCode = "FILTERING_SIGMA_ONLY_FOR_GAUSSIAN")]
[OperatorParameterRule("SigmaY", DisabledWhenAll = new[] { "FilterMode!=Gaussian" }, HiddenWhenAll = new[] { "FilterMode!=Gaussian" }, IgnoredWhenAll = new[] { "FilterMode!=Gaussian" }, ReasonCode = "FILTERING_SIGMA_ONLY_FOR_GAUSSIAN")]
[OperatorParameterRule("BorderType", RequiredPolicy = OperatorParameterRequiredPolicy.Required, DisabledWhenAll = new[] { "FilterMode==Median" }, HiddenWhenAll = new[] { "FilterMode==Median" }, IgnoredWhenAll = new[] { "FilterMode==Median" }, ReasonCode = "FILTERING_BORDER_NOT_USED_BY_MEDIAN")]
[OperatorParameterRule("Diameter", RequiredPolicy = OperatorParameterRequiredPolicy.Required, DisabledWhenAll = new[] { "FilterMode!=Bilateral" }, HiddenWhenAll = new[] { "FilterMode!=Bilateral" }, IgnoredWhenAll = new[] { "FilterMode!=Bilateral" }, ReasonCode = "FILTERING_BILATERAL_PARAMETERS_ONLY_FOR_BILATERAL")]
[OperatorParameterRule("SigmaColor", RequiredPolicy = OperatorParameterRequiredPolicy.Required, DisabledWhenAll = new[] { "FilterMode!=Bilateral" }, HiddenWhenAll = new[] { "FilterMode!=Bilateral" }, IgnoredWhenAll = new[] { "FilterMode!=Bilateral" }, ReasonCode = "FILTERING_BILATERAL_PARAMETERS_ONLY_FOR_BILATERAL")]
[OperatorParameterRule("SigmaSpace", RequiredPolicy = OperatorParameterRequiredPolicy.Required, DisabledWhenAll = new[] { "FilterMode!=Bilateral" }, HiddenWhenAll = new[] { "FilterMode!=Bilateral" }, IgnoredWhenAll = new[] { "FilterMode!=Bilateral" }, ReasonCode = "FILTERING_BILATERAL_PARAMETERS_ONLY_FOR_BILATERAL")]
[OperatorOutputRule("Image", ReasonCode = "FILTERING_OUTPUT")]
[OperatorOutputRule("FilterMode", ReasonCode = "FILTERING_OUTPUT")]
[OperatorOutputRule("FilterDiagnostics", ReasonCode = "FILTERING_OUTPUT")]
[OperatorGenerationDependency(typeof(SpatialFilterKernel))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待平滑去噪的输入图像；Gaussian/Mean 支持 8U/16U/16S/32F/64F（1/3/4 通道），Median/Bilateral 按共享空间滤波契约限制位深与通道（拒绝 NaN/Infinity）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "空间平滑滤波后的输出图像，完整保留输入图像的分辨率、通道数与数值位深。")]
[OutputPort("FilterMode", "实际滤波模式", PortDataType.String, Description = "本次执行实际解析并应用的内部空间滤波模式名称（Gaussian、Mean、Median 或 Bilateral）。")]
[OutputPort("FilterDiagnostics", "滤波诊断", PortDataType.Any, Description = "包含实际生效模式、核尺寸、边界策略、Sigma 与双边直径等运行期参数的 Dictionary<string, object> 诊断字典。")]
[OperatorParam("FilterMode", "滤波模式", "enum", Description = "默认 Gaussian 保持旧流程行为。", DefaultValue = "Gaussian", Options = new[] { "Gaussian|高斯滤波", "Mean|均值/Box滤波", "Median|中值滤波", "Bilateral|双边滤波" })]
[OperatorParam("KernelSize", "Kernel Size", "int", Description = "Gaussian/Median 范围 1-31 且偶数核向上调整为奇数；Mean/Box 范围 1-63 并保留配置尺寸。", DefaultValue = 5, Min = 1, Max = 63)]
[OperatorParam("SigmaX", "Sigma X", "double", Description = "仅高斯滤波生效的水平 X 方向高斯核标准差（单位 px，范围 0.1~10.0），控制水平方向平滑衰减宽度。", DefaultValue = 1.0, Min = 0.1, Max = 10.0)]
[OperatorParam("SigmaY", "Sigma Y", "double", Description = "仅高斯滤波生效的垂直 Y 方向高斯核标准差（单位 px，范围 0.0~10.0）；设为 0 时由 OpenCV 自动取与 SigmaX 相同的值。", DefaultValue = 0.0, Min = 0.0, Max = 10.0)]
[OperatorParam(
    "BorderType",
    "Border Type",
    "enum",
    Description = "非中值滤波模式下的图像边界外推方式（对应 OpenCV BorderTypes 整数值；当前内核校验仅允许 0/1/2/4，选择 3 会校验失败）。",
    DefaultValue = "4",
    Options = new[] { "0|常量填充(Constant)", "1|边缘复制(Replicate)", "2|镜像反射(Reflect)", "3|周期环绕(Wrap)", "4|默认反射(Default)" }
)]
[OperatorParam("Diameter", "双边直径", "int", Description = "仅双边滤波生效的像素邻域直径（单位 px，范围 1~25）；执行时自动规范化为不小于 3 的奇数有效直径。", DefaultValue = 9, Min = 1, Max = 25)]
[OperatorParam("SigmaColor", "双边色彩Sigma", "double", Description = "仅双边滤波生效的色彩/灰阶值域高斯标准差（范围 1~255），值越大允许跨越大色差进行平滑混合。", DefaultValue = 75.0, Min = 1.0, Max = 255.0)]
[OperatorParam("SigmaSpace", "双边空间Sigma", "double", Description = "仅双边滤波生效的空间距离高斯标准差（单位 px，范围 1~255），控制邻域坐标距离对平滑权重的影响。", DefaultValue = 75.0, Min = 1.0, Max = 255.0)]
[AlgorithmInfo(
    Name = "统一空域平滑滤波（高斯/均值/中值/双边）",
    CoreApi = "SpatialFilterKernel.Apply -> Cv2.GaussianBlur / Cv2.Blur / Cv2.MedianBlur / Cv2.BilateralFilter",
    ImplementationStrategy = "统一解析 FilterMode 并通过 SpatialFilterKernel 校验模式专属参数范围与图像位深/通道准入矩阵，规范化有效核尺寸或双边直径后分派至对应的 OpenCV 空域滤波算子并输出实际应用参数诊断字典。",
    TimeComplexity = "高斯/均值滤波可分离实现约 O(W×H×K)，中值/双边滤波约 O(W×H×K²)",
    TypicalLatency = "高斯与均值滤波在百万像素图像上通常为毫秒级；大核中值滤波与双边滤波耗时随核面积显著增加",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "边缘提取、二值化分割或特征匹配前的一站式空域随机噪声、椒盐噪声抑制或保边纹理平滑", "需要在同一流程节点按工况切换线性平滑与非线性保边滤波并采集实际生效核参数诊断的场景" },
    UnsuitableUseCases = new[] { "周期性条纹或摩尔纹干扰抑制（空域局部核难以滤除全局周期纹理，应使用频域滤波）", "极暗低信噪比静态场景的无损降噪（单帧空域平滑会损失高频细节，建议优先使用多帧时域平均）" },
    KnownLimitations = new[] { "BorderType 虽在选项中列出 3（Wrap），但 SpatialFilterKernel.TryValidate 仅放行 0、1、2、4，配置为 3 时会被校验拒绝", "Median 模式下核尺寸 3/5 仅支持 8U/16U/32F、核尺寸 >=7 仅支持 8U；Bilateral 模式仅支持 8U/32F 的 1 或 3 通道图像" },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class GaussianBlurOperator : OperatorBase
{
    /// <summary>
    /// 算子类型
    /// </summary>
    public override OperatorType OperatorType => OperatorType.Filtering;

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="logger">日志记录器</param>
    public GaussianBlurOperator(ILogger<GaussianBlurOperator> logger) : base(logger)
    {
    }

    /// <summary>
    /// 执行核心逻辑
    /// </summary>
    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        // 获取输入图像
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var modeRaw = GetStringParam(@operator, "FilterMode", "Gaussian");
        if (!SpatialFilterKernel.TryParseMode(modeRaw, out var mode))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "FilterMode must be Gaussian, Mean, Box, Median or Bilateral."));
        }

        var kernelSize = GetIntParam(@operator, "KernelSize", 5, min: 1, max: 63);
        var sigmaX = GetDoubleParam(@operator, "SigmaX", 1.0);
        var sigmaY = GetDoubleParam(@operator, "SigmaY", 0.0);
        var borderType = GetIntParam(@operator, "BorderType", 4, min: 0, max: 7);
        var diameter = GetIntParam(@operator, "Diameter", 9, min: 1, max: 25);
        var sigmaColor = GetDoubleParam(@operator, "SigmaColor", 75.0, min: 1, max: 255);
        var sigmaSpace = GetDoubleParam(@operator, "SigmaSpace", 75.0, min: 1, max: 255);

        var settings = new SpatialFilterSettings(
            mode,
            kernelSize,
            sigmaX,
            sigmaY,
            borderType,
            diameter,
            sigmaColor,
            sigmaSpace);
        if (!SpatialFilterKernel.TryValidate(settings, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (!SpatialFilterKernel.TryValidateInput(src, settings, OperatorType.Filtering, out validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var dst = new Mat();
        SpatialFilterAppliedSettings applied;
        try
        {
            applied = SpatialFilterKernel.Apply(src, dst, settings, OperatorType.Filtering);
        }
        catch
        {
            dst.Dispose();
            throw;
        }

        var diagnostics = new Dictionary<string, object>
        {
            ["Mode"] = applied.Mode.ToString(),
            ["KernelSizeApplied"] = applied.KernelSize,
            ["BorderTypeApplied"] = applied.BorderType,
            ["SigmaXApplied"] = applied.SigmaX,
            ["SigmaYApplied"] = applied.SigmaY,
            ["DiameterApplied"] = applied.Diameter,
            ["SigmaColorApplied"] = applied.SigmaColor,
            ["SigmaSpaceApplied"] = applied.SigmaSpace
        };
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            ["FilterMode"] = applied.Mode.ToString(),
            ["FilterDiagnostics"] = diagnostics,
            ["KernelSizeApplied"] = applied.KernelSize,
            ["BorderTypeApplied"] = applied.BorderType
        })));
    }

    /// <summary>
    /// 验证参数
    /// </summary>
    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!SpatialFilterKernel.TryParseMode(GetStringParam(@operator, "FilterMode", "Gaussian"), out var mode))
        {
            return ValidationResult.Invalid("FilterMode must be Gaussian, Mean, Box, Median or Bilateral.");
        }

        var kernelSize = GetIntParam(@operator, "KernelSize", 5);
        if (mode == SpatialFilterMode.Gaussian && kernelSize is < 1 or > 31)
        {
            return ValidationResult.Invalid("核大小必须在 1-31 之间");
        }

        var settings = new SpatialFilterSettings(
            mode,
            kernelSize,
            GetDoubleParam(@operator, "SigmaX", 1.0),
            GetDoubleParam(@operator, "SigmaY", 0.0),
            GetIntParam(@operator, "BorderType", 4),
            GetIntParam(@operator, "Diameter", 9),
            GetDoubleParam(@operator, "SigmaColor", 75.0),
            GetDoubleParam(@operator, "SigmaSpace", 75.0));

        return SpatialFilterKernel.TryValidate(settings, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
