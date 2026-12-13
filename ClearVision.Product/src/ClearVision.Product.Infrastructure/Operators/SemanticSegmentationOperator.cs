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
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "ONNX 像素级多类别语义分割推理",
    CoreApi = "Microsoft.ML.OnnxRuntime.InferenceSession + NCHW 均值方差归一化预处理 + 逐像素 ArgMax 类别解码与伪彩色/掩码生成",
    ImplementationStrategy = "支持显式 ONNX 模型路径（ModelPath）与模型目录资产（ModelCatalogPath + ModelId）双模式解析，采用带引用计数租约与文件变更指纹校验的会话缓存（最多缓存 4 个会话）；将输入图像缩放并按指定通道顺序（RGB/BGR）、[0,1] 缩放及 Mean/Std 归一化为 NCHW 张量执行推理，支持 [1,C,H,W] 或 [1,H,W,C] 输出张量逐像素取最大响应类别并还原至原图尺寸，输出单通道类别索引图、伪彩色叠加图及受 MaxClassMasks 数量上限保护的按类别二值掩码字典。",
    TimeComplexity = "预处理与后处理解码 O(W_in*H_in*C + W*H*K)（C 为总类别数，K 为实际生成单类掩码数）；主体耗时取决于分割网络算力开销",
    TypicalLatency = "512x512 轻量分割模型在 CUDA 上约 5~20 ms，CPU 上约 40~200 ms",
    SpaceComplexity = "O(M_model + W_in*H_in*C + K*W*H)（含模型会话、输出类别张量及 K 张单类掩码图像）",
    SuitableUseCases = new[] { "涂胶轨迹完整性、焊缝区域提取、多材质表面缺陷像素级面积测量与复杂形状区域分割。", "需要将特定目标类别的二值掩码（ClassMasks）直接提取给下游 Blob 连通域或几何测量算子的组合流程。" },
    UnsuitableUseCases = new[] { "需要区分同一类别下相互粘连的独立个体实例的任务（语义分割不区分同类不同实例，需用实例分割或目标检测）。", "高分辨率大图直接全尺寸输入未缩放导致的显存或延迟超标场景。" },
    KnownLimitations = new[] { "当画面中出现的类别数超过 MaxClassMasks 上限时，超出部分的单类二值掩码将被截断省略并记录于 OmittedClassMaskCount。", "ExecutionProvider 设为 cuda 时要求运行环境已正确部署匹配的 CUDA/cuDNN 动态库，否则会话创建将报错。" },
    Dependencies = new[] { "Microsoft.ML.OnnxRuntime", "OpenCvSharp" }
)]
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
[OutputPort("PresentClasses", "Present Classes", PortDataType.Any, Description = "当前画面内实际出现的所有类别统计列表（包含类别索引、类别名与像素面积信息）。")]
[OutputPort("ResolvedModelPath", "Resolved Model Path", PortDataType.String, Description = "经显式路径或模型目录解析后实际加载的本地 ONNX 分割模型文件路径。")]
[OutputPort("ResolvedModelId", "Resolved Model Id", PortDataType.String, Description = "通过模型目录加载时解析生效的模型唯一标识 ID（直接指定路径时为空）。")]
[OutputPort("ResolvedModelCatalogPath", "Resolved Model Catalog Path", PortDataType.String, Description = "通过模型目录加载时实际读取的模型目录清单 JSON 文件路径。")]
[OutputPort("ModelSource", "Model Source", PortDataType.String, Description = "模型加载来源标识（explicit_path 为显式路径，model_catalog 为模型目录资产）。")]
[OutputPort("ModelProvenance", "Model Provenance", PortDataType.Any, Description = "包含模型来源、文件标识、目录配置及解析路径的模型溯源元数据负载。")]
[OperatorParam("ModelId", "Model Id", "string", DefaultValue = "", Description = "从模型目录（ModelCatalog）中检索语义分割 ONNX 模型的标识 ID（与 ModelPath 二选一互斥）。")]
[OperatorParam("ModelCatalogPath", "Model Catalog Path", "file", DefaultValue = "", Description = "自定义模型目录 JSON 清单文件路径；配合 ModelId 解析分割模型与默认输入尺寸/类别名。")]
[OperatorParam("ModelPath", "Model Path", "file", DefaultValue = "", Description = "直接指定的本地语义分割 ONNX 模型文件（.onnx）路径（与 ModelId 二选一互斥）。")]
[OperatorParam("InputSize", "Input Size", "string", DefaultValue = "512,512", Description = "送入分割网络前缩放的模型输入宽高（格式为 Width,Height，如 512,512；目录含尺寸时可自动覆盖默认值）。")]
[OperatorParam("NumClasses", "Num Classes", "int", DefaultValue = 21, Min = 2, Max = 4096, Description = "语义分割模型输出的类别通道总数（范围 2~4096，默认 21；保持默认值时优先读取模型目录类别数）。")]
[OperatorParam("ClassNames", "Class Names", "string", DefaultValue = "", Description = "类别名称定义，支持 JSON 字符串数组或英文逗号分隔列表；留空时优先采用模型目录 class_names。")]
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
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("Input image is required.");
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return OperatorExecutionOutput.Failure("Input image is invalid.");
        }

        ResolvedModelTarget modelTarget;
        try
        {
            modelTarget = ResolveModelTarget(@operator);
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

        var executionProvider = NormalizeExecutionProvider(GetStringParam(@operator, "ExecutionProvider", "cpu"));

        SessionLease sessionLease;
        try
        {
            sessionLease = await GetOrCreateSessionLeaseAsync(modelPath, executionProvider, cancellationToken);
        }
        catch (Exception ex)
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
        var modelCatalogEntry = modelTarget.Entry;
        var rawInputSize = GetStringParam(@operator, "InputSize", "512,512");
        var effectiveInputSize = ShouldUseCatalogInputSize(rawInputSize, modelCatalogEntry)
            ? $"{modelCatalogEntry!.InputSize[0]},{modelCatalogEntry.InputSize[1]}"
            : rawInputSize;

        if (!TryParseSize(effectiveInputSize, out var inputWidth, out var inputHeight))
        {
            return OperatorExecutionOutput.Failure("InputSize must be in 'width,height' format.");
        }

        var numClasses = ResolveNumClasses(@operator, modelCatalogEntry);
        if (!TryParseFloatTriplet(GetStringParam(@operator, "Mean", "0,0,0"), out var mean) ||
            !TryParseFloatTriplet(GetStringParam(@operator, "Std", "1,1,1"), out var std) ||
            std.Any(x => x <= 0f))
        {
            return OperatorExecutionOutput.Failure("Mean/Std must contain 3 numeric values and Std must be > 0.");
        }

        var useUnitRange = GetBoolParam(@operator, "ScaleToUnitRange", true);
        SegmentationChannelOrder channelOrder;
        try
        {
            channelOrder = ParseChannelOrder(GetStringParam(@operator, "ChannelOrder", "RGB"));
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure(ex.Message);
        }

        var classNames = ResolveClassNames(@operator, modelCatalogEntry, numClasses);
        var maxClassMasks = GetIntParam(@operator, "MaxClassMasks", 32, min: 0, max: 4096);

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
                    maxClassMasks,
                    channelOrder,
                    mean,
                    std,
                    useUnitRange),
                cancellationToken);
        }
        catch (OnnxRuntimeException ex)
        {
            Logger.LogError(ex, "Segmentation inference failed.");
            return OperatorExecutionOutput.Failure($"Segmentation inference failed: {ex.Message}");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Segmentation execution failed.");
            return OperatorExecutionOutput.Failure($"Segmentation execution failed: {ex.Message}");
        }

        var output = new Dictionary<string, object>
        {
            ["SegmentationMap"] = new ImageWrapper(executionResult.SegmentationMap),
            ["ColoredMap"] = new ImageWrapper(executionResult.ColoredMap),
            ["ClassMasks"] = executionResult.ClassMasks.ToDictionary(
                pair => pair.Key,
                pair => (object)new ImageWrapper(pair.Value),
                StringComparer.OrdinalIgnoreCase),
            ["ClassCount"] = executionResult.PresentClasses.Length,
            ["ClassMaskCount"] = executionResult.ClassMasks.Count,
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

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        ResolvedModelTarget modelTarget;
        try
        {
            modelTarget = ResolveModelTarget(@operator);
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

        var rawInputSize = GetStringParam(@operator, "InputSize", "512,512");
        var effectiveInputSize = ShouldUseCatalogInputSize(rawInputSize, modelCatalogEntry)
            ? $"{modelCatalogEntry!.InputSize[0]},{modelCatalogEntry.InputSize[1]}"
            : rawInputSize;

        if (!TryParseSize(effectiveInputSize, out _, out _))
        {
            return ValidationResult.Invalid("InputSize must be in 'width,height' format.");
        }

        _ = ResolveNumClasses(@operator, modelCatalogEntry);

        if (!TryParseFloatTriplet(GetStringParam(@operator, "Mean", "0,0,0"), out _))
        {
            return ValidationResult.Invalid("Mean must contain 3 numeric values.");
        }

        if (!TryParseFloatTriplet(GetStringParam(@operator, "Std", "1,1,1"), out var std) || std.Any(x => x <= 0f))
        {
            return ValidationResult.Invalid("Std must contain 3 positive numeric values.");
        }

        var executionProvider = NormalizeExecutionProvider(GetStringParam(@operator, "ExecutionProvider", "cpu"));
        if (executionProvider is not ("cpu" or "cuda"))
        {
            return ValidationResult.Invalid("ExecutionProvider must be 'cpu' or 'cuda'.");
        }

        _ = ParseChannelOrder(GetStringParam(@operator, "ChannelOrder", "RGB"));
        _ = ResolveClassNames(@operator, modelCatalogEntry, ResolveNumClasses(@operator, modelCatalogEntry));
        _ = GetIntParam(@operator, "MaxClassMasks", 32, min: 0, max: 4096);

        return ValidationResult.Valid();
    }

    private ResolvedModelTarget ResolveModelTarget(Operator @operator)
    {
        var modelPath = GetStringParam(@operator, "ModelPath", string.Empty);
        var modelId = GetStringParam(@operator, "ModelId", string.Empty);
        var modelCatalogPath = GetStringParam(@operator, "ModelCatalogPath", string.Empty);

        var resolved = ModelCatalog.ResolveExplicitOrCatalog(
            modelPath,
            modelId,
            modelCatalogPath,
            SupportedCatalogTypes);

        if (string.IsNullOrWhiteSpace(resolved.ResolvedPath))
        {
            throw new InvalidOperationException("ModelPath or ModelId is required.");
        }

        return resolved;
    }

    private static bool ShouldUseCatalogInputSize(string rawInputSize, ModelCatalogEntry? modelCatalogEntry)
    {
        return modelCatalogEntry?.InputSize?.Length == 2 &&
               string.Equals(rawInputSize.Trim(), "512,512", StringComparison.OrdinalIgnoreCase);
    }

    private int ResolveNumClasses(Operator @operator, ModelCatalogEntry? modelCatalogEntry)
    {
        var configured = GetIntParam(@operator, "NumClasses", 21, min: 2, max: 4096);
        if (configured == 21 && modelCatalogEntry?.NumClasses > 0)
        {
            return modelCatalogEntry.NumClasses;
        }

        return configured;
    }

    private string[] ResolveClassNames(Operator @operator, ModelCatalogEntry? modelCatalogEntry, int numClasses)
    {
        var rawClassNames = GetStringParam(@operator, "ClassNames", string.Empty);
        if (string.IsNullOrWhiteSpace(rawClassNames) && modelCatalogEntry?.ClassNames?.Length > 0)
        {
            return ParseClassNames(JsonSerializer.Serialize(modelCatalogEntry.ClassNames), numClasses);
        }

        return ParseClassNames(rawClassNames, numClasses);
    }

    private async Task<SessionLease> GetOrCreateSessionLeaseAsync(string modelPath, string executionProvider, CancellationToken cancellationToken)
    {
        var effectiveProvider = executionProvider == "cuda" && !GpuAvailabilityChecker.IsCudaAvailable ? "cpu" : executionProvider;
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

            var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
            };

            if (effectiveProvider == "cuda")
            {
                options.AppendExecutionProvider_CUDA(0);
            }

            var session = new InferenceSession(snapshot.Content, options);
            var cached = new CachedSession(session);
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

        foreach (var candidate in SessionCache
                     .Where(entry => !entry.Key.Equals(protectedKey, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(entry => entry.Value.LastAccessUtc))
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
        var inputName = session.InputMetadata.Keys.First();
        var tensor = PreprocessImage(sourceImage, inputWidth, inputHeight, channelOrder, mean, std, scaleToUnitRange);

        using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var output = results.First().AsTensor<float>();
        var dims = output.Dimensions.ToArray();

        if (dims.Length != 4)
        {
            throw new InvalidOperationException($"Segmentation output must be 4D. Actual rank: {dims.Length}.");
        }

        var isChannelsFirst = dims[1] == numClasses;
        var isChannelsLast = dims[3] == numClasses;
        if (!isChannelsFirst && !isChannelsLast)
        {
            throw new InvalidOperationException(
                $"Unable to infer class dimension from output shape [{string.Join(", ", dims)}] with NumClasses={numClasses}.");
        }

        var outputHeight = isChannelsFirst ? dims[2] : dims[1];
        var outputWidth = isChannelsFirst ? dims[3] : dims[2];

        var classMapType = numClasses <= byte.MaxValue ? MatType.CV_8UC1 : MatType.CV_16UC1;
        using var smallClassMap = new Mat(outputHeight, outputWidth, classMapType, Scalar.Black);
        var presentClasses = new HashSet<int>();

        if (classMapType == MatType.CV_8UC1)
        {
            var classMapIndexer = smallClassMap.GetGenericIndexer<byte>();
            for (var y = 0; y < outputHeight; y++)
            {
                for (var x = 0; x < outputWidth; x++)
                {
                    var bestClass = 0;
                    var bestScore = float.NegativeInfinity;
                    for (var c = 0; c < numClasses; c++)
                    {
                        var score = isChannelsFirst ? output[0, c, y, x] : output[0, y, x, c];
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestClass = c;
                        }
                    }

                    classMapIndexer[y, x] = (byte)bestClass;
                    presentClasses.Add(bestClass);
                }
            }
        }
        else
        {
            var classMapIndexer = smallClassMap.GetGenericIndexer<ushort>();
            for (var y = 0; y < outputHeight; y++)
            {
                for (var x = 0; x < outputWidth; x++)
                {
                    var bestClass = 0;
                    var bestScore = float.NegativeInfinity;
                    for (var c = 0; c < numClasses; c++)
                    {
                        var score = isChannelsFirst ? output[0, c, y, x] : output[0, y, x, c];
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestClass = c;
                        }
                    }

                    classMapIndexer[y, x] = (ushort)bestClass;
                    presentClasses.Add(bestClass);
                }
            }
        }

        var finalClassMap = new Mat();
        Cv2.Resize(smallClassMap, finalClassMap, sourceImage.Size(), 0, 0, InterpolationFlags.Nearest);

        var coloredMap = BuildColoredMap(finalClassMap, numClasses);
        var (classMasks, omittedClassMaskCount) = BuildClassMasks(finalClassMap, presentClasses, classNames, maxClassMasks);

        return new SegmentationExecutionResult(
            finalClassMap,
            coloredMap,
            classMasks,
            presentClasses.Select(c => classNames[c]).ToArray(),
            maxClassMasks,
            omittedClassMaskCount);
    }

    private static DenseTensor<float> PreprocessImage(
        Mat sourceImage,
        int inputWidth,
        int inputHeight,
        SegmentationChannelOrder channelOrder,
        float[] mean,
        float[] std,
        bool scaleToUnitRange)
    {
        using var prepared = EnsureThreeChannel(sourceImage);
        using var resized = new Mat();
        Cv2.Resize(prepared, resized, new Size(inputWidth, inputHeight), 0, 0, InterpolationFlags.Linear);

        using var floatImage = new Mat();
        resized.ConvertTo(floatImage, MatType.CV_32FC3, scaleToUnitRange ? 1.0 / 255.0 : 1.0);

        var tensor = new DenseTensor<float>([1, 3, inputHeight, inputWidth]);
        var indexer = floatImage.GetGenericIndexer<Vec3f>();

        for (var y = 0; y < inputHeight; y++)
        {
            for (var x = 0; x < inputWidth; x++)
            {
                var pixel = indexer[y, x];
                var c0 = channelOrder == SegmentationChannelOrder.RGB ? pixel.Item2 : pixel.Item0;
                var c1 = pixel.Item1;
                var c2 = channelOrder == SegmentationChannelOrder.RGB ? pixel.Item0 : pixel.Item2;

                tensor[0, 0, y, x] = (c0 - mean[0]) / std[0];
                tensor[0, 1, y, x] = (c1 - mean[1]) / std[1];
                tensor[0, 2, y, x] = (c2 - mean[2]) / std[2];
            }
        }

        return tensor;
    }

    private static Mat EnsureThreeChannel(Mat image)
    {
        if (image.Channels() == 3)
        {
            return image.Clone();
        }

        if (image.Channels() == 1)
        {
            var converted = new Mat();
            Cv2.CvtColor(image, converted, ColorConversionCodes.GRAY2BGR);
            return converted;
        }

        throw new InvalidOperationException($"Unsupported image channel count: {image.Channels()}.");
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
                    colorIndexer[y, x] = GetPaletteColor(classIndexer[y, x], numClasses);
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
                    colorIndexer[y, x] = GetPaletteColor(classIndexer[y, x], numClasses);
                }
            }
        }

        return colored;
    }

    private static (Dictionary<string, Mat> Masks, int OmittedCount) BuildClassMasks(
        Mat classMap,
        IEnumerable<int> presentClasses,
        string[] classNames,
        int maxClassMasks)
    {
        var orderedClasses = presentClasses.OrderBy(x => x).ToArray();
        var maskLimit = Math.Max(0, maxClassMasks);
        var emittedCount = Math.Min(maskLimit, orderedClasses.Length);
        var masks = new Dictionary<string, Mat>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < emittedCount; i++)
        {
            var classId = orderedClasses[i];
            var mask = new Mat();
            Cv2.Compare(classMap, classId, mask, CmpType.EQ);
            masks[classNames[classId]] = mask;
        }

        return (masks, orderedClasses.Length - emittedCount);
    }

    private static string NormalizeExecutionProvider(string executionProvider)
    {
        return string.IsNullOrWhiteSpace(executionProvider)
            ? "cpu"
            : executionProvider.Trim().ToLowerInvariant();
    }

    private static SegmentationChannelOrder ParseChannelOrder(string raw)
    {
        return raw.Trim().ToUpperInvariant() switch
        {
            "RGB" => SegmentationChannelOrder.RGB,
            "BGR" => SegmentationChannelOrder.BGR,
            _ => throw new InvalidOperationException("ChannelOrder must be RGB or BGR.")
        };
    }

    private static bool TryParseSize(string raw, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        return int.TryParse(parts[0], out width) &&
               int.TryParse(parts[1], out height) &&
               width > 0 &&
               height > 0;
    }

    private static bool TryParseFloatTriplet(string raw, out float[] values)
    {
        values = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
        {
            return false;
        }

        var parsed = new float[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!float.TryParse(parts[i], out parsed[i]))
            {
                return false;
            }
        }

        values = parsed;
        return true;
    }

    private static string[] ParseClassNames(string raw, int numClasses)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Enumerable.Range(0, numClasses).Select(i => $"class_{i}").ToArray();
        }

        string[] names;
        try
        {
            names = raw.TrimStart().StartsWith("[", StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<string[]>(raw) ?? []
                : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"ClassNames must be a JSON array or comma-separated list: {ex.Message}", ex);
        }

        if (names.Length == 0)
        {
            return Enumerable.Range(0, numClasses).Select(i => $"class_{i}").ToArray();
        }

        if (names.Length < numClasses)
        {
            var expanded = Enumerable.Range(0, numClasses).Select(i => i < names.Length ? names[i] : $"class_{i}").ToArray();
            return expanded;
        }

        return names.Take(numClasses).ToArray();
    }

    private static Vec3b GetPaletteColor(int classId, int numClasses)
    {
        if (numClasses <= 0)
        {
            return new Vec3b(0, 0, 0);
        }

        var hue = (classId * 53) % 180;
        using var hsv = new Mat(1, 1, MatType.CV_8UC3, new Scalar(hue, 220, 255));
        using var bgr = new Mat();
        Cv2.CvtColor(hsv, bgr, ColorConversionCodes.HSV2BGR);
        return bgr.Get<Vec3b>(0, 0);
    }

    private enum SegmentationChannelOrder
    {
        RGB = 0,
        BGR = 1
    }

    private sealed record SegmentationExecutionResult(
        Mat SegmentationMap,
        Mat ColoredMap,
        Dictionary<string, Mat> ClassMasks,
        string[] PresentClasses,
        int MaxClassMasks,
        int OmittedClassMaskCount);
}
