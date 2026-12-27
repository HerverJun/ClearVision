using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class LineMeasurementCoreTests
{
    [Theory]
    [InlineData("HoughLine", "HoughLines")]
    [InlineData("HoughLines", "HoughLines")]
    [InlineData("ProbabilisticHough", "ProbabilisticHough")]
    [InlineData("FitLine", "FitLine")]
    [InlineData("  FitLine  ", "FitLine")]
    [InlineData("fitline", "FitLine")]
    [InlineData("probabilistichough", "ProbabilisticHough")]
    [InlineData("houghlines", "HoughLines")]
    [InlineData("HOUGHLINE", "HoughLines")]
    [InlineData("Ransac", null)]
    [InlineData("", null)]
    public void ResolveMethod_ShouldNormalizeSupportedMethods(string raw, string? expected)
    {
        LineMeasurementCore.ResolveMethod(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, LineEdgeRefinementModel.Legacy)]
    [InlineData("", LineEdgeRefinementModel.Legacy)]
    [InlineData("Legacy", LineEdgeRefinementModel.Legacy)]
    [InlineData("legacy", LineEdgeRefinementModel.Legacy)]
    [InlineData("GaussianDerivative", LineEdgeRefinementModel.GaussianDerivative)]
    [InlineData("gaussian_derivative", LineEdgeRefinementModel.GaussianDerivative)]
    [InlineData("UnknownModel", null)]
    public void ResolveEdgeModel_ShouldNormalizeSupportedModels(string? raw, LineEdgeRefinementModel? expected)
    {
        LineMeasurementCore.ResolveEdgeModel(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData(100, 50)]
    [InlineData(80, 40)]
    [InlineData(40, 40)]
    [InlineData(25, 40)]
    [InlineData(22, 40)]
    [InlineData(10, 40)]
    public void ResolveFitLineSeedThreshold_ShouldEnforceMinimumSeedThresholdOf40(int input, int expected)
    {
        LineMeasurementCore.ResolveFitLineSeedThreshold(input).Should().Be(expected);
    }

    [Fact]
    public void TryCreateSpanFromIntersections_WithNearCornerGrazingAndFarExit_ShouldPickFarthestPair()
    {
        var intersections = new[]
        {
            new LinePoint2D(0.0, 0.00006),
            new LinePoint2D(0.00006, 0.0),
            new LinePoint2D(239.0, 199.0)
        };

        var ok = LineMeasurementCore.TryCreateSpanFromIntersections(intersections, out var span);

        ok.Should().BeTrue();
        span.Length.Should().BeGreaterThan(300.0);
    }

    [Fact]
    public void TryCreateSpanFromIntersections_WithOnlySingleCornerGraze_ShouldReturnFalse()
    {
        var intersections = new[]
        {
            new LinePoint2D(0.0, 0.00004),
            new LinePoint2D(0.00004, 0.0)
        };

        LineMeasurementCore.TryCreateSpanFromIntersections(intersections, out _).Should().BeFalse();
    }

    [Fact]
    public void TryCreateImageSpanFromDirection_OnExactDiagonal_ShouldReturnFullDiagonalSpan()
    {
        var ok = LineMeasurementCore.TryCreateImageSpanFromDirection(1.0, 1.0, 50.0, 50.0, 101, 101, out var span);

        ok.Should().BeTrue();
        span.Length.Should().BeApproximately(Math.Sqrt(2.0) * 100.0, 1e-6);
    }

    [Fact]
    public void TryCreateImageSpan_WithInvalidDimensionsOrNonFiniteInputs_ShouldReturnFalse()
    {
        LineMeasurementCore.TryCreateImageSpan(10.0, 0.0, 1, 100, out _).Should().BeFalse();
        LineMeasurementCore.TryCreateImageSpan(double.NaN, 0.0, 100, 100, out _).Should().BeFalse();
        LineMeasurementCore.TryCreateImageSpanFromDirection(double.PositiveInfinity, 1.0, 50.0, 50.0, 100, 100, out _).Should().BeFalse();
    }

    [Fact]
    public void LocateCaliperPointGaussianDerivative_OnSubpixelBrightStripe_ShouldRecoverCenterAccurately()
    {
        const double pitch = 0.5;
        const int count = 49;
        const double trueCenterPx = 12.35;
        const double halfWidthPx = 2.0;
        var profile = BuildStripeProfile(count, pitch, trueCenterPx, halfWidthPx, background: 20.0, foreground: 220.0, blurSigmaPx: 0.7);

        var result = LineMeasurementCore.LocateCaliperPointGaussianDerivative(profile, pitch, edgeThreshold: 25.0, sigmaPx: 1.2);

        result.Success.Should().BeTrue();
        result.IsStripeCenter.Should().BeTrue();
        result.PhysicalPositionPx.Should().BeApproximately(trueCenterPx, 0.06);
        result.LocalizationSigmaPx.Should().BeGreaterThan(0.0);
        double.IsFinite(result.ResidualRmse).Should().BeTrue();
    }

    [Fact]
    public void LocateCaliperPointGaussianDerivative_OnSingleStepEdge_ShouldRecoverEdgePosition()
    {
        const double pitch = 0.5;
        const int count = 49;
        const double trueEdgePx = 11.72;
        var profile = BuildStepProfile(count, pitch, trueEdgePx, leftIntensity: 30.0, rightIntensity: 210.0, blurSigmaPx: 0.8);

        var result = LineMeasurementCore.LocateCaliperPointGaussianDerivative(profile, pitch, edgeThreshold: 25.0, sigmaPx: 1.2);

        result.Success.Should().BeTrue();
        result.IsStripeCenter.Should().BeFalse();
        result.PhysicalPositionPx.Should().BeApproximately(trueEdgePx, 0.06);
    }

    [Fact]
    public void LocateCaliperPointGaussianDerivative_WithParallelDistractorStripe_ShouldPickStripeClosestToSeedCenter()
    {
        const double pitch = 0.5;
        const int count = 65;
        const double distractorCenterPx = 6.0;
        const double targetCenterPx = 16.4;
        var profile = new double[count];
        for (var i = 0; i < count; i++)
        {
            var x = i * pitch;
            var s1 = StripeResponse(x, distractorCenterPx, halfWidthPx: 1.5, blurSigmaPx: 0.6);
            var s2 = StripeResponse(x, targetCenterPx, halfWidthPx: 1.5, blurSigmaPx: 0.6);
            profile[i] = 20.0 + (200.0 * Math.Max(s1, s2));
        }

        var result = LineMeasurementCore.LocateCaliperPointGaussianDerivative(profile, pitch, edgeThreshold: 25.0, sigmaPx: 1.2);

        result.Success.Should().BeTrue();
        result.IsStripeCenter.Should().BeTrue();
        result.PhysicalPositionPx.Should().BeApproximately(targetCenterPx, 0.08);
    }

    [Fact]
    public void LocateCaliperPointGaussianDerivative_WithCenterStepAndDistantOppositeEdge_ShouldPickStepEdgeNotMidpoint()
    {
        const double pitch = 0.5;
        const int count = 65;
        var profile = new double[count];
        for (var i = 0; i < count; i++)
        {
            var x = i * pitch;
            var rise = 0.5 * (1.0 + Erf((x - 16.2) / (Math.Sqrt(2.0) * 0.7)));
            var fall = 0.5 * (1.0 - Erf((x - 26.5) / (Math.Sqrt(2.0) * 0.7)));
            profile[i] = 25.0 + (200.0 * rise * fall);
        }

        var result = LineMeasurementCore.LocateCaliperPointGaussianDerivative(profile, pitch, edgeThreshold: 25.0, sigmaPx: 1.2);

        result.Success.Should().BeTrue();
        result.IsStripeCenter.Should().BeFalse();
        result.PhysicalPositionPx.Should().BeApproximately(16.2, 0.08);
    }

    [Fact]
    public void LocateCaliperPointsAcrossSectionsGaussianDerivative_OnStepEdgeWithOppositePolarityClutter_ShouldLockDominantPolarity()
    {
        const double pitch = 0.5;
        const int count = 65; // center = 16.0 px
        const double trueDarkToLightPx = 14.2; // distance 1.8 px from center
        const double clutterLightToDarkPx = 16.6; // distance 0.6 px from center (closer to seed, but opposite polarity & wide plateau)

        var profiles = new double[12][];
        for (var s = 0; s < 12; s++)
        {
            if (s is 3 or 7)
            {
                // 2 sections have an opposite-polarity LightToDark edge closer to scan center (16.6 px) while the true DarkToLight edge is at 6.2 px (>8px wide plateau, not a narrow stripe)
                var profile = new double[count];
                for (var i = 0; i < count; i++)
                {
                    var x = i * pitch;
                    var rise = 0.5 * (1.0 + Erf((x - 6.2) / (Math.Sqrt(2.0) * 0.7)));
                    var fall = 0.5 * (1.0 - Erf((x - clutterLightToDarkPx) / (Math.Sqrt(2.0) * 0.7)));
                    profile[i] = 25.0 + (190.0 * rise * fall);
                }

                profiles[s] = profile;
            }
            else
            {
                profiles[s] = BuildStepProfile(count, pitch, trueDarkToLightPx, leftIntensity: 25.0, rightIntensity: 215.0, blurSigmaPx: 0.7);
            }
        }

        var results = LineMeasurementCore.LocateCaliperPointsAcrossSectionsGaussianDerivative(
            profiles,
            samplePitchPx: pitch,
            edgeThreshold: 25.0,
            sigmaPx: 1.2);

        results.Should().HaveCount(12);
        results.Where(r => r.Success).Should().OnlyContain(r => r.SingleEdgePolarity == CaliperEdgePolarity.DarkToLight);
        // Sections 3 and 7 must NOT snap onto the opposite-polarity LightToDark clutter at 16.6 px
        results[3].PhysicalPositionPx.Should().BeApproximately(6.2, 0.12);
        results[7].PhysicalPositionPx.Should().BeApproximately(6.2, 0.12);
    }

    [Fact]
    public void LocateCaliperPointGaussianDerivative_ShouldBeConsistentAcrossSamplingPitches()
    {
        const double trueEdgePx = 12.25;
        var profileFine = BuildStepProfile(count: 49, pitchPx: 0.5, edgePx: trueEdgePx, leftIntensity: 20.0, rightIntensity: 220.0, blurSigmaPx: 0.8);
        var profileCoarse = BuildStepProfile(count: 25, pitchPx: 1.0, edgePx: trueEdgePx, leftIntensity: 20.0, rightIntensity: 220.0, blurSigmaPx: 0.8);

        var fineResult = LineMeasurementCore.LocateCaliperPointGaussianDerivative(profileFine, samplePitchPx: 0.5, edgeThreshold: 25.0, sigmaPx: 1.2);
        var coarseResult = LineMeasurementCore.LocateCaliperPointGaussianDerivative(profileCoarse, samplePitchPx: 1.0, edgeThreshold: 25.0, sigmaPx: 1.2);

        fineResult.Success.Should().BeTrue();
        coarseResult.Success.Should().BeTrue();
        Math.Abs(fineResult.PhysicalPositionPx - coarseResult.PhysicalPositionPx).Should().BeLessThan(0.08);
    }

    [Fact]
    public void ValidateParameters_ShouldRejectNonFiniteAndOutOfRangeValuesAndIgnoreInactiveParams()
    {
        var sut = new LineMeasurementOperator(Substitute.For<ILogger<LineMeasurementOperator>>());

        var nanMinLength = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        nanMinLength.AddParameter(TestHelpers.CreateParameter("MinLength", "NaN", "double"));
        sut.ValidateParameters(nanMinLength).IsValid.Should().BeFalse();

        var infMaxGap = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        infMaxGap.AddParameter(TestHelpers.CreateParameter("MaxGap", "Infinity", "double"));
        sut.ValidateParameters(infMaxGap).IsValid.Should().BeFalse();

        var negMinLength = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        negMinLength.AddParameter(TestHelpers.CreateParameter("MinLength", -1.0, "double"));
        sut.ValidateParameters(negMinLength).IsValid.Should().BeFalse();

        var badEdgeModel = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        badEdgeModel.AddParameter(TestHelpers.CreateParameter("EdgeModel", "Sobel", "enum"));
        sut.ValidateParameters(badEdgeModel).IsValid.Should().BeFalse();

        var badSigma = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        badSigma.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        badSigma.AddParameter(TestHelpers.CreateParameter("SigmaPx", 0.2, "double"));
        sut.ValidateParameters(badSigma).IsValid.Should().BeFalse();

        var badEdgeThreshold = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        badEdgeThreshold.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        badEdgeThreshold.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 300.0, "double"));
        sut.ValidateParameters(badEdgeThreshold).IsValid.Should().BeFalse();

        // Ignored parameters in HoughLines + Legacy should not block validation
        var ignoredInactive = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        ignoredInactive.AddParameter(TestHelpers.CreateParameter("Method", "HoughLines", "enum"));
        ignoredInactive.AddParameter(TestHelpers.CreateParameter("MinLength", -10.0, "double"));
        ignoredInactive.AddParameter(TestHelpers.CreateParameter("EdgeModel", "Legacy", "enum"));
        ignoredInactive.AddParameter(TestHelpers.CreateParameter("SigmaPx", "NaN", "double"));
        sut.ValidateParameters(ignoredInactive).IsValid.Should().BeTrue();

        var validGaussian = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        validGaussian.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        validGaussian.AddParameter(TestHelpers.CreateParameter("SigmaPx", 1.5, "double"));
        validGaussian.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 20.0, "double"));
        sut.ValidateParameters(validGaussian).IsValid.Should().BeTrue();
    }

    [Fact]
    public void LineMeasurementOperator_ShouldDeclareGenerationDependenciesAndParameterRules()
    {
        var type = typeof(LineMeasurementOperator);
        var dependencies = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(LineMeasurementCore));
        dependencies.Should().Contain(typeof(LineMeasurementImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));
        dependencies.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        dependencies.Should().Contain(typeof(CaliperMeasurementEngine));
        dependencies.Should().Contain(typeof(IndustrialCaliperKernel));
        dependencies.Should().Contain(typeof(GeometryRefinementKernel));
        dependencies.Should().Contain(typeof(MeasurementGeometryHelper));
        dependencies.Should().Contain(typeof(MeasurementEvidenceFactory));
        dependencies.Should().Contain(typeof(OperatorImageDepthHelper));

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.4.0");

        var contractProvider = type.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProvider.Should().NotBeNull();
        contractProvider!.ProviderType.Should().Be(typeof(LineMeasurementImageContractProvider));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(static attr => attr.Parameter, StringComparer.OrdinalIgnoreCase);

        rules.Should().ContainKey("MinLength");
        rules["MinLength"].IgnoredWhenAll.Should().Contain("Method==HoughLines");
        rules.Should().ContainKey("MaxGap");
        rules["MaxGap"].IgnoredWhenAll.Should().Contain("Method==HoughLines");
        rules.Should().ContainKey("SigmaPx");
        rules["SigmaPx"].IgnoredWhenAll.Should().Contain("EdgeModel!=GaussianDerivative");
        rules.Should().ContainKey("EdgeThreshold");
        rules["EdgeThreshold"].IgnoredWhenAll.Should().Contain("EdgeModel!=GaussianDerivative");
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28VariantsWithoutMinMaxPolicy()
    {
        var provider = new LineMeasurementImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.LineMeasurement, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToList();
        allowed.Should().HaveCount(15);
        rejected.Should().HaveCount(13);

        allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 1).Verification
            .Should().Be(ImageContractVerification.VerifiedSupport);
        allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 1))
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        rejected.Where(v => v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S"))
            .Should().HaveCount(5)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");
        rejected.Where(v => v.Depth is "CV_8S" or "CV_32S")
            .Should().HaveCount(8)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("1,234.5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void TryParseStrictDouble_ShouldRejectThousandsSeparatorsAndNonFiniteStrings(string raw)
    {
        LineMeasurementCore.TryParseStrictDouble(raw, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseStrictNumeric_ShouldRejectBooleanValues()
    {
        LineMeasurementCore.TryParseStrictDouble(true, out _).Should().BeFalse();
        LineMeasurementCore.TryParseStrictDouble(false, out _).Should().BeFalse();
        LineMeasurementCore.TryParseStrictInt(true, out _).Should().BeFalse();
        LineMeasurementCore.TryParseStrictInt(false, out _).Should().BeFalse();

        var sut = new LineMeasurementOperator(Substitute.For<ILogger<LineMeasurementOperator>>());

        var boolThreshold = new Operator("line-bool-th", OperatorType.LineMeasurement, 0, 0);
        boolThreshold.AddParameter(TestHelpers.CreateParameter("Threshold", true, "int"));
        sut.ValidateParameters(boolThreshold).IsValid.Should().BeFalse();

        var commaMinLength = new Operator("line-comma-len", OperatorType.LineMeasurement, 0, 0);
        commaMinLength.AddParameter(TestHelpers.CreateParameter("MinLength", "1,000", "double"));
        sut.ValidateParameters(commaMinLength).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlaceRejectConflictsAndPreserveExtensionKeys()
    {
        var imgToken = new object();
        var ctxToken = new object();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = imgToken,
            ["Method"] = "ProbabilisticHough",
            ["FitLoss"] = "Huber",
            ["__spatial_context__"] = ctxToken
        };

        var ok = LineMeasurementCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
        inputs["Image"].Should().BeSameAs(imgToken);
        inputs["Method"].Should().Be("ProbabilisticHough");
        inputs["FitLoss"].Should().Be("Huber");
        inputs["__spatial_context__"].Should().BeSameAs(ctxToken);

        var conflicting = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = imgToken,
            ["image"] = imgToken
        };
        LineMeasurementCore.TryNormalizeInputPorts(conflicting, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("Image");
    }

    [Fact]
    public void BisectLineSegment_ShouldKeepShortSegmentsAndSplitWideSegments()
    {
        var shortSegs = LineMeasurementCore.BisectLineSegment(10, 20, 200, 150, maxSpan: 8192);
        shortSegs.Should().HaveCount(1);
        shortSegs[0].Should().Be(new LineDrawSegment(10, 20, 200, 150));

        var wideSegs = LineMeasurementCore.BisectLineSegment(0, 40, 19999, 40, maxSpan: 8192);
        wideSegs.Count.Should().BeGreaterOrEqualTo(4);
        wideSegs.First().X1.Should().Be(0);
        wideSegs.Last().X2.Should().Be(19999);
        for (var i = 0; i < wideSegs.Count; i++)
        {
            Math.Abs((long)wideSegs[i].X2 - wideSegs[i].X1).Should().BeLessOrEqualTo(8192);
            Math.Abs((long)wideSegs[i].Y2 - wideSegs[i].Y1).Should().BeLessOrEqualTo(8192);
            if (i > 0)
            {
                wideSegs[i].X1.Should().Be(wideSegs[i - 1].X2);
                wideSegs[i].Y1.Should().Be(wideSegs[i - 1].Y2);
            }
        }
    }

    private static double[] BuildStepProfile(int count, double pitchPx, double edgePx, double leftIntensity, double rightIntensity, double blurSigmaPx)
    {
        var profile = new double[count];
        var denom = Math.Sqrt(2.0) * blurSigmaPx;
        for (var i = 0; i < count; i++)
        {
            var x = i * pitchPx;
            var t = 0.5 * (1.0 + Erf((x - edgePx) / denom));
            profile[i] = leftIntensity + ((rightIntensity - leftIntensity) * t);
        }

        return profile;
    }

    private static double[] BuildStripeProfile(int count, double pitchPx, double centerPx, double halfWidthPx, double background, double foreground, double blurSigmaPx)
    {
        var profile = new double[count];
        for (var i = 0; i < count; i++)
        {
            var x = i * pitchPx;
            var s = StripeResponse(x, centerPx, halfWidthPx, blurSigmaPx);
            profile[i] = background + ((foreground - background) * s);
        }

        return profile;
    }

    private static double StripeResponse(double x, double centerPx, double halfWidthPx, double blurSigmaPx)
    {
        var denom = Math.Sqrt(2.0) * blurSigmaPx;
        var leftEdge = 0.5 * (1.0 + Erf((x - (centerPx - halfWidthPx)) / denom));
        var rightEdge = 0.5 * (1.0 + Erf((x - (centerPx + halfWidthPx)) / denom));
        return Math.Clamp(leftEdge - rightEdge, 0.0, 1.0);
    }

    private static double Erf(double x)
    {
        var sign = x < 0.0 ? -1.0 : 1.0;
        var ax = Math.Abs(x);
        const double a1 = 0.254829592;
        const double a2 = -0.284496736;
        const double a3 = 1.421413741;
        const double a4 = -1.453152027;
        const double a5 = 1.061405429;
        const double p = 0.3275911;
        var t = 1.0 / (1.0 + (p * ax));
        var y = 1.0 - (((((a5 * t + a4) * t) + a3) * t + a2) * t + a1) * t * Math.Exp(-ax * ax);
        return sign * y;
    }
}
