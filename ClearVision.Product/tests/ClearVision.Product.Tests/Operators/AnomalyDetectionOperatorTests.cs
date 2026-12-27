using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.AI.Anomaly;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Integration, TestLane.Nightly, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.ModelAsset, TestExpectedDuration.Long, TestFlakyPolicy.Blocking, "operator-quality")]
[Collection(RuntimeConcurrencyCollection.Name)]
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

    [Fact]
    public void ComposePatchScoreMap_HighScoreSmallPatchOverlappedByLowScoreLargePatch_ShouldPreservePeakWithoutDilution()
    {
        var patchScores = new[]
        {
            new SimplePatchCoreDetector.PatchScoreRegion(new Rect(16, 16, 16, 16), 0.95f),
            new SimplePatchCoreDetector.PatchScoreRegion(new Rect(8, 8, 48, 48), 0.10f)
        };

        using var scoreMap = SimplePatchCoreDetector.ComposePatchScoreMap(64, 64, patchScores);

        // 修复前 roi.SetTo(Math.Max(normalized, roi.Mean().Val0)) 会把高分小块从 0.95 稀释至 ~0.1056；
        // 修复后逐像素 Cv2.Max 必须完整保留小块 0.95 峰值，且不污染外部低分区域。
        scoreMap.At<float>(24, 24).Should().BeApproximately(0.95f, 1e-6f);
        scoreMap.At<float>(16, 16).Should().BeApproximately(0.95f, 1e-6f);
        scoreMap.At<float>(31, 31).Should().BeApproximately(0.95f, 1e-6f);
        scoreMap.At<float>(10, 10).Should().BeApproximately(0.10f, 1e-6f);
        scoreMap.At<float>(50, 50).Should().BeApproximately(0.10f, 1e-6f);
        scoreMap.At<float>(0, 0).Should().BeApproximately(0.0f, 1e-6f);
    }

    [Fact]
    public void Analyze_OverlappingPatches_ShouldPreserveAnomalyPeakAndAlignMaskWithBlurredScoreMap()
    {
        using var normal = new Mat(64, 64, MatType.CV_8UC3, new Scalar(90, 90, 90));
        var bank = SimplePatchCoreDetector.BuildFeatureBank(
            new[] { normal },
            new SimplePatchCoreOptions { PatchSize = 16, PatchStride = 8, CoresetRatio = 1.0 });

        // 仅在左上 6x6 放置高对比缺陷（距 x=8/y=8 至少 2px，避免 3x3 Sobel 核向相邻重叠 Patch 渗入梯度）：
        // 仅 (0,0,16,16) Patch 命中缺陷（得分 1.0），后续重叠 Patch (8,0)、(0,8)、(8,8) 均严格为 0.0。
        using var defect = normal.Clone();
        Cv2.Rectangle(defect, new Rect(0, 0, 6, 6), new Scalar(255, 255, 255), -1);

        const double threshold = 0.50;
        var result = SimplePatchCoreDetector.Analyze(defect, bank, threshold);
        try
        {
            result.IsAnomaly.Should().BeTrue();

            // 修复前 (8,8) 与 (10,10) 被后续 3 个零分重叠 Patch 均值稀释至 ~0.48 与 ~0.33；
            // 修复后逐像素取最大值保留完整 16x16 高响应区，高斯平滑后仍保持 ~0.99 与 ~0.94。
            result.ScoreMap.At<float>(8, 8).Should().BeGreaterThan(0.90f);
            result.ScoreMap.At<float>(10, 10).Should().BeGreaterThan(0.85f);

            // 验证 Mask 与平滑后的 ScoreMap 基准逐像素完全一致（修复前 Mask 基于未模糊 patchScoreMap 必然在过渡带失配）
            for (var y = 0; y < result.ScoreMap.Rows; y++)
            {
                for (var x = 0; x < result.ScoreMap.Cols; x++)
                {
                    var expectedMask = result.ScoreMap.At<float>(y, x) >= result.ThresholdUsed ? (byte)255 : (byte)0;
                    result.Mask.At<byte>(y, x).Should().Be(expectedMask, $"Mask and blurred ScoreMap must match at ({x}, {y})");
                }
            }
        }
        finally
        {
            result.ScoreMap.Dispose();
            result.Mask.Dispose();
            result.Heatmap.Dispose();
        }
    }

    [Fact]
    public void ExtractEmbeddings_StaticBatchOneOnnxModel_ShouldNotRehashPerPatch()
    {
        var modelPath = ResolveEmbeddingModelPath();
        var manifestPath = ResolveEmbeddingManifestPath();
        var identity = AnomalyEmbeddingManifest.LoadAndValidate(manifestPath, modelPath);
        var options = new SimplePatchCoreOptions
        {
            PatchSize = 2,
            PatchStride = 2,
            CoresetRatio = 1.0,
            FeatureExtractorId = "onnx_embedding",
            EmbeddingModelPath = modelPath,
            EmbeddingManifestPath = manifestPath,
            EmbeddingModelSha256 = identity.ModelSha256,
            PreprocessFingerprint = identity.PreprocessFingerprint,
            EmbeddingPreprocess = identity.Preprocess
        };

        var patches = Enumerable.Range(0, 6)
            .Select(i => new Mat(2, 2, MatType.CV_8UC3, new Scalar(40 + i * 20, 80 + i * 10, 120 + i * 15)))
            .ToList();

        try
        {
            OnnxPatchEmbeddingExtractor.ClearSessionCache();

            // 预热缓存会话（identity_2x2.onnx 静态输入维度 [1, 3, 2, 2]，触发 maxBatchSize == 1 分支）
            _ = OnnxPatchEmbeddingExtractor.ExtractEmbedding(patches[0], options);

            var beforeHashes = OnnxModelFileIdentity.FullHashComputationCountForTests;
            var embeddings = OnnxPatchEmbeddingExtractor.ExtractEmbeddings(patches, options);
            var hashDelta = OnnxModelFileIdentity.FullHashComputationCountForTests - beforeHashes;

            embeddings.Should().HaveCount(patches.Count);
            hashDelta.Should().Be(1, "batch extraction with static batch=1 model must acquire one lease and not recursively re-hash per patch");
            foreach (var embedding in embeddings)
            {
                embedding.Should().NotBeEmpty();
                var norm = Math.Sqrt(embedding.Sum(v => (double)v * v));
                norm.Should().BeApproximately(1.0, 1e-4);
            }
        }
        finally
        {
            foreach (var patch in patches)
            {
                patch.Dispose();
            }

            OnnxPatchEmbeddingExtractor.ClearSessionCache();
        }
    }

    [Fact]
    public async Task ExecuteAsync_TrainModeWithInvalidNormalSampleContractOrNull_ShouldFailClosed()
    {
        var sut = new AnomalyDetectionOperator(Substitute.For<ILogger<AnomalyDetectionOperator>>());
        var featureBankPath = Path.Combine(Path.GetTempPath(), $"anomaly-bank-invalid-{Guid.NewGuid():N}.json");
        var op = CreateTrainOperator(featureBankPath);

        using var validSample = CreateUniformImage(new Scalar(90, 90, 90));
        using var preview1 = CreateUniformImage(new Scalar(90, 90, 90));
        using var preview2 = CreateUniformImage(new Scalar(90, 90, 90));
        using var preview3 = CreateUniformImage(new Scalar(90, 90, 90));
        using var invalidDepthSample = new ImageWrapper(new Mat(64, 64, MatType.CV_32SC1, new Scalar(128)));
        using var nanFloatMat = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0.5f));
        nanFloatMat.Set(0, 0, float.NaN);
        using var nanFloatSample = new ImageWrapper(nanFloatMat.Clone());

        var nullItemResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = preview1,
            ["NormalImages"] = new ImageWrapper?[] { validSample, null }!
        });
        nullItemResult.IsSuccess.Should().BeFalse();
        nullItemResult.ErrorMessage.Should().Contain("NormalImages[1]");

        var badDepthResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = preview2,
            ["NormalImages"] = new[] { validSample, invalidDepthSample }
        });
        badDepthResult.IsSuccess.Should().BeFalse();
        badDepthResult.ErrorMessage.Should().Contain("NormalImages[1]");

        var nanResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = preview3,
            ["NormalImages"] = new[] { validSample, nanFloatSample }
        });
        nanResult.IsSuccess.Should().BeFalse();
        nanResult.ErrorMessage.Should().Contain("NormalImages[1]");
        File.Exists(featureBankPath).Should().BeFalse();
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
