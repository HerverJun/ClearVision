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
public sealed class VariationModelOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_ShouldAcceptNormalImageAndFlagInjectedDefect()
    {
        var sut = new VariationModelOperator(Substitute.For<ILogger<VariationModelOperator>>());
        var modelPath = Path.Combine(Path.GetTempPath(), $"cv-var-op-{Guid.NewGuid():N}.cvvar");

        try
        {
            const int w = 96;
            const int h = 96;
            var s1 = Enumerable.Repeat((byte)110, w * h).ToArray();
            var s2 = Enumerable.Repeat((byte)112, w * h).ToArray();
            var s3 = Enumerable.Repeat((byte)108, w * h).ToArray();
            var asset = VariationModelCore.BuildFromSamples(w, h, 1, [s1, s2, s3]);
            VariationModelCore.Save(modelPath, asset);

            var op = CreateOperator(modelPath);

            using var okMat = new Mat(h, w, MatType.CV_8UC1, Scalar.All(110));
            using var okWrapper = new ImageWrapper(okMat.Clone());
            var okRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(okWrapper));
            okRes.IsSuccess.Should().BeTrue(okRes.ErrorMessage);
            okRes.OutputData!["IsAnomaly"].Should().Be(false);
            okRes.OutputData["DefectCount"].Should().Be(0);
            DisposeOutputs(okRes.OutputData);

            using var ngMat = new Mat(h, w, MatType.CV_8UC1, Scalar.All(110));
            Cv2.Rectangle(ngMat, new Rect(28, 28, 24, 24), Scalar.All(240), -1);
            using var ngWrapper = new ImageWrapper(ngMat.Clone());
            var ngRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(ngWrapper));
            ngRes.IsSuccess.Should().BeTrue(ngRes.ErrorMessage);
            ngRes.OutputData!["IsAnomaly"].Should().Be(true);
            Convert.ToInt32(ngRes.OutputData["DefectCount"]).Should().BeGreaterThan(0);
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
        var sut = new VariationModelOperator(Substitute.For<ILogger<VariationModelOperator>>());
        var op = CreateOperator(string.Empty);
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static Operator CreateOperator(string modelPath)
    {
        var op = new Operator("variation", OperatorType.VariationModel, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ModelPath", "ModelPath", "", "file", modelPath));
        op.AddParameter(new Parameter(Guid.NewGuid(), "AbsThreshold", "AbsThreshold", "", "double", 15.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "VarThreshold", "VarThreshold", "", "double", 3.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ScoreThreshold", "ScoreThreshold", "", "double", 0.35));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinDefectArea", "MinDefectArea", "", "int", 20));
        op.AddParameter(new Parameter(Guid.NewGuid(), "EnablePhaseAlignment", "EnablePhaseAlignment", "", "bool", false));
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
    public async Task ExecuteAsync_WithNaNThresholdOrCorruptAssetOrLowAbsThreshold_ShouldGuardAndHonorHalconTolerance()
    {
        // 1. HALCON max(AbsThreshold, VarThreshold * std): zero-std pixel with AbsThreshold=2.0, VarThreshold=5.0 must trigger on diff=4.0
        var mean = new float[] { 100f, 100f, 100f, 100f };
        var std = new float[] { 0f, 0f, 0f, 0f };
        var pixels = new byte[] { 104, 100, 100, 100 };
        var analysis = VariationModelCore.AnalyzeRawPixels(pixels, mean, std, 2, 2, 1, absThreshold: 2.0, varThreshold: 5.0);
        Assert.Equal(1, analysis.ExceededPixelCount);

        // 2. NaN ScoreThreshold must fail closed in ExecuteAsync (not silently clamp to NaN -> IsAnomaly=false)
        var op = CreateOperator("dummy.cvvar");
        var scoreParam = op.Parameters.Single(p => p.Name == "ScoreThreshold");
        op.Parameters.Remove(scoreParam);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ScoreThreshold", "ScoreThreshold", "", "double", "NaN"));
        using var img = new ImageWrapper(new Mat(16, 16, MatType.CV_8UC1, Scalar.All(100)));
        var sut = new VariationModelOperator(Substitute.For<ILogger<VariationModelOperator>>());
        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = img });
        Assert.False(res.IsSuccess);
        Assert.Contains("ScoreThreshold", res.ErrorMessage);

        // 3. Corrupt asset with NaN / negative std must throw InvalidDataException
        var corrupt = new VariationModelAsset
        {
            Width = 2,
            Height = 2,
            Channels = 1,
            MeanPixels = new float[] { 10f, 10f, 10f, 10f },
            StdPixels = new float[] { 1f, -0.5f, 1f, 1f }
        };
        Assert.Throws<InvalidDataException>(() =>
            VariationModelCore.AnalyzeRawPixels(new byte[4], corrupt, 15.0, 3.0));
    }
}
