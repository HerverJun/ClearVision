using ClearVision.Product.Infrastructure.AI.Unsupervised;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "unsupervised-core")]
public sealed class UnsupervisedCoreTests
{
    [Fact]
    public void VariationModelCore_MedianMad_ShouldResistOutlierSampleAndDetectInjectedDefect()
    {
        const int w = 16;
        const int h = 16;
        var samples = new List<byte[]>();
        for (var i = 0; i < 6; i++)
        {
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)(100 + (i % 3) - 1));
            samples.Add(buf);
        }

        // 注入 1 张局部脏样本以验证 Median+MAD 鲁棒性
        var dirty = new byte[w * h];
        Array.Fill(dirty, (byte)100);
        dirty[8 * w + 8] = 250;
        samples.Add(dirty);

        var asset = VariationModelCore.BuildFromSamples(w, h, 1, samples, new VariationModelBuildOptions
        {
            EstimationMode = VariationModelBuildOptions.EstimationMedianMad,
            EdgeToleranceDilateRadius = 1,
            DefaultAbsThreshold = 12.0,
            DefaultVarThreshold = 3.0
        });

        asset.MeanPixels[8 * w + 8].Should().BeApproximately(100f, 1.5f);

        var okTest = new byte[w * h];
        Array.Fill(okTest, (byte)101);
        var okResult = VariationModelCore.AnalyzeRawPixels(okTest, asset, 12.0, 3.0);
        okResult.ExceededPixelCount.Should().Be(0);
        okResult.AnomalyScore.Should().Be(0f);

        var ngTest = new byte[w * h];
        Array.Fill(ngTest, (byte)100);
        for (var y = 4; y < 8; y++)
        {
            for (var x = 4; x < 8; x++)
            {
                ngTest[y * w + x] = 220;
            }
        }

        var ngResult = VariationModelCore.AnalyzeRawPixels(ngTest, asset, 12.0, 3.0);
        ngResult.ExceededPixelCount.Should().Be(16);
        ngResult.AnomalyScore.Should().BeGreaterThan(0.5f);
    }

    [Fact]
    public void VariationModelCore_SaveAndLoad_ShouldRoundTripCompressedAsset()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-var-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var s1 = Enumerable.Repeat((byte)80, 64).ToArray();
            var s2 = Enumerable.Repeat((byte)84, 64).ToArray();
            var built = VariationModelCore.BuildFromSamples(8, 8, 1, [s1, s2], new VariationModelBuildOptions
            {
                EstimationMode = VariationModelBuildOptions.EstimationMeanStd,
                EdgeToleranceDilateRadius = 0
            });

            var filePath = Path.Combine(tempDir, "golden.cvvar");
            VariationModelCore.Save(filePath, built);
            File.Exists(filePath).Should().BeTrue();

            var loaded = VariationModelCore.Load(filePath);
            loaded.Width.Should().Be(8);
            loaded.Height.Should().Be(8);
            loaded.Channels.Should().Be(1);
            loaded.TrainingImageCount.Should().Be(2);
            loaded.MeanPixels.Should().Equal(built.MeanPixels);
            loaded.StdPixels.Should().Equal(built.StdPixels);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ColorAnomalyCore_BuildAnalyzeAndRoundTrip_ShouldSeparateUniformColorFromDiscoloration()
    {
        const int w = 32;
        const int h = 32;
        static byte[] MakeLab(byte l, byte a, byte b, int seedOffset)
        {
            var data = new byte[w * h * 3];
            for (var i = 0; i < w * h; i++)
            {
                var jitter = (byte)((i + seedOffset) % 3);
                data[i * 3] = (byte)Math.Clamp(l + jitter, 0, 255);
                data[i * 3 + 1] = (byte)Math.Clamp(a + (jitter % 2), 0, 255);
                data[i * 3 + 2] = (byte)Math.Clamp(b + (jitter % 2), 0, 255);
            }
            return data;
        }

        var samples = new List<(int, int, byte[])>
        {
            (w, h, MakeLab(150, 128, 128, 0)),
            (w, h, MakeLab(152, 129, 127, 1)),
            (w, h, MakeLab(149, 127, 129, 2))
        };

        var asset = ColorAnomalyCore.BuildFromLabSamples(samples, new ColorAnomalyBuildOptions
        {
            PatchSize = 8,
            PatchStride = 8
        });

        var okEval = ColorAnomalyCore.AnalyzeLabPixels(MakeLab(151, 128, 128, 3), w, h, asset, asset.RecommendedScoreThreshold);
        var ngBytes = MakeLab(150, 128, 128, 0);
        for (var y = 8; y < 24; y++)
        {
            for (var x = 8; x < 24; x++)
            {
                var o = (y * w + x) * 3;
                ngBytes[o] = 60;
                ngBytes[o + 1] = 210;
                ngBytes[o + 2] = 40;
            }
        }

        var ngEval = ColorAnomalyCore.AnalyzeLabPixels(ngBytes, w, h, asset, asset.RecommendedScoreThreshold);
        ngEval.AnomalyScore.Should().BeGreaterThan(okEval.AnomalyScore + 0.3f);
        ngEval.AbnormalAreaRatio.Should().BeGreaterThan(0.1);

        var tempFile = Path.Combine(Path.GetTempPath(), $"cv-color-{Guid.NewGuid():N}.cvcolor.json");
        try
        {
            ColorAnomalyCore.Save(tempFile, asset);
            var loaded = ColorAnomalyCore.Load(tempFile);
            loaded.MeanVector.Should().HaveCount(ColorAnomalyModelAsset.FeatureDimension);
            loaded.InvCovariance.Should().HaveCount(ColorAnomalyModelAsset.FeatureDimension * ColorAnomalyModelAsset.FeatureDimension);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void UnsupervisedThresholdAdvisor_ShouldPickMidpointWhenSeparableAndOptimizeWhenOverlapping()
    {
        var separable = UnsupervisedThresholdAdvisor.Recommend([0.08, 0.12, 0.18], [0.58, 0.72, 0.85]);
        separable.Strategy.Should().Be("exact_margin_midpoint");
        separable.RecommendedThreshold.Should().BeApproximately(0.38, 0.001);
        separable.OkPassRate.Should().Be(1.0);
        separable.NgDetectionRate.Should().Be(1.0);

        var overlap = UnsupervisedThresholdAdvisor.Recommend([0.1, 0.2, 0.45], [0.35, 0.7, 0.8]);
        overlap.Strategy.Should().Be("balanced_accuracy_optimal");
        overlap.RecommendedThreshold.Should().BeGreaterThan(0.2);
        overlap.RecommendedThreshold.Should().BeLessThan(0.45);

        var okOnly = UnsupervisedThresholdAdvisor.Recommend([0.05, 0.09, 0.11]);
        okOnly.Strategy.Should().Be("ok_only_margin");
        okOnly.RecommendedThreshold.Should().BeGreaterThan(0.11);
        okOnly.NgDetectionRate.Should().BeNull();
    }

    [Fact]
    public void BuildValidationSummaryFromPredictions_ShouldUseActualPredictionsAtTestedThreshold()
    {
        var items = new List<UnsupervisedSampleEvaluationItem>
        {
            new("/tmp/ok.png", "ok.png", "OK", 0.10, false, 0, null, null, null, null),
            new("/tmp/ng.png", "ng.png", "NG", 0.60, false, 0, null, null, null, null) // thresholdUsed=0.90 -> missed NG
        };
        var rec = UnsupervisedThresholdAdvisor.Recommend([0.10], [0.60]);
        rec.RecommendedThreshold.Should().BeApproximately(0.35, 0.001);
        rec.NgDetectionRate.Should().Be(1.0);

        var summary = UnsupervisedTrainingService.BuildValidationSummaryFromPredictions(items, rec);
        summary.OkPassRate.Should().Be(1.0);
        summary.NgDetectionRate.Should().Be(0.0);
        summary.RecommendedThreshold.Should().Be(rec.RecommendedThreshold);
    }

    [Fact]
    public void AnomalyDetectionCore_MergeMultiScaleFeatureMaps_ShouldUpsampleConcatAndL2Normalize()
    {
        // Layer 1: [1, 2, 4, 4], Layer 2: [1, 1, 2, 2]
        var fineValues = Enumerable.Repeat(3.0f, 2 * 4 * 4).ToArray();
        var coarseValues = Enumerable.Repeat(4.0f, 1 * 2 * 2).ToArray();
        var fine = AnomalyDetectionCore.ParseSpatialFeatureMap(fineValues, [1, 2, 4, 4]);
        var coarse = AnomalyDetectionCore.ParseSpatialFeatureMap(coarseValues, [1, 1, 2, 2]);

        var patches = AnomalyDetectionCore.MergeMultiScaleFeatureMaps([fine, coarse], 64, 64);
        patches.Should().HaveCount(16);
        patches[0].Region.Should().Be(new AnomalyPatchRect(0, 0, 16, 16));
        patches[^1].Region.Should().Be(new AnomalyPatchRect(48, 48, 16, 16));

        foreach (var patch in patches)
        {
            patch.Feature.Should().HaveCount(3);
            var norm = Math.Sqrt(patch.Feature.Sum(v => v * (double)v));
            norm.Should().BeApproximately(1.0, 1e-4);
        }

        AnomalyDetectionCore.IsSupportedFeatureExtractor("onnx_feature_map").Should().BeTrue();
        AnomalyDetectionCore.RequiresOnnxEmbedding("onnx_feature_map").Should().BeTrue();
    }

    [Fact]
    public void UnsupervisedModelStore_CrudAndFolderScan_ShouldPersistAndCleanUpOwnedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cv-unsup-store-{Guid.NewGuid():N}");
        var sampleDir = Path.Combine(tempRoot, "samples");
        Directory.CreateDirectory(sampleDir);
        try
        {
            File.WriteAllBytes(Path.Combine(sampleDir, "ok_01.png"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(sampleDir, "ok_02.jpg"), [4, 5, 6]);
            File.WriteAllText(Path.Combine(sampleDir, "readme.txt"), "ignored");

            var scanned = UnsupervisedModelStore.ScanFolderImages(sampleDir);
            scanned.Select(x => x.FileName).Should().Equal("ok_01.png", "ok_02.jpg");

            var store = new UnsupervisedModelStore(Path.Combine(tempRoot, "models"));
            var modelId = "unsup_unit_01";
            var modelDir = store.AllocateModelDirectory(modelId);
            var artifactPath = Path.Combine(modelDir, "variation_model.cvvar");
            File.WriteAllText(artifactPath, "dummy");

            store.Upsert(new UnsupervisedModelRecord
            {
                Id = modelId,
                Name = "测试黄金模板",
                Scenario = UnsupervisedScenario.VariationModel,
                OperatorType = "VariationModel",
                ArtifactFileName = "variation_model.cvvar",
                ArtifactPath = artifactPath,
                ArtifactSha256 = UnsupervisedModelStore.ComputeFileSha256(artifactPath),
                ArtifactSizeBytes = 5,
                RecommendedThreshold = 0.32,
                ActiveThreshold = 0.32,
                TrainingSampleCount = 10
            });

            store.List().Should().ContainSingle(m => m.Id == modelId);
            var updated = store.UpdateMetadata(modelId, name: "更新后模板", activeThreshold: 0.42);
            updated.Should().NotBeNull();
            updated!.Name.Should().Be("更新后模板");
            updated.ActiveThreshold.Should().Be(0.42);

            store.Delete(modelId).Should().BeTrue();
            store.List().Should().BeEmpty();
            Directory.Exists(modelDir).Should().BeFalse();

            var uncAct = () => UnsupervisedModelStore.ScanFolderImages(@"\\server\share");
            uncAct.Should().Throw<ArgumentException>();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
