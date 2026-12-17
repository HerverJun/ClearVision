using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class NPointCalibrationCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareGenerationDependenciesSingleCnfParameterRulesAndVerifiedImageContract()
    {
        var operatorType = typeof(NPointCalibrationOperator);
        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .Where(type => type is not null)
            .ToArray();

        dependencies.Should().Contain(new[]
        {
            typeof(NPointCalibrationCore),
            typeof(NPointCalibrationSolver),
            typeof(NPointCalibrationImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(OperatorImageDepthHelper),
            typeof(CalibrationAssetCandidateOutput),
            typeof(CalibrationBundleV2Json),
            typeof(CalibrationBundleV2Helpers)
        });

        var ruleAttrs = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttrs.Select(r => r.Parameter).Should().OnlyHaveUniqueItems("each parameter may declare at most one CNF rule");
        ruleAttrs.Select(r => r.Parameter).Should().BeEquivalentTo(new[]
        {
            "CalibrationAssetId",
            "RansacReprojectionThreshold",
            "RansacMaxIterations",
            "RansacConfidence",
            "MinInlierCount",
            "MinInlierRatio"
        });

        var metadata = new OperatorFactory().GetMetadata(OperatorType.NPointCalibration);
        metadata.Should().NotBeNull();
        metadata!.ImageInputContracts.Should().ContainSingle();
        var imageContract = metadata.ImageInputContracts[0];
        imageContract.InputPort.Should().Be("Image");
        imageContract.SupportedDepths.Should().BeEquivalentTo(new[] { "CV_8U", "CV_16U", "CV_32F" });
        imageContract.SupportedChannels.Should().Equal(1, 3, 4);
        imageContract.Variants.Should().HaveCount(28);
        imageContract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);
        imageContract.Variants
            .Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed)
            .Should()
            .OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite);
        ImageContractPresentationBuilder.IsDefaultAiRecommendation(metadata.Lifecycle, metadata.ImageInputContracts)
            .Should().BeTrue();
        ImageContractPresentationBuilder.RequiresAiDisclosure(metadata.Lifecycle, metadata.ImageInputContracts)
            .Should().BeFalse();

        var disabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["UseRansac"] = false });
        foreach (var ransacParam in new[]
                 {
                     "RansacReprojectionThreshold",
                     "RansacMaxIterations",
                     "RansacConfidence",
                     "MinInlierCount",
                     "MinInlierRatio"
                 })
        {
            var state = disabledStates.Single(s => s.Constraint.Parameter == ransacParam);
            state.EffectiveDisabled.Should().BeTrue();
            state.EffectiveVisible.Should().BeFalse();
            state.EffectiveIgnored.Should().BeTrue();
        }
    }

    [Fact]
    public void ValidateParameters_ShouldBeCultureInvariant_AndAcceptIntegralFloatsWhileRejectingFractionalInts()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var validOp = CreateOperator(new Dictionary<string, object>
            {
                ["CalibrationMode"] = "  perspective ",
                ["UseRansac"] = "true",
                ["RansacReprojectionThreshold"] = "1.25",
                ["RansacMaxIterations"] = 2500.0,
                ["RansacConfidence"] = "0.995",
                ["MaxAcceptedReprojectionError"] = "0.25",
                ["MinInlierCount"] = JsonDocument.Parse("6.0").RootElement.Clone(),
                ["MinInlierRatio"] = "0.75",
                ["CalibrationUnit"] = " um ",
                ["CalibrationAssetId"] = " asset-01 "
            });

            var executor = new NPointCalibrationOperator(NullLogger<NPointCalibrationOperator>.Instance);
            executor.ValidateParameters(validOp).IsValid.Should().BeTrue();

            NPointCalibrationCore.TryResolveParameters(
                    validOp,
                    inputs: null,
                    requirePointPairs: false,
                    out var resolved,
                    out var error)
                .Should().BeTrue(error);
            resolved.Mode.Should().Be(NPointCalibrationMode.Perspective);
            resolved.Options.RansacReprojectionThreshold.Should().BeApproximately(1.25, 1e-12);
            resolved.Options.RansacMaxIterations.Should().Be(2500);
            resolved.Options.MinInlierCount.Should().Be(6);
            resolved.Options.CalibrationUnit.Should().Be("um");
            resolved.CalibrationAssetId.Should().Be("asset-01");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        NPointCalibrationCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
        NPointCalibrationCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
        NPointCalibrationCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        NPointCalibrationCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();

        foreach (var badInt in new object[] { 16.5, "16.5", JsonDocument.Parse("16.5").RootElement.Clone(), "NaN", true })
        {
            var fractionalOp = CreateOperator(new Dictionary<string, object>
            {
                ["RansacMaxIterations"] = badInt
            });
            NPointCalibrationCore.ValidateParameters(fractionalOp).IsValid.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("CalibrationMode", "UnknownMode")]
    [InlineData("CalibrationMode", 123)]
    [InlineData("UseRansac", "not-a-bool")]
    [InlineData("RansacReprojectionThreshold", 0.0)]
    [InlineData("RansacReprojectionThreshold", -1.0)]
    [InlineData("RansacReprojectionThreshold", "NaN")]
    [InlineData("RansacMaxIterations", 0)]
    [InlineData("RansacMaxIterations", 100001)]
    [InlineData("RansacConfidence", 0.0)]
    [InlineData("RansacConfidence", 1.0)]
    [InlineData("MaxAcceptedReprojectionError", -0.01)]
    [InlineData("MaxAcceptedReprojectionError", "Infinity")]
    [InlineData("MinInlierCount", -1)]
    [InlineData("MinInlierRatio", -0.1)]
    [InlineData("MinInlierRatio", 1.1)]
    [InlineData("CalibrationUnit", "   ")]
    [InlineData("CalibrationAssetId", 999)]
    public void ValidateParameters_EvenWhenPointPairsIsEmpty_ShouldFailClosedOnInvalidParameters(
        string paramName,
        object invalidValue)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            [paramName] = invalidValue
        });

        var validation = NPointCalibrationCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse($"parameter {paramName}={invalidValue} must fail closed even when PointPairs is empty");
    }

    [Fact]
    public void TryResolveParameters_WhenUseRansacIsFalse_ShouldIsolateHiddenRansacParameters()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["CalibrationMode"] = "Affine",
            ["UseRansac"] = false,
            ["MaxAcceptedReprojectionError"] = 0.2,
            ["RansacReprojectionThreshold"] = -999.0,
            ["RansacMaxIterations"] = "corrupted",
            ["RansacConfidence"] = 99.0,
            ["MinInlierCount"] = -42,
            ["MinInlierRatio"] = 9.5
        });

        NPointCalibrationCore.ValidateParameters(op).IsValid.Should().BeTrue();
        NPointCalibrationCore.TryResolveParameters(op, null, requirePointPairs: false, out var resolved, out var error)
            .Should().BeTrue(error);
        resolved.UseRansac.Should().BeFalse();
        resolved.Options.UseRansac.Should().BeFalse();
        resolved.Options.MinInlierCount.Should().Be(3);
        resolved.Options.MinInlierRatio.Should().Be(1.0);
    }

    [Fact]
    public void TryParsePointPairs_ShouldSupportSchemasFilterDisabledAndRejectMalformedEnabledItems()
    {
        var mixedJson = """
                        [
                          {"ImageX":0,"ImageY":0,"WorldX":10,"WorldY":20},
                          {"ImagePoint":{"X":100,"Y":0},"WorldPoint":{"X":110,"Y":20}},
                          {"PixelX":"0","PixelY":"80","PhysicalX":"10","PhysicalY":"100"},
                          {"ImageX":999,"ImageY":999,"WorldX":"bad-disabled","WorldY":0,"Enabled":false}
                        ]
                        """;

        NPointCalibrationCore.TryParsePointPairs(mixedJson, out var parsed, out var error)
            .Should().BeTrue(error);
        parsed.Should().HaveCount(3);
        parsed[2].ImagePoint.Should().Be(new Position(0, 80));
        parsed[2].WorldPoint.Should().Be(new Position(10, 100));

        var legacyList = new ArrayList
        {
            new Hashtable { ["imagex"] = 0, ["imagey"] = 0, ["worldx"] = 0, ["worldy"] = 0 },
            new Hashtable { ["pixelx"] = 10, ["pixely"] = 0, ["physicalx"] = 20, ["physicaly"] = 0 },
            new Hashtable { ["imagex"] = 0, ["imagey"] = 10, ["worldx"] = 0, ["worldy"] = 20 },
            new Hashtable { ["imagex"] = 1, ["imagey"] = 1, ["enabled"] = 0 }
        };
        NPointCalibrationCore.TryParsePointPairs(legacyList, out var parsedLegacy, out var legacyError)
            .Should().BeTrue(legacyError);
        parsedLegacy.Should().HaveCount(3);

        var malformedEnabledJson = """
                                   [
                                     {"ImageX":0,"ImageY":0,"WorldX":0,"WorldY":0},
                                     {"ImageX":10,"ImageY":0,"WorldX":20,"WorldY":0},
                                     {"ImageX":0,"ImageY":10,"WorldX":0,"WorldY":20},
                                     {"ImageX":"NaN","ImageY":5,"WorldX":10,"WorldY":10}
                                   ]
                                   """;
        NPointCalibrationCore.TryParsePointPairs(malformedEnabledJson, out _, out var nanError)
            .Should().BeFalse();
        nanError.Should().Contain("non-finite");

        var missingFieldList = new List<Dictionary<string, object>>
        {
            new() { ["ImageX"] = 0.0, ["ImageY"] = 0.0, ["WorldX"] = 0.0, ["WorldY"] = 0.0 },
            new() { ["ImageX"] = 10.0, ["ImageY"] = 0.0, ["WorldX"] = 10.0 } // missing WorldY while Enabled
        };
        NPointCalibrationCore.TryParsePointPairs(missingFieldList, out _, out var missingError)
            .Should().BeFalse();
        missingError.Should().Contain("index 1");
    }

    [Fact]
    public void GeometryValidation_ShouldRejectFourPointThreeCollinearHomography_ButAcceptNinePointGrid()
    {
        // 4 points where 3 lie on y=0 and 1 lies at (0, 100): overall max triangle area is huge (5000),
        // yet NO 4-point projective basis exists!
        var threeCollinearPlusOne = new[]
        {
            new Position(0, 0),
            new Position(50, 0),
            new Position(100, 0),
            new Position(0, 100)
        };

        NPointCalibrationCore.TryValidatePointSet(threeCollinearPlusOne, requiredCount: 3, "ImagePoint", out _)
            .Should().BeTrue("Affine only requires 3 non-collinear points");
        NPointCalibrationCore.TryValidatePointSet(threeCollinearPlusOne, requiredCount: 4, "ImagePoint", out var homographyError)
            .Should().BeFalse("Homography requires 4 points in projective general position");
        homographyError.Should().Contain("degenerate");

        // 6 points where 5 lie on y=x and 1 lies off-line: still zero general-position 4-tuples
        var fiveOnLinePlusOne = new[]
        {
            new Position(0, 0),
            new Position(10, 10),
            new Position(20, 20),
            new Position(30, 30),
            new Position(40, 40),
            new Position(0, 50)
        };
        NPointCalibrationCore.TryValidatePointSet(fiveOnLinePlusOne, requiredCount: 4, "WorldPoint", out var fiveError)
            .Should().BeFalse();
        fiveError.Should().Contain("degenerate");

        // Classic 3x3 9-point grid contains collinear triples along rows/cols/diagonals,
        // yet contains valid 4-corner projective bases and MUST pass!
        var ninePointGrid = new List<NPointCalibrationPointPair>();
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                ninePointGrid.Add(new NPointCalibrationPointPair(
                    new Position(c * 100.0, r * 100.0),
                    new Position((c * 25.0) + 10.0, (r * 25.0) - 5.0)));
            }
        }

        NPointCalibrationCore.TryValidatePointCorrespondences(ninePointGrid, NPointCalibrationMode.Perspective, out var gridErr)
            .Should().BeTrue(gridErr);

        // Large N=60 where 58 points lie on two triangle edges or 1 line plus 2 witnesses on distinct sides:
        // verifies large-N incidence witness selection finds the embedded 4-point projective basis.
        var largeEmbedded = new List<Position>();
        for (var i = 0; i < 57; i++)
        {
            largeEmbedded.Add(new Position(i * 10.0, 0.0));
        }

        largeEmbedded.Add(new Position(100.0, 200.0)); // top vertex C
        largeEmbedded.Add(new Position(50.0, 100.0));  // interior of AC
        largeEmbedded.Add(new Position(330.0, 100.0)); // interior of BC
        NPointCalibrationCore.TryValidatePointSet(largeEmbedded, requiredCount: 4, "ImagePoint", out var largeErr)
            .Should().BeTrue(largeErr);
    }

    [Fact]
    public void PairedProjectiveBasis_ShouldRejectCrossCorrespondenceMismatch()
    {
        // 5 pairs:
        // src has {0,1,2} collinear on y=0, so only quadruples dropping 0, 1, or 2 can be general-position in src ({0,3,4,? no, {1,3,4} needs 4th -> {0,3,4} only 3 pts! Wait: 3 pts on y=0 + 2 pts off y=0 => {0,2,3,4} has 2 on y=0 and 2 off y=0 -> valid in src!).
        // Make src have 3 collinear at {0,1,2} (so valid 4-tuples in src are {0,1,...} NO: any valid 4-tuple in src can pick at most 2 from {0,1,2}, hence MUST include BOTH 3 and 4!).
        // Meanwhile make dst have {2,3,4}, {1,3,4}, {0,3,4}? If 3 and 4 are distinct, make dst have {0,3,4} collinear AND {1,3,4} collinear => 0,1,3,4 all on one line in dst!
        // Then dst alone has {0,1,2}? Wait: if 0,1,3,4 are collinear in dst and 2 is off-line in dst, dst alone has NO 4-point basis.
        // Instead, with N=6:
        // src: {0,1,2,3} lie on y=0; 4=(0,100), 5=(100,100). Src alone has valid basis {0,3,4,5}! Every valid 4-tuple in src MUST contain {4,5} and two of {0,1,2,3}.
        // dst: {2,3,4,5} lie on Y=0; 0=(0,100), 1=(100,100). Dst alone has valid basis {0,1,2,5}! Every valid 4-tuple in dst MUST contain {0,1} and two of {2,3,4,5}.
        // The ONLY common 4-tuple containing {4,5} AND {0,1} is {0,1,4,5}.
        // Now place src[4]=(0,100), src[5]=(0,200) so {0,4,5} is collinear on x=0 in src!
        // Check: src still has valid basis {1,2? no, {1, 4, 5, ?} -> {1, 3? 1,3 on y=0; 4,5 on x=0: (10,0),(30,0),(0,100),(0,200) -> no 3 collinear! Valid in src!}.
        // And in {0,1,4,5}, src has {0=(0,0), 4=(0,100), 5=(0,200)} collinear on x=0!
        // Meanwhile in dst, every valid 4-tuple MUST contain {0,1}, and {2,3,4,5} are collinear on Y=0 so it can pick at most 2 from {2,3,4,5}; wait: {1,3,4,5} has 3 from Y=0 so invalid in dst!
        // Thus NO index quadruple is simultaneously in general position in BOTH src and dst!
        var src = new[]
        {
            new Position(0, 0),
            new Position(10, 0),
            new Position(20, 0),
            new Position(30, 0),
            new Position(0, 100),
            new Position(0, 200)
        };
        var dst = new[]
        {
            new Position(10, 100),
            new Position(10, 200),
            new Position(0, 0),
            new Position(10, 0),
            new Position(20, 0),
            new Position(30, 0)
        };

        NPointCalibrationCore.TryValidatePointSet(src, 4, "ImagePoint", out var srcErr).Should().BeTrue(srcErr);
        NPointCalibrationCore.TryValidatePointSet(dst, 4, "WorldPoint", out var dstErr).Should().BeTrue(dstErr);
        NPointCalibrationCore.TryValidatePairedProjectiveBasis(src, dst, out var pairedErr).Should().BeFalse();
        pairedErr.Should().Contain("degenerate");
    }

    [Fact]
    public void MatrixValidation_ShouldAcceptLargeOffsetMicronHomography_AndRejectSingularOrHorizonCrossingMatrices()
    {
        var pairs = new[]
        {
            new NPointCalibrationPointPair(new Position(0, 0), new Position(500000, 800000)),
            new NPointCalibrationPointPair(new Position(1000, 0), new Position(510000, 800000)),
            new NPointCalibrationPointPair(new Position(1000, 800), new Position(510000, 808000)),
            new NPointCalibrationPointPair(new Position(0, 800), new Position(500000, 808000))
        };
        var inliers = new[] { true, true, true, true };
        var validMicronHomography = new[]
        {
            new[] { 10.0, 0.0, 500000.0 },
            new[] { 0.0, 10.0, 800000.0 },
            new[] { 0.0, 0.0, 1.0 }
        };

        NPointCalibrationCore.TryValidateHomographyMatrix(
                validMicronHomography,
                pairs,
                inliers,
                out var cond,
                out var validErr)
            .Should().BeTrue(validErr);
        cond.Should().BeApproximately(1.0, 1e-6);

        // Horizon-crossing homography: w = 0.002 * x - 1.0 flips sign between x=0 (w=-1) and x=1000 (w=+1)
        var horizonCrossing = new[]
        {
            new[] { 1.0, 0.0, 0.0 },
            new[] { 0.0, 1.0, 0.0 },
            new[] { 0.002, 0.0, -1.0 }
        };
        NPointCalibrationCore.TryValidateHomographyMatrix(
                horizonCrossing,
                pairs,
                inliers,
                out _,
                out var horizonErr)
            .Should().BeFalse();
        horizonErr.Should().Contain("horizon");

        // Ill-conditioned / rank-deficient affine matrix
        var singularAffine = new[]
        {
            new[] { 1.0, 2.0, 5.0 },
            new[] { 2.0, 4.0, 10.0 }
        };
        NPointCalibrationCore.TryValidateAffineMatrix(singularAffine, out _, out _, out _, out _, out var affineErr)
            .Should().BeFalse();
        affineErr.Should().Contain("singular");
    }

    [Fact]
    public void DirectAffineLeastSquares_ViaSolverWithoutOpenCv_ShouldProduceValidInvertibleBundleAndConsistentStats()
    {
        var pairs = new[]
        {
            new NPointCalibrationPointPair(new Position(0, 0), new Position(12.0, -7.0)),
            new NPointCalibrationPointPair(new Position(100, 0), new Position(62.0, -7.0)),
            new NPointCalibrationPointPair(new Position(0, 100), new Position(12.0, 43.0)),
            new NPointCalibrationPointPair(new Position(100, 100), new Position(62.0, 43.0)),
            new NPointCalibrationPointPair(new Position(50, 50), new Position(37.0, 18.0))
        };
        var options = new NPointCalibrationOptions(
            RansacReprojectionThreshold: 3.0,
            RansacMaxIterations: 3000,
            RansacConfidence: 0.995,
            MaxAcceptedReprojectionError: 0.01,
            MinInlierCount: 0,
            MinInlierRatio: 0.5,
            CalibrationUnit: "mm",
            ProducerOperator: nameof(NPointCalibrationOperator),
            UseRansac: false);

        var result = new NPointCalibrationSolver().Solve(new NPointCalibrationRequest(
            NPointCalibrationMode.Affine,
            pairs,
            options));

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.TransformModel.Should().Be(TransformModelV2.Affine);
        result.PixelSize.Should().BeApproximately(0.5, 1e-9);
        result.InlierFlags.Should().Equal(true, true, true, true, true);
        result.ErrorStats.InlierCount.Should().Be(5);
        result.ErrorStats.InlierRatio.Should().Be(1.0);
        result.ErrorStats.InlierMeanError.Should().BeApproximately(0.0, 1e-12);
        result.ErrorStats.InlierRmsError.Should().BeApproximately(0.0, 1e-12);
        result.ErrorStats.InlierMaxError.Should().BeApproximately(0.0, 1e-12);
        result.ErrorStats.AllSampleRmsError.Should().BeApproximately(result.ErrorStats.InlierRmsError, 1e-12);
        result.Bundle.Quality.Accepted.Should().BeTrue();

        var json = CalibrationBundleV2Json.Serialize(result.Bundle);
        CalibrationBundleV2Json.TryDeserialize(json, out var deserialized, out var deserErr).Should().BeTrue(deserErr);
        CalibrationPlanarTransformRuntime.TryCreate(
                deserialized,
                new[] { TransformModelV2.Affine },
                out var runtime,
                out var runtimeErr)
            .Should().BeTrue(runtimeErr);
        runtime.TryApplyForward(40.0, 20.0, out var wx, out var wy, out _).Should().BeTrue();
        wx.Should().BeApproximately(32.0, 1e-9);
        wy.Should().BeApproximately(3.0, 1e-9);
    }

    [Fact]
    public void ReprojectionErrorStats_ShouldSeparateInliersFromOutliers_AndRemainFiniteNearHorizon()
    {
        var pairs = new[]
        {
            new NPointCalibrationPointPair(new Position(0, 0), new Position(0.0, 0.0)),
            new NPointCalibrationPointPair(new Position(10, 0), new Position(10.0, 0.3)),
            new NPointCalibrationPointPair(new Position(0, 10), new Position(0.4, 10.0)),
            new NPointCalibrationPointPair(new Position(10, 10), new Position(10.0, 10.0)),
            new NPointCalibrationPointPair(new Position(1000, 0), new Position(50.0, 50.0)) // outlier on horizon w=0
        };
        var homography = new[]
        {
            new[] { 1.0, 0.0, 0.0 },
            new[] { 0.0, 1.0, 0.0 },
            new[] { -0.001, 0.0, 1.0 } // at x=1000, w = -1 + 1 = 0!
        };
        var inliers = new[] { true, true, true, true, false };

        NPointCalibrationCore.TryCalculateHomographyReprojectionErrors(
                pairs,
                homography,
                inliers,
                out var stats,
                out _,
                out var err)
            .Should().BeTrue(err);

        stats.InlierCount.Should().Be(4);
        stats.InlierRatio.Should().BeApproximately(0.8, 1e-12);
        stats.InlierMaxError.Should().BeLessThan(1.0);
        stats.InlierRmsError.Should().BeGreaterThanOrEqualTo(stats.InlierMeanError);
        stats.InlierRmsError.Should().BeLessThanOrEqualTo(stats.InlierMaxError);
        double.IsFinite(stats.AllSampleMeanError).Should().BeTrue();
        double.IsFinite(stats.AllSampleRmsError).Should().BeTrue();
        double.IsFinite(stats.AllSampleMaxError).Should().BeTrue();
        stats.AllSampleMaxError.Should().BeGreaterThan(1e9);

        // If the vanishing-denominator point is marked as an INLIER, it must fail closed!
        var badInliers = new[] { true, true, true, true, true };
        NPointCalibrationCore.TryCalculateHomographyReprojectionErrors(
                pairs,
                homography,
                badInliers,
                out _,
                out _,
                out var badInlierErr)
            .Should().BeFalse();
        badInlierErr.Should().Contain("inlier");

        // Zero inliers must fail closed instead of silently substituting allErrors
        var zeroInliers = new[] { false, false, false, false, false };
        NPointCalibrationCore.TryCalculateHomographyReprojectionErrors(
                pairs,
                homography,
                zeroInliers,
                out _,
                out _,
                out var zeroErr)
            .Should().BeFalse();
        zeroErr.Should().Contain("zero inliers");
    }

    [Fact]
    public void SafeDrawingClipping_ShouldPreventOpenCvFixedPointOverflowOnExtremeCoordinates()
    {
        NPointCalibrationCore.TryGetSafeDrawPoint(1e12, -1e12, 640, 480, 64, out _)
            .Should().BeFalse();
        NPointCalibrationCore.TryGetSafeDrawPoint(double.NaN, 100, 640, 480, 64, out _)
            .Should().BeFalse();
        NPointCalibrationCore.TryGetSafeDrawPoint(320.4, 240.6, 640, 480, 64, out var pt)
            .Should().BeTrue();
        pt.Should().Be((320, 241));

        NPointCalibrationCore.TryClipSegmentToViewport(
                100.0,
                100.0,
                1e9,
                100.0 + 1e9,
                imageWidth: 640,
                imageHeight: 480,
                margin: 64,
                out var p0,
                out var p1)
            .Should().BeTrue();

        p0.Should().Be((100, 100));
        Math.Abs(p1.X).Should().BeLessThan(NPointCalibrationCore.MaxSafeOpenCvDrawCoord);
        Math.Abs(p1.Y).Should().BeLessThan(NPointCalibrationCore.MaxSafeOpenCvDrawCoord);
        // Slope dy/dx == 1 must be preserved after clipping!
        (p1.Y - p0.Y).Should().Be(p1.X - p0.X);
    }

    [Fact]
    public void GeometryValidation_WithExtremeRansacOutliers_ShouldAcceptValidInlierGrids_AndRejectCollinearCoreWithFarOutlier()
    {
        // 1. Exact regression for 8-point affine grid + 1 extreme RANSAC outlier (2e8, -2e8):
        // global bounding-box span is ~2e8, which previously inflated minArea to 4e12 and rejected valid inlier grids.
        var affineInliersWithExtremeOutlier = new List<NPointCalibrationPointPair>
        {
            new(new Position(20.0, 20.0), new Position(20.0, 5.0)),
            new(new Position(120.0, 20.0), new Position(70.0, 5.0)),
            new(new Position(20.0, 100.0), new Position(20.0, 45.0)),
            new(new Position(120.0, 100.0), new Position(70.0, 45.0)),
            new(new Position(60.0, 50.0), new Position(40.0, 20.0)),
            new(new Position(90.0, 75.0), new Position(55.0, 32.5)),
            new(new Position(45.0, 85.0), new Position(32.5, 37.5)),
            new(new Position(110.0, 40.0), new Position(65.0, 15.0)),
            new(new Position(50.0, 50.0), new Position(2e8, -2e8))
        };

        NPointCalibrationCore.TryValidatePointCorrespondences(
                affineInliersWithExtremeOutlier,
                NPointCalibrationMode.Affine,
                out var affineOutlierErr)
            .Should().BeTrue(affineOutlierErr);

        // 2. 9-point 3x3 perspective grid (1.0 mm world spacing) + 1e12 outlier:
        // verifies neither pairwise duplicate distance nor 4-point projective basis is poisoned by 1e12 global span.
        var perspectiveWith1e12Outlier = new List<NPointCalibrationPointPair>();
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                perspectiveWith1e12Outlier.Add(new NPointCalibrationPointPair(
                    new Position(10.0 + (c * 50.0), 10.0 + (r * 50.0)),
                    new Position(1.0 + (c * 1.0), 1.0 + (r * 1.0))));
            }
        }
        perspectiveWith1e12Outlier.Add(new NPointCalibrationPointPair(
            new Position(35.0, 35.0),
            new Position(1e12, -1e12)));

        NPointCalibrationCore.TryValidatePointCorrespondences(
                perspectiveWith1e12Outlier,
                NPointCalibrationMode.Perspective,
                out var perspOutlierErr)
            .Should().BeTrue(perspOutlierErr);

        // 3. Large N=62 (>36 candidate sampling threshold) embedded basis + 2 extreme outliers:
        var largeWithOutliers = new List<NPointCalibrationPointPair>();
        for (var i = 0; i < 57; i++)
        {
            largeWithOutliers.Add(new NPointCalibrationPointPair(
                new Position(i * 10.0, 0.0),
                new Position(i * 2.0, 0.0)));
        }
        largeWithOutliers.Add(new NPointCalibrationPointPair(new Position(100.0, 200.0), new Position(20.0, 40.0)));
        largeWithOutliers.Add(new NPointCalibrationPointPair(new Position(50.0, 100.0), new Position(10.0, 20.0)));
        largeWithOutliers.Add(new NPointCalibrationPointPair(new Position(330.0, 100.0), new Position(66.0, 20.0)));
        largeWithOutliers.Add(new NPointCalibrationPointPair(new Position(25.0, 25.0), new Position(2e8, -2e8)));
        largeWithOutliers.Add(new NPointCalibrationPointPair(new Position(75.0, 25.0), new Position(-5e9, 3e9)));

        NPointCalibrationCore.TryValidatePointCorrespondences(
                largeWithOutliers,
                NPointCalibrationMode.Perspective,
                out var largeOutlierErr)
            .Should().BeTrue(largeOutlierErr);

        // 4. Adversarial check: collinear core points + 1 perpendicular far outlier (2e8, -2e8) MUST still fail closed!
        var collinearCorePlusFarOutlier = new[]
        {
            new Position(0.0, 0.0),
            new Position(10.0, 10.0),
            new Position(20.0, 20.0),
            new Position(30.0, 30.0),
            new Position(40.0, 40.0),
            new Position(2e8, -2e8)
        };
        NPointCalibrationCore.TryValidatePointSet(collinearCorePlusFarOutlier, requiredCount: 3, "WorldPoint", out var needleErr)
            .Should().BeFalse();
        needleErr.Should().Contain("degenerate");
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("NPoint", OperatorType.NPointCalibration, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }
}
