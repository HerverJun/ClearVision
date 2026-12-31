using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.Runtime;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class SemanticSegmentationOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeSemanticSegmentation()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        sut.OperatorType.Should().Be(OperatorType.SemanticSegmentation);
    }

    [Fact]
    public void ValidateParameters_WithInvalidInputSize_ShouldReturnInvalid()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator(inputSize: "bad-size");

        var result = sut.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithIdentitySegmentationModel_ShouldReturnSegmentationOutputs()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var image = new ImageWrapper(Cv2.ImRead(ResolveTestDataPath(@"model_test_suite\identity_2x2\input.png"), ImreadModes.Color));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();

        var segmentationMap = result.OutputData!["SegmentationMap"].Should().BeOfType<ImageWrapper>().Subject;
        var coloredMap = result.OutputData["ColoredMap"].Should().BeOfType<ImageWrapper>().Subject;
        var classMasks = result.OutputData["ClassMasks"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var presentClasses = result.OutputData["PresentClasses"].Should().BeOfType<string[]>().Subject;

        segmentationMap.MatReadOnly.Type().Should().Be(MatType.CV_8UC1);
        coloredMap.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
        result.OutputData["ClassCount"].Should().Be(3);
        presentClasses.Should().BeEquivalentTo(["red", "green", "blue"]);
        classMasks.Keys.Should().Contain(["red", "green", "blue"]);

        var indexer = segmentationMap.MatReadOnly.GetGenericIndexer<byte>();
        indexer[0, 0].Should().Be(0);
        indexer[0, 1].Should().Be(1);
        indexer[1, 0].Should().Be(2);
        indexer[1, 1].Should().Be(0);

        segmentationMap.Dispose();
        coloredMap.Dispose();
        foreach (var mask in classMasks.Values.OfType<ImageWrapper>())
        {
            mask.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithModelIdAndCatalog_ShouldResolveModelRepositoryDefaults()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = new Operator("segmentation_catalog", OperatorType.SemanticSegmentation, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ModelId", "semantic_identity_2x2", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ModelCatalogPath", ResolveRepoPath("models/model_catalog.json"), "file"));
        op.AddParameter(TestHelpers.CreateParameter("ModelPath", string.Empty, "file"));
        op.AddParameter(TestHelpers.CreateParameter("InputSize", "512,512", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NumClasses", 21, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ClassNames", string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExecutionProvider", "cpu", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleToUnitRange", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("ChannelOrder", "RGB", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Mean", "0,0,0", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Std", "1,1,1", "string"));

        using var image = new ImageWrapper(Cv2.ImRead(ResolveTestDataPath(@"model_test_suite\identity_2x2\input.png"), ImreadModes.Color));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["ClassCount"].Should().Be(3);
        result.OutputData["PresentClasses"].Should().BeOfType<string[]>().Subject.Should().BeEquivalentTo(["red", "green", "blue"]);
        result.OutputData["ResolvedModelId"].Should().Be("semantic_identity_2x2");
        result.OutputData["ModelSource"].Should().Be("ModelCatalog");
        result.OutputData["ResolvedModelCatalogPath"].Should().Be(ResolveRepoPath("models/model_catalog.json"));
        result.OutputData["ResolvedModelPath"].Should().BeOfType<string>().Which.Should().NotBeNullOrWhiteSpace();
        result.OutputData["ModelProvenance"].Should().BeOfType<Dictionary<string, object>>()
            .Which["ModelType"].Should().Be("segmentation");

        var segmentationMap = result.OutputData["SegmentationMap"].Should().BeOfType<ImageWrapper>().Subject;
        var coloredMap = result.OutputData["ColoredMap"].Should().BeOfType<ImageWrapper>().Subject;
        segmentationMap.Dispose();
        coloredMap.Dispose();
        foreach (var mask in result.OutputData["ClassMasks"].Should().BeOfType<Dictionary<string, object>>().Subject.Values.OfType<ImageWrapper>())
        {
            mask.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithMaxClassMasks_ShouldLimitPerClassMaskOutputs()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator(maxClassMasks: 2);

        using var image = new ImageWrapper(Cv2.ImRead(ResolveTestDataPath(@"model_test_suite\identity_2x2\input.png"), ImreadModes.Color));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();

        try
        {
            var classMasks = result.OutputData!["ClassMasks"].Should().BeOfType<Dictionary<string, object>>().Subject;
            classMasks.Should().HaveCount(2);
            classMasks.Keys.Should().BeEquivalentTo(["red", "green"]);
            result.OutputData["ClassCount"].Should().Be(3);
            result.OutputData["ClassMaskCount"].Should().Be(2);
            result.OutputData["OmittedClassMaskCount"].Should().Be(1);
            result.OutputData["MaxClassMasks"].Should().Be(2);
            result.OutputData["PresentClasses"].Should().BeOfType<string[]>().Subject.Should().BeEquivalentTo(["red", "green", "blue"]);
        }
        finally
        {
            DisposeSegmentationOutputs(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithZeroMaxClassMasks_ShouldDisablePerClassMaskOutputs()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator(maxClassMasks: 0);

        using var image = new ImageWrapper(Cv2.ImRead(ResolveTestDataPath(@"model_test_suite\identity_2x2\input.png"), ImreadModes.Color));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();

        try
        {
            var classMasks = result.OutputData!["ClassMasks"].Should().BeOfType<Dictionary<string, object>>().Subject;
            classMasks.Should().BeEmpty();
            result.OutputData["ClassCount"].Should().Be(3);
            result.OutputData["ClassMaskCount"].Should().Be(0);
            result.OutputData["OmittedClassMaskCount"].Should().Be(3);
            result.OutputData["MaxClassMasks"].Should().Be(0);
            result.OutputData["PresentClasses"].Should().BeOfType<string[]>().Subject.Should().BeEquivalentTo(["red", "green", "blue"]);
        }
        finally
        {
            DisposeSegmentationOutputs(result.OutputData);
        }
    }

    [Theory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_16UC3")]
    [InlineData("CV_16SC3")]
    [InlineData("CV_16SC4")]
    [InlineData("CV_32FC3")]
    [InlineData("CV_64FC3")]
    [InlineData("CV_64FC4")]
    public async Task ExecuteAsync_WithAdmittedMultiDepthMultiChannelInputs_ShouldSucceed(string matTypeName)
    {
        var matType = matTypeName switch
        {
            "CV_8UC1" => MatType.CV_8UC1,
            "CV_16UC3" => MatType.CV_16UC3,
            "CV_16SC3" => MatType.CV_16SC3,
            "CV_16SC4" => MatType.CV_16SC4,
            "CV_32FC3" => MatType.CV_32FC3,
            "CV_64FC3" => MatType.CV_64FC3,
            "CV_64FC4" => MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName))
        };

        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var mat = new Mat(2, 2, matType, Scalar.All(1));
        using var image = new ImageWrapper(mat.Clone());
        image.AddRef();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue($"{matTypeName}: {result.ErrorMessage}");
            var segmentationMap = result.OutputData!["SegmentationMap"].Should().BeOfType<ImageWrapper>().Subject;
            var coloredMap = result.OutputData["ColoredMap"].Should().BeOfType<ImageWrapper>().Subject;
            segmentationMap.MatReadOnly.Size().Should().Be(new Size(2, 2));
            coloredMap.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
        }
        finally
        {
            DisposeSegmentationOutputs(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInput_ShouldRejectWithNonFiniteError()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var mat = new Mat(2, 2, MatType.CV_32FC3, Scalar.All(0.5));
        mat.Set(0, 0, new Vec3f(float.NaN, 0.5f, 0.5f));
        using var image = new ImageWrapper(mat.Clone());
        image.AddRef();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteDoubleInput_ShouldRejectWithNonFiniteError()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var mat = new Mat(2, 2, MatType.CV_64FC3, Scalar.All(0.5));
        mat.Set(0, 0, new Vec3d(double.PositiveInfinity, 0.5, 0.5));
        using var image = new ImageWrapper(mat.Clone());
        image.AddRef();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedDepthCv32S_ShouldReject()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var mat = new Mat(2, 2, MatType.CV_32SC1, Scalar.All(1));
        using var image = new ImageWrapper(mat.Clone());
        image.AddRef();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedTwoChannelInput_ShouldReject()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var mat = new Mat(2, 2, MatType.CV_8UC2, Scalar.All(1));
        using var image = new ImageWrapper(mat.Clone());
        image.AddRef();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImagePortAndDuplicateKeys_ShouldNormalizeAndRejectConflict()
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();

        using var image = new ImageWrapper(Cv2.ImRead(ResolveTestDataPath(@"model_test_suite\identity_2x2\input.png"), ImreadModes.Color));
        image.AddRef();
        var lowercaseInputs = new Dictionary<string, object> { ["image"] = image };
        var okResult = await sut.ExecuteAsync(op, lowercaseInputs);
        try
        {
            okResult.IsSuccess.Should().BeTrue(okResult.ErrorMessage);
        }
        finally
        {
            DisposeSegmentationOutputs(okResult.OutputData);
        }

        image.AddRef();
        var conflictInputs = new Dictionary<string, object> { ["Image"] = image, ["image"] = image };
        var conflictResult = await sut.ExecuteAsync(op, conflictInputs);
        conflictResult.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("Std", "0,1,1")]
    [InlineData("Mean", "NaN,0,0")]
    [InlineData("ChannelOrder", "GRAY")]
    [InlineData("ExecutionProvider", "tpu")]
    public void ValidateParameters_WithInvalidStrictValues_ShouldReturnInvalid(string paramName, string paramValue)
    {
        var sut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var op = CreateOperator();
        op.Parameters.First(p => p.Name == paramName).SetValue(paramValue);

        var result = sut.ValidateParameters(op);
        result.IsValid.Should().BeFalse();
    }


    [Fact]
    public void ConvertToFloat32BgrSafe_WithConstantAndMixedFloatChannels_ShouldNormalizeToUnitRange()
    {
        using var constant128 = new Mat(4, 4, MatType.CV_32FC3, new Scalar(128.0, 128.0, 128.0));
        using var normalizedConst = SemanticSegmentationOperator.ConvertToFloat32BgrSafe(constant128, scaleToUnitRange: true);
        var constPixel = normalizedConst.At<Vec3f>(0, 0);
        constPixel.Item0.Should().BeApproximately(128f / 255f, 1e-5f);
        constPixel.Item1.Should().BeApproximately(128f / 255f, 1e-5f);
        constPixel.Item2.Should().BeApproximately(128f / 255f, 1e-5f);

        using var mixed = new Mat(4, 4, MatType.CV_32FC3, new Scalar(128.0, 64.0, 0.0));
        mixed.Set(1, 1, new Vec3f(128.0f, 192.0f, 255.0f));
        using var normalizedMixed = SemanticSegmentationOperator.ConvertToFloat32BgrSafe(mixed, scaleToUnitRange: true);
        var p0 = normalizedMixed.At<Vec3f>(0, 0);
        p0.Item0.Should().BeApproximately(128f / 255f, 1e-5f);
        p0.Item1.Should().BeApproximately(64f / 255f, 1e-5f);
        var p1 = normalizedMixed.At<Vec3f>(1, 1);
        p1.Item0.Should().BeApproximately(128f / 255f, 1e-5f);
        p1.Item2.Should().BeApproximately(1.0f, 1e-5f);
    }

    [Fact]
    public void BuildClassMasks_WithDuplicateCaseInsensitiveClassNames_ShouldProduceDistinctEntriesWithoutLeaking()
    {
        using var classMap = new Mat(2, 2, MatType.CV_8UC1, new Scalar(0));
        classMap.Set(0, 1, (byte)1);
        var masks = SemanticSegmentationOperator.BuildClassMasks(
            classMap,
            selectedClassIds: [0, 1],
            classNames: ["defect", "Defect"]);
        try
        {
            masks.Should().HaveCount(2);
            masks.Values.Should().OnlyContain(m => !m.Empty());
        }
        finally
        {
            foreach (var mask in masks.Values)
            {
                mask.Dispose();
            }
        }
    }

    [Fact]
    public void OnnxSessionProviderHelper_CudaFailureWithFallbackAndForceCuda_ShouldBehaveDeterministically()
    {
        var modelBytes = File.ReadAllBytes(ResolveTestDataPath(@"model_test_suite\identity_2x2\identity_2x2.onnx"));

        var fallback = OnnxSessionProviderHelper.CreateSession(
            modelBytes,
            OnnxExecutionProviderMode.CudaWithFallback,
            gpuDeviceId: 0,
            logger: NullLogger.Instance,
            isCudaAvailable: () => true,
            appendCuda: (_, _) => throw new InvalidOperationException("cuda dll missing"));
        using (fallback.Session)
        {
            fallback.EffectiveProvider.Should().Be("CPU");
            fallback.FellBackToCpu.Should().BeTrue();
            fallback.FallbackReason.Should().Contain("cuda dll missing");
        }

        var unavailableFallback = OnnxSessionProviderHelper.CreateSession(
            modelBytes,
            OnnxExecutionProviderMode.Auto,
            isCudaAvailable: () => false);
        using (unavailableFallback.Session)
        {
            unavailableFallback.EffectiveProvider.Should().Be("CPU");
        }

        var forceAct = () => OnnxSessionProviderHelper.CreateSession(
            modelBytes,
            OnnxExecutionProviderMode.ForceCuda,
            isCudaAvailable: () => false);
        forceAct.Should().Throw<InvalidOperationException>().WithMessage("*ForceCuda*");
    }

    [Fact]
    public void GpuAvailabilityChecker_DynamicCudaToolkitScanAndVersionJson_ShouldSupportHigherCudaVersions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cv_cuda_probe_{Guid.NewGuid():N}");
        try
        {
            var v122Bin = Path.Combine(tempRoot, "v12.2", "bin");
            var v126Bin = Path.Combine(tempRoot, "v12.6", "bin");
            Directory.CreateDirectory(v122Bin);
            Directory.CreateDirectory(v126Bin);
            File.WriteAllBytes(Path.Combine(v122Bin, "cudart64_12.dll"), []);
            File.WriteAllBytes(Path.Combine(v126Bin, "cudart64_12.dll"), []);

            var latest = GpuAvailabilityChecker.SelectLatestCudaToolkitDirectory(tempRoot, isWindows: true);
            latest.Should().NotBeNull();
            latest!.Value.VersionText.Should().Be("12.6");

            GpuAvailabilityChecker.TryParseVersionFromVersionJson("""{"cuda":{"version":"12.6.85"}}""").Should().Be("12.6.85");
            GpuAvailabilityChecker.TryParseNvccReleaseVersion("Cuda compilation tools, release 12.6, V12.6.77").Should().Be("12.6");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithCudaExecutionProviderOnHostWithoutCuda_ShouldFallbackToCpu()
    {
        var sut = new SemanticSegmentationOperator(NullLogger<SemanticSegmentationOperator>.Instance);
        var op = CreateOperator();
        op.Parameters.First(p => p.Name == "ExecutionProvider").SetValue("cuda");

        using var image = new ImageWrapper(Cv2.ImRead(ResolveTestDataPath(@"model_test_suite\identity_2x2\input.png"), ImreadModes.Color));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        DisposeSegmentationOutputs(result.OutputData);
    }

    private static Operator CreateOperator(string inputSize = "2,2", int? maxClassMasks = null)
    {
        var op = new Operator("segmentation", OperatorType.SemanticSegmentation, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ModelPath", ResolveTestDataPath(@"model_test_suite\identity_2x2\identity_2x2.onnx"), "file"));
        op.AddParameter(TestHelpers.CreateParameter("InputSize", inputSize, "string"));
        op.AddParameter(TestHelpers.CreateParameter("NumClasses", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ClassNames", "[\"red\",\"green\",\"blue\"]", "string"));
        if (maxClassMasks.HasValue)
        {
            op.AddParameter(TestHelpers.CreateParameter("MaxClassMasks", maxClassMasks.Value, "int"));
        }

        op.AddParameter(TestHelpers.CreateParameter("ExecutionProvider", "cpu", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleToUnitRange", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("ChannelOrder", "RGB", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Mean", "0,0,0", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Std", "1,1,1", "string"));
        return op;
    }

    private static void DisposeSegmentationOutputs(IDictionary<string, object>? outputData)
    {
        if (outputData == null)
        {
            return;
        }

        if (outputData.TryGetValue("SegmentationMap", out var segmentationMap) && segmentationMap is ImageWrapper segmentationImage)
        {
            segmentationImage.Dispose();
        }

        if (outputData.TryGetValue("ColoredMap", out var coloredMap) && coloredMap is ImageWrapper coloredImage)
        {
            coloredImage.Dispose();
        }

        if (outputData.TryGetValue("ClassMasks", out var classMasks) && classMasks is Dictionary<string, object> masks)
        {
            foreach (var mask in masks.Values.OfType<ImageWrapper>())
            {
                mask.Dispose();
            }
        }
    }

    private static string ResolveTestDataPath(string relativePath)
    {
        var normalizedRelative = relativePath
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var baseDir = AppContext.BaseDirectory;
        var candidate = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "TestData", normalizedRelative));
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var dir = new DirectoryInfo(baseDir);
        while (dir != null && !dir.Name.Equals("ClearVision.Product", StringComparison.OrdinalIgnoreCase))
        {
            dir = dir.Parent;
        }

        if (dir != null)
        {
            candidate = Path.Combine(dir.FullName, "tests", "TestData", normalizedRelative);
        }

        return candidate;
    }

    private static string ResolveRepoPath(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null &&
               (!File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) ||
                !Directory.Exists(Path.Combine(dir.FullName, "ClearVision.Product"))))
        {
            dir = dir.Parent;
        }

        if (dir == null)
        {
            throw new DirectoryNotFoundException("Failed to resolve repository root.");
        }

        return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }
}
