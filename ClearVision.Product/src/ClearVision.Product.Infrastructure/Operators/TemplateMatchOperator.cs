// TemplateMatchOperator.cs
// 模板匹配算子 - 在图像中查找模板位置
// 作者：ClearVision Team

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 模板匹配算子 - 在图像中查找模板位置。
/// </summary>
[OperatorMeta(
    DisplayName = "模板匹配",
    Description = "执行经典模板匹配与归一化梯度向量匹配（NGVC），支持空间-姿态金字塔粗精搜索；多目标结果通过基于 IoU 的 NMS 去重。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "template",
    Keywords = new[] { "模板匹配", "定位", "找图", "Template", "Match", "Locate", "NGVC", "GradientVector" },
    Version = "1.4.0"
)]
[OperatorImageContractProvider(typeof(TemplateMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(TemplateMatchCore))]
[OperatorGenerationDependency(typeof(TemplateMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[AlgorithmInfo(
    Name = "多域模板匹配与归一化梯度向量匹配（NGVC）",
    CoreApi = "OpenCvSharp.Cv2.MatchTemplate (Gray/Edge/Gradient) + 逐像素单位梯度向量互相关 (NGVC) + 3x3 二次曲面亚像素插值 + 确定性 IoU NMS",
    ImplementationStrategy = "将源图像与模板转换至指定匹配域（原始灰度、Otsu 自适应 Canny 边缘、Sobel 归一化梯度幅值或逐像素单位归一化梯度向量场 NGVC），支持固定位姿滑动相关或启用 EnablePoseSearch 执行空间-姿态金字塔旋转尺度粗精搜索；对响应峰进行 3x3 局部二次曲面插值（含 Hessian 退化保护）提取亚像素偏移与峰曲率，并以确定性 IoU 非极大值抑制输出最多 MaxMatches 个目标。",
    TimeComplexity = "固定位姿约为 O(W*H log(W*H))（OpenCV 频域/滑动卷积）；启用姿态搜索约为 O(sum_l(A_l * S_l * P_l))",
    TypicalLatency = "固定位姿通常 1~10 ms；启用旋转尺度姿态金字塔搜索视姿态网格大小约 10~80 ms",
    SpaceComplexity = "O(W*H + W_t*H_t)，用于特征域特征图、双通道梯度向量场与响应矩阵",
    SuitableUseCases = new[]
    {
        "位移为主或小范围旋转缩放下的印刷标识、丝印图案、电子元器件与基准 Mark 点高精度定位。",
        "存在局部镜面反光、非均匀照明或低对比度衰减的场景（推荐使用 GradientVector 归一化梯度向量域）。",
        "需要同时输出规范化分数、亚像素峰值偏移、响应峰曲率及多目标列表的定量定位任务。"
    },
    UnsuitableUseCases = new[]
    {
        "存在显著三维透视倾斜或局部柔性形变的目标（应改用平面特征匹配或局部可变形匹配算子）。",
        "大角度全周（0°~360°）加宽尺度范围的高速稀疏轮廓定位（推荐优先使用旋转尺度模板匹配的 SparseGradient 模式）。"
    },
    KnownLimitations = new[]
    {
        "模板图像宽高不得超过源图像或有效搜索 ROI 尺寸，否则直接返回执行失败。",
        "当 Domain 选为 GradientVector 时，底层固定采用归一化梯度向量点积相关，Method 参数不参与计算。",
        "SqDiff 与 SqDiffNormed 原始响应越小越优，算子已将其统一映射为越大越优的 NormalizedScore（0~1）与 Threshold 比较。",
        "OpenCV 原生带模板掩膜的 MatchTemplate 仅支持 SqDiff 与 CCorrNormed；其余方法在姿态搜索时回退为分数图掩膜过滤。",
        "输入图像、模板与可选搜索掩膜均要求 CV_8U/CV_16U/CV_32F 且通道数为 1/3/4；CV_32F 输入若含 NaN/Infinity 将直接 Fail-Closed 拦截。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorParameterRule("Method", DisabledWhenAll = new[] { "Domain==GradientVector" }, HiddenWhenAll = new[] { "Domain==GradientVector" }, IgnoredWhenAll = new[] { "Domain==GradientVector" }, ReasonCode = "TEMPLATE_MATCHING_METHOD_FIXED_FOR_GRADIENT_VECTOR")]
[OperatorParameterRule("RoiX", DisabledWhenAll = new[] { "UseRoi!=true" }, HiddenWhenAll = new[] { "UseRoi!=true" }, IgnoredWhenAll = new[] { "UseRoi!=true" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiY", DisabledWhenAll = new[] { "UseRoi!=true" }, HiddenWhenAll = new[] { "UseRoi!=true" }, IgnoredWhenAll = new[] { "UseRoi!=true" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiWidth", DisabledWhenAll = new[] { "UseRoi!=true" }, HiddenWhenAll = new[] { "UseRoi!=true" }, IgnoredWhenAll = new[] { "UseRoi!=true" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiHeight", DisabledWhenAll = new[] { "UseRoi!=true" }, HiddenWhenAll = new[] { "UseRoi!=true" }, IgnoredWhenAll = new[] { "UseRoi!=true" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("OriginX", DisabledWhenAll = new[] { "OriginMode!=Custom" }, HiddenWhenAll = new[] { "OriginMode!=Custom" }, IgnoredWhenAll = new[] { "OriginMode!=Custom" }, ReasonCode = "TEMPLATE_MATCHING_CUSTOM_ORIGIN")]
[OperatorParameterRule("OriginY", DisabledWhenAll = new[] { "OriginMode!=Custom" }, HiddenWhenAll = new[] { "OriginMode!=Custom" }, IgnoredWhenAll = new[] { "OriginMode!=Custom" }, ReasonCode = "TEMPLATE_MATCHING_CUSTOM_ORIGIN")]
[OperatorParameterRule("AngleStart", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[OperatorParameterRule("AngleExtent", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[OperatorParameterRule("AngleStep", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[OperatorParameterRule("ScaleMin", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[OperatorParameterRule("ScaleMax", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[OperatorParameterRule("ScaleStep", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[OperatorParameterRule("PyramidLevels", DisabledWhenAll = new[] { "EnablePoseSearch!=true" }, HiddenWhenAll = new[] { "EnablePoseSearch!=true" }, IgnoredWhenAll = new[] { "EnablePoseSearch!=true" }, ReasonCode = "TEMPLATE_MATCHING_POSE_SEARCH")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检索的源图像，尺寸必须不小于模板图像，支持灰度图或彩色图。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = true, Description = "用于滑动比对的目标模板图像，宽高不得大于源图像或有效搜索 ROI。")]
[InputPort("Mask", "搜索掩膜", PortDataType.Image, IsRequired = false, Description = "可选搜索区域或模板有效像素掩膜图像（非零区域参与匹配或允许峰值落点）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "标注了所有检出目标绿色矩形框、红色参考点十字与规范化分数的可视化图像。")]
[OutputPort("Position", "匹配位置", PortDataType.Point, Description = "最优匹配目标按 OriginMode 折算并叠加亚像素偏移后的参考点坐标 Position(X, Y)。")]
[OutputPort("Score", "匹配分数", PortDataType.Float, Description = "最优匹配目标的主匹配分数（与 NormalizedScore 一致，范围 0~1，越大越相似）。")]
[OutputPort("NormalizedScore", "规范化分数", PortDataType.Float, Description = "将各类匹配方法统一映射到 [0, 1] 区间且单调递增的规范化相似度得分。")]
[OutputPort("RawResponse", "原始响应值", PortDataType.Float, Description = "底层相关矩阵或梯度点积在最佳匹配峰值处的未归一化原始数值响应。")]
[OutputPort("SubpixelOffsetX", "亚像素峰值 X 偏移", PortDataType.Float, Description = "基于响应面邻域二次插值估计的峰值相对于整像素网格点的 X 亚像素偏移（单位：px）。")]
[OutputPort("SubpixelOffsetY", "亚像素峰值 Y 偏移", PortDataType.Float, Description = "基于响应面邻域二次插值估计的峰值相对于整像素网格点的 Y 亚像素偏移（单位：px）。")]
[OutputPort("PeakCurvature", "响应峰曲率", PortDataType.Float, Description = "最佳匹配点局部响应面的二阶曲率指标，反映相关峰的尖锐度与定位确定性。")]
[OutputPort("Angle", "匹配角度", PortDataType.Float, Description = "最优匹配目标的旋转角度（单位：°；未启用姿态搜索时固定为 0）。")]
[OutputPort("Scale", "匹配尺度", PortDataType.Float, Description = "最优匹配目标的缩放尺度倍率（未启用姿态搜索时固定为 1.0）。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "是否至少检出 1 个规范化分数不低于 Threshold 阈值的有效匹配目标。")]
[OutputPort("Matches", "匹配列表", PortDataType.Any, Description = "经 IoU NMS 去重后的匹配目标字典列表，含 Position、Center、TopLeft、Score、Angle、Scale 及亚像素指标。")]
[OutputPort("MatchCount", "匹配数量", PortDataType.Integer, Description = "达到分数阈值并通过 NMS 去重保留的有效匹配目标总数量。")]
[OperatorParam("Method", "匹配方法", "enum", DefaultValue = "CCoeffNormed", Options = new[]
{
    "CCoeffNormed|归一化相关系数",
    "SqDiff|平方差",
    "SqDiffNormed|归一化平方差",
    "CCorr|互相关",
    "CCorrNormed|归一化互相关",
    "CCoeff|相关系数"
}, Description = "OpenCV 经典滑动模板相似度度量方法；在 GradientVector 域下自动隐藏并由向量点积接管。")]
[OperatorParam("Domain", "匹配域", "enum", DefaultValue = "Gray", Options = new[]
{
    "Gray|灰度域",
    "Edge|边缘域",
    "Gradient|梯度幅值域",
    "GradientVector|归一化梯度向量域(NGVC)"
}, Description = "参与匹配计算的特征表示空间：Gray 为灰度，Edge 为边缘，Gradient 为梯度幅值，GradientVector 为抗高光单位梯度向量。")]
[OperatorParam("Threshold", "匹配分数阈值", "double", DefaultValue = 0.8, Min = 0.0, Max = 1.0, Description = "判定目标匹配有效的最低规范化分数阈值（0.0~1.0）。")]
[OperatorParam("MaxMatches", "最大匹配数", "int", DefaultValue = 1, Min = 1, Max = 100, Description = "经 IoU 非极大值抑制后单帧最多输出的匹配目标数量上限（1~100）。")]
[OperatorParam("UseRoi", "使用 ROI", "bool", DefaultValue = false, Description = "是否仅在 RoiX、RoiY、RoiWidth、RoiHeight 指定的矩形子区域内搜索模板。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = 0, Description = "启用 UseRoi 时，搜索区域左上角在输入图像中的 X 像素坐标（单位：px）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = 0, Description = "启用 UseRoi 时，搜索区域左上角在输入图像中的 Y 像素坐标（单位：px）。")]
[OperatorParam("RoiWidth", "ROI Width", "int", DefaultValue = 0, Min = 0, Description = "启用 UseRoi 时搜索区域的像素宽度（单位：px，须不小于模板宽度）。")]
[OperatorParam("RoiHeight", "ROI Height", "int", DefaultValue = 0, Min = 0, Description = "启用 UseRoi 时搜索区域的像素高度（单位：px，须不小于模板高度）。")]
[OperatorParam("OriginMode", "Origin Mode", "enum", DefaultValue = "Center", Options = new[] { "Center|中心", "TopLeft|左上角", "Custom|自定义" }, Description = "输出 Position 参考点在模板图像坐标系中的基准原点模式（中心、左上角或自定义坐标）。")]
[OperatorParam("OriginX", "Origin X", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考点在模板图像中的 X 像素坐标（单位：px）。")]
[OperatorParam("OriginY", "Origin Y", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考点在模板图像中的 Y 像素坐标（单位：px）。")]
[OperatorParam("EnablePoseSearch", "启用姿态搜索", "bool", DefaultValue = false, Description = "是否开启旋转角度与缩放尺度的金字塔多姿态联合搜索（关闭时仅做纯平移快速匹配）。")]
[OperatorParam("AngleStart", "角度起点", "double", DefaultValue = 0.0, Min = -180.0, Max = 180.0, Description = "启用姿态搜索时的旋转搜索起始角度（单位：°，范围 -180~180）。")]
[OperatorParam("AngleExtent", "角度范围", "double", DefaultValue = 0.0, Min = 0.0, Max = 360.0, Description = "启用姿态搜索时从 AngleStart 正向延伸的旋转角度总跨度（单位：°，范围 0~360）。")]
[OperatorParam("AngleStep", "角度步长", "double", DefaultValue = 1.0, Min = 0.1, Max = 45.0, Description = "启用姿态搜索时在最细层上的旋转角度采样步长（单位：°，0.1~45.0）。")]
[OperatorParam("ScaleMin", "最小尺度", "double", DefaultValue = 1.0, Min = 0.2, Max = 3.0, Description = "启用姿态搜索时的最小缩放倍率下限（0.2~3.0，须不大于 ScaleMax）。")]
[OperatorParam("ScaleMax", "最大尺度", "double", DefaultValue = 1.0, Min = 0.2, Max = 3.0, Description = "启用姿态搜索时的最大缩放倍率上限（0.2~3.0，须不小于 ScaleMin）。")]
[OperatorParam("ScaleStep", "尺度步长", "double", DefaultValue = 0.05, Min = 0.01, Max = 1.0, Description = "启用姿态搜索时在最细层上的缩放尺度采样间隔（0.01~1.0）。")]
[OperatorParam("PyramidLevels", "姿态搜索金字塔层数", "int", DefaultValue = 1, Min = 1, Max = 4, Description = "启用姿态搜索时由粗到精加速搜索构建的图像金字塔层数（1~4 层）。")]
public class TemplateMatchOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.TemplateMatching;

    public TemplateMatchOperator(ILogger<TemplateMatchOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TemplateMatchCore.TryNormalizeInputPorts(inputs, out var hasMask, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!TemplateMatchCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputImage(inputs, TemplateMatchCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像。"));
        }

        if (!TryGetInputImage(inputs, TemplateMatchCore.TemplateInputPort, out var templateWrapper) || templateWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供模板图像。"));
        }

        ImageWrapper? maskWrapper = null;
        if (hasMask && (!TryGetInputImage(inputs, TemplateMatchCore.MaskInputPort, out maskWrapper) || maskWrapper == null))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Mask' is not a valid image."));
        }

        var src = imageWrapper.GetMat();
        var template = templateWrapper.GetMat();
        if (src.Empty() || template.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码图像。"));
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

        if (!TryValidateMatLayoutAndFiniteness(src, TemplateMatchCore.ImageInputPort, out var srcError) ||
            !TryValidateMatLayoutAndFiniteness(template, TemplateMatchCore.TemplateInputPort, out srcError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(srcError));
        }

        Mat? rawMask = null;
        if (maskWrapper != null)
        {
            rawMask = maskWrapper.GetMat();
            if (!rawMask.Empty() &&
                !TryValidateMatLayoutAndFiniteness(rawMask, TemplateMatchCore.MaskInputPort, out var maskError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(maskError));
            }
        }

        if (template.Width > src.Width || template.Height > src.Height)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("模板尺寸不能大于源图像。"));
        }

        if (!TemplateMatchCore.TryResolveSearchRoi(
                parameters.UseRoi,
                parameters.RoiX,
                parameters.RoiY,
                parameters.RoiWidth,
                parameters.RoiHeight,
                src.Width,
                src.Height,
                out var resolvedRoi,
                out var roiError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));
        }

        var roi = new Rect(resolvedRoi.X, resolvedRoi.Y, resolvedRoi.Width, resolvedRoi.Height);
        Mat searchRegion = src;
        var disposeSearchRegion = false;
        if (parameters.UseRoi && (roi.X != 0 || roi.Y != 0 || roi.Width != src.Width || roi.Height != src.Height))
        {
            searchRegion = new Mat(src, roi);
            disposeSearchRegion = true;
        }

        try
        {
            var normalizedDomain = parameters.CanonicalDomainName;
            var isGradientVector = parameters.Domain == TemplateMatchDomainKind.GradientVector;
            var matchMethod = ToOpenCvMatchMethod(parameters.Method);
            var poseSearch = new PoseSearchOptions(
                parameters.PoseSearch.Enabled,
                parameters.PoseSearch.AngleStart,
                parameters.PoseSearch.AngleExtent,
                parameters.PoseSearch.AngleStep,
                parameters.PoseSearch.ScaleMin,
                parameters.PoseSearch.ScaleMax,
                parameters.PoseSearch.ScaleStep,
                parameters.PoseSearch.PyramidLevels);

            var (preparedSearch, preparedTemplate) = PrepareMatchImagePair(searchRegion, template, normalizedDomain);
            using var _disposePreparedSearch = preparedSearch;
            using var _disposePreparedTemplate = preparedTemplate;
            using var searchMask = PrepareSearchMask(rawMask, roi, preparedSearch.Size());

            if (!HasSufficientSignal(preparedTemplate))
            {
                return Task.FromResult(CreateNoMatchOutput(src, GetMethodDescriptor(matchMethod, normalizedDomain), preparedTemplate.Size(), "Template contains insufficient texture for stable matching.", poseSearch));
            }

            if (preparedTemplate.Width > preparedSearch.Width || preparedTemplate.Height > preparedSearch.Height)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("模板尺寸不能大于搜索区域。"));
            }

            var origin = ResolveReferenceOrigin(parameters, preparedTemplate.Size());

            List<TemplateMatchCandidate> matches;
            if (isGradientVector)
            {
                matches = poseSearch.Enabled
                    ? FindPoseMatchesGradientVector(preparedSearch, preparedTemplate, parameters.MaxMatches, parameters.Threshold, searchMask, origin, poseSearch, cancellationToken)
                    : FindFixedPoseMatchesGradientVector(preparedSearch, preparedTemplate, parameters.MaxMatches, parameters.Threshold, searchMask, origin);
            }
            else
            {
                matches = poseSearch.Enabled
                    ? FindPoseMatches(preparedSearch, preparedTemplate, parameters.MaxMatches, parameters.Threshold, matchMethod, parameters.Method, searchMask, origin, poseSearch, cancellationToken)
                    : FindFixedPoseMatches(preparedSearch, preparedTemplate, parameters.MaxMatches, parameters.Threshold, matchMethod, searchMask, origin);
            }

            if (roi.X != 0 || roi.Y != 0)
            {
                matches = matches.Select(match => match.Offset(roi.X, roi.Y)).ToList();
            }

            var isMatch = matches.Count > 0;
            var bestMatch = matches.FirstOrDefault();
            var position = bestMatch?.GetReferencePosition() ?? new Position(0, 0);
            var methodDescriptor = GetMethodDescriptor(matchMethod, normalizedDomain);
            if (!isMatch)
            {
                return Task.FromResult(CreateNoMatchOutput(src, methodDescriptor, preparedTemplate.Size(), "No match above threshold.", poseSearch));
            }

            var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            var isLargeCanvas = resultImage.Width > TemplateMatchCore.LargeCanvasDrawThreshold ||
                                resultImage.Height > TemplateMatchCore.LargeCanvasDrawThreshold;
            foreach (var match in matches)
            {
                var reference = match.GetReferencePosition();
                var refPt = new Point((int)Math.Round(reference.X), (int)Math.Round(reference.Y));
                if (isLargeCanvas)
                {
                    DrawSafeRectangle(resultImage, match.TopLeft, match.BottomRight, new Scalar(0, 255, 0), 2);
                    DrawSafeCross(resultImage, refPt, 10, new Scalar(0, 0, 255), 2);
                }
                else
                {
                    Cv2.Rectangle(resultImage, match.TopLeft, match.BottomRight, new Scalar(0, 255, 0), 2);
                    Cv2.DrawMarker(resultImage, refPt, new Scalar(0, 0, 255), MarkerTypes.Cross, 20, 2);
                    Cv2.PutText(
                        resultImage,
                        $"{match.NormalizedScore:F3}",
                        new Point(match.TopLeft.X, Math.Max(16, match.TopLeft.Y - 8)),
                        HersheyFonts.HersheySimplex,
                        0.5,
                        new Scalar(0, 255, 0),
                        1);
                }
            }

            var additionalData = new Dictionary<string, object>
            {
                ["IsMatch"] = true,
                ["Found"] = true,
                ["Score"] = bestMatch!.Score,
                ["NormalizedScore"] = bestMatch.NormalizedScore,
                ["RawResponse"] = bestMatch.RawResponse,
                ["SubpixelOffsetX"] = bestMatch.SubpixelOffsetX,
                ["SubpixelOffsetY"] = bestMatch.SubpixelOffsetY,
                ["PeakCurvature"] = bestMatch.PeakCurvature,
                ["Angle"] = bestMatch.AngleDeg,
                ["Scale"] = bestMatch.Scale,
                ["PoseSearchEnabled"] = poseSearch.Enabled,
                ["PyramidLevels"] = bestMatch.PyramidLevels,
                ["Method"] = methodDescriptor,
                ["FailureReason"] = string.Empty,
                ["Position"] = position,
                ["X"] = position.X,
                ["Y"] = position.Y,
                ["MatchCount"] = matches.Count,
                ["Matches"] = matches.Select(m => new Dictionary<string, object>
                {
                    ["Position"] = m.GetReferencePosition(),
                    ["Center"] = m.Center,
                    ["TopLeft"] = new Position(m.TopLeft.X, m.TopLeft.Y),
                    ["Score"] = m.Score,
                    ["NormalizedScore"] = m.NormalizedScore,
                    ["RawResponse"] = m.RawResponse,
                    ["SubpixelOffsetX"] = m.SubpixelOffsetX,
                    ["SubpixelOffsetY"] = m.SubpixelOffsetY,
                    ["PeakCurvature"] = m.PeakCurvature,
                    ["Angle"] = m.AngleDeg,
                    ["Scale"] = m.Scale,
                    ["PyramidLevels"] = m.PyramidLevels,
                    ["Width"] = m.TemplateWidth,
                    ["Height"] = m.TemplateHeight
                }).ToList(),
                ["TemplateWidth"] = preparedTemplate.Width,
                ["TemplateHeight"] = preparedTemplate.Height,
                ["MatchedTemplateWidth"] = bestMatch.TemplateWidth,
                ["MatchedTemplateHeight"] = bestMatch.TemplateHeight,
                ["Domain"] = normalizedDomain,
                ["OriginMode"] = parameters.CanonicalOriginModeName
            };

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData)));
        }
        finally
        {
            if (disposeSearchRegion)
            {
                searchRegion.Dispose();
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        TemplateMatchCore.ValidateParameters(@operator);

    private static bool TryValidateMatLayoutAndFiniteness(Mat mat, string portName, out string error)
    {
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(mat.Depth());
        if (!TemplateMatchCore.IsSupportedImageLayout(portName, depthName, mat.Channels(), out error))
        {
            return false;
        }

        if (depthName == TemplateMatchCore.DepthCv32F && !Cv2.CheckRange(mat, quiet: true))
        {
            error = $"{TemplateMatchCore.FailureCodeNonFiniteInput}: Input '{portName}' CV_32F image contains NaN or Infinity values.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static void DrawSafeRectangle(Mat canvas, Point topLeft, Point bottomRight, Scalar color, int thickness)
    {
        var x1 = Math.Clamp(topLeft.X, 0, canvas.Width - 1);
        var y1 = Math.Clamp(topLeft.Y, 0, canvas.Height - 1);
        var x2 = Math.Clamp(bottomRight.X, 0, canvas.Width - 1);
        var y2 = Math.Clamp(bottomRight.Y, 0, canvas.Height - 1);
        if (x2 < x1 || y2 < y1)
        {
            return;
        }

        var t = Math.Max(1, thickness);
        DrawAxisAlignedBand(canvas, x1, y1, x2 - x1 + 1, t, color);
        DrawAxisAlignedBand(canvas, x1, Math.Max(0, y2 - t + 1), x2 - x1 + 1, t, color);
        DrawAxisAlignedBand(canvas, x1, y1, t, y2 - y1 + 1, color);
        DrawAxisAlignedBand(canvas, Math.Max(0, x2 - t + 1), y1, t, y2 - y1 + 1, color);
    }

    private static void DrawAxisAlignedBand(Mat canvas, int x, int y, int width, int height, Scalar color)
    {
        var rect = new Rect(x, y, width, height).Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        using var band = canvas.SubMat(rect);
        band.SetTo(color);
    }

    private static void DrawSafeCross(Mat canvas, Point center, int halfSize, Scalar color, int thickness)
    {
        DrawSafeLineSegment(canvas, center.X - halfSize, center.Y, center.X + halfSize, center.Y, color, thickness);
        DrawSafeLineSegment(canvas, center.X, center.Y - halfSize, center.X, center.Y + halfSize, color, thickness);
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        foreach (var seg in TemplateMatchCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var pad = Math.Max(2, thickness);
            var minX = Math.Max(0, Math.Min(seg.X1, seg.X2) - pad);
            var minY = Math.Max(0, Math.Min(seg.Y1, seg.Y2) - pad);
            var maxX = Math.Min(canvas.Width, Math.Max(seg.X1, seg.X2) + pad + 1);
            var maxY = Math.Min(canvas.Height, Math.Max(seg.Y1, seg.Y2) + pad + 1);
            if (maxX <= minX || maxY <= minY)
            {
                continue;
            }

            using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
            Cv2.Line(
                local,
                new Point(seg.X1 - minX, seg.Y1 - minY),
                new Point(seg.X2 - minX, seg.Y2 - minY),
                color,
                thickness);
        }
    }

    private static (Mat Search, Mat Template) PrepareMatchImagePair(Mat searchSrc, Mat templateSrc, string domain)
    {
        using var searchSingle = OperatorImageDepthHelper.EnsureSingleChannelGray(searchSrc);
        using var templateSingle = OperatorImageDepthHelper.EnsureSingleChannelGray(templateSrc);

        if (searchSingle.Depth() != MatType.CV_8U &&
            searchSingle.Depth() == templateSingle.Depth())
        {
            Cv2.MinMaxLoc(searchSingle, out double minS, out double maxS);
            Cv2.MinMaxLoc(templateSingle, out double minT, out double maxT);
            var jointMin = Math.Min(minS, minT);
            var jointMax = Math.Max(maxS, maxT);

            using var search8 = ScaleSingleChannelToByte(searchSingle, jointMin, jointMax);
            using var template8 = ScaleSingleChannelToByte(templateSingle, jointMin, jointMax);
            return (BuildDomainImage(search8, domain), BuildDomainImage(template8, domain));
        }

        using var s8 = EnsureByteSingleChannel(searchSingle);
        using var t8 = EnsureByteSingleChannel(templateSingle);
        return (BuildDomainImage(s8, domain), BuildDomainImage(t8, domain));
    }

    private static Mat PrepareMatchImage(Mat src, string domain)
    {
        using var gray = ToGray(src);
        return BuildDomainImage(gray, domain);
    }

    private static Mat BuildDomainImage(Mat gray8u, string domain)
    {
        return NormalizeDomain(domain) switch
        {
            "Edge" => BuildEdgeMap(gray8u),
            "Gradient" => BuildGradientMap(gray8u),
            "GradientVector" => gray8u.Clone(),
            _ => gray8u.Clone()
        };
    }

    private static Mat ToGray(Mat src)
    {
        using var single = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        return EnsureByteSingleChannel(single);
    }

    private static Mat EnsureByteSingleChannel(Mat singleChannel)
    {
        if (singleChannel.Depth() == MatType.CV_8U)
        {
            return singleChannel.Clone();
        }

        return OperatorImageDepthHelper.ConvertSingleChannelToByte(singleChannel, out _, out _);
    }

    private static Mat ScaleSingleChannelToByte(Mat singleChannel, double minVal, double maxVal)
    {
        var dst = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            singleChannel.ConvertTo(dst, MatType.CV_8UC1, 0.0, 0.0);
            return dst;
        }

        var range = maxVal - minVal;
        var scale = 255.0 / range;
        if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
        {
            singleChannel.ConvertTo(dst, MatType.CV_8UC1, scale, -minVal * scale);
            return dst;
        }

        return OperatorImageDepthHelper.ConvertSingleChannelToByte(singleChannel, out _, out _);
    }

    private static Mat BuildEdgeMap(Mat gray)
    {
        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(5, 5), 0);
        using var otsuSource = new Mat();
        var otsuThreshold = Cv2.Threshold(blurred, otsuSource, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        var low = Math.Max(10.0, otsuThreshold * 0.5);
        var high = Math.Max(low + 10.0, otsuThreshold);

        var edges = new Mat();
        Cv2.Canny(blurred, edges, low, high);
        return edges;
    }

    private static Mat BuildGradientMap(Mat gray)
    {
        using var gradX = new Mat();
        using var gradY = new Mat();
        using var magnitude = new Mat();
        Cv2.Sobel(gray, gradX, MatType.CV_32F, 1, 0, 3);
        Cv2.Sobel(gray, gradY, MatType.CV_32F, 0, 1, 3);
        Cv2.Magnitude(gradX, gradY, magnitude);

        var normalized = new Mat();
        Cv2.Normalize(magnitude, normalized, 0, 255, NormTypes.MinMax, MatType.CV_8UC1);
        return normalized;
    }

    /// <summary>
    /// Builds unit-normalized gradient vector fields (gx_hat, gy_hat) for NGVC matching.
    /// Local per-pixel normalization provides invariance to localized specular glare,
    /// non-uniform illumination, and low contrast without global MinMax crushing.
    /// </summary>
    private static UnitGradientField BuildUnitGradientField(
        Mat gray,
        bool isTemplate,
        Mat? validMask = null,
        double minMagFloor = 12.0)
    {
        using var smooth = new Mat();
        Cv2.GaussianBlur(gray, smooth, new Size(3, 3), 0.8);

        using var gradX = new Mat();
        using var gradY = new Mat();
        using var magnitude = new Mat();
        Cv2.Sobel(smooth, gradX, MatType.CV_32F, 1, 0, 3);
        Cv2.Sobel(smooth, gradY, MatType.CV_32F, 0, 1, 3);
        Cv2.Magnitude(gradX, gradY, magnitude);

        if (validMask != null && !validMask.Empty())
        {
            // GaussianBlur(3x3) + Sobel(3x3) has a 2px combined support radius; erode by 5x5 when template size allows.
            var kernelSize = validMask.Width >= 7 && validMask.Height >= 7 ? 5 : 3;
            using var erodeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(kernelSize, kernelSize));
            using var erodedMask = new Mat();
            Cv2.Erode(validMask, erodedMask, erodeKernel);
            using var invMask = new Mat();
            Cv2.BitwiseNot(erodedMask, invMask);
            magnitude.SetTo(Scalar.All(0.0), invMask);
        }

        using var activeMask = new Mat();
        double activeEdgeCount;

        if (isTemplate)
        {
            var threshold = ComputeAdaptiveGradientThreshold(magnitude, minMagFloor, 0.75, allowLowContrastFallback: true);
            Cv2.Compare(magnitude, new Scalar(threshold), activeMask, CmpType.GE);
            activeEdgeCount = Cv2.CountNonZero(activeMask);
            if (activeEdgeCount < 1.0)
            {
                return new UnitGradientField(new Mat(), new Mat(), 0.0);
            }
        }
        else
        {
            var p55 = ComputePercentile(magnitude, 0.55, minFilter: 0.0);
            var noiseFloor = Math.Clamp(p55 * 0.6, 4.0, 25.0);
            Cv2.Compare(magnitude, new Scalar(noiseFloor), activeMask, CmpType.GE);
            activeEdgeCount = 0.0;
        }

        using var safeMag = new Mat();
        Cv2.Add(magnitude, new Scalar(1e-6), safeMag);

        var gxNorm = new Mat();
        var gyNorm = new Mat();
        Cv2.Divide(gradX, safeMag, gxNorm);
        Cv2.Divide(gradY, safeMag, gyNorm);

        using var inactiveMask = new Mat();
        Cv2.BitwiseNot(activeMask, inactiveMask);
        gxNorm.SetTo(Scalar.All(0.0), inactiveMask);
        gyNorm.SetTo(Scalar.All(0.0), inactiveMask);

        return new UnitGradientField(gxNorm, gyNorm, activeEdgeCount);
    }

    private static double ComputeAdaptiveGradientThreshold(
        Mat magnitude,
        double minMagFloor,
        double percentile,
        bool allowLowContrastFallback)
    {
        var pVal = ComputePercentile(magnitude, percentile, minMagFloor);
        if (pVal >= minMagFloor)
        {
            return pVal;
        }

        if (allowLowContrastFallback)
        {
            var fallback = ComputePercentile(magnitude, percentile, 2.0);
            if (fallback >= 2.0)
            {
                return fallback;
            }
        }

        return minMagFloor;
    }

    private static double ComputePercentile(Mat floatMat, double percentile, double minFilter)
    {
        if (floatMat.Empty())
        {
            return 0.0;
        }

        Cv2.MinMaxLoc(floatMat, out double _, out double maxVal);
        if (!double.IsFinite(maxVal) || maxVal <= minFilter + 1e-6)
        {
            return 0.0;
        }

        const int bins = 256;
        using var hist = new Mat();
        var ranges = new[] { new Rangef((float)minFilter, (float)(maxVal + 1e-3)) };
        using var filterMask = new Mat();
        Cv2.Compare(floatMat, new Scalar(minFilter), filterMask, CmpType.GT);
        var validCount = Cv2.CountNonZero(filterMask);
        if (validCount <= 0)
        {
            return 0.0;
        }

        Cv2.CalcHist(new[] { floatMat }, new[] { 0 }, filterMask, hist, 1, new[] { bins }, ranges);
        var target = Math.Clamp(percentile, 0.0, 1.0) * validCount;
        var cumulative = 0.0;
        var binWidth = (maxVal - minFilter) / bins;
        for (var b = 0; b < bins; b++)
        {
            cumulative += hist.At<float>(b);
            if (cumulative >= target)
            {
                return minFilter + ((b + 0.5) * binWidth);
            }
        }

        return maxVal;
    }

    private static Mat ComputeGradientVectorScoreMap(
        Mat searchGx,
        Mat searchGy,
        UnitGradientField templateField)
    {
        using var resX = new Mat();
        using var resY = new Mat();
        Cv2.MatchTemplate(searchGx, templateField.Gx, resX, TemplateMatchModes.CCorr);
        Cv2.MatchTemplate(searchGy, templateField.Gy, resY, TemplateMatchModes.CCorr);

        var scoreMap = new Mat();
        Cv2.Add(resX, resY, scoreMap);
        scoreMap.ConvertTo(scoreMap, MatType.CV_32FC1, 1.0 / Math.Max(1.0, templateField.ActiveEdgeCount));
        return scoreMap;
    }

    private static List<TemplateMatchCandidate> FindFixedPoseMatchesGradientVector(
        Mat preparedSearch,
        Mat preparedTemplate,
        int maxMatches,
        double threshold,
        Mat? searchMask,
        Position origin)
    {
        using var searchField = BuildUnitGradientField(preparedSearch, isTemplate: false);
        using var templateField = BuildUnitGradientField(preparedTemplate, isTemplate: true);
        if (!templateField.IsValid)
        {
            return new List<TemplateMatchCandidate>();
        }

        using var scoreMap = ComputeGradientVectorScoreMap(searchField.Gx, searchField.Gy, templateField);
        return FindGradientVectorMatchesFromScoreMap(
            scoreMap,
            preparedTemplate.Size(),
            maxMatches,
            threshold,
            searchMask,
            null,
            origin,
            0.0,
            1.0,
            1);
    }

    private static List<TemplateMatchCandidate> FindPoseMatchesGradientVector(
        Mat preparedSearch,
        Mat preparedTemplate,
        int maxMatches,
        double threshold,
        Mat? searchMask,
        Position origin,
        PoseSearchOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var fullSearchField = BuildUnitGradientField(preparedSearch, isTemplate: false);
        var allPoseCandidates = BuildPoseCandidates(options);

        var effectiveCoarseLevel = ResolveEffectiveCoarseLevel(options.PyramidLevels, preparedTemplate.Size());
        if (effectiveCoarseLevel <= 0)
        {
            return EvaluatePoseCandidatesGradientVectorFullSearch(
                fullSearchField,
                preparedSearch.Size(),
                preparedTemplate,
                allPoseCandidates,
                maxMatches,
                threshold,
                searchMask,
                origin,
                options.PyramidLevels,
                cancellationToken);
        }

        // Spatial + Pose Coarse-to-Fine Pyramid Search
        var factor = 1 << effectiveCoarseLevel;
        var coarseAngleStep = ComputeCoarseAngleStep(options, factor);
        var coarseScaleStep = ComputeCoarseScaleStep(options, factor);
        var seeds = SelectCoarseSpatialSeedsGradientVector(
            preparedSearch,
            preparedTemplate,
            maxMatches,
            threshold,
            searchMask,
            origin,
            options,
            effectiveCoarseLevel,
            coarseAngleStep,
            coarseScaleStep,
            cancellationToken);

        if (seeds.Count == 0)
        {
            return EvaluatePoseCandidatesGradientVectorFullSearch(
                fullSearchField,
                preparedSearch.Size(),
                preparedTemplate,
                allPoseCandidates,
                maxMatches,
                threshold,
                searchMask,
                origin,
                options.PyramidLevels,
                cancellationToken);
        }

        var fineCandidates = new List<TemplateMatchCandidate>();
        var evaluatedKeys = new HashSet<(int RoiX, int RoiY, int RoiW, int RoiH, double Angle, double Scale)>();
        var margin = Math.Max(12, factor * 5);

        foreach (var seed in seeds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localPoses = FilterLocalPoses(allPoseCandidates, seed.AngleDeg, seed.Scale, coarseAngleStep, coarseScaleStep);
            foreach (var pose in localPoses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var transformed = TransformTemplate(preparedTemplate, pose.AngleDeg, pose.Scale, origin, out var transformedOrigin);
                if (transformed.Image.Empty() ||
                    transformed.Image.Width > preparedSearch.Width ||
                    transformed.Image.Height > preparedSearch.Height)
                {
                    continue;
                }

                var localRoi = ComputeLocalSearchRoi(
                    seed.CenterXFull,
                    seed.CenterYFull,
                    transformed.Image.Size(),
                    preparedSearch.Size(),
                    margin);
                if (localRoi.Width < transformed.Image.Width || localRoi.Height < transformed.Image.Height)
                {
                    continue;
                }

                var dedupKey = (localRoi.X / 8, localRoi.Y / 8, localRoi.Width / 8, localRoi.Height / 8, pose.AngleDeg, pose.Scale);
                if (!evaluatedKeys.Add(dedupKey))
                {
                    continue;
                }

                using var tplField = BuildUnitGradientField(transformed.Image, isTemplate: true, transformed.Mask);
                if (!tplField.IsValid)
                {
                    continue;
                }

                using var localGx = new Mat(fullSearchField.Gx, localRoi);
                using var localGy = new Mat(fullSearchField.Gy, localRoi);
                using var localSearchMask = searchMask != null && !searchMask.Empty()
                    ? new Mat(searchMask, localRoi)
                    : null;

                using var scoreMap = ComputeGradientVectorScoreMap(localGx, localGy, tplField);
                var localMatches = FindGradientVectorMatchesFromScoreMap(
                    scoreMap,
                    transformed.Image.Size(),
                    Math.Max(maxMatches, 1),
                    threshold,
                    localSearchMask,
                    transformed.Mask,
                    transformedOrigin,
                    pose.AngleDeg,
                    pose.Scale,
                    options.PyramidLevels);

                foreach (var m in localMatches)
                {
                    fineCandidates.Add(m.Offset(localRoi.X, localRoi.Y));
                }
            }
        }

        return ApplyNms(fineCandidates, 0.35, maxMatches);
    }

    private static List<TemplateMatchCandidate> EvaluatePoseCandidatesGradientVectorFullSearch(
        UnitGradientField fullSearchField,
        Size searchSize,
        Mat preparedTemplate,
        IReadOnlyList<PoseCandidate> poseCandidates,
        int maxMatches,
        double threshold,
        Mat? searchMask,
        Position origin,
        int pyramidLevels,
        CancellationToken cancellationToken)
    {
        var directCandidates = new List<TemplateMatchCandidate>();
        foreach (var pose in poseCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var transformed = TransformTemplate(preparedTemplate, pose.AngleDeg, pose.Scale, origin, out var transformedOrigin);
            if (transformed.Image.Empty() ||
                transformed.Image.Width > searchSize.Width ||
                transformed.Image.Height > searchSize.Height)
            {
                continue;
            }

            using var tplField = BuildUnitGradientField(transformed.Image, isTemplate: true, transformed.Mask);
            if (!tplField.IsValid)
            {
                continue;
            }

            using var scoreMap = ComputeGradientVectorScoreMap(fullSearchField.Gx, fullSearchField.Gy, tplField);
            directCandidates.AddRange(FindGradientVectorMatchesFromScoreMap(
                scoreMap,
                transformed.Image.Size(),
                Math.Max(maxMatches, 1),
                threshold,
                searchMask,
                transformed.Mask,
                transformedOrigin,
                pose.AngleDeg,
                pose.Scale,
                pyramidLevels));
        }

        return ApplyNms(directCandidates, 0.35, maxMatches);
    }

    private static List<CoarseSpatialSeed> SelectCoarseSpatialSeedsGradientVector(
        Mat preparedSearch,
        Mat preparedTemplate,
        int maxMatches,
        double threshold,
        Mat? searchMask,
        Position origin,
        PoseSearchOptions options,
        int coarseLevel,
        double coarseAngleStep,
        double coarseScaleStep,
        CancellationToken cancellationToken)
    {
        var factor = 1 << coarseLevel;
        using var coarseSearch = ResizeForPyramidLevel(preparedSearch, coarseLevel, InterpolationFlags.Area);
        using var coarseTemplate = ResizeForPyramidLevel(preparedTemplate, coarseLevel, InterpolationFlags.Area);
        using var coarseMask = searchMask != null && !searchMask.Empty()
            ? ResizeForPyramidLevel(searchMask, coarseLevel, InterpolationFlags.Nearest)
            : null;

        using var coarseSearchField = BuildUnitGradientField(coarseSearch, isTemplate: false);
        var originScale = 1.0 / factor;
        var coarseOrigin = new Position(origin.X * originScale, origin.Y * originScale);
        var coarseThreshold = Math.Max(0.20, threshold - 0.30);
        var coarsePoses = BuildCoarsePoseCandidates(options, coarseAngleStep, coarseScaleStep);
        var perPoseLimit = Math.Max(maxMatches * 4, 4);

        var rawSeeds = new List<CoarseSpatialSeed>();
        foreach (var pose in coarsePoses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var transformed = TransformTemplate(coarseTemplate, pose.AngleDeg, pose.Scale, coarseOrigin, out var transformedOrigin);
            if (transformed.Image.Empty() ||
                transformed.Image.Width > coarseSearch.Width ||
                transformed.Image.Height > coarseSearch.Height)
            {
                continue;
            }

            using var tplField = BuildUnitGradientField(transformed.Image, isTemplate: true, transformed.Mask, minMagFloor: 6.0);
            if (!tplField.IsValid)
            {
                continue;
            }

            using var scoreMap = ComputeGradientVectorScoreMap(coarseSearchField.Gx, coarseSearchField.Gy, tplField);
            var matches = FindGradientVectorMatchesFromScoreMap(
                scoreMap,
                transformed.Image.Size(),
                perPoseLimit,
                coarseThreshold,
                coarseMask,
                transformed.Mask,
                transformedOrigin,
                pose.AngleDeg,
                pose.Scale,
                options.PyramidLevels);

            foreach (var match in matches)
            {
                rawSeeds.Add(new CoarseSpatialSeed(
                    match.Center.X * factor,
                    match.Center.Y * factor,
                    pose.AngleDeg,
                    pose.Scale,
                    match.Score,
                    match.NormalizedScore));
            }
        }

        return PruneCoarseSpatialSeeds(rawSeeds, preparedTemplate.Size(), maxMatches);
    }

    private static List<TemplateMatchCandidate> FindGradientVectorMatchesFromScoreMap(
        Mat rawScoreMap,
        Size templateSize,
        int maxMatches,
        double threshold,
        Mat? searchMask,
        Mat? templateMask,
        Position referenceOrigin,
        double angleDeg,
        double scale,
        int pyramidLevels)
    {
        using var scoreMap = rawScoreMap.Clone();
        using var normalizedScoreMap = ClampToUnitRange(rawScoreMap);
        if (searchMask != null && !searchMask.Empty())
        {
            ApplySearchMask(scoreMap, searchMask, templateSize, templateMask, float.NegativeInfinity);
            ApplySearchMask(normalizedScoreMap, searchMask, templateSize, templateMask, 0f);
        }

        SuppressNonFinite(scoreMap, float.NegativeInfinity);
        SuppressNonFinite(normalizedScoreMap, 0f);

        using var working = scoreMap.Clone();
        var candidates = new List<TemplateMatchCandidate>();
        var candidateBudget = Math.Max(maxMatches * 16, maxMatches);

        for (var index = 0; index < candidateBudget; index++)
        {
            Cv2.MinMaxLoc(working, out _, out var maxVal, out _, out var maxLoc);
            if (!double.IsFinite(maxVal) || maxVal < threshold)
            {
                break;
            }

            candidates.Add(CreateCandidate(
                maxLoc,
                templateSize,
                maxVal,
                normalizedScoreMap.At<float>(maxLoc.Y, maxLoc.X),
                rawScoreMap.At<float>(maxLoc.Y, maxLoc.X),
                normalizedScoreMap,
                referenceOrigin,
                angleDeg,
                scale,
                pyramidLevels));
            SuppressCandidateRegion(working, maxLoc, maxVal, threshold, templateSize);
        }

        return ApplyNms(candidates, 0.35, maxMatches);
    }

    private static Mat? PrepareSearchMask(Mat? sourceMask, Rect roi, Size searchSize)
    {
        if (sourceMask == null || sourceMask.Empty())
        {
            return null;
        }

        Mat maskRegion = sourceMask;
        var disposeMaskRegion = false;
        if (roi.X != 0 || roi.Y != 0 || roi.Width != sourceMask.Width || roi.Height != sourceMask.Height)
        {
            var clipped = roi.Intersect(new Rect(0, 0, sourceMask.Width, sourceMask.Height));
            if (clipped.Width <= 0 || clipped.Height <= 0)
            {
                return new Mat(searchSize, MatType.CV_8UC1, Scalar.Black);
            }

            maskRegion = new Mat(sourceMask, clipped);
            disposeMaskRegion = true;
        }

        try
        {
            using var rawGrayMask = OperatorImageDepthHelper.EnsureSingleChannelGray(maskRegion);
            using var binaryMask = new Mat();
            if (rawGrayMask.Depth() == MatType.CV_8U)
            {
                Cv2.Threshold(rawGrayMask, binaryMask, 0, 255, ThresholdTypes.Binary);
            }
            else
            {
                Cv2.Compare(rawGrayMask, Scalar.All(0.0), binaryMask, CmpType.NE);
            }

            if (binaryMask.Size() == searchSize)
            {
                return binaryMask.Clone();
            }

            var resized = new Mat();
            Cv2.Resize(binaryMask, resized, searchSize, 0, 0, InterpolationFlags.Nearest);
            Cv2.Threshold(resized, resized, 0, 255, ThresholdTypes.Binary);
            return resized;
        }
        finally
        {
            if (disposeMaskRegion)
            {
                maskRegion.Dispose();
            }
        }
    }

    private static TemplateMatchModes ToOpenCvMatchMethod(TemplateMatchMethodKind kind) => kind switch
    {
        TemplateMatchMethodKind.SqDiff => TemplateMatchModes.SqDiff,
        TemplateMatchMethodKind.SqDiffNormed => TemplateMatchModes.SqDiffNormed,
        TemplateMatchMethodKind.CCorr => TemplateMatchModes.CCorr,
        TemplateMatchMethodKind.CCorrNormed => TemplateMatchModes.CCorrNormed,
        TemplateMatchMethodKind.CCoeff => TemplateMatchModes.CCoeff,
        _ => TemplateMatchModes.CCoeffNormed
    };

    private static List<TemplateMatchCandidate> FindFixedPoseMatches(
        Mat preparedSearch,
        Mat preparedTemplate,
        int maxMatches,
        double threshold,
        TemplateMatchModes matchMethod,
        Mat? searchMask,
        Position origin)
    {
        using var result = new Mat();
        Cv2.MatchTemplate(preparedSearch, preparedTemplate, result, matchMethod);
        return FindMatches(result, preparedTemplate.Size(), maxMatches, threshold, matchMethod, searchMask, null, origin, 0.0, 1.0, 1);
    }

    private static List<TemplateMatchCandidate> FindPoseMatches(
        Mat preparedSearch,
        Mat preparedTemplate,
        int maxMatches,
        double threshold,
        TemplateMatchModes matchMethod,
        TemplateMatchMethodKind methodKind,
        Mat? searchMask,
        Position origin,
        PoseSearchOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var allPoseCandidates = BuildPoseCandidates(options);
        var effectiveCoarseLevel = ResolveEffectiveCoarseLevel(options.PyramidLevels, preparedTemplate.Size());

        if (effectiveCoarseLevel <= 0)
        {
            return EvaluatePoseCandidatesFullSearch(
                preparedSearch,
                preparedTemplate,
                allPoseCandidates,
                maxMatches,
                threshold,
                matchMethod,
                methodKind,
                searchMask,
                origin,
                options.PyramidLevels,
                cancellationToken);
        }

        // Spatial + Pose Coarse-to-Fine Pyramid Search:
        // 1) Coarse pass extracts top spatial (x, y, angle, scale) seeds.
        // 2) Fine pass crops a tight local ROI around each seed on the original image and refines nearby poses only.
        var factor = 1 << effectiveCoarseLevel;
        var coarseAngleStep = ComputeCoarseAngleStep(options, factor);
        var coarseScaleStep = ComputeCoarseScaleStep(options, factor);
        var seeds = SelectCoarseSpatialSeeds(
            preparedSearch,
            preparedTemplate,
            maxMatches,
            threshold,
            matchMethod,
            methodKind,
            searchMask,
            origin,
            options,
            effectiveCoarseLevel,
            coarseAngleStep,
            coarseScaleStep,
            cancellationToken);

        if (seeds.Count == 0)
        {
            return EvaluatePoseCandidatesFullSearch(
                preparedSearch,
                preparedTemplate,
                allPoseCandidates,
                maxMatches,
                threshold,
                matchMethod,
                methodKind,
                searchMask,
                origin,
                options.PyramidLevels,
                cancellationToken);
        }

        var candidates = new List<TemplateMatchCandidate>();
        var evaluatedKeys = new HashSet<(int RoiX, int RoiY, int RoiW, int RoiH, double Angle, double Scale)>();
        var margin = Math.Max(12, factor * 5);

        foreach (var seed in seeds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localPoses = FilterLocalPoses(allPoseCandidates, seed.AngleDeg, seed.Scale, coarseAngleStep, coarseScaleStep);
            foreach (var pose in localPoses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var transformedTemplate = TransformTemplate(preparedTemplate, pose.AngleDeg, pose.Scale, origin, out var transformedOrigin);
                if (transformedTemplate.Image.Empty() ||
                    transformedTemplate.Image.Width > preparedSearch.Width ||
                    transformedTemplate.Image.Height > preparedSearch.Height ||
                    !HasSufficientSignal(transformedTemplate.Image))
                {
                    continue;
                }

                var localRoi = ComputeLocalSearchRoi(
                    seed.CenterXFull,
                    seed.CenterYFull,
                    transformedTemplate.Image.Size(),
                    preparedSearch.Size(),
                    margin);
                if (localRoi.Width < transformedTemplate.Image.Width || localRoi.Height < transformedTemplate.Image.Height)
                {
                    continue;
                }

                var dedupKey = (localRoi.X / 8, localRoi.Y / 8, localRoi.Width / 8, localRoi.Height / 8, pose.AngleDeg, pose.Scale);
                if (!evaluatedKeys.Add(dedupKey))
                {
                    continue;
                }

                using var localSearch = new Mat(preparedSearch, localRoi);
                using var localSearchMask = searchMask != null && !searchMask.Empty()
                    ? new Mat(searchMask, localRoi)
                    : null;

                using var result = new Mat();
                MatchTemplate(localSearch, transformedTemplate.Image, result, matchMethod, methodKind, transformedTemplate.Mask);
                var localMatches = FindMatches(
                    result,
                    transformedTemplate.Image.Size(),
                    Math.Max(maxMatches, 1),
                    threshold,
                    matchMethod,
                    localSearchMask,
                    transformedTemplate.Mask,
                    transformedOrigin,
                    pose.AngleDeg,
                    pose.Scale,
                    options.PyramidLevels);

                foreach (var match in localMatches)
                {
                    candidates.Add(match.Offset(localRoi.X, localRoi.Y));
                }
            }
        }

        var calibratedCandidates = allPoseCandidates.Count > 1
            ? RecalibrateUnnormalizedPoseCandidates(candidates, matchMethod, threshold)
            : candidates;
        return ApplyNms(calibratedCandidates, 0.35, maxMatches);
    }

    private static List<TemplateMatchCandidate> EvaluatePoseCandidatesFullSearch(
        Mat preparedSearch,
        Mat preparedTemplate,
        IReadOnlyList<PoseCandidate> poseCandidates,
        int maxMatches,
        double threshold,
        TemplateMatchModes matchMethod,
        TemplateMatchMethodKind methodKind,
        Mat? searchMask,
        Position origin,
        int pyramidLevels,
        CancellationToken cancellationToken)
    {
        var directCandidates = new List<TemplateMatchCandidate>();
        foreach (var pose in poseCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var transformedTemplate = TransformTemplate(preparedTemplate, pose.AngleDeg, pose.Scale, origin, out var transformedOrigin);
            if (transformedTemplate.Image.Empty() ||
                transformedTemplate.Image.Width > preparedSearch.Width ||
                transformedTemplate.Image.Height > preparedSearch.Height ||
                !HasSufficientSignal(transformedTemplate.Image))
            {
                continue;
            }

            using var result = new Mat();
            MatchTemplate(preparedSearch, transformedTemplate.Image, result, matchMethod, methodKind, transformedTemplate.Mask);
            directCandidates.AddRange(FindMatches(
                result,
                transformedTemplate.Image.Size(),
                Math.Max(maxMatches, 1),
                threshold,
                matchMethod,
                searchMask,
                transformedTemplate.Mask,
                transformedOrigin,
                pose.AngleDeg,
                pose.Scale,
                pyramidLevels));
        }

        var calibratedCandidates = poseCandidates.Count > 1
            ? RecalibrateUnnormalizedPoseCandidates(directCandidates, matchMethod, threshold)
            : directCandidates;
        return ApplyNms(calibratedCandidates, 0.35, maxMatches);
    }

    private static List<CoarseSpatialSeed> SelectCoarseSpatialSeeds(
        Mat preparedSearch,
        Mat preparedTemplate,
        int maxMatches,
        double threshold,
        TemplateMatchModes matchMethod,
        TemplateMatchMethodKind methodKind,
        Mat? searchMask,
        Position origin,
        PoseSearchOptions options,
        int coarseLevel,
        double coarseAngleStep,
        double coarseScaleStep,
        CancellationToken cancellationToken)
    {
        var factor = 1 << coarseLevel;
        using var coarseSearch = ResizeForPyramidLevel(preparedSearch, coarseLevel, InterpolationFlags.Area);
        using var coarseTemplateSource = ResizeForPyramidLevel(preparedTemplate, coarseLevel, InterpolationFlags.Area);
        using var coarseMask = searchMask != null && !searchMask.Empty()
            ? ResizeForPyramidLevel(searchMask, coarseLevel, InterpolationFlags.Nearest)
            : null;

        var originScale = 1.0 / factor;
        var coarseOrigin = new Position(origin.X * originScale, origin.Y * originScale);
        var coarseThreshold = Math.Max(0.25, threshold - 0.25);
        var coarsePoses = BuildCoarsePoseCandidates(options, coarseAngleStep, coarseScaleStep);
        var perPoseLimit = Math.Max(maxMatches * 4, 4);
        var rawSeeds = new List<CoarseSpatialSeed>();

        foreach (var pose in coarsePoses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var transformedTemplate = TransformTemplate(coarseTemplateSource, pose.AngleDeg, pose.Scale, coarseOrigin, out var transformedOrigin);
            if (transformedTemplate.Image.Empty() ||
                transformedTemplate.Image.Width > coarseSearch.Width ||
                transformedTemplate.Image.Height > coarseSearch.Height ||
                !HasSufficientSignal(transformedTemplate.Image))
            {
                continue;
            }

            using var result = new Mat();
            MatchTemplate(coarseSearch, transformedTemplate.Image, result, matchMethod, methodKind, transformedTemplate.Mask);
            var matches = FindMatches(
                result,
                transformedTemplate.Image.Size(),
                perPoseLimit,
                coarseThreshold,
                matchMethod,
                coarseMask,
                transformedTemplate.Mask,
                transformedOrigin,
                pose.AngleDeg,
                pose.Scale,
                options.PyramidLevels);

            foreach (var match in matches)
            {
                rawSeeds.Add(new CoarseSpatialSeed(
                    match.Center.X * factor,
                    match.Center.Y * factor,
                    pose.AngleDeg,
                    pose.Scale,
                    match.Score,
                    match.NormalizedScore,
                    match.RawResponse));
            }
        }

        var calibratedSeeds = coarsePoses.Count > 1
            ? RecalibrateUnnormalizedCoarseSeeds(rawSeeds, matchMethod, coarseThreshold)
            : rawSeeds;
        return PruneCoarseSpatialSeeds(calibratedSeeds, preparedTemplate.Size(), maxMatches);
    }

    private static List<TemplateMatchCandidate> RecalibrateUnnormalizedPoseCandidates(
        List<TemplateMatchCandidate> candidates,
        TemplateMatchModes matchMethod,
        double threshold)
    {
        if (candidates.Count == 0 ||
            matchMethod is not (TemplateMatchModes.CCorr or TemplateMatchModes.CCoeff))
        {
            return candidates;
        }

        var globalMaxRaw = double.NegativeInfinity;
        foreach (var candidate in candidates)
        {
            if (double.IsFinite(candidate.RawResponse) && candidate.RawResponse > globalMaxRaw)
            {
                globalMaxRaw = candidate.RawResponse;
            }
        }

        if (!double.IsFinite(globalMaxRaw) || globalMaxRaw <= 0.0)
        {
            return [];
        }

        var recalibrated = new List<TemplateMatchCandidate>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (!double.IsFinite(candidate.RawResponse) || candidate.RawResponse <= 0.0)
            {
                continue;
            }

            var comparableScore = Math.Clamp(candidate.RawResponse / globalMaxRaw, 0.0, 1.0);
            if (comparableScore >= threshold)
            {
                recalibrated.Add(candidate with
                {
                    Score = comparableScore,
                    NormalizedScore = comparableScore
                });
            }
        }

        return recalibrated;
    }

    private static List<CoarseSpatialSeed> RecalibrateUnnormalizedCoarseSeeds(
        List<CoarseSpatialSeed> seeds,
        TemplateMatchModes matchMethod,
        double threshold)
    {
        if (seeds.Count == 0 ||
            matchMethod is not (TemplateMatchModes.CCorr or TemplateMatchModes.CCoeff))
        {
            return seeds;
        }

        var globalMaxRaw = double.NegativeInfinity;
        foreach (var seed in seeds)
        {
            if (double.IsFinite(seed.RawResponse) && seed.RawResponse > globalMaxRaw)
            {
                globalMaxRaw = seed.RawResponse;
            }
        }

        if (!double.IsFinite(globalMaxRaw) || globalMaxRaw <= 0.0)
        {
            return [];
        }

        var recalibrated = new List<CoarseSpatialSeed>(seeds.Count);
        foreach (var seed in seeds)
        {
            if (!double.IsFinite(seed.RawResponse) || seed.RawResponse <= 0.0)
            {
                continue;
            }

            var comparableScore = Math.Clamp(seed.RawResponse / globalMaxRaw, 0.0, 1.0);
            if (comparableScore >= threshold)
            {
                recalibrated.Add(seed with
                {
                    Score = comparableScore,
                    NormalizedScore = comparableScore
                });
            }
        }

        return recalibrated;
    }

    private static int ResolveEffectiveCoarseLevel(int pyramidLevels, Size templateSize)
    {
        var level = Math.Max(0, pyramidLevels - 1);
        var minDim = Math.Min(templateSize.Width, templateSize.Height);
        while (level > 0 && (minDim >> level) < 12)
        {
            level--;
        }

        return level;
    }

    private static double ComputeCoarseAngleStep(PoseSearchOptions options, int factor)
    {
        if (options.AngleExtent <= 1e-9)
        {
            return options.AngleStep;
        }

        var scaled = options.AngleStep * factor;
        return Math.Max(options.AngleStep, Math.Min(Math.Max(options.AngleStep, 5.0), scaled));
    }

    private static double ComputeCoarseScaleStep(PoseSearchOptions options, int factor)
    {
        if (Math.Abs(options.ScaleMax - options.ScaleMin) <= 1e-9)
        {
            return options.ScaleStep;
        }

        var scaled = options.ScaleStep * Math.Min(factor, 2);
        return Math.Max(options.ScaleStep, Math.Min(Math.Max(options.ScaleStep, 0.10), scaled));
    }

    private static IReadOnlyList<PoseCandidate> BuildCoarsePoseCandidates(
        PoseSearchOptions options,
        double coarseAngleStep,
        double coarseScaleStep)
    {
        return BuildScaleRange(options.ScaleMin, options.ScaleMax, coarseScaleStep)
            .SelectMany(scale => BuildAngleRange(options.AngleStart, options.AngleExtent, coarseAngleStep)
                .Select(angle => new PoseCandidate(angle, scale)))
            .ToArray();
    }

    private static double ComputeCircularAngleDifference(double angleA, double angleB)
    {
        var diff = Math.Abs(angleA - angleB) % 360.0;
        return Math.Min(diff, 360.0 - diff);
    }

    private static IReadOnlyList<PoseCandidate> FilterLocalPoses(
        IReadOnlyList<PoseCandidate> allPoseCandidates,
        double seedAngle,
        double seedScale,
        double angleRadius,
        double scaleRadius)
    {
        return allPoseCandidates
            .Where(pose =>
                ComputeCircularAngleDifference(pose.AngleDeg, seedAngle) <= angleRadius + 1e-9 &&
                Math.Abs(pose.Scale - seedScale) <= scaleRadius + 1e-9)
            .ToArray();
    }

    private static Rect ComputeLocalSearchRoi(
        double centerXFull,
        double centerYFull,
        Size transformedTemplateSize,
        Size searchSize,
        int margin)
    {
        var halfW = transformedTemplateSize.Width / 2.0;
        var halfH = transformedTemplateSize.Height / 2.0;
        var left = Math.Max(0, (int)Math.Floor(centerXFull - halfW) - margin);
        var top = Math.Max(0, (int)Math.Floor(centerYFull - halfH) - margin);
        var right = Math.Min(searchSize.Width, (int)Math.Ceiling(centerXFull + halfW) + margin);
        var bottom = Math.Min(searchSize.Height, (int)Math.Ceiling(centerYFull + halfH) + margin);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static List<CoarseSpatialSeed> PruneCoarseSpatialSeeds(
        List<CoarseSpatialSeed> rawSeeds,
        Size templateSize,
        int maxMatches)
    {
        if (rawSeeds.Count == 0)
        {
            return rawSeeds;
        }

        var maxSeeds = Math.Max(maxMatches * 6, 8);
        var minSpatialDistSq = Math.Pow(Math.Max(8.0, Math.Min(templateSize.Width, templateSize.Height) * 0.25), 2);
        var selected = new List<CoarseSpatialSeed>(maxSeeds);

        foreach (var seed in rawSeeds
            .OrderByDescending(s => s.Score)
            .ThenByDescending(s => s.NormalizedScore)
            .ThenBy(s => Math.Abs(s.AngleDeg))
            .ThenBy(s => Math.Abs(s.Scale - 1.0)))
        {
            var isDuplicate = selected.Any(existing =>
            {
                var dx = existing.CenterXFull - seed.CenterXFull;
                var dy = existing.CenterYFull - seed.CenterYFull;
                return (dx * dx + dy * dy) < minSpatialDistSq &&
                       ComputeCircularAngleDifference(existing.AngleDeg, seed.AngleDeg) <= 6.0 &&
                       Math.Abs(existing.Scale - seed.Scale) <= 0.10;
            });

            if (!isDuplicate)
            {
                selected.Add(seed);
                if (selected.Count >= maxSeeds)
                {
                    break;
                }
            }
        }

        return selected;
    }

    private static List<TemplateMatchCandidate> FindMatches(
        Mat result,
        Size templateSize,
        int maxMatches,
        double threshold,
        TemplateMatchModes matchMethod,
        Mat? searchMask,
        Mat? templateMask,
        Position referenceOrigin,
        double angleDeg,
        double scale,
        int pyramidLevels)
    {
        using var rawNonFiniteMask = BuildNonFiniteMask(result);
        using var searchEligibleMask = searchMask != null && !searchMask.Empty()
            ? BuildEligibleSearchMask(result.Size(), searchMask, templateSize, templateMask)
            : null;
        using var finiteOnlyMask = rawNonFiniteMask != null
            ? CreateCombinedFiniteEligibleMask(result.Size(), searchEligibleMask, rawNonFiniteMask)
            : null;
        var effectiveEligibleMask = finiteOnlyMask ?? searchEligibleMask;

        using var scoreMap = BuildThresholdScoreMap(result, matchMethod, templateSize, effectiveEligibleMask);
        using var normalizedScoreMap = BuildNormalizedScoreMap(result, matchMethod, templateSize, effectiveEligibleMask);
        if (effectiveEligibleMask != null)
        {
            using var invalidMask = new Mat();
            Cv2.BitwiseNot(effectiveEligibleMask, invalidMask);
            scoreMap.SetTo(Scalar.All(float.NegativeInfinity), invalidMask);
            normalizedScoreMap.SetTo(Scalar.All(0f), invalidMask);
        }

        SuppressNonFinite(scoreMap, float.NegativeInfinity);
        SuppressNonFinite(normalizedScoreMap, 0f);

        using var working = scoreMap.Clone();
        var candidates = new List<TemplateMatchCandidate>();
        var candidateBudget = Math.Max(maxMatches * 16, maxMatches);

        for (var index = 0; index < candidateBudget; index++)
        {
            Cv2.MinMaxLoc(working, out _, out var maxVal, out _, out var maxLoc);
            if (!double.IsFinite(maxVal) || maxVal < threshold)
            {
                break;
            }

            candidates.Add(CreateCandidate(
                maxLoc,
                templateSize,
                maxVal,
                normalizedScoreMap.At<float>(maxLoc.Y, maxLoc.X),
                result.At<float>(maxLoc.Y, maxLoc.X),
                normalizedScoreMap,
                referenceOrigin,
                angleDeg,
                scale,
                pyramidLevels));
            SuppressCandidateRegion(working, maxLoc, maxVal, threshold, templateSize);
        }

        return ApplyNms(candidates, 0.35, maxMatches);
    }

    private static Mat BuildThresholdScoreMap(Mat result, TemplateMatchModes matchMethod, Size templateSize, Mat? eligibleMask = null)
    {
        return matchMethod switch
        {
            TemplateMatchModes.SqDiff => BuildSqDiffScoreMap(result, templateSize.Width * templateSize.Height),
            TemplateMatchModes.SqDiffNormed => BuildInvertedNormedMap(result),
            TemplateMatchModes.CCorr => BuildMinMaxNormalizedMap(result, invert: false, eligibleMask),
            TemplateMatchModes.CCoeff => BuildMinMaxNormalizedMap(result, invert: false, eligibleMask),
            TemplateMatchModes.CCorrNormed => ClampToUnitRange(result),
            _ => result.Clone()
        };
    }

    private static Mat BuildNormalizedScoreMap(Mat result, TemplateMatchModes matchMethod, Size templateSize, Mat? eligibleMask = null)
    {
        return matchMethod switch
        {
            TemplateMatchModes.SqDiff => BuildSqDiffScoreMap(result, templateSize.Width * templateSize.Height),
            TemplateMatchModes.SqDiffNormed => BuildInvertedNormedMap(result),
            TemplateMatchModes.CCoeffNormed => BuildShiftedNormedMap(result),
            TemplateMatchModes.CCorrNormed => ClampToUnitRange(result),
            _ => BuildMinMaxNormalizedMap(result, invert: false, eligibleMask)
        };
    }

    private static Mat BuildSqDiffScoreMap(Mat result, int templateArea)
    {
        var safeArea = Math.Max(1, templateArea);
        var maxPossibleResponse = safeArea * 255.0 * 255.0;
        var normalized = new Mat();
        result.ConvertTo(normalized, MatType.CV_32FC1, -1.0 / maxPossibleResponse, 1.0);
        ClampInPlace(normalized);
        return normalized;
    }

    private static Mat BuildMinMaxNormalizedMap(Mat result, bool invert, Mat? eligibleMask = null)
    {
        int eligibleCount;
        double minVal;
        double maxVal;
        if (eligibleMask != null)
        {
            eligibleCount = Cv2.CountNonZero(eligibleMask);
            if (eligibleCount == 0)
            {
                return new Mat(result.Size(), MatType.CV_32FC1, Scalar.All(0.0));
            }

            Cv2.MinMaxLoc(result, out minVal, out maxVal, out _, out _, eligibleMask);
        }
        else
        {
            eligibleCount = result.Rows * result.Cols;
            Cv2.MinMaxLoc(result, out minVal, out maxVal);
        }

        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal))
        {
            return new Mat(result.Size(), MatType.CV_32FC1, Scalar.All(0.0));
        }

        if (!invert)
        {
            // Unnormalized correlation/coefficient responses <= 0 indicate no positive correlation (or anticorrelation)
            // and must never be normalized into positive match scores.
            if (maxVal <= 0.0)
            {
                return new Mat(result.Size(), MatType.CV_32FC1, Scalar.All(0.0));
            }

            var effectiveMin = Math.Max(0.0, minVal);
            if (maxVal - effectiveMin <= 1e-12)
            {
                // When only a single eligible search position exists (e.g., search/ROI/mask equals template size),
                // a positive unnormalized correlation response represents a valid single-position match.
                var singlePointMap = new Mat(result.Size(), MatType.CV_32FC1, Scalar.All(0.0));
                if (eligibleCount == 1)
                {
                    if (eligibleMask != null)
                    {
                        singlePointMap.SetTo(Scalar.All(1.0), eligibleMask);
                    }
                    else
                    {
                        singlePointMap.SetTo(Scalar.All(1.0));
                    }
                }
                return singlePointMap;
            }

            var scale = 1.0 / (maxVal - effectiveMin);
            var normalizedPositive = new Mat();
            result.ConvertTo(normalizedPositive, MatType.CV_32FC1, scale, -effectiveMin * scale);
            ClampInPlace(normalizedPositive);
            if (eligibleMask != null)
            {
                using var invalidMask = new Mat();
                Cv2.BitwiseNot(eligibleMask, invalidMask);
                normalizedPositive.SetTo(Scalar.All(0.0), invalidMask);
            }
            return normalizedPositive;
        }

        if (maxVal - minVal <= 1e-12)
        {
            return new Mat(result.Size(), MatType.CV_32FC1, Scalar.All(0.0));
        }

        var invScale = 1.0 / (maxVal - minVal);
        var normalized = new Mat();
        result.ConvertTo(normalized, MatType.CV_32FC1, -invScale, maxVal * invScale);
        ClampInPlace(normalized);
        if (eligibleMask != null)
        {
            using var invalidMask = new Mat();
            Cv2.BitwiseNot(eligibleMask, invalidMask);
            normalized.SetTo(Scalar.All(0.0), invalidMask);
        }
        return normalized;
    }

    private static Mat BuildInvertedNormedMap(Mat result)
    {
        using var clamped = ClampToUnitRange(result);
        var normalized = new Mat();
        Cv2.Subtract(Scalar.All(1.0), clamped, normalized);
        return normalized;
    }

    private static Mat BuildShiftedNormedMap(Mat result)
    {
        using var shifted = new Mat();
        Cv2.Add(result, Scalar.All(1.0), shifted);
        var normalized = new Mat();
        shifted.ConvertTo(normalized, MatType.CV_32FC1, 0.5);
        ClampInPlace(normalized);
        return normalized;
    }

    private static Mat ClampToUnitRange(Mat result)
    {
        var normalized = result.Clone();
        ClampInPlace(normalized);
        return normalized;
    }

    private static void ClampInPlace(Mat map)
    {
        Cv2.Min(map, Scalar.All(1.0), map);
        Cv2.Max(map, Scalar.All(0.0), map);
    }

    private static Mat BuildEligibleSearchMask(Size scoreMapSize, Mat searchMask, Size templateSize, Mat? templateMask)
    {
        if (templateMask != null && !templateMask.Empty())
        {
            using var searchBinary = new Mat();
            Cv2.Compare(searchMask, Scalar.All(0), searchBinary, CmpType.GT);
            using var templateBinary = new Mat();
            Cv2.Compare(templateMask, Scalar.All(0), templateBinary, CmpType.GT);
            using var searchMaskFloat = new Mat();
            using var templateMaskFloat = new Mat();
            searchBinary.ConvertTo(searchMaskFloat, MatType.CV_32FC1, 1.0 / 255.0);
            templateBinary.ConvertTo(templateMaskFloat, MatType.CV_32FC1, 1.0 / 255.0);
            using var coverage = new Mat();
            Cv2.MatchTemplate(searchMaskFloat, templateMaskFloat, coverage, TemplateMatchModes.CCorr);
            var requiredCoverage = Cv2.CountNonZero(templateBinary);
            var eligible = new Mat();
            Cv2.Compare(coverage, new Scalar(requiredCoverage - 0.5), eligible, CmpType.GE);
            return eligible;
        }

        var maskIndexer = searchMask.GetGenericIndexer<byte>();
        var width = searchMask.Width;
        var height = searchMask.Height;
        var integral = new long[height + 1, width + 1];

        for (var y = 0; y < height; y++)
        {
            long rowSum = 0;
            for (var x = 0; x < width; x++)
            {
                rowSum += maskIndexer[y, x] > 0 ? 1L : 0L;
                integral[y + 1, x + 1] = integral[y, x + 1] + rowSum;
            }
        }

        var required = (long)templateSize.Width * templateSize.Height;
        var eligibleMask = new Mat(scoreMapSize, MatType.CV_8UC1, Scalar.All(0));
        var eligibleIndexer = eligibleMask.GetGenericIndexer<byte>();
        for (var y = 0; y < scoreMapSize.Height; y++)
        {
            for (var x = 0; x < scoreMapSize.Width; x++)
            {
                var right = x + templateSize.Width;
                var bottom = y + templateSize.Height;
                var sum = integral[bottom, right] - integral[y, right] - integral[bottom, x] + integral[y, x];
                if (sum >= required)
                {
                    eligibleIndexer[y, x] = 255;
                }
            }
        }

        return eligibleMask;
    }

    private static void ApplySearchMask(Mat scoreMap, Mat searchMask, Size templateSize, Mat? templateMask, float invalidFillValue = float.NegativeInfinity)
    {
        using var eligibleMask = BuildEligibleSearchMask(scoreMap.Size(), searchMask, templateSize, templateMask);
        using var invalidMask = new Mat();
        Cv2.BitwiseNot(eligibleMask, invalidMask);
        scoreMap.SetTo(Scalar.All(invalidFillValue), invalidMask);
    }

    private static Mat? BuildNonFiniteMask(Mat map)
    {
        if (map.Empty() || Cv2.CheckRange(map, quiet: true))
        {
            return null;
        }

        var nonFiniteMask = new Mat(map.Size(), MatType.CV_8UC1, Scalar.All(0));
        var rows = map.Rows;
        var cols = map.Cols;
        var srcIndexer = map.GetGenericIndexer<float>();
        var dstIndexer = nonFiniteMask.GetGenericIndexer<byte>();
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                if (!float.IsFinite(srcIndexer[y, x]))
                {
                    dstIndexer[y, x] = 255;
                }
            }
        }

        return nonFiniteMask;
    }

    private static Mat CreateCombinedFiniteEligibleMask(Size size, Mat? searchEligibleMask, Mat nonFiniteMask)
    {
        var combined = new Mat();
        Cv2.BitwiseNot(nonFiniteMask, combined);
        if (searchEligibleMask != null)
        {
            Cv2.BitwiseAnd(combined, searchEligibleMask, combined);
        }

        return combined;
    }

    private static void SuppressNonFinite(Mat scoreMap, float invalidFillValue = float.NegativeInfinity)
    {
        if (scoreMap.Empty())
        {
            return;
        }

        Cv2.PatchNaNs(scoreMap, invalidFillValue);

        using var posInfMask = new Mat();
        using var negInfMask = new Mat();
        using var infMask = new Mat();
        Cv2.Compare(scoreMap, new Scalar(float.MaxValue), posInfMask, CmpType.GT);
        Cv2.Compare(scoreMap, new Scalar(-float.MaxValue), negInfMask, CmpType.LT);
        Cv2.BitwiseOr(posInfMask, negInfMask, infMask);
        scoreMap.SetTo(Scalar.All(invalidFillValue), infMask);
    }

    private static TemplateMatchCandidate CreateCandidate(
        Point topLeft,
        Size templateSize,
        double score,
        double normalizedScore,
        double rawResponse,
        Mat normalizedScoreMap,
        Position referenceOrigin,
        double angleDeg,
        double scale,
        int pyramidLevels)
    {
        var bounds = new Rect(topLeft.X, topLeft.Y, templateSize.Width, templateSize.Height);
        var peak = EstimateSubpixelPeak(normalizedScoreMap, topLeft);
        var center = new Position(
            topLeft.X + peak.OffsetX + (templateSize.Width / 2.0),
            topLeft.Y + peak.OffsetY + (templateSize.Height / 2.0));
        return new TemplateMatchCandidate(
            topLeft,
            new Point(bounds.Right, bounds.Bottom),
            center,
            score,
            normalizedScore,
            rawResponse,
            peak.OffsetX,
            peak.OffsetY,
            peak.Curvature,
            referenceOrigin,
            angleDeg,
            scale,
            pyramidLevels,
            templateSize.Width,
            templateSize.Height,
            bounds);
    }

    private static TransformedTemplate TransformTemplate(Mat source, double angleDeg, double scale, Position origin, out Position transformedOrigin)
    {
        if (Math.Abs(angleDeg) < 1e-9 && Math.Abs(scale - 1.0) < 1e-9)
        {
            transformedOrigin = origin;
            return new TransformedTemplate(source.Clone(), null);
        }

        var center = new Point2f(source.Width / 2f, source.Height / 2f);
        using var matrix = Cv2.GetRotationMatrix2D(center, angleDeg, scale);
        var m00 = matrix.Get<double>(0, 0);
        var m01 = matrix.Get<double>(0, 1);
        var m10 = matrix.Get<double>(1, 0);
        var m11 = matrix.Get<double>(1, 1);
        var boundWidth = Math.Max(1, (int)Math.Ceiling((source.Width * Math.Abs(m00)) + (source.Height * Math.Abs(m01))));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((source.Width * Math.Abs(m10)) + (source.Height * Math.Abs(m11))));

        matrix.Set(0, 2, matrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        matrix.Set(1, 2, matrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        transformedOrigin = ApplyAffine(matrix, origin);
        var transformed = new Mat();
        Cv2.WarpAffine(
            source,
            transformed,
            matrix,
            new Size(boundWidth, boundHeight),
            InterpolationFlags.Linear,
            BorderTypes.Constant,
            Scalar.Black);

        using var validSource = new Mat(source.Size(), MatType.CV_8UC1, Scalar.White);
        var validMask = new Mat();
        Cv2.WarpAffine(
            validSource,
            validMask,
            matrix,
            new Size(boundWidth, boundHeight),
            InterpolationFlags.Nearest,
            BorderTypes.Constant,
            Scalar.Black);
        return new TransformedTemplate(transformed, validMask);
    }

    private static void MatchTemplate(
        Mat image,
        Mat template,
        Mat result,
        TemplateMatchModes matchMethod,
        TemplateMatchMethodKind methodKind,
        Mat? templateMask)
    {
        if (templateMask != null &&
            !templateMask.Empty() &&
            TemplateMatchCore.IsOpenCvMaskedTemplateMethodSupported(methodKind, out _))
        {
            Cv2.MatchTemplate(image, template, result, matchMethod, templateMask);
            return;
        }

        Cv2.MatchTemplate(image, template, result, matchMethod);
    }

    private static Position ApplyAffine(Mat matrix, Position point)
    {
        var x = (matrix.Get<double>(0, 0) * point.X) + (matrix.Get<double>(0, 1) * point.Y) + matrix.Get<double>(0, 2);
        var y = (matrix.Get<double>(1, 0) * point.X) + (matrix.Get<double>(1, 1) * point.Y) + matrix.Get<double>(1, 2);
        return new Position(x, y);
    }

    private static Mat ResizeForPyramidLevel(Mat source, int level, InterpolationFlags interpolation)
    {
        if (level <= 0)
        {
            return source.Clone();
        }

        var scale = 1.0 / (1 << level);
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var resized = new Mat();
        Cv2.Resize(source, resized, new Size(width, height), 0, 0, interpolation);
        return resized;
    }

    private static IReadOnlyList<PoseCandidate> BuildPoseCandidates(PoseSearchOptions options)
    {
        return BuildScaleRange(options.ScaleMin, options.ScaleMax, options.ScaleStep)
            .SelectMany(scale => BuildAngleRange(options.AngleStart, options.AngleExtent, options.AngleStep)
                .Select(angle => new PoseCandidate(angle, scale)))
            .ToArray();
    }

    private static IReadOnlyList<double> BuildAngleRange(double start, double extent, double step)
    {
        var values = new List<double>();
        var safeStep = Math.Max(0.1, Math.Abs(step));
        var end = start + Math.Max(0.0, extent);
        for (var value = start; value <= end + 1e-9; value += safeStep)
        {
            values.Add(Math.Round(value, 6));
        }

        if (values.Count == 0)
        {
            values.Add(Math.Round(start, 6));
        }

        return values.Distinct().ToArray();
    }

    private static IReadOnlyList<double> BuildScaleRange(double minScale, double maxScale, double step)
    {
        var values = new List<double>();
        var safeMin = Math.Min(minScale, maxScale);
        var safeMax = Math.Max(minScale, maxScale);
        var safeStep = Math.Max(0.01, Math.Abs(step));
        for (var value = safeMin; value <= safeMax + 1e-9; value += safeStep)
        {
            values.Add(Math.Round(value, 6));
        }

        if (values.Count == 0)
        {
            values.Add(Math.Round(safeMin, 6));
        }

        return values.Distinct().ToArray();
    }

    private static SubpixelPeak EstimateSubpixelPeak(Mat scoreMap, Point peak)
    {
        if (peak.X <= 0 || peak.Y <= 0 || peak.X >= scoreMap.Cols - 1 || peak.Y >= scoreMap.Rows - 1)
        {
            return new SubpixelPeak(0, 0, 0);
        }

        var fitted = TemplateMatchCore.EstimateSubpixelPeak3x3(
            scoreMap.At<float>(peak.Y - 1, peak.X - 1),
            scoreMap.At<float>(peak.Y - 1, peak.X),
            scoreMap.At<float>(peak.Y - 1, peak.X + 1),
            scoreMap.At<float>(peak.Y, peak.X - 1),
            scoreMap.At<float>(peak.Y, peak.X),
            scoreMap.At<float>(peak.Y, peak.X + 1),
            scoreMap.At<float>(peak.Y + 1, peak.X - 1),
            scoreMap.At<float>(peak.Y + 1, peak.X),
            scoreMap.At<float>(peak.Y + 1, peak.X + 1));

        return new SubpixelPeak(fitted.OffsetX, fitted.OffsetY, fitted.Curvature);
    }

    private static void SuppressCandidateRegion(Mat working, Point peakLocation, double peakScore, double threshold, Size templateSize)
    {
        var suppressionFloor = Math.Max(threshold, peakScore - Math.Max(0.02, (peakScore - threshold) * 0.25));
        using var highResponseMask = new Mat();
        Cv2.Compare(working, new Scalar(suppressionFloor), highResponseMask, CmpType.GE);

        var paddingX = Math.Max(1, templateSize.Width / 4);
        var paddingY = Math.Max(1, templateSize.Height / 4);
        Rect suppressBounds;
        if (highResponseMask.At<byte>(peakLocation.Y, peakLocation.X) != 0)
        {
            using var floodMask = new Mat(highResponseMask.Rows + 2, highResponseMask.Cols + 2, MatType.CV_8UC1, Scalar.Black);
            Cv2.FloodFill(highResponseMask, floodMask, peakLocation, Scalar.All(128), out var componentBounds);
            suppressBounds = ExpandRect(componentBounds, paddingX, paddingY, working.Width, working.Height);
        }
        else
        {
            suppressBounds = ExpandRect(new Rect(peakLocation.X, peakLocation.Y, 1, 1), paddingX, paddingY, working.Width, working.Height);
        }

        if (suppressBounds.Width <= 0 || suppressBounds.Height <= 0)
        {
            working.Set(peakLocation.Y, peakLocation.X, float.NegativeInfinity);
            return;
        }

        using var suppressionRegion = new Mat(working, suppressBounds);
        suppressionRegion.SetTo(float.NegativeInfinity);
    }

    private static Rect ExpandRect(Rect rect, int paddingX, int paddingY, int maxWidth, int maxHeight)
    {
        var left = Math.Max(0, rect.X - paddingX);
        var top = Math.Max(0, rect.Y - paddingY);
        var right = Math.Min(maxWidth, rect.Right + paddingX);
        var bottom = Math.Min(maxHeight, rect.Bottom + paddingY);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static List<TemplateMatchCandidate> ApplyNms(
        IEnumerable<TemplateMatchCandidate> candidates,
        double iouThreshold,
        int maxMatches)
    {
        return TemplateMatchCore.SelectDeterministicNms(
            candidates,
            static c => new TemplateMatchNmsBox(
                c.Bounds.X,
                c.Bounds.Y,
                c.Bounds.Width,
                c.Bounds.Height,
                c.Score,
                c.NormalizedScore,
                c.AngleDeg,
                c.Scale),
            iouThreshold,
            maxMatches);
    }

    private static string GetCanonicalMethodName(TemplateMatchModes method)
    {
        return method switch
        {
            TemplateMatchModes.SqDiff => "SqDiff",
            TemplateMatchModes.SqDiffNormed => "SqDiffNormed",
            TemplateMatchModes.CCorr => "CCorr",
            TemplateMatchModes.CCorrNormed => "CCorrNormed",
            TemplateMatchModes.CCoeff => "CCoeff",
            _ => "CCoeffNormed"
        };
    }

    private static string GetMethodDescriptor(TemplateMatchModes method, string domain)
    {
        var normalizedDomain = NormalizeDomain(domain);
        if (normalizedDomain == "GradientVector")
        {
            return "CCorr:GradientVector";
        }

        var canonical = GetCanonicalMethodName(method);
        return normalizedDomain == "Gray" ? canonical : $"{canonical}:{normalizedDomain}";
    }

    private static string NormalizeDomain(string domain)
    {
        return domain.Trim().ToLowerInvariant() switch
        {
            "edge" => "Edge",
            "gradient" => "Gradient",
            "gradientvector" or "ngvc" => "GradientVector",
            _ => "Gray"
        };
    }

    private static bool HasSufficientSignal(Mat image)
    {
        if (image.Empty())
        {
            return false;
        }

        Cv2.MinMaxLoc(image, out var minValue, out var maxValue, out Point _, out Point _);
        return (maxValue - minValue) >= 1.0;
    }

    private OperatorExecutionOutput CreateNoMatchOutput(
        Mat sourceImage,
        string methodDescriptor,
        Size templateSize,
        string failureReason,
        PoseSearchOptions? poseSearchOptions = null)
    {
        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(sourceImage);
        var position = new Position(0, 0);
        var poseSearchEnabled = poseSearchOptions?.Enabled ?? false;
        var output = new Dictionary<string, object>
        {
            ["IsMatch"] = false,
            ["Found"] = false,
            ["Score"] = 0.0,
            ["NormalizedScore"] = 0.0,
            ["RawResponse"] = 0.0,
            ["SubpixelOffsetX"] = 0.0,
            ["SubpixelOffsetY"] = 0.0,
            ["PeakCurvature"] = 0.0,
            ["Angle"] = 0.0,
            ["Scale"] = 1.0,
            ["PoseSearchEnabled"] = poseSearchEnabled,
            ["PyramidLevels"] = poseSearchOptions?.PyramidLevels ?? 1,
            ["Method"] = methodDescriptor,
            ["FailureReason"] = failureReason,
            ["Position"] = position,
            ["X"] = position.X,
            ["Y"] = position.Y,
            ["MatchCount"] = 0,
            ["Matches"] = Array.Empty<object>(),
            ["TemplateWidth"] = templateSize.Width,
            ["TemplateHeight"] = templateSize.Height,
            ["Message"] = failureReason
        };

        if (poseSearchEnabled && poseSearchOptions is not null)
        {
            output["AngleStart"] = poseSearchOptions.AngleStart;
            output["AngleExtent"] = poseSearchOptions.AngleExtent;
            output["AngleStep"] = poseSearchOptions.AngleStep;
            output["ScaleMin"] = poseSearchOptions.ScaleMin;
            output["ScaleMax"] = poseSearchOptions.ScaleMax;
            output["ScaleStep"] = poseSearchOptions.ScaleStep;
        }

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
    }

    private static Position ResolveReferenceOrigin(TemplateMatchParameters parameters, Size templateSize)
    {
        return parameters.OriginMode switch
        {
            TemplateMatchOriginModeKind.TopLeft => new Position(0, 0),
            TemplateMatchOriginModeKind.Custom => new Position(parameters.OriginX, parameters.OriginY),
            _ => new Position(templateSize.Width / 2.0, templateSize.Height / 2.0)
        };
    }

    private sealed record TemplateMatchCandidate(
        Point TopLeft,
        Point BottomRight,
        Position Center,
        double Score,
        double NormalizedScore,
        double RawResponse,
        double SubpixelOffsetX,
        double SubpixelOffsetY,
        double PeakCurvature,
        Position ReferenceOrigin,
        double AngleDeg,
        double Scale,
        int PyramidLevels,
        int TemplateWidth,
        int TemplateHeight,
        Rect Bounds)
    {
        public Position GetReferencePosition()
        {
            return new Position(TopLeft.X + SubpixelOffsetX + ReferenceOrigin.X, TopLeft.Y + SubpixelOffsetY + ReferenceOrigin.Y);
        }

        public TemplateMatchCandidate Offset(int offsetX, int offsetY)
        {
            var offsetTopLeft = new Point(TopLeft.X + offsetX, TopLeft.Y + offsetY);
            var offsetBottomRight = new Point(BottomRight.X + offsetX, BottomRight.Y + offsetY);
            var offsetCenter = new Position(Center.X + offsetX, Center.Y + offsetY);
            var offsetBounds = new Rect(Bounds.X + offsetX, Bounds.Y + offsetY, Bounds.Width, Bounds.Height);
            return new TemplateMatchCandidate(offsetTopLeft, offsetBottomRight, offsetCenter, Score, NormalizedScore, RawResponse, SubpixelOffsetX, SubpixelOffsetY, PeakCurvature, ReferenceOrigin, AngleDeg, Scale, PyramidLevels, TemplateWidth, TemplateHeight, offsetBounds);
        }
    }

    private sealed record SubpixelPeak(double OffsetX, double OffsetY, double Curvature);
    private sealed record PoseCandidate(double AngleDeg, double Scale);
    private sealed record CoarseSpatialSeed(double CenterXFull, double CenterYFull, double AngleDeg, double Scale, double Score, double NormalizedScore, double RawResponse = 0.0);

    private sealed record UnitGradientField(Mat Gx, Mat Gy, double ActiveEdgeCount) : IDisposable
    {
        public bool IsValid => !Gx.Empty() && !Gy.Empty() && ActiveEdgeCount >= 1.0;

        public void Dispose()
        {
            Gx.Dispose();
            Gy.Dispose();
        }
    }

    private sealed record TransformedTemplate(Mat Image, Mat? Mask) : IDisposable
    {
        public void Dispose()
        {
            Image.Dispose();
            Mask?.Dispose();
        }
    }

    private sealed record PoseSearchOptions(
        bool Enabled,
        double AngleStart,
        double AngleExtent,
        double AngleStep,
        double ScaleMin,
        double ScaleMax,
        double ScaleStep,
        int PyramidLevels);
}
