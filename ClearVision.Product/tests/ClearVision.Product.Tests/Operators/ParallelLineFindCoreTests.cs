using System.Collections;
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
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ParallelLineFindCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldMatchDefaultsDependenciesParameterRulesAndImageContract()
    {
        var meta = typeof(ParallelLineFindOperator).GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        Assert.NotNull(meta);
        Assert.Equal("1.1.0", meta!.Version);

        var dependencies = typeof(ParallelLineFindOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(ParallelLineFindCore), dependencies);
        Assert.Contains(typeof(ParallelLineFindImageContractProvider), dependencies);
        Assert.Contains(typeof(OperatorImageDepthHelper), dependencies);

        var rules = typeof(ParallelLineFindOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        Assert.Equal(4, rules.Length);
        Assert.Equal(rules.Length, rules.Select(r => r.Parameter).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var metadata = new OperatorMetadataScanner().Scan().Single(m => m.Type == OperatorType.ParallelLineFind);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("parallel-defaults", OperatorType.ParallelLineFind, 0, 0);
        Assert.True(ParallelLineFindCore.TryResolveParameters(op, out var resolved, out var error), error);
        Assert.Equal(byName["InputMode"].DefaultValue?.ToString(), resolved.CanonicalInputMode);
        Assert.Equal(Convert.ToDouble(byName["AngleTolerance"].DefaultValue, CultureInfo.InvariantCulture), resolved.AngleTolerance);
        Assert.Equal(Convert.ToDouble(byName["MinLength"].DefaultValue, CultureInfo.InvariantCulture), resolved.MinLength);
        Assert.Equal(Convert.ToDouble(byName["MinDistance"].DefaultValue, CultureInfo.InvariantCulture), resolved.MinDistance);
        Assert.Equal(Convert.ToDouble(byName["MaxDistance"].DefaultValue, CultureInfo.InvariantCulture), resolved.MaxDistance);
        Assert.Equal(Convert.ToDouble(byName["MinOverlapRatio"].DefaultValue, CultureInfo.InvariantCulture), resolved.MinOverlapRatio);
        Assert.Equal(Convert.ToDouble(byName["CannyLowThreshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.CannyLowThreshold);
        Assert.Equal(Convert.ToDouble(byName["CannyHighThreshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.CannyHighThreshold);
        Assert.Equal(Convert.ToInt32(byName["HoughThreshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.HoughThreshold);
        Assert.Equal(Convert.ToDouble(byName["MaxLineGap"].DefaultValue, CultureInfo.InvariantCulture), resolved.MaxLineGap);

        var imageStates = ResolveStateMap(metadata, new Dictionary<string, object?> { ["InputMode"] = "Image" });
        AssertActive(imageStates["CannyLowThreshold"]);
        AssertActive(imageStates["CannyHighThreshold"]);
        AssertActive(imageStates["HoughThreshold"]);
        AssertActive(imageStates["MaxLineGap"]);

        var externalStates = ResolveStateMap(metadata, new Dictionary<string, object?> { ["InputMode"] = "ExternalLines" });
        AssertInactive(externalStates["CannyLowThreshold"]);
        AssertInactive(externalStates["CannyHighThreshold"]);
        AssertInactive(externalStates["HoughThreshold"]);
        AssertInactive(externalStates["MaxLineGap"]);

        var contract = Assert.Single(metadata.ImageInputContracts);
        Assert.Equal("Image", contract.InputPort);
        Assert.Equal(new[] { "CV_8U", "CV_16U", "CV_32F" }, contract.SupportedDepths);
        Assert.Equal(new[] { 1, 3, 4 }, contract.SupportedChannels);
        Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

        Assert.All(
            contract.Variants.Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed),
            v => Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, v.InputValuePolicy));
        Assert.All(
            contract.Variants.Where(v => v.Channels == 2 || v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F"),
            v => Assert.Equal(ImageContractAdmission.Rejected, v.Admission));
    }

    [Theory]
    [InlineData(0.0, 20.0, true)]
    [InlineData(20.0, 20.0, true)]
    [InlineData(2.0, 200.0, true)]
    [InlineData(50.0, 10.0, false)]
    [InlineData(20.001, 20.0, false)]
    [InlineData(0.0, 0.0, false)]
    [InlineData(-0.1, 20.0, false)]
    [InlineData(2.0, -5.0, false)]
    [InlineData(2.0, 100000.5, false)]
    public void ValidateParameters_ShouldStrictlyEnforceDistanceBoundsAndOrdering(
        double minDistance,
        double maxDistance,
        bool expectedValid)
    {
        var sut = CreateSut();
        var op = CreateOperator(
            ("MinDistance", minDistance),
            ("MaxDistance", maxDistance));

        Assert.Equal(expectedValid, sut.ValidateParameters(op).IsValid);
    }

    [Theory]
    [InlineData("InputMode", "Auto")]
    [InlineData("InputMode", "")]
    [InlineData("AngleTolerance", -0.01)]
    [InlineData("AngleTolerance", 45.01)]
    [InlineData("AngleTolerance", "NaN")]
    [InlineData("AngleTolerance", "Infinity")]
    [InlineData("AngleTolerance", "∞")]
    [InlineData("MinLength", 0.99)]
    [InlineData("MinLength", 100001.0)]
    [InlineData("MinLength", "NaN")]
    [InlineData("MinDistance", "NaN")]
    [InlineData("MinDistance", "∞")]
    [InlineData("MaxDistance", "Infinity")]
    [InlineData("MaxDistance", "-Infinity")]
    [InlineData("MinOverlapRatio", 0.04)]
    [InlineData("MinOverlapRatio", 1.01)]
    [InlineData("MinOverlapRatio", "-Infinity")]
    [InlineData("CannyLowThreshold", -1.0)]
    [InlineData("CannyLowThreshold", 256.0)]
    [InlineData("CannyHighThreshold", -0.1)]
    [InlineData("CannyHighThreshold", 255.1)]
    [InlineData("HoughThreshold", 0)]
    [InlineData("HoughThreshold", 5001)]
    [InlineData("HoughThreshold", 16.5)]
    [InlineData("HoughThreshold", "16.5")]
    [InlineData("MaxLineGap", -0.5)]
    [InlineData("MaxLineGap", 10001.0)]
    public void ValidateParameters_ShouldRejectOutOfRangeAndNonFiniteParameters(string name, object invalidValue)
    {
        var sut = CreateSut();
        var op = CreateOperator((name, invalidValue));
        Assert.False(sut.ValidateParameters(op).IsValid);

        Assert.False(ParallelLineFindCore.TryParseFiniteDouble(double.NaN, out _));
        Assert.False(ParallelLineFindCore.TryParseFiniteDouble(double.PositiveInfinity, out _));
        Assert.False(ParallelLineFindCore.TryParseFiniteDouble(float.NegativeInfinity, out _));
    }

    [Fact]
    public void TryResolveParameters_ShouldEnforceCannyOrderingInImageModeAndIsolateHiddenParamsInExternalLinesMode()
    {
        var invalidCannyOrder = CreateOperator(
            ("InputMode", "Image"),
            ("CannyLowThreshold", 190.0),
            ("CannyHighThreshold", 120.0));
        Assert.False(ParallelLineFindCore.TryResolveParameters(invalidCannyOrder, out _, out var orderErr));
        Assert.Contains("CannyLowThreshold", orderErr);

        var externalWithDirtyHidden = CreateOperator(
            ("InputMode", "ExternalLines"),
            ("CannyLowThreshold", "NaN"),
            ("CannyHighThreshold", -99.0),
            ("HoughThreshold", 16.75),
            ("MaxLineGap", "Infinity"));
        Assert.True(ParallelLineFindCore.TryResolveParameters(externalWithDirtyHidden, out var resolved, out var extErr), extErr);
        Assert.Equal(ParallelLineInputMode.ExternalLines, resolved.InputMode);
    }

    [Fact]
    public void TryResolveParameters_ShouldSupportExactIntegerFloatsAndBeCultureInvariantUnderTrTr()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            var op = CreateOperator(
                ("InputMode", "image"),
                ("AngleTolerance", "6.5"),
                ("MinLength", "42.25"),
                ("MinDistance", "3.5"),
                ("MaxDistance", "180.75"),
                ("MinOverlapRatio", "0.35"),
                ("CannyLowThreshold", "55.5"),
                ("CannyHighThreshold", "175.25"),
                ("HoughThreshold", 16.0),
                ("MaxLineGap", "12.5"));

            Assert.True(ParallelLineFindCore.TryResolveParameters(op, out var resolved, out var error), error);
            Assert.Equal("Image", resolved.CanonicalInputMode);
            Assert.Equal(6.5, resolved.AngleTolerance, 6);
            Assert.Equal(42.25, resolved.MinLength, 6);
            Assert.Equal(3.5, resolved.MinDistance, 6);
            Assert.Equal(180.75, resolved.MaxDistance, 6);
            Assert.Equal(0.35, resolved.MinOverlapRatio, 6);
            Assert.Equal(16, resolved.HoughThreshold);

            using var jsonDoc = JsonDocument.Parse("""{"hough": 64.0, "badHough": 64.25}""");
            var jsonIntFloatOp = CreateOperator(("HoughThreshold", jsonDoc.RootElement.GetProperty("hough").Clone()));
            Assert.True(ParallelLineFindCore.TryResolveParameters(jsonIntFloatOp, out var jsonResolved, out var jsonErr), jsonErr);
            Assert.Equal(64, jsonResolved.HoughThreshold);

            var jsonFracOp = CreateOperator(("HoughThreshold", jsonDoc.RootElement.GetProperty("badHough").Clone()));
            Assert.False(ParallelLineFindCore.TryResolveParameters(jsonFracOp, out _, out _));

            var commaOp = CreateOperator(("MinDistance", "3,5"));
            Assert.False(ParallelLineFindCore.TryResolveParameters(commaOp, out _, out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ReversedParallelLines_ShouldAlignSameDirectionAndProduceNonTwistedCenterLine()
    {
        var line1 = new LineData(0, 0, 100, 0);
        var reversedLine2 = new LineData(100, 20, 0, 20);

        Assert.True(ParallelLineFindCore.TryComputePairGeometry(line1, reversedLine2, out var geo));
        Assert.Equal(0.0, geo.AngleDifference, 6);
        Assert.Equal(20.0, geo.NormalDistance, 6);
        Assert.Equal(100.0, geo.OverlapLength, 6);
        Assert.Equal(1.0, geo.OverlapRatio, 6);

        // AlignedLine2 must be flipped to (0, 20) -> (100, 20), matching Line1 direction
        Assert.Equal(0f, geo.AlignedLine2.StartX, 3);
        Assert.Equal(20f, geo.AlignedLine2.StartY, 3);
        Assert.Equal(100f, geo.AlignedLine2.EndX, 3);
        Assert.Equal(20f, geo.AlignedLine2.EndY, 3);

        // CenterLine must run cleanly along (0, 10) -> (100, 10) with full 100px length, never collapsing to (50, 10)
        Assert.Equal(0f, geo.CenterLine.StartX, 3);
        Assert.Equal(10f, geo.CenterLine.StartY, 3);
        Assert.Equal(100f, geo.CenterLine.EndX, 3);
        Assert.Equal(10f, geo.CenterLine.EndY, 3);
        Assert.Equal(100f, geo.CenterLine.Length, 3);

        var dot = ((geo.AlignedLine1.EndX - geo.AlignedLine1.StartX) * (geo.AlignedLine2.EndX - geo.AlignedLine2.StartX)) +
                  ((geo.AlignedLine1.EndY - geo.AlignedLine1.StartY) * (geo.AlignedLine2.EndY - geo.AlignedLine2.StartY));
        Assert.True(dot > 0f);
    }

    [Fact]
    public void NearVerticalStraddling90DegreesAndFarFromOrigin_ShouldComputeExactNormalDistanceAndOverlap()
    {
        // Straddling vertical axis (one +0.1 deg, one -0.1 deg) far from origin at X ~ 1500
        var verticalLeft = new LineData(1500.0f, 20.0f, 1500.2f, 140.0f);
        var verticalRight = new LineData(1524.8f, 140.0f, 1525.0f, 20.0f);

        var parameters = DefaultParameters(minDistance: 10.0, maxDistance: 40.0, minLength: 50.0, angleTolerance: 5.0);
        var search = ParallelLineFindCore.FindParallelLines(new[] { verticalLeft, verticalRight }, parameters);

        Assert.True(search.Found);
        Assert.Equal(1, search.PairCount);
        Assert.NotNull(search.BestPair);
        Assert.InRange(search.BestPair!.NormalDistance, 24.5, 25.5);
        Assert.InRange(search.BestPair.OverlapRatio, 0.99, 1.0);
        Assert.InRange(search.BestPair.AngleDifference, 0.0, 0.5);
        Assert.InRange(search.BestPair.CenterLine.MidX, 1512.0f, 1513.0f);
        Assert.InRange(search.BestPair.CenterLine.Length, 119.0f, 121.0f);
    }

    [Fact]
    public void CollinearDisjointAndCrossingSegments_ShouldNeverBeMisclassifiedAsParallelLinePairs()
    {
        // Defect B: Two collinear shifted segments on y = 0 with midpoint distance = 60px and endpoint gap = 20px
        var collinearLeft = new LineData(0, 0, 40, 0);
        var collinearRight = new LineData(60, 0, 100, 0);

        Assert.True(ParallelLineFindCore.TryComputePairGeometry(collinearLeft, collinearRight, out var collinearGeo));
        Assert.Equal(0.0, collinearGeo.NormalDistance, 6);
        Assert.Equal(0.0, collinearGeo.OverlapLength, 6);
        Assert.Equal(0.0, collinearGeo.OverlapRatio, 6);

        // Must be rejected both when [10, 80] includes fake 60px midpoint distance AND even when MinDistance = 0
        var wideRangeParams = DefaultParameters(minDistance: 10.0, maxDistance: 80.0, minLength: 20.0, angleTolerance: 5.0);
        Assert.False(ParallelLineFindCore.FindParallelLines(new[] { collinearLeft, collinearRight }, wideRangeParams).Found);

        var zeroMinParams = DefaultParameters(minDistance: 0.0, maxDistance: 80.0, minLength: 20.0, angleTolerance: 5.0);
        Assert.False(ParallelLineFindCore.FindParallelLines(new[] { collinearLeft, collinearRight }, zeroMinParams).Found);

        // Crossing X-lines with small angle (~4 deg) and midpoint separation 3px >= MinDistance (2px) must also be rejected
        var crossingA = new LineData(0, 0, 200, 0);
        var crossingB = new LineData(0, -4, 200, 10);
        var crossingParams = DefaultParameters(minDistance: 2.0, maxDistance: 50.0, minLength: 40.0, angleTolerance: 6.0);
        Assert.False(ParallelLineFindCore.FindParallelLines(new[] { crossingA, crossingB }, crossingParams).Found);
    }

    [Fact]
    public void PairScoring_ShouldPreferFaceToFaceOverlappingRailsOverDiagonalStaggeredAndTiltedClutterDeterministically()
    {
        // True 20px-wide face-to-face rail pair (length 120, 0 deg, 100% overlap), even when MaxDistance is huge (1000)
        var trueRail1 = new LineData(20, 40, 140, 40);
        var trueRail2Reversed = new LineData(140, 60, 20, 60);

        // Diagonal barely-overlapping parallel lines near midpoint of [2, 1000] (distance 500, 28% overlap)
        var staggered1 = new LineData(20, 200, 120, 200);
        var staggered2 = new LineData(92, 700, 192, 700);

        // Tilted pair (~4.4 deg) with slightly longer segments
        var tilted1 = new LineData(20, 300, 150, 300);
        var tilted2 = new LineData(20, 330, 150, 340);

        // Completely disjoint parallel pair (0 overlap)
        var disjoint1 = new LineData(10, 800, 80, 800);
        var disjoint2 = new LineData(150, 830, 220, 830);

        var parameters = DefaultParameters(minDistance: 2.0, maxDistance: 1000.0, minLength: 40.0, angleTolerance: 6.0);

        var forwardOrder = new[] { staggered1, staggered2, tilted1, tilted2, disjoint1, disjoint2, trueRail1, trueRail2Reversed };
        var reversedOrder = new[]
        {
            trueRail2Reversed,
            disjoint2,
            tilted2,
            staggered2,
            new LineData(trueRail1.EndX, trueRail1.EndY, trueRail1.StartX, trueRail1.StartY),
            tilted1,
            staggered1,
            disjoint1
        };

        var resultA = ParallelLineFindCore.FindParallelLines(forwardOrder, parameters);
        var resultB = ParallelLineFindCore.FindParallelLines(reversedOrder, parameters);

        Assert.True(resultA.Found);
        Assert.True(resultB.Found);
        Assert.Equal(20.0, resultA.BestPair!.NormalDistance, 5);
        Assert.Equal(0.0, resultA.BestPair.AngleDifference, 5);
        Assert.Equal(1.0, resultA.BestPair.OverlapRatio, 5);
        Assert.Equal(resultA.BestPair.NormalDistance, resultB.BestPair!.NormalDistance, 6);
        Assert.Equal(resultA.BestPair.Score, resultB.BestPair.Score, 9);
    }

    [Fact]
    public void BuildOutputDictionary_AndTryResolveExternalLines_ShouldMaintainConsistentSchemaAndFailClosedOnMalformedLines()
    {
        var parameters = DefaultParameters(minDistance: 5.0, maxDistance: 100.0, minLength: 30.0, angleTolerance: 5.0);

        var emptySearch = ParallelLineFindCore.FindParallelLines(Array.Empty<LineData>(), parameters);
        var foundSearch = ParallelLineFindCore.FindParallelLines(
            new[] { new LineData(10, 20, 110, 20), new LineData(110, 50, 10, 50) },
            parameters);

        var emptyDict = ParallelLineFindCore.BuildOutputDictionary(emptySearch);
        var foundDict = ParallelLineFindCore.BuildOutputDictionary(foundSearch);

        Assert.Equal(
            foundDict.Keys.OrderBy(k => k, StringComparer.Ordinal),
            emptyDict.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(emptyDict.Values, Assert.NotNull);
        Assert.All(foundDict.Values, Assert.NotNull);
        Assert.False((bool)emptyDict["Found"]);
        Assert.Equal(0, emptyDict["PairCount"]);
        Assert.Equal(0.0, (double)emptyDict["Distance"]);
        Assert.Equal(0.0, (double)emptyDict["Angle"]);
        Assert.Equal(0f, Assert.IsType<LineData>(emptyDict["CenterLine"]).Length);
        Assert.Empty(Assert.IsType<List<Dictionary<string, object>>>(emptyDict["Pairs"]));

        Assert.True((bool)foundDict["Found"]);
        Assert.Equal(1, foundDict["PairCount"]);
        Assert.Equal(30.0, (double)foundDict["Distance"], 5);
        Assert.Single(Assert.IsType<List<Dictionary<string, object>>>(foundDict["Pairs"]));

        using var validJson = JsonDocument.Parse("""[{"X1":10,"Y1":20,"X2":110,"Y2":20},{"StartX":110,"StartY":45,"EndX":10,"EndY":45}]""");
        var validInputs = new Dictionary<string, object> { ["lines"] = validJson.RootElement };
        Assert.True(ParallelLineFindCore.TryResolveExternalLines(validInputs, out var parsedLines, out var parseErr), parseErr);
        Assert.Equal(2, parsedLines.Count);

        var emptyListInputs = new Dictionary<string, object> { ["Lines"] = Array.Empty<LineData>() };
        Assert.True(ParallelLineFindCore.TryResolveExternalLines(emptyListInputs, out var emptyParsed, out _));
        Assert.Empty(emptyParsed);

        Assert.False(ParallelLineFindCore.TryResolveExternalLines(null, out _, out _));
        Assert.False(ParallelLineFindCore.TryResolveExternalLines(
            new Dictionary<string, object> { ["Lines"] = "not-a-collection" }, out _, out _));
        Assert.False(ParallelLineFindCore.TryResolveExternalLines(
            new Dictionary<string, object>
            {
                ["Lines"] = new object[]
                {
                    new LineData(0, 0, 50, 0),
                    new Hashtable { ["StartX"] = "NaN", ["StartY"] = 10, ["EndX"] = 50, ["EndY"] = 10 }
                }
            },
            out _,
            out _));
    }

    private static ParallelLineFindOperator CreateSut() =>
        new(Substitute.For<ILogger<ParallelLineFindOperator>>());

    [Fact]
    public void TryClipSegmentToViewport_ShouldClampExtremeExternalCoordinatesWithinFixedPointBounds()
    {
        var spanning = new LineData(-1e8f, 40f, 1e8f, 40f);
        Assert.True(ParallelLineFindCore.TryClipSegmentToViewport(spanning, 200, 140, out var clipped));
        Assert.InRange(clipped.StartX, -ParallelLineFindCore.SafeFixedPointDrawLimit, ParallelLineFindCore.SafeFixedPointDrawLimit);
        Assert.InRange(clipped.EndX, -ParallelLineFindCore.SafeFixedPointDrawLimit, ParallelLineFindCore.SafeFixedPointDrawLimit);
        Assert.Equal(40, clipped.StartY);
        Assert.Equal(40, clipped.EndY);

        var offScreen = new LineData(50_000f, 50_000f, 60_000f, 50_000f);
        Assert.False(ParallelLineFindCore.TryClipSegmentToViewport(offScreen, 200, 140, out _));
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("parallel-test", OperatorType.ParallelLineFind, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static ParallelLineFindParameters DefaultParameters(
        double minDistance,
        double maxDistance,
        double minLength,
        double angleTolerance,
        double minOverlapRatio = 0.25) =>
        new(
            ParallelLineInputMode.ExternalLines,
            "ExternalLines",
            angleTolerance,
            minLength,
            minDistance,
            maxDistance,
            minOverlapRatio,
            ParallelLineFindCore.DefaultCannyLowThreshold,
            ParallelLineFindCore.DefaultCannyHighThreshold,
            ParallelLineFindCore.DefaultHoughThreshold,
            ParallelLineFindCore.DefaultMaxLineGap);

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStateMap(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> values) =>
        OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, values)
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

    private static void AssertActive(OperatorParameterConstraintState state)
    {
        Assert.False(state.EffectiveDisabled, $"{state.Constraint.Parameter} should be enabled");
        Assert.True(state.EffectiveVisible, $"{state.Constraint.Parameter} should be visible");
        Assert.False(state.EffectiveIgnored, $"{state.Constraint.Parameter} should not be ignored");
    }

    private static void AssertInactive(OperatorParameterConstraintState state)
    {
        Assert.True(state.EffectiveDisabled, $"{state.Constraint.Parameter} should be disabled");
        Assert.False(state.EffectiveVisible, $"{state.Constraint.Parameter} should be hidden");
        Assert.True(state.EffectiveIgnored, $"{state.Constraint.Parameter} should be ignored");
    }

    [Fact]
    public void FindParallelLines_NarrowGapBetween2And4PxWithLargeMaxDistance_ShouldNotBePrunedAsDoubleEdge()
    {
        var op = new Operator("parallel_narrow_gap", OperatorType.ParallelLineFind, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinDistance", "MinDistance", "", "double", 2.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MaxDistance", "MaxDistance", "", "double", 100.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinLength", "MinLength", "", "double", 20.0));
        Assert.True(ParallelLineFindCore.TryResolveParameters(op, out var parameters, out var error), error);

        var candidates = new[]
        {
            new LineData(10f, 50f, 110f, 50f),
            new LineData(10f, 53f, 110f, 53f)
        };

        var result = ParallelLineFindCore.FindParallelLines(candidates, parameters, deduplicateDoubleEdges: true);

        Assert.True(result.Found);
        Assert.Equal(1, result.PairCount);
        Assert.NotNull(result.BestPair);
        Assert.InRange(result.BestPair!.NormalDistance, 2.9, 3.1);
    }
}
