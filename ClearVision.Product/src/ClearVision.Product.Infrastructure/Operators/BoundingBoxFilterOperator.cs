// BoundingBoxFilterOperator.cs
// 边界框过滤算子
// 按面积、类别、置信度等条件过滤检测框
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using DetectionListValue = ClearVision.Product.Core.ValueObjects.DetectionList;
using DetectionResultValue = ClearVision.Product.Core.ValueObjects.DetectionResult;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Filters detection boxes by area/class/region/score.
/// </summary>
[OperatorMeta(
    DisplayName = "候选框筛选",
    Description = "按面积、类别、区域或分数过滤检测结果。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "filter",
    Keywords = new[] { "bounding box filter", "detection filter", "class filter", "area filter", "score" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(BoundingBoxFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(BoundingBoxFilterCore))]
[OperatorGenerationDependency(typeof(BoundingBoxFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "检测边界框多维条件过滤与安全视口叠加可视化",
    CoreApi = "BoundingBoxFilterCore（TryParseParameters / TryEvaluate / BuildVisualizationDetections / TryClipRectToSafeViewport）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas + OpenCvSharp.Cv2.Rectangle / Cv2.PutText",
    ImplementationStrategy = "严格按 CultureInfo.InvariantCulture 与有限值门禁校验参数与多格式检测列表（拒绝重复参数、null 项、NaN/±Infinity 及负宽高）；面积采用双精度乘法防溢出；按活跃 FilterMode 物理隔离专属参数后执行面积区间、类别集合（空留白保留全部）、中心点半开区间矩形落入或置信度阈值筛选并叠加 MinScore 后置门限；可选 Image 经 28 变体契约准入转为 CV_8UC3 画布并在 [-16384, 16384] 安全视口裁剪后绘制。",
    TimeComplexity = "O(N) 过滤；启用图像可视化去重时最坏 O(N^2)",
    TypicalLatency = "纯数据 < 0.3 ms；含图像绘制约 1~4 ms",
    SpaceComplexity = "O(N)，含图像输出时额外克隆一帧 CV_8UC3 图像内存",
    SuitableUseCases = new[] { "在目标检测后剔除面积过大过小的噪点框或非关注类别。", "限定矩形有效检测区域（按框中心点落入判定）并过滤低置信度候选框。" },
    UnsuitableUseCases = new[] { "消除同类别高重叠冗余框（应使用候选框抑制 BoxNms 算子）。", "任意多边形或旋转矩形区域的精确几何裁剪。" },
    KnownLimitations = new[] { "Region 模式在 RegionW<=0 或 RegionH<=0 时将视作无效空区域并过滤掉所有候选框。", "可视化图层内部会对置信度 >= max(MinScore, 0.25) 的框做 IoU>0.45 简化抽稀显示，不影响 Detections 实际数据输出。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Detections", "检测结果", PortDataType.DetectionList, IsRequired = true, Description = "待筛选的候选框列表，支持 DetectionList、DetectionResult 序列、单个 DetectionResult 或含 X/Y/Width/Height 键的字典集合。")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像）；提供非空图像时将在转换后的 CV_8UC3 画布上叠加绘制输入框（IN）、区域框与保留框（KEEP）。")]
[OutputPort("Detections", "筛选结果", PortDataType.DetectionList, Description = "满足当前过滤模式及最低分数门限的保留检测框列表（DetectionList）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加了筛选前后候选框与区域边框的 CV_8UC3 可视化图像；未提供输入图像时不包含该输出键。")]
[OutputPort("Count", "保留数量", PortDataType.Integer, Description = "通过筛选条件保留下来的检测框总数量。")]
[OperatorParam("FilterMode", "Filter Mode", "enum", DefaultValue = "Area", Options = new[] { "Area|按面积", "Class|按类别", "Region|按区域", "Score|按分数" }, Description = "主筛选维度：按框像素面积区间、目标类别白名单、中心点所在矩形区域或置信度分数过滤。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 0, Min = 0, Description = "Area 模式下的最小包围盒面积阈值（平方像素，含边界），需小于等于 MaxArea。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 9999999, Min = 0, Description = "Area 模式下的最大包围盒面积阈值（平方像素，含边界），需大于等于 MinArea。")]
[OperatorParam("TargetClasses", "Target Classes", "string", DefaultValue = "", IsRequired = false, Description = "Class 模式下允许保留的目标类别名称列表，多个类别以英文逗号分隔（忽略大小写）；留空则保留全部类别。")]
[OperatorParam("MinScore", "Min Score", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最低置信度阈值（0.0~1.0）；在 Score 模式作为主条件，在其他模式下大于 0 时也会作为后置附加过滤条件生效。")]
[OperatorParam("RegionX", "Region X", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形左上角 X 坐标（像素），仅保留中心点落入该矩形的候选框。")]
[OperatorParam("RegionY", "Region Y", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形左上角 Y 坐标（像素），仅保留中心点落入该矩形的候选框。")]
[OperatorParam("RegionW", "Region Width", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形宽度（像素，右边界开区间）；小于等于 0 时输出空结果。")]
[OperatorParam("RegionH", "Region Height", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形高度（像素，下边界开区间）；小于等于 0 时输出空结果。")]
[OperatorParameterRule(
    "MinArea",
    DisabledWhenAll = new[] { "FilterMode!=Area" },
    HiddenWhenAll = new[] { "FilterMode!=Area" },
    IgnoredWhenAll = new[] { "FilterMode!=Area" },
    ReasonCode = BoundingBoxFilterCore.MinAreaRuleReasonCode)]
[OperatorParameterRule(
    "MaxArea",
    DisabledWhenAll = new[] { "FilterMode!=Area" },
    HiddenWhenAll = new[] { "FilterMode!=Area" },
    IgnoredWhenAll = new[] { "FilterMode!=Area" },
    ReasonCode = BoundingBoxFilterCore.MaxAreaRuleReasonCode)]
[OperatorParameterRule(
    "TargetClasses",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "FilterMode!=Class" },
    HiddenWhenAll = new[] { "FilterMode!=Class" },
    IgnoredWhenAll = new[] { "FilterMode!=Class" },
    ReasonCode = BoundingBoxFilterCore.TargetClassesRuleReasonCode)]
[OperatorParameterRule(
    "RegionX",
    DisabledWhenAll = new[] { "FilterMode!=Region" },
    HiddenWhenAll = new[] { "FilterMode!=Region" },
    IgnoredWhenAll = new[] { "FilterMode!=Region" },
    ReasonCode = BoundingBoxFilterCore.RegionRuleReasonCode)]
[OperatorParameterRule(
    "RegionY",
    DisabledWhenAll = new[] { "FilterMode!=Region" },
    HiddenWhenAll = new[] { "FilterMode!=Region" },
    IgnoredWhenAll = new[] { "FilterMode!=Region" },
    ReasonCode = BoundingBoxFilterCore.RegionRuleReasonCode)]
[OperatorParameterRule(
    "RegionW",
    DisabledWhenAll = new[] { "FilterMode!=Region" },
    HiddenWhenAll = new[] { "FilterMode!=Region" },
    IgnoredWhenAll = new[] { "FilterMode!=Region" },
    ReasonCode = BoundingBoxFilterCore.RegionRuleReasonCode)]
[OperatorParameterRule(
    "RegionH",
    DisabledWhenAll = new[] { "FilterMode!=Region" },
    HiddenWhenAll = new[] { "FilterMode!=Region" },
    IgnoredWhenAll = new[] { "FilterMode!=Region" },
    ReasonCode = BoundingBoxFilterCore.RegionRuleReasonCode)]
public class BoundingBoxFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BoxFilter;

    public BoundingBoxFilterOperator(ILogger<BoundingBoxFilterOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeInputPortKey(inputs, "Detections", out var detError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(detError));
        }

        if (!TryValidateAndResolveOptionalImage(@operator, inputs, out var sourceMat, out var imageError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        if (!BoundingBoxFilterCore.TryEvaluate(@operator, inputs, out var evaluation, out var evalError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(evalError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var detections = evaluation.InputDetections;
        var resultDetections = evaluation.KeptDetections;
        var outputList = evaluation.OutputList;
        var minScore = evaluation.Parameters.MinScore;
        var region = evaluation.Parameters.Region;

        if (sourceMat is not null && !sourceMat.Empty())
        {
            Mat? canvas = null;
            try
            {
                var incomingVisualizationDetections = BuildVisualizationDetections(detections, minScore);
                var keptVisualizationDetections = BuildVisualizationDetections(resultDetections, minScore);

                canvas = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(sourceMat);
                DrawDetections(canvas, incomingVisualizationDetections, new Scalar(255, 120, 0), 1, "IN");

                if (region.IsNonEmpty &&
                    BoundingBoxFilterCore.TryClipRectToSafeViewport(
                        region.X,
                        region.Y,
                        region.Width,
                        region.Height,
                        canvas.Width,
                        canvas.Height,
                        out var drawRegion))
                {
                    Cv2.Rectangle(
                        canvas,
                        new Rect(drawRegion.X, drawRegion.Y, drawRegion.Width, drawRegion.Height),
                        new Scalar(255, 200, 0),
                        1);
                }

                DrawDetections(canvas, keptVisualizationDetections, new Scalar(0, 255, 0), 2, "KEEP");

                cancellationToken.ThrowIfCancellationRequested();

                var output = CreateImageOutput(canvas, new Dictionary<string, object>
                {
                    { "Detections", outputList },
                    { "ReceivedCount", detections.Count },
                    { "Count", outputList.Count },
                    { "ReceivedVisualizationCount", incomingVisualizationDetections.Count },
                    { "VisualizationCount", keptVisualizationDetections.Count }
                });
                canvas = null;

                return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "BoundingBoxFilter visualization rendering failed.");
                return Task.FromResult(OperatorExecutionOutput.Failure($"BoundingBoxFilter visualization rendering failed: {ex.Message}"));
            }
            finally
            {
                canvas?.Dispose();
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Detections", outputList },
            { "ReceivedCount", detections.Count },
            { "Count", outputList.Count }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        BoundingBoxFilterCore.ValidateParameters(@operator);

    // 保留原签名与可见性以兼容既有反射契约测试。
    private static List<DetectionResultValue> BuildVisualizationDetections(
        List<DetectionResultValue> detections,
        double minScore) =>
        BoundingBoxFilterCore.BuildVisualizationDetections(detections, minScore);

    private static bool TryNormalizeInputPortKey(
        Dictionary<string, object>? inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        if (!BoundingBoxFilterCore.TryGetOptionalInputEntry(
                inputs,
                canonicalPortName,
                out var hasEntry,
                out var matchedKey,
                out var value,
                out error))
        {
            return false;
        }

        if (hasEntry && !string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = value!;
        }

        return true;
    }

    private bool TryValidateAndResolveOptionalImage(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out Mat? sourceMat,
        out string error)
    {
        sourceMat = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        if (!BoundingBoxFilterCore.TryGetOptionalInputEntry(
                inputs,
                "Image",
                out var hasImage,
                out var matchedKey,
                out var rawImage,
                out error))
        {
            return false;
        }

        if (!hasImage || rawImage is null)
        {
            return true;
        }

        if (!string.Equals(matchedKey, "Image", StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs["Image"] = rawImage;
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper is null)
        {
            error = "Input 'Image' is not a valid image.";
            return false;
        }

        var candidateMat = imageWrapper.GetMat();
        if (candidateMat.Empty() || candidateMat.Rows <= 0 || candidateMat.Cols <= 0)
        {
            return true;
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            error = contractError;
            return false;
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(candidateMat.Depth());
        if (!BoundingBoxFilterCore.IsSupportedImageLayout(depthName, candidateMat.Channels(), out _, out error))
        {
            return false;
        }

        if (depthName == BoundingBoxFilterCore.DepthCv32F && !Cv2.CheckRange(candidateMat, quiet: true))
        {
            error = $"{BoundingBoxFilterCore.FailureCodeNonFiniteInput}: Input 'Image' CV_32F image contains NaN or Infinity values.";
            return false;
        }

        sourceMat = candidateMat;
        return true;
    }

    private static void DrawDetections(
        Mat image,
        IEnumerable<DetectionResultValue> detections,
        Scalar color,
        int thickness,
        string tag)
    {
        foreach (var detection in detections)
        {
            if (!BoundingBoxFilterCore.TryClipRectToSafeViewport(
                    detection.X,
                    detection.Y,
                    detection.Width,
                    detection.Height,
                    image.Width,
                    image.Height,
                    out var clipped))
            {
                continue;
            }

            Cv2.Rectangle(image, new Rect(clipped.X, clipped.Y, clipped.Width, clipped.Height), color, thickness);
            var text = $"{tag}:{detection.Label} {detection.Confidence:P0}";
            Cv2.PutText(
                image,
                text,
                new Point(clipped.LabelX, clipped.LabelY),
                HersheyFonts.HersheySimplex,
                0.4,
                color,
                1);
        }
    }
}
