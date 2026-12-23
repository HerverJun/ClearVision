using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class AnomalyDetectionCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_NullDictionary_ShouldSucceed()
    {
        AnomalyDetectionCore.TryNormalizeInputPorts(null, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryNormalizeInputPorts_LowercasePorts_ShouldNormalizeInPlaceAndPreserveExtensions()
    {
        var imageSentinel = new object();
        var normalImagesSentinel = new object();
        var extSentinel = new object();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = imageSentinel,
            ["normalimages"] = normalImagesSentinel,
            ["__cv_framework_ext"] = extSentinel
        };

        AnomalyDetectionCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey(AnomalyDetectionCore.ImagePortName);
        inputs.Should().ContainKey(AnomalyDetectionCore.NormalImagesPortName);
        inputs.Should().ContainKey("__cv_framework_ext");
        inputs.Keys.Should().NotContain("image");
        inputs.Keys.Should().NotContain("normalimages");
        inputs[AnomalyDetectionCore.ImagePortName].Should().BeSameAs(imageSentinel);
        inputs[AnomalyDetectionCore.NormalImagesPortName].Should().BeSameAs(normalImagesSentinel);
        inputs["__cv_framework_ext"].Should().BeSameAs(extSentinel);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseConflict_ShouldFailForImage()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        AnomalyDetectionCore.TryNormalizeInputPorts(inputs, out var error).Should().BeFalse();
        error.Should().Contain("Image");
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseConflict_ShouldFailForNormalImages()
    {
        var inputs = new Dictionary<string, object>
        {
            ["NormalImages"] = new object(),
            ["normalImages"] = new object()
        };

        AnomalyDetectionCore.TryNormalizeInputPorts(inputs, out var error).Should().BeFalse();
        error.Should().Contain("NormalImages");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void TryValidateThreshold_InvalidValues_ShouldFail(double threshold)
    {
        AnomalyDetectionCore.TryValidateThreshold(threshold, out _, out var error).Should().BeFalse();
        error.Should().Contain("Threshold");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.35)]
    [InlineData(1.0)]
    public void TryValidateThreshold_ValidValues_ShouldSucceed(double threshold)
    {
        AnomalyDetectionCore.TryValidateThreshold(threshold, out var validated, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        validated.Should().Be(threshold);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.0)]
    [InlineData(0.005)]
    [InlineData(1.05)]
    public void TryValidateCoresetRatio_InvalidValues_ShouldFail(double ratio)
    {
        AnomalyDetectionCore.TryValidateCoresetRatio(ratio, out _, out var error).Should().BeFalse();
        error.Should().Contain("CoresetRatio");
    }

    [Theory]
    [InlineData(3, 16)]
    [InlineData(257, 16)]
    [InlineData(32, 0)]
    [InlineData(32, 257)]
    public void TryValidatePatchGeometry_OutOfRange_ShouldFail(int patchSize, int patchStride)
    {
        AnomalyDetectionCore.TryValidatePatchGeometry(patchSize, patchStride, out var error).Should().BeFalse();
        error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void TryValidateScalarParameters_ValidDefaults_ShouldSucceed()
    {
        AnomalyDetectionCore.TryValidateScalarParameters(
            AnomalyDetectionCore.ModeInference,
            AnomalyDetectionCore.CandidateProfileDefault,
            AnomalyDetectionCore.CandidateFallbackUseDefault,
            AnomalyDetectionCore.BackboneSimplePatchCore,
            AnomalyDetectionCore.FeatureExtractorLabGradientStats,
            patchSize: 32,
            patchStride: 16,
            coresetRatio: 0.2,
            threshold: 0.35,
            out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryValidateScalarParameters_UnsupportedModeOrProfileOrBackboneOrExtractor_ShouldFail()
    {
        AnomalyDetectionCore.TryValidateScalarParameters("invalid", "default", "UseDefault", "simple_patchcore", "lab_gradient_stats", 32, 16, 0.2, 0.35, out _)
            .Should().BeFalse();
        AnomalyDetectionCore.TryValidateScalarParameters("train", "unsupported", "UseDefault", "simple_patchcore", "lab_gradient_stats", 32, 16, 0.2, 0.35, out _)
            .Should().BeFalse();
        AnomalyDetectionCore.TryValidateScalarParameters("train", "default", "UnknownFallback", "simple_patchcore", "lab_gradient_stats", 32, 16, 0.2, 0.35, out _)
            .Should().BeFalse();
        AnomalyDetectionCore.TryValidateScalarParameters("train", "default", "UseDefault", "vit_huge", "lab_gradient_stats", 32, 16, 0.2, 0.35, out _)
            .Should().BeFalse();
        AnomalyDetectionCore.TryValidateScalarParameters("train", "default", "UseDefault", "simple_patchcore", "clip_embedding", 32, 16, 0.2, 0.35, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void ComputePatchRegions_NonPositiveDimensions_ShouldReturnEmpty()
    {
        AnomalyDetectionCore.ComputePatchRegions(0, 64, 16, 8).Should().BeEmpty();
        AnomalyDetectionCore.ComputePatchRegions(64, 0, 16, 8).Should().BeEmpty();
        AnomalyDetectionCore.ComputePatchRegions(64, 64, 0, 8).Should().BeEmpty();
    }

    [Fact]
    public void ComputePatchRegions_ImageSmallerThanPatch_ShouldClampToShortSideSquare()
    {
        var regions = AnomalyDetectionCore.ComputePatchRegions(imageWidth: 10, imageHeight: 20, requestedPatchSize: 32, requestedStride: 8);
        regions.Should().NotBeEmpty();
        regions.Should().OnlyContain(r => r.Width == 10 && r.Height == 10);
        regions[^1].Y.Should().Be(10);
    }

    [Fact]
    public void EnumeratePatchPositions_NonDivisibleLength_ShouldCoverTrailingBoundary()
    {
        var positions = AnomalyDetectionCore.EnumeratePatchPositions(length: 50, patchSize: 16, stride: 12);
        positions.Should().Equal(0, 12, 24, 34);
    }

    [Fact]
    public void NormalizeL2InPlace_StandardVector_ShouldProduceUnitNorm()
    {
        var vec = new float[] { 3f, 4f };
        AnomalyDetectionCore.NormalizeL2InPlace(vec).Should().BeTrue();
        vec[0].Should().BeApproximately(0.6f, 1e-6f);
        vec[1].Should().BeApproximately(0.8f, 1e-6f);
    }

    [Fact]
    public void NormalizeL2InPlace_ZeroOrNonFiniteVector_ShouldReturnFalseWithoutNaN()
    {
        var zero = new float[] { 0f, 0f, 0f };
        AnomalyDetectionCore.NormalizeL2InPlace(zero).Should().BeFalse();
        zero.Should().OnlyContain(v => float.IsFinite(v) && v == 0f);

        var withNaN = new float[] { 1f, float.NaN, 2f };
        AnomalyDetectionCore.NormalizeL2InPlace(withNaN).Should().BeFalse();

        var withInf = new float[] { 1f, float.PositiveInfinity };
        AnomalyDetectionCore.NormalizeL2InPlace(withInf).Should().BeFalse();
    }

    [Fact]
    public void NormalizeL2InPlace_LargeFiniteValues_ShouldNotOverflowToNaN()
    {
        var large = new float[] { 1e20f, 1e20f };
        AnomalyDetectionCore.NormalizeL2InPlace(large).Should().BeTrue();
        large[0].Should().BeApproximately(0.70710677f, 1e-5f);
        large[1].Should().BeApproximately(0.70710677f, 1e-5f);
    }

    [Fact]
    public void NormalizeDistance_ZeroVarianceAndNonFinite_ShouldReturnFiniteUnitRange()
    {
        AnomalyDetectionCore.NormalizeDistance(0d, 0d, 0d).Should().Be(0f);
        AnomalyDetectionCore.NormalizeDistance(double.NaN, 0d, 0d).Should().Be(1f);
        AnomalyDetectionCore.NormalizeDistance(double.PositiveInfinity, 0.1, 0.05).Should().Be(1f);
        AnomalyDetectionCore.NormalizeDistance(double.NegativeInfinity, 0.1, 0.05).Should().Be(0f);
        AnomalyDetectionCore.NormalizeDistance(0.5, double.NaN, double.NaN).Should().Be(1f);
        AnomalyDetectionCore.NormalizeDistance(0.05, 0.1, 0.05).Should().Be(0f);

        var mid = AnomalyDetectionCore.NormalizeDistance(0.225, 0.1, 0.05);
        mid.Should().BeApproximately(0.5f, 1e-5f);
    }

    [Fact]
    public void ComputeNearestDistance_WithNonFiniteCandidates_ShouldSkipCorruptedEntries()
    {
        var bank = new List<float[]>
        {
            new[] { float.NaN, 0f },
            new[] { 1f, 0f },
            new[] { 3f, 4f }
        };

        var dist = AnomalyDetectionCore.ComputeNearestDistance(new[] { 0f, 0f }, bank);
        dist.Should().BeApproximately(1d, 1e-6);

        var nanQueryDist = AnomalyDetectionCore.ComputeNearestDistance(new[] { float.NaN, 0f }, bank);
        double.IsPositiveInfinity(nanQueryDist).Should().BeTrue();
    }

    [Fact]
    public void ComputeDistanceStats_WithZeroVarianceAndNonFinite_ShouldBeSafe()
    {
        var stats = AnomalyDetectionCore.ComputeDistanceStats([0.2, 0.2, double.NaN, double.PositiveInfinity, -1.0]);
        stats.Mean.Should().BeApproximately(0.2, 1e-9);
        stats.Std.Should().BeApproximately(0d, 1e-9);
    }

    [Fact]
    public void SelectCoresetIndices_WithNaNRatioOrNaNFeatures_ShouldSelectValidIndices()
    {
        var features = new List<float[]>
        {
            new[] { 0f, 0f },
            new[] { float.NaN, 0f },
            new[] { 10f, 0f },
            new[] { 0f, 10f }
        };

        var indices = AnomalyDetectionCore.SelectCoresetIndices(features, ratio: 0.5);
        indices.Should().HaveCount(2);
        indices.Should().OnlyHaveUniqueItems();
        indices.Should().NotContain(1);

        var nanRatioIndices = AnomalyDetectionCore.SelectCoresetIndices(features, ratio: double.NaN);
        nanRatioIndices.Should().NotBeEmpty();

        var fullRatioIndices = AnomalyDetectionCore.SelectCoresetIndices(features, ratio: 1.0);
        fullRatioIndices.Should().Equal(0, 2, 3);

        var allNonFinite = new List<float[]>
        {
            new[] { float.NaN, 0f },
            new[] { float.PositiveInfinity, 1f }
        };
        Action selectAllBad = () => AnomalyDetectionCore.SelectCoresetIndices(allNonFinite, ratio: 0.5);
        selectAllBad.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void StrictScalarReaders_ShouldRejectMalformedStringsFractionalIntsBooleansAndCommaDecimals()
    {
        var op = new Operator("anomaly_strict", OperatorType.AnomalyDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "double", "abc"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "CoresetRatio", "CoresetRatio", string.Empty, "double", "0,5"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "PatchSize", "PatchSize", string.Empty, "int", 16.8));
        op.AddParameter(new Parameter(Guid.NewGuid(), "PatchStride", "PatchStride", string.Empty, "int", true));

        AnomalyDetectionCore.TryReadStrictDoubleParam(op, "Threshold", 0.35, out _, out var err1).Should().BeFalse();
        err1.Should().Contain("Threshold");
        AnomalyDetectionCore.TryReadStrictDoubleParam(op, "CoresetRatio", 0.2, out _, out _).Should().BeFalse();
        AnomalyDetectionCore.TryReadStrictIntParam(op, "PatchSize", 32, out _, out _).Should().BeFalse();
        AnomalyDetectionCore.TryReadStrictIntParam(op, "PatchStride", 16, out _, out _).Should().BeFalse();

        var opNan = new Operator("anomaly_nan", OperatorType.AnomalyDetection, 0, 0);
        opNan.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "double", "NaN"));
        AnomalyDetectionCore.TryReadStrictDoubleParam(opNan, "Threshold", 0.35, out var parsedNan, out _).Should().BeTrue();
        double.IsNaN(parsedNan).Should().BeTrue();
        AnomalyDetectionCore.TryValidateThreshold(parsedNan, out _, out var nanErr).Should().BeFalse();
        nanErr.Should().Contain("Threshold");
    }

    [Fact]
    public void ClampThreshold_And_IsScoreAnomaly_ShouldHandleEdgeValues()
    {
        AnomalyDetectionCore.ClampThreshold(double.NaN).Should().Be(1f);
        AnomalyDetectionCore.ClampThreshold(double.NegativeInfinity).Should().Be(0f);
        AnomalyDetectionCore.ClampThreshold(double.PositiveInfinity).Should().Be(1f);
        AnomalyDetectionCore.ClampThreshold(0.4).Should().BeApproximately(0.4f, 1e-6f);

        AnomalyDetectionCore.IsScoreAnomaly(float.NaN, 0.5f).Should().BeTrue();
        AnomalyDetectionCore.IsScoreAnomaly(0.5f, 0.5f).Should().BeTrue();
        AnomalyDetectionCore.IsScoreAnomaly(0.49f, 0.5f).Should().BeFalse();
    }

    [Fact]
    public void IsMvtecLiteV2Compatible_ShouldMatchExactSpec()
    {
        AnomalyDetectionCore.IsMvtecLiteV2Compatible(16, 8, "simple_patchcore", "lab_gradient_stats", out var reason)
            .Should().BeTrue();
        reason.Should().BeEmpty();

        AnomalyDetectionCore.IsMvtecLiteV2Compatible(24, 8, "simple_patchcore", "lab_gradient_stats", out reason)
            .Should().BeFalse();
        reason.Should().Contain("patch size");
    }
}
