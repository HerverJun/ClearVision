using System.Collections.Concurrent;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.Runtime;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "语义分割",
    Description = "运行 ONNX 语义分割模型，输出类别图、着色可视化结果和各类别掩码。",
    CategoryId = OperatorCategoryId.AiInference,
    IconName = "semantic-segmentation",
    Keywords = new[] { "semantic segmentation", "segmentation", "onnx", "mask", "语义分割" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "ONNX 像素级多类别语义分割推理",
    CoreApi = "Microsoft.ML.OnnxRuntime.InferenceSession + NCHW 均值方差归一化预处理 + 逐像素 ArgMax 类别解码与伪彩色/掩码生成",
    ImplementationStrategy = "支持显式 ONNX 模型路径（ModelPath）与模型目录资产（ModelCatalogPath + ModelId）双模式解析，采用带引用计数租约与文件变更指纹校验的会话缓存（最多缓存 4 个会话）；通过 Cv2.Split/Merge 安全提取三通道并兼容多深度（CV_8U/16U/16S/32F/64F）归一化为 NCHW 张量执行推理，支持 [1,C,H,W]、[1,H,W,C] 与 [1,H,W] 输出张量逐像素取最大响应类别并还原至原图尺寸，输出单通道类别索引图、伪彩色图及受 MaxClassMasks 数量上限保护的按类别二值掩码字典。",
    TimeComplexity = "预处理与后处理解码 O(W_in*H_in*C + W*H*K)（C 为总类别数，K 为实际生成单类掩码数）；主体耗时取决于分割网络算力开销",
    TypicalLatency = "512x512 轻量分割模型在 CUDA 上约 5~20 ms，CPU 上约 40~200 ms",
    SpaceComplexity = "O(M_model + W_in*H_in*C + K*W*H)（含模型会话、输出类别张量及 K 张单类掩码图像）",
    SuitableUseCases = new[] { "涂胶轨迹完整性、焊缝区域提取、多材质表面缺陷像素级面积测量与复杂形状区域分割。", "需要将特定目标类别的二值掩码（ClassMasks）直接提取给下游 Blob 连通域或几何测量算子的组合流程。" },
    UnsuitableUseCases = new[] { "需要区分同一类别下相互粘连的独立个体实例的任务（语义分割不区分同类不同实例，需用实例分割或目标检测）。", "高分辨率大图直接全尺寸输入未缩放导致的显存或延迟超标场景。" },
    KnownLimitations = new[] { "当画面中出现的类别数超过 MaxClassMasks 上限时，超出部分的单类二值掩码将被截断省略并记录于 OmittedClassMaskCount。", "ExecutionProvider 设为 cuda 时要求运行环境已正确部署匹配的 CUDA/cuDNN 动态库，否则会话创建将报错。" },
    Dependencies = new[] { "Microsoft.ML.OnnxRuntime", "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SemanticSegmentationImageContractProvider))]
[OperatorGenerationDependency(typeof(SemanticSegmentationCore))]
[OperatorGenerationDependency(typeof(SemanticSegmentationImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/OnnxModelFileVersion.cs")]
[OperatorGenerationDependency(typeof(ModelCatalog))]
[OperatorGenerationDependency(typeof(GpuAvailabilityChecker))]
[OperatorGenerationDependency(typeof(OnnxSessionProviderHelper))]
[OperatorParameterRule("ModelPath", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    AtLeastOneGroup = "semantic-segmentation-model-source", MutuallyExclusiveGroup = "semantic-segmentation-model-source",
    ResourceKind = OperatorResourceKind.ModelResource, ReasonCode = "SEMANTIC_SEGMENTATION_MODEL_SOURCE_REQUIRED")]
[OperatorParameterRule("ModelId", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    AtLeastOneGroup = "semantic-segmentation-model-source", MutuallyExclusiveGroup = "semantic-segmentation-model-source",
    ResourceKind = OperatorResourceKind.ModelResource, ReasonCode = "SEMANTIC_SEGMENTATION_MODEL_SOURCE_REQUIRED")]
[OperatorParameterRule("ModelCatalogPath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "ModelId:empty", "ModelPath:not-empty" },
    ResourceKind = OperatorResourceKind.ModelCatalog, ReasonCode = "SEMANTIC_SEGMENTATION_CATALOG_REQUIRES_MODEL_ID")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行像素级语义分割的输入图像（支持灰度、BGR 或 BGRA 图像）。")]
[OutputPort("SegmentationMap", "Segmentation Map", PortDataType.Image, Description = "还原至原图尺寸的单通道类别索引图像（每个像素值为预测类别的整数索引 ID）。")]
[OutputPort("ColoredMap", "Colored Map", PortDataType.Image, Description = "按固定类别调色板渲染并还原至原图尺寸的伪彩色分割可视化图像。")]
[OutputPort("ClassMasks", "Class Masks", PortDataType.Any, Description = "按出现类别名称索引的单类别二值掩码图像（ImageWrapper）字典，受 MaxClassMasks 上限控制。")]
[OutputPort("ClassCount", "Class Count", PortDataType.Integer, Description = "当前分割结果画面中实际出现（像素数大于 0）的不同类别总数。")]
[OutputPort("ClassMaskCount", "Class Mask Count", PortDataType.Integer, Description = "本次实际生成并包含在 ClassMasks 输出字典中的单类别二值掩码数量。")]
[OutputPort("OmittedClassMaskCount", "Omitted Class Mask Count", PortDataType.Integer, Description = "因达到 MaxClassMasks 数量上限而省略未生成独立二值掩码的出现类别数。")]
[OutputPort("PresentClasses", "Present Classes", PortDataType.Any, Description = "当前画面内实际出现的所有类别名称列表（string[]）。")]
[OutputPort("ResolvedModelPath", "Resolved Model Path", PortDataType.String, Description = "经显式路径或模型目录解析后实际加载的本地 ONNX 分割模型文件路径。")]
[OutputPort("ResolvedModelId", "Resolved Model Id", PortDataType.String, Description = "通过模型目录加载时解析生效的模型唯一标识 ID（直接指定路径时为空）。")]
[OutputPort("ResolvedModelCatalogPath", "Resolved Model Catalog Path", PortDataType.String, Description = "通过模型目录加载时实际读取的模型目录清单 JSON 文件路径。")]
[OutputPort("ModelSource", "Model Source", PortDataType.String, Description = "模型加载来源标识（explicit_path 为显式路径，model_catalog 为模型目录资产）。")]
[OutputPort("ModelProvenance", "Model Provenance", PortDataType.Any, Description = "包含模型来源、文件标识、目录配置及解析路径的模型溯源元数据负载。")]
[OperatorParam("ModelId", "Model Id", "string", DefaultValue = "", IsRequired = false, Description = "从模型目录（ModelCatalog）中检索语义分割 ONNX 模型的标识 ID（与 ModelPath 二选一互斥）。")]
[OperatorParam("ModelCatalogPath", "Model Catalog Path", "file", DefaultValue = "", IsRequired = false, Description = "自定义模型目录 JSON 清单文件路径；配合 ModelId 解析分割模型与默认输入尺寸/类别名。")]
[OperatorParam("ModelPath", "Model Path", "file", DefaultValue = "", IsRequired = false, Description = "直接指定的本地语义分割 ONNX 模型文件（.onnx）路径（与 ModelId 二选一互斥）。")]
[OperatorParam("InputSize", "Input Size", "string", DefaultValue = "512,512", Description = "送入分割网络前缩放的模型输入宽高（格式为 Width,Height，如 512,512；目录含尺寸时可自动覆盖默认值）。")]
[OperatorParam("NumClasses", "Num Classes", "int", DefaultValue = 21, Min = 2, Max = 4096, Description = "语义分割模型输出的类别通道总数（范围 2~4096，默认 21；保持默认值时优先读取模型目录类别数）。")]
[OperatorParam("ClassNames", "Class Names", "string", DefaultValue = "", IsRequired = false, Description = "类别名称定义，支持 JSON 字符串数组或英文逗号分隔列表；留空时优先采用模型目录 class_names。")]
[OperatorParam("MaxClassMasks", "Max Class Masks", "int", DefaultValue = 32, Min = 0, Max = 4096, Description = "限制单帧最多生成的按类别二值掩码图像数量（0~4096）；设为 0 时关闭逐类别掩码生成以节省内存。")]
[OperatorParam("ExecutionProvider", "Execution Provider", "enum", DefaultValue = "cpu", Options = new[] { "cpu|CPU 执行后端", "cuda|CUDA GPU 加速" }, Description = "ONNX Runtime 推理硬件执行后端：cpu 使用处理器多线程执行，cuda 使用 NVIDIA GPU 硬件加速。")]
[OperatorParam("ScaleToUnitRange", "Scale To Unit Range", "bool", DefaultValue = true, Description = "预处理减均值除标准差前，是否先将输入像素值除以 255.0 缩放至 [0, 1] 归一化区间。")]
[OperatorParam("ChannelOrder", "Channel Order", "enum", DefaultValue = "RGB", Options = new[] { "RGB|RGB 通道顺序", "BGR|BGR 通道顺序" }, Description = "构建 NCHW 浮点输入张量时的颜色通道排列顺序（RGB 或 BGR，默认 RGB）。")]
[OperatorParam("Mean", "Mean", "string", DefaultValue = "0,0,0", Description = "三通道归一化减均值参数，按 ChannelOrder 顺序填 3 个英文逗号分隔数值（如 0.485,0.456,0.406）。")]
[OperatorParam("Std", "Std", "string", DefaultValue = "1,1,1", Description = "三通道归一化除标准差参数，按 ChannelOrder 顺序填 3 个大于 0 的逗号分隔数值（如 0.229,0.224,0.225）。")]
public sealed class SemanticSegmentationOperator : OperatorBase
{
    private const int MaxCachedSessions = 4;
    private static readonly string[] SupportedCatalogTypes = ["segmentation"];
    private static readonly ConcurrentDictionary<string, CachedSession> SessionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim SessionCacheLock = new(1, 1);

    // Test-only race seam. Null in production, so the normal path performs no allocation,
    // scheduling, or synchronization beyond the single null check.
    internal static Action<OnnxModelFileIdentity>? InitialModelIdentityObservedForTests { get; set; }

    private sealed class CachedSession
    {
        private int _leaseCount;
        private int _disposeRequested;
        private int _disposed;

        public CachedSession(InferenceSession session)
        {
            Session = session;
            LastAccessUtc = DateTime.UtcNow;
        }

        public InferenceSession Session { get; }

        public DateTime LastAccessUtc { get; private set; }

        public bool TryAcquire(out SessionLease lease)
        {
            lease = null!;
            if (Volatile.Read(ref _disposeRequested) != 0)
            {
                return false;
            }

            Interlocked.Increment(ref _leaseCount);
            if (Volatile.Read(ref _disposeRequested) == 0)
            {
                LastAccessUtc = DateTime.UtcNow;
                lease = new SessionLease(this);
                return true;
            }

            Release();
            return false;
        }

        public void Retire()
        {
            if (Interlocked.Exchange(ref _disposeRequested, 1) == 0 &&
                Volatile.Read(ref _leaseCount) == 0)
            {
                DisposeSession();
            }
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _leaseCount) == 0 &&
                Volatile.Read(ref _disposeRequested) != 0)
            {
                DisposeSession();
            }
        }

        private void DisposeSession()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Session.Dispose();
            }
        }
    }

    private sealed class SessionLease : IDisposable
    {
        private CachedSession? _owner;

        public SessionLease(CachedSession owner)
        {
            _owner = owner;
        }

        public InferenceSession Session => _owner?.Session
            ?? throw new ObjectDisposedException(nameof(SessionLease));

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.Release();
        }
    }

    public SemanticSegmentationOperator(ILogger<SemanticSegmentationOperator> logger)
        : base(logger)
    {
    }

    public override OperatorType OperatorType => OperatorType.SemanticSegmentation;

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!SemanticSegmentationCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("Input image is required.");
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return OperatorExecutionOutput.Failure("Input image is invalid.");
        }

        if (!SemanticSegmentationCore.ValidateInputDimensions(src.Cols, src.Rows, out var dimError))
        {
            return OperatorExecutionOutput.Failure(dimError);
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return OperatorExecutionOutput.Failure(contractError);
        }

        if (!SemanticSegmentationCore.TryParseParameters(@operator, out var parsedParams, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        ResolvedModelTarget modelTarget;
        try
        {
            modelTarget = ResolveModelTarget(parsedParams);
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure(ex.Message);
        }

        var modelPath = modelTarget.ResolvedPath;
        if (!File.Exists(modelPath))
        {
            return OperatorExecutionOutput.Failure($"Model file not found: {modelPath}");
        }

        SessionLease sessionLease;
        try
        {
            sessionLease = await GetOrCreateSessionLeaseAsync(modelPath, parsedParams.ExecutionProvider, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "Failed to load segmentation model.");
            return OperatorExecutionOutput.Failure($"Failed to load segmentation model: {ex.Message}");
        }

        using (sessionLease)
        {
            return await ExecuteWithSessionAsync(
                @operator,
                src,
                sessionLease.Session,
                modelTarget,
                cancellationToken);
        }
    }

    internal async Task<OperatorExecutionOutput> ExecuteWithSessionAsync(
        Operator @operator,
        Mat sourceImage,
        InferenceSession session,
        ResolvedModelTarget modelTarget,
        CancellationToken cancellationToken)
    {
        if (sourceImage == null || sourceImage.Empty())
        {
            return OperatorExecutionOutput.Failure("Input image is invalid.");
        }

        if (!SemanticSegmentationCore.ValidateInputDimensions(sourceImage.Cols, sourceImage.Rows, out var dimError))
        {
            return OperatorExecutionOutput.Failure(dimError);
        }

        if (!SemanticSegmentationCore.TryParseParameters(@operator, out var parsedParams, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var modelCatalogEntry = modelTarget.Entry;
        var effectiveInputSize = SemanticSegmentationCore.ShouldUseCatalogInputSize(parsedParams.RawInputSize, modelCatalogEntry?.InputSize)
            ? $"{modelCatalogEntry!.InputSize[0]},{modelCatalogEntry.InputSize[1]}"
            : parsedParams.RawInputSize;

        if (!SemanticSegmentationCore.TryParseSize(effectiveInputSize, out var inputWidth, out var inputHeight))
        {
            return OperatorExecutionOutput.Failure("InputSize must be in 'width,height' format.");
        }

        var numClasses = SemanticSegmentationCore.ResolveEffectiveNumClasses(
            parsedParams.NumClasses,
            modelCatalogEntry?.NumClasses);

        string[] classNames;
        try
        {
            classNames = ResolveClassNames(parsedParams.RawClassNames, modelCatalogEntry, numClasses);
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure(ex.Message);
        }

        SegmentationExecutionResult executionResult;
        try
        {
            executionResult = await RunCpuBoundWork(
                () => ExecuteSegmentation(
                    session,
                    sourceImage,
                    inputWidth,
                    inputHeight,
                    numClasses,
                    classNames,
                    parsedParams.MaxClassMasks,
                    parsedParams.ChannelOrder,
                    parsedParams.Mean,
                    parsedParams.Std,
                    parsedParams.ScaleToUnitRange),
                cancellationToken);
        }
        catch (OnnxRuntimeException ex)
        {
            Logger.LogError(ex, "Segmentation inference failed.");
            return OperatorExecutionOutput.Failure($"Segmentation inference failed: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "Segmentation execution failed.");
            return OperatorExecutionOutput.Failure($"Segmentation execution failed: {ex.Message}");
        }

        ImageWrapper? segmentationMapWrapper = null;
        ImageWrapper? coloredMapWrapper = null;
        var maskWrappers = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var wrappedMasks = new HashSet<Mat>();
        try
        {
            segmentationMapWrapper = new ImageWrapper(executionResult.SegmentationMap);
            coloredMapWrapper = new ImageWrapper(executionResult.ColoredMap);

            foreach (var pair in executionResult.ClassMasks)
            {
                var wrapper = new ImageWrapper(pair.Value);
                wrappedMasks.Add(pair.Value);
                maskWrappers[pair.Key] = wrapper;
            }

            var output = new Dictionary<string, object>
            {
                ["SegmentationMap"] = segmentationMapWrapper,
                ["ColoredMap"] = coloredMapWrapper,
                ["ClassMasks"] = maskWrappers,
                ["ClassCount"] = executionResult.PresentClasses.Length,
                ["ClassMaskCount"] = maskWrappers.Count,
                ["OmittedClassMaskCount"] = executionResult.OmittedClassMaskCount,
                ["MaxClassMasks"] = executionResult.MaxClassMasks,
                ["PresentClasses"] = executionResult.PresentClasses,
                ["ResolvedModelPath"] = modelTarget.ResolvedPath,
                ["ResolvedModelId"] = modelTarget.ModelId,
                ["ResolvedModelCatalogPath"] = modelTarget.CatalogPath,
                ["ModelSource"] = modelTarget.Source,
                ["ModelProvenance"] = modelTarget.ToProvenancePayload()
            };

            return OperatorExecutionOutput.Success(output);
        }
        catch (Exception ex)
        {
            segmentationMapWrapper?.Dispose();
            if (segmentationMapWrapper == null)
            {
                executionResult.SegmentationMap.Dispose();
            }

            coloredMapWrapper?.Dispose();
            if (coloredMapWrapper == null)
            {
                executionResult.ColoredMap.Dispose();
            }

            foreach (var wrapper in maskWrappers.Values.OfType<ImageWrapper>())
            {
                wrapper.Dispose();
            }

            foreach (var mask in executionResult.ClassMasks.Values)
            {
                if (!wrappedMasks.Contains(mask))
                {
                    mask.Dispose();
                }
            }

            Logger.LogError(ex, "Failed to package segmentation output.");
            return OperatorExecutionOutput.Failure($"Segmentation output packaging failed: {ex.Message}");
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!SemanticSegmentationCore.TryParseParameters(@operator, out var parsedParams, out var paramError))
        {
            return ValidationResult.Invalid(paramError);
        }

        ResolvedModelTarget modelTarget;
        try
        {
            modelTarget = ResolveModelTarget(parsedParams);
        }
        catch (Exception ex)
        {
            return ValidationResult.Invalid(ex.Message);
        }

        var modelPath = modelTarget.ResolvedPath;
        var modelCatalogEntry = modelTarget.Entry;
        if (!File.Exists(modelPath))
        {
            return ValidationResult.Invalid($"Model file not found: {modelPath}");
        }

        var effectiveInputSize = SemanticSegmentationCore.ShouldUseCatalogInputSize(parsedParams.RawInputSize, modelCatalogEntry?.InputSize)
            ? $"{modelCatalogEntry!.InputSize[0]},{modelCatalogEntry.InputSize[1]}"
            : parsedParams.RawInputSize;

        if (!SemanticSegmentationCore.TryParseSize(effectiveInputSize, out _, out _))
        {
            return ValidationResult.Invalid("InputSize must be in 'width,height' format.");
        }

        var numClasses = SemanticSegmentationCore.ResolveEffectiveNumClasses(
            parsedParams.NumClasses,
            modelCatalogEntry?.NumClasses);

        if (!SemanticSegmentationCore.TryParseClassNames(
                string.IsNullOrWhiteSpace(parsedParams.RawClassNames) && modelCatalogEntry?.ClassNames?.Length > 0
                    ? JsonSerializer.Serialize(modelCatalogEntry.ClassNames)
                    : parsedParams.RawClassNames,
                numClasses,
                out _,
                out var classNamesError))
        {
            return ValidationResult.Invalid(classNamesError);
        }

        return ValidationResult.Valid();
    }

    private static ResolvedModelTarget ResolveModelTarget(SemanticSegmentationParameters parsedParams)
    {
        var resolved = ModelCatalog.ResolveExplicitOrCatalog(
            parsedParams.ModelPath,
            parsedParams.ModelId,
            parsedParams.ModelCatalogPath,
            SupportedCatalogTypes);

        if (string.IsNullOrWhiteSpace(resolved.ResolvedPath))
        {
            throw new InvalidOperationException("ModelPath or ModelId is required.");
        }

        return resolved;
    }

    private static string[] ResolveClassNames(string rawClassNames, ModelCatalogEntry? modelCatalogEntry, int numClasses)
    {
        if (string.IsNullOrWhiteSpace(rawClassNames) && modelCatalogEntry?.ClassNames?.Length > 0)
        {
            return SemanticSegmentationCore.ParseClassNames(JsonSerializer.Serialize(modelCatalogEntry.ClassNames), numClasses);
        }

        return SemanticSegmentationCore.ParseClassNames(rawClassNames, numClasses);
    }

    private async Task<SessionLease> GetOrCreateSessionLeaseAsync(string modelPath, string executionProvider, CancellationToken cancellationToken)
    {
        var providerMode = OnnxSessionProviderHelper.ParseMode(executionProvider);
        var effectiveProvider = providerMode == OnnxExecutionProviderMode.CudaWithFallback && GpuAvailabilityChecker.IsCudaAvailable
            ? "cuda"
            : "cpu";
        var observedIdentity = OnnxModelFileIdentity.Capture(modelPath);
        var observationHook = InitialModelIdentityObservedForTests;
        if (observationHook == null)
        {
            var fastPrefix = BuildSessionVariantPrefix(observedIdentity.CanonicalPath, effectiveProvider);
            var fastKey = BuildSessionCacheKey(fastPrefix, observedIdentity.ContentSha256);
            if (TryAcquireCachedSession(fastKey, out var fastLease))
            {
                return fastLease;
            }
        }
        else
        {
            observationHook.Invoke(observedIdentity);
        }

        await SessionCacheLock.WaitAsync(cancellationToken);
        try
        {
            // Decide cache hits only from a lock-protected re-observation. Otherwise a replacement
            // after the initial hash can return the old cached session to a new lease.
            var currentIdentity = OnnxModelFileIdentity.Capture(observedIdentity.CanonicalPath);
            var variantPrefix = BuildSessionVariantPrefix(currentIdentity.CanonicalPath, effectiveProvider);
            var cacheKey = BuildSessionCacheKey(variantPrefix, currentIdentity.ContentSha256);

            if (TryAcquireCachedSession(cacheKey, out var lease))
            {
                return lease;
            }

            // Construct from one immutable snapshot and re-check its exact content key in case the
            // file changed between the lock-protected hash and the snapshot read.
            var snapshot = OnnxModelFileIdentity.CaptureSnapshot(currentIdentity.CanonicalPath);
            variantPrefix = BuildSessionVariantPrefix(snapshot.Identity.CanonicalPath, effectiveProvider);
            cacheKey = BuildSessionCacheKey(variantPrefix, snapshot.Identity.ContentSha256);
            if (TryAcquireCachedSession(cacheKey, out lease))
            {
                return lease;
            }

            var createdSession = OnnxSessionProviderHelper.CreateSession(
                snapshot.Content,
                providerMode,
                gpuDeviceId: 0,
                logger: Logger);

            var actualProvider = createdSession.EffectiveProvider.ToLowerInvariant();
            if (!string.Equals(actualProvider, effectiveProvider, StringComparison.OrdinalIgnoreCase))
            {
                variantPrefix = BuildSessionVariantPrefix(snapshot.Identity.CanonicalPath, actualProvider);
                cacheKey = BuildSessionCacheKey(variantPrefix, snapshot.Identity.ContentSha256);
                if (TryAcquireCachedSession(cacheKey, out lease))
                {
                    createdSession.Session.Dispose();
                    return lease;
                }
            }

            var cached = new CachedSession(createdSession.Session);
            RetireSupersededSessionVersions(variantPrefix, cacheKey);
            SessionCache[cacheKey] = cached;
            EnforceSessionCacheLimit(cacheKey);

            if (cached.TryAcquire(out lease))
            {
                return lease;
            }

            throw new ObjectDisposedException(nameof(InferenceSession), "Segmentation ONNX session was evicted before it could be leased.");
        }
        finally
        {
            SessionCacheLock.Release();
        }
    }

    private static bool TryAcquireCachedSession(string cacheKey, out SessionLease lease)
    {
        lease = null!;
        return SessionCache.TryGetValue(cacheKey, out var cached) && cached.TryAcquire(out lease);
    }

    private static string BuildSessionVariantPrefix(string canonicalPath, string effectiveProvider) =>
        $"{canonicalPath}|provider:{effectiveProvider}|";

    private static string BuildSessionCacheKey(string variantPrefix, string contentSha256) =>
        $"{variantPrefix}sha256:{contentSha256}";

    private static void RetireSupersededSessionVersions(string variantPrefix, string protectedKey)
    {
        foreach (var candidate in SessionCache
                     .Where(entry =>
                         entry.Key.StartsWith(variantPrefix, StringComparison.OrdinalIgnoreCase) &&
                         !entry.Key.Equals(protectedKey, StringComparison.OrdinalIgnoreCase))
                     .ToArray())
        {
            if (SessionCache.TryRemove(new KeyValuePair<string, CachedSession>(candidate.Key, candidate.Value)))
            {
                candidate.Value.Retire();
            }
        }
    }

    internal static void ClearSessionCacheForTests()
    {
        foreach (var candidate in SessionCache.ToArray())
        {
            if (SessionCache.TryRemove(new KeyValuePair<string, CachedSession>(candidate.Key, candidate.Value)))
            {
                candidate.Value.Retire();
            }
        }

        OnnxModelFileIdentity.ClearMetadataCache();
    }

    private static void EnforceSessionCacheLimit(string protectedKey)
    {
        if (SessionCache.Count <= MaxCachedSessions)
        {
            return;
        }

        var snapshot = SessionCache
            .ToArray()
            .Where(entry => !entry.Key.Equals(protectedKey, StringComparison.OrdinalIgnoreCase))
            .Select(entry => (entry.Key, entry.Value, LastAccessUtc: entry.Value.LastAccessUtc))
            .OrderBy(item => item.LastAccessUtc);

        foreach (var candidate in snapshot)
        {
            if (SessionCache.Count <= MaxCachedSessions)
            {
                break;
            }

            if (SessionCache.TryRemove(new KeyValuePair<string, CachedSession>(candidate.Key, candidate.Value)))
            {
                candidate.Value.Retire();
            }
        }
    }

    private static SegmentationExecutionResult ExecuteSegmentation(
        InferenceSession session,
        Mat sourceImage,
        int inputWidth,
        int inputHeight,
        int numClasses,
        string[] classNames,
        int maxClassMasks,
        SegmentationChannelOrder channelOrder,
        float[] mean,
        float[] std,
        bool scaleToUnitRange)
    {
        var inputMeta = session.InputMetadata.First();
        var inputName = inputMeta.Key;
        var inputDims = inputMeta.Value.Dimensions;
        var expectNhwc = inputDims.Length == 4 && inputDims[3] == 3 && inputDims[1] != 3;
        var tensor = PreprocessImage(sourceImage, inputWidth, inputHeight, channelOrder, mean, std, scaleToUnitRange, expectNhwc);

        using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var firstResult = results.First();
        ReadOnlySpan<float> outputSpan;
        int[] dims;
        if (firstResult.Value is DenseTensor<float> denseFloat)
        {
            // 对浮点输出保留零拷贝 Span，避免大分辨率 logits 每帧触发 LOH 数组复制
            outputSpan = denseFloat.Buffer.Span;
            dims = denseFloat.Dimensions.ToArray();
        }
        else if (firstResult.Value is Tensor<float> floatTensor)
        {
            outputSpan = floatTensor.ToArray();
            dims = floatTensor.Dimensions.ToArray();
        }
        else
        {
            var (outputArray, convertedDims) = ExtractOutputTensorAsFloat(firstResult);
            outputSpan = outputArray;
            dims = convertedDims;
        }

        if (!SemanticSegmentationCore.TryDecodeArgMax(
                outputSpan,
                dims,
                numClasses,
                classNames,
                maxClassMasks,
                out var decoded,
                out var decodeError))
        {
            throw new InvalidOperationException(decodeError);
        }

        var classMapType = numClasses <= byte.MaxValue ? MatType.CV_8UC1 : MatType.CV_16UC1;
        using var smallClassMap = new Mat(decoded.Height, decoded.Width, classMapType, Scalar.Black);

        if (classMapType == MatType.CV_8UC1)
        {
            var classMapIndexer = smallClassMap.GetGenericIndexer<byte>();
            for (var y = 0; y < decoded.Height; y++)
            {
                var rowOffset = y * decoded.Width;
                for (var x = 0; x < decoded.Width; x++)
                {
                    classMapIndexer[y, x] = (byte)decoded.ClassIds[rowOffset + x];
                }
            }
        }
        else
        {
            var classMapIndexer = smallClassMap.GetGenericIndexer<ushort>();
            for (var y = 0; y < decoded.Height; y++)
            {
                var rowOffset = y * decoded.Width;
                for (var x = 0; x < decoded.Width; x++)
                {
                    classMapIndexer[y, x] = (ushort)decoded.ClassIds[rowOffset + x];
                }
            }
        }

        Mat? finalClassMap = null;
        Mat? coloredMap = null;
        Dictionary<string, Mat>? classMasks = null;
        try
        {
            finalClassMap = new Mat();
            Cv2.Resize(smallClassMap, finalClassMap, sourceImage.Size(), 0, 0, InterpolationFlags.Nearest);

            coloredMap = BuildColoredMap(finalClassMap, numClasses);
            classMasks = BuildClassMasks(finalClassMap, decoded.SelectedMaskClassIds, classNames);

            return new SegmentationExecutionResult(
                finalClassMap,
                coloredMap,
                classMasks,
                decoded.PresentClasses.Select(static s => s.ClassName).ToArray(),
                maxClassMasks,
                decoded.OmittedClassMaskCount);
        }
        catch
        {
            finalClassMap?.Dispose();
            coloredMap?.Dispose();
            if (classMasks != null)
            {
                foreach (var mask in classMasks.Values)
                {
                    mask.Dispose();
                }
            }

            throw;
        }
    }

    private static (float[] Data, int[] Dims) ExtractOutputTensorAsFloat(DisposableNamedOnnxValue outputValue)
    {
        if (outputValue.Value is Tensor<float> floatTensor)
        {
            return (floatTensor is DenseTensor<float> dense ? dense.Buffer.ToArray() : floatTensor.ToArray(), floatTensor.Dimensions.ToArray());
        }

        if (outputValue.Value is Tensor<long> longTensor)
        {
            var src = longTensor.ToArray();
            var converted = new float[src.Length];
            for (var i = 0; i < src.Length; i++)
            {
                converted[i] = src[i];
            }

            return (converted, longTensor.Dimensions.ToArray());
        }

        if (outputValue.Value is Tensor<int> intTensor)
        {
            var src = intTensor.ToArray();
            var converted = new float[src.Length];
            for (var i = 0; i < src.Length; i++)
            {
                converted[i] = src[i];
            }

            return (converted, intTensor.Dimensions.ToArray());
        }

        var fallback = outputValue.AsTensor<float>();
        return (fallback is DenseTensor<float> denseFallback ? denseFallback.Buffer.ToArray() : fallback.ToArray(), fallback.Dimensions.ToArray());
    }

    private static DenseTensor<float> PreprocessImage(
        Mat sourceImage,
        int inputWidth,
        int inputHeight,
        SegmentationChannelOrder channelOrder,
        float[] mean,
        float[] std,
        bool scaleToUnitRange,
        bool nhwc = false)
    {
        using var prepared = EnsureThreeChannelSafe(sourceImage);
        using var resized = new Mat();
        Cv2.Resize(prepared, resized, new Size(inputWidth, inputHeight), 0, 0, InterpolationFlags.Linear);

        using var floatImage = ConvertToFloat32BgrSafe(resized, scaleToUnitRange);

        var tensor = nhwc
            ? new DenseTensor<float>([1, inputHeight, inputWidth, 3])
            : new DenseTensor<float>([1, 3, inputHeight, inputWidth]);
        var indexer = floatImage.GetGenericIndexer<Vec3f>();

        for (var y = 0; y < inputHeight; y++)
        {
            for (var x = 0; x < inputWidth; x++)
            {
                var pixel = indexer[y, x];
                var c0 = channelOrder == SegmentationChannelOrder.RGB ? pixel.Item2 : pixel.Item0;
                var c1 = pixel.Item1;
                var c2 = channelOrder == SegmentationChannelOrder.RGB ? pixel.Item0 : pixel.Item2;

                var v0 = (c0 - mean[0]) / std[0];
                var v1 = (c1 - mean[1]) / std[1];
                var v2 = (c2 - mean[2]) / std[2];

                if (nhwc)
                {
                    tensor[0, y, x, 0] = v0;
                    tensor[0, y, x, 1] = v1;
                    tensor[0, y, x, 2] = v2;
                }
                else
                {
                    tensor[0, 0, y, x] = v0;
                    tensor[0, 1, y, x] = v1;
                    tensor[0, 2, y, x] = v2;
                }
            }
        }

        return tensor;
    }

    /// <summary>
    /// 使用 Cv2.Split/Merge 提取或复制三通道，避免 Cv2.CvtColor 在 CV_16SC3/C4 及 CV_64FC3/C4 上发生原生位深崩溃。
    /// </summary>
    private static Mat EnsureThreeChannelSafe(Mat image)
    {
        var channels = image.Channels();
        if (channels == 3)
        {
            return image.Clone();
        }

        var result = new Mat();
        if (channels == 1)
        {
            Cv2.Merge([image, image, image], result);
            return result;
        }

        if (channels == 4)
        {
            Mat[]? split = null;
            try
            {
                Cv2.Split(image, out split);
                Cv2.Merge([split[0], split[1], split[2]], result);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
            finally
            {
                if (split != null)
                {
                    foreach (var ch in split)
                    {
                        ch.Dispose();
                    }
                }
            }
        }

        result.Dispose();
        throw new InvalidOperationException($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.");
    }

    internal static Mat ConvertToFloat32BgrSafe(Mat bgrImage, bool scaleToUnitRange)
    {
        var depth = bgrImage.Depth();
        var output = new Mat();
        try
        {
            if (depth == MatType.CV_8U)
            {
                bgrImage.ConvertTo(output, MatType.CV_32FC3, scaleToUnitRange ? 1.0 / 255.0 : 1.0);
                return output;
            }

            if (depth == MatType.CV_16U)
            {
                bgrImage.ConvertTo(output, MatType.CV_32FC3, scaleToUnitRange ? 1.0 / ushort.MaxValue : 1.0);
                return output;
            }

            if (depth == MatType.CV_16S)
            {
                if (scaleToUnitRange)
                {
                    const double span = short.MaxValue - (double)short.MinValue;
                    const double scale = 1.0 / span;
                    const double shift = -short.MinValue * scale;
                    bgrImage.ConvertTo(output, MatType.CV_32FC3, scale, shift);
                }
                else
                {
                    bgrImage.ConvertTo(output, MatType.CV_32FC3, 1.0, 0.0);
                }

                return output;
            }

            if (depth == MatType.CV_32F || depth == MatType.CV_64F)
            {
                var (globalMin, globalMax) = GetGlobalMinMaxAcrossChannels(bgrImage);
                var plan = SemanticSegmentationCore.ComputeFloatNormalizationPlan(globalMin, globalMax, scaleToUnitRange);
                if (plan.UseConstantFill)
                {
                    output.Dispose();
                    return new Mat(bgrImage.Rows, bgrImage.Cols, MatType.CV_32FC3, Scalar.All(plan.ConstantFillValue));
                }

                bgrImage.ConvertTo(output, MatType.CV_32FC3, plan.Scale, plan.Shift);
                return output;
            }

            bgrImage.ConvertTo(output, MatType.CV_32FC3, 1.0, 0.0);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static (double Min, double Max) GetGlobalMinMaxAcrossChannels(Mat image)
    {
        Mat[]? channels = null;
        try
        {
            Cv2.Split(image, out channels);
            var minVal = double.PositiveInfinity;
            var maxVal = double.NegativeInfinity;
            foreach (var ch in channels)
            {
                Cv2.MinMaxLoc(ch, out double chMin, out double chMax);
                if (!double.IsFinite(chMin) || !double.IsFinite(chMax))
                {
                    return (double.NaN, double.NaN);
                }

                if (chMin < minVal) minVal = chMin;
                if (chMax > maxVal) maxVal = chMax;
            }

            return (minVal, maxVal);
        }
        finally
        {
            if (channels != null)
            {
                foreach (var ch in channels)
                {
                    ch.Dispose();
                }
            }
        }
    }

    private static Mat BuildColoredMap(Mat classMap, int numClasses)
    {
        var colored = new Mat(classMap.Rows, classMap.Cols, MatType.CV_8UC3, Scalar.Black);
        var colorIndexer = colored.GetGenericIndexer<Vec3b>();

        if (classMap.Type() == MatType.CV_8UC1)
        {
            var classIndexer = classMap.GetGenericIndexer<byte>();
            for (var y = 0; y < classMap.Rows; y++)
            {
                for (var x = 0; x < classMap.Cols; x++)
                {
                    var c = SemanticSegmentationCore.GetPaletteColor(classIndexer[y, x], numClasses);
                    colorIndexer[y, x] = new Vec3b(c.B, c.G, c.R);
                }
            }
        }
        else
        {
            var classIndexer = classMap.GetGenericIndexer<ushort>();
            for (var y = 0; y < classMap.Rows; y++)
            {
                for (var x = 0; x < classMap.Cols; x++)
                {
                    var c = SemanticSegmentationCore.GetPaletteColor(classIndexer[y, x], numClasses);
                    colorIndexer[y, x] = new Vec3b(c.B, c.G, c.R);
                }
            }
        }

        return colored;
    }

    internal static Dictionary<string, Mat> BuildClassMasks(
        Mat classMap,
        IReadOnlyList<int> selectedClassIds,
        string[] classNames)
    {
        var masks = new Dictionary<string, Mat>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (var i = 0; i < selectedClassIds.Count; i++)
            {
                var classId = selectedClassIds[i];
                var baseKey = classNames[classId];
                var key = baseKey;
                if (masks.ContainsKey(key))
                {
                    key = $"{baseKey}#{classId}";
                    var suffix = 1;
                    while (masks.ContainsKey(key))
                    {
                        key = $"{baseKey}#{classId}_{suffix++}";
                    }
                }

                var mask = new Mat();
                try
                {
                    Cv2.Compare(classMap, classId, mask, CmpType.EQ);
                    masks.Add(key, mask);
                }
                catch
                {
                    mask.Dispose();
                    throw;
                }
            }

            return masks;
        }
        catch
        {
            foreach (var mask in masks.Values)
            {
                mask.Dispose();
            }

            throw;
        }
    }

    private sealed record SegmentationExecutionResult(
        Mat SegmentationMap,
        Mat ColoredMap,
        Dictionary<string, Mat> ClassMasks,
        string[] PresentClasses,
        int MaxClassMasks,
        int OmittedClassMaskCount);
}
