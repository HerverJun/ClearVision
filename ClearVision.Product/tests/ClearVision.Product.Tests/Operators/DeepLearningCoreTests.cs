using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class DeepLearningCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldHaveVersion120_ContractProvider_AndUniqueParameterRules()
    {
        var type = typeof(DeepLearningOperator);

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(DeepLearningImageContractProvider));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        rules.Should().HaveCount(27);
        rules.Select(r => r.Parameter)
            .Should().OnlyHaveUniqueItems();

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(d => d.DependencyType)
            .ToList();
        deps.Should().Contain(typeof(DeepLearningCore));
        deps.Should().Contain(typeof(DeepLearningImageContractProvider));
        deps.Should().Contain(typeof(ImageContractVariantFactory));
        deps.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28Variants_WithZeroUnknown()
    {
        var provider = new DeepLearningImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.DeepLearning, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var admitted = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        admitted.Should().HaveCount(15); // 5 depths * 3 channels (1,3,4)
        admitted.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        var rejected2Ch = contract.Variants.Where(v => v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S")).ToList();
        rejected2Ch.Should().HaveCount(5);
        rejected2Ch.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var rejectedDepths = contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_32S").ToList();
        rejectedDepths.Should().HaveCount(8);
        rejectedDepths.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseInsensitively_AndPreserveUnknownKeys()
    {
        var sentinel = new object();
        var extra = new object();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = sentinel,
            ["CustomExtra"] = extra
        };

        var ok = DeepLearningCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Image").WhoseValue.Should().BeSameAs(sentinel);
        inputs.Should().NotContainKey("image");
        inputs.Should().ContainKey("CustomExtra").WhoseValue.Should().BeSameAs(extra);
    }

    [Fact]
    public void TryNormalizeInputPorts_WithDuplicateCaseKeys_ShouldReject()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        var ok = DeepLearningCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Image");
    }

    [Theory]
    [InlineData(640, 480, true)]
    [InlineData(32768, 32768, true)]
    [InlineData(32769, 100, false)]
    [InlineData(100, 32769, false)]
    [InlineData(0, 100, false)]
    [InlineData(-1, 100, false)]
    public void TryValidateImageDimensions_ShouldEnforceMax32768(int w, int h, bool expected)
    {
        var ok = DeepLearningCore.TryValidateImageDimensions(w, h, out var error);
        ok.Should().Be(expected, error);
    }

    [Theory]
    [InlineData("0.5", true, 0.5)]
    [InlineData("1,000.5", false, 0.0)]
    [InlineData("NaN", false, 0.0)]
    [InlineData("Infinity", false, 0.0)]
    [InlineData("-Infinity", false, 0.0)]
    [InlineData("   ", false, 0.0)]
    public void TryReadStrictDoubleParam_ShouldRejectNonFiniteThousandsAndBlank(string raw, bool expectedOk, double expectedVal)
    {
        var op = CreateOperatorWithParam("Confidence", raw, "double");
        var ok = DeepLearningCore.TryReadStrictDoubleParam(op, "Confidence", 0.5, out var value);

        ok.Should().Be(expectedOk);
        if (expectedOk)
        {
            value.Should().BeApproximately(expectedVal, 1e-12);
        }
    }

    [Theory]
    [InlineData("true", true, true)]
    [InlineData("false", true, false)]
    [InlineData("   ", false, false)]
    [InlineData("yes", false, false)]
    public void TryReadStrictBoolParam_ShouldRejectBlankAndInvalid(string raw, bool expectedOk, bool expectedVal)
    {
        var op = CreateOperatorWithParam("UseGpu", raw, "bool");
        var ok = DeepLearningCore.TryReadStrictBoolParam(op, "UseGpu", true, out var value);

        ok.Should().Be(expectedOk);
        if (expectedOk)
        {
            value.Should().Be(expectedVal);
        }
    }

    [Fact]
    public void TryReadStrictBoolParam_ShouldAcceptJsonElementBoolean()
    {
        using var doc = JsonDocument.Parse("false");
        var op = CreateOperatorWithParam("UseGpu", doc.RootElement.Clone(), "bool");

        var ok = DeepLearningCore.TryReadStrictBoolParam(op, "UseGpu", true, out var value);

        ok.Should().BeTrue();
        value.Should().BeFalse();
    }

    [Theory]
    [InlineData("0.485,0.456,0.406", true)]
    [InlineData("0, 0, 0", true)]
    [InlineData("1,2", false)]
    [InlineData("1,NaN,3", false)]
    [InlineData("1,Infinity,3", false)]
    [InlineData("   ", false)]
    public void TryParseFloatTriplet_ShouldValidateStrictly(string raw, bool expected)
    {
        DeepLearningCore.TryParseFloatTriplet(raw, out var values).Should().Be(expected);
        if (expected)
        {
            values.Should().HaveCount(3);
        }
    }

    [Theory]
    [InlineData("224", true, 224, 224)]
    [InlineData("320,240", true, 320, 240)]
    [InlineData("0,240", false, 0, 0)]
    [InlineData("-10", false, 0, 0)]
    [InlineData("1,2,3", false, 0, 0)]
    [InlineData("   ", false, 0, 0)]
    public void TryParseImageSize_ShouldValidateStrictly(string raw, bool expected, int expectedW, int expectedH)
    {
        DeepLearningCore.TryParseImageSize(raw, out var w, out var h).Should().Be(expected);
        if (expected)
        {
            w.Should().Be(expectedW);
            h.Should().Be(expectedH);
        }
    }

    [Fact]
    public void ParseClassNames_ShouldSupportJsonAndCommaSeparated()
    {
        DeepLearningCore.ParseClassNames("[\"a\",\"b\",\"c\"]").Should().Equal("a", "b", "c");
        DeepLearningCore.ParseClassNames("cat, dog, bird").Should().Equal("cat", "dog", "bird");
        DeepLearningCore.ParseClassNames("").Should().BeEmpty();
    }

    [Fact]
    public void Softmax_AndSigmoid_ShouldBeNumericallyStable()
    {
        var probs = DeepLearningCore.Softmax([1000f, 1001f, 1002f]);
        probs.Sum().Should().BeApproximately(1.0, 1e-12);
        probs[2].Should().BeGreaterThan(probs[1]);
        probs[1].Should().BeGreaterThan(probs[0]);

        DeepLearningCore.Sigmoid(0.0).Should().BeApproximately(0.5, 1e-12);
        DeepLearningCore.Sigmoid(1000.0).Should().Be(1.0);
        DeepLearningCore.Sigmoid(-1000.0).Should().Be(0.0);
    }

    [Fact]
    public void CalculateIoU_AndApplyNmsIndices_ShouldSuppressOverlappingSameClass()
    {
        var a = DeepLearningCore.ToNmsBox(new DeepLearningDetectionBox(0, 0, 10, 10, 0.9f, 0));
        var b = DeepLearningCore.ToNmsBox(new DeepLearningDetectionBox(5, 0, 10, 10, 0.8f, 0));
        DeepLearningCore.CalculateIoU(a, b).Should().BeApproximately(50f / 150f, 1e-5f);

        var boxes = new[]
        {
            new DeepLearningDetectionBox(10, 10, 40, 40, 0.95f, 0),
            new DeepLearningDetectionBox(12, 12, 40, 40, 0.85f, 0),
            new DeepLearningDetectionBox(12, 12, 40, 40, 0.80f, 1)
        };

        var (kept, comparisons) = DeepLearningCore.ApplyNmsIndices(boxes, 0.45f);
        kept.Should().BeEquivalentTo([0, 2]);
        comparisons.Should().BeGreaterThan(0);
    }

    [Fact]
    public void BisectLineSegment_ShouldBoundEverySpan()
    {
        var segments = DeepLearningCore.BisectLineSegment(0, 0, 40000, 0, maxSpan: 10000).ToList();
        segments.Should().NotBeEmpty();
        segments.Should().OnlyContain(s =>
            Math.Abs((long)s.X2 - s.X1) <= 10000 &&
            Math.Abs((long)s.Y2 - s.Y1) <= 10000);
    }

    [Fact]
    public void ValidateTaskParameters_ShouldRejectInvalidClassificationMeanStd()
    {
        var op = new Operator("dl", OperatorType.DeepLearning, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Mean", "Mean", string.Empty, "string", "0,NaN,0"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Std", "Std", string.Empty, "string", "1,1,1"));

        var result = DeepLearningCore.ValidateTaskParameters(op, DeepLearningTaskType.ImageClassification);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryReadStrictParams_WhenInvalidText_ShouldPreserveDefaultValues()
    {
        var op = new Operator("dl-invalid", OperatorType.DeepLearning, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MaxClassMasks", "MaxClassMasks", string.Empty, "string", "abc"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ScaleToUnitRange", "ScaleToUnitRange", string.Empty, "string", "not-a-bool"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Confidence", "Confidence", string.Empty, "string", "NaN"));

        DeepLearningCore.TryReadStrictIntParam(op, "MaxClassMasks", 32, out var maxMasks).Should().BeFalse();
        maxMasks.Should().Be(32);

        DeepLearningCore.TryReadStrictBoolParam(op, "ScaleToUnitRange", true, out var scaleToUnit).Should().BeFalse();
        scaleToUnit.Should().BeTrue();

        DeepLearningCore.TryReadStrictDoubleParam(op, "Confidence", 0.5, out var confidence).Should().BeFalse();
        confidence.Should().Be(0.5);
    }

    [Fact]
    public void ApplyNmsIndices_WithOversizedBoxes_ShouldFallbackWithoutOverflowOrHang()
    {
        var boxes = new[]
        {
            new DeepLearningDetectionBox(0, 0, 20, 20, 0.90f, 0),
            new DeepLearningDetectionBox(0, 0, 100_000, 100_000, 0.99f, 0),
            new DeepLearningDetectionBox(100, 100, 100_000, 100_000, 0.85f, 0),
            new DeepLearningDetectionBox(200_000, 200_000, 20, 20, 0.80f, 0)
        };

        var (kept, comparisons) = DeepLearningCore.ApplyNmsIndices(boxes, 0.45f);
        kept.Should().BeEquivalentTo([0, 1, 3]);
        comparisons.Should().BeGreaterThan(0);
    }

    private static Operator CreateOperatorWithParam(string name, object value, string dataType)
    {
        var op = new Operator("dl-test", OperatorType.DeepLearning, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, value));
        return op;
    }
}
