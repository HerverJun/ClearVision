using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class SemanticSegmentationCoreTests
{
    [Fact]
    public void OperatorMeta_Version_ShouldBe110()
    {
        var meta = typeof(SemanticSegmentationOperator).GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28VariantsWithZeroUnknown()
    {
        var provider = new SemanticSegmentationImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.SemanticSegmentation,
            [SemanticSegmentationCore.ImagePortName],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(15);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants.Where(v => v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S"))
            .Should().HaveCount(5)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_32S")
            .Should().HaveCount(8)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCasePreserveUnknownAndRejectDuplicates()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "img-value",
            ["CustomExtra"] = 123
        };

        SemanticSegmentationCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
        inputs["Image"].Should().Be("img-value");
        inputs["CustomExtra"].Should().Be(123);

        var duplicateInputs = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };

        SemanticSegmentationCore.TryNormalizeInputPorts(duplicateInputs, out var dupError).Should().BeFalse();
        dupError.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryNormalizeInputPorts_WithNullDictionary_ShouldSucceed()
    {
        SemanticSegmentationCore.TryNormalizeInputPorts(null, out var error).Should().BeTrue(error);
    }

    [Theory]
    [InlineData("512,512", 512, 512)]
    [InlineData("256x128", 256, 128)]
    [InlineData("320X240", 320, 240)]
    [InlineData("128", 128, 128)]
    [InlineData(" 64 , 32 ", 64, 32)]
    public void TryParseSize_WithValidFormats_ShouldSucceed(string raw, int expectedWidth, int expectedHeight)
    {
        SemanticSegmentationCore.TryParseSize(raw, out var w, out var h).Should().BeTrue();
        w.Should().Be(expectedWidth);
        h.Should().Be(expectedHeight);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad-size")]
    [InlineData("0,128")]
    [InlineData("-1,128")]
    [InlineData("1,000,100")]
    [InlineData("32769,64")]
    [InlineData("64,64,64")]
    public void TryParseSize_WithInvalidFormats_ShouldFail(string raw)
    {
        SemanticSegmentationCore.TryParseSize(raw, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("0.485,0.456,0.406", 0.485f, 0.456f, 0.406f)]
    [InlineData("1, 2, 3", 1f, 2f, 3f)]
    [InlineData("0,-0.5,1.25", 0f, -0.5f, 1.25f)]
    public void TryParseFloatTriplet_WithValidValues_ShouldSucceed(string raw, float e0, float e1, float e2)
    {
        SemanticSegmentationCore.TryParseFloatTriplet(raw, out var values).Should().BeTrue();
        values.Should().HaveCount(3);
        values[0].Should().BeApproximately(e0, 1e-6f);
        values[1].Should().BeApproximately(e1, 1e-6f);
        values[2].Should().BeApproximately(e2, 1e-6f);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0,0")]
    [InlineData("0,0,0,0")]
    [InlineData("NaN,0,0")]
    [InlineData("Infinity,0,0")]
    [InlineData("-Infinity,0,0")]
    [InlineData("1 000,2,3")]
    [InlineData("1_000,2,3")]
    [InlineData("1,abc,2")]
    public void TryParseFloatTriplet_WithInvalidValues_ShouldFail(string raw)
    {
        SemanticSegmentationCore.TryParseFloatTriplet(raw, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseParameters_WithDefaults_ShouldSucceed()
    {
        var op = new Operator("seg", OperatorType.SemanticSegmentation, 0, 0);
        SemanticSegmentationCore.TryParseParameters(op, out var p, out var error).Should().BeTrue(error);
        p.RawInputSize.Should().Be("512,512");
        p.NumClasses.Should().Be(21);
        p.MaxClassMasks.Should().Be(32);
        p.ExecutionProvider.Should().Be("cpu");
        p.ScaleToUnitRange.Should().BeTrue();
        p.ChannelOrder.Should().Be(SegmentationChannelOrder.RGB);
        p.Mean.Should().Equal(0f, 0f, 0f);
        p.Std.Should().Equal(1f, 1f, 1f);
    }

    [Theory]
    [InlineData("Mean", "NaN,0,0")]
    [InlineData("Mean", "Infinity,0,0")]
    [InlineData("Std", "0,1,1")]
    [InlineData("Std", "-1,1,1")]
    [InlineData("Std", "1,NaN,1")]
    [InlineData("InputSize", "bad-size")]
    [InlineData("ExecutionProvider", "metal")]
    [InlineData("ExecutionProvider", "   ")]
    [InlineData("ChannelOrder", "RGBA")]
    [InlineData("ScaleToUnitRange", "   ")]
    [InlineData("ScaleToUnitRange", "maybe")]
    [InlineData("NumClasses", "1")]
    [InlineData("NumClasses", "5000")]
    [InlineData("MaxClassMasks", "-1")]
    [InlineData("MaxClassMasks", "5000")]
    [InlineData("ClassNames", "[invalid-json")]
    public void TryParseParameters_WithInvalidParam_ShouldFail(string paramName, string paramValue)
    {
        var op = new Operator("seg", OperatorType.SemanticSegmentation, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, paramValue, "string"));

        SemanticSegmentationCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseClassNames_ShouldSupportJsonCommaExpansionAndTruncation()
    {
        SemanticSegmentationCore.TryParseClassNames("[\"bg\",\"fg\"]", 4, out var expanded, out var e1).Should().BeTrue(e1);
        expanded.Should().Equal("bg", "fg", "class_2", "class_3");

        SemanticSegmentationCore.TryParseClassNames("a, b, c, d", 2, out var truncated, out var e2).Should().BeTrue(e2);
        truncated.Should().Equal("a", "b");

        SemanticSegmentationCore.TryParseClassNames("", 3, out var fallback, out var e3).Should().BeTrue(e3);
        fallback.Should().Equal("class_0", "class_1", "class_2");
    }

    [Fact]
    public void TryDecodeArgMax_Nchw_ShouldDecodeClassesStatsAndTruncateMasks()
    {
        // Shape [1, 3, 2, 2]
        // pixel (0,0) -> class 0
        // pixel (0,1) -> class 1
        // pixel (1,0) -> class 2
        // pixel (1,1) -> class 0
        float[] nchw =
        [
            // class 0
            10f, 0f, 0f, 9f,
            // class 1
            0f, 8f, 0f, 0f,
            // class 2
            0f, 0f, 7f, 0f
        ];

        var names = new[] { "red", "green", "blue" };
        SemanticSegmentationCore.TryDecodeArgMax(nchw, [1, 3, 2, 2], 3, names, maxClassMasks: 2, out var decoded, out var error)
            .Should().BeTrue(error);

        decoded.Width.Should().Be(2);
        decoded.Height.Should().Be(2);
        decoded.ClassIds.Should().Equal(0, 1, 2, 0);
        decoded.PresentClasses.Should().HaveCount(3);
        decoded.PresentClasses[0].Should().Be(new SegmentationClassStat(0, "red", 2, 0.5));
        decoded.PresentClasses[1].Should().Be(new SegmentationClassStat(1, "green", 1, 0.25));
        decoded.PresentClasses[2].Should().Be(new SegmentationClassStat(2, "blue", 1, 0.25));
        decoded.SelectedMaskClassIds.Should().Equal(0, 1);
        decoded.OmittedClassMaskCount.Should().Be(1);
    }

    [Fact]
    public void TryDecodeArgMax_Nhwc_ShouldDecodeCorrectly()
    {
        // Shape [1, 2, 2, 3]
        float[] nhwc =
        [
            1f, 5f, 0f, // (0,0) -> 1
            9f, 1f, 0f, // (0,1) -> 0
            0f, 1f, 8f, // (1,0) -> 2
            0f, 7f, 1f  // (1,1) -> 1
        ];

        var names = new[] { "c0", "c1", "c2" };
        SemanticSegmentationCore.TryDecodeArgMax(nhwc, [1, 2, 2, 3], 3, names, maxClassMasks: 3, out var decoded, out var error)
            .Should().BeTrue(error);

        decoded.ClassIds.Should().Equal(1, 0, 2, 1);
        decoded.SelectedMaskClassIds.Should().Equal(1, 0, 2); // sorted by PixelCount desc, ClassId asc
        decoded.OmittedClassMaskCount.Should().Be(0);
    }

    [Fact]
    public void TryDecodeArgMax_3DClassMap_ShouldDecodeCorrectly()
    {
        float[] map3d = [0f, 2f, 1f, 2f];
        var names = new[] { "bg", "obj", "defect" };
        SemanticSegmentationCore.TryDecodeArgMax(map3d, [1, 2, 2], 3, names, maxClassMasks: 1, out var decoded, out var error)
            .Should().BeTrue(error);

        decoded.ClassIds.Should().Equal(0, 2, 1, 2);
        decoded.SelectedMaskClassIds.Should().Equal(2);
        decoded.OmittedClassMaskCount.Should().Be(2);
    }

    [Fact]
    public void GetPaletteColor_ShouldBeDeterministic()
    {
        var c0a = SemanticSegmentationCore.GetPaletteColor(0, 3);
        var c0b = SemanticSegmentationCore.GetPaletteColor(0, 3);
        var c1 = SemanticSegmentationCore.GetPaletteColor(1, 3);
        c0a.Should().Be(c0b);
        c0a.Should().NotBe(c1);
    }

    [Theory]
    [InlineData(0, 10, false)]
    [InlineData(10, 0, false)]
    [InlineData(32769, 10, false)]
    [InlineData(10, 32769, false)]
    [InlineData(32768, 32768, true)]
    public void ValidateInputDimensions_ShouldEnforceLimit(int w, int h, bool expected)
    {
        SemanticSegmentationCore.ValidateInputDimensions(w, h, out _).Should().Be(expected);
    }

    [Fact]
    public void ComputeFloatNormalizationPlan_Constant128InByteDomain_ShouldScaleBy255InsteadOfIdentity()
    {
        var plan = SemanticSegmentationCore.ComputeFloatNormalizationPlan(128.0, 128.0, scaleToUnitRange: true);

        plan.UseConstantFill.Should().BeFalse();
        plan.Scale.Should().BeApproximately(1.0 / 255.0, 1e-12);
        plan.Shift.Should().Be(0.0);
        ((float)(128.0 * plan.Scale + plan.Shift)).Should().BeApproximately(128f / 255f, 1e-6f);
    }

    [Theory]
    [InlineData(0.5, 0.5, false, 0f, 1.0, 0.0)]
    [InlineData(1000.0, 1000.0, false, 0f, 1.0 / 65535.0, 0.0)]
    [InlineData(-50.0, -50.0, true, 0.0f, 0.0, 0.0)]
    [InlineData(100000.0, 100000.0, true, 1.0f, 0.0, 0.0)]
    public void ComputeFloatNormalizationPlan_ConstantFloatDomains_ShouldPreserveUnitScalingContract(
        double minVal,
        double maxVal,
        bool expectedConstantFill,
        float expectedConstant,
        double expectedScale,
        double expectedShift)
    {
        var plan = SemanticSegmentationCore.ComputeFloatNormalizationPlan(minVal, maxVal, scaleToUnitRange: true);

        plan.UseConstantFill.Should().Be(expectedConstantFill);
        plan.ConstantFillValue.Should().Be(expectedConstant);
        plan.Scale.Should().BeApproximately(expectedScale, 1e-12);
        plan.Shift.Should().BeApproximately(expectedShift, 1e-12);
    }

    [Fact]
    public void ComputeFloatNormalizationPlan_WithSubnormalNegativeSpan_ShouldFallbackToFiniteConstantFill()
    {
        var plan = SemanticSegmentationCore.ComputeFloatNormalizationPlan(-1e-320, 0.0, scaleToUnitRange: true);

        plan.UseConstantFill.Should().BeTrue();
        float.IsFinite(plan.ConstantFillValue).Should().BeTrue();
        double.IsFinite(plan.Scale).Should().BeTrue();
        double.IsFinite(plan.Shift).Should().BeTrue();
    }

    [Fact]
    public void TryDecodeArgMax_WithNonFiniteLogitsOrClassMap_ShouldFailClosed()
    {
        var names = new[] { "bg", "fg" };

        float[] nanNchw = [1f, float.NaN, 0f, 1f, 0f, 1f, 1f, 0f];
        SemanticSegmentationCore.TryDecodeArgMax(nanNchw, [1, 2, 2, 2], 2, names, maxClassMasks: 2, out _, out var nchwError)
            .Should().BeFalse();
        nchwError.Should().Contain("NaN");

        float[] infNhwc = [1f, 0f, float.PositiveInfinity, 1f, 0f, 1f, 1f, 0f];
        SemanticSegmentationCore.TryDecodeArgMax(infNhwc, [1, 2, 2, 2], 2, names, maxClassMasks: 2, out _, out var nhwcError)
            .Should().BeFalse();
        nhwcError.Should().Contain("NaN");

        float[] nanClassMap = [0f, float.NaN, 1f, 0f];
        SemanticSegmentationCore.TryDecodeArgMax(nanClassMap, [1, 2, 2], 2, names, maxClassMasks: 2, out _, out var mapError)
            .Should().BeFalse();
        mapError.Should().Contain("non-finite");
    }
}
