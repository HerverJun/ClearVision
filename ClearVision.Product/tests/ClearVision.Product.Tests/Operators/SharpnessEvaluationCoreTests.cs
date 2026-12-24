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
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class SharpnessEvaluationCoreTests
{
    private readonly SharpnessEvaluationOperator _operator = new(NullLogger<SharpnessEvaluationOperator>.Instance);

    [Theory]
    [InlineData("Laplacian", "Laplacian", 100.0)]
    [InlineData("laplacian", "Laplacian", 100.0)]
    [InlineData("Brenner", "Brenner", 30.0)]
    [InlineData("BRENNER", "Brenner", 30.0)]
    [InlineData("Tenengrad", "Tenengrad", 800.0)]
    [InlineData("tenengrad", "Tenengrad", 800.0)]
    [InlineData("SMD", "SMD", 10.0)]
    [InlineData("smd", "SMD", 10.0)]
    public void ResolveMethod_AndDefaultThreshold8U_ShouldReturnCanonicalValues(string raw, string expectedMethod, double expectedThreshold)
    {
        var method = SharpnessEvaluationCore.ResolveMethod(raw);
        method.Should().Be(expectedMethod);
        SharpnessEvaluationCore.TryGetDefaultThreshold8U(method!, out var threshold).Should().BeTrue();
        threshold.Should().Be(expectedThreshold);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" Laplacian ")]
    [InlineData("Variance")]
    public void ResolveMethod_WithUnsupportedValue_ShouldReturnNull(string? raw)
    {
        SharpnessEvaluationCore.ResolveMethod(raw).Should().BeNull();
    }

    [Fact]
    public void ResolveThresholdMode_AndOutputImagePolicy_ShouldCanonicalizeCaseInsensitively()
    {
        SharpnessEvaluationCore.ResolveThresholdMode("permethoddefault").Should().Be("PerMethodDefault");
        SharpnessEvaluationCore.ResolveThresholdMode("MANUAL").Should().Be("Manual");
        SharpnessEvaluationCore.ResolveThresholdMode("Auto").Should().BeNull();

        SharpnessEvaluationCore.ResolveOutputImagePolicy("fulloverlay").Should().Be("FullOverlay");
        SharpnessEvaluationCore.ResolveOutputImagePolicy("PASSTHROUGH").Should().Be("Passthrough");
        SharpnessEvaluationCore.ResolveOutputImagePolicy("none").Should().Be("None");
        SharpnessEvaluationCore.ResolveOutputImagePolicy("Crop").Should().BeNull();

        SharpnessEvaluationCore.BuildContractMode("Brenner", "PerMethodDefault", "None")
            .Should().Be("Brenner:PerMethodDefault:None");
    }

    [Fact]
    public void TryParseStrictDouble_AndInt_ShouldBeCultureInvariantAndRejectNonFiniteOrMalformed()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            SharpnessEvaluationCore.TryParseStrictDouble("125.75", out var parsed).Should().BeTrue();
            parsed.Should().BeApproximately(125.75, 1e-12);
            SharpnessEvaluationCore.TryParseStrictDouble("125,75", out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictDouble("NaN", out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictDouble("Infinity", out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictDouble("-Infinity", out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictDouble(true, out _).Should().BeFalse();

            using var jsonNumber = JsonDocument.Parse("42.5");
            SharpnessEvaluationCore.TryParseStrictDouble(jsonNumber.RootElement, out var fromJson).Should().BeTrue();
            fromJson.Should().BeApproximately(42.5, 1e-12);

            SharpnessEvaluationCore.TryParseStrictInt(12L, out var parsedInt).Should().BeTrue();
            parsedInt.Should().Be(12);
            SharpnessEvaluationCore.TryParseStrictInt("12.5", out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictInt((long)int.MaxValue + 10L, out _).Should().BeFalse();
            SharpnessEvaluationCore.TryParseStrictInt(false, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(-1, 0, 0, 0, "Laplacian", false)]
    [InlineData(0, -1, 0, 0, "Laplacian", false)]
    [InlineData(0, 0, -5, 0, "Laplacian", false)]
    [InlineData(0, 0, 0, -2, "Laplacian", false)]
    [InlineData(0, 0, 0, 0, "Brenner", true)]
    [InlineData(0, 0, 2, 10, "Brenner", false)]
    [InlineData(0, 0, 3, 1, "Brenner", true)]
    [InlineData(0, 0, 0, 0, "SMD", true)]
    [InlineData(0, 0, 1, 5, "SMD", false)]
    [InlineData(0, 0, 5, 1, "SMD", false)]
    [InlineData(0, 0, 2, 2, "SMD", true)]
    [InlineData(0, 0, 1, 1, "Laplacian", true)]
    [InlineData(0, 0, 1, 1, "Tenengrad", true)]
    public void TryValidateStaticRoiParameters_ShouldEnforceNonNegativeAndMethodMinimums(
        int roiX, int roiY, int roiW, int roiH, string method, bool expectedValid)
    {
        var valid = SharpnessEvaluationCore.TryValidateStaticRoiParameters(roiX, roiY, roiW, roiH, method, out var error);
        valid.Should().Be(expectedValid);
        if (!expectedValid)
        {
            error.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void TryClipRoi_AndEffectiveRoiSize_ShouldHandleFullImageOverflowAndMethodFloors()
    {
        SharpnessEvaluationCore.TryClipRoi(200, 100, 10, 20, 0, 0, out var fullToEdge, out _)
            .Should().BeTrue();
        fullToEdge.Should().Be(new SharpnessRoiBounds(10, 20, 190, 80));

        SharpnessEvaluationCore.TryClipRoi(200, 100, 180, 90, 50, 40, out var clipped, out _)
            .Should().BeTrue();
        clipped.Should().Be(new SharpnessRoiBounds(180, 90, 20, 10));

        SharpnessEvaluationCore.TryClipRoi(200, 100, 200, 0, 10, 10, out _, out _).Should().BeFalse();
        SharpnessEvaluationCore.TryClipRoi(200, 100, 0, 100, 10, 10, out _, out _).Should().BeFalse();
        SharpnessEvaluationCore.TryClipRoi(200, 100, -5, 0, 20, 20, out _, out _).Should().BeFalse();

        SharpnessEvaluationCore.TryValidateEffectiveRoiSize(2, 10, "Brenner", out var brennerDiag).Should().BeFalse();
        brennerDiag.Should().Contain("too small");
        SharpnessEvaluationCore.TryValidateEffectiveRoiSize(3, 1, "Brenner", out _).Should().BeTrue();

        SharpnessEvaluationCore.TryValidateEffectiveRoiSize(2, 1, "SMD", out _).Should().BeFalse();
        SharpnessEvaluationCore.TryValidateEffectiveRoiSize(1, 2, "SMD", out _).Should().BeFalse();
        SharpnessEvaluationCore.TryValidateEffectiveRoiSize(2, 2, "SMD", out _).Should().BeTrue();
    }

    [Fact]
    public void BuildTileBounds_ShouldPartitionRoiUpTo4x4WithoutGaps()
    {
        var single = SharpnessEvaluationCore.BuildTileBounds(30, 20);
        single.Should().Equal(new SharpnessRoiBounds(0, 0, 30, 20));

        var grid2x2 = SharpnessEvaluationCore.BuildTileBounds(64, 64);
        grid2x2.Should().HaveCount(4);
        grid2x2.Sum(t => t.Width * t.Height).Should().Be(64 * 64);

        var grid4x4 = SharpnessEvaluationCore.BuildTileBounds(200, 150);
        grid4x4.Should().HaveCount(16);
        grid4x4.Sum(t => t.Width * t.Height).Should().Be(200 * 150);
    }

    [Fact]
    public void ComputeBrennerAndSmdScores_ShouldMatchExactAnalyticalOraclesAndSubregionOffsets()
    {
        var brennerRow = new double[] { 0, 0, 256, 256 };
        // Effective sample count = (4 - 2) * 1 = 2; sum = 256^2 + 256^2 = 131072 => 65536.0
        SharpnessEvaluationCore.ComputeBrennerScore(brennerRow, stride: 4, offsetX: 0, offsetY: 0, width: 4, height: 1)
            .Should().BeApproximately(65536.0, 1e-12);
        double.IsNaN(SharpnessEvaluationCore.ComputeBrennerScore(brennerRow, stride: 4, offsetX: 0, offsetY: 0, width: 2, height: 1))
            .Should().BeTrue();

        var smdGrid = new double[]
        {
            99, 99, 99, 99,
            99,  0,  1, 99,
            99,  1,  1, 99,
            99, 99, 99, 99
        };
        // Effective sample count = (2 - 1) * (2 - 1) = 1; sum = |0-1| + |0-1| = 2 => 2.0
        SharpnessEvaluationCore.ComputeSmdScore(smdGrid, stride: 4, offsetX: 1, offsetY: 1, width: 2, height: 2)
            .Should().BeApproximately(2.0, 1e-12);
        double.IsNaN(SharpnessEvaluationCore.ComputeSmdScore(smdGrid, stride: 4, offsetX: 1, offsetY: 1, width: 1, height: 2))
            .Should().BeTrue();
    }

    [Fact]
    public void ComputeBrennerAndSmdScores_With3x3And4x4SmallRois_ShouldMatchExactEffectiveSampleDenominators()
    {
        // 3x3 non-uniform ROI:
        // Brenner valid pairs = (3 - 2) * 3 = 3:
        //   (40-10)^2 + (65-15)^2 + (90-20)^2 = 900 + 2500 + 4900 = 8300 => 8300 / 3
        // SMD valid samples = (3 - 1) * (3 - 1) = 4:
        //   (10+5) + (20+15) + (20+5) + (30+15) = 15 + 35 + 25 + 45 = 120 => 120 / 4 = 30.0
        var roi3x3 = new double[]
        {
            10, 20, 40,
            15, 35, 65,
            20, 50, 90
        };
        SharpnessEvaluationCore.ComputeBrennerScore(roi3x3, stride: 3, offsetX: 0, offsetY: 0, width: 3, height: 3)
            .Should().BeApproximately(8300.0 / 3.0, 1e-12);
        SharpnessEvaluationCore.ComputeSmdScore(roi3x3, stride: 3, offsetX: 0, offsetY: 0, width: 3, height: 3)
            .Should().BeApproximately(30.0, 1e-12);

        // 4x4 non-uniform ROI embedded inside a 6x6 padded buffer (offsetX=1, offsetY=1):
        // Brenner valid pairs = (4 - 2) * 4 = 8:
        //   row0: 10^2 + 14^2 = 296
        //   row1: 13^2 + 18^2 = 493
        //   row2: 16^2 + 22^2 = 740
        //   row3: 19^2 + 26^2 = 1037
        //   sum = 2566 => 2566 / 8 = 320.75
        // SMD valid samples = (4 - 1) * (4 - 1) = 9:
        //   row0: (4+2) + (6+3) + (8+5) = 28
        //   row1: (5+3) + (8+4) + (10+6) = 36
        //   row2: (6+4) + (10+5) + (12+7) = 44
        //   sum = 108 => 108 / 9 = 12.0
        var padded4x4 = new double[]
        {
            999, 999, 999, 999, 999, 999,
            999,   0,   4,  10,  18, 999,
            999,   2,   7,  15,  25, 999,
            999,   5,  11,  21,  33, 999,
            999,   9,  16,  28,  42, 999,
            999, 999, 999, 999, 999, 999
        };
        SharpnessEvaluationCore.ComputeBrennerScore(padded4x4, stride: 6, offsetX: 1, offsetY: 1, width: 4, height: 4)
            .Should().BeApproximately(320.75, 1e-12);
        SharpnessEvaluationCore.ComputeSmdScore(padded4x4, stride: 6, offsetX: 1, offsetY: 1, width: 4, height: 4)
            .Should().BeApproximately(12.0, 1e-12);

        // Constant linear ramp I(x, y) = 10x + 10y must yield identical mean gradient density across 3x3 and 4x4 ROIs:
        // Brenner = (20)^2 = 400.0; SMD = 10 + 10 = 20.0
        var ramp4x4 = new double[]
        {
             0, 10, 20, 30,
            10, 20, 30, 40,
            20, 30, 40, 50,
            30, 40, 50, 60
        };
        SharpnessEvaluationCore.ComputeBrennerScore(ramp4x4, stride: 4, offsetX: 0, offsetY: 0, width: 3, height: 3)
            .Should().BeApproximately(400.0, 1e-12);
        SharpnessEvaluationCore.ComputeBrennerScore(ramp4x4, stride: 4, offsetX: 0, offsetY: 0, width: 4, height: 4)
            .Should().BeApproximately(400.0, 1e-12);
        SharpnessEvaluationCore.ComputeSmdScore(ramp4x4, stride: 4, offsetX: 0, offsetY: 0, width: 3, height: 3)
            .Should().BeApproximately(20.0, 1e-12);
        SharpnessEvaluationCore.ComputeSmdScore(ramp4x4, stride: 4, offsetX: 0, offsetY: 0, width: 4, height: 4)
            .Should().BeApproximately(20.0, 1e-12);
    }

    [Fact]
    public void EvaluateDecision_ShouldRespectBitDepthCalibrationAndZeroThresholdSafety()
    {
        var default8U = SharpnessEvaluationCore.EvaluateDecision(120.0, "Laplacian", "PerMethodDefault", 100.0, is8BitDepth: true);
        default8U.DecisionReady.Should().BeTrue();
        default8U.IsSharp.Should().BeTrue();
        default8U.MarginToThreshold.Should().BeApproximately(20.0, 1e-12);
        default8U.NormalizedScore.Should().BeApproximately(1.2, 1e-12);
        default8U.ScoreUnit.Should().Be("NativeIntensitySquared");
        default8U.ThresholdCalibration.Should().Be("PerMethodDefault8U");

        var default16U = SharpnessEvaluationCore.EvaluateDecision(32768.0, "Brenner", "PerMethodDefault", 30.0, is8BitDepth: false);
        default16U.DecisionReady.Should().BeFalse();
        default16U.IsSharp.Should().BeNull();
        double.IsNaN(default16U.MarginToThreshold).Should().BeTrue();
        double.IsNaN(default16U.NormalizedScore).Should().BeTrue();
        default16U.ThresholdCalibration.Should().Be("PerMethodDefault8UOnly_NotCalibratedForInputDepth");

        var manualZero16U = SharpnessEvaluationCore.EvaluateDecision(15.0, "SMD", "Manual", 0.0, is8BitDepth: false);
        manualZero16U.DecisionReady.Should().BeTrue();
        manualZero16U.IsSharp.Should().BeTrue();
        manualZero16U.MarginToThreshold.Should().BeApproximately(15.0, 1e-12);
        double.IsNaN(manualZero16U.NormalizedScore).Should().BeTrue();
        manualZero16U.ScoreUnit.Should().Be("NativeIntensity");
        manualZero16U.ThresholdCalibration.Should().Be("ManualNativeScoreUnit");
    }

    [Theory]
    [InlineData(-50.0)]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("not-a-number")]
    public void ValidateParameters_InPerMethodDefaultMode_ShouldIgnoreInvalidThreshold(object ignoredThreshold)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "Laplacian",
            ["ThresholdMode"] = "PerMethodDefault",
            ["Threshold"] = ignoredThreshold
        });

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Threshold", -0.01)]
    [InlineData("Threshold", "NaN")]
    [InlineData("Threshold", "Infinity")]
    [InlineData("Threshold", "-Infinity")]
    [InlineData("Threshold", "12,5")]
    [InlineData("Threshold", "abc")]
    [InlineData("Method", "Unknown")]
    [InlineData("ThresholdMode", "Auto")]
    [InlineData("OutputImagePolicy", "InvalidPolicy")]
    [InlineData("RoiX", -1)]
    [InlineData("RoiY", -2)]
    [InlineData("RoiW", -3)]
    [InlineData("RoiH", -4)]
    [InlineData("RoiX", "8.5")]
    public void ValidateParameters_InManualMode_ShouldRejectNonFiniteOutOfRangeOrMalformedInputs(string paramName, object invalidValue)
    {
        var parameters = new Dictionary<string, object>
        {
            ["ThresholdMode"] = "Manual",
            [paramName] = invalidValue
        };

        var op = CreateOperator(parameters);
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutImageOrCancelled_ShouldHandlePureManagedLifecycleCleanly()
    {
        var op = CreateOperator(new Dictionary<string, object>());
        var missingResult = await _operator.ExecuteAsync(op, null);
        missingResult.IsSuccess.Should().BeFalse();
        missingResult.ErrorMessage.Should().Contain("Input image is required");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = async () => await _operator.ExecuteAsync(op, null, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion120GenerationDependenciesAndManualOnlyThresholdRule()
    {
        var type = typeof(SharpnessEvaluationOperator);
        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        deps.Should().Contain([
            typeof(SharpnessEvaluationCore),
            typeof(SharpnessImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(OperatorImageDepthHelper),
            typeof(MeasurementRoiHelper),
            typeof(MeasurementStatisticsHelper)
        ]);

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        var thresholdRule = rules.Should().ContainSingle(r => r.Parameter == "Threshold").Subject;
        thresholdRule.ReasonCode.Should().Be("SHARPNESS_THRESHOLD_ONLY_IN_MANUAL_MODE");
        thresholdRule.DisabledWhenAll.Should().Equal("ThresholdMode!=Manual");
        thresholdRule.HiddenWhenAll.Should().Equal("ThresholdMode!=Manual");
        thresholdRule.IgnoredWhenAll.Should().Equal("ThresholdMode!=Manual");

        var metadata = new OperatorMetadataScanner().Scan()
            .Single(item => item.Type == OperatorType.SharpnessEvaluation);

        var defaultStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?>())
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        defaultStates["Threshold"].EffectiveDisabled.Should().BeTrue();
        defaultStates["Threshold"].EffectiveVisible.Should().BeFalse();
        defaultStates["Threshold"].EffectiveIgnored.Should().BeTrue();

        var manualStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["ThresholdMode"] = "Manual" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        manualStates["Threshold"].EffectiveDisabled.Should().BeFalse();
        manualStates["Threshold"].EffectiveVisible.Should().BeTrue();
        manualStates["Threshold"].EffectiveIgnored.Should().BeFalse();
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("Sharpness", OperatorType.SharpnessEvaluation, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
