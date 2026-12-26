using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.Unsupervised;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Integration, TestLane.Nightly, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class ColorAnomalyOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_ShouldAcceptMatchingColorAndDetectForeignColorPatch()
    {
        var sut = new ColorAnomalyOperator(Substitute.For<ILogger<ColorAnomalyOperator>>());
        var modelPath = Path.Combine(Path.GetTempPath(), $"cv-color-op-{Guid.NewGuid():N}.cvcolor.json");

        try
        {
            const int w = 96;
            const int h = 96;
            using var sampleA = new Mat(h, w, MatType.CV_8UC3, new Scalar(60, 140, 210));
            using var sampleB = new Mat(h, w, MatType.CV_8UC3, new Scalar(62, 138, 208));
            using var sampleC = new Mat(h, w, MatType.CV_8UC3, new Scalar(58, 142, 212));

            var labSamples = new[]
            {
                ColorAnomalyOperator.ExtractSampleLab(sampleA, null),
                ColorAnomalyOperator.ExtractSampleLab(sampleB, null),
                ColorAnomalyOperator.ExtractSampleLab(sampleC, null)
            };

            var asset = ColorAnomalyCore.BuildFromLabSamples(labSamples, new ColorAnomalyBuildOptions
            {
                PatchSize = 16,
                PatchStride = 8
            });
            ColorAnomalyCore.Save(modelPath, asset);

            var op = CreateOperator(modelPath, asset.RecommendedScoreThreshold);

            using var okWrapper = new ImageWrapper(new Mat(h, w, MatType.CV_8UC3, new Scalar(60, 140, 210)));
            var okRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(okWrapper));
            okRes.IsSuccess.Should().BeTrue(okRes.ErrorMessage);
            okRes.OutputData!["IsAnomaly"].Should().Be(false);
            DisposeOutputs(okRes.OutputData);

            using var ngMat = new Mat(h, w, MatType.CV_8UC3, new Scalar(60, 140, 210));
            Cv2.Rectangle(ngMat, new Rect(24, 24, 32, 32), new Scalar(230, 30, 30), -1);
            using var ngWrapper = new ImageWrapper(ngMat.Clone());
            var ngRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(ngWrapper));
            ngRes.IsSuccess.Should().BeTrue(ngRes.ErrorMessage);
            ngRes.OutputData!["IsAnomaly"].Should().Be(true);
            Convert.ToDouble(ngRes.OutputData["AbnormalAreaRatio"]).Should().BeGreaterThan(0.01);
            DisposeOutputs(ngRes.OutputData);
        }
        finally
        {
            if (File.Exists(modelPath)) File.Delete(modelPath);
        }
    }

    [Fact]
    public void ValidateParameters_MissingModelPath_ShouldReturnInvalid()
    {
        var sut = new ColorAnomalyOperator(Substitute.For<ILogger<ColorAnomalyOperator>>());
        var op = CreateOperator(string.Empty, 0.35);
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static Operator CreateOperator(string modelPath, double threshold)
    {
        var op = new Operator("color-anomaly", OperatorType.ColorAnomaly, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ModelPath", "ModelPath", "", "file", modelPath));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ScoreThreshold", "ScoreThreshold", "", "double", threshold));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinAbnormalAreaRatio", "MinAbnormalAreaRatio", "", "double", 0.005));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinDefectArea", "MinDefectArea", "", "int", 25));
        return op;
    }

    private static void DisposeOutputs(Dictionary<string, object> outputs)
    {
        foreach (var v in outputs.Values)
        {
            if (v is IDisposable d) d.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNaNThresholdAndCorruptAsset_ShouldFailClosed()
    {
        var op = CreateOperator("dummy.cvcolor.json", 0.35);
        var scoreParam = op.Parameters.Single(p => p.Name == "ScoreThreshold");
        op.Parameters.Remove(scoreParam);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ScoreThreshold", "ScoreThreshold", "", "double", "NaN"));
        using var img = new ImageWrapper(new Mat(16, 16, MatType.CV_8UC3, new Scalar(100, 120, 140)));
        var sut = new ColorAnomalyOperator(Substitute.For<ILogger<ColorAnomalyOperator>>());
        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = img });
        Assert.False(res.IsSuccess);
        Assert.Contains("ScoreThreshold", res.ErrorMessage);

        var corruptAsset = new ColorAnomalyModelAsset
        {
            FeatureDim = 6,
            PatchSize = 8,
            PatchStride = 4,
            MeanVector = new double[] { 50, 128, 128, 1, 1, 1 },
            InvCovariance = Enumerable.Repeat(double.NaN, 36).ToArray(),
            MeanDistance = 1.0,
            StdDistance = 0.5,
            P99Distance = 2.0
        };
        Assert.Throws<InvalidDataException>(() => ColorAnomalyCore.ValidateAsset(corruptAsset));
    }
}
