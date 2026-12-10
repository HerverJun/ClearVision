using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CaliperMeasurementEngineTests
{
    [Fact]
    public void ComputeTrimmedMean_WithLocalizedGlareSpikes_ShouldRejectOutliers()
    {
        var samples = new double[] { 60, 61, 59, 60, 62, 58, 60, 61, 255, 255 };
        var rawMean = CaliperMeasurementEngine.ComputeTrimmedMean(samples, trimRatio: 0.0);
        var trimmed = CaliperMeasurementEngine.ComputeTrimmedMean(samples, trimRatio: 0.2);

        rawMean.Should().BeGreaterThan(95.0);
        trimmed.Should().BeApproximately(60.1667, 0.5);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.5)]
    [InlineData(6.0)]
    public void BuildStepNormalizedGaussianDerivativeKernel_ShouldYieldUnitResponseOnStepEdge(double sigmaSamples)
    {
        var kernel = CaliperMeasurementEngine.BuildStepNormalizedGaussianDerivativeKernel(sigmaSamples);
        var radius = (kernel.Length - 1) / 2;

        // Unit step edge: 0 for idx < 50, 100 for idx >= 50
        var profile = new double[100];
        for (var i = 50; i < profile.Length; i++)
        {
            profile[i] = 100.0;
        }

        double maxResponse = 0.0;
        for (var i = radius; i < profile.Length - radius; i++)
        {
            double acc = 0.0;
            for (var k = -radius; k <= radius; k++)
            {
                acc += profile[i - k] * kernel[k + radius];
            }

            if (acc > maxResponse)
            {
                maxResponse = acc;
            }
        }

        // Exact unit-step normalization: peak response for a 100-gray step edge should be ~100 regardless of sigma
        maxResponse.Should().BeInRange(90.0, 105.0);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.25)]
    public void DetectEdgesGaussianDerivative_ShouldBePitchInvariantAndSubpixelAccurate(double pitchPx)
    {
        const double xLeft = 48.35;
        const double xRight = 108.65;
        const double expectedWidth = xRight - xLeft; // 60.30 px

        var profile = BuildSupersampledStripeProfile(lengthPx: 160.0, pitchPx, xLeft, xRight, bg: 60.0, fg: 160.0);
        var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(EdgeThreshold: 18.0, Polarity: "Both", SigmaPx: 1.4, SamplePitchPx: pitchPx));

        edges.Should().HaveCount(2);
        edges[0].Polarity.Should().Be(CaliperEdgePolarity.DarkToLight);
        edges[1].Polarity.Should().Be(CaliperEdgePolarity.LightToDark);
        edges[0].Strength.Should().BeGreaterThan(80.0);
        edges[1].Strength.Should().BeGreaterThan(80.0);
        (edges[1].PhysicalPositionPx - edges[0].PhysicalPositionPx).Should().BeApproximately(expectedWidth, 0.12);
        edges[0].ResidualRmse.Should().BeGreaterThanOrEqualTo(0.0);
        edges[0].Ambiguous.Should().BeFalse();
    }

    [Fact]
    public void DetectEdgesGaussianDerivative_ShouldRespectPolarityFilter()
    {
        var profile = BuildSupersampledStripeProfile(160.0, 1.0, 45.0, 105.0, 50.0, 170.0);

        var d2l = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(18.0, "DarkToLight", 1.2, 1.0));
        var l2d = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(18.0, "LightToDark", 1.2, 1.0));

        d2l.Should().ContainSingle(e => e.Polarity == CaliperEdgePolarity.DarkToLight);
        l2d.Should().ContainSingle(e => e.Polarity == CaliperEdgePolarity.LightToDark);
    }

    [Fact]
    public void DetectEdgesGaussianDerivative_WithLowContrastAndNoise_ShouldRecoverBothEdges()
    {
        var profile = BuildSupersampledStripeProfile(160.0, 1.0, 50.2, 110.5, 90.0, 130.0);
        var rng = new Random(20261210);
        for (var i = 0; i < profile.Length; i++)
        {
            var u1 = 1.0 - rng.NextDouble();
            var u2 = 1.0 - rng.NextDouble();
            var gauss = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
            profile[i] += gauss * 3.0;
        }

        var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(18.0, "Both", 1.8, 1.0));

        edges.Should().HaveCount(2);
        (edges[1].PhysicalPositionPx - edges[0].PhysicalPositionPx).Should().BeApproximately(60.3, 0.35);
    }

    [Fact]
    public void DetectEdgesGaussianDerivative_WithNearbyEqualPeak_ShouldFlagAmbiguous()
    {
        // Two equal-strength DarkToLight steps 5 px apart
        var profile = new double[120];
        for (var i = 0; i < profile.Length; i++)
        {
            if (i >= 55)
            {
                profile[i] = 200.0;
            }
            else if (i >= 50)
            {
                profile[i] = 100.0;
            }
            else
            {
                profile[i] = 0.0;
            }
        }

        var edges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(18.0, "DarkToLight", 1.0, 1.0));

        edges.Should().HaveCount(2);
        edges.Should().OnlyContain(e => e.Ambiguous);
    }

    [Fact]
    public void DetectEdgesGaussianDerivative_WhenCancelled_ShouldThrowOperationCanceledException()
    {
        var profile = BuildSupersampledStripeProfile(160.0, 1.0, 50.0, 110.0, 40.0, 180.0);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Action act = () => CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(18.0, "Both", 1.2, 1.0),
            cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void SelectSingleEdges_ShouldSupportAllSelectionModes()
    {
        var edges = new List<CaliperDetectedEdge>
        {
            new(20, 20, 45, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(52, 52, 95, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false),
            new(90, 90, 60, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false)
        };

        CaliperMeasurementEngine.SelectSingleEdges(edges, "First", 1, 50).Single().PhysicalPositionPx.Should().Be(20);
        CaliperMeasurementEngine.SelectSingleEdges(edges, "Last", 1, 50).Single().PhysicalPositionPx.Should().Be(90);
        CaliperMeasurementEngine.SelectSingleEdges(edges, "Strongest", 1, 50).Single().PhysicalPositionPx.Should().Be(52);
        CaliperMeasurementEngine.SelectSingleEdges(edges, "ClosestToCenter", 1, 50).Single().PhysicalPositionPx.Should().Be(52);
        CaliperMeasurementEngine.SelectSingleEdges(edges, "All", 1, 50).Should().HaveCount(3);
    }

    [Fact]
    public void BuildScoredPairs_WithInternalScratch_ShouldSkipScratchAndLockTruePair()
    {
        // True bright part: D2L at 40, L2D at 100 (width 60)
        // Internal dark scratch: L2D at 62, D2L at 66
        var edges = new List<CaliperDetectedEdge>
        {
            new(40, 40, 95, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(62, 62, 55, CaliperEdgePolarity.LightToDark, 0.2, 0.08, false),
            new(66, 66, 55, CaliperEdgePolarity.DarkToLight, 0.2, 0.08, false),
            new(100, 100, 95, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false)
        };

        var pairs = CaliperMeasurementEngine.BuildScoredPairs(
            edges,
            new CaliperPairSelectionOptions(
                PairDirection: "positive_to_negative",
                PairSelect: "BestScore",
                ExpectedCount: 1,
                ExpectedWidthPx: 60.0,
                MinWidthPx: 30.0,
                MaxWidthPx: 90.0,
                ScanCenterPx: 70.0));

        pairs.Should().ContainSingle();
        pairs[0].FirstIndex.Should().Be(0);
        pairs[0].SecondIndex.Should().Be(3);
        pairs[0].WidthPx.Should().BeApproximately(60.0, 1e-6);
    }

    [Fact]
    public void BuildScoredPairs_WithOuterGhostReflection_ShouldFilterByWidthAndSelectBest()
    {
        // Outer ghost bar at 15..21 (width 6), true part at 45..105 (width 60)
        var edges = new List<CaliperDetectedEdge>
        {
            new(15, 15, 32, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(21, 21, 32, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false),
            new(45, 45, 90, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(105, 105, 90, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false)
        };

        var pairs = CaliperMeasurementEngine.BuildScoredPairs(
            edges,
            new CaliperPairSelectionOptions(
                PairDirection: "positive_to_negative",
                PairSelect: "BestScore",
                ExpectedCount: 1,
                ExpectedWidthPx: 60.0,
                MinWidthPx: 25.0,
                MaxWidthPx: 95.0,
                ScanCenterPx: 75.0));

        pairs.Should().ContainSingle();
        pairs[0].FirstIndex.Should().Be(2);
        pairs[0].SecondIndex.Should().Be(3);
        pairs[0].WidthPx.Should().BeApproximately(60.0, 1e-6);
    }

    [Fact]
    public void BuildScoredPairs_WithTwoNonOverlappingPairs_ShouldRespectExpectedCountAndSelectionModes()
    {
        var edges = new List<CaliperDetectedEdge>
        {
            new(20, 20, 60, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(50, 50, 60, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false),
            new(90, 90, 95, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(120, 120, 95, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false)
        };

        var twoPairs = CaliperMeasurementEngine.BuildScoredPairs(
            edges,
            new CaliperPairSelectionOptions("positive_to_negative", "Strongest", 2, 30.0, 15.0, 45.0, 70.0));
        twoPairs.Should().HaveCount(2);
        twoPairs[0].FirstIndex.Should().Be(2);
        twoPairs[1].FirstIndex.Should().Be(0);

        var lastPair = CaliperMeasurementEngine.BuildScoredPairs(
            edges,
            new CaliperPairSelectionOptions("positive_to_negative", "Last", 1, 0.0, 15.0, 45.0, 70.0));
        lastPair.Should().ContainSingle();
        lastPair[0].FirstIndex.Should().Be(2);
        lastPair[0].SecondIndex.Should().Be(3);
    }

    [Fact]
    public void BuildScoredPairs_ShouldRejectNestedAndCrossingIntervalOverlaps()
    {
        // Edges at 20, 50, 90, 120 with outer endpoints strongest (100) and inner edges weaker (60).
        // Selecting (20, 120) must block nested span (50, 90) so internal scratches cannot form a second pair.
        var edges = new List<CaliperDetectedEdge>
        {
            new(20, 20, 100, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(50, 50, 60, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false),
            new(90, 90, 60, CaliperEdgePolarity.DarkToLight, 0.1, 0.05, false),
            new(120, 120, 100, CaliperEdgePolarity.LightToDark, 0.1, 0.05, false)
        };

        var pairs = CaliperMeasurementEngine.BuildScoredPairs(
            edges,
            new CaliperPairSelectionOptions(
                PairDirection: "any",
                PairSelect: "Strongest",
                ExpectedCount: 2,
                ExpectedWidthPx: 0.0,
                MinWidthPx: 0.0,
                MaxWidthPx: 0.0,
                ScanCenterPx: 70.0));

        pairs.Should().ContainSingle();
        pairs[0].FirstIndex.Should().Be(0);
        pairs[0].SecondIndex.Should().Be(3);
        pairs[0].WidthPx.Should().BeApproximately(100.0, 1e-6);
    }

    private static double[] BuildSupersampledStripeProfile(
        double lengthPx,
        double pitchPx,
        double xLeft,
        double xRight,
        double bg,
        double fg)
    {
        var count = (int)Math.Round(lengthPx / pitchPx) + 1;
        var profile = new double[count];
        const int ss = 16;
        for (var i = 0; i < count; i++)
        {
            var center = i * pitchPx;
            double sum = 0.0;
            for (var s = 0; s < ss; s++)
            {
                var x = center - (0.5 * pitchPx) + (((s + 0.5) / ss) * pitchPx);
                sum += (x >= xLeft && x <= xRight) ? fg : bg;
            }

            profile[i] = sum / ss;
        }

        return profile;
    }
}
