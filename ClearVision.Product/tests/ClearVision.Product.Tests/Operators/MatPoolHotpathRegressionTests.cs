using System.Globalization;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Core,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "operator-quality")]
public sealed class MatPoolHotpathRegressionTests
{
    [Fact]
    public void MatPool_LifecycleAndConfigurationContract_ShouldInitializeConfigureTrimAndDisposeCleanly()
    {
        using var pool = new MatPool(maxPerBucket: 4, maxTotalGb: 0.25);

        pool.HitCount.Should().Be(0);
        pool.MissCount.Should().Be(0);
        pool.HitRate.Should().Be(0.0);
        pool.CurrentTotalBytes.Should().Be(0);
        pool.BucketCount.Should().Be(0);

        pool.Configure(maxPerBucket: 8, maxTotalGb: 0.5);
        pool.Trim();
        pool.CurrentTotalBytes.Should().Be(0);

        pool.Dispose();
        pool.Dispose();
        pool.CurrentTotalBytes.Should().Be(0);
    }

    [Fact]
    public void HotpathOperators_Metadata_ShouldDeclareMatPoolGenerationDependency()
    {
        AssertOperatorHasMatPoolDependency(typeof(ClaheEnhancementOperator), "1.1.0");
        AssertOperatorHasMatPoolDependency(typeof(ImageStitchingOperator), "1.1.0");
        AssertOperatorHasMatPoolDependency(typeof(SurfaceDefectDetectionOperator), "2.0.1");
    }

    [WindowsOnlyFact]
    public async Task ClaheEnhancement_RepeatedExecution_ShouldReuseMatPoolAndProduceIdenticalOutputs()
    {
        var sut = new ClaheEnhancementOperator(NullLogger<ClaheEnhancementOperator>.Instance);
        var labOp = CreateOperator(
            "clahe_lab_pool",
            OperatorType.ClaheEnhancement,
            ("ClipLimit", 2.5, "double"),
            ("TileWidth", 4, "int"),
            ("TileHeight", 4, "int"),
            ("ColorSpace", "Lab", "enum"),
            ("Channel", "Auto", "enum"));

        var bgraAllOp = CreateOperator(
            "clahe_bgra_all_pool",
            OperatorType.ClaheEnhancement,
            ("ClipLimit", 2.0, "double"),
            ("TileWidth", 4, "int"),
            ("TileHeight", 4, "int"),
            ("ColorSpace", "All", "enum"),
            ("Channel", "All", "enum"));

        const int width = 193;
        const int height = 151;
        SeedDirtyBuffersInSharedPool(width, height, MatType.CV_8UC1, count: 4);
        SeedDirtyBuffersInSharedPool(width, height, MatType.CV_8UC3, count: 4);
        SeedDirtyBuffersInSharedPool(width, height, MatType.CV_8UC4, count: 2);

        using var bgrSource = CreateGradientBgr(width, height);
        using var bgrWrapper = new ImageWrapper(bgrSource.Clone());

        using var baselineLab = await ExecuteAndExtractImageAsync(sut, labOp, new Dictionary<string, object> { ["Image"] = bgrWrapper.AddRef() });
        var hitsBefore = MatPool.Shared.HitCount;

        for (var i = 0; i < 5; i++)
        {
            using var current = await ExecuteAndExtractImageAsync(sut, labOp, new Dictionary<string, object> { ["Image"] = bgrWrapper.AddRef() });
            AssertMatsBitIdentical(baselineLab, current);
        }

        (MatPool.Shared.HitCount - hitsBefore).Should().BeGreaterOrEqualTo(10,
            "repeated ClaheEnhancement Lab execution should reuse pooled intermediate and output buffers");

        using var bgraSource = CreateGradientBgra(width, height);
        using var expectedAlpha = new Mat();
        Cv2.ExtractChannel(bgraSource, expectedAlpha, 3);
        using var bgraWrapper = new ImageWrapper(bgraSource.Clone());

        using var baselineBgra = await ExecuteAndExtractImageAsync(sut, bgraAllOp, new Dictionary<string, object> { ["Image"] = bgraWrapper.AddRef() });
        using (var actualAlpha = new Mat())
        {
            Cv2.ExtractChannel(baselineBgra, actualAlpha, 3);
            AssertMatsBitIdentical(expectedAlpha, actualAlpha);
        }

        var bgraHitsBefore = MatPool.Shared.HitCount;
        for (var i = 0; i < 4; i++)
        {
            using var current = await ExecuteAndExtractImageAsync(sut, bgraAllOp, new Dictionary<string, object> { ["Image"] = bgraWrapper.AddRef() });
            AssertMatsBitIdentical(baselineBgra, current);
        }

        (MatPool.Shared.HitCount - bgraHitsBefore).Should().BeGreaterOrEqualTo(8,
            "repeated ClaheEnhancement BGRA All execution should reuse pooled buffers");
    }

    [WindowsOnlyFact]
    public async Task ImageStitching_RepeatedExecution_ShouldReuseMatPoolAcrossLinearAndMultiBandAndIgnoreDirtyBuffers()
    {
        var sut = new ImageStitchingOperator(NullLogger<ImageStitchingOperator>.Instance);
        const int width = 163;
        const int height = 127;

        using var leftMat = CreateTexturedBgr(width, height, seedOffset: 0);
        using var rightMat = CreateTexturedBgr(width, height, seedOffset: 24);
        using var leftWrapper = new ImageWrapper(leftMat.Clone());
        using var rightWrapper = new ImageWrapper(rightMat.Clone());

        foreach (var blendMode in new[] { "Linear", "MultiBand" })
        {
            var op = CreateOperator(
                $"stitch_{blendMode}",
                OperatorType.ImageStitching,
                ("Method", "Manual", "enum"),
                ("OverlapPercent", 25.0, "double"),
                ("BlendMode", blendMode, "enum"));

            using var baseline = await ExecuteAndExtractImageAsync(sut, op, new Dictionary<string, object>
            {
                ["Image1"] = leftWrapper.AddRef(),
                ["Image2"] = rightWrapper.AddRef()
            });

            var hitsBefore = MatPool.Shared.HitCount;
            for (var i = 0; i < 4; i++)
            {
                using var current = await ExecuteAndExtractImageAsync(sut, op, new Dictionary<string, object>
                {
                    ["Image1"] = leftWrapper.AddRef(),
                    ["Image2"] = rightWrapper.AddRef()
                });
                AssertMatsBitIdentical(baseline, current);
            }

            (MatPool.Shared.HitCount - hitsBefore).Should().BeGreaterOrEqualTo(12,
                $"repeated ImageStitching ({blendMode}) should reuse pooled canvas, mask, and blend buffers");
        }

        // Verify zero-overlap mismatched-height canvas clears dirty pooled buffer in uncovered bottom-right region.
        const int shortHeight = 97;
        const int zeroOverlapCanvasWidth = width * 2;
        SeedDirtyBuffersInSharedPool(zeroOverlapCanvasWidth, height, MatType.CV_8UC3, count: 2);

        using var shortRightMat = CreateTexturedBgr(width, shortHeight, seedOffset: 10);
        using var shortRightWrapper = new ImageWrapper(shortRightMat.Clone());
        var zeroOverlapOp = CreateOperator(
            "stitch_zero_overlap",
            OperatorType.ImageStitching,
            ("Method", "Manual", "enum"),
            ("OverlapPercent", 0.0, "double"),
            ("BlendMode", "Linear", "enum"));

        using var zeroOverlapResult = await ExecuteAndExtractImageAsync(sut, zeroOverlapOp, new Dictionary<string, object>
        {
            ["Image1"] = leftWrapper.AddRef(),
            ["Image2"] = shortRightWrapper.AddRef()
        });

        using var uncoveredRegion = new Mat(zeroOverlapResult, new Rect(width, shortHeight, width, height - shortHeight));
        using var uncoveredGray = new Mat();
        Cv2.CvtColor(uncoveredRegion, uncoveredGray, ColorConversionCodes.BGR2GRAY);
        Cv2.CountNonZero(uncoveredGray).Should().Be(0,
            "uncovered canvas pixels must be explicitly zeroed even when rented from a dirty MatPool buffer");
    }

    [WindowsOnlyFact]
    public async Task SurfaceDefectDetection_RepeatedExecution_ShouldReuseMatPoolAcrossModesAndProduceCleanMasks()
    {
        var sut = new SurfaceDefectDetectionOperator(NullLogger<SurfaceDefectDetectionOperator>.Instance);
        const int width = 179;
        const int height = 137;

        SeedDirtyBuffersInSharedPool(width, height, MatType.CV_8UC1, count: 6);
        SeedDirtyBuffersInSharedPool(width, height, MatType.CV_8UC3, count: 3);
        SeedDirtyBuffersInSharedPool(width, height, MatType.CV_32FC1, count: 4);

        // 1. Flat defect-free image must produce an all-zero DefectMask even when MatPool contains dirty buffers.
        var gradientOp = CreateOperator(
            "defect_gradient_pool",
            OperatorType.SurfaceDefectDetection,
            ("Method", "GradientMagnitude", "enum"),
            ("Threshold", 35.0, "double"),
            ("MinArea", 15, "int"),
            ("MaxArea", 50_000, "int"),
            ("MorphCleanSize", 3, "int"),
            ("MorphMode", "CloseOnly", "enum"),
            ("ThresholdMode", "Auto", "enum"),
            ("NormalizationMode", "LocalMean", "enum"));

        using var flatMat = new Mat(height, width, MatType.CV_8UC3, new Scalar(120, 120, 120));
        using var flatWrapper = new ImageWrapper(flatMat.Clone());
        var flatResult = await sut.ExecuteAsync(gradientOp, new Dictionary<string, object> { ["Image"] = flatWrapper.AddRef() });
        try
        {
            flatResult.IsSuccess.Should().BeTrue(flatResult.ErrorMessage);
            Convert.ToInt32(flatResult.OutputData!["DefectCount"], CultureInfo.InvariantCulture).Should().Be(0);
            var flatMask = flatResult.OutputData["DefectMask"].Should().BeOfType<ImageWrapper>().Subject;
            Cv2.CountNonZero(flatMask.MatReadOnly).Should().Be(0,
                "DefectMask rented from MatPool must be explicitly cleared before drawing accepted contours");
        }
        finally
        {
            DisposeExecutionOutput(flatResult.OutputData);
        }

        // 2. Repeated execution across GradientMagnitude, LocalContrast (ClaheLocalMean), and ReferenceDiff (PhaseCorrelation).
        using var referenceMat = CreateSurfaceReferenceBgr(width, height);
        using var defectMat = CreateSurfaceWithDefectBgr(referenceMat);
        using var referenceWrapper = new ImageWrapper(referenceMat.Clone());
        using var defectWrapper = new ImageWrapper(defectMat.Clone());

        var localContrastOp = CreateOperator(
            "defect_local_pool",
            OperatorType.SurfaceDefectDetection,
            ("Method", "LocalContrast", "enum"),
            ("Threshold", 25.0, "double"),
            ("MinArea", 15, "int"),
            ("MaxArea", 50_000, "int"),
            ("MorphCleanSize", 3, "int"),
            ("ThresholdMode", "Manual", "enum"),
            ("NormalizationMode", "ClaheLocalMean", "enum"));

        var referenceDiffOp = CreateOperator(
            "defect_refdiff_pool",
            OperatorType.SurfaceDefectDetection,
            ("Method", "ReferenceDiff", "enum"),
            ("Threshold", 15.0, "double"),
            ("MinArea", 15, "int"),
            ("MaxArea", 50_000, "int"),
            ("MorphCleanSize", 3, "int"),
            ("ThresholdMode", "Auto", "enum"),
            ("AlignmentMode", "PhaseCorrelation", "enum"),
            ("NormalizationMode", "LocalMean", "enum"));

        var scenarios = new (Operator Op, bool IncludeReference)[]
        {
            (gradientOp, false),
            (localContrastOp, false),
            (referenceDiffOp, true)
        };

        foreach (var (op, includeReference) in scenarios)
        {
            (int Count, Mat Mask, Mat Response) baseline;
            {
                var inputs = CreateSurfaceInputs(defectWrapper, includeReference ? referenceWrapper : null);
                var result = await sut.ExecuteAsync(op, inputs);
                try
                {
                    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
                    var count = Convert.ToInt32(result.OutputData!["DefectCount"], CultureInfo.InvariantCulture);
                    count.Should().BeGreaterOrEqualTo(1, $"scenario {op.Name} should detect at least one defect");
                    var mask = ((ImageWrapper)result.OutputData["DefectMask"]).MatReadOnly.Clone();
                    var response = ((ImageWrapper)result.OutputData["ResponseImage"]).MatReadOnly.Clone();
                    baseline = (count, mask, response);
                }
                finally
                {
                    DisposeExecutionOutput(result.OutputData);
                }
            }

            using var baselineMask = baseline.Mask;
            using var baselineResponse = baseline.Response;

            var hitsBefore = MatPool.Shared.HitCount;
            for (var i = 0; i < 4; i++)
            {
                var inputs = CreateSurfaceInputs(defectWrapper, includeReference ? referenceWrapper : null);
                var result = await sut.ExecuteAsync(op, inputs);
                try
                {
                    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
                    Convert.ToInt32(result.OutputData!["DefectCount"], CultureInfo.InvariantCulture).Should().Be(baseline.Count);
                    AssertMatsBitIdentical(baselineMask, ((ImageWrapper)result.OutputData["DefectMask"]).MatReadOnly);
                    AssertMatsBitIdentical(baselineResponse, ((ImageWrapper)result.OutputData["ResponseImage"]).MatReadOnly);
                }
                finally
                {
                    DisposeExecutionOutput(result.OutputData);
                }
            }

            (MatPool.Shared.HitCount - hitsBefore).Should().BeGreaterOrEqualTo(12,
                $"repeated SurfaceDefectDetection ({op.Name}) should reuse pooled intermediate and output buffers");
        }
    }

    [WindowsOnlyFact]
    public async Task HotpathOperators_OnCancellationAndFailurePaths_ShouldReturnPooledMatsAndReleaseInputWrappers()
    {
        const int width = 167;
        const int height = 131;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // 1. Pre-cancelled token must throw OperationCanceledException and release input ImageWrappers cleanly.
        var claheSut = new ClaheEnhancementOperator(NullLogger<ClaheEnhancementOperator>.Instance);
        var claheOp = CreateOperator("clahe_cancel", OperatorType.ClaheEnhancement);
        var claheInput = new ImageWrapper(CreateGradientBgr(width, height));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            claheSut.ExecuteAsync(claheOp, new Dictionary<string, object> { ["Image"] = claheInput }, cts.Token));
        claheInput.RefCount.Should().Be(0);

        var stitchSut = new ImageStitchingOperator(NullLogger<ImageStitchingOperator>.Instance);
        var stitchOp = CreateOperator("stitch_cancel", OperatorType.ImageStitching, ("Method", "Manual", "enum"));
        var stitchInput1 = new ImageWrapper(CreateTexturedBgr(width, height, 0));
        var stitchInput2 = new ImageWrapper(CreateTexturedBgr(width, height, 10));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            stitchSut.ExecuteAsync(
                stitchOp,
                new Dictionary<string, object> { ["Image1"] = stitchInput1, ["Image2"] = stitchInput2 },
                cts.Token));
        stitchInput1.RefCount.Should().Be(0);
        stitchInput2.RefCount.Should().Be(0);

        var defectSut = new SurfaceDefectDetectionOperator(NullLogger<SurfaceDefectDetectionOperator>.Instance);
        var defectCancelOp = CreateOperator("defect_cancel", OperatorType.SurfaceDefectDetection);
        var defectInput = new ImageWrapper(CreateSurfaceReferenceBgr(width, height));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            defectSut.ExecuteAsync(defectCancelOp, new Dictionary<string, object> { ["Image"] = defectInput }, cts.Token));
        defectInput.RefCount.Should().Be(0);

        // 2. Repeated failure path in ReferenceDiff + PhaseCorrelation must still return intermediate pooled Mats.
        var defectRejectOp = CreateOperator(
            "defect_reject_pool",
            OperatorType.SurfaceDefectDetection,
            ("Method", "ReferenceDiff", "enum"),
            ("Threshold", 20.0, "double"),
            ("ThresholdMode", "ReferenceStats", "enum"),
            ("AlignmentMode", "PhaseCorrelation", "enum"),
            ("NormalizationMode", "LocalMean", "enum"),
            ("MinArea", 10, "int"),
            ("MaxArea", 200_000, "int"));

        using var rejectRefMat = CreateRotatedAlignmentReferenceBgr(width, height);
        using var rejectSourceMat = CreateRotatedAlignmentSourceBgr(rejectRefMat);
        using var rejectRef = new ImageWrapper(rejectRefMat.Clone());
        using var rejectSource = new ImageWrapper(rejectSourceMat.Clone());

        var warmupFailure = await defectSut.ExecuteAsync(defectRejectOp, CreateSurfaceInputs(rejectSource, rejectRef));
        warmupFailure.IsSuccess.Should().BeFalse("11-degree rotated source should be rejected by translation-only phase correlation alignment");

        var hitsBeforeFailureLoop = MatPool.Shared.HitCount;
        for (var i = 0; i < 5; i++)
        {
            var failed = await defectSut.ExecuteAsync(defectRejectOp, CreateSurfaceInputs(rejectSource, rejectRef));
            failed.IsSuccess.Should().BeFalse();
        }

        (MatPool.Shared.HitCount - hitsBeforeFailureLoop).Should().BeGreaterOrEqualTo(10,
            "failure paths after renting gray/resized/float32 buffers must return them to MatPool.Shared without leaking");

        // 3. Non-finite CV_32F failure in ImageStitching must release input wrappers cleanly.
        var nanMat1 = new Mat(height, width, MatType.CV_32FC1, Scalar.All(0.5f));
        nanMat1.Set(5, 5, float.NaN);
        var nanWrapper1 = new ImageWrapper(nanMat1);
        var validWrapper2 = new ImageWrapper(new Mat(height, width, MatType.CV_32FC1, Scalar.All(0.5f)));
        var nanResult = await stitchSut.ExecuteAsync(stitchOp, new Dictionary<string, object>
        {
            ["Image1"] = nanWrapper1,
            ["Image2"] = validWrapper2
        });
        nanResult.IsSuccess.Should().BeFalse();
        nanWrapper1.RefCount.Should().Be(0);
        validWrapper2.RefCount.Should().Be(0);
    }

    private static void AssertOperatorHasMatPoolDependency(Type operatorType, string expectedVersion)
    {
        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be(expectedVersion);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(MatPool));
    }

    private static void SeedDirtyBuffersInSharedPool(int width, int height, MatType type, int count)
    {
        var rented = new List<Mat>(count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var mat = MatPool.Shared.Rent(width, height, type);
                mat.SetTo(Scalar.All(177));
                rented.Add(mat);
            }
        }
        finally
        {
            foreach (var mat in rented)
            {
                MatPool.Shared.Return(mat);
            }
        }
    }

    private static async Task<Mat> ExecuteAndExtractImageAsync(
        OperatorBase executor,
        Operator op,
        Dictionary<string, object> inputs)
    {
        var result = await executor.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var wrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            return wrapper.MatReadOnly.Clone();
        }
        finally
        {
            DisposeExecutionOutput(result.OutputData);
        }
    }

    private static Dictionary<string, object> CreateSurfaceInputs(ImageWrapper source, ImageWrapper? reference)
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = source.AddRef()
        };
        if (reference is not null)
        {
            inputs["Reference"] = reference.AddRef();
        }

        return inputs;
    }

    private static void DisposeExecutionOutput(Dictionary<string, object>? output)
    {
        if (output is null)
        {
            return;
        }

        foreach (var value in output.Values)
        {
            if (value is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private static void AssertMatsBitIdentical(Mat expected, Mat actual)
    {
        actual.Size().Should().Be(expected.Size());
        actual.Type().Should().Be(expected.Type());

        using var diff = new Mat();
        Cv2.Absdiff(expected, actual, diff);
        if (diff.Channels() == 1)
        {
            Cv2.CountNonZero(diff).Should().Be(0);
            return;
        }

        Cv2.Split(diff, out var channels);
        try
        {
            foreach (var channel in channels)
            {
                Cv2.CountNonZero(channel).Should().Be(0);
            }
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static Operator CreateOperator(
        string name,
        OperatorType type,
        params (string Name, object Value, string DataType)[] parameters)
    {
        var op = new Operator(name, type, 0, 0);
        foreach (var (paramName, value, dataType) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, dataType, value));
        }

        return op;
    }

    private static Mat CreateGradientBgr(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var b = (byte)(30 + ((x * 180) / Math.Max(1, width)));
                var g = (byte)(40 + ((y * 160) / Math.Max(1, height)));
                var r = (byte)(50 + (((x + y) * 140) / Math.Max(1, width + height)));
                mat.Set(y, x, new Vec3b(b, g, r));
            }
        }

        return mat;
    }

    private static Mat CreateGradientBgra(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC4);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var b = (byte)(25 + ((x * 170) / Math.Max(1, width)));
                var g = (byte)(35 + ((y * 150) / Math.Max(1, height)));
                var r = (byte)(45 + (((x + y) * 130) / Math.Max(1, width + height)));
                var a = (byte)(128 + ((x + y) % 120));
                mat.Set(y, x, new Vec4b(b, g, r, a));
            }
        }

        return mat;
    }

    private static Mat CreateTexturedBgr(int width, int height, int seedOffset)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, new Scalar(30, 45, 60));
        Cv2.Rectangle(mat, new Rect(18, 16, 48, 36), new Scalar(190, 120, 80), -1);
        Cv2.Circle(mat, new Point(width / 2, height / 2), 26, new Scalar(80, 210, 140), -1);
        Cv2.Line(mat, new Point(10, height - 12), new Point(width - 12, 14), new Scalar(230, 220, 200), 2);
        Cv2.PutText(
            mat,
            string.Create(CultureInfo.InvariantCulture, $"S{seedOffset}"),
            new Point(20, height - 24),
            HersheyFonts.HersheySimplex,
            0.8,
            new Scalar(240, 200, 100),
            2);
        return mat;
    }

    private static Mat CreateSurfaceReferenceBgr(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, new Scalar(80, 80, 80));
        Cv2.Rectangle(mat, new Rect(14, 14, 46, 28), new Scalar(210, 210, 210), -1);
        Cv2.Circle(mat, new Point(width - 36, height - 30), 14, new Scalar(195, 195, 195), -1);
        Cv2.Rectangle(mat, new Rect(14, height - 42, 22, 26), new Scalar(20, 20, 20), -1);
        return mat;
    }

    private static Mat CreateSurfaceWithDefectBgr(Mat reference)
    {
        var mat = reference.Clone();
        Cv2.Rectangle(mat, new Rect(reference.Width / 2 - 12, reference.Height / 2 - 8, 24, 16), new Scalar(245, 245, 245), -1);
        return mat;
    }

    private static Mat CreateRotatedAlignmentReferenceBgr(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(36, 32, 50, 30), Scalar.White, -1);
        Cv2.Circle(mat, new Point(112, 84), 14, new Scalar(180, 180, 180), -1);
        return mat;
    }

    private static Mat CreateRotatedAlignmentSourceBgr(Mat reference)
    {
        var source = new Mat();
        using var rotation = Cv2.GetRotationMatrix2D(
            new Point2f(reference.Width / 2f, reference.Height / 2f),
            11.0,
            1.0);
        Cv2.WarpAffine(
            reference,
            source,
            rotation,
            reference.Size(),
            InterpolationFlags.Linear,
            BorderTypes.Constant);
        Cv2.Rectangle(source, new Rect(reference.Width - 40, 22, 12, 12), Scalar.White, -1);
        return source;
    }

    private sealed class WindowsOnlyFactAttribute : FactAttribute
    {
        public WindowsOnlyFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows OpenCvSharpExtern native runtime.";
            }
        }
    }
}
