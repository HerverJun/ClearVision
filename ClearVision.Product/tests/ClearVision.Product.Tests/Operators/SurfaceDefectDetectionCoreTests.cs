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
public class SurfaceDefectDetectionCoreTests
{
    [Theory]
    [InlineData("GradientMagnitude", "Auto", "Otsu")]
    [InlineData("LocalContrast", "Auto", "Otsu")]
    [InlineData("ReferenceDiff", "Auto", "ReferenceStats")]
    [InlineData("GradientMagnitude", "Manual", "Manual")]
    [InlineData("GradientMagnitude", "Otsu", "Otsu")]
    [InlineData("GradientMagnitude", "ReferenceStats", "ReferenceStats")]
    [InlineData("ReferenceDiff", "Otsu", "Otsu")]
    public void ResolveThresholdMode_ShouldMatchMethodAndModeMatrix(string method, string mode, string expected)
    {
        var resolved = SurfaceDefectDetectionCore.ResolveThresholdMode(method, mode);
        Assert.Equal(expected, resolved);
    }

    [Fact]
    public void ComputeReferenceStatsThreshold_ShouldRespectManualFloorAndClamp()
    {
        Assert.Equal(45.0, SurfaceDefectDetectionCore.ComputeReferenceStatsThreshold(10.0, 5.0, 45.0, 2.0), 6);
        Assert.Equal(50.0, SurfaceDefectDetectionCore.ComputeReferenceStatsThreshold(20.0, 12.0, 15.0, 2.5), 6);
        Assert.Equal(255.0, SurfaceDefectDetectionCore.ComputeReferenceStatsThreshold(200.0, 50.0, 10.0, 3.0), 6);
        Assert.Equal(25.0, SurfaceDefectDetectionCore.ComputeReferenceStatsThreshold(double.NaN, 10.0, 25.0, 2.0), 6);
    }

    [Fact]
    public void ComputeRobustReferenceStatsThresholdByte_ShouldResistHighOutliers()
    {
        var histogram = new int[256];
        histogram[10] = 950;
        histogram[11] = 20;
        histogram[250] = 30;

        var threshold = SurfaceDefectDetectionCore.ComputeRobustReferenceStatsThresholdByte(histogram, manualFloor: 5.0, sigma: 2.5);

        Assert.Equal(10.0, threshold, 6);
    }

    [Fact]
    public void HistogramPercentile_ShouldHandleEmptyAndLargeCountsWithoutOverflow()
    {
        var empty = new int[256];
        Assert.Equal(0.0, SurfaceDefectDetectionCore.HistogramPercentile(empty, 0.50), 6);

        var large = new int[256];
        large[20] = 1_500_000_000;
        large[80] = 1_500_000_000;
        Assert.Equal(20.0, SurfaceDefectDetectionCore.HistogramPercentile(large, 0.50), 6);
        Assert.Equal(80.0, SurfaceDefectDetectionCore.HistogramPercentile(large, 0.51), 6);
    }

    [Fact]
    public void ComputeFloatPercentiles_AndLinearByteMapping_ShouldHandleConstantAndValidRanges()
    {
        var empty = new List<float>();
        var (eLow, eHigh) = SurfaceDefectDetectionCore.ComputeFloatPercentiles(empty, 0.01, 0.99);
        Assert.True(double.IsNaN(eLow));
        Assert.True(double.IsNaN(eHigh));
        Assert.False(SurfaceDefectDetectionCore.TryComputeLinearByteMapping(eLow, eHigh, out _, out _));

        var constant = new List<float> { 12f, 12f, 12f, 12f };
        var (cLow, cHigh) = SurfaceDefectDetectionCore.ComputeFloatPercentiles(constant, 0.01, 0.99);
        Assert.Equal(12.0, cLow, 6);
        Assert.Equal(12.0, cHigh, 6);
        Assert.False(SurfaceDefectDetectionCore.TryComputeLinearByteMapping(cLow, cHigh, out _, out _));

        Assert.True(SurfaceDefectDetectionCore.TryComputeLinearByteMapping(10.0, 110.0, out var scale, out var shift));
        Assert.Equal(2.55, scale, 6);
        Assert.Equal(-25.5, shift, 6);
    }

    [Fact]
    public void EvaluatePhaseCorrelationAlignment_ShouldRejectNonFiniteShiftOrResponse()
    {
        var nanResponse = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            1.0, 1.0, double.NaN, 160, 160, 10.0, 5.0);
        Assert.Contains("non-finite", nanResponse, StringComparison.OrdinalIgnoreCase);

        var nanShift = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            double.NaN, 0.0, 0.8, 160, 160, 10.0, 5.0);
        Assert.Contains("non-finite", nanShift, StringComparison.OrdinalIgnoreCase);

        var infShift = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            0.0, double.PositiveInfinity, 0.8, 160, 160, 10.0, 5.0);
        Assert.Contains("non-finite", infShift, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EvaluatePhaseCorrelationAlignment_ShouldEnforceShiftResponseAndSimilarityGates()
    {
        var accepted = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            4.0, -3.0, 0.65, 160, 160, 20.0, 3.0);
        Assert.Equal(string.Empty, accepted);

        var tooLargeShift = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            90.0, 0.0, 0.8, 160, 160, 20.0, 2.0);
        Assert.Contains("exceeds", tooLargeShift, StringComparison.OrdinalIgnoreCase);

        var lowResponse = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            2.0, 1.0, 0.005, 160, 160, 20.0, 10.0);
        Assert.Contains("response", lowResponse, StringComparison.OrdinalIgnoreCase);

        var degradedSimilarity = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            5.0, 2.0, 0.5, 160, 160, 10.0, 20.0);
        Assert.Contains("translation", degradedSimilarity, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EvaluateComponentShapeStats_ShouldAcceptRotatedDiagonalScratchAndRejectCompactNoise()
    {
        var acceptedScratch = SurfaceDefectDetectionCore.EvaluateComponentShapeStats(
            area: 60.0,
            boxWidth: 28.0,
            boxHeight: 3.0,
            perimeter: 62.0,
            smallNoiseAreaMax: 100,
            minElongationForSmallComponent: 3.0,
            compactNoiseAreaMax: 100,
            compactNoiseCircularityMin: 0.68,
            compactNoiseFillRatioMin: 0.45,
            out var scratchElongation,
            out _,
            out _,
            out var scratchReason);

        Assert.True(acceptedScratch);
        Assert.Equal(string.Empty, scratchReason);
        Assert.True(scratchElongation > 9.0);

        var acceptedNoise = SurfaceDefectDetectionCore.EvaluateComponentShapeStats(
            area: 28.0,
            boxWidth: 6.0,
            boxHeight: 6.0,
            perimeter: 19.0,
            smallNoiseAreaMax: 100,
            minElongationForSmallComponent: 3.0,
            compactNoiseAreaMax: 100,
            compactNoiseCircularityMin: 0.68,
            compactNoiseFillRatioMin: 0.45,
            out _,
            out _,
            out _,
            out var noiseReason);

        Assert.False(acceptedNoise);
        Assert.Equal("CompactTextureNoise", noiseReason);
    }

    [Fact]
    public void ComputePaddedRoi_ShouldClampToImageBounds()
    {
        var (x, y, w, h) = SurfaceDefectDetectionCore.ComputePaddedRoi(2, 1, 10, 10, 100, 100, 4);
        Assert.Equal((0, 0, 16, 15), (x, y, w, h));

        var (ex, ey, ew, eh) = SurfaceDefectDetectionCore.ComputePaddedRoi(92, 95, 8, 5, 100, 100, 4);
        Assert.Equal((88, 91, 12, 9), (ex, ey, ew, eh));
    }

    [Fact]
    public void ComputeComponentResponseGates_AndLocalProminence_ShouldFollowThresholdRules()
    {
        var (disabledMean, disabledPeak) = SurfaceDefectDetectionCore.ComputeComponentResponseGates(false, 40.0, 10.0, 5.0);
        Assert.Equal(0.0, disabledMean);
        Assert.Equal(0.0, disabledPeak);

        var (meanGate, peakGate) = SurfaceDefectDetectionCore.ComputeComponentResponseGates(true, 40.0, 10.0, 5.0);
        Assert.Equal(22.0, meanGate, 6);
        Assert.Equal(40.0, peakGate, 6);
        Assert.True(SurfaceDefectDetectionCore.AcceptComponentByResponseStats(23.0, 30.0, meanGate, peakGate));
        Assert.True(SurfaceDefectDetectionCore.AcceptComponentByResponseStats(10.0, 40.0, meanGate, peakGate));
        Assert.False(SurfaceDefectDetectionCore.AcceptComponentByResponseStats(15.0, 35.0, meanGate, peakGate));

        Assert.False(SurfaceDefectDetectionCore.EvaluateLocalResponseProminence(30.0, 64, 10.0, 25.0, 20.0, out var prom));
        Assert.Equal(5.0, prom, 6);
        Assert.True(SurfaceDefectDetectionCore.EvaluateLocalResponseProminence(30.0, 64, 10.0, 35.0, 20.0, out var promPass));
        Assert.Equal(15.0, promPass, 6);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareGenerationDependenciesAndConsistentDisabledVisibleIgnoredRules()
    {
        var deps = typeof(SurfaceDefectDetectionOperator)
            .GetCustomAttributes(typeof(OperatorGenerationDependencyAttribute), inherit: false)
            .Cast<OperatorGenerationDependencyAttribute>()
            .Select(attr => attr.DependencyType)
            .ToArray();

        Assert.Contains(typeof(SurfaceDefectDetectionCore), deps);
        Assert.Contains(typeof(OperatorImageDepthHelper), deps);

        var scanner = new OperatorMetadataScanner();
        var metadata = scanner.Scan().Single(item => item.Type == OperatorType.SurfaceDefectDetection);
        Assert.Equal(24, metadata.Parameters.Count);

        // 1. Default: Method=GradientMagnitude, ThresholdMode=Auto (-> Otsu), NormalizationMode=LocalMean, MorphMode=OpenClose, ComponentFilterMode=AreaOnly, EnableCandidateProfile=false
        var defaultStates = ResolveStateMap(metadata, new Dictionary<string, object?>());
        AssertInactive(defaultStates["Threshold"]);
        AssertInactive(defaultStates["AlignmentMode"]);
        AssertInactive(defaultStates["ReferenceStatsSigma"]);
        AssertInactive(defaultStates["RobustReferenceStats"]);
        AssertInactive(defaultStates["ClaheClipLimit"]);
        AssertInactive(defaultStates["ClaheTileGridSize"]);
        AssertInactive(defaultStates["SmallNoiseAreaMax"]);
        AssertInactive(defaultStates["CandidateProfile"]);
        AssertActive(defaultStates["ResponseNormalizeMode"]);
        AssertActive(defaultStates["BackgroundKernelSize"]);
        AssertActive(defaultStates["MorphCleanSize"]);

        // 2. Method=ReferenceDiff, ThresholdMode=Auto (-> ReferenceStats)
        var refDiffAutoStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "ReferenceDiff",
            ["ThresholdMode"] = "Auto",
            ["NormalizationMode"] = "None"
        });
        AssertActive(refDiffAutoStates["AlignmentMode"]);
        AssertActive(refDiffAutoStates["Threshold"]);
        AssertActive(refDiffAutoStates["ReferenceStatsSigma"]);
        AssertActive(refDiffAutoStates["RobustReferenceStats"]);
        AssertInactive(refDiffAutoStates["ResponseNormalizeMode"]);
        AssertInactive(refDiffAutoStates["BackgroundKernelSize"]);

        // 3. Regression: Method=ReferenceDiff, ThresholdMode=Otsu -> Threshold, ReferenceStatsSigma, RobustReferenceStats MUST all be disabled, hidden, AND ignored!
        var refDiffOtsuStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "ReferenceDiff",
            ["ThresholdMode"] = "Otsu"
        });
        AssertInactive(refDiffOtsuStates["Threshold"]);
        AssertInactive(refDiffOtsuStates["ReferenceStatsSigma"]);
        AssertInactive(refDiffOtsuStates["RobustReferenceStats"]);

        // 4. Regression: Method=ReferenceDiff, ThresholdMode=Manual -> Threshold active, ReferenceStatsSigma & RobustReferenceStats disabled, hidden, AND ignored!
        var refDiffManualStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "ReferenceDiff",
            ["ThresholdMode"] = "Manual"
        });
        AssertActive(refDiffManualStates["Threshold"]);
        AssertInactive(refDiffManualStates["ReferenceStatsSigma"]);
        AssertInactive(refDiffManualStates["RobustReferenceStats"]);

        // 5. Method=LocalContrast, NormalizationMode=None (falls back to LocalMean -> BackgroundKernelSize stays enabled!), ThresholdMode=Manual, ComponentFilterMode=ShapeAndResponseStats
        var localStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "LocalContrast",
            ["NormalizationMode"] = "None",
            ["ThresholdMode"] = "Manual",
            ["MorphMode"] = "None",
            ["ComponentFilterMode"] = "ShapeAndResponseStats",
            ["EnableCandidateProfile"] = true
        });
        AssertActive(localStates["BackgroundKernelSize"]);
        AssertActive(localStates["Threshold"]);
        AssertInactive(localStates["ReferenceStatsSigma"]);
        AssertInactive(localStates["RobustReferenceStats"]);
        AssertInactive(localStates["MorphCleanSize"]);
        AssertActive(localStates["SmallNoiseAreaMax"]);
        AssertActive(localStates["MinLocalResponseProminence"]);
        AssertActive(localStates["CandidateProfile"]);

        // 6. NormalizationMode=ClaheLocalMean enables CLAHE params
        var claheStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["NormalizationMode"] = "ClaheLocalMean"
        });
        AssertActive(claheStates["ClaheClipLimit"]);
        AssertActive(claheStates["ClaheTileGridSize"]);
    }

    [Theory]
    [InlineData("GradientMagnitude", "Auto", false, false)]
    [InlineData("GradientMagnitude", "Manual", true, false)]
    [InlineData("GradientMagnitude", "Otsu", false, false)]
    [InlineData("GradientMagnitude", "ReferenceStats", true, true)]
    [InlineData("LocalContrast", "Auto", false, false)]
    [InlineData("LocalContrast", "Manual", true, false)]
    [InlineData("LocalContrast", "Otsu", false, false)]
    [InlineData("LocalContrast", "ReferenceStats", true, true)]
    [InlineData("ReferenceDiff", "Auto", true, true)]
    [InlineData("ReferenceDiff", "Manual", true, false)]
    [InlineData("ReferenceDiff", "Otsu", false, false)]
    [InlineData("ReferenceDiff", "ReferenceStats", true, true)]
    public void OperatorMetadata_MethodAndThresholdModeMatrix_ShouldMatchRuntimeThresholdSemantics(
        string method,
        string thresholdMode,
        bool expectedThresholdActive,
        bool expectedReferenceStatsActive)
    {
        var resolvedMode = SurfaceDefectDetectionCore.ResolveThresholdMode(method, thresholdMode);
        Assert.Equal(expectedThresholdActive, !resolvedMode.Equals("Otsu", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expectedReferenceStatsActive, resolvedMode.Equals("ReferenceStats", StringComparison.OrdinalIgnoreCase));

        var scanner = new OperatorMetadataScanner();
        var metadata = scanner.Scan().Single(item => item.Type == OperatorType.SurfaceDefectDetection);

        var states = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = method,
            ["ThresholdMode"] = thresholdMode,
            ["EnableCandidateProfile"] = false
        });

        if (expectedThresholdActive)
        {
            AssertActive(states["Threshold"]);
        }
        else
        {
            AssertInactive(states["Threshold"]);
        }

        if (expectedReferenceStatsActive)
        {
            AssertActive(states["ReferenceStatsSigma"]);
            AssertActive(states["RobustReferenceStats"]);
        }
        else
        {
            AssertInactive(states["ReferenceStatsSigma"]);
            AssertInactive(states["RobustReferenceStats"]);
        }
    }

    [Theory]
    [InlineData("Auto")]
    [InlineData("Otsu")]
    public void OperatorMetadata_WhenCandidateProfileTaxonomyV2Enabled_ShouldKeepThresholdActive(string thresholdMode)
    {
        var scanner = new OperatorMetadataScanner();
        var metadata = scanner.Scan().Single(item => item.Type == OperatorType.SurfaceDefectDetection);

        var states = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "GradientMagnitude",
            ["ThresholdMode"] = thresholdMode,
            ["EnableCandidateProfile"] = true,
            ["CandidateProfile"] = "taxonomy_v2"
        });

        AssertActive(states["CandidateProfile"]);
        AssertActive(states["Threshold"]);
    }

    [Theory]
    [InlineData("Threshold", -1.0)]
    [InlineData("Threshold", 300.0)]
    [InlineData("Threshold", "Infinity")]
    [InlineData("Threshold", "NaN")]
    [InlineData("MorphCleanSize", 0)]
    [InlineData("MorphCleanSize", 302)]
    [InlineData("MorphCleanSize", "not-an-int")]
    [InlineData("BackgroundKernelSize", 2)]
    [InlineData("BackgroundKernelSize", 305)]
    [InlineData("ReferenceStatsSigma", 0.05)]
    [InlineData("ReferenceStatsSigma", 11.0)]
    [InlineData("ReferenceStatsSigma", "-Infinity")]
    [InlineData("ClaheClipLimit", "Infinity")]
    [InlineData("ClaheTileGridSize", "8.5")]
    [InlineData("ThresholdMode", "Adaptive")]
    [InlineData("AlignmentMode", "ECC")]
    public void ValidateParameters_ShouldRejectOutOfRangeNonFiniteOrUnsupportedValues(string paramName, object invalidValue)
    {
        var sut = new SurfaceDefectDetectionOperator(Substitute.For<ILogger<SurfaceDefectDetectionOperator>>());
        var op = new Operator("SurfaceDefectDetection", OperatorType.SurfaceDefectDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", invalidValue));

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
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

    [Fact]
    public void EvaluatePhaseCorrelationAlignment_ZeroBaselineDegradedByShift_ShouldReject()
    {
        var reason = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
            shiftX: 4.0,
            shiftY: 0.0,
            response: 0.9,
            imageWidth: 200,
            imageHeight: 200,
            baselineDifference: 0.0,
            alignedDifference: 1.2);
        Assert.False(string.IsNullOrEmpty(reason));
    }
}
