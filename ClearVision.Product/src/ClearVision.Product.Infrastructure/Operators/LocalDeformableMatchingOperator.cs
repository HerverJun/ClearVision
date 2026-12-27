// LocalDeformableMatchingOperator.cs
// Local deformable matching operator (experimental MVP)
// HALCON reference: find_local_deformable_model
// Author: AI Assistant

using System.Security.Cryptography;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Local deformable matching operator with local deformation and occlusion-aware template matching.
/// HALCON reference: find_local_deformable_model.
/// Phase 4.2 extends the operator with multi-target candidates, NMS, and batched deformation evaluation.
/// </summary>
[OperatorMeta(
    DisplayName = "局部可变形匹配",
    Description = "实验性局部可变形匹配，基于移动最小二乘形变估计，并提供刚性匹配校验回退。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    Lifecycle = OperatorLifecycle.Experimental,
    LifecycleNote = "TPS 局部形变与多候选搜索为实验能力，尚需目标域数据验证鲁棒性和性能。",
    IconName = "deformable-match",
    Keywords = new[] { "Deformable", "Local", "Matching", "MLS", "Occlusion", "MultiTarget", "NMS" },
    Version = "1.2.0"
)]
[OperatorImageContractProvider(typeof(LocalDeformableMatchingExactImageContractProvider))]
[OperatorGenerationDependency(typeof(LocalDeformableMatchingCore))]
[OperatorGenerationDependency(typeof(LocalDeformableMatchingExactImageContractProvider))]
[OperatorGenerationDependency(typeof(LocalDeformableMovingLeastSquaresHelper))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(HomographyVerificationHelper))]
[OperatorParameterRule("TemplatePath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, ResourceKind = OperatorResourceKind.TemplateResource, SatisfiedByInputPorts = new[] { "Template" }, ReasonCode = "LOCAL_DEFORMABLE_TEMPLATE_FROM_PORT_OR_FILE")]
[OperatorParameterRule("NmsThreshold", DisabledWhenAll = new[] { "EnableNms!=true" }, HiddenWhenAll = new[] { "EnableNms!=true" }, IgnoredWhenAll = new[] { "EnableNms!=true" }, ReasonCode = "LOCAL_DEFORMABLE_NMS_ONLY_WHEN_ENABLED")]
[AlgorithmInfo(
    Name = "由粗到精局部可变形匹配",
    CoreApi = "归一化模板候选窗口 -> ORB 金字塔特征配准 -> 单应性种子估计 -> MLS 控制网格局部形变 -> 遮挡与形变量校验 -> NMS (OpenCvSharp)",
    ImplementationStrategy = "先通过归一化相关生成候选窗口，再在多级图像金字塔上由粗到精执行 ORB 特征匹配与初始刚性单应性估计，随后用移动最小二乘（MLS）迭代优化控制网格局部形变、校验遮挡率与形变幅度上限，并对通过验证的多目标应用 IoU 非极大值抑制。",
    TimeComplexity = "O(C*L*(F+M) + C*G*I*P)，其中 C 为候选窗口数，L 为金字塔层数，F/M 为特征与匹配数，G 为网格点数，I 为迭代次数，P 为窗口像素数",
    TypicalLatency = "暂无独立 Golden 基准数据；已由局部可变形匹配算子回归单测覆盖",
    SpaceComplexity = "O(W*H + C*G + F)，另加容量上限为 10 的静态模板金字塔缓存",
    SuitableUseCases = new[]
    {
        "可能发生局部非刚性形变、轻微局部遮挡或多实例共存的富纹理柔性目标（如软包标签、织物、印刷品）。",
        "除匹配分数外还需输出形变矢量场、遮挡掩膜与刚性回退诊断信息的检测流程。"
    },
    UnsuitableUseCases = new[]
    {
        "ORB 角点与纹理支撑不足的纯色或弱纹理模板。",
        "未限制候选数量、金字塔层数与控制网格密度的高帧率严苛实时产线。"
    },
    KnownLimitations = new[]
    {
        "底层采用移动最小二乘（MLS）相似形变模型，沿用 TPSGridSize / TPSLambda 参数名仅作历史兼容。",
        "候选种子生成依赖归一化模板匹配，强重复背景场景建议收紧 ROI 或提高 CandidateThreshold。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持灰度图或彩色图。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像；连接后优先于 TemplatePath 参数实时构建多尺度模板金字塔。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了最优目标控制点形变网格、所有检出目标投影四边形及分数/遮挡率/形变量文本的可视化图像。")]
[OutputPort("MatchResult", "最优匹配结果", PortDataType.Any, Description = "得分最高目标的结构化匹配字典，包含 Score、Position、Corners、OcclusionRate、DeformationMagnitude 等字段。")]
[OutputPort("Matches", "匹配列表", PortDataType.Any, Description = "经阈值校验与可选 NMS 保留的全部目标匹配字典列表（按 Score 降序排列）。")]
[OutputPort("MatchCount", "匹配数量", PortDataType.Integer, Description = "通过形变与遮挡校验并最终保留的有效匹配目标个数。")]
[OutputPort("DeformationField", "形变场", PortDataType.Any, Description = "最优匹配目标的控制网格形变场字典，包含网格尺寸、原始控制点、形变后控制点及位移矢量信息。")]
[OutputPort("OcclusionMask", "遮挡掩膜", PortDataType.Image, Description = "最优匹配目标形变配准后残差超过遮挡像素阈值区域的单通道二值遮挡掩膜图像。")]
[OperatorParam("TemplatePath", "Template Image Path", "file", DefaultValue = "", Description = "离线模板图像文件路径；未连接 Template 输入端口时加载并缓存最多 10 项模板金字塔。")]
[OperatorParam("PyramidLevels", "Pyramid Levels", "int", DefaultValue = 3, Min = 1, Max = 6, Description = "由粗到精特征配准与形变迭代的图像金字塔总层数（1~6 层）。")]
[OperatorParam("TPSGridSize", "Control Grid Size", "int", DefaultValue = 4, Min = 2, Max = 8, Description = "局部形变控制网格单边划分维度（2~8，生成 N×N 均匀控制点网格）。")]
[OperatorParam("TPSLambda", "MLS Smoothing (Legacy TPSLambda)", "double", DefaultValue = 0.01, Min = 0.001, Max = 1.0, Description = "移动最小二乘（MLS）形变平滑正则系数（0.001~1.0），越大形变场越刚性平滑。")]
[OperatorParam("MaxDeformation", "Max Deformation (px)", "double", DefaultValue = 20.0, Min = 5.0, Max = 100.0, Description = "控制点允许偏离刚性基准位置的最大局部形变位移上限（5.0~100.0 px）。")]
[OperatorParam("OcclusionThreshold", "Occlusion Threshold", "double", DefaultValue = 0.3, Min = 0.1, Max = 0.9, Description = "允许目标区域被遮挡的最大像素面积占比阈值（0.1~0.9），超出则判定校验失败。")]
[OperatorParam("MinMatchScore", "Min Match Score", "double", DefaultValue = 0.6, Min = 0.0, Max = 1.0, Description = "接受形变匹配结果为有效目标的最低综合相似度得分阈值（0.0~1.0）。")]
[OperatorParam("EnableFallback", "Enable Fallback to Rigid", "bool", DefaultValue = false, Description = "当局部形变迭代未通过校验时，是否允许回退采用通过验证的刚性单应性匹配结果。")]
[OperatorParam("MaxIterations", "Max Refinement Iterations", "int", DefaultValue = 5, Min = 1, Max = 20, Description = "每个金字塔层级上执行 MLS 控制网格形变优化的最大迭代次数（1~20）。")]
[OperatorParam("ConvergenceThreshold", "Convergence Threshold", "double", DefaultValue = 0.5, Min = 0.1, Max = 5.0, Description = "相邻两次迭代平均灰度残差变化量小于该阈值（0.1~5.0）时提前判定形变收敛。")]
[OperatorParam("MaxMatches", "Maximum Matches", "int", DefaultValue = 5, Min = 1, Max = 20, Description = "单帧最多输出的有效可变形匹配目标数量上限（1~20）。")]
[OperatorParam("CandidateThreshold", "Candidate Seed Threshold", "double", DefaultValue = 0.65, Min = 0.1, Max = 1.0, Description = "初筛阶段归一化相关系数生成候选搜索窗口的种子分数阈值（0.1~1.0）。")]
[OperatorParam("EnableNms", "Enable NMS", "bool", DefaultValue = true, Description = "是否对多个通过校验的候选目标包围框执行非极大值抑制以消除重叠检出。")]
[OperatorParam("NmsThreshold", "NMS IoU Threshold", "double", DefaultValue = 0.35, Min = 0.0, Max = 1.0, Description = "启用 NMS 时抑制重叠候选目标的交并比（IoU）阈值（0.0~1.0）。")]
[OperatorParam("ParallelCandidates", "Parallel Candidate Evaluation", "bool", DefaultValue = true, Description = "是否启用多线程并行评估多个候选窗口的金字塔特征与局部形变。")]
public class LocalDeformableMatchingOperator : OperatorBase
{
    private const int TemplateCacheCapacity = 10;
    private const double OcclusionDifferenceThreshold = 32.0;
    private const int MinPyramidLevelDimension = 8;
    private const int MinNextPyramidLevelDimension = 4;
    public override OperatorType OperatorType => OperatorType.LocalDeformableMatching;

    // Template cache.
    private static readonly Dictionary<string, TemplateData> TemplateCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> TemplateCacheOrder = new();
    private static readonly object CacheLock = new();

    public LocalDeformableMatchingOperator(ILogger<LocalDeformableMatchingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        if (!LocalDeformableMatchingCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!LocalDeformableMatchingCore.TryNormalizeInputPorts(inputs, out _, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        // 获取图像
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var rawSearchImage = imageWrapper.GetMat();
        if (rawSearchImage.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (rawSearchImage.Width > LocalDeformableMatchingCore.MaxCanvasDimension ||
            rawSearchImage.Height > LocalDeformableMatchingCore.MaxCanvasDimension)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Input image dimensions ({rawSearchImage.Width}x{rawSearchImage.Height}) exceed maximum supported size ({LocalDeformableMatchingCore.MaxCanvasDimension})."));
        }

        if (!CheckFloatingFinite(rawSearchImage, "Image", out var floatError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(floatError));
        }

        var pyramidLevels = parameters.PyramidLevels;
        var tpsGridSize = parameters.TpsGridSize;
        var tpsLambda = parameters.TpsLambda;
        var maxDeformation = parameters.MaxDeformation;
        var occlusionThreshold = parameters.OcclusionThreshold;
        var minMatchScore = parameters.MinMatchScore;
        var enableFallback = parameters.EnableFallback;
        var maxIterations = parameters.MaxIterations;
        var convergenceThreshold = parameters.ConvergenceThreshold;
        var maxMatches = parameters.MaxMatches;
        var candidateThreshold = parameters.CandidateThreshold;
        var enableNms = parameters.EnableNms;
        var nmsThreshold = parameters.NmsThreshold;
        var parallelCandidates = parameters.ParallelCandidates;

        using var searchImage = EnsureWorking8U(rawSearchImage);

        // Load template.
        TemplateData? template = null;
        if (TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null)
        {
            var rawTemplateMat = templateWrapper.GetMat();
            if (!rawTemplateMat.Empty())
            {
                if (!CheckFloatingFinite(rawTemplateMat, "Template", out var templateFloatError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(templateFloatError));
                }

                using var workingTemplate = EnsureWorking8U(rawTemplateMat);
                template = BuildTemplatePyramid(workingTemplate, pyramidLevels);
            }
        }
        else if (!string.IsNullOrEmpty(parameters.TemplatePath))
        {
            template = GetOrLoadTemplate(parameters.TemplatePath, pyramidLevels);
        }

        if (template == null)
        {
            return Task.FromResult(CreateFailureOutput(searchImage, "Template not available", 0));
        }

        List<DeformableMatchResult>? candidateResults = null;
        try
        {
            var candidateBudget = Math.Max(maxMatches * 4, 16);
            var candidates = GenerateCandidateWindows(searchImage, template.BaseImage, candidateBudget, candidateThreshold, maxDeformation);
            candidateResults = EvaluateCandidates(
                searchImage, template, candidates, parallelCandidates,
                pyramidLevels, tpsGridSize, tpsLambda, maxDeformation,
                occlusionThreshold, minMatchScore, enableFallback,
                maxIterations, convergenceThreshold, cancellationToken);

            var acceptedMatches = LocalDeformableMatchingCore.SelectAcceptedCandidatesDeterministic(
                candidateResults,
                ToRankingKey,
                ToCoreRect,
                minMatchScore,
                enableNms,
                nmsThreshold,
                maxMatches);

            stopwatch.Stop();

            if (acceptedMatches.Count > 0)
            {
                return Task.FromResult(CreateSuccessOutput(searchImage, acceptedMatches, template, stopwatch.ElapsedMilliseconds));
            }

            var bestFallback = LocalDeformableMatchingCore.SelectBestCandidateDeterministic(
                candidateResults.Where(result => result.IsFallback),
                ToRankingKey);

            if (enableFallback && bestFallback != null)
            {
                return Task.FromResult(CreateFallbackOutput(searchImage, bestFallback, template, stopwatch.ElapsedMilliseconds));
            }

            var failureResult = LocalDeformableMatchingCore.SelectBestCandidateDeterministic(
                candidateResults,
                ToRankingKey) ?? new DeformableMatchResult { FailureReason = "No valid candidate match found" };

            return Task.FromResult(CreateDetailedFailureOutput(searchImage, failureResult, stopwatch.ElapsedMilliseconds));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "Deformable matching failed");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Deformable matching failed: {ex.Message}"));
        }
        finally
        {
            if (candidateResults != null)
            {
                foreach (var result in candidateResults)
                {
                    result.Dispose();
                }
            }

            template.Dispose();
        }
    }

    private DeformableMatchResult PerformCoarseToFineMatching(
        Mat searchImage, TemplateData template, int pyramidLevels, int tpsGridSize,
        double tpsLambda, double maxDeformation, double occlusionThreshold,
        double minMatchScore, int maxIterations, double convergenceThreshold,
        CancellationToken cancellationToken)
    {
        var result = new DeformableMatchResult
        {
            ControlGridSize = tpsGridSize,
            MlsLambda = tpsLambda,
            OcclusionThreshold = occlusionThreshold
        };
        var requestedLevels = Math.Min(pyramidLevels, template.Pyramid.Count);
        if (requestedLevels <= 0)
        {
            result.FailureReason = "Template pyramid is empty.";
            return result;
        }

        // Build the search image pyramid bounded by the template's actual available levels.
        var searchPyramid = BuildImagePyramid(searchImage, requestedLevels);

        // Iterate from coarse to fine using the aligned available levels of both pyramids.
        Mat? currentHomography = null;
        Point2f[]? controlPoints = null;
        Point2f[]? deformedPoints = null;
        var bestVerifiedMatchCount = 0;
        var bestVerifiedInlierRatio = 0.0;
        try
        {
            var effectiveLevels = Math.Min(searchPyramid.Count, template.Pyramid.Count);
            if (effectiveLevels <= 0)
            {
                result.FailureReason = "Image pyramid is empty.";
                return result;
            }

            var currentLevel = effectiveLevels - 1;
            for (var level = currentLevel; level >= 0; level--)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var levelTemplate = template.Pyramid[level];
                var levelSearch = searchPyramid[level];

                // Scale control points to the current pyramid level.
                var scale = Math.Pow(2, level);

                // Feature matching.
                var (matches, templateKpts, searchKpts) = MatchFeaturesAtLevel(
                    levelTemplate.Image, levelSearch, levelTemplate.KeyPoints, levelTemplate.Descriptors);

                if (matches.Count < 10)
                {
                    if (level > 0 && currentHomography == null)
                    {
                        continue;
                    }

                    result.FailureReason = $"Insufficient matches at level {level}: {matches.Count}";
                    result.RigidFallbackResult = TryRigidFallback(
                        levelSearch, levelTemplate, matches, templateKpts, searchKpts);
                    return result;
                }

                // Estimate the initial rigid transform.
                if (currentHomography == null)
                {
                    currentHomography = EstimateRigidTransform(
                        matches, templateKpts, searchKpts, new Size(levelTemplate.Width, levelTemplate.Height), levelSearch.Size(), maxDeformation / scale);
                    if (currentHomography == null)
                    {
                        if (level > 0)
                        {
                            continue;
                        }

                        result.FailureReason = "Failed to estimate initial rigid transform";
                        return result;
                    }
                }

                if (controlPoints == null)
                {
                    // Initialize a uniform control grid matched to the level where registration first succeeds.
                    controlPoints = InitializeControlPoints(
                        levelTemplate.Width, levelTemplate.Height, tpsGridSize);
                }

                // Refine the MLS deformation.
                var levelBaselineDeformedPoints = deformedPoints?.ToArray()
                    ?? Cv2.PerspectiveTransform(controlPoints, currentHomography);
                var iterationDeformedPoints = levelBaselineDeformedPoints.ToArray();
                var iteration = 0;
                var converged = false;
                var prevError = double.MaxValue;
                var bestIterationScore = double.NegativeInfinity;
                var bestIterationError = double.PositiveInfinity;
                Point2f[]? bestIterationDeformedPoints = iterationDeformedPoints.ToArray();

                while (iteration < maxIterations && !converged)
                {
                    // Compute feature correspondences under the current transform.
                    var correspondences = ComputeCorrespondences(
                        matches, templateKpts, searchKpts, controlPoints, iterationDeformedPoints, currentHomography);

                    // Estimate the deformation field (clamp cumulative deformation against level baseline).
                    var refinedDeformedPoints = EstimateTPSDeformation(
                        iterationDeformedPoints, correspondences, tpsLambda, maxDeformation / scale, levelBaselineDeformedPoints);

                    // Apply deformation and compute residual error.
                    var (warpedImage, warpedMask) = ApplyTPSWarp(
                        levelTemplate.Image, controlPoints, refinedDeformedPoints, levelSearch.Size());

                    // Compute match score and occlusion.
                    var (score, occlusionMask, meanError, _) = ComputeMatchScoreAndOcclusion(
                        warpedImage, warpedMask, levelSearch, occlusionThreshold);

                    if (score > bestIterationScore || (Math.Abs(score - bestIterationScore) < 1e-6 && meanError < bestIterationError))
                    {
                        bestIterationScore = score;
                        bestIterationError = meanError;
                        bestIterationDeformedPoints = refinedDeformedPoints.ToArray();
                    }

                    if (iteration > 0 && Math.Abs(prevError - meanError) < convergenceThreshold)
                    {
                        converged = true;
                    }

                    iterationDeformedPoints = refinedDeformedPoints;
                    prevError = meanError;
                    iteration++;

                    warpedImage.Dispose();
                    warpedMask.Dispose();
                    occlusionMask.Dispose();
                }

                if (bestIterationDeformedPoints != null)
                {
                    deformedPoints = bestIterationDeformedPoints;
                }

                bestVerifiedMatchCount = Math.Max(bestVerifiedMatchCount, matches.Count);
                bestVerifiedInlierRatio = Math.Max(bestVerifiedInlierRatio, matches.Count / (double)Math.Max(1, levelTemplate.KeyPoints.Length));

                // Upsample to the next pyramid level (scaling points and homography S * H * S^-1 coherently).
                if (level > 0)
                {
                    controlPoints = UpsampleControlPoints(controlPoints, 2.0);
                    if (deformedPoints != null)
                    {
                        deformedPoints = UpsampleControlPoints(deformedPoints, 2.0);
                    }

                    if (currentHomography != null && !currentHomography.Empty())
                    {
                        ScaleHomographyInPlace(currentHomography, 2.0);
                    }
                }
            }

            // Final verification.
            if (currentHomography != null && controlPoints != null && deformedPoints != null)
            {
                var (finalScore, finalOcclusionMask, finalOcclusionRate, finalDeformation) = ValidateFinalMatch(
                    searchImage,
                    template.BaseImage,
                    controlPoints,
                    deformedPoints,
                    currentHomography,
                    occlusionThreshold);

                result.OcclusionThreshold = occlusionThreshold;
                result.OcclusionRate = finalOcclusionRate;
                result.IsSuccess = finalScore >= minMatchScore && finalOcclusionRate <= occlusionThreshold;
                result.VerificationPassed = result.IsSuccess;
                result.Score = finalScore;
                result.VerificationScore = result.IsSuccess ? finalScore : 0.0;
                result.InlierCount = bestVerifiedMatchCount;
                result.InlierRatio = Math.Clamp(bestVerifiedInlierRatio, 0.0, 1.0);
                result.DeformationMagnitude = finalDeformation;
                result.ControlPoints = controlPoints;
                result.DeformedPoints = deformedPoints;
                result.Homography = currentHomography;
                currentHomography = null;
                result.OcclusionMask = finalOcclusionMask;

                if (!result.IsSuccess)
                {
                    result.FailureReason = finalOcclusionRate > occlusionThreshold
                        ? $"Occlusion rate {finalOcclusionRate:F3} exceeded threshold {occlusionThreshold:F3}"
                        : $"Final score {finalScore:F3} below threshold {minMatchScore}";
                }
            }
            else
            {
                result.FailureReason = "Failed to compute deformation field";
            }

            return result;
        }
        finally
        {
            currentHomography?.Dispose();
            foreach (var level in searchPyramid)
            {
                level.Dispose();
            }
        }
    }

    private List<CandidateWindow> GenerateCandidateWindows(Mat searchImage, Mat templateImage, int maxMatches, double candidateThreshold, double maxDeformation)
    {
        var candidates = new List<CandidateWindow>();
        if (searchImage.Empty() || templateImage.Empty())
        {
            return candidates;
        }

        using var searchGray = OperatorImageDepthHelper.EnsureSingleChannelGray(searchImage);
        using var templateGray = OperatorImageDepthHelper.EnsureSingleChannelGray(templateImage);

        if (searchGray.Width < templateGray.Width || searchGray.Height < templateGray.Height)
        {
            candidates.Add(new CandidateWindow(new Rect(0, 0, searchImage.Width, searchImage.Height), new Rect(0, 0, searchImage.Width, searchImage.Height), 1.0));
            return candidates;
        }

        using var response = new Mat();
        Cv2.MatchTemplate(searchGray, templateGray, response, TemplateMatchModes.CCoeffNormed);
        using var working = response.Clone();

        var padding = (int)Math.Ceiling(Math.Max(templateGray.Width, templateGray.Height) * 0.15 + maxDeformation);
        while (candidates.Count < maxMatches)
        {
            Cv2.MinMaxLoc(working, out _, out var maxVal, out _, out var maxLoc);
            if (maxVal < candidateThreshold)
            {
                break;
            }

            var center = new Point(
                maxLoc.X + templateGray.Width / 2,
                maxLoc.Y + templateGray.Height / 2);
            var proposal = new Rect(maxLoc.X, maxLoc.Y, templateGray.Width, templateGray.Height);
            var roi = BuildCandidateRoi(center, templateGray.Size(), searchImage.Size(), padding);
            candidates.Add(new CandidateWindow(roi, proposal, maxVal));

            var suppressX = Math.Max(0, maxLoc.X - templateGray.Width / 2);
            var suppressY = Math.Max(0, maxLoc.Y - templateGray.Height / 2);
            var suppressW = Math.Min(working.Width - suppressX, Math.Max(1, templateGray.Width));
            var suppressH = Math.Min(working.Height - suppressY, Math.Max(1, templateGray.Height));
            using var suppression = new Mat(working, new Rect(suppressX, suppressY, suppressW, suppressH));
            suppression.SetTo(Scalar.All(-1.0));
        }

        if (candidates.Count == 0)
        {
            candidates.Add(new CandidateWindow(new Rect(0, 0, searchImage.Width, searchImage.Height), new Rect(0, 0, templateImage.Width, templateImage.Height), 0));
        }

        return candidates;
    }

    private List<DeformableMatchResult> EvaluateCandidates(
        Mat searchImage,
        TemplateData template,
        IReadOnlyList<CandidateWindow> candidates,
        bool parallelCandidates,
        int pyramidLevels,
        int tpsGridSize,
        double tpsLambda,
        double maxDeformation,
        double occlusionThreshold,
        double minMatchScore,
        bool enableFallback,
        int maxIterations,
        double convergenceThreshold,
        CancellationToken cancellationToken)
    {
        var results = new List<DeformableMatchResult>();
        var sync = new object();

        void Evaluate(CandidateWindow candidate, int candidateIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var localSearch = new Mat(searchImage, candidate.Roi);
            var localResult = PerformCoarseToFineMatching(
                localSearch, template, pyramidLevels, tpsGridSize, tpsLambda, maxDeformation,
                occlusionThreshold, minMatchScore, maxIterations, convergenceThreshold, cancellationToken);

            localResult.CandidateIndex = candidateIndex;
            localResult.CandidateScore = candidate.Score;
            OffsetResultToGlobal(localResult, template, candidate.Roi);

            if (!localResult.IsSuccess && enableFallback && localResult.RigidFallbackResult != null)
            {
                PromoteFallback(localResult, candidate.Roi);
            }

            lock (sync)
            {
                results.Add(localResult);
            }
        }

        if (parallelCandidates && candidates.Count > 1)
        {
            Parallel.For(0, candidates.Count, new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, candidates.Count)
            }, index => Evaluate(candidates[index], index));
        }
        else
        {
            for (var index = 0; index < candidates.Count; index++)
            {
                Evaluate(candidates[index], index);
            }
        }

        results.Sort(static (left, right) => left.CandidateIndex.CompareTo(right.CandidateIndex));
        return results;
    }

    private static Rect BuildCandidateRoi(Point center, Size templateSize, Size imageSize, int padding)
    {
        var x = Math.Max(0, center.X - templateSize.Width / 2 - padding);
        var y = Math.Max(0, center.Y - templateSize.Height / 2 - padding);
        var right = Math.Min(imageSize.Width, center.X + templateSize.Width / 2 + padding);
        var bottom = Math.Min(imageSize.Height, center.Y + templateSize.Height / 2 + padding);

        return new Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }

    private static void OffsetResultToGlobal(DeformableMatchResult result, TemplateData template, Rect roi)
    {
        if (result.ControlPoints != null)
        {
            result.ControlPoints = result.ControlPoints
                .Select(point => new Point2f(point.X + roi.X, point.Y + roi.Y))
                .ToArray();
        }

        if (result.DeformedPoints != null)
        {
            result.DeformedPoints = result.DeformedPoints
                .Select(point => new Point2f(point.X + roi.X, point.Y + roi.Y))
                .ToArray();
        }

        if (result.Homography != null && !result.Homography.Empty())
        {
            var corners = new[]
            {
                new Point2f(0, 0),
                new Point2f(template.Width, 0),
                new Point2f(template.Width, template.Height),
                new Point2f(0, template.Height)
            };
            result.Corners = Cv2.PerspectiveTransform(corners, result.Homography)
                .Select(point => new Point2f(point.X + roi.X, point.Y + roi.Y))
                .ToArray();
        }

        if (result.Corners != null && result.Corners.Length > 0)
        {
            result.BoundingBox = ComputeBoundingBox(result.Corners);
        }
    }

    private static void PromoteFallback(DeformableMatchResult result, Rect roi)
    {
        var fallback = result.RigidFallbackResult;
        if (fallback == null || !fallback.VerificationPassed)
        {
            return;
        }

        result.IsSuccess = true;
        result.IsFallback = true;
        result.VerificationPassed = true;
        result.Score = fallback.Score;
        result.VerificationScore = fallback.VerificationScore;
        result.InlierCount = fallback.InlierCount;
        result.InlierRatio = fallback.InlierRatio;
        result.OcclusionRate = 0.0;
        result.Corners = fallback.Corners
            .Select(point => new Point2f(point.X + roi.X, point.Y + roi.Y))
            .ToArray();
        result.BoundingBox = ComputeBoundingBox(result.Corners);
        result.FailureReason = string.Empty;
    }

    private static List<DeformableMatchResult> ApplyNms(List<DeformableMatchResult> matches, double iouThreshold, int maxMatches)
    {
        var selected = new List<DeformableMatchResult>();
        foreach (var match in matches.OrderByDescending(m => m.Score))
        {
            var overlaps = selected.Any(existing => ComputeIoU(existing.BoundingBox, match.BoundingBox) > iouThreshold);
            if (!overlaps)
            {
                selected.Add(match);
            }

            if (selected.Count >= maxMatches)
            {
                break;
            }
        }

        return selected;
    }

    private static Rect ComputeBoundingBox(Point2f[] corners)
    {
        if (corners.Length == 0)
        {
            return new Rect(0, 0, 0, 0);
        }

        var minX = (int)Math.Floor(corners.Min(point => point.X));
        var minY = (int)Math.Floor(corners.Min(point => point.Y));
        var maxX = (int)Math.Ceiling(corners.Max(point => point.X));
        var maxY = (int)Math.Ceiling(corners.Max(point => point.Y));
        return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }

    private static double ComputeIoU(Rect a, Rect b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.Right, b.Right);
        var y2 = Math.Min(a.Bottom, b.Bottom);

        var intersectionWidth = Math.Max(0, x2 - x1);
        var intersectionHeight = Math.Max(0, y2 - y1);
        var intersection = intersectionWidth * intersectionHeight;
        if (intersection <= 0)
        {
            return 0;
        }

        var union = a.Width * a.Height + b.Width * b.Height - intersection;
        return union <= 0 ? 0 : intersection / (double)union;
    }

    private static DeformableMatchResult CreateSeedFallbackMatch(CandidateWindow candidate, TemplateData template)
    {
        var corners = new[]
        {
            new Point2f(candidate.Proposal.Left, candidate.Proposal.Top),
            new Point2f(candidate.Proposal.Right, candidate.Proposal.Top),
            new Point2f(candidate.Proposal.Right, candidate.Proposal.Bottom),
            new Point2f(candidate.Proposal.Left, candidate.Proposal.Bottom)
        };

        return new DeformableMatchResult
        {
            IsSuccess = true,
            IsFallback = true,
            Score = candidate.Score,
            CandidateScore = candidate.Score,
            Corners = corners,
            BoundingBox = candidate.Proposal,
            FailureReason = string.Empty
        };
    }

    internal static bool CanDownsamplePyramidLevel(int width, int height)
    {
        if (width <= MinPyramidLevelDimension || height <= MinPyramidLevelDimension)
        {
            return false;
        }

        var nextWidth = (width + 1) / 2;
        var nextHeight = (height + 1) / 2;
        return nextWidth >= MinNextPyramidLevelDimension && nextHeight >= MinNextPyramidLevelDimension;
    }

    private TemplateData BuildTemplatePyramid(Mat templateImage, int levels)
    {
        var data = new TemplateData
        {
            BaseImage = templateImage.Clone(),
            Width = templateImage.Width,
            Height = templateImage.Height,
            Pyramid = new List<PyramidLevel>()
        };

        var currentImage = templateImage.Clone();
        try
        {
            for (var i = 0; i < levels; i++)
            {
                using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(currentImage);

                // 提取特征
                using var orb = ORB.Create(1000, 1.2f, 8);
                KeyPoint[] keypoints;
                Mat? descriptors = new Mat();
                Mat? levelImage = null;
                try
                {
                    orb.DetectAndCompute(gray, null, out keypoints, descriptors);
                    levelImage = currentImage.Clone();
                    data.Pyramid.Add(new PyramidLevel
                    {
                        Image = levelImage,
                        KeyPoints = keypoints,
                        Descriptors = descriptors,
                        Width = levelImage.Width,
                        Height = levelImage.Height,
                        Scale = Math.Pow(2, i)
                    });
                    levelImage = null;
                    descriptors = null;
                }
                finally
                {
                    levelImage?.Dispose();
                    descriptors?.Dispose();
                }

                // Downsample only while dimensions remain safely above the pyramid floor.
                if (i < levels - 1)
                {
                    if (!CanDownsamplePyramidLevel(currentImage.Width, currentImage.Height))
                    {
                        break;
                    }

                    var nextImage = new Mat();
                    try
                    {
                        Cv2.PyrDown(currentImage, nextImage);
                    }
                    catch
                    {
                        nextImage.Dispose();
                        throw;
                    }

                    currentImage.Dispose();
                    currentImage = nextImage;
                }
            }
        }
        catch
        {
            data.Dispose();
            throw;
        }
        finally
        {
            currentImage.Dispose();
        }

        return data;
    }

    private List<Mat> BuildImagePyramid(Mat image, int levels)
    {
        var pyramid = new List<Mat>();
        try
        {
            pyramid.Add(image.Clone());
            var current = pyramid[0];

            for (var i = 1; i < levels; i++)
            {
                if (!CanDownsamplePyramidLevel(current.Width, current.Height))
                {
                    break;
                }

                var next = new Mat();
                try
                {
                    Cv2.PyrDown(current, next);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }

                pyramid.Add(next);
                current = next;
            }

            return pyramid;
        }
        catch
        {
            foreach (var level in pyramid)
            {
                level.Dispose();
            }

            throw;
        }
    }

    private Point2f[] InitializeControlPoints(int width, int height, int gridSize)
    {
        var points = new List<Point2f>();
        var stepX = width / (gridSize - 1.0);
        var stepY = height / (gridSize - 1.0);

        for (int y = 0; y < gridSize; y++)
        {
            for (int x = 0; x < gridSize; x++)
            {
                var px = (float)(x * stepX);
                var py = (float)(y * stepY);
                // 边界处理
                if (x == gridSize - 1)
                    px = width;
                if (y == gridSize - 1)
                    py = height;
                points.Add(new Point2f(px, py));
            }
        }

        return points.ToArray();
    }

    private (List<DMatch> matches, KeyPoint[] templateKpts, KeyPoint[] searchKpts) MatchFeaturesAtLevel(
        Mat templateImage, Mat searchImage, KeyPoint[] templateKpts, Mat templateDesc)
    {
        // Extract search image features.
        using var graySearch = OperatorImageDepthHelper.EnsureSingleChannelGray(searchImage);

        using var orb = ORB.Create(1000, 1.2f, 8);
        KeyPoint[] searchKpts;
        Mat searchDesc = new Mat();
        orb.DetectAndCompute(graySearch, null, out searchKpts, searchDesc);

        if (templateDesc.Empty() || searchDesc.Empty())
        {
            searchDesc.Dispose();
            return (new List<DMatch>(), templateKpts, searchKpts);
        }

        // KNN matching.
        using var matcher = new BFMatcher(NormTypes.Hamming, crossCheck: false);
        var knnMatches = matcher.KnnMatch(templateDesc, searchDesc, k: 2);

        var goodMatches = new List<DMatch>();
        foreach (var match in knnMatches)
        {
            if (match.Length >= 2 && match[0].Distance < 0.75 * match[1].Distance)
            {
                goodMatches.Add(match[0]);
            }
        }

        if (goodMatches.Count < 4)
        {
            goodMatches.Clear();
            using var crossCheckMatcher = new BFMatcher(NormTypes.Hamming, crossCheck: true);
            goodMatches.AddRange(crossCheckMatcher.Match(templateDesc, searchDesc)
                .OrderBy(match => match.Distance)
                .Take(200));
        }

        searchDesc.Dispose();
        return (goodMatches, templateKpts, searchKpts);
    }

    private Mat? EstimateRigidTransform(List<DMatch> matches, KeyPoint[] templateKpts,
        KeyPoint[] searchKpts, Size templateSize, Size searchImageSize, double maxDeformation)
    {
        if (matches.Count < 4)
        {
            return null;
        }

        var srcPoints = matches.Select(m => templateKpts[m.QueryIdx].Pt).ToArray();
        var dstPoints = matches.Select(m => searchKpts[m.TrainIdx].Pt).ToArray();
        var verified = HomographyVerificationHelper.TryEstimateAndVerify(
            srcPoints,
            dstPoints,
            templateSize,
            searchImageSize,
            Math.Max(2.0, Math.Min(6.0, maxDeformation)),
            minMatchCount: 4,
            minInliers: 4,
            minInlierRatio: 0.10,
            out var homography,
            out _,
            out _);

        if (verified && homography != null && !homography.Empty())
        {
            return homography;
        }

        homography?.Dispose();
        return null;
    }

    private (Point2f[] templatePts, Point2f[] searchPts) ComputeCorrespondences(
        List<DMatch> matches, KeyPoint[] templateKpts, KeyPoint[] searchKpts,
        Point2f[] controlPoints, Point2f[] currentDeformedPoints, Mat homography)
    {
        var templatePts = matches.Select(m => templateKpts[m.QueryIdx].Pt).ToArray();
        var searchPts = matches.Select(m => searchKpts[m.TrainIdx].Pt).ToArray();

        if (currentDeformedPoints.Length == controlPoints.Length &&
            LocalDeformableMovingLeastSquaresHelper.TryCreate(
                controlPoints,
                currentDeformedPoints,
                1e-3,
                out var currentModel,
                out _))
        {
            var projectedTemplatePts = currentModel!.MapForward(templatePts);
            return (projectedTemplatePts, searchPts);
        }

        return AddDeformationAnchors(templatePts, searchPts, controlPoints, homography);
    }

    private Point2f[] EstimateTPSDeformation(Point2f[] controlPoints,
        (Point2f[] templatePts, Point2f[] searchPts) correspondences,
        double lambda, double maxDeformation, Point2f[]? clampReferencePoints = null)
    {
        if (!LocalDeformableMovingLeastSquaresHelper.TryCreate(
                correspondences.templatePts,
                correspondences.searchPts,
                Math.Max(1e-4, lambda),
                out var model,
                out _))
        {
            return controlPoints.ToArray();
        }

        var referencePoints = clampReferencePoints != null && clampReferencePoints.Length == controlPoints.Length
            ? clampReferencePoints
            : controlPoints;

        return model!.MapForward(controlPoints)
            .Select((point, index) =>
            {
                var dx = point.X - referencePoints[index].X;
                var dy = point.Y - referencePoints[index].Y;
                var magnitude = Math.Sqrt((dx * dx) + (dy * dy));
                if (magnitude <= maxDeformation || magnitude <= 1e-6)
                {
                    return point;
                }

                var scale = maxDeformation / magnitude;
                return new Point2f(
                    referencePoints[index].X + (float)(dx * scale),
                    referencePoints[index].Y + (float)(dy * scale));
            })
            .ToArray();
    }

    private (Mat warpedImage, Mat mask) ApplyTPSWarp(Mat templateImage, Point2f[] controlPoints,
        Point2f[] deformedPoints, Size outputSize)
    {
        if (!LocalDeformableMovingLeastSquaresHelper.TryCreate(
                controlPoints,
                deformedPoints,
                1e-3,
                out var model,
                out _))
        {
            return (new Mat(), new Mat(outputSize, MatType.CV_8UC1, Scalar.All(0)));
        }

        return model!.Warp(templateImage, outputSize);
    }

    private (double score, Mat occlusionMask, double meanError, double occlusionRate) ComputeMatchScoreAndOcclusion(
        Mat warpedImage, Mat warpedMask, Mat searchImage, double occlusionThreshold)
    {
        using var grayWarped = OperatorImageDepthHelper.EnsureSingleChannelGray(warpedImage);
        using var graySearch = OperatorImageDepthHelper.EnsureSingleChannelGray(searchImage);
        using var diff = new Mat();
        Cv2.Absdiff(grayWarped, graySearch, diff);

        using var rawOcclusion = new Mat();
        Cv2.Threshold(diff, rawOcclusion, OcclusionDifferenceThreshold, 255, ThresholdTypes.Binary);
        var occlusionMask = new Mat(warpedMask.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.BitwiseAnd(rawOcclusion, warpedMask, occlusionMask);

        using var invertedOcclusion = new Mat();
        Cv2.BitwiseNot(occlusionMask, invertedOcclusion);
        using var visibleMask = new Mat();
        Cv2.BitwiseAnd(invertedOcclusion, warpedMask, visibleMask);

        var visiblePixels = Cv2.CountNonZero(visibleMask);
        if (visiblePixels == 0)
        {
            return (0, occlusionMask, double.PositiveInfinity, 1.0);
        }

        var occlusionRate = ComputeOcclusionRate(occlusionMask, warpedMask);
        var normalizedCorrelation = (ComputeMaskedCorrelation(grayWarped, graySearch, visibleMask) + 1.0) * 0.5;
        var meanError = diff.Mean(visibleMask).Val0;
        var visibleRatio = visiblePixels / (double)Math.Max(1, Cv2.CountNonZero(warpedMask));
        var errorScore = 1.0 - Math.Clamp(meanError / 255.0, 0.0, 1.0);
        var baseScore = Math.Clamp((normalizedCorrelation * 0.7) + (visibleRatio * 0.2) + (errorScore * 0.1), 0.0, 1.0);
        var occlusionPenalty = occlusionRate <= occlusionThreshold
            ? 1.0
            : Math.Max(0.0, 1.0 - ((occlusionRate - occlusionThreshold) / Math.Max(1e-6, 1.0 - occlusionThreshold)));
        var score = Math.Clamp(baseScore * occlusionPenalty, 0.0, 1.0);
        return (score, occlusionMask, meanError, occlusionRate);
    }

    private Point2f[] UpsampleControlPoints(Point2f[] points, double factor)
    {
        return points.Select(p => new Point2f(p.X * (float)factor, p.Y * (float)factor)).ToArray();
    }

    private (double score, Mat mask, double occlusionRate, double deformation) ValidateFinalMatch(Mat searchImage, Mat templateImage,
        Point2f[] controlPoints, Point2f[] deformedPoints, Mat homography, double occlusionThreshold)
    {
        var (warped, mask) = ApplyTPSWarp(templateImage, controlPoints, deformedPoints, searchImage.Size());
        var (score, occlusionMask, _, occlusionRate) = ComputeMatchScoreAndOcclusion(warped, mask, searchImage, occlusionThreshold);

        var rigidReference = homography != null && !homography.Empty() && controlPoints.Length > 0
            ? Cv2.PerspectiveTransform(controlPoints, homography)
            : controlPoints;
        var deformation = 0.0;
        var validCount = 0;
        for (var index = 0; index < controlPoints.Length; index++)
        {
            var refPt = index < rigidReference.Length && float.IsFinite(rigidReference[index].X) && float.IsFinite(rigidReference[index].Y)
                ? rigidReference[index]
                : controlPoints[index];
            var dx = deformedPoints[index].X - refPt.X;
            var dy = deformedPoints[index].Y - refPt.Y;
            var mag = Math.Sqrt((dx * dx) + (dy * dy));
            if (double.IsFinite(mag))
            {
                deformation += mag;
                validCount++;
            }
        }

        deformation /= Math.Max(1, validCount);
        warped.Dispose();
        mask.Dispose();
        return (score, occlusionMask, occlusionRate, deformation);
    }

    private static void ScaleHomographyInPlace(Mat homography, double scale)
    {
        if (homography.Rows != 3 || homography.Cols != 3 || scale <= 0.0)
        {
            return;
        }

        if (homography.Type() == MatType.CV_64FC1)
        {
            homography.Set(0, 2, homography.At<double>(0, 2) * scale);
            homography.Set(1, 2, homography.At<double>(1, 2) * scale);
            homography.Set(2, 0, homography.At<double>(2, 0) / scale);
            homography.Set(2, 1, homography.At<double>(2, 1) / scale);
        }
        else if (homography.Type() == MatType.CV_32FC1)
        {
            homography.Set(0, 2, (float)(homography.At<float>(0, 2) * scale));
            homography.Set(1, 2, (float)(homography.At<float>(1, 2) * scale));
            homography.Set(2, 0, (float)(homography.At<float>(2, 0) / scale));
            homography.Set(2, 1, (float)(homography.At<float>(2, 1) / scale));
        }
    }

    private double ComputeOcclusionRate(Mat occlusionMask, Mat supportMask)
    {
        var total = Math.Max(1.0, Cv2.CountNonZero(supportMask));
        return Cv2.CountNonZero(occlusionMask) / total;
    }

    private static (Point2f[] templatePts, Point2f[] searchPts) AddDeformationAnchors(
        Point2f[] templatePts,
        Point2f[] searchPts,
        Point2f[] controlPoints,
        Mat homography)
    {
        var mergedTemplate = templatePts.ToList();
        var mergedSearch = searchPts.ToList();
        var projectedControls = Cv2.PerspectiveTransform(controlPoints, homography);
        for (var index = 0; index < controlPoints.Length; index++)
        {
            var controlPoint = controlPoints[index];
            if (mergedTemplate.Any(existing => Math.Abs(existing.X - controlPoint.X) < 1e-3 && Math.Abs(existing.Y - controlPoint.Y) < 1e-3))
            {
                continue;
            }

            mergedTemplate.Add(controlPoint);
            mergedSearch.Add(projectedControls[index]);
        }

        return (mergedTemplate.ToArray(), mergedSearch.ToArray());
    }
    internal static unsafe double ComputeMaskedCorrelation(Mat warpedGray, Mat searchGray, Mat visibleMask)
    {
        if (visibleMask.Empty() || warpedGray.Empty() || searchGray.Empty() ||
            visibleMask.Type() != MatType.CV_8UC1 ||
            warpedGray.Type() != MatType.CV_8UC1 ||
            searchGray.Type() != MatType.CV_8UC1 ||
            warpedGray.Size() != visibleMask.Size() ||
            searchGray.Size() != visibleMask.Size())
        {
            return 0;
        }

        var roi = Cv2.BoundingRect(visibleMask);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return 0;
        }

        var maskStep = visibleMask.Step();
        var warpedStep = warpedGray.Step();
        var searchStep = searchGray.Step();
        var maskBase = (byte*)visibleMask.Data;
        var warpedBase = (byte*)warpedGray.Data;
        var searchBase = (byte*)searchGray.Data;

        var yEnd = roi.Y + roi.Height;
        var xEnd = roi.X + roi.Width;

        var sumWarped = 0.0;
        var sumSearch = 0.0;
        var count = 0;
        for (var y = roi.Y; y < yEnd; y++)
        {
            var maskRow = maskBase + (y * maskStep);
            var warpedRow = warpedBase + (y * warpedStep);
            var searchRow = searchBase + (y * searchStep);
            for (var x = roi.X; x < xEnd; x++)
            {
                if (maskRow[x] == 0)
                {
                    continue;
                }

                sumWarped += warpedRow[x];
                sumSearch += searchRow[x];
                count++;
            }
        }

        if (count == 0)
        {
            return 0;
        }

        var meanWarped = sumWarped / count;
        var meanSearch = sumSearch / count;
        var numerator = 0.0;
        var denomWarped = 0.0;
        var denomSearch = 0.0;
        for (var y = roi.Y; y < yEnd; y++)
        {
            var maskRow = maskBase + (y * maskStep);
            var warpedRow = warpedBase + (y * warpedStep);
            var searchRow = searchBase + (y * searchStep);
            for (var x = roi.X; x < xEnd; x++)
            {
                if (maskRow[x] == 0)
                {
                    continue;
                }

                var centeredWarped = warpedRow[x] - meanWarped;
                var centeredSearch = searchRow[x] - meanSearch;
                numerator += centeredWarped * centeredSearch;
                denomWarped += centeredWarped * centeredWarped;
                denomSearch += centeredSearch * centeredSearch;
            }
        }

        GC.KeepAlive(visibleMask);
        GC.KeepAlive(warpedGray);
        GC.KeepAlive(searchGray);
        return denomWarped <= 1e-6 || denomSearch <= 1e-6 ? 0 : Math.Clamp(numerator / Math.Sqrt(denomWarped * denomSearch), -1.0, 1.0);
    }

    private RigidFallbackResult? TryRigidFallback(Mat searchImage, PyramidLevel templateLevel,
        List<DMatch> matches, KeyPoint[] templateKpts, KeyPoint[] searchKpts)
    {
        if (matches.Count < 4)
            return null;

        var srcPoints = matches.Select(m => templateKpts[m.QueryIdx].Pt).ToArray();
        var dstPoints = matches.Select(m => searchKpts[m.TrainIdx].Pt).ToArray();

        var verified = HomographyVerificationHelper.TryEstimateAndVerify(
            srcPoints,
            dstPoints,
            new Size(templateLevel.Width, templateLevel.Height),
            searchImage.Size(),
            3.0,
            minMatchCount: 4,
            minInliers: 4,
            minInlierRatio: 0.10,
            out var homography,
            out var transformedCorners,
            out var metrics);

        // Compute score.
#if false
        var corners = new[]
        {
            new Point2f(0, 0),
            new Point2f(templateLevel.Width, 0),
            new Point2f(templateLevel.Width, templateLevel.Height),
            new Point2f(0, templateLevel.Height)
        };

        var transformedCorners = Cv2.PerspectiveTransform(corners, homography);
#endif

        return new RigidFallbackResult
        {
            VerificationPassed = verified,
            FailureReason = metrics.FailureReason,
            InlierRatio = metrics.InlierRatio,
            VerificationScore = HomographyVerificationHelper.ComputeVerificationScore(metrics, 3.0),
            Homography = homography ?? new Mat(),
            Corners = transformedCorners,
            InlierCount = metrics.InlierCount,
            Score = HomographyVerificationHelper.ComputeVerificationScore(metrics, 3.0)
        };
    }

    private TemplateData? GetOrLoadTemplate(string path, int pyramidLevels)
    {
        var cacheKey = BuildTemplateCacheKey(path, pyramidLevels);
        lock (CacheLock)
        {
            if (TemplateCache.TryGetValue(cacheKey, out var cached))
            {
                TouchTemplateCacheEntry(cacheKey, cached);
                return cached.Clone();
            }
        }

        if (!File.Exists(path))
            return null;

        using var img = Cv2.ImRead(path, ImreadModes.Color);
        if (img.Empty())
            return null;

        var template = BuildTemplatePyramid(img, pyramidLevels);

        lock (CacheLock)
        {
            if (TemplateCache.TryGetValue(cacheKey, out var existing))
            {
                template.Dispose();
                TouchTemplateCacheEntry(cacheKey, existing);
                return existing.Clone();
            }

            while (TemplateCache.Count >= TemplateCacheCapacity)
            {
                var oldest = TemplateCacheOrder.First?.Value;
                if (oldest == null)
                {
                    break;
                }

                if (TemplateCache.Remove(oldest, out var evicted))
                {
                    TemplateCacheOrder.RemoveFirst();
                    evicted.Dispose();
                }
            }

            template.OrderNode = TemplateCacheOrder.AddLast(cacheKey);
            TemplateCache[cacheKey] = template;
            return template.Clone();
        }
    }

    private OperatorExecutionOutput CreateSuccessOutput(Mat image, IReadOnlyList<DeformableMatchResult> matches,
        TemplateData template, long processingTime)
    {
        var bestMatch = matches[0];
        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(image);

        // Draw the deformation grid.
        if (bestMatch.ControlPoints != null && bestMatch.DeformedPoints != null)
        {
            DrawDeformationGrid(resultImage, bestMatch.ControlPoints, bestMatch.DeformedPoints, new Scalar(0, 255, 0));
        }

        for (var index = 0; index < matches.Count; index++)
        {
            var match = matches[index];
            var corners = match.Corners;
            if (corners == null || corners.Length != 4)
            {
                continue;
            }

            var color = index == 0 ? new Scalar(0, 255, 0) : new Scalar(0, 165, 255);
            for (int i = 0; i < 4; i++)
            {
                DrawLineSafe(resultImage, corners[i], corners[(i + 1) % 4], color, index == 0 ? 2 : 1);
            }
        }

        // Draw diagnostic text.
        Cv2.PutText(resultImage, $"Matches: {matches.Count}", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
        Cv2.PutText(resultImage, $"Best Score: {bestMatch.Score:F3}", new Point(10, 60),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
        Cv2.PutText(resultImage, $"Best Occlusion: {bestMatch.OcclusionRate:P1}", new Point(10, 90),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
        Cv2.PutText(resultImage, $"Best Deformation: {bestMatch.DeformationMagnitude:F1}px", new Point(10, 120),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);

        var serializedMatches = matches.Select(BuildMatchPayload).ToList();
        var bestPayload = serializedMatches[0];

        var resultData = new Dictionary<string, object>
        {
            { "IsMatch", true },
            { "Score", bestMatch.Score },
            { "FailureReason", string.Empty },
            { "VerificationPassed", bestMatch.VerificationPassed || bestMatch.IsFallback },
            { "OcclusionRate", bestMatch.OcclusionRate },
            { "OcclusionThreshold", bestMatch.OcclusionThreshold },
            { "DeformationMagnitude", bestMatch.DeformationMagnitude },
            { "InlierCount", bestMatch.InlierCount },
            { "InlierRatio", bestMatch.InlierRatio },
            { "ControlPoints", bestMatch.ControlPoints?.Select(p => new Position(p.X, p.Y)).ToList() ?? new List<Position>() },
            { "ProcessingTimeMs", processingTime },
            { "Method", bestMatch.IsFallback ? "Rigid_Fallback" : "MLS_Deformable" },
            { "DeformationModel", bestMatch.IsFallback ? "RigidHomography" : "MovingLeastSquaresSimilarity" },
            { "LegacyParameterCompatibility", CreateLegacyParameterCompatibilityPayload(bestMatch) },
            { "MatchCount", matches.Count },
            { "Matches", serializedMatches },
            { "MatchResult", bestPayload },
            { "DeformationField", CreateDeformationFieldPayload(bestMatch) },
            { "Message", matches.Count > 1 ? "Multi-target MLS deformable matching successful" : "MLS deformable match successful" }
        };

        if (bestMatch.OcclusionMask != null && !bestMatch.OcclusionMask.Empty())
        {
            resultData["OcclusionMask"] = new ImageWrapper(bestMatch.OcclusionMask.Clone());
        }

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, resultData));
    }

    private OperatorExecutionOutput CreateFallbackOutput(Mat image, DeformableMatchResult result,
        TemplateData template, long processingTime)
    {
        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(image);
        var fallback = result.RigidFallbackResult;

        if (fallback != null && fallback.Corners.Length == 4)
        {
            // Draw rigid transform fallback result.
            for (int i = 0; i < 4; i++)
            {
                DrawLineSafe(resultImage, fallback.Corners[i], fallback.Corners[(i + 1) % 4], new Scalar(0, 165, 255), 2);
            }
        }

        Cv2.PutText(resultImage, "FALLBACK: Rigid Transform", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 165, 255), 2);
        Cv2.PutText(resultImage, $"Score: {fallback?.Score:F3}", new Point(10, 60),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 165, 255), 2);

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "IsMatch", true },
            { "Score", result.Score },
            { "Method", "Rigid_Fallback" },
            { "DeformationModel", "RigidHomography" },
            { "FailureReason", string.Empty },
            { "VerificationPassed", true },
            { "MatchCount", 1 },
            { "InlierCount", fallback?.InlierCount ?? 0 },
            { "InlierRatio", fallback?.InlierRatio ?? 0.0 },
            { "OcclusionRate", result.OcclusionRate },
            { "OcclusionThreshold", result.OcclusionThreshold },
            { "LegacyParameterCompatibility", CreateLegacyParameterCompatibilityPayload(result) },
            { "Matches", new List<Dictionary<string, object>> { BuildMatchPayload(result) } },
            { "MatchResult", BuildMatchPayload(result) },
            { "ProcessingTimeMs", processingTime },
            { "OriginalFailureReason", result.FailureReason },
            { "Message", "Deformable matching failed, fell back to rigid transform" }
        }));
    }

    private OperatorExecutionOutput CreateDetailedFailureOutput(Mat image, DeformableMatchResult result, long processingTime)
    {
        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(image);
        Cv2.PutText(resultImage, $"NG: {result.FailureReason}", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 0, 255), 2);

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "IsMatch", false },
            { "Method", result.IsFallback ? "Rigid_Fallback" : "MLS_Deformable" },
            { "FailureReason", result.FailureReason },
            { "VerificationPassed", false },
            { "MatchCount", 0 },
            { "InlierCount", result.InlierCount },
            { "InlierRatio", result.InlierRatio },
            { "Score", result.Score },
            { "OcclusionRate", result.OcclusionRate },
            { "OcclusionThreshold", result.OcclusionThreshold },
            { "Matches", Array.Empty<object>() },
            { "ProcessingTimeMs", processingTime },
            { "Message", result.FailureReason }
        }));
    }

    private OperatorExecutionOutput CreateFailureOutput(Mat image, string reason, long processingTime)
    {
        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(image);
        Cv2.PutText(resultImage, $"NG: {reason}", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "IsMatch", false },
            { "Method", "MLS_Deformable" },
            { "FailureReason", reason },
            { "VerificationPassed", false },
            { "MatchCount", 0 },
            { "InlierCount", 0 },
            { "InlierRatio", 0.0 },
            { "Matches", Array.Empty<object>() },
            { "ProcessingTimeMs", processingTime },
            { "Message", reason }
        }));
    }

    private static Dictionary<string, object> BuildMatchPayload(DeformableMatchResult match)
    {
        var boundingBox = match.BoundingBox;
        return new Dictionary<string, object>
        {
            { "Method", match.IsFallback ? "Rigid_Fallback" : "MLS_Deformable" },
            { "DeformationModel", match.IsFallback ? "RigidHomography" : "MovingLeastSquaresSimilarity" },
            { "Score", match.Score },
            { "OcclusionRate", match.OcclusionRate },
            { "OcclusionThreshold", match.OcclusionThreshold },
            { "DeformationMagnitude", match.DeformationMagnitude },
            { "CandidateScore", match.CandidateScore },
            { "VerificationScore", match.VerificationScore },
            { "VerificationPassed", match.VerificationPassed || match.IsFallback },
            { "InlierCount", match.InlierCount },
            { "InlierRatio", match.InlierRatio },
            { "IsFallback", match.IsFallback },
            { "FailureReason", match.FailureReason },
            { "LegacyParameterCompatibility", CreateLegacyParameterCompatibilityPayload(match) },
            { "BoundingBox", new { boundingBox.X, boundingBox.Y, boundingBox.Width, boundingBox.Height } },
            { "Corners", match.Corners?.Select(point => new Position(point.X, point.Y)).ToList() ?? new List<Position>() }
        };
    }

    private static Dictionary<string, object> CreateLegacyParameterCompatibilityPayload(DeformableMatchResult match)
    {
        return new Dictionary<string, object>
        {
            { "TPSLambda", $"Applied as the MLS smoothing/regularization weight ({match.MlsLambda:F4})." },
            { "TPSGridSize", $"Applied as the MLS control grid dimension ({match.ControlGridSize})." }
        };
    }

    private static object CreateDeformationFieldPayload(DeformableMatchResult match)
    {
        return new
        {
            ControlPoints = match.ControlPoints?.Select(point => new Position(point.X, point.Y)).ToList() ?? new List<Position>(),
            DeformedPoints = match.DeformedPoints?.Select(point => new Position(point.X, point.Y)).ToList() ?? new List<Position>()
        };
    }

    private void DrawDeformationGrid(Mat image, Point2f[] controlPoints, Point2f[] deformedPoints, Scalar color)
    {
        // Draw control point connections.
        var gridSize = (int)Math.Sqrt(controlPoints.Length);
        for (int y = 0; y < gridSize; y++)
        {
            for (int x = 0; x < gridSize; x++)
            {
                var idx = y * gridSize + x;
                if (x < gridSize - 1)
                {
                    DrawLineSafe(image, deformedPoints[idx], deformedPoints[idx + 1], color, 1);
                }
                if (y < gridSize - 1)
                {
                    DrawLineSafe(image, deformedPoints[idx], deformedPoints[idx + gridSize], color, 1);
                }
            }
        }
    }

    private static void DrawLineSafe(Mat canvas, Point2f p1, Point2f p2, Scalar color, int thickness)
    {
        if (canvas.Empty() || !float.IsFinite(p1.X) || !float.IsFinite(p1.Y) || !float.IsFinite(p2.X) || !float.IsFinite(p2.Y))
        {
            return;
        }

        var segments = LocalDeformableMatchingCore.SubdivideLineSegment(
            new LocalDeformableMatchingPoint2D(p1.X, p1.Y),
            new LocalDeformableMatchingPoint2D(p2.X, p2.Y),
            LocalDeformableMatchingCore.LargeCanvasSpanThreshold);

        foreach (var (start, end) in segments)
        {
            var pad = Math.Max(2, thickness + 1);
            var minX = Math.Max(0, (int)Math.Floor(Math.Min(start.X, end.X)) - pad);
            var minY = Math.Max(0, (int)Math.Floor(Math.Min(start.Y, end.Y)) - pad);
            var maxX = Math.Min(canvas.Width - 1, (int)Math.Ceiling(Math.Max(start.X, end.X)) + pad);
            var maxY = Math.Min(canvas.Height - 1, (int)Math.Ceiling(Math.Max(start.Y, end.Y)) + pad);
            if (maxX < minX || maxY < minY)
            {
                continue;
            }

            var spanX = Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
            if (spanX > 4096.0 || Math.Abs(start.X) > 16384.0 || Math.Abs(start.Y) > 16384.0 ||
                Math.Abs(end.X) > 16384.0 || Math.Abs(end.Y) > 16384.0)
            {
                var roi = new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
                using var sub = canvas.SubMat(roi);
                var localStart = new Point((int)Math.Round(start.X - minX), (int)Math.Round(start.Y - minY));
                var localEnd = new Point((int)Math.Round(end.X - minX), (int)Math.Round(end.Y - minY));
                Cv2.Line(sub, localStart, localEnd, color, thickness);
            }
            else
            {
                Cv2.Line(
                    canvas,
                    new Point((int)Math.Round(start.X), (int)Math.Round(start.Y)),
                    new Point((int)Math.Round(end.X), (int)Math.Round(end.Y)),
                    color,
                    thickness);
            }
        }
    }

    private static bool CheckFloatingFinite(Mat mat, string portName, out string error)
    {
        error = string.Empty;
        if (mat.Depth() != MatType.CV_32F && mat.Depth() != MatType.CV_64F)
        {
            return true;
        }

        if (!Cv2.CheckRange(mat, quiet: true))
        {
            error = $"Input port '{portName}' contains non-finite (NaN or Infinity) floating-point values.";
            return false;
        }

        return true;
    }

    private static Mat EnsureWorking8U(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return src.Clone();
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        return OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);
    }

    private static LocalDeformableMatchingCandidateRankingKey ToRankingKey(DeformableMatchResult result) =>
        new(
            result.IsSuccess,
            result.VerificationPassed,
            result.Score,
            result.CandidateScore,
            result.BoundingBox.X,
            result.BoundingBox.Y,
            result.CandidateIndex);

    private static LocalDeformableMatchingRect ToCoreRect(DeformableMatchResult result) =>
        new(result.BoundingBox.X, result.BoundingBox.Y, result.BoundingBox.Width, result.BoundingBox.Height);

    private static string BuildTemplateCacheKey(string path, int pyramidLevels)
    {
        var fingerprint = ComputeFileFingerprint(path);
        return $"{path}|{fingerprint}|{pyramidLevels}";
    }

    private static string ComputeFileFingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }

    private static void TouchTemplateCacheEntry(string cacheKey, TemplateData entry)
    {
        if (entry.OrderNode != null)
        {
            TemplateCacheOrder.Remove(entry.OrderNode);
        }

        entry.OrderNode = TemplateCacheOrder.AddLast(cacheKey);
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        LocalDeformableMatchingCore.ValidateParameters(@operator);

    private sealed class TemplateData : IDisposable
    {
        public Mat BaseImage { get; set; } = new Mat();
        public int Width { get; set; }
        public int Height { get; set; }
        public List<PyramidLevel> Pyramid { get; set; } = new();
        public LinkedListNode<string>? OrderNode { get; set; }

        public TemplateData Clone()
        {
            return new TemplateData
            {
                BaseImage = BaseImage.Clone(),
                Width = Width,
                Height = Height,
                Pyramid = Pyramid.Select(level => level.Clone()).ToList()
            };
        }

        public void Dispose()
        {
            BaseImage.Dispose();
            foreach (var level in Pyramid)
            {
                level.Dispose();
            }
        }
    }

    private sealed class PyramidLevel : IDisposable
    {
        public Mat Image { get; set; } = new Mat();
        public Mat Descriptors { get; set; } = new Mat();
        public KeyPoint[] KeyPoints { get; set; } = Array.Empty<KeyPoint>();
        public int Width { get; set; }
        public int Height { get; set; }
        public double Scale { get; set; }

        public PyramidLevel Clone()
        {
            return new PyramidLevel
            {
                Image = Image.Clone(),
                Descriptors = Descriptors.Clone(),
                KeyPoints = KeyPoints.ToArray(),
                Width = Width,
                Height = Height,
                Scale = Scale
            };
        }

        public void Dispose()
        {
            Image.Dispose();
            Descriptors.Dispose();
        }
    }

    private sealed class DeformableMatchResult : IDisposable
    {
        public int CandidateIndex { get; set; }
        public bool IsSuccess { get; set; }
        public bool IsFallback { get; set; }
        public bool VerificationPassed { get; set; }
        public string FailureReason { get; set; } = string.Empty;
        public double Score { get; set; }
        public double CandidateScore { get; set; }
        public double VerificationScore { get; set; }
        public int InlierCount { get; set; }
        public double InlierRatio { get; set; }
        public int ControlGridSize { get; set; }
        public double MlsLambda { get; set; }
        public double OcclusionRate { get; set; }
        public double OcclusionThreshold { get; set; }
        public double DeformationMagnitude { get; set; }
        public Rect BoundingBox { get; set; }
        public Point2f[]? Corners { get; set; }
        public Point2f[]? ControlPoints { get; set; }
        public Point2f[]? DeformedPoints { get; set; }
        public Mat? Homography { get; set; }
        public Mat? OcclusionMask { get; set; }
        public RigidFallbackResult? RigidFallbackResult { get; set; }

        public void Dispose()
        {
            Homography?.Dispose();
            OcclusionMask?.Dispose();
            RigidFallbackResult?.Dispose();
        }
    }

    private sealed class RigidFallbackResult : IDisposable
    {
        public Mat Homography { get; set; } = new Mat();
        public Point2f[] Corners { get; set; } = Array.Empty<Point2f>();
        public bool VerificationPassed { get; set; }
        public string FailureReason { get; set; } = string.Empty;
        public int InlierCount { get; set; }
        public double InlierRatio { get; set; }
        public double VerificationScore { get; set; }
        public double Score { get; set; }

        public void Dispose()
        {
            Homography.Dispose();
        }
    }

    private readonly record struct CandidateWindow(Rect Roi, Rect Proposal, double Score);
}


