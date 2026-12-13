// BilateralFilterOperator.cs
// 双边滤波算子 - 边缘保留的平滑滤波
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 双边滤波算子 - 边缘保留的平滑滤波
/// </summary>
[OperatorMeta(
    DisplayName = "双边滤波",
    Description = "边缘保留的平滑滤波",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "filter",
    Keywords = new[] { "双边", "滤波", "边缘保留", "平滑", "纹理", "Bilateral", "Edge-preserving" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "保边双边平滑滤波",
    CoreApi = "SpatialFilterKernel.Apply -> Cv2.BilateralFilter",
    ImplementationStrategy = "通过共享空间滤波内核校验位深与通道契约，将滤波直径规范化为不小于 3 的奇数并从 MatPool 租借目标缓冲区，结合空间距离权重与像素灰阶/色彩差权重执行保边加权平均。",
    TimeComplexity = "O(W×H×D²)",
    TypicalLatency = "非线性权重计算开销显著高于高斯/均值滤波，耗时随有效直径 D 平方增长",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "金属、塑胶等工件表面细微纹理平滑去噪且需保持边缘轮廓锐利度以供后续亚像素测量", "缺陷检测前抑制平坦背景随机传感器噪声而不模糊真实划痕或台阶边缘" },
    UnsuitableUseCases = new[] { "高密度椒盐脉冲噪声去除（孤立极值点难以被值域高斯权重消除，应优先使用中值滤波）", "超高速节拍且大核半径的全局模糊平滑（建议改用可分离高斯滤波或均值滤波）" },
    KnownLimitations = new[] { "受共享滤波契约与 OpenCV 双边滤波限制，仅支持 CV_8U 与 CV_32F 位深的 1 通道或 3 通道图像（不支持 4 通道及 CV_16U/CV_64F）", "输入直径会被规范化为有效奇数直径 max(3, 2×floor(Diameter/2)+1)，因此设置 1 或 2 时实际按直径 3 执行" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SpatialFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(SpatialFilterKernel))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待执行保边平滑的输入图像，仅支持 CV_8U 或 CV_32F 位深的单通道灰度图或三通道彩色图（拒绝含 NaN/Infinity 的浮点图）。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "双边滤波去噪后的输出图像，完整保留输入图像的分辨率、通道数与数值位深。")]
[OperatorParam("Diameter", "直径", "int", Description = "滤波像素邻域直径（单位 px，范围 1~25）；运行时自动规范化为不小于 3 的奇数有效直径。", DefaultValue = 9, Min = 1, Max = 25)]
[OperatorParam("SigmaColor", "色彩Sigma", "double", Description = "值域（色彩/灰阶）高斯核标准差（范围 1~255），值越大允许跨越大灰阶落差进行混合，保边能力随之减弱。", DefaultValue = 75.0, Min = 1.0, Max = 255.0)]
[OperatorParam("SigmaSpace", "空间Sigma", "double", Description = "空域（像素坐标距离）高斯核标准差（单位 px，范围 1~255），控制较远邻域像素在规定直径内的平滑权重。", DefaultValue = 75.0, Min = 1.0, Max = 255.0)]
public class BilateralFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BilateralFilter;

    public BilateralFilterOperator(ILogger<BilateralFilterOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var diameter = GetIntParam(@operator, "Diameter", 9, min: 1, max: 25);
        var sigmaColor = GetDoubleParam(@operator, "SigmaColor", 75.0, min: 1, max: 255);
        var sigmaSpace = GetDoubleParam(@operator, "SigmaSpace", 75.0, min: 1, max: 255);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var settings = new SpatialFilterSettings(
            SpatialFilterMode.Bilateral,
            BorderType: 4,
            Diameter: diameter,
            SigmaColor: sigmaColor,
            SigmaSpace: sigmaSpace);
        if (!SpatialFilterKernel.TryValidate(settings, out var validationError) ||
            !SpatialFilterKernel.TryValidateInput(src, settings, OperatorType.BilateralFilter, out validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var dst = MatPool.Shared.Rent(src.Width, src.Height, src.Type());
        SpatialFilterAppliedSettings applied;
        try
        {
            applied = SpatialFilterKernel.Apply(src, dst, settings, OperatorType.BilateralFilter);
        }
        catch
        {
            MatPool.Shared.Return(dst);
            throw;
        }

        // P0: 使用ImageWrapper实现零拷贝输出
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            ["FilterMode"] = applied.Mode.ToString(),
            ["DiameterRequested"] = diameter,
            ["DiameterApplied"] = applied.Diameter,
            ["SigmaColorApplied"] = applied.SigmaColor,
            ["SigmaSpaceApplied"] = applied.SigmaSpace
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var diameter = GetIntParam(@operator, "Diameter", 9);
        var sigmaColor = GetDoubleParam(@operator, "SigmaColor", 75.0);
        var sigmaSpace = GetDoubleParam(@operator, "SigmaSpace", 75.0);

        var settings = new SpatialFilterSettings(
            SpatialFilterMode.Bilateral,
            BorderType: 4,
            Diameter: diameter,
            SigmaColor: sigmaColor,
            SigmaSpace: sigmaSpace);
        return SpatialFilterKernel.TryValidate(settings, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
