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
        histogram[250] = 30; // outlier defect pixels

        var threshold = SurfaceDefectDetectionCore.ComputeRobustReferenceStatsThresholdByte(histogram, manualFloor: 5.0, sigma: 2.5);

        // Median is 10, MAD is 0 -> robust threshold stays at median 10 (not pulled up by 250 outliers)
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
        // Total = 3,000,000,000 (> int.MaxValue), 50th percentile is 1.5e9 -> bin 20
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
        // Rotated MinAreaRect for a 45-degree scratch: ~28px long, ~3px wide, area ~60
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

        // Compact round texture noise: 6x6 box, area 28, perimeter ~19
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
    public void OperatorMetadata_ShouldDeclareGenerationDependenciesAndParameterRules()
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
        Assert.True(defaultStates["Threshold"].EffectiveDisabled);
        Assert.True(defaultStates["AlignmentMode"].EffectiveDisabled);
        Assert.True(defaultStates["ReferenceStatsSigma"].EffectiveDisabled);
        Assert.True(defaultStates["RobustReferenceStats"].EffectiveDisabled);
        Assert.True(defaultStates["ClaheClipLimit"].EffectiveDisabled);
        Assert.True(defaultStates["ClaheTileGridSize"].EffectiveDisabled);
        Assert.True(defaultStates["SmallNoiseAreaMax"].EffectiveDisabled);
        Assert.True(defaultStates["CandidateProfile"].EffectiveDisabled);
        Assert.False(defaultStates["ResponseNormalizeMode"].EffectiveDisabled);
        Assert.False(defaultStates["BackgroundKernelSize"].EffectiveDisabled);
        Assert.False(defaultStates["MorphCleanSize"].EffectiveDisabled);

        // 2. Method=ReferenceDiff, ThresholdMode=Auto (-> ReferenceStats)
        var refDiffStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "ReferenceDiff",
            ["ThresholdMode"] = "Auto",
            ["NormalizationMode"] = "None"
        });
        Assert.False(refDiffStates["AlignmentMode"].EffectiveDisabled);
        Assert.False(refDiffStates["Threshold"].EffectiveDisabled);
        Assert.False(refDiffStates["ReferenceStatsSigma"].EffectiveDisabled);
        Assert.False(refDiffStates["RobustReferenceStats"].EffectiveDisabled);
        Assert.True(refDiffStates["ResponseNormalizeMode"].EffectiveDisabled);
        Assert.True(refDiffStates["BackgroundKernelSize"].EffectiveDisabled);

        // 3. Method=LocalContrast, NormalizationMode=None (falls back to LocalMean -> BackgroundKernelSize stays enabled!), ThresholdMode=Manual, ComponentFilterMode=ShapeAndResponseStats
        var localStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "LocalContrast",
            ["NormalizationMode"] = "None",
            ["ThresholdMode"] = "Manual",
            ["MorphMode"] = "None",
            ["ComponentFilterMode"] = "ShapeAndResponseStats",
            ["EnableCandidateProfile"] = true
        });
        Assert.False(localStates["BackgroundKernelSize"].EffectiveDisabled);
        Assert.False(localStates["Threshold"].EffectiveDisabled);
        Assert.True(localStates["ReferenceStatsSigma"].EffectiveDisabled);
        Assert.True(localStates["MorphCleanSize"].EffectiveDisabled);
        Assert.False(localStates["SmallNoiseAreaMax"].EffectiveDisabled);
        Assert.False(localStates["MinLocalResponseProminence"].EffectiveDisabled);
        Assert.False(localStates["CandidateProfile"].EffectiveDisabled);

        // 4. NormalizationMode=ClaheLocalMean enables CLAHE params
        var claheStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["NormalizationMode"] = "ClaheLocalMean"
        });
        Assert.False(claheStates["ClaheClipLimit"].EffectiveDisabled);
        Assert.False(claheStates["ClaheTileGridSize"].EffectiveDisabled);
    }

    [Theory]
    [InlineData("Threshold", -1.0)]
    [InlineData("Threshold", 300.0)]
    [InlineData("MorphCleanSize", 0)]
    [InlineData("MorphCleanSize", 302)]
    [InlineData("BackgroundKernelSize", 2)]
    [InlineData("BackgroundKernelSize", 305)]
    [InlineData("ReferenceStatsSigma", 0.05)]
    [InlineData("ReferenceStatsSigma", 11.0)]
    [InlineData("ThresholdMode", "Adaptive")]
    [InlineData("AlignmentMode", "ECC")]
    public void ValidateParameters_ShouldRejectOutOfRangeOrUnsupportedValues(string paramName, object invalidValue)
    {
        var sut = new SurfaceDefectDetectionOperator(Substitute.For<ILogger<SurfaceDefectDetectionOperator>>());
        var op = new Operator("SurfaceDefectDetection", OperatorType.SurfaceDefectDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", invalidValue));

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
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
