using System.Security.Cryptography;
using ClearVision.Product.Infrastructure.AI.Anomaly;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Collection(RuntimeConcurrencyCollection.Name)]
public sealed class OnnxPatchEmbeddingExtractorTests
{
    [Fact]
    public void ExtractEmbeddingsCore_LargeModel_ShouldHitMetadataIdentityCacheWithoutRehashing()
    {
        var tempDir = Directory.CreateTempSubdirectory("cv-onnx-embed-large-");
        var modelPath = Path.Combine(tempDir.FullName, "large_embedding.onnx");
        var createdSessions = new List<FakeEmbeddingSession>();

        try
        {
            var payload = new byte[96 * 1024];
            new Random(2026).NextBytes(payload);
            File.WriteAllBytes(modelPath, payload);
            var shaV1 = ComputeLowerSha256(payload);

            OnnxPatchEmbeddingExtractor.ClearSessionCache();
            OnnxModelFileIdentity.ClearMetadataCache(modelPath);

            var options = CreateOptions(modelPath, shaV1);
            var beforeFirstHash = OnnxModelFileIdentity.FullHashComputationCountForTests;

            // 首次加载（>64KiB）：锁外计算 1 次 SHA-256 并缓存元数据，锁内直接命中元数据缓存
            var warmup = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                new[] { 1f },
                options,
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            warmup.Should().HaveCount(1);
            createdSessions.Should().HaveCount(1);
            (OnnxModelFileIdentity.FullHashComputationCountForTests - beforeFirstHash).Should().Be(1);

            // 二次批量推理（6 个 Patch，maxBatchSize == 1）：复用缓存会话且零全文件重算哈希
            var beforeSecondHash = OnnxModelFileIdentity.FullHashComputationCountForTests;
            var batchInputs = new[] { 1f, 2f, 3f, 4f, 5f, 6f };
            var embeddings = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                batchInputs,
                options,
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            embeddings.Should().HaveCount(batchInputs.Length);
            createdSessions.Should().HaveCount(1, "cached session must be reused across calls");
            createdSessions[0].RunCount.Should().Be(1 + batchInputs.Length);
            (OnnxModelFileIdentity.FullHashComputationCountForTests - beforeSecondHash).Should().Be(
                0,
                "unchanged >64KiB ONNX model must hit OnnxModelFileIdentity O(1) metadata memo");
            foreach (var embedding in embeddings)
            {
                ComputeL2Norm(embedding).Should().BeApproximately(1.0f, 1e-5f);
            }

            // 热替换文件内容并推进修改时间戳：旧 SHA 立即报错，新 SHA 淘汰旧会话并重建
            payload[0] ^= 0xFF;
            File.WriteAllBytes(modelPath, payload);
            File.SetLastWriteTimeUtc(modelPath, File.GetLastWriteTimeUtc(modelPath).AddSeconds(2));
            var shaV2 = ComputeLowerSha256(payload);

            Action staleShaCall = () => OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                new[] { 1f },
                options,
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));
            staleShaCall.Should().Throw<InvalidOperationException>().WithMessage("*SHA mismatch*");

            var updatedOptions = CreateOptions(modelPath, shaV2);
            var afterUpdate = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                new[] { 2f },
                updatedOptions,
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            afterUpdate.Should().HaveCount(1);
            createdSessions.Should().HaveCount(2);
            createdSessions[0].IsDisposed.Should().BeTrue("superseded session must be retired and disposed");
            createdSessions[1].IsDisposed.Should().BeFalse();
        }
        finally
        {
            OnnxPatchEmbeddingExtractor.ClearSessionCache();
            OnnxModelFileIdentity.ClearMetadataCache(modelPath);
            if (tempDir.Exists)
            {
                tempDir.Delete(recursive: true);
            }
        }
    }

    [Fact]
    public void ExtractEmbeddingsCore_SmallModelWithBatchSizeOne_ShouldReuseSingleSessionLeaseWithoutPerPatchHashing()
    {
        var tempDir = Directory.CreateTempSubdirectory("cv-onnx-embed-small-");
        var modelPath = Path.Combine(tempDir.FullName, "small_static_batch1.onnx");
        var createdSessions = new List<FakeEmbeddingSession>();

        try
        {
            // 小于 64KiB 的文件不走元数据记忆，每次获取租约都会实测全文件 SHA-256；
            // 若 maxBatchSize <= 1 递归调用 ExtractEmbedding，将导致 N 个 Patch 触发 1 + N 次哈希雪崩。
            var payload = new byte[256];
            new Random(7).NextBytes(payload);
            File.WriteAllBytes(modelPath, payload);
            var expectedSha = ComputeLowerSha256(payload);
            var options = CreateOptions(modelPath, expectedSha);

            OnnxPatchEmbeddingExtractor.ClearSessionCache();

            // 预热会话缓存
            _ = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                new[] { 0.5f },
                options,
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            createdSessions.Should().HaveCount(1);
            var runsBefore = createdSessions[0].RunCount;
            var hashesBefore = OnnxModelFileIdentity.FullHashComputationCountForTests;

            var patches = Enumerable.Range(1, 8).Select(i => (float)i).ToArray();
            var embeddings = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                patches,
                options,
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            var hashDelta = OnnxModelFileIdentity.FullHashComputationCountForTests - hashesBefore;

            embeddings.Should().HaveCount(patches.Length);
            createdSessions.Should().HaveCount(1);
            (createdSessions[0].RunCount - runsBefore).Should().Be(patches.Length);
            hashDelta.Should().Be(1, "ExtractEmbeddings must acquire one SessionLease and reuse it across all patches when maxBatchSize <= 1");
            foreach (var embedding in embeddings)
            {
                ComputeL2Norm(embedding).Should().BeApproximately(1.0f, 1e-5f);
            }
        }
        finally
        {
            OnnxPatchEmbeddingExtractor.ClearSessionCache();
            OnnxModelFileIdentity.ClearMetadataCache(modelPath);
            if (tempDir.Exists)
            {
                tempDir.Delete(recursive: true);
            }
        }
    }

    [Fact]
    public void ExtractEmbeddingsCore_MixedCaseExpectedSha_ShouldMatchOrdinalIgnoreCaseAndReuseSession()
    {
        var tempDir = Directory.CreateTempSubdirectory("cv-onnx-embed-case-");
        var modelPath = Path.Combine(tempDir.FullName, "case_check.onnx");
        var createdSessions = new List<FakeEmbeddingSession>();

        try
        {
            var payload = new byte[512];
            new Random(99).NextBytes(payload);
            File.WriteAllBytes(modelPath, payload);
            var lowerSha = ComputeLowerSha256(payload);
            var upperSha = lowerSha.ToUpperInvariant();

            OnnxPatchEmbeddingExtractor.ClearSessionCache();

            _ = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                new[] { 1f },
                CreateOptions(modelPath, upperSha),
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            _ = OnnxPatchEmbeddingExtractor.ExtractEmbeddingsCore(
                new[] { 2f },
                CreateOptions(modelPath, lowerSha),
                PreprocessSingle,
                PreprocessBatch,
                _ => CreateTrackedSession(createdSessions, [1, 3, 2, 2]));

            createdSessions.Should().HaveCount(1, "OnnxModelFileIdentity ContentSha256 comparison must be case-insensitive");
        }
        finally
        {
            OnnxPatchEmbeddingExtractor.ClearSessionCache();
            OnnxModelFileIdentity.ClearMetadataCache(modelPath);
            if (tempDir.Exists)
            {
                tempDir.Delete(recursive: true);
            }
        }
    }

    private static FakeEmbeddingSession CreateTrackedSession(List<FakeEmbeddingSession> tracker, int[] dimensions)
    {
        var session = new FakeEmbeddingSession(dimensions);
        tracker.Add(session);
        return session;
    }

    private static SimplePatchCoreOptions CreateOptions(string modelPath, string sha256)
    {
        return new SimplePatchCoreOptions
        {
            PatchSize = 2,
            PatchStride = 2,
            CoresetRatio = 1.0,
            FeatureExtractorId = "onnx_embedding",
            EmbeddingModelPath = modelPath,
            EmbeddingModelSha256 = sha256
        };
    }

    private static DenseTensor<float> PreprocessSingle(float patchValue, int width, int height, SimplePatchCoreOptions options)
    {
        var tensor = new DenseTensor<float>([1, 3, height, width]);
        tensor[0, 0, 0, 0] = patchValue;
        return tensor;
    }

    private static DenseTensor<float> PreprocessBatch(IReadOnlyList<float> patches, int start, int batchSize, int width, int height, SimplePatchCoreOptions options)
    {
        var tensor = new DenseTensor<float>([batchSize, 3, height, width]);
        for (var i = 0; i < batchSize; i++)
        {
            tensor[i, 0, 0, 0] = patches[start + i];
        }

        return tensor;
    }

    private static string ComputeLowerSha256(byte[] payload)
    {
        return Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    }

    private static float ComputeL2Norm(float[] values)
    {
        double sum = 0.0;
        foreach (var value in values)
        {
            sum += value * value;
        }

        return (float)Math.Sqrt(sum);
    }

    private sealed class FakeEmbeddingSession : OnnxPatchEmbeddingExtractor.IEmbeddingSession
    {
        public FakeEmbeddingSession(IReadOnlyList<int> inputDimensions)
        {
            InputDimensions = inputDimensions;
        }

        public IReadOnlyList<int> InputDimensions { get; }

        public int RunCount { get; private set; }

        public bool IsDisposed { get; private set; }

        public float[] Run(DenseTensor<float> inputTensor)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            RunCount++;

            var batchSize = inputTensor.Dimensions[0];
            var output = new float[batchSize * 3];
            for (var i = 0; i < batchSize; i++)
            {
                output[i * 3] = inputTensor[i, 0, 0, 0];
                output[i * 3 + 1] = 3.0f;
                output[i * 3 + 2] = 4.0f;
            }

            return output;
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }
}
