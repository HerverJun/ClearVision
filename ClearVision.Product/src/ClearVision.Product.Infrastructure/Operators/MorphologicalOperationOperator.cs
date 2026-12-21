// MorphologicalOperationOperator.cs
// 形态学操作算子
// 执行腐蚀、膨胀、开闭等形态学处理
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "形态学操作",
    Description = "支持腐蚀、膨胀、开运算、闭运算、梯度、顶帽、黑帽等形态学操作。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "morphology"
)]
[AlgorithmInfo(
    Name = "多模式灰阶与二值图像形态学变换",
    CoreApi = "MorphologicalOperationCore.TryResolveParameters -> Cv2.CheckRange -> MorphologyExecutionHelper.Execute -> Cv2.GetStructuringElement -> Cv2.MorphologyEx",
    ImplementationStrategy = "前置按 InvariantCulture 严格校验 7 种标准形态学运算、3 种结构元素形状、各向异性核宽高、迭代次数及双轴锚点边界（拒绝单轴 -1 与越界锚点），并对 CV_32F 输入/输出执行前后端有限值门禁（拦截 NaN/±Infinity 输入与梯度/顶帽/黑帽极端浮点相减上溢），调用 OpenCV MorphologyEx 对 8U/16U/32F 的 1/3/4 通道图像逐通道保位深执行形态学滤波。",
    TimeComplexity = "O(W*H*Kw*Kh*Iterations)（矩形核享受 OpenCV 行列可分离极值滤波优化）",
    TypicalLatency = "1080p 单通道图像（3×3~9×9 核，1 次迭代）通常 < 2 ms",
    SpaceComplexity = "O(W*H*C)",
    SuitableUseCases = new[] { "二值掩膜去毛刺、消除孤立椒盐噪点（开运算）、桥接断裂边缘与填充内部小孔洞（闭运算）。", "光照缓慢起伏背景下的细小亮斑提取（顶帽）或暗色缺陷增强（黑帽）以及边缘轮廓粗提取（梯度）。" },
    UnsuitableUseCases = new[] { "仅需对稀疏前景区域做集合形态变换的大图场景（直接处理全图矩阵不如游程编码 Region 形态学算子高效）。", "需要保持细线单像素拓扑连通性而不发生蚀断的精细结构（应配合骨架化或保边滤波）。" },
    KnownLimitations = new[] { "仅支持 CV_8U、CV_16U、CV_32F 位深的 1/3/4 通道图像，且 CV_32F 输入与运算结果均要求有限浮点值。", "AnchorX 与 AnchorY 必须同时为 -1（几何中心）或同时为核宽高边界内的非负整数；大尺寸椭圆形结构元素在多次迭代下计算开销明显高于可分离的矩形核。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(MorphologicalOperationImageContractProvider))]
[OperatorGenerationDependency(typeof(MorphologicalOperationCore))]
[OperatorGenerationDependency(typeof(MorphologicalOperationImageContractProvider))]
[OperatorGenerationDependency(typeof(MorphologyExecutionHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorParameterRule("Operation", ReasonCode = MorphologicalOperationCore.OperationRuleReasonCode)]
[OperatorParameterRule("KernelShape", ReasonCode = MorphologicalOperationCore.KernelShapeRuleReasonCode)]
[OperatorParameterRule("KernelWidth", ReasonCode = MorphologicalOperationCore.KernelWidthRuleReasonCode)]
[OperatorParameterRule("KernelHeight", ReasonCode = MorphologicalOperationCore.KernelHeightRuleReasonCode)]
[OperatorParameterRule("Iterations", ReasonCode = MorphologicalOperationCore.IterationsRuleReasonCode)]
[OperatorParameterRule("AnchorX", ReasonCode = MorphologicalOperationCore.AnchorXRuleReasonCode)]
[OperatorParameterRule("AnchorY", ReasonCode = MorphologicalOperationCore.AnchorYRuleReasonCode)]
[OperatorOutputRule("Image", ReasonCode = MorphologicalOperationCore.OutputImageRuleReasonCode)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待处理的二值图、灰度图或多通道彩色图像（支持 CV_8U、CV_16U、CV_32F 的 1/3/4 通道图像，逐通道独立保位深执行形态学滤波）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "经指定结构元素与形态学运算处理后的结果图像，通道数与位深同输入。")]
[OperatorParam("Operation", "Operation", "enum", DefaultValue = "Close", Options = new[] { "Erode|腐蚀", "Dilate|膨胀", "Open|开运算", "Close|闭运算", "Gradient|形态学梯度", "TopHat|顶帽", "BlackHat|黑帽" }, Description = "形态学运算类型：开运算消除细小亮噪点，闭运算弥合暗孔洞与断裂，顶帽/黑帽提取局部亮/暗细节。")]
[OperatorParam("KernelShape", "Kernel Shape", "enum", DefaultValue = "Rect", Options = new[] { "Rect|矩形", "Cross|十字形", "Ellipse|椭圆形" }, Description = "结构元素几何形状：矩形具有强方向性，椭圆形接近各向同性适合平滑圆弧轮廓，十字形仅连接四邻域。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 51, Description = "结构元素的水平宽度（1~51 px），针对横向纹理或裂纹连接可单独增大宽度。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 51, Description = "结构元素的垂直高度（1~51 px），可与宽度独立配置以构建各向异性长条形结构元素。")]
[OperatorParam("Iterations", "Iterations", "int", DefaultValue = 1, Min = 1, Max = 10, Description = "基础形态学操作的连续重复迭代次数（1~10 次），多次小核迭代可近似更大感受野。")]
[OperatorParam("AnchorX", "Anchor X", "int", DefaultValue = -1, Description = "结构元素锚点水平坐标（px，须与 AnchorY 同时为 -1 表示几何中心，或同时为 [0, KernelWidth - 1] 范围内的非负整数）。")]
[OperatorParam("AnchorY", "Anchor Y", "int", DefaultValue = -1, Description = "结构元素锚点垂直坐标（px，须与 AnchorX 同时为 -1 表示几何中心，或同时为 [0, KernelHeight - 1] 范围内的非负整数；单轴 -1 或越界锚点将被前置拒绝）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!MorphologicalOperationCore.TryNormalizeImageInputKey(inputs, out var hasImageEntry, out var inputKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputKeyError));
        }

        if (hasImageEntry &&
            !ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        if (!MorphologicalOperationCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!MorphologicalOperationCore.TryValidateImageLayout(
                depthName,
                src.Channels(),
                out var imageDepth,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (imageDepth == MorphologicalOperationImageDepth.Cv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{MorphologicalOperationCore.FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity values."));
        }

        Mat? dst = null;
        try
        {
            dst = MorphologyExecutionHelper.Execute(
                src,
                parameters.CanonicalOperation,
                parameters.CanonicalKernelShape,
                parameters.KernelWidth,
                parameters.KernelHeight,
                parameters.Iterations,
                parameters.AnchorX,
                parameters.AnchorY);

            if (dst.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Morphological operation produced an empty output image."));
            }

            if (dst.Depth() == MatType.CV_32F && !Cv2.CheckRange(dst, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{MorphologicalOperationCore.FailureCodeNonFiniteOutput}: Morphological operation '{parameters.CanonicalOperation}' produced non-finite CV_32F output values."));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = dst;
            dst = null;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                { "Operation", parameters.CanonicalOperation },
                { "KernelShape", parameters.CanonicalKernelShape },
                { "KernelSize", parameters.KernelSizeLabel },
                { "Iterations", parameters.Iterations },
                { "AnchorX", parameters.AnchorX },
                { "AnchorY", parameters.AnchorY }
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Morphological operation execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Morphological operation execution failed: {ex.Message}"));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        MorphologicalOperationCore.ValidateParameters(@operator);
}
