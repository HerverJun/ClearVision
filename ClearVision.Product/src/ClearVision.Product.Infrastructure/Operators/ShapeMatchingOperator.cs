// ShapeMatchingOperator.cs
// 形状匹配算子
// 对目标轮廓与模板轮廓进行匹配评分
// 作者：蘅芜君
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
    DisplayName = "旋转尺度模板匹配",
    Description = "支持灰度模板匹配与 Steger 稀疏梯度形状匹配（空间-姿态联合金字塔粗精搜索与亚像素/亚角度精修）。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "shape-match",
    Version = "1.3.0"
)]
[AlgorithmInfo(
    Name = "金字塔旋转尺度灰度与稀疏梯度形状匹配",
    CoreApi = "GrayTemplate: OpenCvSharp 仿射掩膜 MatchTemplate 金字塔搜索；SparseGradient: SparseGradientShapeEngine (单位梯度向量场 + 顶层 FFT TM_CCORR 粗搜 + 细层姿态邻域追踪与亚像素/亚角度精修)",
    ImplementationStrategy = "构建场景与模板多级金字塔并支持双引擎切换：GrayTemplate 模式在各层按旋转尺度步长执行掩膜感知灰度归一化相关并逐层收缩 ROI 与姿态邻域；SparseGradient 模式提取 Steger 风格稀疏边缘梯度点集（受 MaxModelPoints 约束），顶层经 OpenCV 相关快速初筛，细层在局部空间窗口与姿态邻域内追踪方向点积得分（支持 IgnorePolarity 忽略明暗对比度反转）并完成亚像素、亚角度细化与去重。",
    TimeComplexity = "GrayTemplate: O(sum_l(A_l * S_l * P_l))；SparseGradient: 顶层 O(A_top * S_top * W_top * H_top log(W_top * H_top)) + 细层 O(C * K * M)",
    TypicalLatency = "通常 5~45 ms（取决于图像分辨率、旋转尺度搜索空间及金字塔层数，SparseGradient 在大角度搜索下显著快于逐角度全图灰度模板）",
    SpaceComplexity = "O(W*H + M)，另加最多 8 个条目的引用计数离线模板图像缓存",
    SuitableUseCases = new[]
    {
        "存在显著平面旋转与均匀尺度缩放的刚性工件、标识或轮廓目标亚像素定位。",
        "局部光照波动、非线性对比度变化甚至明暗极性反转（启用 SparseGradient + IgnorePolarity）下的稳健形状定位。",
        "同视野多目标旋转尺度检出并输出带亚像素参考点、角度与尺度的 Matches 列表供下游 ROI 跟随。"
    },
    UnsuitableUseCases = new[]
    {
        "发生严重三维透视畸变或非均匀长宽比拉伸的目标（仅建模二维旋转与各向同性均匀缩放）。",
        "近似纯色或缺乏有效边缘梯度的低信号模板（算子会直接返回无匹配诊断结果）。"
    },
    KnownLimitations = new[]
    {
        "IgnorePolarity 与 MaxModelPoints 仅在 MatchMode 为 SparseGradient 时生效，在 GrayTemplate 模式下会被规则隐藏并忽略。",
        "小尺寸模板配置过高 NumLevels 时，SparseGradient 会自动跳过有效模型点不足 12 个的过小顶层以防漏检。",
        "多目标去重在 GrayTemplate 模式采用 IoU NMS，在 SparseGradient 模式采用尺度自适应中心距离与角度容差联合去重。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(SparseGradientShapeEngine))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorParameterRule("IgnorePolarity", DisabledWhenAll = new[] { "MatchMode!=SparseGradient" }, HiddenWhenAll = new[] { "MatchMode!=SparseGradient" }, IgnoredWhenAll = new[] { "MatchMode!=SparseGradient" }, ReasonCode = "SHAPE_MATCHING_SPARSE_GRADIENT_ONLY")]
[OperatorParameterRule("MaxModelPoints", DisabledWhenAll = new[] { "MatchMode!=SparseGradient" }, HiddenWhenAll = new[] { "MatchMode!=SparseGradient" }, IgnoredWhenAll = new[] { "MatchMode!=SparseGradient" }, ReasonCode = "SHAPE_MATCHING_SPARSE_GRADIENT_ONLY")]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持单通道灰度图或多通道彩色图。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像；连接后优先于 TemplatePath 参数构建旋转尺度匹配模型。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了检出目标旋转缩放边框、参考点标记及匹配分数/角度叠加文本的可视化图像。")]
[OutputPort("Matches", "匹配列表", PortDataType.Any, Description = "匹配目标字典列表，每项包含 X/Y、XSubpixel/YSubpixel、Angle、Scale、Score、CenterX/Y、ReferenceX/Y 及 Width/Height。")]
[OperatorParam("TemplatePath", "Template Path", "file", DefaultValue = "", Description = "离线模板图像文件路径；未连接 Template 端口时按文件元数据指纹加载并缓存（上限 8 项）。")]
[OperatorParam("MinScore", "Min Score", "double", DefaultValue = 0.7, Min = 0.1, Max = 1.0, Description = "判定目标匹配有效的最低相似度得分阈值（0.1~1.0）。")]
[OperatorParam("MaxMatches", "Max Matches", "int", DefaultValue = 1, Min = 1, Max = 50, Description = "经去重后单帧最多输出的有效匹配目标数量上限（1~50）。")]
[OperatorParam("AngleStart", "Angle Start", "double", DefaultValue = -30.0, Min = -180.0, Max = 180.0, Description = "旋转搜索区间的起始角度（单位：°，范围 -180~180）。")]
[OperatorParam("AngleExtent", "Angle Extent", "double", DefaultValue = 60.0, Min = 0.0, Max = 360.0, Description = "从 AngleStart 正向延伸的旋转搜索总角度跨度（单位：°，0~360，终点为 AngleStart+AngleExtent）。")]
[OperatorParam("AngleStep", "Angle Step", "double", DefaultValue = 1.0, Min = 0.1, Max = 10.0, Description = "最细金字塔层级上的角度采样步长（单位：°，0.1~10.0），粗层按层级自动放大步长。")]
[OperatorParam("ScaleMin", "Scale Min", "double", DefaultValue = 1.0, Min = 0.2, Max = 3.0, Description = "均匀尺度搜索区间的最小缩放倍率下限（0.2~3.0，1.0 表示原始模板大小）。")]
[OperatorParam("ScaleMax", "Scale Max", "double", DefaultValue = 1.0, Min = 0.2, Max = 3.0, Description = "均匀尺度搜索区间的最大缩放倍率上限（0.2~3.0，须不小于 ScaleMin）。")]
[OperatorParam("ScaleStep", "Scale Step", "double", DefaultValue = 0.1, Min = 0.01, Max = 1.0, Description = "最细金字塔层级上的尺度采样步长（0.01~1.0）；当 ScaleMin 等于 ScaleMax 时仅搜索单一尺度。")]
[OperatorParam("NumLevels", "Pyramid Levels", "int", DefaultValue = 3, Min = 1, Max = 6, Description = "空间与姿态由粗到精搜索构建的图像金字塔最大层数（1~6 层）。")]
[OperatorParam("OriginMode", "Origin Mode", "enum", DefaultValue = "Center", Options = new[] { "Center|中心", "TopLeft|左上角", "Custom|自定义" }, Description = "输出 ReferenceX/ReferenceY 与 Position 在模板坐标系中的参考原点基准模式。")]
[OperatorParam("OriginX", "Origin X", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 X 像素坐标（单位：px）。")]
[OperatorParam("OriginY", "Origin Y", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 Y 像素坐标（单位：px）。")]
[OperatorParam("MatchMode", "Match Mode", "enum", DefaultValue = "GrayTemplate", Options = new[] { "GrayTemplate|灰度模板匹配", "SparseGradient|稀疏梯度形状匹配(Steger)" }, Description = "匹配算法引擎：GrayTemplate 为灰度归一化相关金字塔搜索，SparseGradient 为稀疏边缘梯度点集形状匹配。")]
[OperatorParam("IgnorePolarity", "Ignore Polarity", "bool", DefaultValue = false, Description = "仅 SparseGradient 模式生效：是否忽略边缘明暗对比极性反转（使用梯度点积绝对值或平方度量）。")]
[OperatorParam("MaxModelPoints", "Max Model Points", "int", DefaultValue = 260, Min = 40, Max = 2000, Description = "仅 SparseGradient 模式生效：最细层模板最多提取的稀疏边缘梯度模型点数量上限（40~2000）。")]
public class ShapeMatchingOperator : OperatorBase, IDisposable
{
    private const int MaxTemplateCacheEntries = 8;
    private readonly RefCountedResourceCache<string, Mat> _templateCache = new(
        defaultCapacity: MaxTemplateCacheEntries,
        disposeResource: static mat => mat.Dispose(),
        comparer: StringComparer.Ordinal);

    internal int CachedTemplateCount => _templateCache.Count;
    public override OperatorType OperatorType => OperatorType.ShapeMatching;

    public ShapeMatchingOperator(ILogger<ShapeMatchingOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("Search image is required.");
        }

        var templatePath = GetStringParam(@operator, "TemplatePath", "");
        var minScore = GetDoubleParam(@operator, "MinScore", 0.7, min: 0.1, max: 1.0);
        var maxMatches = GetIntParam(@operator, "MaxMatches", 1, min: 1, max: 50);
        var angleStart = GetDoubleParam(@operator, "AngleStart", -30.0, min: -180.0, max: 180.0);
        var angleExtent = GetDoubleParam(@operator, "AngleExtent", 60.0, min: 0.0, max: 360.0);
        var angleStep = GetDoubleParam(@operator, "AngleStep", 1.0, min: 0.1, max: 10.0);
        var scaleMin = GetDoubleParam(@operator, "ScaleMin", 1.0, min: 0.2, max: 3.0);
        var scaleMax = GetDoubleParam(@operator, "ScaleMax", 1.0, min: 0.2, max: 3.0);
        var scaleStep = GetDoubleParam(@operator, "ScaleStep", 0.1, min: 0.01, max: 1.0);
        var numLevels = GetIntParam(@operator, "NumLevels", 3, min: 1, max: 6);
        var matchMode = GetStringParam(@operator, "MatchMode", "GrayTemplate");
        var ignorePolarity = GetBoolParam(@operator, "IgnorePolarity", false);
        var maxModelPoints = GetIntParam(@operator, "MaxModelPoints", 260, min: 40, max: 2000);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return OperatorExecutionOutput.Failure("Search image is invalid.");
        }

        Mat? templateMat = null;
        RefCountedResourceCache<string, Mat>.Lease? templateLease = null;

        if (TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null)
        {
            templateMat = templateWrapper.GetMat();
        }
        else if (!string.IsNullOrWhiteSpace(templatePath) && File.Exists(templatePath))
        {
            var templateKey = ResourceFingerprint.BuildFileMetadataKey(templatePath);
            try
            {
                templateLease = _templateCache.GetOrAdd(templateKey, _ =>
                {
                    var loaded = Cv2.ImRead(templatePath, ImreadModes.Color);
                    if (loaded.Empty())
                    {
                        loaded.Dispose();
                        throw new InvalidOperationException("__EMPTY_TEMPLATE__");
                    }

                    return loaded;
                });
                templateMat = templateLease.Resource;
            }
            catch (InvalidOperationException ex) when (ex.Message == "__EMPTY_TEMPLATE__")
            {
                templateMat = null;
            }
        }

        if (templateMat == null || templateMat.Empty())
        {
            templateLease?.Dispose();
            return OperatorExecutionOutput.Failure("Template image is required (Template input or TemplatePath).");
        }

        try
        {
            return await RunCpuBoundWork(() =>
            {
                using var srcGray = ToGray(src);
                using var tmplGray = ToGray(templateMat);
                var origin = ResolveReferenceOrigin(@operator, tmplGray.Size());

                if (!HasSufficientSignal(tmplGray))
                {
                    return CreateNoMatchOutput(src, "Template contains insufficient texture for stable matching.");
                }

                var (srcPyramid, tmplPyramid) = BuildPyramids(srcGray, tmplGray, numLevels);
                try
                {
                    var levelsUsed = srcPyramid.Count;
                    if (levelsUsed == 0)
                    {
                        return OperatorExecutionOutput.Failure("Pyramid construction failed.");
                    }

                    var angleEnd = angleStart + angleExtent;
                    var isSparseGradient = string.Equals(matchMode.Trim(), "SparseGradient", StringComparison.OrdinalIgnoreCase);

                    List<MatchResult> finalMatches;
                    var modelPointCount = 0;
                    var effectiveLevelsUsed = levelsUsed;

                    if (isSparseGradient)
                    {
                        (finalMatches, modelPointCount, effectiveLevelsUsed) = ExecuteSparseGradientMatching(
                            srcPyramid,
                            tmplPyramid,
                            minScore,
                            maxMatches,
                            angleStart,
                            angleEnd,
                            angleStep,
                            scaleMin,
                            scaleMax,
                            scaleStep,
                            origin,
                            ignorePolarity,
                            maxModelPoints,
                            cancellationToken);
                    }
                    else
                    {
                        var currentAngles = BuildAngleRange(
                            angleStart,
                            angleEnd,
                            ComputeLevelAngleStep(angleStep, levelsUsed - 1));
                        var currentScales = BuildScaleRange(
                            scaleMin,
                            scaleMax,
                            ComputeLevelScaleStep(scaleStep, levelsUsed - 1));

                        List<MatchResult> levelMatches = new();
                        var candidateLimit = Math.Max(maxMatches * 5, 20);
                        Rect? levelSearchRoi = null;

                        for (var level = levelsUsed - 1; level >= 0; level--)
                        {
                            var levelSrc = srcPyramid[level];
                            var levelTmpl = tmplPyramid[level];
                            var levelMinScore = level > 0 ? Math.Max(0.35, minScore * 0.72) : minScore;

                            if (levelSearchRoi.HasValue)
                            {
                                var roiRect = levelSearchRoi.Value;
                                using var croppedSrc = new Mat(levelSrc, roiRect);
                                var roiMatches = MatchByTransforms(croppedSrc, levelTmpl, currentAngles, currentScales, levelMinScore, candidateLimit, origin, cancellationToken);
                                levelMatches = OffsetMatches(roiMatches, roiRect.X, roiRect.Y);
                            }
                            else
                            {
                                levelMatches = MatchByTransforms(levelSrc, levelTmpl, currentAngles, currentScales, levelMinScore, candidateLimit, origin, cancellationToken);
                            }

                            if (level == 0)
                            {
                                break;
                            }

                            var nextStep = ComputeLevelAngleStep(angleStep, level - 1);
                            currentAngles = BuildRefinedAngles(levelMatches, angleStart, angleEnd, nextStep);
                            if (currentAngles.Count == 0)
                            {
                                currentAngles = BuildAngleRange(angleStart, angleEnd, nextStep);
                            }

                            var nextScaleStep = ComputeLevelScaleStep(scaleStep, level - 1);
                            currentScales = BuildRefinedScales(levelMatches, scaleMin, scaleMax, nextScaleStep);
                            if (currentScales.Count == 0)
                            {
                                currentScales = BuildScaleRange(scaleMin, scaleMax, nextScaleStep);
                            }

                            levelSearchRoi = BuildNextLevelSearchRoi(
                                levelMatches,
                                srcPyramid[level - 1].Size(),
                                tmplPyramid[level - 1].Size(),
                                scaleMax,
                                maxMatches);
                        }

                        finalMatches = NonMaximumSuppression(levelMatches, 0.5f)
                            .Take(maxMatches)
                            .ToList();
                    }

                    var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
                    foreach (var match in finalMatches)
                    {
                        DrawMatchResult(resultImage, match);
                    }

                    var matchResults = finalMatches.Select(m => new Dictionary<string, object>
                    {
                        { "X", m.X },
                        { "Y", m.Y },
                        { "XSubpixel", m.SubpixelX },
                        { "YSubpixel", m.SubpixelY },
                        { "Angle", m.Angle },
                        { "Scale", m.Scale },
                        { "Score", m.Score },
                        { "CenterX", m.SubpixelX + m.CenterOffsetX },
                        { "CenterY", m.SubpixelY + m.CenterOffsetY },
                        { "ReferenceX", m.SubpixelX + m.ReferenceOffsetX },
                        { "ReferenceY", m.SubpixelY + m.ReferenceOffsetY },
                        { "Width", m.Width },
                        { "Height", m.Height }
                    }).ToList();

                    var additionalData = new Dictionary<string, object>
                    {
                        { "IsMatch", matchResults.Count > 0 },
                        { "Score", matchResults.Count > 0 ? finalMatches[0].Score : 0.0 },
                        { "Method", isSparseGradient ? "SparseGradientShapeMatch" : "RotationScaleTemplateSearch" },
                        { "MatchMode", isSparseGradient ? "SparseGradient" : "GrayTemplate" },
                        { "MaskAwareTransforms", !isSparseGradient },
                        { "IgnorePolarity", isSparseGradient && ignorePolarity },
                        { "ModelPointCount", modelPointCount },
                        { "FailureReason", string.Empty },
                        { "Matches", matchResults },
                        { "MatchCount", matchResults.Count },
                        { "NumLevelsUsed", effectiveLevelsUsed },
                        { "OriginMode", GetStringParam(@operator, "OriginMode", "Center") }
                    };

                    if (matchResults.Count > 0)
                    {
                        additionalData["Position"] = new Position(
                            Convert.ToDouble(matchResults[0]["ReferenceX"]),
                            Convert.ToDouble(matchResults[0]["ReferenceY"]));
                    }

                    if (matchResults.Count == 0)
                    {
                        additionalData["FailureReason"] = "No rotation-scale template match satisfied the score threshold.";
                    }

                    return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData));
                }
                finally
                {
                    foreach (var mat in srcPyramid)
                    {
                        mat.Dispose();
                    }

                    foreach (var mat in tmplPyramid)
                    {
                        mat.Dispose();
                    }
                }
            }, cancellationToken);
        }
        finally
        {
            templateLease?.Dispose();
        }
    }

    private (List<MatchResult> Matches, int ModelPointCount, int LevelsUsed) ExecuteSparseGradientMatching(
        List<Mat> srcPyramid,
        List<Mat> tmplPyramid,
        double minScore,
        int maxMatches,
        double angleStart,
        double angleEnd,
        double angleStep,
        double scaleMin,
        double scaleMax,
        double scaleStep,
        Position origin,
        bool ignorePolarity,
        int maxModelPoints,
        CancellationToken cancellationToken)
    {
        var levelsUsed = srcPyramid.Count;
        var tmplModels = new SparseEdgeModel[levelsUsed];

        for (var lv = 0; lv < levelsUsed; lv++)
        {
            var levelMaxPoints = Math.Max(60, maxModelPoints / (1 << lv));
            tmplModels[lv] = ExtractSparseEdgeModel(tmplPyramid[lv], levelMaxPoints);
        }

        if (tmplModels[0].Points.Length == 0)
        {
            return (new List<MatchResult>(), 0, 0);
        }

        // 跳过降采样尺寸过小导致特征点缺失的顶层，避免小模板配高 NumLevels 时粗搜直接返回空
        const int minCoarseModelPoints = 12;
        var topLv = levelsUsed - 1;
        while (topLv > 0 && tmplModels[topLv].Points.Length < minCoarseModelPoints)
        {
            topLv--;
        }

        var srcFields = new UnitGradientField[topLv + 1];
        for (var lv = 0; lv <= topLv; lv++)
        {
            srcFields[lv] = BuildUnitGradientField(srcPyramid[lv]);
        }

        var topField = srcFields[topLv];
        var topModel = tmplModels[topLv];
        var coarseAngleStep = Math.Min(12.0, ComputeLevelAngleStep(angleStep, topLv));
        var coarseScaleStep = Math.Min(0.20, ComputeLevelScaleStep(scaleStep, topLv));
        var coarseAngles = BuildAngleRange(angleStart, angleEnd, coarseAngleStep);
        var coarseScales = BuildScaleRange(scaleMin, scaleMax, coarseScaleStep);
        var coarseMinScore = Math.Max(0.32, minScore * 0.65);

        cancellationToken.ThrowIfCancellationRequested();

        // 顶层采用两路 OpenCV FFT-accelerated TM_CCORR 粗搜，避免逐像素托管扫描
        var coarseRaw = SearchSparseCoarseLevelWithOpenCv(
            topField,
            topModel,
            coarseAngles,
            coarseScales,
            coarseMinScore,
            ignorePolarity,
            Math.Max(3, maxMatches + 2),
            cancellationToken);

        var coarseKeepLimit = Math.Max(10, maxMatches * 4);
        var activeCandidates = SparseGradientShapeEngine.DeduplicateCandidates(
            coarseRaw,
            minCenterDistance: 6.0,
            angleTolerance: Math.Max(coarseAngleStep, 4.0),
            maxCandidates: coarseKeepLimit,
            scaleDistanceByCandidate: true);

        var finalDedupDist = Math.Max(4.0, Math.Min(tmplPyramid[0].Width, tmplPyramid[0].Height) * 0.35);

        if (topLv == 0 && activeCandidates.Count > 0)
        {
            // NumLevels == 1 时仍对顶层候选执行 1:1 局部亚像素/亚角度精修与正式空间去重
            activeCandidates = SparseGradientShapeEngine.TrackFineLevel(
                srcFields[0],
                tmplModels[0],
                activeCandidates,
                angleStart,
                angleEnd,
                angleStep,
                scaleMin,
                scaleMax,
                scaleStep,
                searchRadius: 2,
                isFinalLevel: true,
                ignorePolarity: ignorePolarity,
                maxOutputCandidates: Math.Max(maxMatches * 2, 10),
                dedupCenterDistance: finalDedupDist,
                centerScaleFactor: 1.0);
        }

        // 细层：真正的「空间小窗口 × 局部姿态邻域」稀疏点集追踪
        for (var lv = topLv - 1; lv >= 0; lv--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activeCandidates.Count == 0)
            {
                break;
            }

            var lvAngleStep = ComputeLevelAngleStep(angleStep, lv);
            var lvScaleStep = ComputeLevelScaleStep(scaleStep, lv);
            var isFinal = lv == 0;
            var searchRadius = isFinal ? 3 : 4;
            var dedupDist = isFinal ? finalDedupDist : 8.0;
            var maxOut = isFinal ? Math.Max(maxMatches * 2, 10) : Math.Max(6, maxMatches * 3);

            activeCandidates = SparseGradientShapeEngine.TrackFineLevel(
                srcFields[lv],
                tmplModels[lv],
                activeCandidates,
                angleStart,
                angleEnd,
                lvAngleStep,
                scaleMin,
                scaleMax,
                lvScaleStep,
                searchRadius,
                isFinal,
                ignorePolarity,
                maxOut,
                dedupDist,
                centerScaleFactor: 2.0);
        }

        var baseTmplSize = tmplPyramid[0].Size();
        var results = new List<MatchResult>(maxMatches);
        foreach (var cand in activeCandidates)
        {
            if (cand.Score < minScore)
            {
                continue;
            }

            var rad = cand.Angle * (Math.PI / 180.0);
            var cos = Math.Abs(Math.Cos(rad));
            var sin = Math.Abs(Math.Sin(rad));
            var boundW = Math.Max(1, (int)Math.Ceiling(((baseTmplSize.Height * sin) + (baseTmplSize.Width * cos)) * cand.Scale));
            var boundH = Math.Max(1, (int)Math.Ceiling(((baseTmplSize.Height * cos) + (baseTmplSize.Width * sin)) * cand.Scale));

            var subTopLeftX = cand.CenterX - (boundW * 0.5);
            var subTopLeftY = cand.CenterY - (boundH * 0.5);
            var (refDx, refDy) = SparseGradientShapeEngine.ComputeRotatedReferenceOffset(
                cand.Angle,
                cand.Scale,
                baseTmplSize.Width,
                baseTmplSize.Height,
                origin.X,
                origin.Y);

            results.Add(new MatchResult
            {
                X = (int)Math.Round(subTopLeftX),
                Y = (int)Math.Round(subTopLeftY),
                SubpixelX = subTopLeftX,
                SubpixelY = subTopLeftY,
                Angle = cand.Angle,
                Scale = cand.Scale,
                Score = Math.Clamp(cand.Score, -1.0, 1.0),
                Width = boundW,
                Height = boundH,
                CenterOffsetX = boundW * 0.5,
                CenterOffsetY = boundH * 0.5,
                ReferenceOffsetX = (boundW * 0.5) + refDx,
                ReferenceOffsetY = (boundH * 0.5) + refDy
            });

            if (results.Count >= maxMatches)
            {
                break;
            }
        }

        return (results, tmplModels[0].Points.Length, topLv + 1);
    }

    private List<SparseMatchCandidate> SearchSparseCoarseLevelWithOpenCv(
        UnitGradientField topField,
        SparseEdgeModel topModel,
        IReadOnlyList<double> angles,
        IReadOnlyList<double> scales,
        double coarseMinScore,
        bool ignorePolarity,
        int peaksPerPose,
        CancellationToken cancellationToken)
    {
        var raw = new List<SparseMatchCandidate>();
        if (topModel.Points.Length == 0 || topField.Width <= 2 || topField.Height <= 2)
        {
            return raw;
        }

        using Mat? gxMat = ignorePolarity ? null : CreateFloatMatFromArray(topField.Height, topField.Width, topField.Gx);
        using Mat? gyMat = ignorePolarity ? null : CreateFloatMatFromArray(topField.Height, topField.Width, topField.Gy);

        Mat? gMagMat = null;
        Mat? gCos2Mat = null;
        Mat? gSin2Mat = null;
        try
        {
            if (ignorePolarity)
            {
                var count = topField.Width * topField.Height;
                var gMag = new float[count];
                var gCos2 = new float[count];
                var gSin2 = new float[count];
                for (var i = 0; i < count; i++)
                {
                    var gx = topField.Gx[i];
                    var gy = topField.Gy[i];
                    var gx2 = gx * gx;
                    var gy2 = gy * gy;
                    gMag[i] = gx2 + gy2;
                    gCos2[i] = gx2 - gy2;
                    gSin2[i] = 2.0f * gx * gy;
                }

                gMagMat = CreateFloatMatFromArray(topField.Height, topField.Width, gMag);
                gCos2Mat = CreateFloatMatFromArray(topField.Height, topField.Width, gCos2);
                gSin2Mat = CreateFloatMatFromArray(topField.Height, topField.Width, gSin2);
            }

            var locker = new object();
            var transforms = angles.SelectMany(angle => scales.Select(scale => (angle, scale))).ToList();
            var invK = 1.0f / topModel.Points.Length;

            Parallel.ForEach(transforms, new ParallelOptions { CancellationToken = cancellationToken }, transform =>
            {
                try
                {
                    var transformed = new TransformedEdgePoint[topModel.Points.Length];
                    topModel.TransformTo(transform.angle, transform.scale, transformed);

                    var minX = int.MaxValue;
                    var maxX = int.MinValue;
                    var minY = int.MaxValue;
                    var maxY = int.MinValue;
                    for (var i = 0; i < transformed.Length; i++)
                    {
                        var p = transformed[i];
                        if (p.OffsetX < minX) minX = p.OffsetX;
                        if (p.OffsetX > maxX) maxX = p.OffsetX;
                        if (p.OffsetY < minY) minY = p.OffsetY;
                        if (p.OffsetY > maxY) maxY = p.OffsetY;
                    }

                    var tw = maxX - minX + 1;
                    var th = maxY - minY + 1;
                    if (tw <= 0 || th <= 0 || tw >= topField.Width || th >= topField.Height)
                    {
                        return;
                    }

                    using var scoreMap = new Mat();
                    if (gMagMat != null && gCos2Mat != null && gSin2Mat != null)
                    {
                        // 二次谐波恒等式：(g·u)^2 = 0.5*(|g|^2 + (gx^2-gy^2)*(ux^2-uy^2) + 4*gx*gy*ux*uy)
                        // 使顶层粗搜与细层局部极性无关(|g·u|)语义一致，避免局部极性反转时正负点积抵消
                        var tMagData = new float[tw * th];
                        var tCos2Data = new float[tw * th];
                        var tSin2Data = new float[tw * th];
                        for (var i = 0; i < transformed.Length; i++)
                        {
                            var p = transformed[i];
                            var idx = ((p.OffsetY - minY) * tw) + (p.OffsetX - minX);
                            tMagData[idx] += 0.5f * invK;
                            tCos2Data[idx] += 0.5f * ((p.Ux * p.Ux) - (p.Uy * p.Uy)) * invK;
                            tSin2Data[idx] += (p.Ux * p.Uy) * invK;
                        }

                        using var tMagMat = CreateFloatMatFromArray(th, tw, tMagData);
                        using var tCos2Mat = CreateFloatMatFromArray(th, tw, tCos2Data);
                        using var tSin2Mat = CreateFloatMatFromArray(th, tw, tSin2Data);
                        using var resMag = new Mat();
                        using var resCos2 = new Mat();
                        using var resSin2 = new Mat();
                        using var tmpSum = new Mat();

                        Cv2.MatchTemplate(gMagMat, tMagMat, resMag, TemplateMatchModes.CCorr);
                        Cv2.MatchTemplate(gCos2Mat, tCos2Mat, resCos2, TemplateMatchModes.CCorr);
                        Cv2.MatchTemplate(gSin2Mat, tSin2Mat, resSin2, TemplateMatchModes.CCorr);
                        Cv2.Add(resMag, resCos2, tmpSum);
                        Cv2.Add(tmpSum, resSin2, scoreMap);
                    }
                    else if (gxMat != null && gyMat != null)
                    {
                        var txData = new float[tw * th];
                        var tyData = new float[tw * th];
                        for (var i = 0; i < transformed.Length; i++)
                        {
                            var p = transformed[i];
                            var idx = ((p.OffsetY - minY) * tw) + (p.OffsetX - minX);
                            txData[idx] += p.Ux * invK;
                            tyData[idx] += p.Uy * invK;
                        }

                        using var txMat = CreateFloatMatFromArray(th, tw, txData);
                        using var tyMat = CreateFloatMatFromArray(th, tw, tyData);
                        using var resX = new Mat();
                        using var resY = new Mat();

                        Cv2.MatchTemplate(gxMat, txMat, resX, TemplateMatchModes.CCorr);
                        Cv2.MatchTemplate(gyMat, tyMat, resY, TemplateMatchModes.CCorr);
                        Cv2.Add(resX, resY, scoreMap);
                    }
                    else
                    {
                        return;
                    }

                    var localHits = new List<SparseMatchCandidate>(peaksPerPose);
                    var supRadius = Math.Max(3, Math.Min(tw, th) / 4);
                    for (var k = 0; k < peaksPerPose; k++)
                    {
                        Cv2.MinMaxLoc(scoreMap, out _, out var maxVal, out _, out var maxLoc);
                        if (double.IsNaN(maxVal) || double.IsInfinity(maxVal))
                        {
                            break;
                        }

                        var candidateScore = ignorePolarity
                            ? (maxVal > 0.0 ? Math.Sqrt(Math.Min(1.0, maxVal)) : 0.0)
                            : maxVal;
                        if (candidateScore < coarseMinScore)
                        {
                            break;
                        }

                        localHits.Add(new SparseMatchCandidate
                        {
                            CenterX = maxLoc.X - minX,
                            CenterY = maxLoc.Y - minY,
                            Angle = transform.angle,
                            Scale = transform.scale,
                            Score = candidateScore
                        });

                        var sx0 = Math.Max(0, maxLoc.X - supRadius);
                        var sy0 = Math.Max(0, maxLoc.Y - supRadius);
                        var sx1 = Math.Min(scoreMap.Width, maxLoc.X + supRadius + 1);
                        var sy1 = Math.Min(scoreMap.Height, maxLoc.Y + supRadius + 1);
                        using var supRoi = new Mat(scoreMap, new Rect(sx0, sy0, sx1 - sx0, sy1 - sy0));
                        supRoi.SetTo(-1f);
                    }

                    if (localHits.Count > 0)
                    {
                        lock (locker)
                        {
                            raw.AddRange(localHits);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogDebug(ex, "Sparse gradient coarse search failed at angle {Angle}, scale {Scale}.", transform.angle, transform.scale);
                }
            });

            return raw;
        }
        finally
        {
            gMagMat?.Dispose();
            gCos2Mat?.Dispose();
            gSin2Mat?.Dispose();
        }
    }

    private static UnitGradientField BuildUnitGradientField(Mat gray)
    {
        using var blurred = new Mat();
        using var gx = new Mat();
        using var gy = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(3, 3), 0.7);
        Cv2.Sobel(blurred, gx, MatType.CV_32FC1, 1, 0, ksize: 3);
        Cv2.Sobel(blurred, gy, MatType.CV_32FC1, 0, 1, ksize: 3);

        var gxArr = CopyFloatMatToArray(gx);
        var gyArr = CopyFloatMatToArray(gy);
        return SparseGradientShapeEngine.BuildUnitGradientFieldFromSobel(gxArr, gyArr, gray.Width, gray.Height);
    }

    private static SparseEdgeModel ExtractSparseEdgeModel(Mat tmplGray, int maxPoints)
    {
        using var blurred = new Mat();
        using var gx = new Mat();
        using var gy = new Mat();
        Cv2.GaussianBlur(tmplGray, blurred, new Size(3, 3), 0.7);
        Cv2.Sobel(blurred, gx, MatType.CV_32FC1, 1, 0, ksize: 3);
        Cv2.Sobel(blurred, gy, MatType.CV_32FC1, 0, 1, ksize: 3);

        var gxArr = CopyFloatMatToArray(gx);
        var gyArr = CopyFloatMatToArray(gy);
        return SparseGradientShapeEngine.ExtractSparseModelFromSobel(
            gxArr,
            gyArr,
            ReadOnlySpan<byte>.Empty,
            tmplGray.Width,
            tmplGray.Height,
            maxPoints: maxPoints);
    }

    private static Mat CreateFloatMatFromArray(int rows, int cols, float[] data)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cols);
        var mat = new Mat(rows, cols, MatType.CV_32FC1);
        System.Runtime.InteropServices.Marshal.Copy(data, 0, mat.Data, Math.Min(data.Length, rows * cols));
        return mat;
    }

    private static float[] CopyFloatMatToArray(Mat mat)
    {
        if (mat.IsContinuous())
        {
            var buffer = new float[mat.Rows * mat.Cols];
            System.Runtime.InteropServices.Marshal.Copy(mat.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        using var contiguous = mat.Clone();
        var clonedBuffer = new float[contiguous.Rows * contiguous.Cols];
        System.Runtime.InteropServices.Marshal.Copy(contiguous.Data, clonedBuffer, 0, clonedBuffer.Length);
        return clonedBuffer;
    }

    private static Rect? BuildNextLevelSearchRoi(
        IReadOnlyCollection<MatchResult> prevLevelMatches,
        Size nextSrcSize,
        Size nextTmplSize,
        double scaleMax,
        int maxMatches)
    {
        if (prevLevelMatches.Count == 0)
        {
            return null;
        }

        var top = prevLevelMatches.OrderByDescending(m => m.Score).Take(Math.Max(8, maxMatches * 2)).ToList();
        var maxDim = (int)Math.Ceiling(Math.Sqrt((nextTmplSize.Width * nextTmplSize.Width) + (nextTmplSize.Height * nextTmplSize.Height)) * scaleMax);
        var pad = Math.Max(16, maxDim / 2 + 12);

        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;

        foreach (var m in top)
        {
            var cx = (int)Math.Round((m.SubpixelX + m.CenterOffsetX) * 2.0);
            var cy = (int)Math.Round((m.SubpixelY + m.CenterOffsetY) * 2.0);
            minX = Math.Min(minX, cx - pad);
            minY = Math.Min(minY, cy - pad);
            maxX = Math.Max(maxX, cx + pad);
            maxY = Math.Max(maxY, cy + pad);
        }

        minX = Math.Clamp(minX, 0, Math.Max(0, nextSrcSize.Width - 1));
        minY = Math.Clamp(minY, 0, Math.Max(0, nextSrcSize.Height - 1));
        maxX = Math.Clamp(maxX, minX + 1, nextSrcSize.Width);
        maxY = Math.Clamp(maxY, minY + 1, nextSrcSize.Height);

        var roi = new Rect(minX, minY, maxX - minX, maxY - minY);
        var fullArea = (long)nextSrcSize.Width * nextSrcSize.Height;
        var roiArea = (long)roi.Width * roi.Height;
        var minRequiredDim = Math.Max(Math.Max(nextTmplSize.Width, nextTmplSize.Height), maxDim) + 2;
        if (roi.Width <= minRequiredDim || roi.Height <= minRequiredDim || roiArea >= fullArea * 0.65)
        {
            return null;
        }

        return roi;
    }

    private static List<MatchResult> OffsetMatches(List<MatchResult> matches, int offsetX, int offsetY)
    {
        if (offsetX == 0 && offsetY == 0)
        {
            return matches;
        }

        return matches.Select(m => new MatchResult
        {
            X = m.X + offsetX,
            Y = m.Y + offsetY,
            SubpixelX = m.SubpixelX + offsetX,
            SubpixelY = m.SubpixelY + offsetY,
            Angle = m.Angle,
            Scale = m.Scale,
            Score = m.Score,
            Width = m.Width,
            Height = m.Height,
            CenterOffsetX = m.CenterOffsetX,
            CenterOffsetY = m.CenterOffsetY,
            ReferenceOffsetX = m.ReferenceOffsetX,
            ReferenceOffsetY = m.ReferenceOffsetY
        }).ToList();
    }

    private static Mat ToGray(Mat src)
    {
        return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
    }

    private Position ResolveReferenceOrigin(Operator @operator, Size templateSize)
    {
        var originMode = GetStringParam(@operator, "OriginMode", "Center");
        return originMode.Trim().ToLowerInvariant() switch
        {
            "topleft" => new Position(0, 0),
            "custom" => new Position(
                GetDoubleParam(@operator, "OriginX", 0.0),
                GetDoubleParam(@operator, "OriginY", 0.0)),
            _ => new Position(templateSize.Width / 2.0, templateSize.Height / 2.0)
        };
    }

    private static (List<Mat> srcPyramid, List<Mat> tmplPyramid) BuildPyramids(Mat srcGray, Mat tmplGray, int requestedLevels)
    {
        var srcPyramid = new List<Mat> { srcGray.Clone() };
        var tmplPyramid = new List<Mat> { tmplGray.Clone() };

        for (var i = 1; i < requestedLevels; i++)
        {
            using var nextSrc = new Mat();
            using var nextTmpl = new Mat();
            Cv2.PyrDown(srcPyramid[i - 1], nextSrc);
            Cv2.PyrDown(tmplPyramid[i - 1], nextTmpl);

            if (nextSrc.Width < 8 || nextSrc.Height < 8 || nextTmpl.Width < 4 || nextTmpl.Height < 4)
            {
                break;
            }

            if (nextTmpl.Width >= nextSrc.Width || nextTmpl.Height >= nextSrc.Height)
            {
                break;
            }

            srcPyramid.Add(nextSrc.Clone());
            tmplPyramid.Add(nextTmpl.Clone());
        }

        return (srcPyramid, tmplPyramid);
    }

    private static double ComputeLevelAngleStep(double baseStep, int level)
    {
        return Math.Clamp(baseStep * Math.Pow(2, level), baseStep, 90.0);
    }

    private static double ComputeLevelScaleStep(double baseStep, int level)
    {
        return Math.Clamp(baseStep * Math.Pow(2, level), baseStep, 1.0);
    }

    private static List<double> BuildAngleRange(double start, double end, double step)
    {
        var safeStep = Math.Max(0.1, step);
        var angles = new List<double>();

        if (end < start)
        {
            (start, end) = (end, start);
        }

        for (var angle = start; angle <= end + 1e-9; angle += safeStep)
        {
            angles.Add(Math.Round(angle, 4));
        }

        if (angles.Count == 0)
        {
            angles.Add(Math.Round(start, 4));
        }

        return angles;
    }

    private static List<double> BuildScaleRange(double minScale, double maxScale, double step)
    {
        var safeStep = Math.Max(0.01, step);
        if (maxScale < minScale)
        {
            (minScale, maxScale) = (maxScale, minScale);
        }

        var scales = new List<double>();
        for (var scale = minScale; scale <= maxScale + 1e-9; scale += safeStep)
        {
            scales.Add(Math.Round(scale, 4));
        }

        if (scales.Count == 0)
        {
            scales.Add(Math.Round(minScale, 4));
        }

        return scales;
    }

    private static List<double> BuildRefinedAngles(
        IReadOnlyCollection<MatchResult> matches,
        double start,
        double end,
        double step)
    {
        var safeStep = Math.Max(0.1, step);
        if (matches.Count == 0)
        {
            return BuildAngleRange(start, end, safeStep);
        }

        var selected = matches
            .OrderByDescending(m => m.Score)
            .Take(8)
            .ToList();

        var values = new SortedSet<double>();
        foreach (var match in selected)
        {
            var localStart = Math.Max(start, match.Angle - (2 * safeStep));
            var localEnd = Math.Min(end, match.Angle + (2 * safeStep));
            for (var angle = localStart; angle <= localEnd + 1e-9; angle += safeStep)
            {
                values.Add(Math.Round(angle, 4));
            }
        }

        return values.ToList();
    }

    private static List<double> BuildRefinedScales(
        IReadOnlyCollection<MatchResult> matches,
        double minScale,
        double maxScale,
        double step)
    {
        var safeStep = Math.Max(0.01, step);
        if (matches.Count == 0)
        {
            return BuildScaleRange(minScale, maxScale, safeStep);
        }

        var selected = matches
            .OrderByDescending(m => m.Score)
            .Take(8)
            .ToList();

        var values = new SortedSet<double>();
        foreach (var match in selected)
        {
            var localStart = Math.Max(minScale, match.Scale - (2 * safeStep));
            var localEnd = Math.Min(maxScale, match.Scale + (2 * safeStep));
            for (var scale = localStart; scale <= localEnd + 1e-9; scale += safeStep)
            {
                values.Add(Math.Round(scale, 4));
            }
        }

        return values.ToList();
    }

    private List<MatchResult> MatchByTransforms(
        Mat srcGray,
        Mat tmplGray,
        IReadOnlyCollection<double> angles,
        IReadOnlyCollection<double> scales,
        double minScore,
        int candidateLimit,
        Position origin,
        CancellationToken cancellationToken)
    {
        var matches = new List<MatchResult>();
        var locker = new object();
        var perTransformLimit = Math.Clamp(candidateLimit / 4, 2, 8);
        using var templateMask = new Mat(tmplGray.Size(), MatType.CV_8UC1, Scalar.All(255));

        var transforms = angles.SelectMany(angle => scales.Select(scale => (angle, scale))).ToList();
        Parallel.ForEach(transforms, new ParallelOptions { CancellationToken = cancellationToken }, transform =>
        {
            try
            {
                using var transformedTemplate = TransformTemplate(tmplGray, transform.angle, transform.scale, InterpolationFlags.Linear);
                using var transformedMask = TransformTemplate(templateMask, transform.angle, transform.scale, InterpolationFlags.Nearest);
                BinarizeMask(transformedMask);
                var geometry = ComputeTransformGeometry(tmplGray.Size(), transform.angle, transform.scale, origin);
                if (transformedTemplate.Width >= srcGray.Width || transformedTemplate.Height >= srcGray.Height)
                {
                    return;
                }

                var validPixelCount = Cv2.CountNonZero(transformedMask);
                if (validPixelCount <= 0)
                {
                    return;
                }

                var usesEffectiveRegionConstraint = validPixelCount < (transformedMask.Rows * transformedMask.Cols);
                using var matchResult = new Mat();
                if (usesEffectiveRegionConstraint)
                {
                    Cv2.MatchTemplate(srcGray, transformedTemplate, matchResult, TemplateMatchModes.CCorrNormed, transformedMask);
                }
                else
                {
                    Cv2.MatchTemplate(srcGray, transformedTemplate, matchResult, TemplateMatchModes.CCoeffNormed);
                }

                SanitizeMatchTemplateResult(matchResult);
                var candidates = FindPeaksForTransform(
                    matchResult,
                    transformedTemplate.Size(),
                    transform.angle,
                    transform.scale,
                    geometry,
                    minScore,
                    perTransformLimit);
                candidates = ReScoreCandidates(
                    srcGray,
                    transformedTemplate,
                    usesEffectiveRegionConstraint ? transformedMask : null,
                    candidates,
                    minScore);

                lock (locker)
                {
                    matches.AddRange(candidates);
                }
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Shape matching failed at angle {Angle}, scale {Scale}.", transform.angle, transform.scale);
            }
        });

        return NonMaximumSuppression(matches, 0.4f)
            .Take(candidateLimit)
            .ToList();
    }

    private static void SanitizeMatchTemplateResult(Mat matchResult)
    {
        if (matchResult.Empty() || matchResult.Type() != MatType.CV_32FC1)
        {
            return;
        }

        var indexer = matchResult.GetGenericIndexer<float>();
        for (var row = 0; row < matchResult.Rows; row++)
        {
            for (var col = 0; col < matchResult.Cols; col++)
            {
                var value = indexer[row, col];
                if (!float.IsNaN(value) && !float.IsInfinity(value))
                {
                    continue;
                }

                indexer[row, col] = -1f;
            }
        }
    }

    private static bool TryRefineSubpixelPeak(Mat matchResult, Point maxLoc, out double dx, out double dy)
    {
        dx = 0.0;
        dy = 0.0;

        // matchResult is CV_32FC1 for MatchTemplate. Guard just in case.
        if (matchResult.Empty() || matchResult.Cols < 3 || matchResult.Rows < 3)
        {
            return false;
        }

        var x = maxLoc.X;
        var y = maxLoc.Y;

        // Need a full 3x3 neighborhood for a stable 2D quadratic refinement.
        if (x <= 0 || x >= matchResult.Cols - 1 || y <= 0 || y >= matchResult.Rows - 1)
        {
            return false;
        }

        // Prefer a 5x5 quadratic least-squares fit when we have room. It is more accurate than
        // simple finite differences when the correlation surface deviates slightly from an ideal
        // paraboloid due to interpolation and sampling.
        //
        // Model (local coordinates):
        //   f(x,y) = a*x^2 + b*y^2 + c*x*y + d*x + e*y + g
        // Peak satisfies:
        //   [2a  c] [x] = [-d]
        //   [ c 2b] [y]   [-e]
        if (x >= 2 && x <= matchResult.Cols - 3 && y >= 2 && y <= matchResult.Rows - 3)
        {
            // Build normal equations A * p = b for p=[a,b,c,d,e,g].
            // A is 6x6, b is 6. We solve via Gaussian elimination with partial pivoting.
            Span<double> A = stackalloc double[36];
            Span<double> b = stackalloc double[6];
            Span<double> r = stackalloc double[6];

            for (int j = -2; j <= 2; j++)
            {
                for (int i = -2; i <= 2; i++)
                {
                    double xi = i;
                    double yi = j;
                    double v = matchResult.At<float>(y + j, x + i);

                    double r0 = xi * xi;
                    double r1 = yi * yi;
                    double r2 = xi * yi;
                    double r3 = xi;
                    double r4 = yi;
                    double r5 = 1.0;

                    // r = [r0..r5]
                    r[0] = r0;
                    r[1] = r1;
                    r[2] = r2;
                    r[3] = r3;
                    r[4] = r4;
                    r[5] = r5;

                    for (int row = 0; row < 6; row++)
                    {
                        b[row] += r[row] * v;
                        for (int col = 0; col < 6; col++)
                        {
                            A[(row * 6) + col] += r[row] * r[col];
                        }
                    }
                }
            }

            Span<double> p = stackalloc double[6];
            if (TrySolveLinearSystem6x6(A, b, p))
            {
                double a = p[0];
                double bb = p[1];
                double c = p[2];
                double d = p[3];
                double e = p[4];

                double det = (2.0 * a * 2.0 * bb) - (c * c);
                if (Math.Abs(det) > 1e-12)
                {
                    dx = ((c * e) - (2.0 * bb * d)) / det;
                    dy = ((c * d) - (2.0 * a * e)) / det;

                    if (!double.IsNaN(dx) && !double.IsInfinity(dx) && !double.IsNaN(dy) && !double.IsInfinity(dy))
                    {
                        dx = Math.Clamp(dx, -1.0, 1.0);
                        dy = Math.Clamp(dy, -1.0, 1.0);
                        return true;
                    }
                }
            }
        }

        // Fallback: 3x3 finite-difference Hessian solve (fast and allocation-free).
        double f00 = matchResult.At<float>(y, x);
        double f10 = matchResult.At<float>(y, x + 1);
        double fm10 = matchResult.At<float>(y, x - 1);
        double f01 = matchResult.At<float>(y + 1, x);
        double f0m1 = matchResult.At<float>(y - 1, x);
        double f11 = matchResult.At<float>(y + 1, x + 1);
        double f1m1 = matchResult.At<float>(y - 1, x + 1);
        double fm11 = matchResult.At<float>(y + 1, x - 1);
        double fm1m1 = matchResult.At<float>(y - 1, x - 1);

        double fx = (f10 - fm10) * 0.5;
        double fy = (f01 - f0m1) * 0.5;
        double fxx = f10 - (2.0 * f00) + fm10;
        double fyy = f01 - (2.0 * f00) + f0m1;
        double fxy = (f11 - f1m1 - fm11 + fm1m1) * 0.25;

        double det2 = (fxx * fyy) - (fxy * fxy);
        if (Math.Abs(det2) < 1e-12)
        {
            return false;
        }

        dx = ((fxy * fy) - (fyy * fx)) / det2;
        dy = ((fxy * fx) - (fxx * fy)) / det2;

        if (double.IsNaN(dx) || double.IsInfinity(dx) || double.IsNaN(dy) || double.IsInfinity(dy))
        {
            dx = 0.0;
            dy = 0.0;
            return false;
        }

        dx = Math.Clamp(dx, -1.0, 1.0);
        dy = Math.Clamp(dy, -1.0, 1.0);

        return true;
    }

    private static List<MatchResult> FindPeaksForTransform(
        Mat matchResult,
        Size templateSize,
        double angle,
        double scale,
        TransformGeometry geometry,
        double minScore,
        int maxCandidates)
    {
        using var working = matchResult.Clone();
        var candidates = new List<MatchResult>();

        for (var index = 0; index < maxCandidates; index++)
        {
            Cv2.MinMaxLoc(working, out _, out var maxVal, out _, out var maxLoc);
            if (maxVal < minScore)
            {
                break;
            }

            var refinedX = (double)maxLoc.X;
            var refinedY = (double)maxLoc.Y;
            if (TryRefineSubpixelPeak(matchResult, maxLoc, out var dx, out var dy))
            {
                refinedX += dx;
                refinedY += dy;
            }

            candidates.Add(new MatchResult
            {
                X = maxLoc.X,
                Y = maxLoc.Y,
                SubpixelX = refinedX,
                SubpixelY = refinedY,
                Angle = angle,
                Scale = scale,
                Score = maxVal,
                Width = templateSize.Width,
                Height = templateSize.Height,
                CenterOffsetX = geometry.CenterOffset.X,
                CenterOffsetY = geometry.CenterOffset.Y,
                ReferenceOffsetX = geometry.ReferenceOffset.X,
                ReferenceOffsetY = geometry.ReferenceOffset.Y
            });

            SuppressPeakRegion(working, maxLoc, maxVal, minScore, templateSize);
        }

        return candidates;
    }

    private static List<MatchResult> ReScoreCandidates(
        Mat srcGray,
        Mat transformedTemplate,
        Mat? transformedMask,
        IReadOnlyCollection<MatchResult> candidates,
        double minScore)
    {
        if (candidates.Count == 0)
        {
            return new List<MatchResult>();
        }

        var rescored = new List<MatchResult>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var coarseScore = candidate.Score;
            if (double.IsNaN(coarseScore) || double.IsInfinity(coarseScore))
            {
                coarseScore = -1.0;
            }

            var verificationScore = ComputeVerificationScore(
                srcGray,
                transformedTemplate,
                transformedMask,
                candidate.X,
                candidate.Y);
            if (double.IsNaN(verificationScore) || double.IsInfinity(verificationScore))
            {
                verificationScore = -1.0;
            }

            var blendedScore = Math.Clamp(
                (coarseScore * 0.25) + (verificationScore * 0.75),
                -1.0,
                1.0);
            if (blendedScore < minScore)
            {
                continue;
            }

            rescored.Add(new MatchResult
            {
                X = candidate.X,
                Y = candidate.Y,
                SubpixelX = candidate.SubpixelX,
                SubpixelY = candidate.SubpixelY,
                Angle = candidate.Angle,
                Scale = candidate.Scale,
                Score = blendedScore,
                Width = candidate.Width,
                Height = candidate.Height,
                CenterOffsetX = candidate.CenterOffsetX,
                CenterOffsetY = candidate.CenterOffsetY,
                ReferenceOffsetX = candidate.ReferenceOffsetX,
                ReferenceOffsetY = candidate.ReferenceOffsetY
            });
        }

        return rescored;
    }

    private static double ComputeVerificationScore(
        Mat srcGray,
        Mat transformedTemplate,
        Mat? transformedMask,
        int x,
        int y)
    {
        if (x < 0 || y < 0 ||
            x + transformedTemplate.Width > srcGray.Width ||
            y + transformedTemplate.Height > srcGray.Height)
        {
            return double.NegativeInfinity;
        }

        using var roi = new Mat(srcGray, new Rect(x, y, transformedTemplate.Width, transformedTemplate.Height));
        if (transformedMask == null)
        {
            using var result = new Mat();
            Cv2.MatchTemplate(roi, transformedTemplate, result, TemplateMatchModes.CCoeffNormed);
            return result.At<float>(0, 0);
        }

        return ComputeMaskedZeroMeanCorrelation(roi, transformedTemplate, transformedMask);
    }

    private static double ComputeMaskedZeroMeanCorrelation(Mat roi, Mat template, Mat mask)
    {
        using var roi32 = new Mat();
        using var template32 = new Mat();
        roi.ConvertTo(roi32, MatType.CV_32FC1);
        template.ConvertTo(template32, MatType.CV_32FC1);

        var roiIndexer = roi32.GetGenericIndexer<float>();
        var templateIndexer = template32.GetGenericIndexer<float>();
        var maskIndexer = mask.GetGenericIndexer<byte>();

        double roiSum = 0.0;
        double templateSum = 0.0;
        double weight = 0.0;

        for (var row = 0; row < roi32.Rows; row++)
        {
            for (var col = 0; col < roi32.Cols; col++)
            {
                if (maskIndexer[row, col] == 0)
                {
                    continue;
                }

                roiSum += roiIndexer[row, col];
                templateSum += templateIndexer[row, col];
                weight += 1.0;
            }
        }

        if (weight <= 1.0)
        {
            return double.NegativeInfinity;
        }

        var roiMean = roiSum / weight;
        var templateMean = templateSum / weight;
        double numerator = 0.0;
        double roiEnergy = 0.0;
        double templateEnergy = 0.0;
        double rawNumerator = 0.0;
        double rawRoiEnergy = 0.0;
        double rawTemplateEnergy = 0.0;

        for (var row = 0; row < roi32.Rows; row++)
        {
            for (var col = 0; col < roi32.Cols; col++)
            {
                if (maskIndexer[row, col] == 0)
                {
                    continue;
                }

                var roiSample = roiIndexer[row, col];
                var templateSample = templateIndexer[row, col];
                var roiValue = roiSample - roiMean;
                var templateValue = templateSample - templateMean;
                numerator += roiValue * templateValue;
                roiEnergy += roiValue * roiValue;
                templateEnergy += templateValue * templateValue;
                rawNumerator += roiSample * templateSample;
                rawRoiEnergy += roiSample * roiSample;
                rawTemplateEnergy += templateSample * templateSample;
            }
        }

        if (roiEnergy <= 1e-9 || templateEnergy <= 1e-9)
        {
            // Uniform masked foregrounds legitimately carry pose via the mask support itself.
            // Fall back to masked raw correlation so rescoring does not discard coarse mask-aware hits.
            return ComputeNormalizedCorrelation(rawNumerator, rawRoiEnergy, rawTemplateEnergy);
        }

        return ComputeNormalizedCorrelation(numerator, roiEnergy, templateEnergy);
    }

    private static double ComputeNormalizedCorrelation(double numerator, double leftEnergy, double rightEnergy)
    {
        if (leftEnergy <= 1e-9 || rightEnergy <= 1e-9)
        {
            return double.NegativeInfinity;
        }

        return numerator / Math.Sqrt(leftEnergy * rightEnergy);
    }

    private static void SuppressPeakRegion(Mat working, Point peakLocation, double peakScore, double minScore, Size templateSize)
    {
        var suppressionFloor = Math.Max(minScore, peakScore - Math.Max(0.02, (peakScore - minScore) * 0.25));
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
            working.Set(peakLocation.Y, peakLocation.X, 0f);
            return;
        }

        using var region = new Mat(working, suppressBounds);
        region.SetTo(0f);
    }

    private static Rect ExpandRect(Rect rect, int paddingX, int paddingY, int maxWidth, int maxHeight)
    {
        var left = Math.Max(0, rect.X - paddingX);
        var top = Math.Max(0, rect.Y - paddingY);
        var right = Math.Min(maxWidth, rect.Right + paddingX);
        var bottom = Math.Min(maxHeight, rect.Bottom + paddingY);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static bool TrySolveLinearSystem6x6(Span<double> A, Span<double> b, Span<double> x)
    {
        // Solve A*x=b using Gaussian elimination with partial pivoting.
        // Mutates A and b (callers should pass fresh arrays).
        const int n = 6;
        for (int k = 0; k < n; k++)
        {
            int pivotRow = k;
            double pivotAbs = Math.Abs(A[(k * 6) + k]);
            for (int r = k + 1; r < n; r++)
            {
                double v = Math.Abs(A[(r * 6) + k]);
                if (v > pivotAbs)
                {
                    pivotAbs = v;
                    pivotRow = r;
                }
            }

            if (pivotAbs < 1e-12)
            {
                return false;
            }

            if (pivotRow != k)
            {
                for (int c = k; c < n; c++)
                {
                    int i1 = (k * 6) + c;
                    int i2 = (pivotRow * 6) + c;
                    (A[i1], A[i2]) = (A[i2], A[i1]);
                }
                (b[k], b[pivotRow]) = (b[pivotRow], b[k]);
            }

            double pivot = A[(k * 6) + k];
            for (int c = k; c < n; c++)
            {
                A[(k * 6) + c] /= pivot;
            }
            b[k] /= pivot;

            for (int r = 0; r < n; r++)
            {
                if (r == k)
                    continue;
                double factor = A[(r * 6) + k];
                if (Math.Abs(factor) < 1e-18)
                    continue;

                for (int c = k; c < n; c++)
                {
                    A[(r * 6) + c] -= factor * A[(k * 6) + c];
                }
                b[r] -= factor * b[k];
            }
        }

        for (int i = 0; i < n; i++)
        {
            x[i] = b[i];
        }

        return true;
    }

    private static Mat RotateImageExpanded(Mat src, double angle)
    {
        return RotateImageExpanded(src, angle, InterpolationFlags.Linear);
    }

    private static Mat RotateImageExpanded(Mat src, double angle, InterpolationFlags interpolation)
    {
        var center = new Point2f(src.Width / 2f, src.Height / 2f);
        using var rotMatrix = Cv2.GetRotationMatrix2D(center, angle, 1.0);
        var cos = Math.Abs(rotMatrix.Get<double>(0, 0));
        var sin = Math.Abs(rotMatrix.Get<double>(0, 1));
        var boundWidth = Math.Max(1, (int)Math.Ceiling((src.Height * sin) + (src.Width * cos)));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((src.Height * cos) + (src.Width * sin)));

        rotMatrix.Set(0, 2, rotMatrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        rotMatrix.Set(1, 2, rotMatrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        var rotated = new Mat();
        Cv2.WarpAffine(
            src,
            rotated,
            rotMatrix,
            new Size(boundWidth, boundHeight),
            interpolation,
            BorderTypes.Constant,
            Scalar.Black);
        return rotated;
    }

    private static Mat TransformTemplate(Mat src, double angle, double scale, InterpolationFlags interpolation)
    {
        using var rotated = RotateImageExpanded(src, angle, interpolation);
        if (Math.Abs(scale - 1.0) < 1e-6)
        {
            return rotated.Clone();
        }

        var transformed = new Mat();
        Cv2.Resize(rotated, transformed, new Size(), scale, scale, interpolation);
        return transformed;
    }

    private static TransformGeometry ComputeTransformGeometry(Size sourceSize, double angle, double scale, Position origin)
    {
        var center = new Point2d(sourceSize.Width / 2.0, sourceSize.Height / 2.0);
        using var rotationMatrix = Cv2.GetRotationMatrix2D(new Point2f((float)center.X, (float)center.Y), angle, 1.0);
        var cos = Math.Abs(rotationMatrix.Get<double>(0, 0));
        var sin = Math.Abs(rotationMatrix.Get<double>(0, 1));
        var boundWidth = Math.Max(1, (int)Math.Ceiling((sourceSize.Height * sin) + (sourceSize.Width * cos)));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((sourceSize.Height * cos) + (sourceSize.Width * sin)));

        rotationMatrix.Set(0, 2, rotationMatrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        rotationMatrix.Set(1, 2, rotationMatrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        var scaledMatrix = new[]
        {
            new[] { rotationMatrix.Get<double>(0, 0) * scale, rotationMatrix.Get<double>(0, 1) * scale, rotationMatrix.Get<double>(0, 2) * scale },
            new[] { rotationMatrix.Get<double>(1, 0) * scale, rotationMatrix.Get<double>(1, 1) * scale, rotationMatrix.Get<double>(1, 2) * scale }
        };

        return new TransformGeometry(
            ApplyAffine(scaledMatrix, center),
            ApplyAffine(scaledMatrix, new Point2d(origin.X, origin.Y)));
    }

    private static Point2d ApplyAffine(IReadOnlyList<double[]> matrix, Point2d point)
    {
        return new Point2d(
            (matrix[0][0] * point.X) + (matrix[0][1] * point.Y) + matrix[0][2],
            (matrix[1][0] * point.X) + (matrix[1][1] * point.Y) + matrix[1][2]);
    }

    private static void BinarizeMask(Mat mask)
    {
        if (mask.Empty())
        {
            return;
        }

        Cv2.Threshold(mask, mask, 0, 255, ThresholdTypes.Binary);
    }

    private static List<MatchResult> NonMaximumSuppression(List<MatchResult> matches, float iouThreshold)
    {
        if (matches.Count == 0)
        {
            return new List<MatchResult>();
        }

        var sorted = matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Y)
            .ThenBy(m => m.X)
            .ThenBy(m => m.Angle)
            .ThenBy(m => m.Scale)
            .ToList();
        var result = new List<MatchResult>(sorted.Count);
        var suppressed = new bool[sorted.Count];

        for (var i = 0; i < sorted.Count; i++)
        {
            if (suppressed[i])
            {
                continue;
            }

            var best = sorted[i];
            result.Add(best);

            for (var j = i + 1; j < sorted.Count; j++)
            {
                if (suppressed[j])
                {
                    continue;
                }

                if (CalculateIoU(best, sorted[j]) >= iouThreshold)
                {
                    suppressed[j] = true;
                }
            }
        }

        return result;
    }

    private static float CalculateIoU(MatchResult a, MatchResult b)
    {
        var rectA = new Rect(a.X, a.Y, a.Width, a.Height);
        var rectB = new Rect(b.X, b.Y, b.Width, b.Height);

        var intersection = Rect.Intersect(rectA, rectB);
        if (intersection.Width <= 0 || intersection.Height <= 0)
        {
            return 0f;
        }

        var interArea = intersection.Width * intersection.Height;
        var unionArea = (rectA.Width * rectA.Height) + (rectB.Width * rectB.Height) - interArea;
        return unionArea <= 0 ? 0f : (float)interArea / unionArea;
    }

    private static void DrawMatchResult(Mat image, MatchResult match)
    {
        var rect = new Rect(match.X, match.Y, match.Width, match.Height);
        Cv2.Rectangle(image, rect, new Scalar(0, 255, 0), 2);

        var center = new Point((int)(match.X + (match.Width / 2.0)), (int)(match.Y + (match.Height / 2.0)));
        Cv2.Circle(image, center, 4, new Scalar(0, 0, 255), -1);

        Cv2.PutText(
            image,
            $"{match.Score:F2}@{match.Angle:F1}/x{match.Scale:F2}",
            new Point(match.X, Math.Max(12, match.Y - 6)),
            HersheyFonts.HersheySimplex,
            0.45,
            new Scalar(255, 0, 0),
            1);
    }

    private static bool HasSufficientSignal(Mat image)
    {
        if (image.Empty())
        {
            return false;
        }

        var indexer = image.GetGenericIndexer<byte>();
        var firstValue = indexer[0, 0];
        for (var y = 0; y < image.Rows; y++)
        {
            for (var x = 0; x < image.Cols; x++)
            {
                if (indexer[y, x] != firstValue)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private OperatorExecutionOutput CreateNoMatchOutput(Mat sourceImage, string failureReason)
    {
        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(sourceImage);
        var additionalData = new Dictionary<string, object>
        {
            { "IsMatch", false },
            { "Score", 0.0 },
            { "Method", "RotationScaleTemplateSearch" },
            { "MaskAwareTransforms", true },
            { "FailureReason", failureReason },
            { "Matches", Array.Empty<object>() },
            { "MatchCount", 0 },
            { "NumLevelsUsed", 0 }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var minScore = GetDoubleParam(@operator, "MinScore", 0.7);
        if (minScore < 0.1 || minScore > 1.0)
        {
            return ValidationResult.Invalid("MinScore must be between 0.1 and 1.0.");
        }

        var maxMatches = GetIntParam(@operator, "MaxMatches", 1);
        if (maxMatches < 1 || maxMatches > 50)
        {
            return ValidationResult.Invalid("MaxMatches must be between 1 and 50.");
        }

        var angleStep = GetDoubleParam(@operator, "AngleStep", 1.0);
        if (angleStep < 0.1 || angleStep > 10.0)
        {
            return ValidationResult.Invalid("AngleStep must be between 0.1 and 10.0.");
        }

        var scaleMin = GetDoubleParam(@operator, "ScaleMin", 1.0);
        var scaleMax = GetDoubleParam(@operator, "ScaleMax", 1.0);
        if (scaleMin < 0.2 || scaleMin > 3.0 || scaleMax < 0.2 || scaleMax > 3.0 || scaleMin > scaleMax)
        {
            return ValidationResult.Invalid("ScaleMin/ScaleMax must be within [0.2, 3.0] and ScaleMin <= ScaleMax.");
        }

        var scaleStep = GetDoubleParam(@operator, "ScaleStep", 0.1);
        if (scaleStep < 0.01 || scaleStep > 1.0)
        {
            return ValidationResult.Invalid("ScaleStep must be between 0.01 and 1.0.");
        }

        var numLevels = GetIntParam(@operator, "NumLevels", 3);
        if (numLevels < 1 || numLevels > 6)
        {
            return ValidationResult.Invalid("NumLevels must be between 1 and 6.");
        }

        var matchMode = GetStringParam(@operator, "MatchMode", "GrayTemplate").Trim();
        if (!string.Equals(matchMode, "GrayTemplate", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(matchMode, "SparseGradient", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("MatchMode must be GrayTemplate or SparseGradient.");
        }

        var maxModelPoints = GetIntParam(@operator, "MaxModelPoints", 260);
        if (maxModelPoints < 40 || maxModelPoints > 2000)
        {
            return ValidationResult.Invalid("MaxModelPoints must be between 40 and 2000.");
        }

        return ValidationResult.Valid();
    }

    private sealed class MatchResult
    {
        public int X { get; init; }
        public int Y { get; init; }
        public double SubpixelX { get; init; }
        public double SubpixelY { get; init; }
        public double Angle { get; init; }
        public double Scale { get; init; } = 1.0;
        public double Score { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public double CenterOffsetX { get; init; }
        public double CenterOffsetY { get; init; }
        public double ReferenceOffsetX { get; init; }
        public double ReferenceOffsetY { get; init; }
    }

    private readonly record struct TransformGeometry(Point2d CenterOffset, Point2d ReferenceOffset);

    public void Dispose()
    {
        _templateCache.Dispose();
        GC.SuppressFinalize(this);
    }
}
