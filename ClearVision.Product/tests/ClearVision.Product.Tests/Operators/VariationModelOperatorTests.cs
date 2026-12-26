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
}
