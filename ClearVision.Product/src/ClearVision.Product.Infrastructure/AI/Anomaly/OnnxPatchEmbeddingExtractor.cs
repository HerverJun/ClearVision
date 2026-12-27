using System.Collections.Concurrent;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.AI.Anomaly;

internal static class OnnxPatchEmbeddingExtractor
{
    private const int MaxCachedSessions = 4;

    private static readonly ConcurrentDictionary<string, CachedSession> SessionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> SessionLocks = new(StringComparer.OrdinalIgnoreCase);

    internal readonly record struct OutputTensorData(float[] Values, int[] Dimensions);

    internal interface IEmbeddingSession : IDisposable
    {
        IReadOnlyList<int> InputDimensions { get; }

        float[] Run(DenseTensor<float> inputTensor);

        IReadOnlyList<OutputTensorData> RunAllOutputs(DenseTensor<float> inputTensor)
        {
            var single = Run(inputTensor);
            return [new OutputTensorData(single, [1, single.Length])];
        }
    }

    private sealed class OnnxRuntimeEmbeddingSession : IEmbeddingSession
    {
        private readonly InferenceSession _session;
        private readonly string _inputName;

        public OnnxRuntimeEmbeddingSession(InferenceSession session)
        {
            _session = session;
            var input = session.InputMetadata.First();
            _inputName = input.Key;
            InputDimensions = input.Value.Dimensions;
        }

        public IReadOnlyList<int> InputDimensions { get; }

        public float[] Run(DenseTensor<float> inputTensor)
        {
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, inputTensor)]);
            return results.First().AsTensor<float>().ToArray();
        }

        public IReadOnlyList<OutputTensorData> RunAllOutputs(DenseTensor<float> inputTensor)
        {
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, inputTensor)]);
            var outputs = new List<OutputTensorData>();
            foreach (var item in results)
            {
                var tensor = item.AsTensor<float>();
                outputs.Add(new OutputTensorData(tensor.ToArray(), tensor.Dimensions.ToArray()));
            }

            return outputs;
        }

        public void Dispose()
        {
            _session.Dispose();
        }
    }

    private sealed class CachedSession : IDisposable
    {
        private int _leaseCount;
        private int _disposeRequested;
        private int _disposed;
        private long _lastAccessTicks;

        public CachedSession(IEmbeddingSession session, OnnxModelFileIdentity modelIdentity)
        {
            Session = session;
            ModelIdentity = modelIdentity;
            _lastAccessTicks = DateTime.UtcNow.Ticks;
        }

        public IEmbeddingSession Session { get; }
        private OnnxModelFileIdentity ModelIdentity { get; }
        public DateTime LastAccessUtc => new(Interlocked.Read(ref _lastAccessTicks), DateTimeKind.Utc);

        public bool Matches(OnnxModelFileIdentity modelIdentity)
        {
            return string.Equals(modelIdentity.CanonicalPath, ModelIdentity.CanonicalPath, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(modelIdentity.ContentSha256, ModelIdentity.ContentSha256, StringComparison.OrdinalIgnoreCase);
        }

        public bool TryAcquireLease(out SessionLease lease)
        {
            lease = null!;

            if (Volatile.Read(ref _disposeRequested) != 0)
            {
                return false;
            }

            Interlocked.Increment(ref _leaseCount);
            if (Volatile.Read(ref _disposeRequested) != 0)
            {
                ReleaseLease();
                return false;
            }

            Touch();
            lease = new SessionLease(this);
            return true;
        }

        public void Touch()
        {
            Interlocked.Exchange(ref _lastAccessTicks, DateTime.UtcNow.Ticks);
        }

        public void Dispose()
        {
            Retire();
        }

        public void Retire()
        {
            if (Interlocked.Exchange(ref _disposeRequested, 1) == 0 &&
                Volatile.Read(ref _leaseCount) == 0)
            {
                DisposeSession();
            }
        }

        private void ReleaseLease()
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

        public sealed class SessionLease : IDisposable
        {
            private CachedSession? _owner;

            public SessionLease(CachedSession owner)
            {
                _owner = owner;
            }

            public IEmbeddingSession Session => _owner?.Session
                ?? throw new ObjectDisposedException(nameof(SessionLease));

            public void Dispose()
            {
                Interlocked.Exchange(ref _owner, null)?.ReleaseLease();
            }
        }
    }

    public static float[] ExtractEmbedding(Mat patch, SimplePatchCoreOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.EmbeddingModelPath))
        {
            throw new InvalidOperationException("EmbeddingModelPath is required when FeatureExtractorId is 'onnx_embedding'.");
        }

        using var lease = GetOrCreateSessionLease(options.EmbeddingModelPath, options.EmbeddingModelSha256);
        var session = lease.Session;
        var dimensions = session.InputDimensions;
        var inputHeight = ResolveImageDimension(dimensions, 2, options.PatchSize);
        var inputWidth = ResolveImageDimension(dimensions, 3, options.PatchSize);
        return ExtractSingleEmbeddingWithSession(session, inputWidth, inputHeight, patch, options, PreprocessPatch);
    }

    public static IReadOnlyList<float[]> ExtractEmbeddings(IReadOnlyList<Mat> patches, SimplePatchCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(patches);

        if (patches.Count == 0)
        {
            return [];
        }

        if (patches.Any(patch => patch == null || patch.Empty()))
        {
            throw new InvalidOperationException("Embedding extraction received an empty patch.");
        }

        return ExtractEmbeddingsCore(patches, options, PreprocessPatch, PreprocessPatches);
    }

    /// <summary>
    /// 整图一次前向推理提取多尺度空间特征图（PatchCore Feature Map 模式），
    /// 替代逐 Patch 循环调用 ONNX，显著提升推理速度并保留全局上下文感受野。
    /// </summary>
    public static List<AnomalyDetectionCore.SpatialPatchFeature> ExtractSpatialFeatureMap(
        Mat fullImage,
        SimplePatchCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(fullImage);
        ArgumentNullException.ThrowIfNull(options);

        if (fullImage.Empty())
        {
            throw new InvalidOperationException("Spatial feature map extraction received an empty image.");
        }

        if (string.IsNullOrWhiteSpace(options.EmbeddingModelPath))
        {
            throw new InvalidOperationException("EmbeddingModelPath is required when FeatureExtractorId is 'onnx_feature_map'.");
        }

        using var lease = GetOrCreateSessionLease(options.EmbeddingModelPath, options.EmbeddingModelSha256);
        var session = lease.Session;
        var dimensions = session.InputDimensions;
        var inputHeight = ResolveImageDimension(dimensions, 2, 224);
        var inputWidth = ResolveImageDimension(dimensions, 3, 224);

        var tensor = PreprocessPatch(fullImage, inputWidth, inputHeight, options);
        var outputs = session.RunAllOutputs(tensor);
        if (outputs.Count == 0)
        {
            throw new InvalidOperationException("ONNX feature map model produced no outputs.");
        }

        var spatialMaps = new List<AnomalyDetectionCore.SpatialFeatureMapTensor>(outputs.Count);
        foreach (var output in outputs)
        {
            if (output.Dimensions.Length is 3 or 4)
            {
                spatialMaps.Add(AnomalyDetectionCore.ParseSpatialFeatureMap(output.Values, output.Dimensions));
            }
        }

        if (spatialMaps.Count == 0)
        {
            throw new InvalidOperationException(
                "ONNX model does not expose any 3D/4D spatial feature map outputs required by 'onnx_feature_map'.");
        }

        return AnomalyDetectionCore.MergeMultiScaleFeatureMaps(spatialMaps, fullImage.Cols, fullImage.Rows);
    }

    internal static IReadOnlyList<float[]> ExtractEmbeddingsCore<TPatch>(
        IReadOnlyList<TPatch> patches,
        SimplePatchCoreOptions options,
        Func<TPatch, int, int, SimplePatchCoreOptions, DenseTensor<float>> preprocessSingle,
        Func<IReadOnlyList<TPatch>, int, int, int, int, SimplePatchCoreOptions, DenseTensor<float>> preprocessBatch,
        Func<string, IEmbeddingSession>? sessionFactory = null)
    {
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentNullException.ThrowIfNull(options);

        if (patches.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(options.EmbeddingModelPath))
        {
            throw new InvalidOperationException("EmbeddingModelPath is required when FeatureExtractorId is 'onnx_embedding'.");
        }

        using var lease = GetOrCreateSessionLease(options.EmbeddingModelPath, options.EmbeddingModelSha256, sessionFactory);
        var session = lease.Session;
        var dimensions = session.InputDimensions;
        var inputHeight = ResolveImageDimension(dimensions, 2, options.PatchSize);
        var inputWidth = ResolveImageDimension(dimensions, 3, options.PatchSize);
        var maxBatchSize = ResolveBatchSize(dimensions, patches.Count);

        if (maxBatchSize <= 1)
        {
            // 在已持有的 SessionLease 内直接复用 lease.Session 逐 Patch 推理，避免递归获取租约重算文件哈希
            var singleBatchEmbeddings = new List<float[]>(patches.Count);
            foreach (var patch in patches)
            {
                singleBatchEmbeddings.Add(ExtractSingleEmbeddingWithSession(
                    session,
                    inputWidth,
                    inputHeight,
                    patch,
                    options,
                    preprocessSingle));
            }

            return singleBatchEmbeddings;
        }

        var embeddings = new List<float[]>(patches.Count);
        for (var start = 0; start < patches.Count; start += maxBatchSize)
        {
            var batchSize = Math.Min(maxBatchSize, patches.Count - start);
            var tensor = preprocessBatch(patches, start, batchSize, inputWidth, inputHeight, options);
            var flattened = session.Run(tensor);
            foreach (var embedding in SplitAndNormalizeEmbeddings(flattened, batchSize))
            {
                embeddings.Add(embedding);
            }
        }

        return embeddings;
    }

    private static float[] ExtractSingleEmbeddingWithSession<TPatch>(
        IEmbeddingSession session,
        int inputWidth,
        int inputHeight,
        TPatch patch,
        SimplePatchCoreOptions options,
        Func<TPatch, int, int, SimplePatchCoreOptions, DenseTensor<float>> preprocessSingle)
    {
        var tensor = preprocessSingle(patch, inputWidth, inputHeight, options);
        var flattened = session.Run(tensor);
        if (flattened.Length == 0)
        {
            throw new InvalidOperationException("Embedding model returned an empty tensor.");
        }

        NormalizeInPlace(flattened);
        return flattened;
    }

    private static CachedSession.SessionLease GetOrCreateSessionLease(
        string modelPath,
        string expectedModelSha256,
        Func<string, IEmbeddingSession>? sessionFactory = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var observedIdentity = CaptureAndVerifyModelIdentity(modelPath, expectedModelSha256);
        if (TryGetCurrentCachedSession(observedIdentity, out var lease))
        {
            return lease;
        }

        var gate = SessionLocks.GetOrAdd(observedIdentity.CanonicalPath, _ => new SemaphoreSlim(1, 1));
        gate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentIdentity = CaptureAndVerifyModelIdentity(observedIdentity.CanonicalPath, expectedModelSha256);
            if (TryGetCurrentCachedSession(currentIdentity, out lease))
            {
                return lease;
            }

            var session = sessionFactory != null
                ? sessionFactory(currentIdentity.CanonicalPath)
                : CreateRuntimeSession(currentIdentity.CanonicalPath);
            var cachedSession = new CachedSession(session, currentIdentity);
            // 先为当前调用方锁定租约，再发布到共享缓存并执行容量淘汰，彻底杜绝新会话在租借前被并发淘汰销毁
            if (!cachedSession.TryAcquireLease(out lease))
            {
                cachedSession.Retire();
                throw new ObjectDisposedException(nameof(InferenceSession), "Newly created embedding ONNX session could not be leased.");
            }

            CachedSession? supersededSession = null;
            SessionCache.AddOrUpdate(
                currentIdentity.CanonicalPath,
                cachedSession,
                (_, existing) =>
                {
                    supersededSession = existing;
                    return cachedSession;
                });
            if (supersededSession != null && !ReferenceEquals(supersededSession, cachedSession))
            {
                supersededSession.Retire();
            }

            EnforceSessionCacheLimit(currentIdentity.CanonicalPath);
            return lease;
        }
        finally
        {
            gate.Release();
        }
    }

    private static IEmbeddingSession CreateRuntimeSession(string canonicalPath)
    {
        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };

        var session = new InferenceSession(canonicalPath, options);
        try
        {
            return new OnnxRuntimeEmbeddingSession(session);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal static OnnxModelFileIdentity CaptureAndVerifyModelIdentity(string modelPath, string expectedModelSha256)
    {
        var resolvedModelPath = Path.GetFullPath(modelPath);
        if (!File.Exists(resolvedModelPath))
        {
            throw new FileNotFoundException("Embedding ONNX model was not found.", resolvedModelPath);
        }

        var identity = OnnxModelFileIdentity.Capture(resolvedModelPath);
        if (!string.Equals(identity.ContentSha256, expectedModelSha256?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Embedding model SHA mismatch before inference. Expected={expectedModelSha256}, actual={identity.ContentSha256.ToLowerInvariant()}.");
        }

        return identity;
    }

    internal static void ClearSessionCache()
    {
        foreach (var key in SessionCache.Keys)
        {
            if (SessionCache.TryRemove(key, out var cached))
            {
                cached.Retire();
            }

            OnnxModelFileIdentity.ClearMetadataCache(key);
        }
    }

    private static bool TryGetCurrentCachedSession(
        OnnxModelFileIdentity modelIdentity,
        out CachedSession.SessionLease lease)
    {
        lease = null!;

        if (!SessionCache.TryGetValue(modelIdentity.CanonicalPath, out var cached))
        {
            return false;
        }

        if (cached.Matches(modelIdentity))
        {
            return cached.TryAcquireLease(out lease);
        }

        if (SessionCache.TryRemove(new KeyValuePair<string, CachedSession>(modelIdentity.CanonicalPath, cached)))
        {
            cached.Retire();
        }

        return false;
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

    private static DenseTensor<float> PreprocessPatch(Mat patch, int inputWidth, int inputHeight, SimplePatchCoreOptions options)
    {
        var preprocess = RequirePreprocess(options);
        using var prepared = EnsureThreeChannel(patch);
        using var resized = new Mat();
        Cv2.Resize(prepared, resized, new Size(inputWidth, inputHeight), 0, 0, ResolveInterpolation(preprocess.Interpolation));

        using var floatImage = new Mat();
        resized.ConvertTo(floatImage, MatType.CV_32FC3, preprocess.Scale);

        var tensor = new DenseTensor<float>([1, 3, inputHeight, inputWidth]);
        var indexer = floatImage.GetGenericIndexer<Vec3f>();
        for (var y = 0; y < inputHeight; y++)
        {
            for (var x = 0; x < inputWidth; x++)
            {
                var pixel = indexer[y, x];
                WritePixel(tensor, 0, y, x, pixel, preprocess);
            }
        }

        return tensor;
    }

    private static DenseTensor<float> PreprocessPatches(
        IReadOnlyList<Mat> patches,
        int start,
        int batchSize,
        int inputWidth,
        int inputHeight,
        SimplePatchCoreOptions options)
    {
        var preprocess = RequirePreprocess(options);
        var tensor = new DenseTensor<float>([batchSize, 3, inputHeight, inputWidth]);

        for (var batchIndex = 0; batchIndex < batchSize; batchIndex++)
        {
            using var prepared = EnsureThreeChannel(patches[start + batchIndex]);
            using var resized = new Mat();
            Cv2.Resize(prepared, resized, new Size(inputWidth, inputHeight), 0, 0, ResolveInterpolation(preprocess.Interpolation));

            using var floatImage = new Mat();
            resized.ConvertTo(floatImage, MatType.CV_32FC3, preprocess.Scale);

            var indexer = floatImage.GetGenericIndexer<Vec3f>();
            for (var y = 0; y < inputHeight; y++)
            {
                for (var x = 0; x < inputWidth; x++)
                {
                    var pixel = indexer[y, x];
                    WritePixel(tensor, batchIndex, y, x, pixel, preprocess);
                }
            }
        }

        return tensor;
    }

    private static AnomalyEmbeddingPreprocessSpec RequirePreprocess(SimplePatchCoreOptions options)
    {
        return options.EmbeddingPreprocess
            ?? throw new InvalidOperationException("Manifest-declared ONNX preprocessing is required; no implicit ImageNet or RGB/0-1 default is permitted.");
    }

    private static InterpolationFlags ResolveInterpolation(string interpolation)
    {
        return interpolation.Trim().ToLowerInvariant() switch
        {
            "area" => InterpolationFlags.Area,
            "cubic" => InterpolationFlags.Cubic,
            "nearest" => InterpolationFlags.Nearest,
            _ => InterpolationFlags.Linear
        };
    }

    private static void WritePixel(
        DenseTensor<float> tensor,
        int batchIndex,
        int y,
        int x,
        Vec3f pixel,
        AnomalyEmbeddingPreprocessSpec preprocess)
    {
        var channels = preprocess.ColorOrder.Equals("RGB", StringComparison.OrdinalIgnoreCase)
            ? new[] { pixel.Item2, pixel.Item1, pixel.Item0 }
            : new[] { pixel.Item0, pixel.Item1, pixel.Item2 };
        for (var channel = 0; channel < 3; channel++)
        {
            tensor[batchIndex, channel, y, x] = (float)((channels[channel] - preprocess.Mean[channel]) / preprocess.Std[channel]);
        }
    }

    private static Mat EnsureThreeChannel(Mat source)
    {
        if (source.Channels() == 3)
        {
            return source.Clone();
        }

        var converted = new Mat();
        if (source.Channels() == 1)
        {
            Cv2.CvtColor(source, converted, ColorConversionCodes.GRAY2BGR);
        }
        else
        {
            Cv2.CvtColor(source, converted, ColorConversionCodes.BGRA2BGR);
        }

        return converted;
    }

    private static int ResolveImageDimension(IReadOnlyList<int> dimensions, int index, int fallback)
    {
        if (dimensions.Count <= index)
        {
            return Math.Max(1, fallback);
        }

        var value = dimensions[index];
        return value > 0 ? value : Math.Max(1, fallback);
    }

    private static int ResolveBatchSize(IReadOnlyList<int> dimensions, int requestedBatchSize)
    {
        if (dimensions.Count == 0)
        {
            return 1;
        }

        var batchDimension = dimensions[0];
        if (batchDimension <= 0)
        {
            return requestedBatchSize;
        }

        return Math.Max(1, batchDimension);
    }

    private static IEnumerable<float[]> SplitAndNormalizeEmbeddings(float[] flattened, int batchSize)
    {
        if (flattened.Length == 0)
        {
            throw new InvalidOperationException("Embedding model returned an empty tensor.");
        }

        if (batchSize == 1)
        {
            NormalizeInPlace(flattened);
            yield return flattened;
            yield break;
        }

        if (flattened.Length % batchSize != 0)
        {
            throw new InvalidOperationException(
                $"Embedding tensor length {flattened.Length} is not divisible by batch size {batchSize}.");
        }

        var embeddingLength = flattened.Length / batchSize;
        for (var batchIndex = 0; batchIndex < batchSize; batchIndex++)
        {
            var embedding = new float[embeddingLength];
            Array.Copy(flattened, batchIndex * embeddingLength, embedding, 0, embeddingLength);
            NormalizeInPlace(embedding);
            yield return embedding;
        }
    }

    private static void NormalizeInPlace(float[] values)
    {
        if (!AnomalyDetectionCore.NormalizeL2InPlace(values) &&
            AnomalyDetectionCore.HasNonFiniteValues(values))
        {
            throw new InvalidOperationException("Embedding model returned non-finite feature values (NaN or Infinity).");
        }
    }
}
