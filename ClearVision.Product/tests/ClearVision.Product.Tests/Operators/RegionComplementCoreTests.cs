using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionComplementCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_WithLowercasePorts_ShouldNormalizeInPlace()
    {
        var inputs = new Dictionary<string, object>
        {
            ["region"] = new Region(),
            ["imagewidth"] = 100,
            ["imageheight"] = 80,
            ["image"] = "placeholder"
        };

        var ok = RegionComplementCore.TryNormalizeInputPorts(inputs, out var hasImage, out var error);

        ok.Should().BeTrue(error);
        hasImage.Should().BeTrue();
        inputs.Should().ContainKeys("Region", "ImageWidth", "ImageHeight", "Image");
        inputs.Should().NotContainKeys("region", "imagewidth", "imageheight", "image");
    }

    [Fact]
    public void TryNormalizeInputPorts_WithFrameworkInjectedEntries_ShouldPreserveEntriesAndNormalizePorts()
    {
        var inputs = new Dictionary<string, object>
        {
            ["region"] = new Region(),
            ["__spatial_context"] = "ctx",
            ["PropagatedAsset"] = 123
        };

        var ok = RegionComplementCore.TryNormalizeInputPorts(inputs, out var hasImg, out var error);

        ok.Should().BeTrue(error);
        hasImg.Should().BeFalse();
        inputs.Should().ContainKeys("Region", "__spatial_context", "PropagatedAsset");
    }

    [Fact]
    public void TryNormalizeInputPorts_WithDuplicateCaseVariantKeys_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Region"] = new Region(),
            ["region"] = new Region()
        };

        var ok = RegionComplementCore.TryNormalizeInputPorts(inputs, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryValidateParameters_WithNoParameters_ShouldSucceed()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);

        RegionComplementCore.TryValidateParameters(op, out var error).Should().BeTrue(error);
    }

    [Fact]
    public void TryValidateParameters_WithUnknownParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("UnexpectedParam", 42, "int"));

        var ok = RegionComplementCore.TryValidateParameters(op, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Unknown parameter");
        error.Should().Contain("UnexpectedParam");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(32768)]
    public void TryParseStrictPositiveDimension_WithValidIntegers_ShouldSucceed(int raw)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", raw, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Should().Be(raw);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(32769)]
    [InlineData(int.MaxValue)]
    public void TryParseStrictPositiveDimension_WithOutOfRangeIntegers_ShouldFailClosed(int raw)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", raw, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ImageWidth");
    }

    [Fact]
    public void TryParseStrictPositiveDimension_WithBoolean_ShouldFailClosed()
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", true, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("boolean");
    }

    [Theory]
    [InlineData(10.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    public void TryParseStrictPositiveDimension_WithInvalidDouble_ShouldFailClosed(double raw)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageHeight", raw, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ImageHeight");
    }

    [Theory]
    [InlineData(10.5f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void TryParseStrictPositiveDimension_WithInvalidFloat_ShouldFailClosed(float raw)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageHeight", raw, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ImageHeight");
    }

    [Theory]
    [InlineData(64.0)]
    [InlineData(128.0)]
    public void TryParseStrictPositiveDimension_WithIntegerDouble_ShouldSucceed(double raw)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", raw, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Should().Be((int)raw);
    }

    [Fact]
    public void TryParseStrictPositiveDimension_WithIntegerAndFractionalDecimal_ShouldEnforceExactInteger()
    {
        RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", 42m, out var parsed, out var okErr).Should().BeTrue(okErr);
        parsed.Should().Be(42);

        RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", 42.5m, out _, out var failErr).Should().BeFalse();
        failErr.Should().Contain("exact integer");
    }

    [Theory]
    [InlineData("128", 128)]
    [InlineData("  64  ", 64)]
    public void TryParseStrictPositiveDimension_WithStrictInvariantString_ShouldSucceed(string raw, int expected)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", raw, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1,000")]
    [InlineData("10.5")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-12")]
    public void TryParseStrictPositiveDimension_WithInvalidString_ShouldFailClosed(string raw)
    {
        var ok = RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", raw, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ImageWidth");
    }

    [Fact]
    public void TryParseStrictPositiveDimension_WithJsonElements_ShouldValidateStrictly()
    {
        using var intDoc = JsonDocument.Parse("256");
        using var floatDoc = JsonDocument.Parse("12.5");
        using var strDoc = JsonDocument.Parse("\"512\"");
        using var boolDoc = JsonDocument.Parse("true");

        RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", intDoc.RootElement, out var w1, out _).Should().BeTrue();
        w1.Should().Be(256);

        RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", strDoc.RootElement, out var w2, out _).Should().BeTrue();
        w2.Should().Be(512);

        RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", floatDoc.RootElement, out _, out _).Should().BeFalse();
        RegionComplementCore.TryParseStrictPositiveDimension("ImageWidth", boolDoc.RootElement, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveDomainPlan_WithInvalidExplicitWidth_ShouldNotFallbackToReferenceImage()
    {
        var region = new Region([new RunLength(1, 2, 5)]);
        var inputs = new Dictionary<string, object> { ["ImageWidth"] = -10 };

        var ok = RegionComplementCore.TryResolveDomainPlan(region, inputs, referenceWidth: 100, referenceHeight: 80, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ImageWidth");
    }

    [Fact]
    public void TryResolveDomainPlan_WithSingleSideExplicitOverride_ShouldUseReferenceForOtherSide()
    {
        var region = new Region([new RunLength(1, 2, 5)]);
        var inputs = new Dictionary<string, object> { ["ImageWidth"] = 120 };

        var ok = RegionComplementCore.TryResolveDomainPlan(region, inputs, referenceWidth: 64, referenceHeight: 48, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.Width.Should().Be(120);
        plan.WidthSource.Should().Be(RegionComplementDimensionSource.Explicit);
        plan.Height.Should().Be(48);
        plan.HeightSource.Should().Be(RegionComplementDimensionSource.ReferenceImage);
        plan.TotalArea.Should().Be(120L * 48L);
    }

    [Fact]
    public void TryResolveDomainPlan_WithoutExplicitOrReference_ShouldFallbackToBoundingBoxPlusTen()
    {
        var region = new Region([new RunLength(5, 10, 19)]); // Right=20, Bottom=6

        var ok = RegionComplementCore.TryResolveDomainPlan(region, inputs: null, referenceWidth: null, referenceHeight: null, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.Width.Should().Be(30);
        plan.Height.Should().Be(16);
        plan.WidthSource.Should().Be(RegionComplementDimensionSource.BoundingBoxFallback);
        plan.HeightSource.Should().Be(RegionComplementDimensionSource.BoundingBoxFallback);
    }

    [Fact]
    public void TryResolveDomainPlan_WithNegativeQuadrantRegion_ShouldFallbackSafelyToDefault()
    {
        var region = new Region([new RunLength(-50, -60, -40)]);

        var ok = RegionComplementCore.TryResolveDomainPlan(region, inputs: null, referenceWidth: null, referenceHeight: null, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.Width.Should().Be(RegionComplementCore.DefaultFallbackDimension);
        plan.Height.Should().Be(RegionComplementCore.DefaultFallbackDimension);
        plan.WidthSource.Should().Be(RegionComplementDimensionSource.DefaultFallback);
        plan.HeightSource.Should().Be(RegionComplementDimensionSource.DefaultFallback);
    }

    [Fact]
    public void TryResolveDomainPlan_WithEmptyRegionAndNoBounds_ShouldFallbackToDefault100x100()
    {
        var empty = new Region();

        var ok = RegionComplementCore.TryResolveDomainPlan(empty, inputs: null, referenceWidth: null, referenceHeight: null, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.Width.Should().Be(100);
        plan.Height.Should().Be(100);
        plan.TotalArea.Should().Be(10000L);
    }

    [Fact]
    public void TryResolveDomainPlan_WithExtremePositiveCoordinate_ShouldFailClosedWithoutOverflow()
    {
        var region = new Region([new RunLength(10, int.MaxValue - 5, int.MaxValue)]);

        var ok = RegionComplementCore.TryResolveDomainPlan(region, inputs: null, referenceWidth: null, referenceHeight: null, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("exceeds the maximum allowed limit");
    }

    [Fact]
    public void TryComputeComplement_WithOverlappingAndOutOfOrderRuns_ShouldMergeBeforeAccounting()
    {
        // Row 1 has overlapping runs [2,6] and [4,8] plus adjacent [9,9] => merged [2,9] (length 8)
        // Row 2 has duplicate run [1,3] and [1,3] => merged [1,3] (length 3)
        // Domain 10x4 => total 40, clipped input area = 11, complement area = 29
        var region = new Region(
        [
            new RunLength(1, 4, 8),
            new RunLength(1, 2, 6),
            new RunLength(1, 9, 9),
            new RunLength(2, 1, 3),
            new RunLength(2, 1, 3)
        ]);

        var ok = RegionComplementCore.TryComputeComplement(region, width: 10, height: 4, out var res, out var error);

        ok.Should().BeTrue(error);
        res.ClippedInputArea.Should().Be(11L);
        res.ComplementArea.Should().Be(29L);
        (res.ComplementArea + res.ClippedInputArea).Should().Be(res.TotalArea);
        res.FillRatio.Should().BeApproximately(11.0 / 40.0, 1e-12);
        res.FillRatio.Should().BeLessThanOrEqualTo(1.0);
        res.Complement.Area.Should().Be(29);
        res.Complement.ContainsPoint(2, 1).Should().BeFalse();
        res.Complement.ContainsPoint(9, 1).Should().BeFalse();
        res.Complement.ContainsPoint(0, 1).Should().BeTrue();
        res.Complement.ContainsPoint(1, 1).Should().BeTrue();

        // Double complement must recover the exact merged clipped input region.
        var ok2 = RegionComplementCore.TryComputeComplement(res.Complement, width: 10, height: 4, out var res2, out var error2);
        ok2.Should().BeTrue(error2);
        res2.Complement.RunLengths.Should().Equal(
            new RunLength(1, 2, 9),
            new RunLength(2, 1, 3));
        res2.ComplementArea.Should().Be(11L);
    }

    [Fact]
    public void TryComputeComplement_WithEmptyRegion_ShouldReturnFullRectangle()
    {
        var ok = RegionComplementCore.TryComputeComplement(new Region(), width: 12, height: 8, out var res, out var error);

        ok.Should().BeTrue(error);
        res.ComplementArea.Should().Be(96L);
        res.ClippedInputArea.Should().Be(0L);
        res.FillRatio.Should().Be(0.0);
        res.Complement.RunLengths.Should().HaveCount(8);
    }

    [Fact]
    public void TryComputeComplement_WithFullRegion_ShouldReturnEmptyRegion()
    {
        var fullRuns = Enumerable.Range(0, 8).Select(y => new RunLength(y, 0, 11));
        var ok = RegionComplementCore.TryComputeComplement(new Region(fullRuns), width: 12, height: 8, out var res, out var error);

        ok.Should().BeTrue(error);
        res.Complement.IsEmpty.Should().BeTrue();
        res.ComplementArea.Should().Be(0L);
        res.ClippedInputArea.Should().Be(96L);
        res.FillRatio.Should().Be(1.0);
    }

    [Fact]
    public void TryComputeComplement_WithOutOfBoundsAndInvertedRuns_ShouldClipAndIgnoreSafely()
    {
        var region = new Region(
        [
            new RunLength(-2, 0, 5),
            new RunLength(0, -4, 2),
            new RunLength(1, 5, 2), // inverted StartX > EndX: ignored
            new RunLength(2, 8, 20),
            new RunLength(3, 12, 15),
            new RunLength(10, 0, 5)
        ]);

        var ok = RegionComplementCore.TryComputeComplement(region, width: 10, height: 4, out var res, out var error);

        ok.Should().BeTrue(error);
        // Row 0: [0,2] => 3, Row 2: [8,9] => 2 => total clipped = 5
        res.ClippedInputArea.Should().Be(5L);
        res.ComplementArea.Should().Be(35L);
        res.Complement.RunLengths.Should().OnlyContain(r => r.Y >= 0 && r.Y < 4 && r.StartX >= 0 && r.EndX < 10);
    }

    [Fact]
    public void ImageContractProvider_ShouldExposeExact28VariantsWithZeroUnknownAndRejectNonFinite()
    {
        var provider = new RegionComplementImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.RegionComplement,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(15);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(13);
        contract.Variants.Count(v => v.Verification == ImageContractVerification.Unknown).Should().Be(0);

        foreach (var variant in contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed))
        {
            if (variant.Depth is RegionComplementCore.DepthCv32F or RegionComplementCore.DepthCv64F)
            {
                variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                variant.FailureCode.Should().Be(RegionComplementCore.FailureCodeNonFiniteInput);
            }
            else
            {
                variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.Any);
            }
            variant.Condition.Should().NotContain("MinMax");
            variant.ConversionPolicy.Should().NotContain("MinMax");
            variant.OutputDepthPolicy.Should().NotContain("MinMax");
            variant.DynamicRangePolicy.Should().NotContain("MinMax");
        }

        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2)
            .Should().HaveCount(7)
            .And.OnlyContain(v => v.FailureCode == RegionComplementCore.FailureCodeChannelsUnsupported);

        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is RegionComplementCore.DepthCv8S or RegionComplementCore.DepthCv32S && v.Channels != 2)
            .Should().HaveCount(6)
            .And.OnlyContain(v => v.FailureCode == RegionComplementCore.FailureCodeDepthUnsupported);

        contract.InputDepthPolicy.Should().NotContain("MinMax");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.OutputDepthPolicy.Should().NotContain("MinMax");
        contract.DynamicRangePolicy.Should().NotContain("MinMax");
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithOversizedDomain_ShouldClampTo4096()
    {
        var plan = RegionComplementCore.CreatePreviewCanvasPlan(8192, 4096);

        plan.Width.Should().Be(4096);
        plan.Height.Should().Be(2048);
        plan.IsScaled.Should().BeTrue();
    }

    [Fact]
    public void TryResolveParameters_AndDomainPlan_ShouldSupportOptionalImageDimensionParamsAndDeduplicateInputArea()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("ImageWidth", 320, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("ImageHeight", 240, "int"));

        RegionComplementCore.TryResolveParameters(op, out var pW, out var pH, out var err).Should().BeTrue(err);
        pW.Should().Be(320);
        pH.Should().Be(240);

        var region = new Region([new RunLength(5, 10, 20), new RunLength(5, 15, 25)]);

        // Parameter overrides reference image, while explicit input port overrides parameter
        RegionComplementCore.TryResolveDomainPlan(region, null, pW, pH, referenceWidth: 640, referenceHeight: 480, out var paramPlan, out err)
            .Should().BeTrue(err);
        paramPlan.Width.Should().Be(320);
        paramPlan.Height.Should().Be(240);

        var portInputs = new Dictionary<string, object> { ["ImageWidth"] = 500 };
        RegionComplementCore.TryResolveDomainPlan(region, portInputs, pW, pH, referenceWidth: 640, referenceHeight: 480, out var portPlan, out err)
            .Should().BeTrue(err);
        portPlan.Width.Should().Be(500);
        portPlan.Height.Should().Be(240);

        // Overlapping runs must yield deduplicated InputArea == ClippedInputArea (16 px)
        RegionComplementCore.TryComputeComplement(region, 100, 100, out var comp, out err).Should().BeTrue(err);
        comp.InputArea.Should().Be(16);
        comp.ClippedInputArea.Should().Be(16);
        comp.ComplementArea.Should().Be(10000 - 16);

        // Degenerate runs with extreme coordinates must not overflow fallback bounds
        var regionWithDegenerate = new Region([new RunLength(2, 5, 9), new RunLength(int.MaxValue, 10, 5)]);
        RegionComplementCore.TryResolveDomainPlan(regionWithDegenerate, null, null, null, null, null, out var safeFallback, out err)
            .Should().BeTrue(err);
        safeFallback.Width.Should().Be(20);
        safeFallback.Height.Should().Be(13);
    }
}
