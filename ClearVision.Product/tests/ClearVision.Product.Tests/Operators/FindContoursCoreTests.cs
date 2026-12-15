using System.Globalization;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FindContoursCoreTests
{
    [Fact]
    public void DefaultParameters_ShouldMatchOperatorParamMetadataDefaults()
    {
        var scanner = new OperatorMetadataScanner();
        var metadata = scanner.Scan().Single(item => item.Type == OperatorType.ContourDetection);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("contours-default", OperatorType.ContourDetection, 0, 0);
        var ok = FindContoursCore.TryResolveParameters(op, out var resolved, out var error);

        Assert.True(ok, error);
        Assert.Equal(byName["Mode"].DefaultValue?.ToString(), resolved.Mode.ToString());
        Assert.Equal(byName["Method"].DefaultValue?.ToString(), resolved.Method.ToString());
        Assert.Equal(Convert.ToDouble(byName["MinArea"].DefaultValue, CultureInfo.InvariantCulture), resolved.MinArea);
        Assert.Equal(Convert.ToDouble(byName["MaxArea"].DefaultValue, CultureInfo.InvariantCulture), resolved.MaxArea);
        Assert.Equal(Convert.ToDouble(byName["Threshold"].DefaultValue, CultureInfo.InvariantCulture), resolved.Threshold);
        Assert.Equal(Convert.ToDouble(byName["MaxValue"].DefaultValue, CultureInfo.InvariantCulture), resolved.MaxValue);
        Assert.Equal(Convert.ToBoolean(byName["DrawContours"].DefaultValue, CultureInfo.InvariantCulture), resolved.DrawContours);
        Assert.Equal(byName["ThresholdMode"].DefaultValue?.ToString(), resolved.CanonicalThresholdMode);
        Assert.False(resolved.InvertBinary);
        Assert.Equal(Convert.ToInt32(byName["AdaptiveBlockSize"].DefaultValue, CultureInfo.InvariantCulture), resolved.AdaptiveBlockSize);
        Assert.Equal(Convert.ToDouble(byName["AdaptiveC"].DefaultValue, CultureInfo.InvariantCulture), resolved.AdaptiveC);
    }

    [Theory]
    [InlineData("Manual", "NaN", 31, 2.0, false)]
    [InlineData("Manual", -1.0, 31, 2.0, false)]
    [InlineData("Manual", 256.0, 31, 2.0, false)]
    [InlineData("Manual", 128.0, 4, "NaN", true)]
    [InlineData("Otsu", "NaN", 4, "Infinity", true)]
    [InlineData("InputBinary", -50.0, 2, "-Infinity", true)]
    [InlineData("AdaptiveMean", "NaN", 31, 2.0, true)]
    [InlineData("AdaptiveGaussian", -999.0, 15, -5.5, true)]
    [InlineData("AdaptiveMean", 127.0, 4, 2.0, false)]
    [InlineData("AdaptiveGaussian", 127.0, 30, 2.0, false)]
    [InlineData("AdaptiveMean", 127.0, 1, 2.0, false)]
    [InlineData("AdaptiveGaussian", 127.0, 303, 2.0, false)]
    [InlineData("AdaptiveMean", 127.0, 11, "NaN", false)]
    [InlineData("AdaptiveGaussian", 127.0, 11, "Infinity", false)]
    [InlineData("AdaptiveMean", 127.0, 11, 256.0, false)]
    public void ValidateParameters_ShouldEnforceThresholdModeLinkageAndIgnoreInactiveParameters(
        string thresholdMode,
        object threshold,
        object adaptiveBlockSize,
        object adaptiveC,
        bool expectedValid)
    {
        var sut = new FindContoursOperator(Substitute.For<ILogger<FindContoursOperator>>());
        var op = new Operator("contours-mode-linkage", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ThresholdMode", "ThresholdMode", string.Empty, "enum", thresholdMode));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "double", threshold));
        op.AddParameter(new Parameter(Guid.NewGuid(), "AdaptiveBlockSize", "AdaptiveBlockSize", string.Empty, "int", adaptiveBlockSize));
        op.AddParameter(new Parameter(Guid.NewGuid(), "AdaptiveC", "AdaptiveC", string.Empty, "double", adaptiveC));

        var result = sut.ValidateParameters(op);

        Assert.Equal(expectedValid, result.IsValid);
    }

    [Theory]
    [InlineData(-1, 100, false)]
    [InlineData(0, 0, false)]
    [InlineData(100, -5, false)]
    [InlineData(200, 200, false)]
    [InlineData(500, 100, false)]
    [InlineData("NaN", 1000, false)]
    [InlineData(10, "Infinity", false)]
    [InlineData(0, 1000, true)]
    [InlineData(12.5, 25_000_000.0, true)]
    public void ValidateParameters_MinAndMaxArea_ShouldValidateCrossBoundariesAndNonFinite(
        object minArea,
        object maxArea,
        bool expectedValid)
    {
        var sut = new FindContoursOperator(Substitute.For<ILogger<FindContoursOperator>>());
        var op = new Operator("contours-area", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", string.Empty, "int", minArea));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MaxArea", "MaxArea", string.Empty, "int", maxArea));

        var result = sut.ValidateParameters(op);

        Assert.Equal(expectedValid, result.IsValid);
    }

    [Theory]
    [InlineData("Mode", "flooded")]
    [InlineData("Mode", "Unknown")]
    [InlineData("Method", "TC89_L1")]
    [InlineData("Method", "Invalid")]
    [InlineData("ThresholdType", "Tozero")]
    [InlineData("ThresholdMode", "Triangle")]
    [InlineData("MaxValue", -0.1)]
    [InlineData("MaxValue", 255.5)]
    [InlineData("MaxValue", "NaN")]
    [InlineData("MaxValue", "Infinity")]
    [InlineData("DrawContours", "not-a-bool")]
    public void ValidateParameters_ShouldRejectInvalidEnumsOutOfRangeAndNonFiniteLiterals(string name, object invalidValue)
    {
        var sut = new FindContoursOperator(Substitute.For<ILogger<FindContoursOperator>>());
        var op = new Operator("contours-invalid", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", invalidValue));

        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public void TryResolveParameters_ShouldParseInvariantDecimalsUnderCommaDecimalCulture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var op = new Operator("contours-culture", OperatorType.ContourDetection, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "ThresholdMode", "ThresholdMode", string.Empty, "enum", "AdaptiveGaussian"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "MaxValue", "MaxValue", string.Empty, "double", "240.5"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "AdaptiveBlockSize", "AdaptiveBlockSize", string.Empty, "int", "21"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "AdaptiveC", "AdaptiveC", string.Empty, "double", "-3.25"));

            var ok = FindContoursCore.TryResolveParameters(op, out var resolved, out var error);

            Assert.True(ok, error);
            Assert.Equal(240.5, resolved.MaxValue, 6);
            Assert.Equal(21, resolved.AdaptiveBlockSize);
            Assert.Equal(-3.25, resolved.AdaptiveC, 6);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ComputeContourCentroid_ShouldUseMomentsWhenValidAndFallbackCleanlyWhenM00IsZero()
    {
        var momentsCentroid = FindContoursCore.ComputeContourCentroid(
            m00: 200.0,
            m10: 8400.0,
            m01: 12600.0,
            contourPoints: new[] { new Position(0, 0) });
        Assert.Equal(42.0, momentsCentroid.X, 6);
        Assert.Equal(63.0, momentsCentroid.Y, 6);

        var degenerateLinePoints = new List<Position>
        {
            new(20, 40),
            new(25, 40),
            new(80, 40)
        };
        var lineCentroid = FindContoursCore.ComputeContourCentroid(0.0, 0.0, 0.0, degenerateLinePoints, 20, 40, 61, 1);
        Assert.Equal(50.0, lineCentroid.X, 6);
        Assert.Equal(40.0, lineCentroid.Y, 6);

        var dotCentroid = FindContoursCore.ComputeContourCentroid(0.0, 0.0, 0.0, new[] { new Position(35, 72), new Position(35, 72) });
        Assert.Equal(35.0, dotCentroid.X, 6);
        Assert.Equal(72.0, dotCentroid.Y, 6);

        var boxCentroid = FindContoursCore.ComputeContourCentroid(0.0, 0.0, 0.0, Array.Empty<Position>(), boundingX: 30, boundingY: 50, boundingWidth: 21, boundingHeight: 11);
        Assert.Equal(40.0, boxCentroid.X, 6);
        Assert.Equal(55.0, boxCentroid.Y, 6);
    }

    [Fact]
    public void FilterContoursByArea_AndRemapHierarchy_ShouldCompactKeptNodesAndResetRemovedLinks()
    {
        var areas = new[] { 12.0, 400.0, 80.0, 2500.0, double.NaN };
        var hierarchy = new[]
        {
            new ContourHierarchyNode(1, -1, -1, -1),
            new ContourHierarchyNode(3, 0, 2, -1),
            new ContourHierarchyNode(-1, -1, -1, 1),
            new ContourHierarchyNode(-1, 1, -1, -1),
            new ContourHierarchyNode(-1, -1, -1, -1)
        };

        var kept = FindContoursCore.FilterContoursByArea(areas, minArea: 100.0, maxArea: 5000.0);
        var remapped = FindContoursCore.RemapHierarchy(hierarchy, kept);

        Assert.Equal(new[] { 1, 3 }, kept);
        Assert.Equal(2, remapped.Length);
        Assert.Equal(new ContourHierarchyNode(Next: 1, Previous: -1, Child: -1, Parent: -1), remapped[0]);
        Assert.Equal(new ContourHierarchyNode(Next: -1, Previous: 0, Child: -1, Parent: -1), remapped[1]);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionDependenciesAndThresholdModeParameterRules()
    {
        var meta = typeof(FindContoursOperator).GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        Assert.NotNull(meta);
        Assert.Equal("1.1.0", meta!.Version);

        var deps = typeof(FindContoursOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        Assert.Contains(typeof(FindContoursCore), deps);
        Assert.Contains(typeof(OperatorImageDepthHelper), deps);

        var rules = typeof(FindContoursOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        Assert.Equal(rules.Length, rules.Select(r => r.Parameter).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.ContourDetection);
        Assert.Contains(metadata.ImageInputContracts, c =>
            c.InputPort == "Image" &&
            c.SupportedDepths.SequenceEqual(new[] { "CV_8U", "CV_16U", "CV_32F" }) &&
            c.SupportedChannels.SequenceEqual(new[] { 1, 3, 4 }));

        var manualStates = ResolveStateMap(metadata, new Dictionary<string, object?> { ["ThresholdMode"] = "Manual" });
        AssertActive(manualStates["Threshold"]);
        AssertInactive(manualStates["AdaptiveBlockSize"]);
        AssertInactive(manualStates["AdaptiveC"]);

        foreach (var nonManual in new[] { "Otsu", "InputBinary" })
        {
            var states = ResolveStateMap(metadata, new Dictionary<string, object?> { ["ThresholdMode"] = nonManual });
            AssertInactive(states["Threshold"]);
            AssertInactive(states["AdaptiveBlockSize"]);
            AssertInactive(states["AdaptiveC"]);
        }

        foreach (var adaptiveMode in new[] { "AdaptiveMean", "AdaptiveGaussian" })
        {
            var states = ResolveStateMap(metadata, new Dictionary<string, object?> { ["ThresholdMode"] = adaptiveMode });
            AssertInactive(states["Threshold"]);
            AssertActive(states["AdaptiveBlockSize"]);
            AssertActive(states["AdaptiveC"]);
        }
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
            .ToDictionary(state => state.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
    }
}
