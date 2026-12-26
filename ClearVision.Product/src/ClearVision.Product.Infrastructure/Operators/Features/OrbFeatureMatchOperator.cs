// OrbFeatureMatchOperator.cs
// ORB 特征匹配与单应性几何校验算子（生产胶水层，核心几何/参数/契约/量化/裁剪委托给 OrbFeatureMatchCore）

using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "ORB特征匹配",
    Description = "使用 ORB 特征和单应性校验进行快速模板定位。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "orb-match"
)]
[OperatorImageContractProvider(typeof(OrbFeatureMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(OrbFeatureMatchCore))]
[OperatorGenerationDependency(typeof(OrbFeatureMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(FeatureMatchOperatorBase))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs")]
[OperatorGenerationDependency(typeof(ResourceFingerprint))]
[OperatorParameterRule(
    "TemplatePath",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    ResourceKind = OperatorResourceKind.TemplateResource,
    SatisfiedByInputPorts = new[] { "Template" },
    ReasonCode = OrbFeatureMatchCore.TemplateRuleReasonCode)]
[OperatorParameterRule(
    "CandidateProfile",
    DisabledWhenAll = new[] { "EnableCandidateProfile!=true" },
    HiddenWhenAll = new[] { "EnableCandidateProfile!=true" },
    IgnoredWhenAll = new[] { "EnableCandidateProfile!=true" },
    ReasonCode = OrbFeatureMatchCore.CandidateProfileRuleReasonCode)]
[OperatorParameterRule(
    "OriginX",
    DisabledWhenAll = new[] { "OriginMode!=Custom" },
    HiddenWhenAll = new[] { "OriginMode!=Custom" },
    IgnoredWhenAll = new[] { "OriginMode!=Custom" },
    ReasonCode = OrbFeatureMatchCore.CustomOriginRuleReasonCode)]
[OperatorParameterRule(
    "OriginY",
    DisabledWhenAll = new[] { "OriginMode!=Custom" },
    HiddenWhenAll = new[] { "OriginMode!=Custom" },
    IgnoredWhenAll = new[] { "OriginMode!=Custom" },
    ReasonCode = OrbFeatureMatchCore.CustomOriginRuleReasonCode)]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持 8U/16U/32F 的 1/3/4 通道输入（内部自动转灰度并安全量化至 8 位域提取 ORB 特征）。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像（支持 8U/16U/32F 的 1/3/4 通道输入）；连接后优先于 TemplatePath 参数提取模板 ORB 描述子。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了经安全视口裁剪的透视投影四边形、代表匹配点及 OK/NG 内点统计叠加文本的 8 位 BGR 可视化图像。")]
[OutputPort("Position", "匹配位置", PortDataType.Point, Description = "按 OriginMode 计算并经单应矩阵投影到场景图像中的目标参考点像素坐标 (X, Y)。")]
[OutputPort("MatchPoint", "代表匹配点", PortDataType.Point, Description = "最优特征匹配对在场景图像中的关键点像素坐标；无匹配时回退为图像中心或零点。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "单应性矩阵几何与内点校验是否通过，true 表示定位成功，false 表示业务级 NG。")]
[OutputPort("Score", "匹配分数", PortDataType.Float, Description = "基于内点比例与重投影误差计算的单应性几何验证分数（0~1）。")]
[OperatorParam("TemplatePath", "模板路径", "file", DefaultValue = "", IsRequired = false, Description = "离线模板图像文件路径；仅在未连接 Template 输入端口时生效，内部按文件指纹与引用计数缓存特征。")]
[OperatorParam("MaxFeatures", "最大特征点", "int", DefaultValue = 500, Min = 100, Max = 2000, Description = "ORB 检测器在单幅图像中提取并保留的最大特征点数量上限（100~2000）。")]
[OperatorParam("ScaleFactor", "尺度因子", "double", DefaultValue = 1.2, Min = 1.01, Max = 2.0, Description = "ORB 图像金字塔相邻层之间的降采样尺度倍率（严格大于 1.0 且不超过 2.0，默认 1.2）。")]
[OperatorParam("NLevels", "金字塔层数", "int", DefaultValue = 8, Min = 1, Max = 12, Description = "ORB 多尺度特征提取构建的图像金字塔总层数（1~12 层）。")]
[OperatorParam("EdgeThreshold", "边缘阈值", "int", DefaultValue = 31, Min = 3, Max = 100, Description = "图像边界周围不提取 ORB 特征点的安全留边像素宽度（3~100 px，需匹配描述子块大小）。")]
[OperatorParam("EnableSymmetryTest", "对称测试", "bool", DefaultValue = true, Description = "是否启用模板与场景双向互为最优匹配的对称性过滤，开启后可有效降低误匹配率。")]
[OperatorParam("MinMatchCount", "最小匹配数", "int", DefaultValue = 10, Min = 3, Max = 100, Description = "通过单应性校验所需的最小有效匹配对与最小内点数量阈值（3~100）。")]
[OperatorParam("EnableCandidateProfile", "Enable Candidate Profile", "bool", DefaultValue = false, Description = "是否启用预设候选参数配置覆盖当前手动设置的 ORB 提取与校验阈值。")]
[OperatorParam("CandidateProfile", "Candidate Profile", "enum", DefaultValue = "default", Options = new[] { "default|默认配置", "replay_safe_dense_strict|ORB高密严格回放配置" }, Description = "预设候选参数配置方案；选为 replay_safe_dense_strict 且启用时套用高密特征与严格比值阈值。")]
[OutputPort("InlierRatio", "内点比例", PortDataType.Float, Description = "RANSAC 单应性拟合内点数占有效候选匹配总数的比例（0~1）。")]
[OutputPort("MeanReprojectionError", "平均重投影误差", PortDataType.Float, Description = "单应性内点投影坐标与场景匹配点之间的平均欧氏距离误差（单位：px）。")]
[OutputPort("MaxReprojectionError", "最大重投影误差", PortDataType.Float, Description = "单应性内点集合中的最大单点重投影距离误差（单位：px）。")]
[OutputPort("AreaRatio", "投影面积比", PortDataType.Float, Description = "模板四角投影四边形面积与原始模板图像面积的比值，用于检测退化或尺度异常。")]
[OutputPort("CornersInsideCount", "视场内角点数", PortDataType.Integer, Description = "模板四个角点经单应矩阵投影后落在场景图像边界内的角点个数（0~4）。")]
[OutputPort("ProjectedCenterInside", "投影中心在视场内", PortDataType.Boolean, Description = "模板中心经单应矩阵投影后是否位于场景图像有效范围内。")]
[OutputPort("Corners", "投影角点", PortDataType.PointList, Description = "模板图像四个角点按序投影到场景图像后的像素坐标列表（4 个 Position 点）。")]
[OutputPort("HomographyFailureReason", "单应性失败原因", PortDataType.String, Description = "单应性估计或几何校验未通过时的诊断原因说明，匹配成功时为空字符串。")]
[OperatorParam("MatchRatio", "Match Ratio (Lowe's)", "double", DefaultValue = 0.75, Min = 0.5, Max = 0.95, Description = "Lowe 次近邻距离比值阈值（0.5~0.95），仅保留最近邻汉明距离小于该比值乘以次近邻距离的匹配。")]
[OperatorParam("RansacThreshold", "RANSAC Threshold (px)", "double", DefaultValue = 5.0, Min = 0.5, Max = 10.0, Description = "RANSAC 单应性估计判定内点的最大允许重投影误差阈值（0.5~10.0 px）。")]
[OperatorParam("MinInlierRatio", "Min Inlier Ratio", "double", DefaultValue = 0.25, Min = 0.1, Max = 1.0, Description = "单应性几何校验通过所需的最小内点比例阈值（0.1~1.0）。")]
[OperatorParam("AllowCenterOnlyProjection", "Allow Center-Only Projection", "bool", DefaultValue = false, Description = "当目标部分出界导致角点落在图像外时，是否允许仅凭投影中心在视场内判定校验通过。")]
[OperatorParam("FastThreshold", "ORB FAST Threshold", "int", DefaultValue = 20, Min = 1, Max = 100, Description = "ORB 内部 FAST 角点检测像素亮度差阈值（1~100），越小对弱对比角点越敏感。")]
[OperatorParam("OriginMode", "Origin Mode", "enum", DefaultValue = "Center", Options = new[] { "Center|中心", "TopLeft|左上角", "Custom|自定义" }, Description = "输出 Position 参考点在模板坐标系中的基准位置模式（中心、左上角或自定义坐标）。")]
[OperatorParam("OriginX", "Origin X", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 X 像素坐标（单位：px）。")]
[OperatorParam("OriginY", "Origin Y", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 Y 像素坐标（单位：px）。")]
[AlgorithmInfo(
    Name = "ORB 单应性局部特征匹配",
    CoreApi = "OpenCvSharp.ORB 特征提取 + BFMatcher(Hamming) 汉明匹配 + FindHomography(RANSAC) + OrbFeatureMatchCore 绕齐次分母 2x2 Schur 补单应几何校验",
    ImplementationStrategy = "将场景图与模板图（支持 8U/16U/32F 的 1/3/4 通道）统一转换为灰度并经防次正规溢出的仿射量化映射至 CV_8UC1 域提取带方向多尺度 ORB 二进制描述子，经 Lowe 距离比值与可选双向对称测试筛选候选匹配对，通过 RANSAC 拟合单应性矩阵后交由纯托管双精度核心验证齐次分母同号裕度、平移不变 2x2 Schur 补雅可比保向非奇异性、中心化鞋带面积与四顶点凸性，输出 Position、MatchPoint、Score 及业务级 NG 诊断指标。",
    TimeComplexity = "O(P + T*S)，其中 P 为图像像素数，T 与 S 分别为保留的模板与场景描述子数量",
    TypicalLatency = "FeatureMatchContractRunner 基准：合成契约图像 22 个用例全部通过，平均耗时约 7.6 ms。",
    SpaceComplexity = "O(P + T + S)，另加 TemplatePath 模式下容量上限 20 的引用计数 LRU 模板特征缓存。",
    SuitableUseCases = new[]
    {
        "模板包含充足可重复 FAST/Harris 角点时的快速实时特征定位。",
        "目标存在任意平面旋转与一定尺度/轻微透视变化的平面位姿估计。",
        "依赖 IsMatch 与 FailureReason 进行业务判定的契约式视觉流水线。"
    },
    UnsuitableUseCases = new[]
    {
        "弱纹理、光滑曲面或强重复网格图案模板（二进制描述子易产生歧义匹配）。",
        "要求标定物理中心或亚像素边缘拟合精度的精密几何计量任务。",
        "背景纹理极度密集且未配置 ROI 或未调优阈值的大图全帧搜索。"
    },
    KnownLimitations = new[]
    {
        "Score 为基于单应性内点证据计算的几何验证得分，而非描述子汉明距离。",
        "MatchRatio、RansacThreshold、MinMatchCount、MinInlierRatio 与 FastThreshold 建议通过回放数据验证调优。",
        "TemplatePath 模式采用按文件指纹与 ORB 参数配置索引的引用计数 LRU 缓存。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class OrbFeatureMatchOperator : FeatureMatchOperatorBase
{
    private const int OfflineTemplateCacheCapacity = 20;
    private const int RepresentativeMarkerSizePx = 20;

    private static readonly RefCountedResourceCache<string, OrbCachedTemplateFeatures> SharedOfflineTemplateCache = new(
        defaultCapacity: OfflineTemplateCacheCapacity,
        disposeResource: static entry => entry.Dispose(),
        comparer: StringComparer.Ordinal);

    public override OperatorType OperatorType => OperatorType.OrbFeatureMatch;

    public OrbFeatureMatchOperator(ILogger<OrbFeatureMatchOperator> logger) : base(logger)
    {
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        OrbFeatureMatchCore.ValidateParameters(@operator);

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!OrbFeatureMatchCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryResolvePortWrapper(inputs, "Image", isRequired: true, out var sceneWrapper, out var scenePortError) ||
            sceneWrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(scenePortError));
        }

        if (!TryResolvePortWrapper(inputs, "Template", isRequired: false, out var onlineTemplateWrapper, out var templatePortError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(templatePortError));
        }

        OrbTemplateFeaturesHandle? templateHandle = null;
        Mat? srcDescriptors = null;

        try
        {
            var sceneImage = sceneWrapper.MatReadOnly;
            if (sceneImage.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("输入搜索图像为空。"));
            }

            if (!ValidateMatAgainstContract(sceneImage, OrbFeatureMatchImageContractProvider.ImageContract, "Image", out var sceneContractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(sceneContractError));
            }

            // 在线 Template 端口显式连接时优先于离线 TemplatePath（完全忽略 TemplatePath，不访问磁盘）
            if (onlineTemplateWrapper is not null)
            {
                var onlineTemplateMat = onlineTemplateWrapper.MatReadOnly;
                if (onlineTemplateMat.Empty())
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure("在线 Template 输入图像为空。"));
                }

                if (!ValidateMatAgainstContract(
                        onlineTemplateMat,
                        OrbFeatureMatchImageContractProvider.TemplateContract,
                        "Template",
                        out var onlineTemplateError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(onlineTemplateError));
                }

                if (!TryExtractOrbFeatures(onlineTemplateMat, parameters, out var onlineFeatures, out var onlineExtractError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(onlineExtractError));
                }

                templateHandle = new OrbTemplateFeaturesHandle(cacheLease: null, ownedFeatures: onlineFeatures);
            }
            else if (!string.IsNullOrWhiteSpace(parameters.TemplatePath))
            {
                if (!TryAcquireOrLoadOfflineTemplate(parameters, out templateHandle, out var offlineLoadError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(offlineLoadError));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!TryConvertToGray8U(sceneImage, "Image", out var sceneGray8U, out var sceneGrayError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(sceneGrayError));
            }

            KeyPoint[] srcKeyPoints;
            using (sceneGray8U)
            using (var orb = CreateOrbDetector(parameters))
            {
                srcDescriptors = new Mat();
                orb.DetectAndCompute(sceneGray8U, null, out srcKeyPoints, srcDescriptors);
            }

            var candidateProfile = ToBaseCandidateProfile(parameters.CandidateProfileState);
            if (srcKeyPoints.Length < 4 || srcDescriptors.Empty())
            {
                return Task.FromResult(CreateBusinessNgOutput(
                    sceneImage,
                    "场景特征点不足。",
                    inliers: 0,
                    totalMatches: 0,
                    parameters.CanonicalOriginMode,
                    candidateProfile));
            }

            if (srcKeyPoints.Length > parameters.MaxFeatures)
            {
                var (filteredSceneKpts, filteredSceneDesc) = FilterTopFeaturesDeterministic(srcKeyPoints, srcDescriptors, parameters.MaxFeatures);
                srcDescriptors.Dispose();
                srcDescriptors = filteredSceneDesc;
                srcKeyPoints = filteredSceneKpts;
            }

            var templateFeatures = templateHandle?.Features;
            if (templateFeatures is null ||
                templateFeatures.KeyPoints.Length < 4 ||
                templateFeatures.Descriptors is null ||
                templateFeatures.Descriptors.Empty())
            {
                return Task.FromResult(CreateBusinessNgOutput(
                    sceneImage,
                    "模板特征点不足。",
                    inliers: 0,
                    totalMatches: 0,
                    parameters.CanonicalOriginMode,
                    candidateProfile));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var goodMatches = MatchDescriptorsDeterministic(
                templateFeatures.Descriptors,
                srcDescriptors,
                parameters.MatchRatio,
                parameters.EnableSymmetryTest);

            var referenceOrigin = OrbFeatureMatchCore.ResolveReferenceOrigin(
                parameters,
                templateFeatures.ImageWidth,
                templateFeatures.ImageHeight);

            var verification = EstimateAndVerifyHomographyManaged(
                templateFeatures.KeyPoints,
                srcKeyPoints,
                goodMatches,
                templateFeatures.ImageWidth,
                templateFeatures.ImageHeight,
                sceneImage.Width,
                sceneImage.Height,
                referenceOrigin,
                parameters);

            var isMatch = verification.VerificationPassed;
            var representativePoint = ResolveRepresentativePoint(goodMatches, srcKeyPoints, sceneImage.Width, sceneImage.Height);
            var resolvedPosition = isMatch && verification.HasValidReferenceProjection
                ? verification.ProjectedReferenceOrigin
                : representativePoint;

            if (!TryCreateVisualizationCanvas(sceneImage, out var resultImage, out var canvasError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(canvasError));
            }

            try
            {
                var boxColor = isMatch ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);
                if (isMatch && verification.Corners.Count == 4)
                {
                    var clippedSegments = OrbFeatureMatchCore.ClipQuadrilateralForDrawing(verification.Corners);
                    for (var i = 0; i < clippedSegments.Count; i++)
                    {
                        var seg = clippedSegments[i];
                        Cv2.Line(resultImage, new Point(seg.X1, seg.Y1), new Point(seg.X2, seg.Y2), boxColor, 3);
                    }
                }

                if (goodMatches.Count > 0 &&
                    OrbFeatureMatchCore.TryClipMarkerPointToSafeViewport(
                        representativePoint,
                        RepresentativeMarkerSizePx,
                        out var markerX,
                        out var markerY))
                {
                    Cv2.DrawMarker(resultImage, new Point(markerX, markerY), boxColor, MarkerTypes.Cross, RepresentativeMarkerSizePx, 2);
                }

                Cv2.PutText(
                    resultImage,
                    $"{(isMatch ? "OK" : "NG")}: Inliers={verification.InlierCount}/{verification.MatchCount}",
                    new Point(10, 30),
                    HersheyFonts.HersheySimplex,
                    0.6,
                    boxColor,
                    2);

                if (!isMatch && !string.IsNullOrWhiteSpace(verification.FailureReason))
                {
                    Cv2.PutText(
                        resultImage,
                        OrbFeatureMatchCore.SanitizeAsciiOverlayText(verification.FailureReason),
                        new Point(10, 60),
                        HersheyFonts.HersheySimplex,
                        0.5,
                        boxColor,
                        2);
                }

                var outputCorners = new List<Position>(verification.Corners.Count);
                for (var i = 0; i < verification.Corners.Count; i++)
                {
                    var corner = verification.Corners[i];
                    if (!corner.IsFinite)
                    {
                        resultImage.Dispose();
                        return Task.FromResult(OperatorExecutionOutput.Failure("Projected corner contains non-finite coordinates."));
                    }

                    outputCorners.Add(corner.ToPosition());
                }

                if (!resolvedPosition.IsFinite ||
                    !representativePoint.IsFinite ||
                    !double.IsFinite(verification.VerificationScore) ||
                    !double.IsFinite(verification.InlierRatio) ||
                    !double.IsFinite(verification.MeanReprojectionError) ||
                    !double.IsFinite(verification.MaxReprojectionError) ||
                    !double.IsFinite(verification.AreaRatio))
                {
                    resultImage.Dispose();
                    return Task.FromResult(OperatorExecutionOutput.Failure("ORB feature matching produced non-finite numeric output."));
                }

                var outputPosition = resolvedPosition.ToPosition();
                var outputMatchPoint = representativePoint.ToPosition();
                var outputData = new Dictionary<string, object>
                {
                    { "IsMatch", isMatch },
                    { "Score", verification.VerificationScore },
                    { "Inliers", verification.InlierCount },
                    { "TotalMatches", verification.MatchCount },
                    { "InlierRatio", verification.InlierRatio },
                    { "Position", outputPosition },
                    { "MatchPoint", outputMatchPoint },
                    { "X", outputPosition.X },
                    { "Y", outputPosition.Y },
                    { "ScoreDefinition", "HomographyVerificationScore" },
                    { "FailureReason", verification.FailureReason },
                    { "HomographyFailureReason", verification.FailureReason },
                    { "MeanReprojectionError", verification.MeanReprojectionError },
                    { "MaxReprojectionError", verification.MaxReprojectionError },
                    { "AreaRatio", verification.AreaRatio },
                    { "CornersInsideCount", verification.CornersInsideCount },
                    { "ProjectedCenterInside", verification.ProjectedCenterInside },
                    { "Corners", outputCorners },
                    { "OriginMode", parameters.CanonicalOriginMode }
                };

                if (!isMatch && !string.IsNullOrWhiteSpace(verification.FailureReason))
                {
                    outputData["Message"] = verification.FailureReason;
                }

                AddFeatureMatchCandidateProfileOutputs(outputData, candidateProfile);
                return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, outputData)));
            }
            catch
            {
                resultImage.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "OrbFeatureMatch execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"ORB 特征匹配执行失败: {ex.Message}"));
        }
        finally
        {
            srcDescriptors?.Dispose();
            templateHandle?.Dispose();
        }
    }

    private OperatorExecutionOutput CreateBusinessNgOutput(
        Mat sceneImage,
        string reason,
        int inliers,
        int totalMatches,
        string canonicalOriginMode,
        FeatureMatchCandidateProfile candidateProfile)
    {
        if (!TryCreateVisualizationCanvas(sceneImage, out var outputCanvas, out var canvasError))
        {
            return OperatorExecutionOutput.Failure(canvasError);
        }

        try
        {
            Cv2.PutText(
                outputCanvas,
                $"NG: {OrbFeatureMatchCore.SanitizeAsciiOverlayText(reason)}",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(0, 0, 255),
                2);
            Cv2.PutText(
                outputCanvas,
                $"Score: {inliers}/{totalMatches}",
                new Point(10, 60),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(0, 0, 255),
                2);

            var outputData = new Dictionary<string, object>
            {
                { "IsMatch", false },
                { "Score", 0.0 },
                { "Inliers", inliers },
                { "TotalMatches", totalMatches },
                { "InlierRatio", 0.0 },
                { "Message", reason },
                { "FailureReason", reason },
                { "HomographyFailureReason", reason },
                { "Position", new Position(0.0, 0.0) },
                { "MatchPoint", new Position(0.0, 0.0) },
                { "X", 0.0 },
                { "Y", 0.0 },
                { "ScoreDefinition", "HomographyVerificationScore" },
                { "MeanReprojectionError", 0.0 },
                { "MaxReprojectionError", 0.0 },
                { "AreaRatio", 0.0 },
                { "CornersInsideCount", 0 },
                { "ProjectedCenterInside", false },
                { "Corners", new List<Position>() },
                { "OriginMode", canonicalOriginMode }
            };
            AddFeatureMatchCandidateProfileOutputs(outputData, candidateProfile);

            return OperatorExecutionOutput.Success(CreateImageOutput(outputCanvas, outputData));
        }
        catch
        {
            outputCanvas.Dispose();
            throw;
        }
    }

    private static FeatureMatchCandidateProfile ToBaseCandidateProfile(OrbFeatureMatchCandidateProfileState state) =>
        new(state.Name, state.Enabled, state.Applied);

    private static ORB CreateOrbDetector(OrbFeatureMatchParameters parameters) =>
        ORB.Create(
            parameters.MaxFeatures,
            (float)parameters.ScaleFactor,
            parameters.NLevels,
            parameters.EdgeThreshold,
            firstLevel: 0,
            wtaK: 2,
            scoreType: ORBScoreType.Harris,
            patchSize: 31,
            fastThreshold: parameters.FastThreshold);

    private static bool TryResolvePortWrapper(
        Dictionary<string, object>? inputs,
        string expectedPortName,
        bool isRequired,
        out ImageWrapper? wrapper,
        out string error)
    {
        wrapper = null;
        error = string.Empty;

        if (inputs is null)
        {
            if (isRequired)
            {
                error = "未提供输入图像。";
                return false;
            }

            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;
        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, expectedPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复的端口键 '{expectedPortName}'。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is null ||
            matchedValue is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            if (isRequired)
            {
                error = "未提供输入图像。";
                return false;
            }

            return true;
        }

        if (!ImageWrapper.TryGetFromObject(matchedValue, out var resolvedWrapper, out var ownsCreatedWrapper) ||
            resolvedWrapper is null)
        {
            error = $"端口 '{expectedPortName}' 的输入对象无法解析为有效图像。";
            return false;
        }

        if (!string.Equals(matchedKey, expectedPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[expectedPortName] = ownsCreatedWrapper ? resolvedWrapper : matchedValue;
        }
        else if (ownsCreatedWrapper)
        {
            inputs[expectedPortName] = resolvedWrapper;
        }

        wrapper = resolvedWrapper;
        return true;
    }

    private static bool ValidateMatAgainstContract(
        Mat mat,
        ClearVision.Product.Core.Services.ImageInputContract contract,
        string portName,
        out string error)
    {
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(mat.Depth());
        if (!OrbFeatureMatchCore.TryValidateImageLayout(
                depthName,
                mat.Channels(),
                mat.Cols,
                mat.Rows,
                portName,
                out _,
                out error))
        {
            return false;
        }

        return ImageInputRuntimeContractEvaluator.TryValidateResolvedMode(
            OperatorType.OrbFeatureMatch,
            contract,
            mat,
            "Default",
            out error);
    }

    private static bool TryAcquireOrLoadOfflineTemplate(
        OrbFeatureMatchParameters parameters,
        out OrbTemplateFeaturesHandle? handle,
        out string error)
    {
        handle = null;
        var templatePath = parameters.TemplatePath;

        if (!File.Exists(templatePath))
        {
            error = $"模板图像文件不存在: '{templatePath}'。";
            return false;
        }

        byte[] fileBytes;
        try
        {
            fileBytes = File.ReadAllBytes(templatePath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = $"读取模板图像文件失败 ('{templatePath}'): {ex.Message}";
            return false;
        }

        if (fileBytes.Length == 0)
        {
            error = $"模板图像文件为空: '{templatePath}'。";
            return false;
        }

        var metadataKey = ResourceFingerprint.BuildFileMetadataKey(templatePath);
        var cacheKey = OrbFeatureMatchCore.BuildTemplateCacheKey(
            metadataKey,
            fileBytes,
            parameters.MaxFeatures,
            parameters.ScaleFactor,
            parameters.NLevels,
            parameters.EdgeThreshold,
            parameters.FastThreshold);

        if (SharedOfflineTemplateCache.TryAcquire(cacheKey, out var cachedLease))
        {
            handle = new OrbTemplateFeaturesHandle(cachedLease, ownedFeatures: null);
            error = string.Empty;
            return true;
        }

        try
        {
            var lease = SharedOfflineTemplateCache.GetOrAdd(cacheKey, _ =>
            {
                using var decoded = Cv2.ImDecode(fileBytes, ImreadModes.Unchanged);
                if (decoded.Empty())
                {
                    throw new InvalidOperationException($"无法解码模板图像文件: '{templatePath}'。");
                }

                if (!ValidateMatAgainstContract(
                        decoded,
                        OrbFeatureMatchImageContractProvider.TemplateContract,
                        "Template",
                        out var contractError))
                {
                    throw new InvalidOperationException(contractError);
                }

                if (!TryExtractOrbFeatures(decoded, parameters, out var extracted, out var extractError) ||
                    extracted is null)
                {
                    throw new InvalidOperationException(extractError);
                }

                return extracted;
            });

            handle = new OrbTemplateFeaturesHandle(lease, ownedFeatures: null);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryExtractOrbFeatures(
        Mat sourceMat,
        OrbFeatureMatchParameters parameters,
        out OrbCachedTemplateFeatures? features,
        out string error)
    {
        features = null;
        if (!TryConvertToGray8U(sourceMat, "Template", out var gray8U, out error))
        {
            return false;
        }

        var descriptors = new Mat();
        try
        {
            KeyPoint[] keyPoints;
            using (gray8U)
            using (var orb = CreateOrbDetector(parameters))
            {
                orb.DetectAndCompute(gray8U, null, out keyPoints, descriptors);
            }

            if (keyPoints.Length == 0 || descriptors.Empty())
            {
                descriptors.Dispose();
                features = new OrbCachedTemplateFeatures(
                    Array.Empty<KeyPoint>(),
                    descriptors: null,
                    sourceMat.Width,
                    sourceMat.Height);
                error = string.Empty;
                return true;
            }

            if (keyPoints.Length > parameters.MaxFeatures)
            {
                var (filteredKpts, filteredDesc) = FilterTopFeaturesDeterministic(keyPoints, descriptors, parameters.MaxFeatures);
                descriptors.Dispose();
                keyPoints = filteredKpts;
                descriptors = filteredDesc;
            }

            features = new OrbCachedTemplateFeatures(keyPoints, descriptors, sourceMat.Width, sourceMat.Height);
            error = string.Empty;
            return true;
        }
        catch
        {
            descriptors.Dispose();
            throw;
        }
    }

    private static bool TryConvertToGray8U(
        Mat src,
        string portName,
        out Mat gray8U,
        out string error)
    {
        gray8U = null!;
        using var singleChannel = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        var depth = singleChannel.Depth();

        if (depth == MatType.CV_8U)
        {
            gray8U = singleChannel.Clone();
            error = string.Empty;
            return true;
        }

        var rows = singleChannel.Rows;
        var cols = singleChannel.Cols;
        var totalPixels = checked(rows * cols);
        var dstBytes = new byte[totalPixels];
        var srcStep = singleChannel.Step();
        var srcPtr = singleChannel.Data;

        if (depth == MatType.CV_16U)
        {
            var rawShort = new short[totalPixels];
            for (var r = 0; r < rows; r++)
            {
                var rowPtr = (nint)checked(srcPtr.ToInt64() + ((long)r * srcStep));
                Marshal.Copy(rowPtr, rawShort, r * cols, cols);
            }

            var rawUshort = MemoryMarshal.Cast<short, ushort>(rawShort.AsSpan());
            OrbFeatureMatchCore.Quantize16UTo8U(rawUshort, dstBytes);
        }
        else if (depth == MatType.CV_32F)
        {
            var rawFloat = new float[totalPixels];
            for (var r = 0; r < rows; r++)
            {
                var rowPtr = (nint)checked(srcPtr.ToInt64() + ((long)r * srcStep));
                Marshal.Copy(rowPtr, rawFloat, r * cols, cols);
            }

            if (!OrbFeatureMatchCore.TryQuantize32FTo8U(rawFloat, dstBytes, out var quantizeError))
            {
                error = $"{quantizeError} (InputPort={portName})";
                return false;
            }
        }
        else
        {
            error = $"{OrbFeatureMatchCore.FailureCodeDepthUnsupported}: OperatorType={OperatorType.OrbFeatureMatch}; InputPort={portName}; Depth={ImageInputRuntimeContractEvaluator.ToDepthName(depth)}.";
            return false;
        }

        var output = new Mat(rows, cols, MatType.CV_8UC1);
        try
        {
            var dstStep = output.Step();
            var dstPtr = output.Data;
            for (var r = 0; r < rows; r++)
            {
                var rowPtr = (nint)checked(dstPtr.ToInt64() + ((long)r * dstStep));
                Marshal.Copy(dstBytes, r * cols, rowPtr, cols);
            }

            gray8U = output;
            error = string.Empty;
            return true;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static bool TryCreateVisualizationCanvas(
        Mat src,
        out Mat canvasBgr8,
        out string error)
    {
        canvasBgr8 = null!;
        if (src.Depth() == MatType.CV_8U)
        {
            canvasBgr8 = OperatorImageDepthHelper.EnsureBgrColor(src);
            error = string.Empty;
            return true;
        }

        if (!TryConvertToGray8U(src, "Image", out var gray8U, out error))
        {
            return false;
        }

        using (gray8U)
        {
            canvasBgr8 = OperatorImageDepthHelper.EnsureBgrColor(gray8U);
            return true;
        }
    }

    private static (KeyPoint[] KeyPoints, Mat Descriptors) FilterTopFeaturesDeterministic(
        KeyPoint[] keyPoints,
        Mat descriptors,
        int maxFeatures)
    {
        var count = keyPoints.Length;
        var responses = new float[count];
        var xs = new float[count];
        var ys = new float[count];
        for (var i = 0; i < count; i++)
        {
            responses[i] = keyPoints[i].Response;
            xs[i] = keyPoints[i].Pt.X;
            ys[i] = keyPoints[i].Pt.Y;
        }

        var selected = OrbFeatureMatchCore.SelectTopFeatureIndices(responses, xs, ys, maxFeatures);
        var filteredKpts = new KeyPoint[selected.Length];
        var filteredDesc = new Mat(selected.Length, descriptors.Cols, descriptors.Type());
        try
        {
            for (var outIdx = 0; outIdx < selected.Length; outIdx++)
            {
                var srcIdx = selected[outIdx];
                filteredKpts[outIdx] = keyPoints[srcIdx];
                using var srcRow = descriptors.Row(srcIdx);
                using var dstRow = filteredDesc.Row(outIdx);
                srcRow.CopyTo(dstRow);
            }

            return (filteredKpts, filteredDesc);
        }
        catch
        {
            filteredDesc.Dispose();
            throw;
        }
    }

    private List<DMatch> MatchDescriptorsDeterministic(
        Mat templateDescriptors,
        Mat sceneDescriptors,
        double matchRatio,
        bool enableSymmetryTest)
    {
        List<DMatch> rawMatches;
        if (enableSymmetryTest)
        {
            rawMatches = MatchWithSymmetryTest(templateDescriptors, sceneDescriptors, matchRatio);
        }
        else
        {
            using var matcher = new BFMatcher(NormTypes.Hamming, crossCheck: false);
            var knnMatches = matcher.KnnMatch(templateDescriptors, sceneDescriptors, k: 2);
            rawMatches = new List<DMatch>(knnMatches.Length);
            foreach (var pair in knnMatches)
            {
                if (pair.Length >= 2 && pair[0].Distance < matchRatio * pair[1].Distance)
                {
                    rawMatches.Add(pair[0]);
                }
            }
        }

        rawMatches.Sort(static (a, b) =>
        {
            var cmp = a.Distance.CompareTo(b.Distance);
            if (cmp != 0) return cmp;
            cmp = a.QueryIdx.CompareTo(b.QueryIdx);
            if (cmp != 0) return cmp;
            return a.TrainIdx.CompareTo(b.TrainIdx);
        });
        return rawMatches;
    }

    private static OrbFeatureMatchHomographyVerificationResult EstimateAndVerifyHomographyManaged(
        KeyPoint[] templateKeyPoints,
        KeyPoint[] sceneKeyPoints,
        IReadOnlyList<DMatch> goodMatches,
        int templateWidth,
        int templateHeight,
        int sceneWidth,
        int sceneHeight,
        OrbFeatureMatchPoint2D referenceOrigin,
        OrbFeatureMatchParameters parameters)
    {
        if (goodMatches.Count < 4)
        {
            return OrbFeatureMatchCore.CreateInsufficientCorrespondencesResult(goodMatches.Count);
        }

        var count = goodMatches.Count;
        var srcPtsFloat = new Point2f[count];
        var dstPtsFloat = new Point2f[count];
        var templatePts2D = new OrbFeatureMatchPoint2D[count];
        var scenePts2D = new OrbFeatureMatchPoint2D[count];

        for (var i = 0; i < count; i++)
        {
            var match = goodMatches[i];
            if ((uint)match.QueryIdx >= (uint)templateKeyPoints.Length ||
                (uint)match.TrainIdx >= (uint)sceneKeyPoints.Length)
            {
                return OrbFeatureMatchCore.CreateEstimationFailedResult(count);
            }

            var tPt = templateKeyPoints[match.QueryIdx].Pt;
            var sPt = sceneKeyPoints[match.TrainIdx].Pt;
            srcPtsFloat[i] = tPt;
            dstPtsFloat[i] = sPt;
            templatePts2D[i] = new OrbFeatureMatchPoint2D(tPt.X, tPt.Y);
            scenePts2D[i] = new OrbFeatureMatchPoint2D(sPt.X, sPt.Y);
        }

        using var mask = new Mat();
        using var srcPtsInput = InputArray.Create(srcPtsFloat);
        using var dstPtsInput = InputArray.Create(dstPtsFloat);
        using var estimated = Cv2.FindHomography(
            srcPtsInput,
            dstPtsInput,
            HomographyMethods.Ransac,
            parameters.RansacThreshold,
            mask);

        if (estimated.Empty() || estimated.Rows != 3 || estimated.Cols != 3)
        {
            return OrbFeatureMatchCore.CreateEstimationFailedResult(count);
        }

        double[,] homography3x3;
        if (estimated.Type() == MatType.CV_64FC1)
        {
            homography3x3 = ReadHomography64F(estimated);
        }
        else
        {
            using var converted64 = new Mat();
            estimated.ConvertTo(converted64, MatType.CV_64FC1);
            homography3x3 = ReadHomography64F(converted64);
        }

        var inlierFlags = ReadRansacInlierFlags(mask, count);
        return OrbFeatureMatchCore.VerifyHomography(
            homography3x3,
            templatePts2D,
            scenePts2D,
            inlierFlags,
            templateWidth,
            templateHeight,
            sceneWidth,
            sceneHeight,
            referenceOrigin,
            parameters.RansacThreshold,
            parameters.MinMatchCount,
            minInliers: parameters.MinMatchCount,
            parameters.MinInlierRatio,
            parameters.AllowCenterOnlyProjection);
    }

    private static double[,] ReadHomography64F(Mat mat64)
    {
        var h = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                h[r, c] = mat64.Get<double>(r, c);
            }
        }

        return h;
    }

    private static bool[] ReadRansacInlierFlags(Mat mask, int expectedCount)
    {
        var flags = new bool[expectedCount];
        if (mask.Empty())
        {
            return flags;
        }

        if (mask.Rows == expectedCount)
        {
            for (var i = 0; i < expectedCount; i++)
            {
                flags[i] = mask.Get<byte>(i, 0) != 0;
            }

            return flags;
        }

        if (mask.Cols == expectedCount)
        {
            for (var i = 0; i < expectedCount; i++)
            {
                flags[i] = mask.Get<byte>(0, i) != 0;
            }
        }

        return flags;
    }

    private static OrbFeatureMatchPoint2D ResolveRepresentativePoint(
        IReadOnlyList<DMatch> goodMatches,
        KeyPoint[] sceneKeyPoints,
        int sceneWidth,
        int sceneHeight)
    {
        if (goodMatches.Count > 0)
        {
            var best = goodMatches[0];
            if ((uint)best.TrainIdx < (uint)sceneKeyPoints.Length)
            {
                var pt = sceneKeyPoints[best.TrainIdx].Pt;
                if (float.IsFinite(pt.X) && float.IsFinite(pt.Y))
                {
                    return new OrbFeatureMatchPoint2D(pt.X, pt.Y);
                }
            }
        }

        return new OrbFeatureMatchPoint2D(sceneWidth / 2.0, sceneHeight / 2.0);
    }

    private sealed class OrbCachedTemplateFeatures : IDisposable
    {
        public OrbCachedTemplateFeatures(
            KeyPoint[] keyPoints,
            Mat? descriptors,
            int imageWidth,
            int imageHeight)
        {
            KeyPoints = keyPoints;
            Descriptors = descriptors;
            ImageWidth = imageWidth;
            ImageHeight = imageHeight;
        }

        public KeyPoint[] KeyPoints { get; }

        public Mat? Descriptors { get; }

        public int ImageWidth { get; }

        public int ImageHeight { get; }

        public void Dispose() => Descriptors?.Dispose();
    }

    private sealed class OrbTemplateFeaturesHandle : IDisposable
    {
        private readonly RefCountedResourceCache<string, OrbCachedTemplateFeatures>.Lease? _cacheLease;
        private readonly OrbCachedTemplateFeatures? _ownedFeatures;

        public OrbTemplateFeaturesHandle(
            RefCountedResourceCache<string, OrbCachedTemplateFeatures>.Lease? cacheLease,
            OrbCachedTemplateFeatures? ownedFeatures)
        {
            _cacheLease = cacheLease;
            _ownedFeatures = ownedFeatures;
        }

        public OrbCachedTemplateFeatures? Features => _cacheLease != null ? _cacheLease.Resource : _ownedFeatures;

        public void Dispose()
        {
            _cacheLease?.Dispose();
            _ownedFeatures?.Dispose();
        }
    }
}
