using System.Reflection;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime.Tensors;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Collection(RuntimeConcurrencyCollection.Name)]
public sealed class Stage2P1CacheAndHotpathRegressionTests
{
    [Fact]
    public void RefCountedResourceCache_ConcurrentEvictionAndClear_ShouldNeverDisposeActiveLeaseAndReclaimRetiredImmediately()
    {
        var disposedKeys = new System.Collections.Concurrent.ConcurrentBag<string>();
        RefCountedResourceCache<string, TrackedResource>? cache = null;
        var reenteredLockCount = -1;

        cache = new RefCountedResourceCache<string, TrackedResource>(
            defaultCapacity: 2,
            disposeResource: resource =>
            {
                // Verify disposal always executes OUTSIDE the cache lock (re-entering Count must not deadlock).
                reenteredLockCount = cache!.Count;
                resource.Dispose();
                disposedKeys.Add(resource.Key);
            },
            comparer: StringComparer.Ordinal);

        using (cache)
        {
            var pinnedLease = cache.GetOrAdd("k1", k => new TrackedResource(k));
            using (var l2 = cache.GetOrAdd("k2", k => new TrackedResource(k)))
            using (var l3 = cache.GetOrAdd("k3", k => new TrackedResource(k)))
            {
                // k1 was evicted while pinnedLease is still active.
                cache.Count.Should().Be(2);
                cache.RetiredCount.Should().Be(1);
                pinnedLease.Resource.IsDisposed.Should().BeFalse("active lease must keep retired resource alive");
                disposedKeys.Should().NotContain("k1");
            }

            // Releasing pinnedLease must immediately reclaim k1 and drop RetiredCount to 0.
            pinnedLease.Dispose();
            Action accessAfterDispose = () => _ = pinnedLease.Resource;
            accessAfterDispose.Should().Throw<ObjectDisposedException>();

            // Double-dispose must be strictly idempotent.
            pinnedLease.Dispose();

            cache.RetiredCount.Should().Be(0);
            disposedKeys.Should().ContainSingle(k => k == "k1");
            reenteredLockCount.Should().BeGreaterOrEqualTo(0);

            cache.Clear();
            cache.Count.Should().Be(0);
            cache.RetiredCount.Should().Be(0);
            disposedKeys.Should().Contain(["k1", "k2", "k3"]);
        }
    }

    [Fact]
    public void RefCountedResourceCache_DisposeWithActiveLeases_ShouldDeferDisposalUntilFinalLeaseExits()
    {
        var disposedCount = 0;
        var cache = new RefCountedResourceCache<string, TrackedResource>(
            defaultCapacity: 4,
            disposeResource: r =>
            {
                r.Dispose();
                Interlocked.Increment(ref disposedCount);
            });

        var lease1 = cache.GetOrAdd("shared", k => new TrackedResource(k));
        cache.TryAcquire("shared", out var lease2).Should().BeTrue();
        lease2.Should().NotBeNull();

        cache.Dispose();
        Volatile.Read(ref disposedCount).Should().Be(0, "two active leases still own the resource");
        cache.RetiredCount.Should().Be(1);

        Action acquireAfterDispose = () => cache.TryAcquire("shared", out _);
        acquireAfterDispose.Should().Throw<ObjectDisposedException>();

        lease1.Dispose();
        Volatile.Read(ref disposedCount).Should().Be(0, "lease2 still owns the resource");

        lease2!.Dispose();
        Volatile.Read(ref disposedCount).Should().Be(1, "final lease release must dispose retired resource");
        cache.RetiredCount.Should().Be(0);
    }

    [Fact]
    public void ResourceFingerprint_FileMetadataAndMatPixelHash_ShouldTrackChangesAndHandleSubmatrices()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"cv-fp-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(tempFile, [1, 2, 3, 4]);
            var key1 = ResourceFingerprint.BuildFileMetadataKey(tempFile);
            key1.Should().Contain("|4|");

            File.WriteAllBytes(tempFile, [1, 2, 3, 4, 5, 6]);
            var key2 = ResourceFingerprint.BuildFileMetadataKey(tempFile);
            key2.Should().NotBe(key1);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }

        using var full = new Mat(64, 64, MatType.CV_8UC1, Scalar.All(20));
        Cv2.Rectangle(full, new Rect(10, 10, 20, 20), Scalar.All(200), -1);
        using var subA = new Mat(full, new Rect(8, 8, 24, 24));
        using var subB = new Mat(full, new Rect(8, 8, 24, 24));
        subA.IsContinuous().Should().BeFalse();

        var hashA = ResourceFingerprint.ComputeMatPixelHash(subA);
        var hashB = ResourceFingerprint.ComputeMatPixelHash(subB);
        hashA.Should().Be(hashB);

        using var modified = full.Clone();
        modified.Set(12, 12, (byte)99);
        using var subC = new Mat(modified, new Rect(8, 8, 24, 24));
        ResourceFingerprint.ComputeMatPixelHash(subC).Should().NotBe(hashA);
    }

    [Fact]
    public void OnnxModelFileIdentity_LargeFileMemoization_ShouldAvoidPerFrameFullDiskHashAndInvalidateOnChange()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"cv-onnx-memo-{Guid.NewGuid():N}.onnx");
        try
        {
            var payload = new byte[128 * 1024];
            new Random(42).NextBytes(payload);
            File.WriteAllBytes(tempFile, payload);
            OnnxModelFileIdentity.ClearMetadataCache(tempFile);

            var beforeFirst = OnnxModelFileIdentity.FullHashComputationCountForTests;
            var id1 = OnnxModelFileIdentity.Capture(tempFile);
            var afterFirst = OnnxModelFileIdentity.FullHashComputationCountForTests;
            (afterFirst - beforeFirst).Should().Be(1, "first capture on a >64KiB file must compute SHA-256 once");

            var id2 = OnnxModelFileIdentity.Capture(tempFile);
            var afterSecond = OnnxModelFileIdentity.FullHashComputationCountForTests;
            id2.Should().Be(id1);
            afterSecond.Should().Be(afterFirst, "unchanged >64KiB file must hit O(1) metadata memo without re-hashing");

            // Mutate content and advance write timestamp to simulate hot model deployment.
            payload[0] ^= 0xFF;
            File.WriteAllBytes(tempFile, payload);
            File.SetLastWriteTimeUtc(tempFile, File.GetLastWriteTimeUtc(tempFile).AddSeconds(2));

            var id3 = OnnxModelFileIdentity.Capture(tempFile);
            id3.ContentSha256.Should().NotBe(id1.ContentSha256);
            OnnxModelFileIdentity.FullHashComputationCountForTests.Should().BeGreaterThan(afterSecond);
        }
        finally
        {
            OnnxModelFileIdentity.ClearMetadataCache(tempFile);
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void CannyEdgeOperator_PointerTensorPreAndPostProcessing_ShouldMatchExactRgbNormalizationAndSigmoid()
    {
        using var bgr = new Mat(4, 4, MatType.CV_8UC3, new Scalar(51, 102, 204)); // B=51, G=102, R=204
        var tensor = CannyEdgeOperator.BuildOnnxEdgeInput(bgr, 4, 4);

        tensor[0, 0, 0, 0].Should().BeApproximately(204f / 255f, 1e-5f); // R
        tensor[0, 1, 0, 0].Should().BeApproximately(102f / 255f, 1e-5f); // G
        tensor[0, 2, 0, 0].Should().BeApproximately(51f / 255f, 1e-5f);  // B

        // Probability-range tensor [0, 1] should pass through directly.
        var probTensor = new DenseTensor<float>([1, 1, 2, 2]);
        probTensor[0, 0, 0, 0] = 0.25f;
        probTensor[0, 0, 0, 1] = 0.75f;
        probTensor[0, 0, 1, 0] = 0.0f;
        probTensor[0, 0, 1, 1] = 1.0f;
        using var probMap = CannyEdgeOperator.EdgeOutputToProbabilityMap(probTensor, 2, 2);
        probMap.At<float>(0, 0).Should().BeApproximately(0.25f, 1e-6f);
        probMap.At<float>(0, 1).Should().BeApproximately(0.75f, 1e-6f);

        // Logit-range tensor should apply sigmoid.
        var logitTensor = new DenseTensor<float>([1, 1, 2, 2]);
        logitTensor[0, 0, 0, 0] = 0.0f;
        logitTensor[0, 0, 0, 1] = 2.0f;
        logitTensor[0, 0, 1, 0] = -2.0f;
        logitTensor[0, 0, 1, 1] = 4.0f;
        using var sigMap = CannyEdgeOperator.EdgeOutputToProbabilityMap(logitTensor, 2, 2);
        sigMap.At<float>(0, 0).Should().BeApproximately(0.5f, 1e-5f);
        sigMap.At<float>(0, 1).Should().BeApproximately(1f / (1f + MathF.Exp(-2f)), 1e-5f);
        sigMap.At<float>(1, 0).Should().BeApproximately(1f / (1f + MathF.Exp(2f)), 1e-5f);
    }

    [Fact]
    public async Task AnomalyDetectionOperator_FeatureBankCache_ShouldReuseAcrossInferencesAndRetireOnRetrainSave()
    {
        AnomalyDetectionOperator.ClearFeatureBankCacheForTests();
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-anom-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var bankPath = Path.Combine(tempDir, "bank.json");

        try
        {
            var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
            using var normalMat = new Mat(64, 64, MatType.CV_8UC3, new Scalar(120, 120, 120));
            Cv2.Rectangle(normalMat, new Rect(16, 16, 32, 32), new Scalar(180, 180, 180), -1);

            var trainOp = new Operator("anom_train", OperatorType.AnomalyDetection, 0, 0);
            trainOp.AddParameter(TestHelpers.CreateParameter("Mode", "train", "enum"));
            trainOp.AddParameter(TestHelpers.CreateParameter("SaveFeatureBankPath", bankPath, "file"));
            trainOp.AddParameter(TestHelpers.CreateParameter("PatchSize", 16, "int"));
            trainOp.AddParameter(TestHelpers.CreateParameter("PatchStride", 16, "int"));

            var trainRes = await sut.ExecuteAsync(trainOp, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(normalMat.Clone()),
                ["NormalImages"] = new List<ImageWrapper> { new ImageWrapper(normalMat.Clone()) }
            });
            trainRes.IsSuccess.Should().BeTrue(trainRes.ErrorMessage);
            File.Exists(bankPath).Should().BeTrue();

            var inferOp = new Operator("anom_infer", OperatorType.AnomalyDetection, 0, 0);
            inferOp.AddParameter(TestHelpers.CreateParameter("Mode", "inference", "enum"));
            inferOp.AddParameter(TestHelpers.CreateParameter("FeatureBankPath", bankPath, "file"));

            var infer1 = await sut.ExecuteAsync(inferOp, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(normalMat.Clone())
            });
            infer1.IsSuccess.Should().BeTrue(infer1.ErrorMessage);
            AnomalyDetectionOperator.CachedFeatureBankCount.Should().Be(1);

            var infer2 = await sut.ExecuteAsync(inferOp, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(normalMat.Clone())
            });
            infer2.IsSuccess.Should().BeTrue(infer2.ErrorMessage);
            AnomalyDetectionOperator.CachedFeatureBankCount.Should().Be(1, "second inference must hit cached feature bank");

            // Retraining over the same path must retire the stale cached feature bank.
            var trainRes2 = await sut.ExecuteAsync(trainOp, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(normalMat.Clone()),
                ["NormalImages"] = new List<ImageWrapper> { new ImageWrapper(normalMat.Clone()) }
            });
            trainRes2.IsSuccess.Should().BeTrue(trainRes2.ErrorMessage);
            AnomalyDetectionOperator.CachedFeatureBankCount.Should().Be(0, "saving a new feature bank must retire stale cache entries");
        }
        finally
        {
            AnomalyDetectionOperator.ClearFeatureBankCacheForTests();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task PyramidShapeMatch_And_ShapeMatching_ShouldCacheFileTemplatesAndRefreshWhenFileChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-match-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var templatePath = Path.Combine(tempDir, "template.png");

        try
        {
            using var tmpl1 = new Mat(64, 64, MatType.CV_8UC3, Scalar.Black);
            Cv2.Rectangle(tmpl1, new Rect(12, 12, 40, 40), Scalar.White, -1);
            Cv2.Circle(tmpl1, new Point(32, 32), 10, Scalar.Black, -1);
            Cv2.ImWrite(templatePath, tmpl1);

            using var scene = new Mat(128, 128, MatType.CV_8UC3, Scalar.Black);
            tmpl1.CopyTo(new Mat(scene, new Rect(32, 32, 64, 64)));

            using var pyrSut = new PyramidShapeMatchOperator(Substitute.For<ILogger<PyramidShapeMatchOperator>>());
            var pyrOp = new Operator("pyr", OperatorType.PyramidShapeMatch, 0, 0);
            pyrOp.AddParameter(TestHelpers.CreateParameter("TemplatePath", templatePath, "file"));
            pyrOp.AddParameter(TestHelpers.CreateParameter("MatchMode", "ShapeDescriptor", "enum"));
            pyrOp.AddParameter(TestHelpers.CreateParameter("MinScore", 50.0, "double"));

            var pyr1 = await pyrSut.ExecuteAsync(pyrOp, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            pyr1.IsSuccess.Should().BeTrue(pyr1.ErrorMessage);
            pyrSut.CachedMatcherCount.Should().Be(1);

            var pyr2 = await pyrSut.ExecuteAsync(pyrOp, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            pyr2.IsSuccess.Should().BeTrue(pyr2.ErrorMessage);
            pyrSut.CachedMatcherCount.Should().Be(1, "second execution must reuse trained matcher");

            using var smSut = new ShapeMatchingOperator(Substitute.For<ILogger<ShapeMatchingOperator>>());
            var smOp = new Operator("sm", OperatorType.ShapeMatching, 0, 0);
            smOp.AddParameter(TestHelpers.CreateParameter("TemplatePath", templatePath, "file"));
            smOp.AddParameter(TestHelpers.CreateParameter("MinScore", 0.5, "double"));
            smOp.AddParameter(TestHelpers.CreateParameter("AngleExtent", 0.0, "double"));

            var sm1 = await smSut.ExecuteAsync(smOp, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            sm1.IsSuccess.Should().BeTrue(sm1.ErrorMessage);
            smSut.CachedTemplateCount.Should().Be(1);

            var sm2 = await smSut.ExecuteAsync(smOp, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            sm2.IsSuccess.Should().BeTrue(sm2.ErrorMessage);
            smSut.CachedTemplateCount.Should().Be(1, "second execution must reuse cached template Mat");

            // Update template file on disk -> both caches should detect O(1) metadata change and refresh.
            using var tmpl2 = tmpl1.Clone();
            Cv2.Line(tmpl2, new Point(12, 12), new Point(52, 52), new Scalar(128, 128, 128), 3);
            Cv2.ImWrite(templatePath, tmpl2);
            File.SetLastWriteTimeUtc(templatePath, File.GetLastWriteTimeUtc(templatePath).AddSeconds(2));

            var pyr3 = await pyrSut.ExecuteAsync(pyrOp, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            pyr3.IsSuccess.Should().BeTrue(pyr3.ErrorMessage);
            pyrSut.CachedMatcherCount.Should().Be(2);

            var sm3 = await smSut.ExecuteAsync(smOp, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            sm3.IsSuccess.Should().BeTrue(sm3.ErrorMessage);
            smSut.CachedTemplateCount.Should().Be(2);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void LocalDeformableMLS_Warp_ShouldProduceExactResultsForSmallAndLargeControlSetsWithNearZeroManagedAlloc()
    {
        // 1. Small control point set (<= 64 -> stackalloc) + parallel grid (96x96 >= 4096px)
        var srcPts = new[]
        {
            new Point2f(10, 10), new Point2f(80, 10),
            new Point2f(10, 80), new Point2f(80, 80),
            new Point2f(45, 45)
        };
        var dstPts = srcPts.Select(p => new Point2f(p.X + 4f, p.Y - 3f)).ToArray();

        LocalDeformableMovingLeastSquaresHelper.TryCreate(srcPts, dstPts, 1.0, out var model, out var reason).Should().BeTrue(reason);
        model.Should().NotBeNull();

        using var template = new Mat(96, 96, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(template, new Rect(20, 20, 40, 40), Scalar.All(200), -1);

        // Warmup JIT
        var (warmWarped, warmMask) = model!.Warp(template, new Size(96, 96));
        warmWarped.Dispose();
        warmMask.Dispose();

        var (warped, mask) = model.Warp(template, new Size(96, 96));
        using (warped)
        using (mask)
        {
            // Shifted (+4, -3): rectangle [20..60, 20..60] maps to [24..64, 17..57]
            warped.At<byte>(35, 40).Should().Be(200);
            mask.At<byte>(35, 40).Should().Be(255);
            warped.At<byte>(5, 5).Should().Be(0);
        }

        // Verify serial path (32x32 = 1024 pixels) allocates far below per-pixel double[] (old code allocated 1024 * 64B = ~65 KB+).
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var (smallWarped, smallMask) = model.Warp(template, new Size(32, 32));
        var allocAfter = GC.GetAllocatedBytesForCurrentThread();
        smallWarped.Dispose();
        smallMask.Dispose();
        (allocAfter - allocBefore).Should().BeLessThan(16 * 1024, "MLS Warp must not allocate per-pixel double[] buffers");

        // 2. Large control point set (80 > 64 -> ArrayPool path)
        var largeSrc = new List<Point2f>();
        var largeDst = new List<Point2f>();
        for (var r = 0; r < 8; r++)
        {
            for (var c = 0; c < 10; c++)
            {
                var p = new Point2f(8 + c * 8, 8 + r * 10);
                largeSrc.Add(p);
                largeDst.Add(new Point2f(p.X + 2f, p.Y + 2f));
            }
        }

        LocalDeformableMovingLeastSquaresHelper.TryCreate(largeSrc, largeDst, 1.0, out var largeModel, out var largeReason).Should().BeTrue(largeReason);
        var (largeWarped, largeMask) = largeModel!.Warp(template, new Size(96, 96));
        using (largeWarped)
        using (largeMask)
        {
            largeWarped.At<byte>(42, 42).Should().Be(200);
            largeMask.At<byte>(42, 42).Should().Be(255);
        }
    }

    [Fact]
    public void ShapeDescriptorMatcher_PreFilterBeforeDft_ShouldRejectNoiseContoursAndMatchTarget()
    {
        using var template = new Mat(120, 120, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(template, new Rect(30, 25, 25, 70), Scalar.White, -1);
        Cv2.Rectangle(template, new Rect(30, 70, 60, 25), Scalar.White, -1);

        using var scene = new Mat(260, 260, MatType.CV_8UC1, Scalar.Black);
        // True target shifted (+110, +95)
        Cv2.Rectangle(scene, new Rect(140, 120, 25, 70), Scalar.White, -1);
        Cv2.Rectangle(scene, new Rect(140, 165, 60, 25), Scalar.White, -1);
        // 12 tiny noise contours that should be skipped before Fourier DFT
        for (var i = 0; i < 12; i++)
        {
            Cv2.Rectangle(scene, new Rect(10 + (i % 4) * 25, 10 + (i / 4) * 25, 10, 10), Scalar.White, -1);
        }

        using var matcher = new ShapeDescriptorMatcher(new ShapeDescriptorConfig
        {
            UseHuMoments = true,
            UseFourierDescriptors = true,
            AreaTolerance = 0.25,
            PerimeterTolerance = 0.25
        });

        matcher.Train(template).Should().BeTrue();
        var matches = matcher.Match(scene, minScore: 70f, maxMatches: 5);
        matches.Should().ContainSingle();
        matches[0].Score.Should().BeGreaterOrEqualTo(80f);
        matches[0].Position.X.Should().BeInRange(150, 175);
        matches[0].Position.Y.Should().BeInRange(150, 180);
    }

    [Fact]
    public void Stage2ArchitectureGuard_CachesShouldUseRefCountedResourceCacheAndImplementIDisposable()
    {
        typeof(IDisposable).IsAssignableFrom(typeof(FisheyeUndistortOperator)).Should().BeTrue();
        typeof(IDisposable).IsAssignableFrom(typeof(GradientShapeMatchOperator)).Should().BeTrue();
        typeof(IDisposable).IsAssignableFrom(typeof(PyramidShapeMatchOperator)).Should().BeTrue();
        typeof(IDisposable).IsAssignableFrom(typeof(ShapeMatchingOperator)).Should().BeTrue();

        HasRefCountedCacheField(typeof(FisheyeUndistortOperator), BindingFlags.Instance | BindingFlags.NonPublic).Should().BeTrue();
        HasRefCountedCacheField(typeof(GradientShapeMatchOperator), BindingFlags.Instance | BindingFlags.NonPublic).Should().BeTrue();
        HasRefCountedCacheField(typeof(PyramidShapeMatchOperator), BindingFlags.Instance | BindingFlags.NonPublic).Should().BeTrue();
        HasRefCountedCacheField(typeof(ShapeMatchingOperator), BindingFlags.Instance | BindingFlags.NonPublic).Should().BeTrue();
        HasRefCountedCacheField(typeof(CannyEdgeOperator), BindingFlags.Static | BindingFlags.NonPublic).Should().BeTrue();
        HasRefCountedCacheField(typeof(AnomalyDetectionOperator), BindingFlags.Static | BindingFlags.NonPublic).Should().BeTrue();
    }

    [Fact]
    public void CannyEdgeOperator_EdgeOutputToProbabilityMap_ShouldMatchReadSemanticsForNhwcAndHwcMultiChannelTensors()
    {
        // 4D NHWC [1, 6, 6, 3] where dimensions[1] > 4 selects NHWC layout and channel 0 is strided by 3.
        var nhwc = new DenseTensor<float>([1, 6, 6, 3]);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                nhwc[0, y, x, 0] = (y * 6 + x) / 36f;
                nhwc[0, y, x, 1] = 0.99f;
                nhwc[0, y, x, 2] = 0.88f;
            }
        }

        using var nhwcMap = CannyEdgeOperator.EdgeOutputToProbabilityMap(nhwc, 6, 6);
        nhwcMap.Rows.Should().Be(6);
        nhwcMap.Cols.Should().Be(6);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                nhwcMap.At<float>(y, x).Should().BeApproximately((y * 6 + x) / 36f, 1e-6f);
            }
        }

        // 3D HWC [6, 6, 3] where dimensions[0] > 4 selects HWC layout and channel 0 is strided by 3.
        var hwc = new DenseTensor<float>([6, 6, 3]);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                hwc[y, x, 0] = ((5 - y) * 6 + x) / 36f;
                hwc[y, x, 1] = 0.77f;
                hwc[y, x, 2] = 0.66f;
            }
        }

        using var hwcMap = CannyEdgeOperator.EdgeOutputToProbabilityMap(hwc, 6, 6);
        hwcMap.Rows.Should().Be(6);
        hwcMap.Cols.Should().Be(6);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                hwcMap.At<float>(y, x).Should().BeApproximately(((5 - y) * 6 + x) / 36f, 1e-6f);
            }
        }

        // 3D CHW [3, 6, 6] where dimensions[0] <= 4 selects channel 0 contiguously.
        var chw = new DenseTensor<float>([3, 6, 6]);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                chw[0, y, x] = (x + 1) / 10f;
                chw[1, y, x] = 0.99f;
                chw[2, y, x] = 0.88f;
            }
        }

        using var chwMap = CannyEdgeOperator.EdgeOutputToProbabilityMap(chw, 6, 6);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                chwMap.At<float>(y, x).Should().BeApproximately((x + 1) / 10f, 1e-6f);
            }
        }
    }

    [Fact]
    public void RefCountedResourceCache_GetOrAdd_WhenEvictedDisposeThrows_ShouldNotLeakActiveLeaseAndStillDisposeAllTargets()
    {
        var disposed = new List<string>();
        var cache = new RefCountedResourceCache<string, TrackedResource>(
            defaultCapacity: 3,
            disposeResource: r =>
            {
                disposed.Add(r.Key);
                r.Dispose();
                if (r.Key == "k1")
                {
                    throw new InvalidOperationException("simulated dispose failure");
                }
            });

        using (cache)
        {
            using (cache.GetOrAdd("k1", k => new TrackedResource(k))) { }
            using (cache.GetOrAdd("k2", k => new TrackedResource(k))) { }

            // Trim capacity down to 1 while adding k3 -> evicts k1 (throws) and k2 (must still be disposed).
            Action act = () => cache.GetOrAdd("k3", k => new TrackedResource(k), capacityOverride: 1);
            act.Should().Throw<InvalidOperationException>().WithMessage("simulated dispose failure");

            disposed.Should().Contain(["k1", "k2"]);
        }

        // After cache.Dispose(), k3 must not be pinned by a leaked ActiveLease.
        cache.RetiredCount.Should().Be(0);
        disposed.Should().Contain("k3");
    }

    [Fact]
    public async Task ShapeMatchingOperator_InvalidTemplateFile_ShouldNotPolluteTemplateCache()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"cv-invalid-tmpl-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllText(tempPath, "not a valid image");
            using var sut = new ShapeMatchingOperator(Substitute.For<ILogger<ShapeMatchingOperator>>());
            using var scene = new Mat(64, 64, MatType.CV_8UC3, Scalar.Black);
            var op = new Operator("sm_invalid", OperatorType.ShapeMatching, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("TemplatePath", tempPath, "file"));

            var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = new ImageWrapper(scene.Clone()) });
            res.IsSuccess.Should().BeFalse();
            sut.CachedTemplateCount.Should().Be(0, "unreadable/empty templates must not occupy LRU cache slots");
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static bool HasRefCountedCacheField(Type type, BindingFlags flags) =>
        type.GetFields(flags).Any(f =>
            f.FieldType.IsGenericType &&
            f.FieldType.GetGenericTypeDefinition() == typeof(RefCountedResourceCache<,>));

    private sealed class TrackedResource : IDisposable
    {
        private int _disposed;
        public TrackedResource(string key) => Key = key;
        public string Key { get; }
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }
}
