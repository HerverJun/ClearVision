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

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class EdgePairDefectCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldMatchDefaultsDependenciesRulesAndImageContract()
    {
        var meta = typeof(EdgePairDefectOperator).GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        Assert.NotNull(meta);
        Assert.Equal("1.1.0", meta!.Version);

        var dependencies = typeof(EdgePairDefectOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(EdgePairDefectCore), dependencies);
        Assert.Contains(typeof(EdgePairDefectImageContractProvider), dependencies);
        Assert.Contains(typeof(OperatorImageDepthHelper), dependencies);

        var rules = typeof(EdgePairDefectOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        Assert.Equal(3, rules.Length);
        Assert.Equal(rules.Length, rules.Select(r => r.Parameter).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var metadata = new OperatorMetadataScanner().Scan().Single(m => m.Type == OperatorType.EdgePairDefect);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("edge-pair-defaults", OperatorType.EdgePairDefect, 0, 0);
        Assert.True(EdgePairDefectCore.TryResolveParameters(op, out var resolved, out var error), error);
        Assert.Equal(Convert.ToDouble(byName["ExpectedWidth"].DefaultValue, CultureInfo.InvariantCulture), resolved.ExpectedWidth);
        Assert.Equal(Convert.ToDouble(byName["Tolerance"].DefaultValue, CultureInfo.InvariantCulture), resolved.Tolerance);
        Assert.Equal(Convert.ToInt32(byName["NumSamples"].DefaultValue, CultureInfo.InvariantCulture), resolved.NumSamples);
        Assert.Equal(byName["EdgeMethod"].DefaultValue?.ToString(), resolved.CanonicalEdgeMethod);
        Assert.Equal(Convert.ToDouble(byName["CannyLowThreshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.CannyLowThreshold);
        Assert.Equal(Convert.ToDouble(byName["CannyHighThreshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.CannyHighThreshold);
        Assert.Equal(Convert.ToDouble(byName["SobelThreshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.SobelThreshold);

        var cannyStates = ResolveStateMap(metadata, new Dictionary<string, object?> { ["EdgeMethod"] = "Canny" });
        AssertActive(cannyStates["CannyLowThreshold"]);
        AssertActive(cannyStates["CannyHighThreshold"]);
        AssertInactive(cannyStates["SobelThreshold"]);

        var sobelStates = ResolveStateMap(metadata, new Dictionary<string, object?> { ["EdgeMethod"] = "Sobel" });
        AssertInactive(sobelStates["CannyLowThreshold"]);
        AssertInactive(sobelStates["CannyHighThreshold"]);
        AssertActive(sobelStates["SobelThreshold"]);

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
    [InlineData("Canny", 60.0, 160.0, "NaN", true)]
    [InlineData("Canny", 60.0, 160.0, -50.0, true)]
    [InlineData("Canny", 160.0, 160.0, 999.0, true)]
    [InlineData("Canny", 161.0, 160.0, 60.0, false)]
    [InlineData("Canny", -1.0, 160.0, 60.0, false)]
    [InlineData("Canny", 60.0, 256.0, 60.0, false)]
    [InlineData("Canny", "NaN", 160.0, 60.0, false)]
    [InlineData("Canny", 60.0, "Infinity", 60.0, false)]
    [InlineData("Sobel", "NaN", "Infinity", 45.0, true)]
    [InlineData("Sobel", 220.0, 50.0, 0.0, true)]
    [InlineData("Sobel", -10.0, 999.0, 255.0, true)]
    [InlineData("Sobel", 60.0, 160.0, -0.1, false)]
    [InlineData("Sobel", 60.0, 160.0, 255.1, false)]
    [InlineData("Sobel", 60.0, 160.0, "NaN", false)]
    [InlineData("Sobel", 60.0, 160.0, "∞", false)]
    public void ValidateParameters_ShouldEnforceEdgeMethodThresholdRulesAndIgnoreInactiveThresholds(
        string edgeMethod,
        object cannyLow,
        object cannyHigh,
        object sobelThreshold,
        bool expectedValid)
    {
        var sut = new EdgePairDefectOperator(Substitute.For<ILogger<EdgePairDefectOperator>>());
        var op = new Operator("edge-pair-thresholds", OperatorType.EdgePairDefect, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "EdgeMethod", "EdgeMethod", string.Empty, "enum", edgeMethod));
        op.AddParameter(new Parameter(Guid.NewGuid(), "CannyLowThreshold", "CannyLowThreshold", string.Empty, "double", cannyLow));
        op.AddParameter(new Parameter(Guid.NewGuid(), "CannyHighThreshold", "CannyHighThreshold", string.Empty, "double", cannyHigh));
        op.AddParameter(new Parameter(Guid.NewGuid(), "SobelThreshold", "SobelThreshold", string.Empty, "double", sobelThreshold));

        Assert.Equal(expectedValid, sut.ValidateParameters(op).IsValid);
    }

    [Theory]
    [InlineData("ExpectedWidth", -0.01)]
    [InlineData("ExpectedWidth", 100000.5)]
    [InlineData("ExpectedWidth", "NaN")]
    [InlineData("ExpectedWidth", "Infinity")]
    [InlineData("ExpectedWidth", "∞")]
    [InlineData("Tolerance", -1.0)]
    [InlineData("Tolerance", 100001.0)]
    [InlineData("Tolerance", "-Infinity")]
    [InlineData("NumSamples", 4)]
    [InlineData("NumSamples", 5001)]
    [InlineData("NumSamples", 12.5)]
    [InlineData("NumSamples", "NaN")]
    [InlineData("EdgeMethod", "Scharr")]
    [InlineData("EdgeMethod", "")]
    public void ValidateParameters_ShouldRejectOutOfRangeAndNonFiniteCoreParameters(string name, object invalidValue)
    {
        var sut = new EdgePairDefectOperator(Substitute.For<ILogger<EdgePairDefectOperator>>());
        var op = new Operator("edge-pair-invalid", OperatorType.EdgePairDefect, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", invalidValue));

        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public void TryResolveParameters_AndTryParseLine_ShouldBeCultureInvariantUnderDeDe()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var op = new Operator("edge-pair-de", OperatorType.EdgePairDefect, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "ExpectedWidth", "ExpectedWidth", string.Empty, "double", "24.5"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", string.Empty, "double", "1.25"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "NumSamples", "NumSamples", string.Empty, "int", "50"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "EdgeMethod", "EdgeMethod", string.Empty, "enum", "canny"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "CannyLowThreshold", "CannyLowThreshold", string.Empty, "double", "45.5"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "CannyHighThreshold", "CannyHighThreshold", string.Empty, "double", "150.75"));

            Assert.True(EdgePairDefectCore.TryResolveParameters(op, out var resolved, out var error), error);
            Assert.Equal(24.5, resolved.ExpectedWidth, 6);
            Assert.Equal(1.25, resolved.Tolerance, 6);
            Assert.Equal(50, resolved.NumSamples);
            Assert.Equal(45.5, resolved.CannyLowThreshold, 6);
            Assert.Equal(150.75, resolved.CannyHighThreshold, 6);

            var commaOp = new Operator("edge-pair-comma", OperatorType.EdgePairDefect, 0, 0);
            commaOp.AddParameter(new Parameter(Guid.NewGuid(), "ExpectedWidth", "ExpectedWidth", string.Empty, "double", "24,5"));
            Assert.False(EdgePairDefectCore.TryResolveParameters(commaOp, out _, out _));

            using var jsonDoc = JsonDocument.Parse("""{"x1":"10.5","Y1":20.25,"x2":110.5,"y2":"20.25"}""");
            Assert.True(EdgePairDefectCore.TryParseLine(jsonDoc.RootElement, out var jsonLine));
            Assert.Equal(10.5f, jsonLine.StartX, 3);
            Assert.Equal(20.25f, jsonLine.StartY, 3);
            Assert.Equal(110.5f, jsonLine.EndX, 3);
            Assert.Equal(20.25f, jsonLine.EndY, 3);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryParseLine_AndTryResolveExplicitLines_ShouldRejectNonFiniteIncompleteSingleSideAndOrthogonalLines()
    {
        var caseInsensitiveDict = new Dictionary<string, object>
        {
            ["startx"] = 12.5m,
            ["StartY"] = 30,
            ["endX"] = "112.5",
            ["ENDY"] = 30.0
        };
        Assert.True(EdgePairDefectCore.TryParseLine(caseInsensitiveDict, out var parsedDictLine));
        Assert.Equal(12.5f, parsedDictLine.StartX, 3);
        Assert.Equal(112.5f, parsedDictLine.EndX, 3);

        Assert.False(EdgePairDefectCore.TryParseLine(new LineData(float.PositiveInfinity, 0, 10, 0), out _));
        Assert.False(EdgePairDefectCore.TryParseLine(new LineData(10, 20, 10, 20), out _));
        Assert.False(EdgePairDefectCore.TryParseLine(new Dictionary<string, object>
        {
            ["StartX"] = double.PositiveInfinity,
            ["StartY"] = 20.0,
            ["EndX"] = 110.0,
            ["EndY"] = 20.0
        }, out _));
        Assert.False(EdgePairDefectCore.TryParseLine(new Dictionary<string, object>
        {
            ["StartX"] = "∞",
            ["StartY"] = 20.0,
            ["EndX"] = 110.0,
            ["EndY"] = 20.0
        }, out _));

        var legacyWithNull = new Hashtable
        {
            ["StartX"] = null,
            ["StartY"] = 20,
            ["EndX"] = 100,
            ["EndY"] = 20
        };
        Assert.False(EdgePairDefectCore.TryParseLine(legacyWithNull, out _));

        Assert.True(EdgePairDefectCore.TryResolveExplicitLines(null, out var hasExplicitNone, out _, out _, out _));
        Assert.False(hasExplicitNone);

        var singleLineInputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(10, 20, 110, 20)
        };
        Assert.False(EdgePairDefectCore.TryResolveExplicitLines(singleLineInputs, out var hasExplicitSingle, out _, out _, out var singleError));
        Assert.True(hasExplicitSingle);
        Assert.Contains("Failed to resolve Line1/Line2", singleError);

        var orthogonalInputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(10, 20, 110, 20),
            ["Line2"] = new LineData(60, 0, 60, 100)
        };
        Assert.False(EdgePairDefectCore.TryResolveExplicitLines(orthogonalInputs, out var hasExplicitOrth, out _, out _, out var orthError));
        Assert.True(hasExplicitOrth);
        Assert.Contains("Failed to resolve Line1/Line2", orthError);
    }

    [Fact]
    public void TryInspectEdgePair_WithReversedAndStaggeredParallelLines_ShouldProduceExactNormalWidthZeroDeviation()
    {
        var emptyEdgeMap = new byte[140 * 100];
        var line1 = new LineData(10, 20, 110, 20);
        var reversedLine2 = new LineData(110, 40, 10, 40);
        var staggeredLine2 = new LineData(30, 40, 90, 40);

        Assert.True(EdgePairDefectCore.TryInspectEdgePair(
            emptyEdgeMap, 140, 100, line1, reversedLine2, expectedWidth: 20.0, tolerance: 0.5, sampleCount: 25, CancellationToken.None, out var revResult, out var revErr), revErr);
        Assert.Equal(0, revResult.DefectCount);
        Assert.Equal(0.0, revResult.MaxDeviation, 6);
        Assert.Equal(10f, revResult.AlignedLine2.StartX, 3);
        Assert.Equal(110f, revResult.AlignedLine2.EndX, 3);
        Assert.All(revResult.Deviations, d => Assert.Equal(0.0, d, 6));

        Assert.True(EdgePairDefectCore.TryInspectEdgePair(
            emptyEdgeMap, 140, 100, line1, staggeredLine2, expectedWidth: 20.0, tolerance: 0.5, sampleCount: 25, CancellationToken.None, out var stagResult, out var stagErr), stagErr);
        Assert.Equal(0, stagResult.DefectCount);
        Assert.Equal(0.0, stagResult.MaxDeviation, 6);
        Assert.All(stagResult.Deviations, d => Assert.Equal(0.0, d, 6));

        // Tilted 3-4-5 parallel lines separated by exact normal distance 20.0 (offset (-12, +16)), reversed & staggered
        var tiltedLine1 = new LineData(20, 15, 100, 75);
        var tiltedReversedStaggeredLine2 = new LineData(76, 82, 20, 40); // lies on (-0.6)*(x - 8) + 0.8*(y - 31) = 0 -> normal distance 20
        Assert.True(EdgePairDefectCore.TryInspectEdgePair(
            emptyEdgeMap, 140, 100, tiltedLine1, tiltedReversedStaggeredLine2, expectedWidth: 20.0, tolerance: 0.5, sampleCount: 21, CancellationToken.None, out var tiltedResult, out var tiltedErr), tiltedErr);
        Assert.Equal(0, tiltedResult.DefectCount);
        Assert.Equal(0.0, tiltedResult.MaxDeviation, 5);
    }

    [Fact]
    public void TryInspectEdgePair_ShouldEliminateTangentialCentroidJitterAndClusterNotchAndBumpSegments()
    {
        const int width = 140;
        const int height = 80;
        var jitterEdgeMap = new byte[width * height];

        // Asymmetric tangential 2-pixel clusters at y=20 (+1 tangent bias) and y=40 (-1 tangent bias)
        for (var x = 10; x <= 110; x += 5)
        {
            jitterEdgeMap[(20 * width) + x] = 255;
            if (x + 1 < width)
            {
                jitterEdgeMap[(20 * width) + x + 1] = 255;
            }

            jitterEdgeMap[(40 * width) + x] = 255;
            if (x - 1 >= 0)
            {
                jitterEdgeMap[(40 * width) + x - 1] = 255;
            }
        }

        Assert.True(EdgePairDefectCore.TryInspectEdgePair(
            jitterEdgeMap,
            width,
            height,
            new LineData(10, 20, 110, 20),
            new LineData(110, 40, 10, 40),
            expectedWidth: 20.0,
            tolerance: 0.01,
            sampleCount: 21,
            CancellationToken.None,
            out var jitterResult,
            out var jitterError), jitterError);
        Assert.Equal(0, jitterResult.DefectCount);
        Assert.Equal(0.0, jitterResult.MaxDeviation, 6);

        // Synthetic edge map with one inward notch (-4 px) and one outward bump (+5 px)
        var defectEdgeMap = new byte[width * height];
        for (var x = 10; x <= 110; x++)
        {
            var yTop = (x >= 32 && x <= 44) ? 24 : 20;
            var yBottom = (x >= 76 && x <= 88) ? 45 : 40;
            defectEdgeMap[(yTop * width) + x] = 255;
            defectEdgeMap[(yBottom * width) + x] = 255;
        }

        Assert.True(EdgePairDefectCore.TryInspectEdgePair(
            defectEdgeMap,
            width,
            height,
            new LineData(10, 20, 110, 20),
            new LineData(100, 40, 20, 40),
            expectedWidth: 20.0,
            tolerance: 2.0,
            sampleCount: 51,
            CancellationToken.None,
            out var defectResult,
            out var defectError), defectError);

        Assert.Equal(0, defectResult.MissingEdgeSampleCount);
        Assert.Equal(2, defectResult.DefectCount);
        Assert.Equal(2, defectResult.DefectSegments.Count);
        Assert.Equal(5.0, defectResult.MaxDeviation, 3);
        Assert.Equal(-4.0, defectResult.DefectSegments[0].PeakSignedDeviation, 3);
        Assert.Equal(5.0, defectResult.DefectSegments[1].PeakSignedDeviation, 3);
    }

    [Fact]
    public void TrySelectBestLinePair_ShouldSelectPairClosestToExpectedWidthAndAlignDirection()
    {
        var candidates = new[]
        {
            new LineData(20, 30, 220, 30),
            new LineData(215, 54, 25, 54), // reversed direction, separation = 24 px
            new LineData(20, 118, 220, 118) // separation = 88 / 64 px
        };

        Assert.True(EdgePairDefectCore.TrySelectBestLinePair(candidates, expectedWidth: 24.0, tolerance: 4.0, out var line1, out var line2));
        Assert.Equal(30f, line1.StartY, 3);
        Assert.Equal(54f, line2.StartY, 3);
        Assert.True((line1.EndX - line1.StartX) * (line2.EndX - line2.StartX) > 0, "Selected Line2 should be co-directional with Line1.");
    }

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

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStateMap(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> overrides)
    {
        return OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, overrides)
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryInspectEdgePair_ShouldRejectZeroOrOverflowDimensions_AndPreventNarrowPairCrossEdgeLatching()
    {
        var line1 = new LineData(10, 20, 90, 20);
        var line2 = new LineData(10, 24, 90, 24);

        Assert.False(EdgePairDefectCore.TryInspectEdgePair(
            ReadOnlySpan<byte>.Empty, 0, 0, line1, line2, 4.0, 0.5, 11, CancellationToken.None, out _, out _));
        Assert.False(EdgePairDefectCore.TryInspectEdgePair(
            new byte[16], 50_000, 50_000, line1, line2, 4.0, 0.5, 11, CancellationToken.None, out _, out _));

        // Narrow 4px stripe (y=20 and y=24) where Line1 has an outward 3px bump to y=17 on [40..60]:
        // Without cross-edge guard, Line1's inward pass at +3 (3x3 window y=22..24) would falsely latch onto Line2 (y=24) and measure width=0.
        const int width = 100;
        const int height = 50;
        var narrowEdgeMap = new byte[width * height];
        for (var x = 10; x <= 90; x++)
        {
            var yTop = (x >= 40 && x <= 60) ? 17 : 20;
            narrowEdgeMap[(yTop * width) + x] = 255;
            narrowEdgeMap[(24 * width) + x] = 255;
        }

        Assert.True(EdgePairDefectCore.TryInspectEdgePair(
            narrowEdgeMap, width, height, line1, line2,
            expectedWidth: 4.0, tolerance: 0.5, sampleCount: 41, CancellationToken.None,
            out var narrowResult, out var narrowErr), narrowErr);

        Assert.Equal(0, narrowResult.MissingEdgeSampleCount);
        Assert.Equal(1, narrowResult.DefectCount);
        Assert.Equal(3.0, narrowResult.MaxDeviation, 3);
        Assert.Equal(3.0, narrowResult.DefectSegments[0].PeakSignedDeviation, 3);
    }

    [Fact]
    public void TryResolveExplicitLinesAndSearchRadius_ShouldRejectDuplicateCasingAndBoundRadiusToImageExtent()
    {
        var line = new LineData(0, 10, 100, 10);
        var conflictInputs = new Dictionary<string, object>
        {
            ["Line1"] = line,
            ["line1"] = line,
            ["Line2"] = new LineData(0, 50, 100, 50)
        };
        Assert.False(EdgePairDefectCore.TryResolveExplicitLines(conflictInputs, out _, out _, out _, out var err));
        Assert.Contains("ambiguous", err, StringComparison.OrdinalIgnoreCase);

        var bounded = EdgePairDefectCore.ComputeLocalSearchRadius(expectedWidth: 50_000, tolerance: 50_000, imageWidth: 320, imageHeight: 240);
        Assert.Equal(320, bounded);
    }
}
