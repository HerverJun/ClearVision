using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class WidthMeasurementCoreTests
{
    [Fact]
    public void ResolveScanConfig_WithOnlySampleCount_ShouldInheritMultiScanCount()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["SampleCount"] = 36
        });

        var config = WidthMeasurementCore.ResolveScanConfig(op);

        config.SampleCount.Should().Be(36);
        config.MultiScanCount.Should().Be(36);
        config.HasExplicitSampleCount.Should().BeTrue();
        config.HasExplicitMultiScanCount.Should().BeFalse();
    }

    [Fact]
    public void ResolveScanConfig_WithLegacyNumSamples_ShouldFallbackWhenSampleCountAbsent()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["NumSamples"] = 40
        });

        var config = WidthMeasurementCore.ResolveScanConfig(op);

        config.SampleCount.Should().Be(40);
        config.MultiScanCount.Should().Be(40);
    }

    [Fact]
    public void ResolveScanConfig_WithExplicitSampleCountAndMultiScanCount_ShouldNotClampOutOfRangeValues()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["SampleCount"] = 5,
            ["MultiScanCount"] = 300
        });

        var config = WidthMeasurementCore.ResolveScanConfig(op);

        config.SampleCount.Should().Be(5);
        config.MultiScanCount.Should().Be(300);

        var validation = WidthMeasurementCore.ValidateParameters("ManualLines", config, "Perpendicular", 0.0, 3.0, 0);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(error => error.Contains("SampleCount"));
    }

    [Fact]
    public void ResolveScanConfig_WithExplicitZeroSampleCount_ShouldNotFallbackToLegacyNumSamples()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["SampleCount"] = 0,
            ["NumSamples"] = 32
        });

        var config = WidthMeasurementCore.ResolveScanConfig(op);

        config.SampleCount.Should().Be(0);
        var validation = WidthMeasurementCore.ValidateParameters("ManualLines", config, "Perpendicular", 0.0, 3.0, 0);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ResolveScanConfig_WithJsonElementNumbers_ShouldParseAccurately()
    {
        using var doc = JsonDocument.Parse("""{"sample": 28, "multi": 48}""");
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["SampleCount"] = doc.RootElement.GetProperty("sample").Clone(),
            ["MultiScanCount"] = doc.RootElement.GetProperty("multi").Clone()
        });

        var config = WidthMeasurementCore.ResolveScanConfig(op);

        config.SampleCount.Should().Be(28);
        config.MultiScanCount.Should().Be(48);
    }

    [Theory]
    [InlineData("InvalidMode", 24, 24, "Perpendicular", 0.0, 3.0, 0, false)]
    [InlineData("ManualLines", 9, 24, "Perpendicular", 0.0, 3.0, 0, false)]
    [InlineData("ManualLines", 24, 257, "Perpendicular", 0.0, 3.0, 0, false)]
    [InlineData("ManualLines", 32, 24, "Perpendicular", 0.0, 3.0, 0, false)]
    [InlineData("ManualLines", 24, 24, "Diagonal", 0.0, 3.0, 0, false)]
    [InlineData("ManualLines", 24, 24, "Custom", 181.0, 3.0, 0, false)]
    [InlineData("ManualLines", 24, 24, "Perpendicular", 360.0, 3.0, 0, true)]
    [InlineData("ManualLines", 24, 24, "Perpendicular", 0.0, 0.4, 0, false)]
    [InlineData("ManualLines", 24, 24, "Perpendicular", 0.0, 3.0, 25, false)]
    [InlineData("AutoEdge", 24, 32, "Custom", -45.0, 3.0, 16, true)]
    public void ValidateParameters_ShouldEnforceSemanticAndRangeContracts(
        string mode,
        int sampleCount,
        int multiScanCount,
        string direction,
        double customAngle,
        double outlierSigmaK,
        int minValidSamples,
        bool expectedValid)
    {
        var config = new WidthScanConfig(sampleCount, multiScanCount, true, true);

        var result = WidthMeasurementCore.ValidateParameters(
            mode,
            config,
            direction,
            customAngle,
            outlierSigmaK,
            minValidSamples);

        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void ValidateParameters_ViaOperator_ShouldRejectStringInfinityNaNAndMalformedInts()
    {
        var sut = new WidthMeasurementOperator(Substitute.For<ILogger<WidthMeasurementOperator>>());

        var infSigma = CreateOperator(new Dictionary<string, object>
        {
            ["OutlierSigmaK"] = "Infinity"
        });
        sut.ValidateParameters(infSigma).IsValid.Should().BeFalse();

        var nanCustomAngle = CreateOperator(new Dictionary<string, object>
        {
            ["Direction"] = "Custom",
            ["CustomAngle"] = "NaN"
        });
        sut.ValidateParameters(nanCustomAngle).IsValid.Should().BeFalse();

        var badSampleCount = CreateOperator(new Dictionary<string, object>
        {
            ["SampleCount"] = "not-an-int"
        });
        sut.ValidateParameters(badSampleCount).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryBuildCaliperScanSegment_ShouldExtendMarginsBeyondReferenceEndpoints()
    {
        var ok = WidthMeasurementCore.TryBuildCaliperScanSegment(
            new Position(50.0, 40.0),
            new Position(100.0, 40.0),
            out var segment);

        ok.Should().BeTrue();
        segment.SegmentLength.Should().BeApproximately(50.0, 1e-9);
        segment.ScanStart.X.Should().BeLessThan(46.0);
        segment.ScanEnd.X.Should().BeGreaterThan(104.0);
        segment.ExpectedStartPos.Should().BeGreaterThan(0.0);
        segment.ExpectedEndPos.Should().BeLessThan(segment.ProfileSampleCount - 1);
        (segment.ExpectedEndPos - segment.ExpectedStartPos).Should().BeGreaterThan(100.0);
    }

    [Fact]
    public void TryBuildCaliperScanSegment_WithTooShortSegment_ShouldReturnFalse()
    {
        var ok = WidthMeasurementCore.TryBuildCaliperScanSegment(
            new Position(10.0, 10.0),
            new Position(13.5, 10.0),
            out _);

        ok.Should().BeFalse();
    }

    [Fact]
    public void TrySelectBestEdgePair_WithInternalScratchEdges_ShouldPairOuterTrueEdgesInsteadOfAdjacentScratch()
    {
        var edges = new List<IndustrialCaliperEdge>
        {
            new(30.0, 95.0, IndustrialCaliperPolarity.DarkToLight),
            new(110.0, 50.0, IndustrialCaliperPolarity.LightToDark),
            new(120.0, 50.0, IndustrialCaliperPolarity.DarkToLight),
            new(230.0, 95.0, IndustrialCaliperPolarity.LightToDark)
        };

        var ok = WidthMeasurementCore.TrySelectBestEdgePair(
            edges,
            expectedStartPos: 30.0,
            expectedEndPos: 230.0,
            out var pair);

        ok.Should().BeTrue();
        pair.First.Position.Should().Be(30.0);
        pair.Second.Position.Should().Be(230.0);
    }

    [Fact]
    public void TrySelectBestEdgePair_WithExternalBackgroundEdge_ShouldPreferReferenceAnchoredPairOverWidestPair()
    {
        var edges = new List<IndustrialCaliperEdge>
        {
            new(4.0, 100.0, IndustrialCaliperPolarity.DarkToLight),
            new(30.0, 100.0, IndustrialCaliperPolarity.DarkToLight),
            new(230.0, 100.0, IndustrialCaliperPolarity.LightToDark)
        };

        var ok = WidthMeasurementCore.TrySelectBestEdgePair(
            edges,
            expectedStartPos: 30.0,
            expectedEndPos: 230.0,
            out var pair);

        ok.Should().BeTrue();
        pair.First.Position.Should().Be(30.0);
        pair.Second.Position.Should().Be(230.0);
    }

    [Fact]
    public void TrySelectBestEdgePair_WithShiftedStrongObjectInsideWideCorridor_ShouldBeatWeakBoundaryNoise()
    {
        var edges = new List<IndustrialCaliperEdge>
        {
            new(30.0, 15.0, IndustrialCaliperPolarity.DarkToLight),
            new(80.0, 125.0, IndustrialCaliperPolarity.DarkToLight),
            new(150.0, 125.0, IndustrialCaliperPolarity.LightToDark),
            new(230.0, 15.0, IndustrialCaliperPolarity.LightToDark)
        };

        var ok = WidthMeasurementCore.TrySelectBestEdgePair(
            edges,
            expectedStartPos: 30.0,
            expectedEndPos: 230.0,
            out var pair);

        ok.Should().BeTrue();
        pair.First.Position.Should().Be(80.0);
        pair.Second.Position.Should().Be(150.0);
    }

    [Fact]
    public void SelectConsistentEdgePairsAcrossScans_ShouldDropOrRealignInvertedPolarityOutlierScan()
    {
        var cleanScan = new List<IndustrialCaliperEdge>
        {
            new(40.0, 110.0, IndustrialCaliperPolarity.DarkToLight),
            new(200.0, 110.0, IndustrialCaliperPolarity.LightToDark)
        };
        // Broken right edge causes naive pairing to pick LightToDark(10) -> DarkToLight(40) inverted polarity
        var invertedScan = new List<IndustrialCaliperEdge>
        {
            new(10.0, 65.0, IndustrialCaliperPolarity.LightToDark),
            new(40.0, 110.0, IndustrialCaliperPolarity.DarkToLight)
        };

        var scanEdges = new IReadOnlyList<IndustrialCaliperEdge>[]
        {
            cleanScan, cleanScan, cleanScan, cleanScan, cleanScan, invertedScan
        };
        var anchors = Enumerable.Repeat((40.0, 200.0), 6).ToArray();

        var selected = WidthMeasurementCore.SelectConsistentEdgePairsAcrossScans(scanEdges, anchors);

        selected.Take(5).Should().OnlyContain(p => p.HasValue && p.Value.First.Position == 40.0 && p.Value.Second.Position == 200.0);
        selected[5].Should().BeNull();
    }

    [Fact]
    public void DetectPhysicalStepEdges_On4xOversampledProfile_ShouldRecoverExactPhysicalWidth()
    {
        const double pitch = 0.25;
        const int count = 281; // 70 px total scan length
        var profile = new double[count];
        for (var i = 0; i < count; i++)
        {
            var x = i * pitch;
            profile[i] = x >= 10.0 && x <= 60.0 ? 230.0 : 20.0;
        }

        var edges = WidthMeasurementCore.DetectPhysicalStepEdges(profile, pitch);
        edges.Should().HaveCount(2);
        ((edges[1].Position - edges[0].Position) * pitch).Should().BeApproximately(50.0, 0.25);
    }

    [Fact]
    public void TrySelectBestEdgePair_WithOnlySamePolarityEdges_ShouldFallbackGracefully()
    {
        var edges = new List<IndustrialCaliperEdge>
        {
            new(28.0, 60.0, IndustrialCaliperPolarity.DarkToLight),
            new(190.0, 65.0, IndustrialCaliperPolarity.DarkToLight)
        };

        var ok = WidthMeasurementCore.TrySelectBestEdgePair(
            edges,
            expectedStartPos: 30.0,
            expectedEndPos: 192.0,
            out var pair);

        ok.Should().BeTrue();
        pair.First.Position.Should().Be(28.0);
        pair.Second.Position.Should().Be(190.0);
    }

    [Fact]
    public void ApplyMadOutlierFilter_WhenMadIsZeroWithIsolatedOutliers_ShouldRejectGrossOutliers()
    {
        double[] widths = [50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 88.0, 15.0];

        var filtered = WidthMeasurementCore.ApplyMadOutlierFilter(widths, sigmaK: 3.0);

        filtered.Should().HaveCount(10);
        filtered.Should().OnlyContain(value => Math.Abs(value - 50.0) < 1e-9);
    }

    [Fact]
    public void ApplyMadOutlierFilter_WhenMadIsZeroWithOneThirdGrossOutliers_ShouldStillRejectAllOutliersAndKeepSubpixelJitter()
    {
        // Regression for P1 defect: 8 x 50.0 + 4 x 90.0 (33.3% outliers) has MAD == 0,
        // and un-trimmed MeanAD = 13.33 -> 13.33 * 1.2533 * 3.0 = 50.13 >= 40 previously kept all 4 outliers!
        double[] oneThirdOutliers = [50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 90.0, 90.0, 90.0, 90.0];
        var filtered = WidthMeasurementCore.ApplyMadOutlierFilter(oneThirdOutliers, sigmaK: 3.0);
        filtered.Should().HaveCount(8);
        filtered.Should().OnlyContain(v => Math.Abs(v - 50.0) < 1e-9);

        // Also verify legitimate subpixel quantization jitter around 50.0 is preserved while gross outliers are rejected
        double[] withSubpixelJitter = [50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.0, 50.12, 49.90, 90.0, 90.0, 90.0];
        var filteredJitter = WidthMeasurementCore.ApplyMadOutlierFilter(withSubpixelJitter, sigmaK: 3.0);
        filteredJitter.Should().HaveCount(9);
        filteredJitter.Should().OnlyContain(v => Math.Abs(v - 50.0) < 0.25);
    }

    [Fact]
    public void ApplyMadOutlierFilter_WhenAllSamplesIdentical_ShouldKeepAllSamples()
    {
        double[] widths = [50.0, 50.0, 50.0, 50.0, 50.0];

        var filtered = WidthMeasurementCore.ApplyMadOutlierFilter(widths, sigmaK: 3.0);

        filtered.Should().HaveCount(5);
    }

    [Fact]
    public void ComputeSummary_ShouldComputeValidSampleRateAgainstPlannedScanCount()
    {
        double[] rawWidths = [50.0, 50.1, 49.9, 50.0, 50.2, 49.8, 50.0, 50.0, 95.0, 12.0];

        var summary = WidthMeasurementCore.ComputeSummary(
            rawWidths,
            plannedScanCount: 12,
            robustMode: true,
            outlierSigmaK: 3.0);

        summary.ValidSampleCount.Should().Be(8);
        summary.ValidSampleRate.Should().BeApproximately(8.0 / 12.0, 1e-9);
        summary.Confidence.Should().BeApproximately(8.0 / 12.0, 1e-9);
        summary.MeanWidth.Should().BeApproximately(50.0, 0.05);
        summary.MaxWidth.Should().BeLessThan(51.0);
        summary.MinWidth.Should().BeGreaterThan(49.0);
    }

    [Fact]
    public void BuildReferenceScanPairs_ShouldSupportPerpendicularAndBidirectionalCustomDirections()
    {
        var line1 = new LineData(50f, 20f, 50f, 120f);
        var line2 = new LineData(100f, 20f, 100f, 120f);

        var perpendicular = WidthMeasurementCore.BuildReferenceScanPairs(line1, line2, 11, "Perpendicular", 0.0);
        perpendicular.Should().HaveCount(11);
        perpendicular.Should().OnlyContain(pair => Math.Abs(pair.ReferenceWidth - 50.0) < 1e-6);

        var custom45 = WidthMeasurementCore.BuildReferenceScanPairs(line1, line2, 11, "Custom", 45.0);
        custom45.Should().HaveCount(11);
        custom45.Should().OnlyContain(pair => Math.Abs(pair.ReferenceWidth - (50.0 * Math.Sqrt(2.0))) < 1e-6);

        // Reversed line order (Line1 on right x=100, Line2 on left x=50) with CustomAngle=45 deg must still intersect bidirectionally
        var reversedCustom45 = WidthMeasurementCore.BuildReferenceScanPairs(line2, line1, 11, "Custom", 45.0);
        reversedCustom45.Should().HaveCount(11);
        reversedCustom45.Should().OnlyContain(pair => Math.Abs(pair.ReferenceWidth - (50.0 * Math.Sqrt(2.0))) < 1e-6);

        var parallelRay = WidthMeasurementCore.BuildReferenceScanPairs(line1, line2, 11, "Custom", 90.0);
        parallelRay.Should().BeEmpty();
    }

    [Fact]
    public void WidthMeasurementOperator_Metadata_ShouldDeclareGenerationDependenciesAndParameterRules()
    {
        var operatorType = typeof(WidthMeasurementOperator);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(WidthMeasurementCore));
        dependencies.Should().Contain(typeof(CaliperMeasurementEngine));
        dependencies.Should().Contain(typeof(IndustrialCaliperKernel));
        dependencies.Should().Contain(typeof(MeasurementStatisticsHelper));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(rule => rule.Parameter, StringComparer.OrdinalIgnoreCase);

        rules.Should().ContainKey("CustomAngle");
        rules["CustomAngle"].DisabledWhenAll.Should().Contain("Direction!=Custom");
        rules["CustomAngle"].HiddenWhenAll.Should().Contain("Direction!=Custom");
        rules["CustomAngle"].IgnoredWhenAll.Should().Contain("Direction!=Custom");

        rules.Should().ContainKey("OutlierSigmaK");
        rules["OutlierSigmaK"].DisabledWhenAll.Should().Contain("RobustMode==false");
        rules["OutlierSigmaK"].HiddenWhenAll.Should().Contain("RobustMode==false");
        rules["OutlierSigmaK"].IgnoredWhenAll.Should().Contain("RobustMode==false");
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("WidthCore", OperatorType.WidthMeasurement, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
