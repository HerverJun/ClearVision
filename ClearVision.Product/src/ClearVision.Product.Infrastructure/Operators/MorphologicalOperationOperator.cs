// MorphologicalOperationOperator.cs
// 形态学操作算子
// 执行腐蚀、膨胀、开闭等形态学处理
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "形态学操作",
    Description = "支持腐蚀、膨胀、开运算、闭运算、梯度、顶帽、黑帽等形态学操作。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "morphology"
)]
[AlgorithmInfo(
    Name = "多模式灰阶与二值图像形态学变换",
    CoreApi = "MorphologyExecutionHelper.Execute -> Cv2.GetStructuringElement -> Cv2.MorphologyEx",
    ImplementationStrategy = "支持独立配置宽高与形状（矩形、十字形、椭圆形）的二维结构元素及自定义锚点，调用 OpenCV MorphologyEx 统一执行腐蚀、膨胀、开运算、闭运算、形态学梯度、顶帽或黑帽变换。",
    TimeComplexity = "O(W*H*Kw*Kh*Iterations)（矩形核享受 OpenCV 行列可分离极值滤波优化）",
    TypicalLatency = "1080p 单通道图像（3×3~9×9 核，1 次迭代）通常 < 2 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "二值掩膜去毛刺、消除孤立椒盐噪点（开运算）、桥接断裂边缘与填充内部小孔洞（闭运算）。", "光照缓慢起伏背景下的细小亮斑提取（顶帽）或暗色缺陷增强（黑帽）以及边缘轮廓粗提取（梯度）。" },
    UnsuitableUseCases = new[] { "仅需对稀疏前景区域做集合形态变换的大图场景（直接处理全图矩阵不如游程编码 Region 形态学算子高效）。", "需要保持细线单像素拓扑连通性而不发生蚀断的精细结构（应配合骨架化或保边滤波）。" },
    KnownLimitations = new[] { "AnchorX 与 AnchorY 必须同时不为 -1 才会启用自定义锚点，且未在 ValidateParameters 中拦截超出核宽高范围的非法正整数锚点。", "大尺寸椭圆形结构元素在多次迭代下计算开销明显高于可分离的矩形核。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待处理的二值图、灰度图或多通道彩色图像（逐通道独立执行形态学滤波）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "经指定结构元素与形态学运算处理后的结果图像，通道数与位深同输入。")]
[OperatorParam("Operation", "Operation", "enum", DefaultValue = "Close", Options = new[] { "Erode|腐蚀", "Dilate|膨胀", "Open|开运算", "Close|闭运算", "Gradient|形态学梯度", "TopHat|顶帽", "BlackHat|黑帽" }, Description = "形态学运算类型：开运算消除细小亮噪点，闭运算弥合暗孔洞与断裂，顶帽/黑帽提取局部亮/暗细节。")]
[OperatorParam("KernelShape", "Kernel Shape", "enum", DefaultValue = "Rect", Options = new[] { "Rect|矩形", "Cross|十字形", "Ellipse|椭圆形" }, Description = "结构元素几何形状：矩形具有强方向性，椭圆形接近各向同性适合平滑圆弧轮廓，十字形仅连接四邻域。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 51, Description = "结构元素的水平宽度（1~51 px），针对横向纹理或裂纹连接可单独增大宽度。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 51, Description = "结构元素的垂直高度（1~51 px），可与宽度独立配置以构建各向异性长条形结构元素。")]
[OperatorParam("Iterations", "Iterations", "int", DefaultValue = 1, Min = 1, Max = 10, Description = "基础形态学操作的连续重复迭代次数（1~10 次），多次小核迭代可近似更大感受野。")]
[OperatorParam("AnchorX", "Anchor X", "int", DefaultValue = -1, Description = "结构元素锚点水平坐标（px，默认 -1 表示自动取结构元素几何中心；与 AnchorY 同时非 -1 时生效）。")]
[OperatorParam("AnchorY", "Anchor Y", "int", DefaultValue = -1, Description = "结构元素锚点垂直坐标（px，默认 -1 表示自动取结构元素几何中心；越界锚点将由 OpenCV 抛出运行异常）。")]
public class MorphologicalOperationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.MorphologicalOperation;

    public MorphologicalOperationOperator(ILogger<MorphologicalOperationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var operation = GetStringParam(@operator, "Operation", "Close");
        var kernelShape = GetStringParam(@operator, "KernelShape", "Rect");
        var kernelWidth = GetIntParam(@operator, "KernelWidth", 3, min: 1, max: 51);
        var kernelHeight = GetIntParam(@operator, "KernelHeight", 3, min: 1, max: 51);
        var iterations = GetIntParam(@operator, "Iterations", 1, min: 1, max: 10);
        var anchorX = GetIntParam(@operator, "AnchorX", -1);
        var anchorY = GetIntParam(@operator, "AnchorY", -1);

        var dst = MorphologyExecutionHelper.Execute(
            src,
            operation,
            kernelShape,
            kernelWidth,
            kernelHeight,
            iterations,
            anchorX,
            anchorY);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Operation", operation },
            { "KernelShape", kernelShape },
            { "KernelSize", $"{kernelWidth}x{kernelHeight}" },
            { "Iterations", iterations }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var operation = GetStringParam(@operator, "Operation", "Close");
        if (!MorphologyExecutionHelper.IsValidOperation(operation))
        {
            return ValidationResult.Invalid($"Unsupported morphology operation: {operation}");
        }

        var kernelShape = GetStringParam(@operator, "KernelShape", "Rect");
        if (!MorphologyExecutionHelper.IsValidShape(kernelShape))
        {
            return ValidationResult.Invalid($"Unsupported kernel shape: {kernelShape}");
        }

        var kernelWidth = GetIntParam(@operator, "KernelWidth", 3);
        if (kernelWidth < 1 || kernelWidth > 51)
        {
            return ValidationResult.Invalid("KernelWidth must be between 1 and 51.");
        }

        var kernelHeight = GetIntParam(@operator, "KernelHeight", 3);
        if (kernelHeight < 1 || kernelHeight > 51)
        {
            return ValidationResult.Invalid("KernelHeight must be between 1 and 51.");
        }

        var iterations = GetIntParam(@operator, "Iterations", 1);
        if (iterations < 1 || iterations > 10)
        {
            return ValidationResult.Invalid("Iterations must be between 1 and 10.");
        }

        return ValidationResult.Valid();
    }
}
