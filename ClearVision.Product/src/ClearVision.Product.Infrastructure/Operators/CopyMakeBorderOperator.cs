// CopyMakeBorderOperator.cs
// 图像扩边算子
// 为图像添加边框并支持多种填充策略
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "边界填充",
    Description = "使用 OpenCV 边界策略填充图像边缘。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "border",
    Keywords = new[] { "border", "pad", "copy make border" }
)]
[AlgorithmInfo(
    Name = "图像四周边界扩充填充",
    CoreApi = "Cv2.CopyMakeBorder / Cv2.CheckRange",
    ImplementationStrategy = "通过纯托管 CopyMakeBorderCore 严格解析上下左右扩边像素、边界外推枚举及十六进制颜色（#RRGGBB 或 #RRGGBBAA），在非 Constant 模式下物理隔离忽略 Color；运行时经 ImageInputRuntimeContractEvaluator 校验 28 变体精确契约，对 CV_32F/CV_64F 输入执行 Cv2.CheckRange 拦截非有限值，再按源位深与通道数精确映射常量标量（8U:0~255、16U:0~65535、16S:0~32767、32F/64F:0~1，C1 采用 ITU-R BT.601 亮度，C3/C4 为 BGR/BGRA）并调用 Cv2.CopyMakeBorder。",
    TimeComplexity = "O((W+Left+Right)×(H+Top+Bottom)×C)",
    TypicalLatency = "纯内存拷贝与边界索引映射，百万像素图像扩边耗时通常在 1~2 毫秒以内",
    SpaceComplexity = "O((W+Left+Right)×(H+Top+Bottom)×C)",
    SuitableUseCases = new[] { "大核卷积滤波、形态学运算或模板匹配前预先扩充图像边缘以避免边界截断伪影", "深度学习推理输入前将非标长宽比图像填充（Letterbox）至固定正方形或网络对齐尺寸" },
    UnsuitableUseCases = new[] { "需要智能纹理合成（Inpainting）修复大面积缺失区域的场景", "输入位深为 CV_8S/CV_32S 或双通道（C2）图像的扩边任务" },
    KnownLimitations = new[] { "单侧扩边上限为 10000 像素，输出画布受单边 32768 像素与总像素 100000000 上限门禁保护", "Color 参数仅在 BorderType=Constant 时生效，采用严格的 #RRGGBB 或 #RRGGBBAA 十六进制格式（非法值失败关闭）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(CopyMakeBorderImageContractProvider))]
[OperatorGenerationDependency(typeof(CopyMakeBorderCore))]
[OperatorGenerationDependency(typeof(CopyMakeBorderImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待在四周添加扩展边框的源图像，支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深的单通道、三通道 BGR 或四通道 BGRA 图像。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "四周扩充边界后的输出图像，分辨率为 (Width+Left+Right)×(Height+Top+Bottom)，保持原通道数与位深。")]
[OperatorParam("Top", "Top", "int", Description = "图像上边缘向外扩充的像素行数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("Bottom", "Bottom", "int", Description = "图像下边缘向外扩充的像素行数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("Left", "Left", "int", Description = "图像左边缘向外扩充的像素列数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("Right", "Right", "int", Description = "图像右边缘向外扩充的像素列数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("BorderType", "Border Type", "enum", Description = "扩展边框像素生成模式：支持固定颜色常量填充、边缘像素复制、边界镜像反射、Reflect101 镜像或对侧周期环绕。", DefaultValue = "Constant", Options = new[] { "Constant|常量填充", "Replicate|边缘复制", "Reflect|镜像反射", "Reflect101|镜像反射101", "Wrap|周期环绕" })]
[OperatorParam("Color", "Color", "string", Description = "常量填充模式（Constant）下的边框颜色，采用严格的 #RRGGBB 或 #RRGGBBAA 十六进制格式（按源位深自动缩放，C1 取 BT.601 亮度，C4 含 Alpha）。", DefaultValue = "#000000")]
[OperatorParameterRule(
    "Color",
    DisabledWhenAll = new[] { "BorderType!=Constant" },
    HiddenWhenAll = new[] { "BorderType!=Constant" },
    IgnoredWhenAll = new[] { "BorderType!=Constant" },
    ReasonCode = CopyMakeBorderCore.ColorRuleReasonCode)]
public class CopyMakeBorderOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CopyMakeBorder;

    public CopyMakeBorderOperator(ILogger<CopyMakeBorderOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CopyMakeBorderCore.TryNormalizeInputImagePort(inputs, out var portError))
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

        if (!TryGetInputImage(inputs, CopyMakeBorderCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        if (!CopyMakeBorderCore.TryResolveParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var depth = src.Depth();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        if (!CopyMakeBorderCore.TryBuildOutputPlan(
                parameters,
                src.Cols,
                src.Rows,
                depthName,
                src.Channels(),
                out var plan,
                out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_NONFINITE_INPUT: Input {depthName} image contains NaN or Infinity values."));
        }

        var borderType = MapBorderType(parameters.BorderType);
        var borderColor = new Scalar(
            plan.BorderScalar.V0,
            plan.BorderScalar.V1,
            plan.BorderScalar.V2,
            plan.BorderScalar.V3);

        Mat? result = new Mat();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Cv2.CopyMakeBorder(
                src,
                result,
                parameters.Top,
                parameters.Bottom,
                parameters.Left,
                parameters.Right,
                borderType,
                borderColor);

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
        CopyMakeBorderCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static BorderTypes MapBorderType(CopyMakeBorderMode mode) => mode switch
    {
        CopyMakeBorderMode.Constant => BorderTypes.Constant,
        CopyMakeBorderMode.Replicate => BorderTypes.Replicate,
        CopyMakeBorderMode.Reflect => BorderTypes.Reflect,
        CopyMakeBorderMode.Reflect101 => BorderTypes.Reflect101,
        CopyMakeBorderMode.Wrap => BorderTypes.Wrap,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported CopyMakeBorder mode.")
    };
}
