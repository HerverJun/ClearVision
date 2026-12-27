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
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class GapMeasurementCoreTests
{
    [Fact]
    public void ComputeGapsFromPoints_And_ResolveDirectionByPoints_ShouldSortAndMeasurePositiveDiffs()
    {
        var points = new List<Position>
        {
            new(55.0, 12.0),
            new(10.0, 14.0),
            new(25.0, 13.0),
            new(25.0, 13.0),
            new(40.0, 11.0)
        };

        GapMeasurementCore.ResolveDirectionByPoints("Auto", points).Should().BeTrue();
        GapMeasurementCore.ResolveDirectionByPoints("Vertical", points).Should().BeFalse();

        var gaps = GapMeasurementCore.ComputeGapsFromPoints(points, horizontal: true);
        gaps.Should().Equal(15.0, 15.0, 15.0);
    }

    [Fact]
    public void ApplyGapOutlierFilter_WhenAllGapsIdentical_ShouldKeepAllSamplesWithoutDegeneracy()
    {
        double[] identical = [20.0, 20.0, 20.0, 20.0, 20.0];

        var filtered = GapMeasurementCore.ApplyGapOutlierFilter(identical, sigmaK: 3.0);

        filtered.Should().HaveCount(5);
        filtered.Should().OnlyContain(v => Math.Abs(v - 20.0) < 1e-9);
    }

    [Fact]
    public void ApplyGapOutlierFilter_WhenMadIsZeroWithMissingPinGrossOutliers_ShouldRejectOutliersAndKeepSubpixelJitter()
    {
        double[] missingPin = [20.0, 20.0, 20.0, 20.0, 20.08, 42.0];
        var filtered = GapMeasurementCore.ApplyGapOutlierFilter(missingPin, sigmaK: 3.0);

        filtered.Should().HaveCount(5);
        filtered.Should().OnlyContain(v => Math.Abs(v - 20.0) < 0.15);

        double[] oneThirdOutliers = [20.0, 20.0, 20.0, 20.0, 20.0, 20.0, 20.0, 20.0, 55.0, 55.0, 55.0, 55.0];
        var filteredOneThird = GapMeasurementCore.ApplyGapOutlierFilter(oneThirdOutliers, sigmaK: 3.0);
        filteredOneThird.Should().HaveCount(8);
        filteredOneThird.Should().OnlyContain(v => Math.Abs(v - 20.0) < 1e-9);

        double[] threeGapsTwoEqual = [10.0, 15.0, 15.0];
        GapMeasurementCore.ApplyGapOutlierFilter(threeGapsTwoEqual, sigmaK: 3.0).Should().Equal(10.0, 15.0, 15.0);
    }

    [Theory]
    [InlineData(3, 16, 3)]
    [InlineData(1, 8, 1)]
    [InlineData(10, 3, 3)]
    [InlineData(64, 8, 8)]
    public void BuildProjectionBandRanges_ShouldPartitionExactNonEmptyContiguousBandsWithoutOverflow(
        int orthogonalLength,
        int multiScanCount,
        int expectedBandCount)
    {
        var ranges = GapMeasurementCore.BuildProjectionBandRanges(orthogonalLength, multiScanCount);

        ranges.Should().HaveCount(expectedBandCount);
        ranges.Should().OnlyContain(r => r.Start >= 0 && r.Length >= 1 && r.Start + r.Length <= orthogonalLength);
        ranges[0].Start.Should().Be(0);
        for (var i = 1; i < ranges.Count; i++)
        {
            ranges[i].Start.Should().Be(ranges[i - 1].Start + ranges[i - 1].Length);
        }

        (ranges[^1].Start + ranges[^1].Length).Should().Be(orthogonalLength);
    }

    [Fact]
    public void BuildProjectionBandRanges_WithNonPositiveDimension_ShouldReturnEmpty()
    {
        GapMeasurementCore.BuildProjectionBandRanges(0, 8).Should().BeEmpty();
        GapMeasurementCore.BuildProjectionBandRanges(-4, 8).Should().BeEmpty();
    }

    [Fact]
    public void AnalyzeProfileFeatures_ShouldMeasureEdgeToEdgeBrightStripesAndFallbackForNarrowDarkStripes()
    {
        var brightProfile = new double[160];
        for (var i = 0; i < brightProfile.Length; i++)
        {
            var inStripe = (i >= 20 && i < 32) || (i >= 52 && i < 70) || (i >= 90 && i < 104);
            brightProfile[i] = inStripe ? 220.0 : 15.0;
        }

        var brightAnalysis = GapMeasurementCore.AnalyzeProfileFeatures(brightProfile, robustMode: true);
        brightAnalysis.Gaps.Should().HaveCount(2);
        brightAnalysis.Gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);

        // Two narrow 2px dark grooves at x=40..41 and x=80..81 on bright background trigger dark-center fallback
        var darkNarrowProfile = Enumerable.Repeat(230.0, 130).ToArray();
        darkNarrowProfile[40] = 20.0;
        darkNarrowProfile[41] = 20.0;
        darkNarrowProfile[80] = 20.0;
        darkNarrowProfile[81] = 20.0;

        var darkAnalysis = GapMeasurementCore.AnalyzeProfileFeatures(darkNarrowProfile, robustMode: true);
        darkAnalysis.Gaps.Should().ContainSingle();
        darkAnalysis.Gaps[0].Should().BeApproximately(40.0, 1.0);
    }

    [Theory]
    [InlineData("Diagonal", 0.0, 0.0, 0, true, 3.0, 0, 8, false)]
    [InlineData("Auto", -1.0, 0.0, 0, true, 3.0, 0, 8, false)]
    [InlineData("Auto", 0.0, 1_500_000.0, 0, true, 3.0, 0, 8, false)]
    [InlineData("Auto", 25.0, 10.0, 0, true, 3.0, 0, 8, false)]
    [InlineData("Auto", 25.0, 0.0, 0, true, 3.0, 0, 8, true)]
    [InlineData("Auto", 0.0, 0.0, -1, true, 3.0, 0, 8, false)]
    [InlineData("Auto", 0.0, 0.0, 10_001, true, 3.0, 0, 8, false)]
    [InlineData("Auto", 0.0, 0.0, 2, true, 3.0, 5, 8, false)]
    [InlineData("Auto", 0.0, 0.0, 0, true, 0.4, 0, 8, false)]
    [InlineData("Auto", 0.0, 0.0, 0, false, 0.1, 0, 8, true)]
    [InlineData("Auto", 0.0, 0.0, 0, true, 3.0, 257, 8, false)]
    [InlineData("Auto", 0.0, 0.0, 0, true, 3.0, 0, 0, false)]
    [InlineData("Auto", 0.0, 0.0, 0, true, 3.0, 0, 65, false)]
    [InlineData("Horizontal", 5.0, 50.0, 4, true, 2.5, 3, 16, true)]
    public void ValidateParameters_ShouldEnforceRangeAndCrossParameterContracts(
        string direction,
        double minGap,
        double maxGap,
        int expectedCount,
        bool robustMode,
        double outlierSigmaK,
        int minValidSamples,
        int multiScanCount,
        bool expectedValid)
    {
        var result = GapMeasurementCore.ValidateParameters(
            direction,
            minGap,
            maxGap,
            expectedCount,
            robustMode,
            outlierSigmaK,
            minValidSamples,
            multiScanCount);

        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void ValidateParameters_ViaOperator_ShouldRejectNonFiniteAndRespectCultureInvarianceAndIgnoredRule()
    {
        var sut = CreateSut();
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            sut.ValidateParameters(CreateOperator(new() { ["MinGap"] = "NaN" })).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(new() { ["MaxGap"] = "Infinity" })).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(new() { ["OutlierSigmaK"] = "-Infinity" })).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(new() { ["ExpectedCount"] = "not-an-int" })).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(new() { ["RobustMode"] = "not-a-bool" })).IsValid.Should().BeFalse();

            // Culture-invariant dot decimal must parse under fr-FR, whereas comma decimal string "2,5" without thousands meaning is rejected or not misinterpreted
            sut.ValidateParameters(CreateOperator(new() { ["OutlierSigmaK"] = "2.5" })).IsValid.Should().BeTrue();

            using var jsonDoc = JsonDocument.Parse("""{"min": 10.5, "max": 30.5, "robust": false, "sigma": "NaN"}""");
            var ignoredSigmaOp = CreateOperator(new()
            {
                ["MinGap"] = jsonDoc.RootElement.GetProperty("min").Clone(),
                ["MaxGap"] = jsonDoc.RootElement.GetProperty("max").Clone(),
                ["RobustMode"] = jsonDoc.RootElement.GetProperty("robust").Clone(),
                ["OutlierSigmaK"] = jsonDoc.RootElement.GetProperty("sigma").Clone()
            });
            sut.ValidateParameters(ignoredSigmaOp).IsValid.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_PurePointsMode_ShouldFilterZeroMadOutlierIgnoreDisabledSigmaAndRejectBadInputs()
    {
        var sut = CreateSut();

        var robustPointsOp = CreateOperator(new() { ["Direction"] = "Horizontal", ["RobustMode"] = true });
        var pointsWithMissingPin = new List<Position>
        {
            new(10.0, 5.0),
            new(30.0, 5.0),
            new(50.0, 5.0),
            new(70.0, 5.0),
            new(90.0, 5.0),
            new(130.0, 5.0) // 40 px missing-pin gap among four 20 px gaps (MAD == 0)
        };
        var okResult = await sut.ExecuteAsync(robustPointsOp, new() { ["Points"] = pointsWithMissingPin });
        okResult.IsSuccess.Should().BeTrue();
        var gaps = okResult.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject;
        gaps.Should().Equal(20.0, 20.0, 20.0, 20.0);
        Convert.ToInt32(okResult.OutputData["RawCount"]).Should().Be(5);

        // When RobustMode == false, invalid OutlierSigmaK must be ignored during execution
        var nonRobustOp = CreateOperator(new()
        {
            ["Direction"] = "Horizontal",
            ["RobustMode"] = false,
            ["OutlierSigmaK"] = "NaN"
        });
        var nonRobustResult = await sut.ExecuteAsync(nonRobustOp, new() { ["Points"] = pointsWithMissingPin });
        nonRobustResult.IsSuccess.Should().BeTrue();
        nonRobustResult.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject.Should().HaveCount(5);

        // Invalid range MinGap > MaxGap must fail in ExecuteAsync rather than silently returning 0 gaps
        var invalidOp = CreateOperator(new() { ["MinGap"] = 30.0, ["MaxGap"] = 10.0 });
        var invalidResult = await sut.ExecuteAsync(invalidOp, new() { ["Points"] = pointsWithMissingPin });
        invalidResult.IsSuccess.Should().BeFalse();

        // Non-finite point coordinate must fail cleanly
        var nanPointResult = await sut.ExecuteAsync(
            CreateOperator(),
            new() { ["Points"] = new List<Position> { new(double.NaN, 0.0), new(10.0, 0.0), new(20.0, 0.0) } });
        nanPointResult.IsSuccess.Should().BeFalse();

        // Pre-canceled token must throw OperationCanceledException
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(CreateOperator(), new() { ["Points"] = pointsWithMissingPin }, cts.Token));
    }

    [Fact]
    public void GapMeasurementOperator_Metadata_ShouldDeclareVersionDependenciesAndEvaluateParameterRules()
    {
        var operatorType = typeof(GapMeasurementOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");

        var providerAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(GapMeasurementImageContractProvider));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(GapMeasurementCore));
        dependencies.Should().Contain(typeof(GapMeasurementImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));
        dependencies.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        dependencies.Should().Contain(typeof(CaliperMeasurementEngine));
        dependencies.Should().Contain(typeof(IndustrialCaliperKernel));
        dependencies.Should().Contain(typeof(MeasurementStatisticsHelper));
        dependencies.Should().Contain(typeof(OperatorImageDepthHelper));

        var ruleList = operatorType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        ruleList.GroupBy(static r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(static g => g.Count() == 1);

        var rules = ruleList.ToDictionary(static r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rules.Should().ContainKey("OutlierSigmaK");
        rules["OutlierSigmaK"].ReasonCode.Should().Be("GAP_OUTLIER_SIGMA_ONLY_IN_ROBUST_MODE");
        rules["OutlierSigmaK"].DisabledWhenAll.Should().Contain("RobustMode==false");
        rules["OutlierSigmaK"].HiddenWhenAll.Should().Contain("RobustMode==false");
        rules["OutlierSigmaK"].IgnoredWhenAll.Should().Contain("RobustMode==false");

        var scannedMetadata = new OperatorMetadataScanner().Scan()
            .Single(static item => item.Type == OperatorType.GapMeasurement);

        var disabledStates = OperatorParameterConstraintEvaluator
            .ResolveStates(scannedMetadata, new Dictionary<string, object?> { ["RobustMode"] = false })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        disabledStates["OutlierSigmaK"].EffectiveDisabled.Should().BeTrue();
        disabledStates["OutlierSigmaK"].EffectiveVisible.Should().BeFalse();
        disabledStates["OutlierSigmaK"].EffectiveIgnored.Should().BeTrue();

        var enabledStates = OperatorParameterConstraintEvaluator
            .ResolveStates(scannedMetadata, new Dictionary<string, object?> { ["RobustMode"] = true })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        enabledStates["OutlierSigmaK"].EffectiveDisabled.Should().BeFalse();
        enabledStates["OutlierSigmaK"].EffectiveVisible.Should().BeTrue();
        enabledStates["OutlierSigmaK"].EffectiveIgnored.Should().BeFalse();
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28VariantsWithoutMinMaxAndWithRejectNonFiniteForFloats()
    {
        var provider = new GapMeasurementImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.GapMeasurement, Array.Empty<string>(), OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => v.Verification != ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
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

        rejected.Where(v => v.Channels == 2)
            .Should().HaveCount(7)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        rejected.Where(v => v.Depth is "CV_8S" or "CV_32S" && v.Channels != 2)
            .Should().HaveCount(6)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void TryParseFiniteDouble_And_ValidateParameters_ShouldRejectThousandsSeparatorsAndBooleans()
    {
        GapMeasurementCore.TryParseFiniteDouble("1,000", out _).Should().BeFalse();
        GapMeasurementCore.TryParseFiniteDouble("1,234.5", out _).Should().BeFalse();
        GapMeasurementCore.TryParseFiniteDouble(true, out _).Should().BeFalse();
        GapMeasurementCore.TryParseFiniteDouble(false, out _).Should().BeFalse();
        GapMeasurementCore.TryParseFiniteDouble("1000.5", out var valid).Should().BeTrue();
        valid.Should().Be(1000.5);

        using var jsonDoc = JsonDocument.Parse("""{"thousands":"1,000","flag":true}""");
        GapMeasurementCore.TryParseFiniteDouble(jsonDoc.RootElement.GetProperty("thousands"), out _).Should().BeFalse();
        GapMeasurementCore.TryParseFiniteDouble(jsonDoc.RootElement.GetProperty("flag"), out _).Should().BeFalse();

        var sut = CreateSut();
        sut.ValidateParameters(CreateOperator(new() { ["MinGap"] = "1,000" })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new() { ["MaxGap"] = true })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new() { ["ExpectedCount"] = true })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new() { ["MultiScanCount"] = false })).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlaceRejectConflictsAndAllowExtraInjectedKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["points"] = new List<Position> { new(0, 0), new(10, 0) },
            ["Direction"] = "Horizontal",
            ["MinGap"] = 5.0,
            ["__spatial_context__"] = new object()
        };

        GapMeasurementCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Points");
        inputs.Should().NotContainKey("points");
        inputs.Should().ContainKey("Direction");
        inputs.Should().ContainKey("MinGap");
        inputs.Should().ContainKey("__spatial_context__");

        var imageConflict = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };
        GapMeasurementCore.TryNormalizeInputPorts(imageConflict, out var imgErr).Should().BeFalse();
        imgErr.Should().Contain("Image");

        var pointsConflict = new Dictionary<string, object>
        {
            ["Points"] = new object(),
            ["points"] = new object()
        };
        GapMeasurementCore.TryNormalizeInputPorts(pointsConflict, out var ptErr).Should().BeFalse();
        ptErr.Should().Contain("Points");
    }

    [Fact]
    public async Task ExecuteAsync_PurePointsMode_WithExtraInjectedKeys_ShouldSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new() { ["Direction"] = "Horizontal" });
        var inputs = new Dictionary<string, object>
        {
            ["points"] = new List<Position> { new(10, 5), new(30, 5), new(50, 5) },
            ["Direction"] = "Horizontal",
            ["MinGap"] = 10.0,
            ["__spatial_context__"] = "injected-context"
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject.Should().Equal(20.0, 20.0);
        inputs.Should().ContainKey("Points");
        inputs.Should().ContainKey("__spatial_context__");
    }

    [Fact]
    public void BisectLineSegment_ShouldSplitWideSegmentsIntoBoundedContiguousSubSegments()
    {
        var single = GapMeasurementCore.BisectLineSegment(10, 20, 510, 20);
        single.Should().ContainSingle();
        single[0].Should().Be(new GapLineSegment(10, 20, 510, 20));

        var wide = GapMeasurementCore.BisectLineSegment(0, 10, 20000, 10);
        wide.Count.Should().BeGreaterThan(1);
        wide[0].X1.Should().Be(0);
        wide[^1].X2.Should().Be(20000);
        wide.Should().OnlyContain(s =>
            Math.Abs((long)s.X2 - s.X1) <= GapMeasurementCore.MaxDirectLineSpan &&
            Math.Abs((long)s.Y2 - s.Y1) <= GapMeasurementCore.MaxDirectLineSpan);
        for (var i = 1; i < wide.Count; i++)
        {
            wide[i].X1.Should().Be(wide[i - 1].X2);
            wide[i].Y1.Should().Be(wide[i - 1].Y2);
        }
    }

    private static GapMeasurementOperator CreateSut() =>
        new(Substitute.For<ILogger<GapMeasurementOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("GapCore", OperatorType.GapMeasurement, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    [Fact]
    public void AnalyzeProfileFeatures_OnWide20000PxProfile_ShouldNotSwallowNarrowStripes()
    {
        var profile = new double[20_000];
        for (var x = 18_200; x < 18_210; x++) profile[x] = 172.5;
        for (var x = 18_230; x < 18_240; x++) profile[x] = 172.5;
        for (var x = 18_260; x < 18_270; x++) profile[x] = 172.5;

        var analysis = GapMeasurementCore.AnalyzeProfileFeatures(profile, robustMode: true);

        analysis.Gaps.Should().HaveCount(2);
        analysis.Gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);
    }

    [Fact]
    public void AnalyzeProfileFeatures_OnContinuousErfStepEdges_ShouldLocateSubpixelEdgesAndGapWithin005Px()
    {
        const double firstLeft = 12.37;
        const double firstRight = 28.63;
        const double secondLeft = 47.00;
        const double secondRight = 63.42;
        const double expectedGap = secondLeft - firstRight; // 18.37 px

        var profile = new double[100];
        var invDenom = 1.0 / (0.6 * Math.Sqrt(2.0));
        for (var i = 0; i < profile.Length; i++)
        {
            var stripe1 = (0.5 * (1.0 + ApproximateErf((i - firstLeft) * invDenom))) -
                          (0.5 * (1.0 + ApproximateErf((i - firstRight) * invDenom)));
            var stripe2 = (0.5 * (1.0 + ApproximateErf((i - secondLeft) * invDenom))) -
                          (0.5 * (1.0 + ApproximateErf((i - secondRight) * invDenom)));
            profile[i] = 30.0 + (190.0 * (stripe1 + stripe2));
        }

        var analysis = GapMeasurementCore.AnalyzeProfileFeatures(profile, robustMode: false);

        analysis.FeaturePositions.Should().HaveCount(4);
        Math.Abs(analysis.FeaturePositions[0] - firstLeft).Should().BeLessThan(0.05);
        Math.Abs(analysis.FeaturePositions[1] - firstRight).Should().BeLessThan(0.05);
        Math.Abs(analysis.FeaturePositions[2] - secondLeft).Should().BeLessThan(0.05);
        Math.Abs(analysis.FeaturePositions[3] - secondRight).Should().BeLessThan(0.05);
        analysis.Gaps.Should().ContainSingle();
        Math.Abs(analysis.Gaps[0] - expectedGap).Should().BeLessThan(0.05);
    }

    [Fact]
    public void FilterAndSummarizeGaps_WhenEarlyOutlierPresentWithExpectedCount_ShouldRejectOutlierBeforeTaking()
    {
        double[] rawGaps = [85.0, 22.0, 22.05, 21.95, 22.02];

        var summary = GapMeasurementCore.FilterAndSummarizeGaps(
            rawGaps,
            minGapFilter: 0.0,
            maxGapFilter: 0.0,
            expectedCount: 4,
            robustMode: true,
            outlierSigmaK: 3.0);

        summary.Count.Should().Be(4);
        summary.Gaps.Should().OnlyContain(g => Math.Abs(g - 22.0) < 0.2);
    }

    [Fact]
    public void ApplyGapOutlierFilter_WhenMadIsZeroAndQ65CrossesOne_ShouldAvoidCliffCollapse()
    {
        // 5 zeros + 3 values at +1.05 + 1 gross outlier: MAD == 0, q65Index = floor(8 * 0.65) = 5 -> q65 = 1.05 > 1.0.
        double[] slightlyOverOne = [20.0, 20.0, 20.0, 20.0, 20.0, 21.05, 21.05, 21.05, 55.0];

        var filtered = GapMeasurementCore.ApplyGapOutlierFilter(slightlyOverOne, sigmaK: 3.0);

        filtered.Should().HaveCount(8);
        filtered.Should().NotContain(55.0);
    }

    private static double ApproximateErf(double x)
    {
        var sign = x < 0.0 ? -1.0 : 1.0;
        var ax = Math.Abs(x);
        var t = 1.0 / (1.0 + (0.3275911 * ax));
        var y = 1.0 - (((((((((1.061405429 * t) - 1.453152027) * t) + 1.421413741) * t) - 0.284496736) * t) + 0.254829592) * t * Math.Exp(-(ax * ax)));
        return sign * y;
    }
}
