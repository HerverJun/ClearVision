using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class ImageStitchingCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_GenerationDependencies_SingleCnfRule_AndImageContractProvider()
    {
        var operatorClrType = typeof(ImageStitchingOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.CategoryId.Should().Be(OperatorCategoryId.ImagePreprocessing);

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ImageStitchingImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(ImageStitchingCore),
            typeof(ImageStitchingImageContractProvider),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(1);
        rules[0].Parameter.Should().Be("OverlapPercent");
        rules[0].DisabledWhenAll.Should().Equal("Method!=Manual");
        rules[0].HiddenWhenAll.Should().Equal("Method!=Manual");
        rules[0].IgnoredWhenAll.Should().Equal("Method!=Manual");
        rules[0].ReasonCode.Should().Be(ImageStitchingCore.OverlapPercentRuleReasonCode);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.ImageStitching)!;
        metadata.Should().NotBeNull();
        metadata.InputPorts.Select(static p => p.Name).Should().Equal("Image1", "Image2");
        metadata.OutputPorts.Select(static p => p.Name).Should().Equal("Image", "OverlapRatio");

        var featureStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Method"] = "FeatureBased" })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        featureStates["OverlapPercent"].EffectiveIgnored.Should().BeTrue();
        featureStates["OverlapPercent"].EffectiveDisabled.Should().BeTrue();
        featureStates["OverlapPercent"].EffectiveVisible.Should().BeFalse();

        var manualStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Method"] = "Manual" })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        manualStates["OverlapPercent"].EffectiveIgnored.Should().BeFalse();
        manualStates["OverlapPercent"].EffectiveDisabled.Should().BeFalse();
        manualStates["OverlapPercent"].EffectiveVisible.Should().BeTrue();
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28ExactDefaultVariantsPerPort_ZeroUnknown_AndNoForbiddenScalingSubstring()
    {
        var forbiddenPolicySubstring = string.Concat("Min", "Max");
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(ImageStitchingOperator),
            OperatorType.ImageStitching);

        contracts.Should().HaveCount(2);
        contracts.Select(static c => c.InputPort).Should().Equal("Image1", "Image2");

        foreach (var contract in contracts)
        {
            contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            contract.SupportedChannels.Should().Equal(1, 3, 4);
            contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
            contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);
            contract.InputDepthPolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);
            contract.OutputDepthPolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);
            contract.DynamicRangePolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);

            contract.Variants.Should().HaveCount(28);
            contract.Variants.Should().OnlyContain(static v => v.Mode == "Default");
            contract.Variants.Should().NotContain(static v =>
                v.Admission == ImageContractAdmission.Unknown ||
                v.Verification == ImageContractVerification.Unknown ||
                v.EvidenceLevel == "Unknown");

            var allowed = contract.Variants.Where(static v => v.Admission == ImageContractAdmission.Allowed).ToArray();
            allowed.Should().HaveCount(9);

            var floatAllowed = allowed.Where(static v => v.Depth == "CV_32F").ToArray();
            floatAllowed.Should().HaveCount(3);
            floatAllowed.Should().OnlyContain(static v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == ImageStitchingCore.FailureCodeNonFiniteInput);

            var rejected = contract.Variants.Where(static v => v.Admission == ImageContractAdmission.Rejected).ToArray();
            rejected.Should().HaveCount(19);
            rejected.Where(static v => v.Channels == 2).Should().HaveCount(7)
                .And.OnlyContain(static v => v.FailureCode == ImageStitchingCore.FailureCodeChannelsUnsupported);
            rejected.Where(static v => v.Channels != 2).Should().HaveCount(12)
                .And.OnlyContain(static v => v.FailureCode == ImageStitchingCore.FailureCodeDepthUnsupported);

            foreach (var variant in contract.Variants)
            {
                var ok = ImageStitchingCore.TryValidateImageLayout(
                    variant.Depth,
                    variant.Channels,
                    contract.InputPort,
                    out _,
                    out var runtimeCode,
                    out _);

                if (variant.Admission == ImageContractAdmission.Allowed)
                {
                    ok.Should().BeTrue($"{contract.InputPort}:{variant.Depth}C{variant.Channels}");
                }
                else
                {
                    ok.Should().BeFalse($"{contract.InputPort}:{variant.Depth}C{variant.Channels}");
                    runtimeCode.Should().Be(variant.FailureCode);
                }
            }
        }
    }

    [Theory]
    [InlineData("featurebased", "linear", "FeatureBased", "Linear")]
    [InlineData("Manual|手动水平拼接", "MultiBand|多频段金字塔融合", "Manual", "MultiBand")]
    [InlineData("  MANUAL  ", "  multiband  ", "Manual", "MultiBand")]
    public void TryResolveParameters_UnderTurkishCulture_ShouldParseCaseInsensitivelyWithInvariantNumbers(
        string rawMethod,
        string rawBlend,
        string expectedMethod,
        string expectedBlend)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var op = CreateOperator(
                ("Method", rawMethod),
                ("BlendMode", rawBlend),
                ("OverlapPercent", "25.5"));

            var sut = new ImageStitchingOperator(NullLogger<ImageStitchingOperator>.Instance);
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
            ImageStitchingCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
            resolved.CanonicalMethod.Should().Be(expectedMethod);
            resolved.CanonicalBlendMode.Should().Be(expectedBlend);
            resolved.OverlapPercent.Should().Be(expectedMethod == "Manual" ? 25.5 : ImageStitchingCore.DefaultOverlapPercent);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolveParameters_InFeatureBasedMode_ShouldPhysicallyIsolateOverlapPercent()
    {
        var op = CreateOperator(
            ("Method", "FeatureBased"),
            ("OverlapPercent", "invalid_value"),
            ("BlendMode", "Linear"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "overlappercent", "overlappercent", "", "double", 999.0));

        ImageStitchingCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        resolved.Method.Should().Be(ImageStitchingMethod.FeatureBased);
        resolved.OverlapPercent.Should().Be(ImageStitchingCore.DefaultOverlapPercent);
    }

    [Theory]
    [InlineData("Method", "HomographyOnly")]
    [InlineData("Method", "")]
    [InlineData("BlendMode", "Poisson")]
    [InlineData("BlendMode", "Linear|")]
    [InlineData("OverlapPercent", -0.1)]
    [InlineData("OverlapPercent", 90.1)]
    [InlineData("OverlapPercent", "NaN")]
    [InlineData("OverlapPercent", "Infinity")]
    [InlineData("OverlapPercent", "-Infinity")]
    [InlineData("OverlapPercent", true)]
    [InlineData("OverlapPercent", "1,000")]
    [InlineData("OverlapPercent", "25,5")]
    public void ValidateParameters_WithInvalidValuesUnderCommaDecimalCulture_ShouldReject(
        string paramName,
        object invalidValue)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var op = CreateOperator(("Method", "Manual"), (paramName, invalidValue));
            ImageStitchingCore.ValidateParameters(op).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateCaseConflictingParameters_AndAcceptJsonNumber()
    {
        var dup = CreateOperator(("Method", "Manual"), ("method", "FeatureBased"));
        ImageStitchingCore.TryResolveParameters(dup, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Method");

        using var doc = JsonDocument.Parse("""{"overlap": 37.5}""");
        var op = CreateOperator(
            ("Method", "Manual"),
            ("OverlapPercent", doc.RootElement.GetProperty("overlap").Clone()));
        ImageStitchingCore.TryResolveParameters(op, out var resolved, out var err).Should().BeTrue(err);
        resolved.OverlapPercent.Should().Be(37.5);
    }

    [Fact]
    public void TryResolveInputEntries_ShouldAcceptCaseInsensitiveKeys_AndRejectDuplicateConflicts()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image1"] = "a",
            ["IMAGE2"] = "b"
        };

        ImageStitchingCore.TryResolveInputEntries(inputs, out var k1, out _, out var k2, out _, out var err)
            .Should().BeTrue(err);
        k1.Should().Be("image1");
        k2.Should().Be("IMAGE2");

        var duplicate = new Dictionary<string, object>
        {
            ["Image1"] = "a",
            ["image1"] = "b",
            ["Image2"] = "c"
        };
        ImageStitchingCore.TryResolveInputEntries(duplicate, out _, out _, out _, out _, out var dupErr)
            .Should().BeFalse();
        dupErr.Should().Contain("Image1");
    }

    [Fact]
    public void PlanFeatureStitchCanvas_WithNegativeTranslation_ShouldComputeExactOffsetAndBoundingBox()
    {
        // Image2 shifted left by -30 and up by -20 relative to Image1 (100x80)
        double[] h =
        [
            1.0, 0.0, -30.0,
            0.0, 1.0, -20.0,
            0.0, 0.0, 1.0
        ];

        var plan = ImageStitchingCore.PlanFeatureStitchCanvas(100, 80, 100, 80, h);
        plan.IsValid.Should().BeTrue(plan.FailureReason);
        plan.OffsetX.Should().Be(30.0);
        plan.OffsetY.Should().Be(20.0);
        plan.CanvasWidth.Should().Be(130);
        plan.CanvasHeight.Should().Be(100);
        plan.AreaExpansionRatio.Should().BeApproximately((130.0 * 100.0) / (2.0 * 100.0 * 80.0), 1e-6);
    }

    [Fact]
    public void PlanFeatureStitchCanvas_WithDegenerateOrFlippedOrHugeExpansionHomography_ShouldFailClosed()
    {
        // 1. Degenerate h22 = 0
        double[] zeroH22 = [1, 0, 0, 0, 1, 0, 0, 0, 0];
        ImageStitchingCore.PlanFeatureStitchCanvas(100, 80, 100, 80, zeroH22).IsValid.Should().BeFalse();

        // 2. Orientation-reversing reflection (det < 0)
        double[] reflection = [-1, 0, 100, 0, 1, 0, 0, 0, 1];
        ImageStitchingCore.PlanFeatureStitchCanvas(100, 80, 100, 80, reflection).IsValid.Should().BeFalse();

        // 3. Vanishing line crossing inside Image2 (sign flip)
        double[] signFlip = [1, 0, 0, 0, 1, 0, -0.02, 0, 1];
        ImageStitchingCore.PlanFeatureStitchCanvas(100, 80, 100, 80, signFlip).IsValid.Should().BeFalse();

        // 4. Extreme area expansion triggering OOM guard
        double[] hugeScale = [20, 0, 0, 0, 20, 0, 0, 0, 1];
        var hugePlan = ImageStitchingCore.PlanFeatureStitchCanvas(100, 80, 100, 80, hugeScale);
        hugePlan.IsValid.Should().BeFalse();
        hugePlan.FailureReason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void PlanManualHorizontalLayout_AndPyramidLevels_ShouldHandleBoundariesSafely()
    {
        var normal = ImageStitchingCore.PlanManualHorizontalLayout(120, 80, 100, 60, 25.0);
        normal.IsValid.Should().BeTrue();
        normal.OverlapWidth.Should().Be(25);
        normal.CanvasWidth.Should().Be(195);
        normal.CanvasHeight.Should().Be(80);
        normal.Image2StartX.Should().Be(95);
        normal.OverlapRatio.Should().BeApproximately(0.25, 1e-6);

        var zeroOverlap = ImageStitchingCore.PlanManualHorizontalLayout(1, 1, 1, 1, 50.0);
        zeroOverlap.IsValid.Should().BeTrue();
        zeroOverlap.OverlapWidth.Should().Be(0);
        zeroOverlap.CanvasWidth.Should().Be(2);
        zeroOverlap.OverlapRatio.Should().Be(0.0);

        // Adaptive pyramid levels: tiny image/overlap shrinks safely to 1 level
        ImageStitchingCore.DeterminePyramidLevels(12, 12, 4).Should().Be(1);
        ImageStitchingCore.DeterminePyramidLevels(128, 128, 64).Should().Be(4);
        ImageStitchingCore.DeterminePyramidLevels(256, 256, 128).Should().Be(ImageStitchingCore.MaxPyramidLevels);
    }

    [Fact]
    public void EvaluateRansacInliers_ShouldEnforceMinimumCountAndRatioThresholds()
    {
        ImageStitchingCore.EvaluateRansacInliers(0, 0, out var emptyRatio, out var emptyReason)
            .Should().BeFalse();
        emptyRatio.Should().Be(0.0);
        emptyReason.Should().Contain("positive");

        // Inlier count below minimum (7 < 8) despite high ratio (70%)
        ImageStitchingCore.EvaluateRansacInliers(7, 10, out var lowCountRatio, out var lowCountReason)
            .Should().BeFalse();
        lowCountRatio.Should().BeApproximately(0.70, 1e-6);
        lowCountReason.Should().Contain("inlier count");

        // Inlier count >= 8 but ratio below 0.25 (10 / 50 = 0.20)
        ImageStitchingCore.EvaluateRansacInliers(10, 50, out var lowRatio, out var lowRatioReason)
            .Should().BeFalse();
        lowRatio.Should().BeApproximately(0.20, 1e-6);
        lowRatioReason.Should().Contain("inlier ratio");

        // Boundary just below 0.25 (8 / 33 = 0.2424...)
        ImageStitchingCore.EvaluateRansacInliers(8, 33, out _, out _)
            .Should().BeFalse();

        // Exact boundary (8 / 32 = 0.25) passes
        ImageStitchingCore.EvaluateRansacInliers(8, 32, out var boundaryRatio, out var boundaryReason)
            .Should().BeTrue();
        boundaryRatio.Should().BeApproximately(0.25, 1e-6);
        boundaryReason.Should().BeEmpty();

        // High-quality match passes
        ImageStitchingCore.EvaluateRansacInliers(24, 30, out var highRatio, out var highReason)
            .Should().BeTrue();
        highRatio.Should().BeApproximately(0.80, 1e-6);
        highReason.Should().BeEmpty();
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("image_stitching_test", OperatorType.ImageStitching, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value));
        }

        return op;
    }
}
