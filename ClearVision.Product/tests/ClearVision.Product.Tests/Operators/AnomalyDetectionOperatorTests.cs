using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.AI.Anomaly;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Integration, TestLane.Nightly, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.ModelAsset, TestExpectedDuration.Long, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class AnomalyDetectionOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_TrainMode_ShouldPersistFeatureBankAndReturnPreviewOutputs()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-{Guid.NewGuid():N}.json");
        var op = CreateTrainOperator(featureBankPath);

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(100, 100, 100));
        using var preview = CreateUniformImage(new Scalar(95, 95, 95));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = preview,
            ["NormalImages"] = new[] { normalA, normalB }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        File.Exists(featureBankPath).Should().BeTrue();
        result.OutputData!["FeatureBankPath"].Should().Be(featureBankPath);
        result.OutputData["PatchCount"].Should().BeOfType<int>();
        result.OutputData["ThresholdUsed"].Should().BeOfType<float>();
        result.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject["Mode"].Should().Be("train");

        DisposeOutputs(result.OutputData);
        File.Delete(featureBankPath);
    }

    [Fact]
    public async Task ExecuteAsync_InferenceMode_ShouldDetectInjectedDefect()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-{Guid.NewGuid():N}.json");

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(92, 92, 92));
        var bank = SimplePatchCoreDetector.BuildFeatureBank(
            new[] { normalA.GetMat(), normalB.GetMat() },
            new SimplePatchCoreOptions { PatchSize = 24, PatchStride = 12, CoresetRatio = 1.0 });
        SimplePatchCoreDetector.Save(featureBankPath, bank);

        var inferenceOp = CreateInferenceOperator(featureBankPath);

        using var defect = CreateUniformImage(new Scalar(90, 90, 90));
        var writable = defect.GetWritableMat();
        Cv2.Rectangle(writable, new Rect(40, 40, 32, 32), new Scalar(250, 250, 250), -1);

        var result = await sut.ExecuteAsync(inferenceOp, TestHelpers.CreateImageInputs(defect));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToBoolean(result.OutputData!["IsAnomaly"]).Should().BeTrue();
        Convert.ToSingle(result.OutputData["AnomalyScore"]).Should().BeGreaterThan(0.15f);
        result.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject["FeatureBankSource"].Should().Be("ExplicitPath");

        var mask = result.OutputData["AnomalyMask"].Should().BeOfType<ImageWrapper>().Subject;
        Cv2.CountNonZero(mask.MatReadOnly).Should().BeGreaterThan(0);

        DisposeOutputs(result.OutputData);
        File.Delete(featureBankPath);
    }

    [Fact]
    public async Task ExecuteAsync_WithMvtecLiteV2CandidateProfile_ShouldApplyCompatibleProfile()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-v2-{Guid.NewGuid():N}.json");

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(92, 92, 92));
        var bank = SimplePatchCoreDetector.BuildFeatureBank(
            new[] { normalA.GetMat(), normalB.GetMat() },
            new SimplePatchCoreOptions
            {
                PatchSize = 16,
                PatchStride = 8,
                CoresetRatio = 0.02,
                Backbone = "simple_patchcore",
                FeatureExtractorId = "lab_gradient_stats"
            });
        SimplePatchCoreDetector.Save(featureBankPath, bank);

        var inferenceOp = CreateInferenceOperator(featureBankPath);
        inferenceOp.AddParameter(TestHelpers.CreateParameter("EnableCandidateProfile", true, "bool"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("CandidateProfile", "mvtec_lite_v2", "string"));

        using var image = CreateUniformImage(new Scalar(90, 90, 90));
        var result = await sut.ExecuteAsync(inferenceOp, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToSingle(result.OutputData!["ThresholdUsed"]).Should().BeApproximately(0.10f, 0.0001f);
        var diagnostics = result.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject;
        diagnostics["CandidateProfileEnabled"].Should().Be(true);
        diagnostics["CandidateProfile"].Should().Be("mvtec_lite_v2");
        diagnostics["CandidateProfileApplied"].Should().Be(true);
        diagnostics["CandidateProfileFallbackReason"].Should().Be(string.Empty);
        diagnostics["PatchStride"].Should().Be(8);

        DisposeOutputs(result.OutputData);
        File.Delete(featureBankPath);
    }

    [Fact]
    public async Task ExecuteAsync_WithMvtecLiteV2CandidateProfile_ShouldFallbackForIncompatibleBank()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-fallback-{Guid.NewGuid():N}.json");

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(92, 92, 92));
        var bank = SimplePatchCoreDetector.BuildFeatureBank(
            new[] { normalA.GetMat(), normalB.GetMat() },
            new SimplePatchCoreOptions { PatchSize = 24, PatchStride = 12, CoresetRatio = 1.0 });
        SimplePatchCoreDetector.Save(featureBankPath, bank);

        var inferenceOp = CreateInferenceOperator(featureBankPath);
        inferenceOp.AddParameter(TestHelpers.CreateParameter("EnableCandidateProfile", true, "bool"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("CandidateProfile", "mvtec_lite_v2", "string"));

        using var image = CreateUniformImage(new Scalar(90, 90, 90));
        var result = await sut.ExecuteAsync(inferenceOp, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToSingle(result.OutputData!["ThresholdUsed"]).Should().BeApproximately(0.15f, 0.0001f);
        var diagnostics = result.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject;
        diagnostics["CandidateProfileEnabled"].Should().Be(true);
        diagnostics["CandidateProfileApplied"].Should().Be(false);
        diagnostics["CandidateProfileFallbackReason"].Should().BeOfType<string>().Subject.Should().Contain("patch size");

        DisposeOutputs(result.OutputData);
        File.Delete(featureBankPath);
    }

    [Fact]
    public async Task ExecuteAsync_WithMvtecLiteV2CandidateProfileAndFailFallback_ShouldFailForIncompatibleBank()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-fail-{Guid.NewGuid():N}.json");

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(92, 92, 92));
        var bank = SimplePatchCoreDetector.BuildFeatureBank(
            new[] { normalA.GetMat(), normalB.GetMat() },
            new SimplePatchCoreOptions { PatchSize = 24, PatchStride = 12, CoresetRatio = 1.0 });
        SimplePatchCoreDetector.Save(featureBankPath, bank);

        var inferenceOp = CreateInferenceOperator(featureBankPath);
        inferenceOp.AddParameter(TestHelpers.CreateParameter("EnableCandidateProfile", true, "bool"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("CandidateProfile", "mvtec_lite_v2", "string"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("CandidateFallbackMode", "Fail", "string"));

        using var image = CreateUniformImage(new Scalar(90, 90, 90));
        var result = await sut.ExecuteAsync(inferenceOp, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("incompatible");

        File.Delete(featureBankPath);
    }

    [Fact]
    public void Analyze_ShouldKeepMaskAndIsAnomalyConsistentWithinSameThresholdDomain()
    {
        using var image = new Mat(128, 128, MatType.CV_8UC3, new Scalar(90, 90, 90));
        Cv2.Rectangle(image, new Rect(20, 20, 52, 52), new Scalar(120, 120, 120), -1);
        Cv2.Circle(image, new Point(96, 96), 20, new Scalar(70, 70, 70), -1);

        var bank = new SimplePatchCoreFeatureBank
        {
            PatchSize = 24,
            PatchStride = 12,
            FeatureLength = 7,
            Features = [new float[7]],
            MeanNearestDistance = 0d,
            StdNearestDistance = 1000d
        };

        var result = SimplePatchCoreDetector.Analyze(image, bank, threshold: 0.15);

        try
        {
            result.Score.Should().BeLessThan(0.15f);
            result.IsAnomaly.Should().BeFalse();
            Cv2.CountNonZero(result.Mask).Should().Be(0);
            result.ScoreMap.Type().Should().Be(MatType.CV_32FC1);
            result.ThresholdScoreDomain.Should().Be(SimplePatchCoreAnalysisResult.NormalizedDistance01Domain);
        }
        finally
        {
            result.ScoreMap.Dispose();
            result.Mask.Dispose();
            result.Heatmap.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_InferenceModeWithModelId_ShouldResolveFeatureBankFromCatalog()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var tempDirectory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"anomaly-catalog-{Guid.NewGuid():N}"));
        var featureBankPath = Path.Combine(tempDirectory.FullName, "sample_feature_bank.json");
        var catalogPath = Path.Combine(tempDirectory.FullName, "model_catalog.json");

        using var normalA = CreateUniformImage(new Scalar(80, 80, 80));
        using var normalB = CreateUniformImage(new Scalar(82, 82, 82));
        var bank = SimplePatchCoreDetector.BuildFeatureBank(
            new[] { normalA.GetMat(), normalB.GetMat() },
            new SimplePatchCoreOptions { PatchSize = 24, PatchStride = 12, CoresetRatio = 1.0 });
        SimplePatchCoreDetector.Save(featureBankPath, bank);

        await File.WriteAllTextAsync(catalogPath, $$"""
        {
          "models": [
            {
              "id": "patchcore_demo_bank",
              "type": "anomaly_feature_bank",
              "path": "{{featureBankPath.Replace("\\", "\\\\")}}",
              "version": "1.0.0"
            }
          ]
        }
        """);

        var op = new Operator("anomaly", OperatorType.AnomalyDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "inference", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ModelId", "patchcore_demo_bank", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ModelCatalogPath", catalogPath, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Backbone", "simple_patchcore", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PatchSize", 24, "int"));
        op.AddParameter(TestHelpers.CreateParameter("PatchStride", 12, "int"));
        op.AddParameter(TestHelpers.CreateParameter("CoresetRatio", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.15, "double"));

        using var defect = CreateUniformImage(new Scalar(80, 80, 80));
        var writable = defect.GetWritableMat();
        Cv2.Circle(writable, new Point(64, 64), 18, new Scalar(240, 240, 240), -1);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(defect));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToBoolean(result.OutputData!["IsAnomaly"]).Should().BeTrue();
        result.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject["FeatureBankSource"].Should().Be("ModelCatalog");

        DisposeOutputs(result.OutputData);
        Directory.Delete(tempDirectory.FullName, recursive: true);
    }

    [Fact]
    public async Task ExecuteAsync_WithOnnxEmbeddingAndExplicitModelPath_ShouldTrainAndInfer()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-onnx-bank-{Guid.NewGuid():N}.json");
        var embeddingModelPath = ResolveEmbeddingModelPath();

        var trainOp = CreateTrainOperator(featureBankPath);
        trainOp.AddParameter(TestHelpers.CreateParameter("FeatureExtractorId", "onnx_embedding", "string"));
        trainOp.AddParameter(TestHelpers.CreateParameter("EmbeddingModelPath", embeddingModelPath, "file"));
        trainOp.AddParameter(TestHelpers.CreateParameter("EmbeddingManifestPath", ResolveEmbeddingManifestPath(), "file"));
        trainOp.AddParameter(TestHelpers.CreateParameter("PatchSize", 16, "int"));
        trainOp.AddParameter(TestHelpers.CreateParameter("PatchStride", 16, "int"));

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(92, 92, 92));
        using var preview = CreateUniformImage(new Scalar(90, 90, 90));

        var trainResult = await sut.ExecuteAsync(trainOp, new Dictionary<string, object>
        {
            ["Image"] = preview,
            ["NormalImages"] = new[] { normalA, normalB }
        });

        trainResult.IsSuccess.Should().BeTrue(trainResult.ErrorMessage);
        trainResult.OutputData!["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject["FeatureExtractorId"].Should().Be("onnx_embedding");

        var inferenceOp = CreateInferenceOperator(featureBankPath);
        inferenceOp.AddParameter(TestHelpers.CreateParameter("FeatureExtractorId", "onnx_embedding", "string"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("EmbeddingManifestPath", ResolveEmbeddingManifestPath(), "file"));

        using var defect = CreateUniformImage(new Scalar(90, 90, 90));
        var writable = defect.GetWritableMat();
        Cv2.Rectangle(writable, new Rect(32, 32, 32, 32), new Scalar(255, 255, 255), -1);

        var inferenceResult = await sut.ExecuteAsync(inferenceOp, TestHelpers.CreateImageInputs(defect));

        inferenceResult.IsSuccess.Should().BeTrue(inferenceResult.ErrorMessage);
        Convert.ToBoolean(inferenceResult.OutputData!["IsAnomaly"]).Should().BeTrue();
        inferenceResult.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject["EmbeddingSource"].Should().Be("FeatureBankMetadataPath");

        DisposeOutputs(trainResult.OutputData);
        DisposeOutputs(inferenceResult.OutputData);
        File.Delete(featureBankPath);
    }

    [Fact]
    public async Task ExecuteAsync_WithOnnxEmbeddingModelId_ShouldPreferFeatureBankEmbeddingMetadataOverCatalogOverride()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-onnx-catalog-bank-{Guid.NewGuid():N}.json");

        var trainOp = CreateTrainOperator(featureBankPath);
        trainOp.AddParameter(TestHelpers.CreateParameter("FeatureExtractorId", "onnx_embedding", "string"));
        trainOp.AddParameter(TestHelpers.CreateParameter("EmbeddingModelId", "anomaly_embedding_identity_2x2", "string"));
        trainOp.AddParameter(TestHelpers.CreateParameter("ModelCatalogPath", ResolveRepoPath("models/model_catalog.json"), "file"));
        trainOp.AddParameter(TestHelpers.CreateParameter("EmbeddingManifestPath", ResolveEmbeddingManifestPath(), "file"));
        trainOp.AddParameter(TestHelpers.CreateParameter("PatchSize", 16, "int"));
        trainOp.AddParameter(TestHelpers.CreateParameter("PatchStride", 16, "int"));

        using var normalA = CreateUniformImage(new Scalar(80, 80, 80));
        using var normalB = CreateUniformImage(new Scalar(82, 82, 82));
        using var preview = CreateUniformImage(new Scalar(81, 81, 81));

        var trainResult = await sut.ExecuteAsync(trainOp, new Dictionary<string, object>
        {
            ["Image"] = preview,
            ["NormalImages"] = new[] { normalA, normalB }
        });

        trainResult.IsSuccess.Should().BeTrue(trainResult.ErrorMessage);

        var inferenceOp = CreateInferenceOperator(featureBankPath);
        inferenceOp.AddParameter(TestHelpers.CreateParameter("FeatureExtractorId", "onnx_embedding", "string"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("EmbeddingModelId", "anomaly_embedding_identity_2x2", "string"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("ModelCatalogPath", ResolveRepoPath("models/model_catalog.json"), "file"));
        inferenceOp.AddParameter(TestHelpers.CreateParameter("EmbeddingManifestPath", ResolveEmbeddingManifestPath(), "file"));

        using var defect = CreateUniformImage(new Scalar(80, 80, 80));
        var writable = defect.GetWritableMat();
        Cv2.Circle(writable, new Point(64, 64), 18, new Scalar(240, 240, 240), -1);

        var result = await sut.ExecuteAsync(inferenceOp, TestHelpers.CreateImageInputs(defect));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToBoolean(result.OutputData!["IsAnomaly"]).Should().BeTrue();
        result.OutputData["Diagnostics"].Should().BeOfType<Dictionary<string, object>>().Subject["EmbeddingSource"].Should().Be("ModelCatalog");

        DisposeOutputs(trainResult.OutputData);
        DisposeOutputs(result.OutputData);
        File.Delete(featureBankPath);
    }

    [Fact]
    public void ValidateParameters_WithUnsupportedFeatureExtractor_ShouldReturnInvalid()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var op = CreateTrainOperator("C:\\temp\\unused-bank.json");
        op.AddParameter(TestHelpers.CreateParameter("FeatureExtractorId", "clip_embedding", "string"));

        var validation = sut.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithUnsupportedCandidateProfile_ShouldReturnInvalid()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var op = CreateTrainOperator("C:\\temp\\unused-bank.json");
        op.AddParameter(TestHelpers.CreateParameter("CandidateProfile", "unsupported_v9", "string"));

        var validation = sut.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_TrainModeWithLowercasePorts_ShouldNormalizeAndSucceed()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-lower-{Guid.NewGuid():N}.json");
        var op = CreateTrainOperator(featureBankPath);

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var normalB = CreateUniformImage(new Scalar(100, 100, 100));
        using var preview = CreateUniformImage(new Scalar(95, 95, 95));
        normalA.AddRef();
        normalB.AddRef();
        preview.AddRef();

        try
        {
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["image"] = preview,
                ["normalimages"] = new[] { normalA, normalB }
            });

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            File.Exists(featureBankPath).Should().BeTrue();
            DisposeOutputs(result.OutputData);
        }
        finally
        {
            if (File.Exists(featureBankPath))
            {
                File.Delete(featureBankPath);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCasePorts_ShouldFail()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var op = CreateTrainOperator(Path.Combine(Path.GetTempPath(), $"anomaly-bank-dup-{Guid.NewGuid():N}.json"));

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        normalA.AddRef();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["NormalImages"] = new[] { normalA },
            ["normalimages"] = new[] { normalA }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("NormalImages");
    }

    [Fact]
    public async Task ExecuteAsync_WithNaNThreshold_ShouldFailSafely()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var op = new Operator("anomaly_train_nan", OperatorType.AnomalyDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "train", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SaveFeatureBankPath", Path.Combine(Path.GetTempPath(), $"anomaly-bank-nan-{Guid.NewGuid():N}.json"), "file"));
        op.AddParameter(TestHelpers.CreateParameter("Backbone", "simple_patchcore", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PatchSize", 24, "int"));
        op.AddParameter(TestHelpers.CreateParameter("PatchStride", 12, "int"));
        op.AddParameter(TestHelpers.CreateParameter("CoresetRatio", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", "NaN", "double"));

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        normalA.AddRef();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["NormalImages"] = new[] { normalA }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Threshold");
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseImagePortWithUnsupportedChannels_ShouldFailWithContractCode()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var op = CreateTrainOperator(Path.Combine(Path.GetTempPath(), $"anomaly-bank-contract-{Guid.NewGuid():N}.json"));

        using var normalA = CreateUniformImage(new Scalar(90, 90, 90));
        using var bgraPreview = new ImageWrapper(new Mat(64, 64, MatType.CV_8UC4, new Scalar(90, 90, 90, 255)));
        normalA.AddRef();
        bgraPreview.AddRef();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image"] = bgraPreview,
            ["normalimages"] = new[] { normalA }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
    }

    private static Operator CreateTrainOperator(string featureBankPath)
    {
        var op = new Operator("anomaly_train", OperatorType.AnomalyDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "train", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SaveFeatureBankPath", featureBankPath, "file"));
        op.AddParameter(TestHelpers.CreateParameter("Backbone", "simple_patchcore", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PatchSize", 24, "int"));
        op.AddParameter(TestHelpers.CreateParameter("PatchStride", 12, "int"));
        op.AddParameter(TestHelpers.CreateParameter("CoresetRatio", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.15, "double"));
        return op;
    }

    private static Operator CreateInferenceOperator(string featureBankPath)
    {
        var op = new Operator("anomaly_inference", OperatorType.AnomalyDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "inference", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureBankPath", featureBankPath, "file"));
        op.AddParameter(TestHelpers.CreateParameter("Backbone", "simple_patchcore", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PatchSize", 24, "int"));
        op.AddParameter(TestHelpers.CreateParameter("PatchStride", 12, "int"));
        op.AddParameter(TestHelpers.CreateParameter("CoresetRatio", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.15, "double"));
        return op;
    }

    private static ImageWrapper CreateUniformImage(Scalar color)
    {
        return new ImageWrapper(new Mat(128, 128, MatType.CV_8UC3, color));
    }

    private static string ResolveEmbeddingModelPath()
    {
        return ResolveRepoPath("ClearVision.Product/tests/TestData/model_test_suite/identity_2x2/identity_2x2.onnx");
    }

    private static string ResolveEmbeddingManifestPath()
    {
        return ResolveRepoPath("ClearVision.Product/tests/TestData/model_test_suite/identity_2x2/embedding_manifest.json");
    }

    private static string ResolveRepoPath(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ClearVision.Product", "ClearVision.Product.sln")))
            {
                return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Failed to resolve repository root.");
    }

    private static void DisposeOutputs(Dictionary<string, object>? outputData)
    {
        if (outputData == null)
        {
            return;
        }

        foreach (var image in outputData.Values.OfType<ImageWrapper>())
        {
            image.Dispose();
        }
    }
}
