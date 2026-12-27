using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.AI.Anomaly;
using ClearVision.Product.Infrastructure.AI.Runtime;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "异常检测",
    Description = "运行简化版 PatchCore 异常检测器，支持训练/推理模式和特征库持久化。",
    CategoryId = OperatorCategoryId.AiInference,
    Lifecycle = OperatorLifecycle.Experimental,
    LifecycleNote = "简化 PatchCore 风格实现，部署前必须使用现场数据验证特征库、阈值和稳定性。",
    IconName = "anomaly-detection",
    Keywords = new[] { "anomaly", "patchcore", "feature bank", "异常检测" },
    Version = "1.4.0",
    Tags = new[] { "experimental", "industrial-remediation", "anomaly-detection" }
)]
[OperatorImageContractProvider(typeof(AnomalyDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(AnomalyDetectionCore))]
[OperatorGenerationDependency(typeof(SimplePatchCoreDetector))]
[OperatorGenerationDependency(typeof(OnnxPatchEmbeddingExtractor))]
[OperatorParameterRule("FeatureBankPath", RequiredWhenAll = new[] { "Mode==inference" },
    AtLeastOneGroup = "anomaly-feature-bank-source", MutuallyExclusiveGroup = "anomaly-feature-bank-source",
    ResourceKind = OperatorResourceKind.FeatureBank, ReasonCode = "ANOMALY_FEATURE_BANK_SOURCE_REQUIRED")]
[OperatorParameterRule("ModelId", RequiredWhenAll = new[] { "Mode==inference" },
    AtLeastOneGroup = "anomaly-feature-bank-source", MutuallyExclusiveGroup = "anomaly-feature-bank-source",
    ResourceKind = OperatorResourceKind.FeatureBank, ReasonCode = "ANOMALY_FEATURE_BANK_SOURCE_REQUIRED")]
[OperatorParameterRule("SaveFeatureBankPath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Mode==inference" }, HiddenWhenAll = new[] { "Mode==inference" },
    IgnoredWhenAll = new[] { "Mode==inference" }, ResourceKind = OperatorResourceKind.FeatureBank,
    ReasonCode = "ANOMALY_FEATURE_BANK_SAVE_ONLY_FOR_TRAINING")]
[OperatorParameterRule("ModelCatalogPath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "ModelId:empty", "EmbeddingModelId:empty" },
    ResourceKind = OperatorResourceKind.ModelCatalog, ReasonCode = "ANOMALY_CATALOG_REQUIRES_RESOURCE_ID")]
[OperatorParameterRule("EmbeddingModelPath", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    RequiredWhenAll = new[] { "Mode==train" },
    RequiredWhenAny = new[] { "FeatureExtractorId==onnx_embedding", "FeatureExtractorId==onnx_feature_map" },
    AtLeastOneGroup = "anomaly-training-embedding-model-source", MutuallyExclusiveGroup = "anomaly-training-embedding-model-source",
    DisabledWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    HiddenWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    IgnoredWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    ResourceKind = OperatorResourceKind.ModelResource,
    ReasonCode = "ANOMALY_TRAINING_EMBEDDING_MODEL_REQUIRED")]
[OperatorParameterRule("EmbeddingModelId", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    RequiredWhenAll = new[] { "Mode==train" },
    RequiredWhenAny = new[] { "FeatureExtractorId==onnx_embedding", "FeatureExtractorId==onnx_feature_map" },
    AtLeastOneGroup = "anomaly-training-embedding-model-source", MutuallyExclusiveGroup = "anomaly-training-embedding-model-source",
    DisabledWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    HiddenWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    IgnoredWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    ResourceKind = OperatorResourceKind.ModelResource,
    ReasonCode = "ANOMALY_TRAINING_EMBEDDING_MODEL_REQUIRED")]
[OperatorParameterRule("EmbeddingManifestPath", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    RequiredWhenAny = new[] { "FeatureExtractorId==onnx_embedding", "FeatureExtractorId==onnx_feature_map" },
    DisabledWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    HiddenWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    IgnoredWhenAll = new[] { "FeatureExtractorId!=onnx_embedding", "FeatureExtractorId!=onnx_feature_map" },
    ResourceKind = OperatorResourceKind.ModelResource,
    ReasonCode = "ANOMALY_EMBEDDING_MANIFEST_REQUIRED")]
[AlgorithmInfo(
    Name = "简化版 PatchCore 局部特征记忆库无监督异常检测",
    CoreApi = "SimplePatchCoreDetector (BuildFeatureBank / Analyze) + Lab梯度统计 / ONNX Embedding 特征提取 + Coreset 最近邻距离",
    ImplementationStrategy = "支持训练（train）与推理（inference）双模式；按滑动窗口（PatchSize/PatchStride）提取图像块特征（支持免模型的 lab_gradient_stats 颜色梯度统计特征或带 SHA-256 与预处理指纹闭环校验的 onnx_embedding 深度特征），训练阶段通过 Coreset 子采样构建并持久化正常样本特征记忆库，推理阶段经引用计数缓存加载特征库，计算各图块到正常特征库的最近邻距离并生成图像级异常分数、热力图与二值异常掩码。",
    TimeComplexity = "推理阶段 O(P * B * D)，训练阶段 O(N * P * B * D)，其中 P 为单图滑窗块数，B 为 Coreset 特征库向量数，D 为特征维度",
    TypicalLatency = "Lab 统计特征推理约 5~25 ms（取决于图像分辨率、PatchStride 与 Coreset 规模）；ONNX 嵌入模式视骨干网络大小而定",
    SpaceComplexity = "O(B * D + W*H)（内置最多 8 个特征库的引用计数缓存）",
    SuitableUseCases = new[] { "仅拥有合格品（OK）样本、缺乏缺陷标注样本时的工业表面划痕、污渍、异物等无监督异常初筛。", "现场小批量正常图像快速构建本地特征库并立即输出像素级异常热力图与二值掩码。" },
    UnsuitableUseCases = new[] { "背景剧烈变化、工件位置未对齐或光照波动显著且未做归一化固定的非受控场景。", "需要对缺陷做精细多类别语义区分的任务（请改用 DeepLearning 目标检测/分类或 SemanticSegmentation）。" },
    KnownLimitations = new[] { "当前为实验态（Experimental）简化版 PatchCore 实现，上线前必须使用产线真实样本标定阈值与误报率。", "使用 onnx_embedding 深度特征时，推理端 ONNX 模型文件 SHA-256 与预处理清单指纹必须与训练特征库严格一致，否则按安全闭环直接拒绝推理。" },
    Dependencies = new[] { "OpenCvSharp", "Microsoft.ML.OnnxRuntime" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "推理模式下的待检测输入图像；训练模式下若连入则作为训练完成后的预览评估图像（未连入时取首张正常样本图）。")]
[InputPort("NormalImages", "正常样本图像集", PortDataType.Any, IsRequired = false, Description = "训练模式（Mode=train）下用于构建无缺陷正常特征记忆库的合格品图像列表（支持 ImageWrapper/Mat 集合）。")]
[OutputPort("AnomalyScore", "异常分数", PortDataType.Float, Description = "图像级归一化异常得分（0.0~1.0），分数越高代表与正常特征库偏离越显著。")]
[OutputPort("IsAnomaly", "是否异常", PortDataType.Boolean, Description = "异常判定布尔结果；当 AnomalyScore 大于或等于实际生效阈值（ThresholdUsed）时输出 true。")]
[OutputPort("AnomalyMap", "异常热力图", PortDataType.Image, Description = "将图块最近邻异常距离插值映射回原图尺寸生成的像素级异常响应热力图像。")]
[OutputPort("AnomalyMask", "异常掩码", PortDataType.Image, Description = "按生效阈值对异常响应图二值化生成的缺陷区域掩码图像。")]
[OutputPort("FeatureBankPath", "Feature Bank Path", PortDataType.String, Description = "本次推理实际加载或训练模式持久化保存的特征库文件完整路径。")]
[OutputPort("PatchCount", "图块数量", PortDataType.Integer, Description = "当前特征记忆库中经 Coreset 采样保留的特征向量总块数（或当前分析滑窗图块计数）。")]
[OutputPort("ThresholdUsed", "Threshold Used", PortDataType.Float, Description = "本次异常判定实际采用的分数阈值（启用候选配置预设时可能覆盖基础 Threshold 参数）。")]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any, Description = "包含运行模式、特征提取器类型、模型/特征库来源、预处理指纹及候选配置回退原因的结构化诊断字典。")]
[OperatorParam("Mode", "Mode", "enum", DefaultValue = "inference", Options = new[] { "inference|推理模式", "train|训练模式" }, Description = "运行模式：inference 加载已有特征库对单帧图像执行异常推理；train 从 NormalImages 提取特征并构建正常记忆库。")]
[OperatorParam("FeatureBankPath", "Feature Bank Path", "file", DefaultValue = "", IsRequired = false, Description = "推理模式下直接加载的本地正常样本特征库文件路径（与 ModelId 二选一互斥配置）。")]
[OperatorParam("SaveFeatureBankPath", "Save Feature Bank Path", "file", DefaultValue = "", IsRequired = false, Description = "训练模式下将构建完成的正常特征记忆库序列化保存到磁盘的目标文件路径（仅训练模式生效）。")]
[OperatorParam("ModelId", "Model Id", "string", DefaultValue = "", IsRequired = false, Description = "通过模型目录（ModelCatalog）检索特征库资源的标识 ID（推理模式下与 FeatureBankPath 二选一）。")]
[OperatorParam("ModelCatalogPath", "Model Catalog Path", "file", DefaultValue = "", IsRequired = false, Description = "模型资源目录 JSON 清单文件路径；当通过 ModelId 或 EmbeddingModelId 解析资源时用于定位自定义目录。")]
[OperatorParam("Backbone", "Backbone", "string", DefaultValue = "simple_patchcore", IsRequired = false, Description = "异常检测算法骨干标识，当前仅支持 simple_patchcore（兼容别名 patchcore）。")]
[OperatorParam("FeatureExtractorId", "Feature Extractor Id", "string", DefaultValue = "lab_gradient_stats", IsRequired = false, Description = "图块特征提取器类型：lab_gradient_stats 使用免模型 Lab 色彩与梯度统计；onnx_embedding 逐块提取 ONNX 深度向量；onnx_feature_map 整图一次前向输出多尺度空间特征图。")]
[OperatorParam("EmbeddingModelId", "Embedding Model Id", "string", DefaultValue = "", IsRequired = false, Description = "当 FeatureExtractorId 为 onnx_embedding 时，从模型目录检索深度特征提取 ONNX 模型的标识 ID。")]
[OperatorParam("EmbeddingModelPath", "Embedding Model Path", "file", DefaultValue = "", IsRequired = false, Description = "当 FeatureExtractorId 为 onnx_embedding 时，直接指定的深度特征提取 ONNX 模型本地文件路径。")]
[OperatorParam("EmbeddingManifestPath", "Embedding Manifest Path", "file", DefaultValue = "", IsRequired = false, Description = "ONNX 嵌入模型的伴随清单文件路径，用于严格校验模型 SHA-256 哈希与图像归一化预处理指纹一致性。")]
[OperatorParam("PatchSize", "Patch Size", "int", DefaultValue = 32, Min = 4, Max = 256, Description = "局部特征提取滑动窗口的正方形边长（单位：像素 px，范围 4~256，默认 32）。")]
[OperatorParam("PatchStride", "Patch Stride", "int", DefaultValue = 16, Min = 1, Max = 256, Description = "滑动窗口在水平与垂直方向的移动步长（单位：像素 px，范围 1~256，默认 16）；步长越小空间定位越精细但耗时增加。")]
[OperatorParam("CoresetRatio", "Coreset Ratio", "double", DefaultValue = 0.2, Min = 0.01, Max = 1.0, Description = "训练阶段保留到记忆库的核心集特征采样比例（0.01~1.0，默认 0.2）；调小可压缩特征库体积并加速最近邻检索。")]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 0.35, Min = 0.0, Max = 1.0, Description = "判定图像及像素区域存在异常的归一化分数阈值（0.0~1.0，默认 0.35）；得分达到或超过该值判定为异常。")]
[OperatorParam("EnableCandidateProfile", "Enable Candidate Profile", "bool", DefaultValue = false, Description = "是否启用预设候选调优参数组合（开启后若选用 mvtec_lite_v2 将自动接管窗口大小、步长、采样率与阈值）。")]
[OperatorParam("CandidateProfile", "Candidate Profile", "enum", DefaultValue = "default", Options = new[] { "default|默认配置", "mvtec_lite_v2|MVTec轻量预设v2" }, Description = "候选超参数预设方案：default 使用面板手动参数；mvtec_lite_v2 采用 16px 窗口/8px 步长/0.02 采样率与 0.10 阈值。")]
[OperatorParam("CandidateFallbackMode", "Candidate Fallback Mode", "enum", DefaultValue = "UseDefault", Options = new[] { "UseDefault|回退默认参数", "Fail|直接报错失败" }, Description = "当已加载的特征库结构与所选 CandidateProfile 不兼容时的处理策略：UseDefault 自动回退常规参数，Fail 阻断报错。")]
public sealed class AnomalyDetectionOperator : OperatorBase
{
    private static readonly RefCountedResourceCache<string, SimplePatchCoreFeatureBank> FeatureBankCache = new(
        defaultCapacity: 8,
        disposeResource: static _ => { },
        comparer: StringComparer.OrdinalIgnoreCase);

    internal static int CachedFeatureBankCount => FeatureBankCache.Count;
    internal static void ClearFeatureBankCacheForTests() => FeatureBankCache.Clear();
    private static readonly string[] SupportedCatalogTypes = ["anomaly_detection", "anomaly_feature_bank", "feature_bank"];
    private static readonly string[] SupportedEmbeddingCatalogTypes = ["anomaly_embedding", "embedding"];

    public AnomalyDetectionOperator(ILogger<AnomalyDetectionOperator> logger)
        : base(logger)
    {
    }

    public override OperatorType OperatorType => OperatorType.AnomalyDetection;

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!AnomalyDetectionCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return OperatorExecutionOutput.Failure(normalizeError);
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var imageContractError))
        {
            return OperatorExecutionOutput.Failure(imageContractError);
        }

        var mode = AnomalyDetectionCore.NormalizeMode(GetStringParam(@operator, "Mode", AnomalyDetectionCore.ModeInference));
        var candidateProfile = ResolveCandidateProfile(@operator);
        if (!AnomalyDetectionCore.TryReadStrictDoubleParam(@operator, "Threshold", 0.35, out var baseThreshold, out var parseError) ||
            !AnomalyDetectionCore.TryReadStrictIntParam(@operator, "PatchSize", 32, out var patchSize, out parseError) ||
            !AnomalyDetectionCore.TryReadStrictIntParam(@operator, "PatchStride", 16, out var patchStride, out parseError) ||
            !AnomalyDetectionCore.TryReadStrictDoubleParam(@operator, "CoresetRatio", 0.2, out var coresetRatio, out parseError))
        {
            return OperatorExecutionOutput.Failure(parseError);
        }

        var backbone = GetStringParam(@operator, "Backbone", AnomalyDetectionCore.BackboneSimplePatchCore);
        var featureExtractorId = GetStringParam(@operator, "FeatureExtractorId", AnomalyDetectionCore.FeatureExtractorLabGradientStats);

        if (!AnomalyDetectionCore.TryValidateScalarParameters(
                mode,
                candidateProfile.Profile,
                candidateProfile.FallbackMode,
                backbone,
                featureExtractorId,
                patchSize,
                patchStride,
                coresetRatio,
                baseThreshold,
                out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var baseOptions = new SimplePatchCoreOptions
        {
            PatchSize = patchSize,
            PatchStride = patchStride,
            CoresetRatio = coresetRatio,
            Backbone = backbone,
            FeatureExtractorId = featureExtractorId,
            EmbeddingModelId = GetStringParam(@operator, "EmbeddingModelId", string.Empty),
            EmbeddingModelPath = GetStringParam(@operator, "EmbeddingModelPath", string.Empty)
        };
        var threshold = baseThreshold;
        var options = baseOptions;
        if (mode == AnomalyDetectionCore.ModeTrain)
        {
            if (candidateProfile.Enabled && candidateProfile.Profile == AnomalyDetectionCore.CandidateProfileMvtecLiteV2)
            {
                threshold = AnomalyDetectionCore.MvtecLiteV2Threshold;
                options = ApplyMvtecLiteV2Profile(baseOptions);
                candidateProfile = candidateProfile with { Applied = true };
            }

            if (!TryGetNormalImages(@operator, inputs, out var normalImages, out var ownedWrappers, out var normalImagesError))
            {
                DisposeWrappers(ownedWrappers);
                return OperatorExecutionOutput.Failure(normalImagesError);
            }

            try
            {
                var embeddingTarget = ResolveEmbeddingModelTarget(@operator, null, options.FeatureExtractorId);
                if (AnomalyDetectionCore.RequiresOnnxEmbedding(options.FeatureExtractorId) && string.IsNullOrWhiteSpace(embeddingTarget.Path))
                {
                    return OperatorExecutionOutput.Failure("Embedding model is required when FeatureExtractorId is 'onnx_embedding'.");
                }

                if (!string.IsNullOrWhiteSpace(embeddingTarget.Path))
                {
                    AnomalyEmbeddingManifestIdentity embeddingIdentity;
                    try
                    {
                        embeddingIdentity = ResolveEmbeddingIdentity(@operator, null, embeddingTarget.Path);
                    }
                    catch (Exception ex)
                    {
                        return OperatorExecutionOutput.Failure($"Embedding manifest validation failed: {ex.Message}");
                    }
                    var normalizedExtractor = string.Equals(options.FeatureExtractorId?.Trim(), AnomalyDetectionCore.FeatureExtractorOnnxFeatureMap, StringComparison.OrdinalIgnoreCase)
                        ? AnomalyDetectionCore.FeatureExtractorOnnxFeatureMap
                        : AnomalyDetectionCore.FeatureExtractorOnnxEmbedding;
                    options = CloneOptions(
                        options,
                        featureExtractorId: normalizedExtractor,
                        embeddingModelId: embeddingTarget.ModelId,
                        embeddingModelPath: embeddingTarget.Path,
                        embeddingManifestPath: embeddingIdentity.ManifestPath,
                        embeddingModelSha256: embeddingIdentity.ModelSha256,
                        preprocessFingerprint: embeddingIdentity.PreprocessFingerprint,
                        embeddingPreprocess: embeddingIdentity.Preprocess);
                }

                SimplePatchCoreFeatureBank bank;
                try
                {
                    bank = await RunCpuBoundWork(
                        () => SimplePatchCoreDetector.BuildFeatureBank(normalImages.Select(x => x.GetMat()), options),
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Anomaly feature-bank training failed.");
                    return OperatorExecutionOutput.Failure($"Anomaly training failed: {ex.Message}");
                }

                cancellationToken.ThrowIfCancellationRequested();

                var saveTarget = ResolveFeatureBankSaveTarget(@operator);
                if (!string.IsNullOrWhiteSpace(saveTarget.Path))
                {
                    try
                    {
                        SimplePatchCoreDetector.Save(saveTarget.Path, bank);
                        var savedPrefix = $"file:{Path.GetFullPath(saveTarget.Path)}|";
                        FeatureBankCache.RetireWhere(k => k.StartsWith(savedPrefix, StringComparison.OrdinalIgnoreCase));
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Failed to save anomaly feature bank.");
                        return OperatorExecutionOutput.Failure($"Failed to save feature bank: {ex.Message}");
                    }
                }

                var previewImage = ResolvePreviewImage(inputs, normalImages);
                SimplePatchCoreAnalysisResult analysisResult;
                try
                {
                    analysisResult = await RunCpuBoundWork(
                        () => SimplePatchCoreDetector.Analyze(previewImage.GetMat(), bank, threshold, options),
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Anomaly preview inference failed after training.");
                    return OperatorExecutionOutput.Failure($"Anomaly preview failed: {ex.Message}");
                }

                return OperatorExecutionOutput.Success(CreateOutputs(analysisResult, bank, saveTarget, embeddingTarget, AnomalyDetectionCore.ModeTrain, options, threshold, candidateProfile));
            }
            finally
            {
                DisposeWrappers(ownedWrappers);
            }
        }

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("Input image is required for anomaly inference.");
        }

        FeatureBankResolution featureBankTarget;
        try
        {
            featureBankTarget = ResolveFeatureBankInputTarget(@operator);
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure(ex.Message);
        }

        RefCountedResourceCache<string, SimplePatchCoreFeatureBank>.Lease bankLease;
        try
        {
            var bankCacheKey = ResourceFingerprint.BuildFileMetadataKey(featureBankTarget.Path);
            bankLease = FeatureBankCache.GetOrAdd(
                bankCacheKey,
                _ => SimplePatchCoreDetector.Load(featureBankTarget.Path));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load anomaly feature bank.");
            return OperatorExecutionOutput.Failure($"Failed to load feature bank: {ex.Message}");
        }

        using (bankLease)
        {
            var loadedBank = bankLease.Resource;
            var inferenceOptions = CloneOptions(
                baseOptions,
                patchSize: loadedBank.PatchSize,
                patchStride: loadedBank.PatchStride,
                backbone: loadedBank.Backbone,
                featureExtractorId: loadedBank.FeatureExtractorId,
                embeddingModelId: loadedBank.EmbeddingModelId,
                embeddingModelPath: loadedBank.EmbeddingModelPath);
            if (candidateProfile.Enabled && candidateProfile.Profile == AnomalyDetectionCore.CandidateProfileMvtecLiteV2)
            {
                if (!AnomalyDetectionCore.IsMvtecLiteV2Compatible(
                        loadedBank.PatchSize,
                        loadedBank.PatchStride,
                        loadedBank.Backbone,
                        loadedBank.FeatureExtractorId,
                        out var fallbackReason))
                {
                    if (candidateProfile.FallbackMode == AnomalyDetectionCore.CandidateFallbackFail)
                    {
                        return OperatorExecutionOutput.Failure($"Candidate profile mvtec_lite_v2 is incompatible with the loaded feature bank: {fallbackReason}");
                    }

                    threshold = baseThreshold;
                    candidateProfile = candidateProfile with { Applied = false, FallbackReason = fallbackReason };
                }
                else
                {
                    threshold = AnomalyDetectionCore.MvtecLiteV2Threshold;
                    inferenceOptions = ApplyMvtecLiteV2Profile(inferenceOptions);
                    candidateProfile = candidateProfile with { Applied = true };
                }
            }

            var resolvedEmbeddingTarget = ResolveInferenceEmbeddingModelTarget(@operator, loadedBank);
            if (AnomalyDetectionCore.RequiresOnnxEmbedding(inferenceOptions.FeatureExtractorId) && string.IsNullOrWhiteSpace(resolvedEmbeddingTarget.Path))
            {
                return OperatorExecutionOutput.Failure("Embedding model is required for ONNX anomaly inference.");
            }

            if (AnomalyDetectionCore.RequiresOnnxEmbedding(inferenceOptions.FeatureExtractorId))
            {
                AnomalyEmbeddingManifestIdentity embeddingIdentity;
                try
                {
                    embeddingIdentity = ResolveEmbeddingIdentity(@operator, loadedBank, resolvedEmbeddingTarget.Path);
                }
                catch (Exception ex)
                {
                    return OperatorExecutionOutput.Failure($"Embedding manifest validation failed: {ex.Message}");
                }

                if (!string.Equals(loadedBank.EmbeddingModelSha256, embeddingIdentity.ModelSha256, StringComparison.Ordinal) ||
                    !string.Equals(loadedBank.PreprocessFingerprint, embeddingIdentity.PreprocessFingerprint, StringComparison.Ordinal))
                {
                    return OperatorExecutionOutput.Failure("Feature bank model/preprocessing identity mismatch; inference failed closed.");
                }

                inferenceOptions = CloneOptions(
                    inferenceOptions,
                    embeddingModelPath: resolvedEmbeddingTarget.Path,
                    embeddingManifestPath: embeddingIdentity.ManifestPath,
                    embeddingModelSha256: embeddingIdentity.ModelSha256,
                    preprocessFingerprint: embeddingIdentity.PreprocessFingerprint,
                    embeddingPreprocess: embeddingIdentity.Preprocess);
            }

            try
            {
                var result = await RunCpuBoundWork(
                    () => SimplePatchCoreDetector.Analyze(imageWrapper.GetMat(), loadedBank, threshold, inferenceOptions),
                    cancellationToken);
                return OperatorExecutionOutput.Success(CreateOutputs(result, loadedBank, featureBankTarget, resolvedEmbeddingTarget, AnomalyDetectionCore.ModeInference, inferenceOptions, threshold, candidateProfile));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Anomaly inference failed.");
                return OperatorExecutionOutput.Failure($"Anomaly inference failed: {ex.Message}");
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = AnomalyDetectionCore.NormalizeMode(GetStringParam(@operator, "Mode", AnomalyDetectionCore.ModeInference));
        var candidateProfile = ResolveCandidateProfile(@operator);
        var backbone = GetStringParam(@operator, "Backbone", AnomalyDetectionCore.BackboneSimplePatchCore).Trim();
        var featureExtractorId = GetStringParam(@operator, "FeatureExtractorId", AnomalyDetectionCore.FeatureExtractorLabGradientStats).Trim();
        if (!AnomalyDetectionCore.TryReadStrictIntParam(@operator, "PatchSize", 32, out var patchSize, out var parseError) ||
            !AnomalyDetectionCore.TryReadStrictIntParam(@operator, "PatchStride", 16, out var patchStride, out parseError) ||
            !AnomalyDetectionCore.TryReadStrictDoubleParam(@operator, "CoresetRatio", 0.2, out var coresetRatio, out parseError) ||
            !AnomalyDetectionCore.TryReadStrictDoubleParam(@operator, "Threshold", 0.35, out var threshold, out parseError))
        {
            return ValidationResult.Invalid(parseError);
        }

        if (!AnomalyDetectionCore.TryValidateScalarParameters(
                mode,
                candidateProfile.Profile,
                candidateProfile.FallbackMode,
                backbone,
                featureExtractorId,
                patchSize,
                patchStride,
                coresetRatio,
                threshold,
                out var paramError))
        {
            return ValidationResult.Invalid(paramError);
        }

        if (mode == AnomalyDetectionCore.ModeInference)
        {
            try
            {
                _ = ResolveFeatureBankInputTarget(@operator);
            }
            catch (Exception ex)
            {
                return ValidationResult.Invalid(ex.Message);
            }
        }

        if (mode == AnomalyDetectionCore.ModeTrain && AnomalyDetectionCore.RequiresOnnxEmbedding(featureExtractorId))
        {
            try
            {
                var target = ResolveEmbeddingModelTarget(@operator, null, featureExtractorId);
                _ = ResolveEmbeddingIdentity(@operator, null, target.Path);
            }
            catch (Exception ex)
            {
                return ValidationResult.Invalid(ex.Message);
            }
        }

        if (mode == AnomalyDetectionCore.ModeInference && AnomalyDetectionCore.RequiresOnnxEmbedding(featureExtractorId))
        {
            var hasExplicitEmbedding =
                !string.IsNullOrWhiteSpace(GetStringParam(@operator, "EmbeddingModelPath", string.Empty)) ||
                !string.IsNullOrWhiteSpace(GetStringParam(@operator, "EmbeddingModelId", string.Empty));
            if (hasExplicitEmbedding)
            {
                try
                {
                    var target = ResolveEmbeddingModelTarget(@operator, null, featureExtractorId);
                    _ = ResolveEmbeddingIdentity(@operator, null, target.Path);
                }
                catch (Exception ex)
                {
                    return ValidationResult.Invalid(ex.Message);
                }
            }
        }

        return ValidationResult.Valid();
    }

    private static Dictionary<string, object> CreateOutputs(
        SimplePatchCoreAnalysisResult result,
        SimplePatchCoreFeatureBank bank,
        FeatureBankResolution featureBank,
        EmbeddingModelResolution embeddingTarget,
        string mode,
        SimplePatchCoreOptions options,
        double requestedThreshold,
        CandidateProfileState candidateProfile)
    {
        var diagnostics = new Dictionary<string, object>
        {
            ["Mode"] = mode,
            ["ResolvedFeatureBankPath"] = featureBank.Path,
            ["FeatureBankSource"] = featureBank.Source,
            ["FeatureBankModelId"] = featureBank.ModelId,
            ["FeatureBankCatalogPath"] = featureBank.CatalogPath,
            ["Backbone"] = bank.Backbone,
            ["FeatureExtractorId"] = bank.FeatureExtractorId,
            ["FeatureSchemaVersion"] = bank.FeatureSchemaVersion,
            ["EmbeddingModelId"] = bank.EmbeddingModelId,
            ["EmbeddingModelPath"] = bank.EmbeddingModelPath,
            ["EmbeddingManifestPath"] = bank.EmbeddingManifestPath,
            ["EmbeddingModelSha256"] = bank.EmbeddingModelSha256,
            ["PreprocessFingerprint"] = bank.PreprocessFingerprint,
            ["FeatureBankIdentitySha256"] = bank.FeatureBankIdentitySha256,
            ["ResolvedEmbeddingPath"] = embeddingTarget.Path,
            ["EmbeddingSource"] = embeddingTarget.Source,
            ["TrainingImageCount"] = bank.TrainingImageCount,
            ["PatchSize"] = bank.PatchSize,
            ["PatchStride"] = bank.PatchStride,
            ["RequestedThreshold"] = requestedThreshold,
            ["ThresholdUsed"] = result.ThresholdUsed,
            ["CandidateProfileEnabled"] = candidateProfile.Enabled,
            ["CandidateProfile"] = candidateProfile.Profile,
            ["CandidateProfileApplied"] = candidateProfile.Applied,
            ["CandidateFallbackMode"] = candidateProfile.FallbackMode,
            ["CandidateProfileFallbackReason"] = candidateProfile.FallbackReason,
            ["MeanNearestDistance"] = bank.MeanNearestDistance,
            ["StdNearestDistance"] = bank.StdNearestDistance
        };

        result.ScoreMap.Dispose();

        return new Dictionary<string, object>
        {
            ["AnomalyScore"] = result.Score,
            ["IsAnomaly"] = result.IsAnomaly,
            ["AnomalyMap"] = new ImageWrapper(result.Heatmap),
            ["AnomalyMask"] = new ImageWrapper(result.Mask),
            ["FeatureBankPath"] = featureBank.Path,
            ["PatchCount"] = result.PatchCount,
            ["ThresholdUsed"] = result.ThresholdUsed,
            ["Diagnostics"] = diagnostics
        };
    }

    private EmbeddingModelResolution ResolveEmbeddingModelTarget(Operator @operator, SimplePatchCoreFeatureBank? bank, string featureExtractorId)
    {
        if (!AnomalyDetectionCore.RequiresOnnxEmbedding(featureExtractorId))
        {
            return EmbeddingModelResolution.Empty;
        }

        var explicitPath = GetStringParam(@operator, "EmbeddingModelPath", string.Empty);
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var resolvedExplicitPath = Path.GetFullPath(explicitPath);
            if (!File.Exists(resolvedExplicitPath))
            {
                throw new InvalidOperationException($"Embedding model file not found: {resolvedExplicitPath}");
            }

            return new EmbeddingModelResolution(resolvedExplicitPath, "ExplicitPath", string.Empty, GetStringParam(@operator, "ModelCatalogPath", string.Empty));
        }

        var embeddingModelId = GetStringParam(@operator, "EmbeddingModelId", string.Empty);
        var catalogPath = GetStringParam(@operator, "ModelCatalogPath", string.Empty);
        if (!string.IsNullOrWhiteSpace(embeddingModelId))
        {
            var resolvedCatalogPath = ModelCatalog.ResolveExplicitOrCatalogPath(
                explicitPath: null,
                embeddingModelId,
                catalogPath,
                SupportedEmbeddingCatalogTypes,
                out _);

            if (!File.Exists(resolvedCatalogPath))
            {
                throw new InvalidOperationException($"Embedding model file not found: {resolvedCatalogPath}");
            }

            return new EmbeddingModelResolution(Path.GetFullPath(resolvedCatalogPath), "ModelCatalog", embeddingModelId, catalogPath);
        }

        if (bank != null)
        {
            if (!string.IsNullOrWhiteSpace(bank.EmbeddingModelPath) && File.Exists(bank.EmbeddingModelPath))
            {
                return new EmbeddingModelResolution(Path.GetFullPath(bank.EmbeddingModelPath), "FeatureBankMetadataPath", bank.EmbeddingModelId, catalogPath);
            }

            if (!string.IsNullOrWhiteSpace(bank.EmbeddingModelId))
            {
                var resolvedCatalogPath = ModelCatalog.ResolveExplicitOrCatalogPath(
                    explicitPath: null,
                    bank.EmbeddingModelId,
                    catalogPath,
                    SupportedEmbeddingCatalogTypes,
                    out _);

                if (File.Exists(resolvedCatalogPath))
                {
                    return new EmbeddingModelResolution(Path.GetFullPath(resolvedCatalogPath), "FeatureBankMetadataModelId", bank.EmbeddingModelId, catalogPath);
                }
            }
        }

        return EmbeddingModelResolution.Empty;
    }

    private static AnomalyEmbeddingManifestIdentity ResolveEmbeddingIdentity(
        Operator @operator,
        SimplePatchCoreFeatureBank? bank,
        string modelPath)
    {
        var configuredManifest = TryGetConfiguredStringParam(@operator, "EmbeddingManifestPath");
        var manifestPath = !string.IsNullOrWhiteSpace(configuredManifest)
            ? configuredManifest
            : bank?.EmbeddingManifestPath;
        return AnomalyEmbeddingManifest.LoadAndValidate(manifestPath ?? string.Empty, modelPath);
    }

    private EmbeddingModelResolution ResolveInferenceEmbeddingModelTarget(Operator @operator, SimplePatchCoreFeatureBank bank)
    {
        return ResolveEmbeddingModelTarget(@operator, bank, bank.FeatureExtractorId);
    }

    private FeatureBankResolution ResolveFeatureBankInputTarget(Operator @operator)
    {
        var explicitPath = GetStringParam(@operator, "FeatureBankPath", string.Empty);
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var resolvedExplicitPath = Path.GetFullPath(explicitPath);
            if (!File.Exists(resolvedExplicitPath))
            {
                throw new InvalidOperationException($"Feature bank file not found: {resolvedExplicitPath}");
            }

            return new FeatureBankResolution(resolvedExplicitPath, "ExplicitPath", string.Empty, string.Empty);
        }

        var modelId = GetStringParam(@operator, "ModelId", string.Empty);
        var catalogPath = GetStringParam(@operator, "ModelCatalogPath", string.Empty);
        var resolved = ModelCatalog.ResolveExplicitOrCatalogPath(
            explicitPath: null,
            modelId,
            catalogPath,
            SupportedCatalogTypes,
            out _);

        if (!File.Exists(resolved))
        {
            throw new InvalidOperationException($"Feature bank file not found: {resolved}");
        }

        return new FeatureBankResolution(Path.GetFullPath(resolved), "ModelCatalog", modelId, catalogPath);
    }

    private FeatureBankResolution ResolveFeatureBankSaveTarget(Operator @operator)
    {
        var explicitSavePath = GetStringParam(@operator, "SaveFeatureBankPath", string.Empty);
        if (!string.IsNullOrWhiteSpace(explicitSavePath))
        {
            return new FeatureBankResolution(Path.GetFullPath(explicitSavePath), "ExplicitSavePath", string.Empty, string.Empty);
        }

        var featureBankPath = GetStringParam(@operator, "FeatureBankPath", string.Empty);
        if (!string.IsNullOrWhiteSpace(featureBankPath))
        {
            return new FeatureBankResolution(Path.GetFullPath(featureBankPath), "FeatureBankPath", string.Empty, string.Empty);
        }

        var modelId = GetStringParam(@operator, "ModelId", string.Empty);
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return new FeatureBankResolution(string.Empty, "Unspecified", string.Empty, string.Empty);
        }

        var resolved = ModelCatalog.ResolveExplicitOrCatalogPath(
            explicitPath: null,
            modelId,
            GetStringParam(@operator, "ModelCatalogPath", string.Empty),
            SupportedCatalogTypes,
            out _);
        return new FeatureBankResolution(Path.GetFullPath(resolved), "ModelCatalog", modelId, GetStringParam(@operator, "ModelCatalogPath", string.Empty));
    }

    private ImageWrapper ResolvePreviewImage(Dictionary<string, object>? inputs, IReadOnlyList<ImageWrapper> normalImages)
    {
        return TryGetInputImage(inputs, AnomalyDetectionCore.ImagePortName, out var preview) && preview != null
            ? preview
            : normalImages[0];
    }

    private bool TryGetNormalImages(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out List<ImageWrapper> images,
        out List<ImageWrapper> ownedWrappers,
        out string error)
    {
        images = [];
        ownedWrappers = [];
        error = string.Empty;

        if (inputs == null || !inputs.TryGetValue(AnomalyDetectionCore.NormalImagesPortName, out var normalImagesObj) || normalImagesObj == null)
        {
            error = "NormalImages is required in train mode.";
            return false;
        }

        if (normalImagesObj is IEnumerable<ImageWrapper> wrappers)
        {
            var idx = 0;
            foreach (var wrapper in wrappers)
            {
                if (wrapper == null)
                {
                    error = $"NormalImages[{idx}] is null.";
                    return false;
                }

                if (!TryValidateNormalSampleImage(@operator, wrapper, idx, out error))
                {
                    return false;
                }

                images.Add(wrapper);
                idx++;
            }

            if (images.Count == 0)
            {
                error = "NormalImages is empty.";
                return false;
            }

            return true;
        }

        if (normalImagesObj is IEnumerable<object> values)
        {
            var idx = 0;
            foreach (var value in values)
            {
                if (!ImageWrapper.TryGetFromObject(value, out var image, out var ownsCreatedWrapper) || image == null)
                {
                    DisposeWrappers(ownedWrappers);
                    ownedWrappers.Clear();
                    images.Clear();
                    error = $"NormalImages[{idx}] is not a valid image payload.";
                    return false;
                }

                if (ownsCreatedWrapper)
                {
                    ownedWrappers.Add(image);
                }

                if (!TryValidateNormalSampleImage(@operator, image, idx, out error))
                {
                    DisposeWrappers(ownedWrappers);
                    ownedWrappers.Clear();
                    images.Clear();
                    return false;
                }

                images.Add(image);
                idx++;
            }
        }

        if (images.Count == 0)
        {
            error = "NormalImages must contain at least one valid image.";
            return false;
        }

        return true;
    }

    private bool TryValidateNormalSampleImage(Operator @operator, ImageWrapper image, int index, out string error)
    {
        error = string.Empty;
        var mat = image.GetMat();
        if (mat.Empty() || mat.Width <= 0 || mat.Height <= 0)
        {
            error = $"NormalImages[{index}] is empty or invalid.";
            return false;
        }

        var sampleInputs = new Dictionary<string, object>(1)
        {
            [AnomalyDetectionCore.ImagePortName] = image
        };
        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, sampleInputs, out var contractError))
        {
            error = $"NormalImages[{index}] {contractError}";
            return false;
        }

        return true;
    }

    private static void DisposeWrappers(IReadOnlyList<ImageWrapper> wrappers)
    {
        for (var i = 0; i < wrappers.Count; i++)
        {
            wrappers[i].Dispose();
        }
    }

    private sealed record FeatureBankResolution(string Path, string Source, string ModelId, string CatalogPath);
    private sealed record EmbeddingModelResolution(string Path, string Source, string ModelId, string CatalogPath)
    {
        public static EmbeddingModelResolution Empty => new(string.Empty, "None", string.Empty, string.Empty);
    }

    private sealed record CandidateProfileState(
        bool Enabled,
        string Profile,
        string FallbackMode,
        bool Applied = false,
        string FallbackReason = "");

    private CandidateProfileState ResolveCandidateProfile(Operator @operator)
    {
        return new CandidateProfileState(
            GetBoolParam(@operator, "EnableCandidateProfile", false),
            AnomalyDetectionCore.NormalizeCandidateProfile(GetStringParam(@operator, "CandidateProfile", AnomalyDetectionCore.CandidateProfileDefault)),
            AnomalyDetectionCore.NormalizeCandidateFallbackMode(GetStringParam(@operator, "CandidateFallbackMode", AnomalyDetectionCore.CandidateFallbackUseDefault)));
    }

    private static SimplePatchCoreOptions ApplyMvtecLiteV2Profile(SimplePatchCoreOptions source)
    {
        return CloneOptions(
            source,
            patchSize: AnomalyDetectionCore.MvtecLiteV2PatchSize,
            patchStride: AnomalyDetectionCore.MvtecLiteV2PatchStride,
            coresetRatio: AnomalyDetectionCore.MvtecLiteV2CoresetRatio,
            backbone: AnomalyDetectionCore.BackboneSimplePatchCore,
            featureExtractorId: AnomalyDetectionCore.FeatureExtractorLabGradientStats,
            embeddingModelId: string.Empty,
            embeddingModelPath: string.Empty);
    }

    private static string? TryGetConfiguredStringParam(Operator @operator, string name)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            return null;
        }

        var value = parameter.Value.ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static SimplePatchCoreOptions CloneOptions(
        SimplePatchCoreOptions source,
        int? patchSize = null,
        int? patchStride = null,
        double? coresetRatio = null,
        string? backbone = null,
        string? featureExtractorId = null,
        string? embeddingModelId = null,
        string? embeddingModelPath = null,
        string? embeddingManifestPath = null,
        string? embeddingModelSha256 = null,
        string? preprocessFingerprint = null,
        AnomalyEmbeddingPreprocessSpec? embeddingPreprocess = null)
    {
        return new SimplePatchCoreOptions
        {
            PatchSize = patchSize ?? source.PatchSize,
            PatchStride = patchStride ?? source.PatchStride,
            CoresetRatio = coresetRatio ?? source.CoresetRatio,
            Backbone = backbone ?? source.Backbone,
            FeatureExtractorId = featureExtractorId ?? source.FeatureExtractorId,
            EmbeddingModelId = embeddingModelId ?? source.EmbeddingModelId,
            EmbeddingModelPath = embeddingModelPath ?? source.EmbeddingModelPath,
            EmbeddingManifestPath = embeddingManifestPath ?? source.EmbeddingManifestPath,
            EmbeddingModelSha256 = embeddingModelSha256 ?? source.EmbeddingModelSha256,
            PreprocessFingerprint = preprocessFingerprint ?? source.PreprocessFingerprint,
            EmbeddingPreprocess = embeddingPreprocess ?? source.EmbeddingPreprocess
        };
    }
}
