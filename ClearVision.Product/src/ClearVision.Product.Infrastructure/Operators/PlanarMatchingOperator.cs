// PlanarMatchingOperator.cs
// 平面特征匹配算子 - 基于特征匹配和单应性估计的平面物体检测
// 对标 Halcon: find_planar_uncalib_deformable_model

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 平面特征匹配算子 - 基于特征匹配和单应性估计的平面物体检测
/// 对标 Halcon find_planar_uncalib_deformable_model
/// </summary>
[OperatorMeta(
    DisplayName = "平面特征匹配",
    Description = "基于局部特征匹配和单应性验证定位纹理平面目标，输出投影角点、评分与诊断。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "planar-match",
    Keywords = new[] { "Planar", "Matching", "Homography", "Perspective", "ORB", "AKAZE", "RANSAC", "透视匹配", "Planar Matching" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "多特征单应性平面匹配",
    CoreApi = "ORB/AKAZE/BRISK DetectAndCompute -> BFMatcher 双向比值测试 -> 像素中心反缩放 -> HomographyVerificationHelper -> 多尺度评分优选 (OpenCvSharp)",
    ImplementationStrategy = "将模板与搜索图像（或有效 ROI）统一转换至 8 位单通道灰度域提取二进制局部特征描述子，应用双向最近邻/次近邻距离比值过滤与稳定次级排序，在可选多尺度候选集上将缩放特征点按像素中心对齐还原至真实 ROI 像素空间后执行 RANSAC 单应性估计与几何门禁校验，择优折算至全局图像坐标系并输出综合评分、投影角点、单应矩阵与内点诊断指标。",
    TimeComplexity = "O(S*(F log F + M + R*I))，其中 S 为搜索尺度数，F 为特征点数，M 为描述子匹配复杂度，R*I 为 RANSAC 采样开销",
    TypicalLatency = "暂无独立 Golden 基准数据；已由平面特征匹配回归与算子单测覆盖",
    SpaceComplexity = "O(F + M + W*H)，另加容量上限为 20 的引用计数 LRU 模板特征缓存",
    SuitableUseCases = new[]
    {
        "存在透视倾斜、平面旋转或轻微尺度变化、满足平面单应性几何模型的纹理目标定位。",
        "需要同时获取匹配分数、3x3 单应矩阵、四角投影点、内点指标与失败原因诊断的检测流程。"
    },
    UnsuitableUseCases = new[]
    {
        "非平面三维立体表面、强柔性非刚性形变或缺乏纹理的纯色目标。",
        "未加 ROI 约束或阈值过宽的密集重复纹理场景。"
    },
    KnownLimitations = new[]
    {
        "特征检测器仅支持 ORB、AKAZE 与 BRISK 三种免专利二进制特征算法。",
        "多尺度搜索在 [1 - ScaleRange, 1 + ScaleRange] 内采用最多 5 个固定离散尺度候选，而非连续尺度空间寻优。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(PlanarMatchingImageContractProvider))]
[OperatorGenerationDependency(typeof(PlanarMatchingCore))]
[OperatorGenerationDependency(typeof(PlanarMatchingImageContractProvider))]
[OperatorGenerationDependency(typeof(HomographyVerificationHelper))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs")]
[OperatorParameterRule("TemplatePath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, ResourceKind = OperatorResourceKind.TemplateResource, SatisfiedByInputPorts = new[] { "Template" }, ReasonCode = "PLANAR_MATCHING_TEMPLATE_FROM_PORT_OR_FILE")]
[OperatorParameterRule("ScaleFactor", DisabledWhenAll = new[] { "DetectorType!=ORB" }, HiddenWhenAll = new[] { "DetectorType!=ORB" }, IgnoredWhenAll = new[] { "DetectorType!=ORB" }, ReasonCode = "PLANAR_MATCHING_ORB_PYRAMID_PARAMS_ONLY")]
[OperatorParameterRule("NLevels", DisabledWhenAll = new[] { "DetectorType!=ORB" }, HiddenWhenAll = new[] { "DetectorType!=ORB" }, IgnoredWhenAll = new[] { "DetectorType!=ORB" }, ReasonCode = "PLANAR_MATCHING_ORB_PYRAMID_PARAMS_ONLY")]
[OperatorParameterRule("RoiX", DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiY", DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiWidth", RequiredWhenAll = new[] { "UseRoi==true" }, DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiHeight", RequiredWhenAll = new[] { "UseRoi==true" }, DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("ScaleRange", DisabledWhenAll = new[] { "EnableMultiScale==false" }, HiddenWhenAll = new[] { "EnableMultiScale==false" }, IgnoredWhenAll = new[] { "EnableMultiScale==false" }, ReasonCode = "PLANAR_MATCHING_MULTISCALE_PARAMS_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("EnableEarlyExit", DisabledWhenAll = new[] { "EnableMultiScale==false" }, HiddenWhenAll = new[] { "EnableMultiScale==false" }, IgnoredWhenAll = new[] { "EnableMultiScale==false" }, ReasonCode = "PLANAR_MATCHING_MULTISCALE_PARAMS_ONLY_WHEN_ENABLED")]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像（支持 8U/16U/32F 的 1/3/4 通道输入），可配合 UseRoi 限定局部搜索区域。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像（支持 8U/16U/32F 的 1/3/4 通道输入）；连接后优先于 TemplatePath 参数实时提取模板局部特征。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了平面目标透视投影四边形、中心点以及匹配分数、内点比与耗时叠加文本的 8 位 BGR 可视化图像。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "单应性几何校验通过且综合得分达到 ScoreThreshold 时为 true，否则为 false。")]
[OutputPort("Score", "Score", PortDataType.Float, Description = "融合特征匹配质量与单应性几何校验的综合匹配得分（范围 0~1）。")]
[OutputPort("MatchCount", "匹配数量", PortDataType.Integer, Description = "检出的有效平面目标数量（匹配成功时为 1，失败时为 0）。")]
[OutputPort("Method", "Method", PortDataType.String, Description = "实际执行的特征单应性方法标识字符串（如 FeatureHomography:ORB）。")]
[OutputPort("FailureReason", "失败原因", PortDataType.String, Description = "平面匹配未通过时的顶层失败原因诊断说明，匹配成功时为空字符串。")]
[OutputPort("CandidateScore", "候选特征得分", PortDataType.Float, Description = "单应性几何校验前基于特征匹配数量与描述子距离计算的初筛候选分数（0~1）。")]
[OutputPort("InlierCount", "内点数量", PortDataType.Integer, Description = "RANSAC 单应性矩阵拟合后满足重投影误差阈值的有效内点匹配对数。")]
[OutputPort("InlierRatio", "内点比例", PortDataType.Float, Description = "单应性拟合内点数占通过比值测试候选匹配对总数的比例（0~1）。")]
[OutputPort("MeanReprojectionError", "平均重投影误差", PortDataType.Float, Description = "所有单应性内点投影坐标与实际特征点之间的平均重投影距离误差（单位：px）。")]
[OutputPort("MaxReprojectionError", "最大重投影误差", PortDataType.Float, Description = "单应性内点集合中的最大单点重投影距离误差（单位：px）。")]
[OutputPort("AreaRatio", "投影面积比", PortDataType.Float, Description = "投影四边形面积与模板原始面积的比值，用于监控异常透视压缩或膨胀。")]
[OutputPort("CornersInsideCount", "视场内角点数", PortDataType.Integer, Description = "模板四角投影后位于搜索图像有效边界内的角点数量（0~4）。")]
[OutputPort("ProjectedCenterInside", "投影中心在视场内", PortDataType.Boolean, Description = "模板中心经单应性矩阵投影后是否落在搜索图像边界内。")]
[OutputPort("HomographyFailureReason", "单应性失败原因", PortDataType.String, Description = "单应性矩阵估计或凸性/面积/重投影校验失败的具体原因，通过时为空字符串。")]
[OutputPort("VerificationPassed", "几何校验通过", PortDataType.Boolean, Description = "RANSAC 单应性矩阵及其内点数、内点率与投影几何合法性校验是否全部通过。")]
[OutputPort("MatchResult", "匹配结果详情", PortDataType.Any, Description = "聚合了中心坐标、角点、单应矩阵、评分及各项特征与内点统计字段的结构化字典。")]
[OutputPort("Homography", "单应性矩阵", PortDataType.Any, Description = "从模板平面映射到场景图像全局坐标系的 3x3 单应性变换矩阵（double[3][3]）。")]
[OutputPort("Corners", "投影角点", PortDataType.PointList, Description = "模板四个角点映射至场景图像全局坐标系的像素坐标列表（4 个 Position 点）。")]
[OperatorParam("TemplatePath", "Template Image Path", "file", DefaultValue = "", Description = "离线模板图像文件路径；未连接 Template 端口时加载并支持最多 20 项引用计数 LRU 特征缓存。")]
[OperatorParam("DetectorType", "Feature Detector", "enum", DefaultValue = "ORB", Options = new[] { "ORB|ORB特征", "AKAZE|AKAZE特征", "BRISK|BRISK特征" }, Description = "局部二进制特征检测与描述子算法类型：ORB 速度最快，AKAZE/BRISK 对模糊与尺度更稳健。")]
[OperatorParam("MaxFeatures", "Max Features", "int", DefaultValue = 1000, Min = 100, Max = 5000, Description = "从模板与搜索图像中提取并保留的最大局部特征点数量上限（100~5000）。")]
[OperatorParam("ScaleFactor", "Scale Factor", "double", DefaultValue = 1.2, Min = 1.01, Max = 2.0, Description = "ORB 检测器内部图像金字塔相邻层之间的尺度缩放倍率（1.01~2.0，仅在 ORB 模式下生效）。")]
[OperatorParam("NLevels", "Pyramid Levels", "int", DefaultValue = 8, Min = 1, Max = 16, Description = "ORB 检测器构建的多尺度图像金字塔层数（1~16 层，仅在 ORB 模式下生效）。")]
[OperatorParam("MatchRatio", "Match Ratio (Lowe's)", "double", DefaultValue = 0.75, Min = 0.5, Max = 0.95, Description = "Lowe 最近邻与次近邻描述子距离比值阈值（0.5~0.95），越小过滤越严格。")]
[OperatorParam("RansacThreshold", "RANSAC Threshold (px)", "double", DefaultValue = 3.0, Min = 0.5, Max = 10.0, Description = "RANSAC 估计单应性矩阵时判定匹配对为内点的最大重投影误差阈值（0.5~10.0 px）。")]
[OperatorParam("MinMatchCount", "Min Match Count", "int", DefaultValue = 10, Min = 4, Max = 100, Description = "进入单应性矩阵拟合所需的最小有效特征匹配对数量阈值（4~100）。")]
[OperatorParam("MinInliers", "Min Inliers", "int", DefaultValue = 8, Min = 4, Max = 100, Description = "单应性几何校验通过所需的最小 RANSAC 内点绝对数量阈值（4~100）。")]
[OperatorParam("MinInlierRatio", "Min Inlier Ratio", "double", DefaultValue = 0.25, Min = 0.1, Max = 1.0, Description = "单应性几何校验通过所需的最小内点占比阈值（0.1~1.0）。")]
[OperatorParam("ScoreThreshold", "Score Threshold", "double", DefaultValue = 0.5, Min = 0.0, Max = 1.0, Description = "判定平面匹配最终成功（IsMatch=true）的最低综合匹配分数阈值（0.0~1.0）。")]
[OperatorParam("AllowCenterOnlyProjection", "Allow Center-Only Projection", "bool", DefaultValue = false, Description = "目标部分超出视野边界时，是否允许仅要求投影中心位于图像内即放行边界校验。")]
[OperatorParam("UseRoi", "Use ROI", "bool", DefaultValue = false, Description = "是否仅在指定矩形 ROI 内提取场景特征并执行匹配，匹配角点会自动折算回原图全局坐标。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = -100000, Max = 100000, Description = "启用 UseRoi 时，搜索区域左上角在原图中的 X 像素坐标（单位：px）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = -100000, Max = 100000, Description = "启用 UseRoi 时，搜索区域左上角在原图中的 Y 像素坐标（单位：px）。")]
[OperatorParam("RoiWidth", "ROI Width", "int", DefaultValue = 0, Min = 0, Max = 100000, Description = "启用 UseRoi 时搜索区域的像素宽度（单位：px，启用 ROI 时必须大于 0）。")]
[OperatorParam("RoiHeight", "ROI Height", "int", DefaultValue = 0, Min = 0, Max = 100000, Description = "启用 UseRoi 时搜索区域的像素高度（单位：px，启用 ROI 时必须大于 0）。")]
[OperatorParam("EnableMultiScale", "Enable Multi-Scale", "bool", DefaultValue = true, Description = "是否在 [1-ScaleRange, 1+ScaleRange] 区间构建多组缩放搜索图以增强大尺度变化鲁棒性。")]
[OperatorParam("ScaleRange", "Scale Range (±)", "double", DefaultValue = 0.2, Min = 0.0, Max = 1.0, Description = "启用多尺度搜索时相对于原始尺寸的对称缩放浮动比例范围（0.0~1.0，例如 0.2 表示 ±20%）。")]
[OperatorParam("EnableEarlyExit", "Enable Early Exit", "bool", DefaultValue = false, Description = "多尺度遍历中一旦某个候选尺度通过几何校验且达到 ScoreThreshold，是否立即提前结束搜索。")]
public class PlanarMatchingOperator : OperatorBase, IDisposable
{
    private const int TemplateCacheCapacity = 20;

    private readonly RefCountedResourceCache<string, CachedTemplateFeatures> _templateCache = new(
        defaultCapacity: TemplateCacheCapacity,
        disposeResource: static entry => entry.Dispose(),
        comparer: StringComparer.Ordinal);
    private int _disposed;

    internal int CachedTemplateCount => _templateCache.Count;
    internal int RetiredCacheEntryCount => _templateCache.RetiredCount;

    public override OperatorType OperatorType => OperatorType.PlanarMatching;

    public PlanarMatchingOperator(ILogger<PlanarMatchingOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (!PlanarMatchingCore.TryParseParameters(@operator, out var parameters, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));

        var searchImage = imageWrapper.GetMat();
        if (searchImage.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));

        if (!PlanarMatchingCore.TryResolveSearchRoi(
                parameters.UseRoi, parameters.RoiX, parameters.RoiY, parameters.RoiWidth, parameters.RoiHeight,
                searchImage.Width, searchImage.Height, out var resolvedRoi, out var roiError))
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));

        var roi = new Rect(resolvedRoi.X, resolvedRoi.Y, resolvedRoi.Width, resolvedRoi.Height);
        var isSubRoi = roi.X != 0 || roi.Y != 0 || roi.Width != searchImage.Width || roi.Height != searchImage.Height;
        var searchRoi = isSubRoi ? new Mat(searchImage, roi) : searchImage;
        TemplateFeaturesLease? templateLease = null;

        try
        {
            if (TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null)
            {
                var templateMat = templateWrapper.GetMat();
                if (!templateMat.Empty())
                {
                    var extracted = ExtractFeatures(templateMat, parameters.DetectorType, parameters.MaxFeatures, parameters.ScaleFactor, parameters.NLevels);
                    if (extracted != null)
                        templateLease = new TemplateFeaturesLease(null, extracted);
                }
            }
            else if (!string.IsNullOrWhiteSpace(parameters.TemplatePath))
            {
                templateLease = TryAcquireOrLoadTemplateFeatures(parameters);
            }

            var detectorDiagnostics = PlanarMatchingCore.CreateDetectorDiagnostics(parameters.DetectorType);
            var templateFeatures = templateLease?.Features;
            if (templateFeatures == null || templateFeatures.KeyPoints.Length < parameters.MinMatchCount)
            {
                return Task.FromResult(CreateFailureOutput(
                    searchImage, $"FeatureHomography:{parameters.DetectorType}",
                    "Template features not available or insufficient.", detectorDiagnostics));
            }

            var scales = PlanarMatchingCore.BuildScaleCandidates(parameters.EnableMultiScale, parameters.ScaleRange);
            MatchResult? bestMatch = null;

            foreach (var scale in scales)
            {
                cancellationToken.ThrowIfCancellationRequested();

                MatchResult? match;
                if (Math.Abs(scale - 1.0) <= 1e-9)
                {
                    match = PerformMatching(searchRoi, searchRoi.Size(), unscalePoints: false, templateFeatures, parameters);
                }
                else
                {
                    if (!PlanarMatchingCore.TryComputeScaledDimensions(searchRoi.Width, searchRoi.Height, scale, out var scaledW, out var scaledH) ||
                        (scaledW == searchRoi.Width && scaledH == searchRoi.Height))
                        continue;

                    using var scaledImage = new Mat();
                    Cv2.Resize(searchRoi, scaledImage, new Size(scaledW, scaledH), 0, 0, InterpolationFlags.Linear);
                    match = PerformMatching(scaledImage, searchRoi.Size(), unscalePoints: true, templateFeatures, parameters);
                }

                if (match == null) continue;

                if (bestMatch == null || PlanarMatchingCore.CompareMatchCandidates(match.RankingKey, bestMatch.RankingKey) > 0)
                    bestMatch = match;

                if (parameters.EnableEarlyExit && bestMatch.VerificationPassed && bestMatch.Score >= parameters.ScoreThreshold)
                    break;
            }

            stopwatch.Stop();
            var processingTime = stopwatch.ElapsedMilliseconds;

            if (bestMatch != null && isSubRoi)
            {
                bestMatch.ApplyGlobalRoiTransform(
                    roi.X, roi.Y, templateFeatures.ImageWidth, templateFeatures.ImageHeight,
                    searchImage.Width, searchImage.Height);
            }

            if (bestMatch != null && bestMatch.VerificationPassed && bestMatch.Score >= parameters.ScoreThreshold)
                return Task.FromResult(CreateSuccessOutput(searchImage, bestMatch, processingTime, detectorDiagnostics));

            var failureReason = PlanarMatchingCore.ResolveTopLevelFailureReason(
                bestMatch?.VerificationPassed ?? false,
                bestMatch?.Score ?? 0.0,
                parameters.ScoreThreshold,
                bestMatch?.FailureReason);
            return Task.FromResult(CreateDetailedFailureOutput(
                searchImage, failureReason, bestMatch, templateFeatures.KeyPoints.Length, processingTime, detectorDiagnostics));
        }
        finally
        {
            templateLease?.Dispose();
            if (isSubRoi) searchRoi.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => PlanarMatchingCore.ValidateParameters(@operator);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _templateCache.Dispose();
        GC.SuppressFinalize(this);
    }

    private MatchResult? PerformMatching(
        Mat featureImage, Size roiSize, bool unscalePoints,
        CachedTemplateFeatures templateFeatures, PlanarMatchingParameters parameters)
    {
        var method = $"FeatureHomography:{parameters.DetectorType}";
        using var searchFeatures = ExtractFeatures(
            featureImage, parameters.DetectorType, parameters.MaxFeatures, parameters.ScaleFactor, parameters.NLevels);
        if (searchFeatures == null || searchFeatures.KeyPoints.Length < parameters.MinMatchCount)
        {
            return new MatchResult
            {
                Method = method,
                FailureReason = "Insufficient features in search image.",
                TemplateFeatures = templateFeatures.KeyPoints.Length,
                SearchFeatures = searchFeatures?.KeyPoints.Length ?? 0
            };
        }

        var matches = MatchFeatures(templateFeatures.Descriptors, searchFeatures.Descriptors, parameters.DetectorType, parameters.MatchRatio);
        var candidateScore = CalculateCandidateScore(
            matches, parameters.DetectorType, templateFeatures.KeyPoints.Length,
            searchFeatures.KeyPoints.Length, templateFeatures.Descriptors, searchFeatures.Descriptors);
        if (matches.Count < parameters.MinMatchCount)
        {
            return new MatchResult
            {
                Method = method,
                FeatureMatchCount = matches.Count,
                CandidateScore = candidateScore,
                Score = candidateScore,
                FailureReason = $"Insufficient feature matches ({matches.Count} < {parameters.MinMatchCount}).",
                TemplateFeatures = templateFeatures.KeyPoints.Length,
                SearchFeatures = searchFeatures.KeyPoints.Length
            };
        }

        var templatePoints = new Point2f[matches.Count];
        var searchPoints = new Point2f[matches.Count];
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            templatePoints[i] = templateFeatures.KeyPoints[match.QueryIdx].Pt;
            var searchPt = searchFeatures.KeyPoints[match.TrainIdx].Pt;
            if (unscalePoints)
            {
                var (ux, uy) = PlanarMatchingCore.UnscalePointFromResized(
                    searchPt.X, searchPt.Y, roiSize.Width, roiSize.Height, featureImage.Width, featureImage.Height);
                searchPoints[i] = new Point2f((float)ux, (float)uy);
            }
            else
            {
                searchPoints[i] = searchPt;
            }
        }

        var verified = HomographyVerificationHelper.TryEstimateAndVerify(
            templatePoints, searchPoints,
            new Size(templateFeatures.ImageWidth, templateFeatures.ImageHeight), roiSize,
            parameters.RansacThreshold, parameters.MinMatchCount, parameters.MinInliers,
            parameters.MinInlierRatio, parameters.AllowCenterOnlyProjection,
            out var homographyMat, out var rawCorners, out var verificationMetrics);

        double[][] homographyMatrix;
        using (homographyMat)
            homographyMatrix = homographyMat != null ? SerializeHomography(homographyMat) : Array.Empty<double[]>();

        var verificationScore = HomographyVerificationHelper.ComputeVerificationScore(verificationMetrics, parameters.RansacThreshold);
        var finalScore = PlanarMatchingCore.CombineMatchScore(candidateScore, verificationScore);
        var corners = rawCorners.Select(static point => new Position(point.X, point.Y)).ToArray();
        var center = PlanarMatchingCore.TryProjectPoint(
                homographyMatrix,
                templateFeatures.ImageWidth / 2.0,
                templateFeatures.ImageHeight / 2.0,
                out var projectedCenter)
            ? projectedCenter
            : (corners.Length == 4
                ? new Position(corners.Average(static point => point.X), corners.Average(static point => point.Y))
                : new Position(0, 0));

        return new MatchResult
        {
            Method = method,
            Homography = homographyMatrix,
            Corners = corners,
            Center = center,
            VerificationPassed = verified,
            MatchCount = verified ? 1 : 0,
            FeatureMatchCount = matches.Count,
            InlierCount = verificationMetrics.InlierCount,
            InlierRatio = verificationMetrics.InlierRatio,
            CandidateScore = candidateScore,
            VerificationScore = verificationScore,
            Score = finalScore,
            MeanReprojectionError = verificationMetrics.MeanReprojectionError,
            MaxReprojectionError = verificationMetrics.MaxReprojectionError,
            AreaRatio = verificationMetrics.AreaRatio,
            CornersInsideCount = verificationMetrics.CornersInsideCount,
            ProjectedCenterInside = verificationMetrics.ProjectedCenterInside,
            FailureReason = verificationMetrics.FailureReason,
            TemplateFeatures = templateFeatures.KeyPoints.Length,
            SearchFeatures = searchFeatures.KeyPoints.Length
        };
    }

    private static double CalculateCandidateScore(
        IReadOnlyCollection<DMatch> matches, string detectorType, int templateFeatureCount,
        int searchFeatureCount, Mat templateDescriptors, Mat searchDescriptors) =>
        matches.Count == 0
            ? 0.0
            : PlanarMatchingCore.CalculateCandidateScore(
                matches.Count, matches.Average(static match => match.Distance), detectorType,
                templateFeatureCount, searchFeatureCount,
                GetDescriptorWidthInBytes(templateDescriptors), GetDescriptorWidthInBytes(searchDescriptors));

    private static double GetDescriptorDistanceNormalizer(string detectorType, Mat templateDescriptors, Mat searchDescriptors) =>
        PlanarMatchingCore.GetDescriptorDistanceNormalizer(
            detectorType, GetDescriptorWidthInBytes(templateDescriptors), GetDescriptorWidthInBytes(searchDescriptors));

    private static int GetDescriptorWidthInBytes(Mat descriptors) =>
        descriptors.Empty() ? 0 : (int)(descriptors.Cols * descriptors.ElemSize());

    private CachedTemplateFeatures? ExtractFeatures(
        Mat image, string detectorType, int maxFeatures, double scaleFactor, int nLevels)
    {
        try
        {
            if (image.Empty() || image.Depth() is not (MatType.CV_8U or MatType.CV_16U or MatType.CV_32F))
                return null;

            using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(image);
            using var gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);

            KeyPoint[] keypoints;
            var descriptors = new Mat();
            try
            {
                switch (detectorType)
                {
                    case "AKAZE":
                        using (var detector = AKAZE.Create())
                            detector.DetectAndCompute(gray8, null, out keypoints, descriptors);
                        break;
                    case "BRISK":
                        using (var detector = BRISK.Create())
                            detector.DetectAndCompute(gray8, null, out keypoints, descriptors);
                        break;
                    case "ORB":
                        using (var detector = ORB.Create(maxFeatures, (float)scaleFactor, nLevels))
                            detector.DetectAndCompute(gray8, null, out keypoints, descriptors);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(detectorType), detectorType, "Unsupported detector type.");
                }

                if (keypoints.Length == 0 || descriptors.Empty())
                {
                    descriptors.Dispose();
                    return null;
                }

                if (keypoints.Length > maxFeatures)
                {
                    var (filteredKeypoints, filteredDescriptors) = FilterTopFeatures(keypoints, descriptors, maxFeatures);
                    descriptors.Dispose();
                    keypoints = filteredKeypoints;
                    descriptors = filteredDescriptors;
                }

                return new CachedTemplateFeatures
                {
                    KeyPoints = keypoints,
                    Descriptors = descriptors,
                    ImageWidth = image.Width,
                    ImageHeight = image.Height
                };
            }
            catch
            {
                descriptors.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Feature extraction failed");
            return null;
        }
    }

    private static (KeyPoint[] KeyPoints, Mat Descriptors) FilterTopFeatures(KeyPoint[] keypoints, Mat descriptors, int maxFeatures)
    {
        var responses = new float[keypoints.Length];
        for (var i = 0; i < keypoints.Length; i++) responses[i] = keypoints[i].Response;

        var selectedIndices = PlanarMatchingCore.SelectTopFeatureIndices(responses, maxFeatures);
        var filteredKeypoints = new KeyPoint[selectedIndices.Length];
        var filteredDescriptors = new Mat(selectedIndices.Length, descriptors.Cols, descriptors.Type());
        try
        {
            for (var outputIndex = 0; outputIndex < selectedIndices.Length; outputIndex++)
            {
                var inputIndex = selectedIndices[outputIndex];
                filteredKeypoints[outputIndex] = keypoints[inputIndex];
                using var srcRow = descriptors.Row(inputIndex);
                using var dstRow = filteredDescriptors.Row(outputIndex);
                srcRow.CopyTo(dstRow);
            }
            return (filteredKeypoints, filteredDescriptors);
        }
        catch
        {
            filteredDescriptors.Dispose();
            throw;
        }
    }

    private List<DMatch> MatchFeatures(Mat templateDescriptors, Mat searchDescriptors, string detectorType, double matchRatio)
    {
        var matches = new List<DMatch>();
        if (templateDescriptors.Empty() || searchDescriptors.Empty())
            return matches;

        try
        {
            var normType = detectorType.ToUpperInvariant() is "ORB" or "BRISK" or "AKAZE" ? NormTypes.Hamming : NormTypes.L2;
            using var matcher = new BFMatcher(normType, crossCheck: false);
            var forward = matcher.KnnMatch(templateDescriptors, searchDescriptors, k: 2);
            var backward = matcher.KnnMatch(searchDescriptors, templateDescriptors, k: 2);

            var backwardBest = new Dictionary<int, int>();
            foreach (var candidate in backward)
            {
                if (candidate.Length >= 2 && candidate[0].Distance < matchRatio * candidate[1].Distance)
                    backwardBest[candidate[0].QueryIdx] = candidate[0].TrainIdx;
            }

            foreach (var candidate in forward)
            {
                if (candidate.Length >= 2 &&
                    candidate[0].Distance < matchRatio * candidate[1].Distance &&
                    backwardBest.TryGetValue(candidate[0].TrainIdx, out var reverseTemplateIndex) &&
                    reverseTemplateIndex == candidate[0].QueryIdx)
                {
                    matches.Add(candidate[0]);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Feature matching failed");
        }

        return matches
            .OrderBy(static match => match.Distance)
            .ThenBy(static match => match.QueryIdx)
            .ThenBy(static match => match.TrainIdx)
            .Take(300)
            .ToList();
    }

    private TemplateFeaturesLease? TryAcquireOrLoadTemplateFeatures(PlanarMatchingParameters parameters)
    {
        var templatePath = parameters.TemplatePath;
        if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
        {
            Logger.LogWarning("Template file not found: {Path}", templatePath);
            return null;
        }

        try
        {
            var fileBytes = File.ReadAllBytes(templatePath);
            if (fileBytes.Length == 0)
            {
                Logger.LogWarning("Template file is empty: {Path}", templatePath);
                return null;
            }

            var metadataKey = ResourceFingerprint.BuildFileMetadataKey(templatePath);
            var cacheKey = PlanarMatchingCore.BuildTemplateCacheKey(
                metadataKey, fileBytes, parameters.DetectorType,
                parameters.MaxFeatures, parameters.ScaleFactor, parameters.NLevels);

            if (_templateCache.TryAcquire(cacheKey, out var cachedLease))
            {
                Logger.LogDebug("Template cache hit: {CacheKey}", cacheKey);
                return new TemplateFeaturesLease(cachedLease, null);
            }

            var lease = _templateCache.GetOrAdd(cacheKey, _ =>
            {
                using var decoded = Cv2.ImDecode(fileBytes, ImreadModes.Unchanged);
                if (decoded.Empty() ||
                    !ImageInputRuntimeContractEvaluator.TryValidateResolvedMode(
                        OperatorType.PlanarMatching, PlanarMatchingImageContractProvider.TemplateContract,
                        decoded, "Default", out _))
                    throw new InvalidOperationException("__INVALID_TEMPLATE__");

                return ExtractFeatures(decoded, parameters.DetectorType, parameters.MaxFeatures, parameters.ScaleFactor, parameters.NLevels)
                    ?? throw new InvalidOperationException("__EMPTY_TEMPLATE_FEATURES__");
            });

            return new TemplateFeaturesLease(lease, null);
        }
        catch (ObjectDisposedException)
        {
            throw;
        }
        catch (InvalidOperationException ex) when (ex.Message is "__INVALID_TEMPLATE__" or "__EMPTY_TEMPLATE_FEATURES__")
        {
            Logger.LogWarning("Failed to load or extract template features: {Path}", templatePath);
            return null;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load template features from {Path}", templatePath);
            return null;
        }
    }

    private OperatorExecutionOutput CreateSuccessOutput(
        Mat image, MatchResult match, long processingTime, IReadOnlyDictionary<string, object> detectorDiagnostics)
    {
        var resultImage = CreateVisualizationBgrImage(image);
        try
        {
            var corners = match.Corners;
            if (corners.Length == 4)
            {
                for (var i = 0; i < 4; i++)
                    Cv2.Line(resultImage, ToSafeDrawPoint(corners[i]), ToSafeDrawPoint(corners[(i + 1) % 4]), new Scalar(0, 255, 0), 3);
            }

            Cv2.Circle(resultImage, ToSafeDrawPoint(match.Center), 5, new Scalar(0, 0, 255), -1);
            Cv2.PutText(resultImage, $"Score: {match.Score:F3}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
            Cv2.PutText(resultImage, $"Inliers: {match.InlierCount}/{match.FeatureMatchCount}", new Point(10, 60), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
            Cv2.PutText(resultImage, $"Time: {processingTime}ms", new Point(10, 90), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);

            var resultData = new Dictionary<string, object>
            {
                ["IsMatch"] = true,
                ["Score"] = match.Score,
                ["MatchCount"] = 1,
                ["Method"] = match.Method,
                ["FailureReason"] = string.Empty,
                ["CandidateScore"] = match.CandidateScore,
                ["VerificationScore"] = match.VerificationScore,
                ["InlierCount"] = match.InlierCount,
                ["InlierRatio"] = match.InlierRatio,
                ["VerificationPassed"] = true,
                ["FeatureMatchCount"] = match.FeatureMatchCount,
                ["TemplateFeatures"] = match.TemplateFeatures,
                ["SearchFeatures"] = match.SearchFeatures,
                ["MeanReprojectionError"] = match.MeanReprojectionError,
                ["MaxReprojectionError"] = match.MaxReprojectionError,
                ["AreaRatio"] = match.AreaRatio,
                ["CornersInsideCount"] = match.CornersInsideCount,
                ["ProjectedCenterInside"] = match.ProjectedCenterInside,
                ["HomographyFailureReason"] = string.Empty,
                ["ProcessingTimeMs"] = processingTime,
                ["Center"] = match.Center,
                ["Corners"] = corners.ToList(),
                ["Homography"] = match.Homography,
                ["DetectorParameterDiagnostics"] = new Dictionary<string, object>(detectorDiagnostics),
                ["MatchResult"] = BuildMatchResultPayload(match.Method, match.CandidateScore, match.VerificationScore, match.InlierCount, match.InlierRatio, true, string.Empty, detectorDiagnostics),
                ["Message"] = "Match successful"
            };
            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, resultData));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput CreateFailureOutput(
        Mat image, string method, string reason, IReadOnlyDictionary<string, object> detectorDiagnostics)
    {
        var resultImage = CreateVisualizationBgrImage(image);
        try
        {
            Cv2.PutText(resultImage, $"NG: {reason}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, new Dictionary<string, object>
            {
                ["IsMatch"] = false,
                ["Score"] = 0.0,
                ["MatchCount"] = 0,
                ["Method"] = method,
                ["FailureReason"] = reason,
                ["CandidateScore"] = 0.0,
                ["VerificationScore"] = 0.0,
                ["InlierCount"] = 0,
                ["InlierRatio"] = 0.0,
                ["VerificationPassed"] = false,
                ["FeatureMatchCount"] = 0,
                ["TemplateFeatures"] = 0,
                ["SearchFeatures"] = 0,
                ["MeanReprojectionError"] = 0.0,
                ["MaxReprojectionError"] = 0.0,
                ["AreaRatio"] = 0.0,
                ["CornersInsideCount"] = 0,
                ["ProjectedCenterInside"] = false,
                ["HomographyFailureReason"] = reason,
                ["Center"] = new Position(0, 0),
                ["Corners"] = new List<Position>(),
                ["Homography"] = Array.Empty<double[]>(),
                ["DetectorParameterDiagnostics"] = new Dictionary<string, object>(detectorDiagnostics),
                ["MatchResult"] = BuildMatchResultPayload(method, 0.0, 0.0, 0, 0.0, false, reason, detectorDiagnostics),
                ["Message"] = reason
            }));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput CreateDetailedFailureOutput(
        Mat image,
        string reason,
        MatchResult? match,
        int fallbackTemplateFeatureCount,
        long processingTime,
        IReadOnlyDictionary<string, object> detectorDiagnostics)
    {
        var resultImage = CreateVisualizationBgrImage(image);
        try
        {
            Cv2.PutText(resultImage, $"NG: {reason}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
            if (match != null)
            {
                Cv2.PutText(resultImage, $"Score: {match.Score:F3}", new Point(10, 60), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 1);
                Cv2.PutText(resultImage, $"Inliers: {match.InlierCount}/{match.FeatureMatchCount}", new Point(10, 85), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 1);
            }

            var method = match?.Method ?? "FeatureHomography";
            var verificationPassed = match?.VerificationPassed ?? false;
            var homographyFailureReason = verificationPassed
                ? string.Empty
                : !string.IsNullOrWhiteSpace(match?.FailureReason)
                    ? match.FailureReason
                    : reason;
            var resultData = new Dictionary<string, object>
            {
                ["IsMatch"] = false,
                ["Method"] = method,
                ["FailureReason"] = reason,
                ["ProcessingTimeMs"] = processingTime,
                ["MatchCount"] = 0,
                ["CandidateScore"] = match?.CandidateScore ?? 0.0,
                ["VerificationScore"] = match?.VerificationScore ?? 0.0,
                ["InlierCount"] = match?.InlierCount ?? 0,
                ["InlierRatio"] = match?.InlierRatio ?? 0.0,
                ["VerificationPassed"] = verificationPassed,
                ["FeatureMatchCount"] = match?.FeatureMatchCount ?? 0,
                ["TemplateFeatures"] = match?.TemplateFeatures ?? fallbackTemplateFeatureCount,
                ["SearchFeatures"] = match?.SearchFeatures ?? 0,
                ["Score"] = match?.Score ?? 0.0,
                ["MeanReprojectionError"] = match != null && double.IsFinite(match.MeanReprojectionError) ? match.MeanReprojectionError : 0.0,
                ["MaxReprojectionError"] = match != null && double.IsFinite(match.MaxReprojectionError) ? match.MaxReprojectionError : 0.0,
                ["AreaRatio"] = match?.AreaRatio ?? 0.0,
                ["CornersInsideCount"] = match?.CornersInsideCount ?? 0,
                ["ProjectedCenterInside"] = match?.ProjectedCenterInside ?? false,
                ["HomographyFailureReason"] = homographyFailureReason,
                ["Center"] = match?.Corners.Length == 4 ? match.Center : new Position(0, 0),
                ["Corners"] = match?.Corners.Length == 4 ? match.Corners.ToList() : new List<Position>(),
                ["Homography"] = match?.Corners.Length == 4 ? match.Homography : Array.Empty<double[]>(),
                ["DetectorParameterDiagnostics"] = new Dictionary<string, object>(detectorDiagnostics),
                ["MatchResult"] = BuildMatchResultPayload(
                    method,
                    match?.CandidateScore ?? 0.0,
                    match?.VerificationScore ?? 0.0,
                    match?.InlierCount ?? 0,
                    match?.InlierRatio ?? 0.0,
                    verificationPassed,
                    reason,
                    detectorDiagnostics),
                ["Message"] = reason
            };

            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, resultData));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private static Dictionary<string, object> BuildMatchResultPayload(
        string method, double candidateScore, double verificationScore, int inlierCount,
        double inlierRatio, bool verificationPassed, string failureReason,
        IReadOnlyDictionary<string, object> detectorDiagnostics) =>
        new()
        {
            ["Method"] = method,
            ["CandidateScore"] = candidateScore,
            ["VerificationScore"] = verificationScore,
            ["InlierCount"] = inlierCount,
            ["InlierRatio"] = inlierRatio,
            ["VerificationPassed"] = verificationPassed,
            ["FailureReason"] = failureReason,
            ["DetectorParameterDiagnostics"] = new Dictionary<string, object>(detectorDiagnostics)
        };

    private static Mat CreateVisualizationBgrImage(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
            return OperatorImageDepthHelper.EnsureBgrColor(src);
        if (src.Channels() == 1)
        {
            using var gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(src, out _, out _);
            return OperatorImageDepthHelper.EnsureBgrColor(gray8);
        }

        using var bgrHighDepth = OperatorImageDepthHelper.EnsureBgrColor(src);
        using var reshaped = bgrHighDepth.Reshape(1);
        Cv2.MinMaxLoc(reshaped, out double minVal, out double maxVal);
        var bgr8 = new Mat();
        try
        {
            if (double.IsFinite(minVal) && double.IsFinite(maxVal) && maxVal > minVal)
            {
                var scale = 255.0 / (maxVal - minVal);
                bgrHighDepth.ConvertTo(bgr8, MatType.CV_8UC3, scale, -minVal * scale);
            }
            else
            {
                bgrHighDepth.ConvertTo(bgr8, MatType.CV_8UC3, 0.0, 0.0);
            }
            return bgr8;
        }
        catch
        {
            bgr8.Dispose();
            throw;
        }
    }

    private static Point ToSafeDrawPoint(Position point) =>
        new(
            double.IsFinite(point.X) ? (int)Math.Clamp(Math.Truncate(point.X), -1_000_000, 1_000_000) : 0,
            double.IsFinite(point.Y) ? (int)Math.Clamp(Math.Truncate(point.Y), -1_000_000, 1_000_000) : 0);

    private static double[][] SerializeHomography(Mat homography)
    {
        if (homography.Empty()) return Array.Empty<double[]>();

        using var converted = new Mat();
        var source = homography.Type() == MatType.CV_64FC1 ? homography : converted;
        if (!ReferenceEquals(source, homography))
            homography.ConvertTo(converted, MatType.CV_64FC1);

        var matrix = new double[source.Rows][];
        for (var row = 0; row < source.Rows; row++)
        {
            matrix[row] = new double[source.Cols];
            for (var col = 0; col < source.Cols; col++)
                matrix[row][col] = source.Get<double>(row, col);
        }
        return matrix;
    }

    private sealed class CachedTemplateFeatures : IDisposable
    {
        public required KeyPoint[] KeyPoints { get; init; }
        public required Mat Descriptors { get; init; }
        public required int ImageWidth { get; init; }
        public required int ImageHeight { get; init; }
        public void Dispose() => Descriptors.Dispose();
    }

    private sealed class TemplateFeaturesLease(
        RefCountedResourceCache<string, CachedTemplateFeatures>.Lease? cacheLease,
        CachedTemplateFeatures? standaloneFeatures) : IDisposable
    {
        private RefCountedResourceCache<string, CachedTemplateFeatures>.Lease? _cacheLease = cacheLease;
        private CachedTemplateFeatures? _standaloneFeatures = standaloneFeatures;
        public CachedTemplateFeatures Features { get; } = cacheLease != null ? cacheLease.Resource : standaloneFeatures!;

        public void Dispose()
        {
            Interlocked.Exchange(ref _cacheLease, null)?.Dispose();
            Interlocked.Exchange(ref _standaloneFeatures, null)?.Dispose();
        }
    }

    private sealed class MatchResult
    {
        public string Method { get; init; } = "FeatureHomography:ORB";
        public string FailureReason { get; init; } = string.Empty;
        public double[][] Homography { get; set; } = Array.Empty<double[]>();
        public Position[] Corners { get; set; } = Array.Empty<Position>();
        public Position Center { get; set; } = new(0, 0);
        public bool VerificationPassed { get; init; }
        public int MatchCount { get; init; }
        public int FeatureMatchCount { get; init; }
        public int InlierCount { get; init; }
        public double InlierRatio { get; init; }
        public double CandidateScore { get; init; }
        public double VerificationScore { get; init; }
        public double Score { get; init; }
        public double MeanReprojectionError { get; init; }
        public double MaxReprojectionError { get; init; }
        public double AreaRatio { get; init; }
        public int CornersInsideCount { get; set; }
        public bool ProjectedCenterInside { get; set; }
        public int TemplateFeatures { get; init; }
        public int SearchFeatures { get; init; }

        public PlanarMatchRankingKey RankingKey => new(VerificationPassed, Score, VerificationScore, CandidateScore);

        public void ApplyGlobalRoiTransform(
            int roiX, int roiY, int templateWidth, int templateHeight, int globalImageWidth, int globalImageHeight)
        {
            if (roiX != 0 || roiY != 0)
            {
                if (Corners.Length > 0)
                {
                    Corners = Corners.Select(point => new Position(point.X + roiX, point.Y + roiY)).ToArray();
                    Center = new Position(Center.X + roiX, Center.Y + roiY);
                }
                Homography = PlanarMatchingCore.TranslateHomography(Homography, roiX, roiY);
            }

            if (Corners.Length == 4)
            {
                var projectedCenter = PlanarMatchingCore.TryProjectPoint(Homography, templateWidth / 2.0, templateHeight / 2.0, out var homographyCenter)
                    ? homographyCenter
                    : Center;
                Center = projectedCenter;
                (CornersInsideCount, ProjectedCenterInside) = PlanarMatchingCore.EvaluateGlobalProjectionBounds(
                    Corners, projectedCenter, globalImageWidth, globalImageHeight);
            }
        }
    }
}
