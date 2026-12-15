using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ColorMeasurementCoreTests
{
    public static TheoryData<int, double, double, double, double, double, double, double> Sharma2005Ciede2000Pairs => new()
    {
        // Sharma, Wu, & Dalal (2005), Table 1: 34 canonical CIEDE2000 benchmark pairs
        { 1, 50.0000, 2.6772, -79.7751, 50.0000, 0.0000, -82.7485, 2.0425 },
        { 2, 50.0000, 3.1571, -77.2803, 50.0000, 0.0000, -82.7485, 2.8615 },
        { 3, 50.0000, 2.8361, -74.0200, 50.0000, 0.0000, -82.7485, 3.4412 },
        { 4, 50.0000, -1.3802, -84.2814, 50.0000, 0.0000, -82.7485, 1.0000 },
        { 5, 50.0000, -1.1848, -84.8006, 50.0000, 0.0000, -82.7485, 1.0000 },
        { 6, 50.0000, -0.9009, -85.5211, 50.0000, 0.0000, -82.7485, 1.0000 },
        { 7, 50.0000, 0.0000, 0.0000, 50.0000, -1.0000, 2.0000, 2.3669 },
        { 8, 50.0000, -1.0000, 2.0000, 50.0000, 0.0000, 0.0000, 2.3669 },
        { 9, 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0009, 7.1792 },
        { 10, 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0010, 7.1792 },
        { 11, 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0011, 7.2195 },
        { 12, 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0012, 7.2195 },
        { 13, 50.0000, -0.0010, 2.4900, 50.0000, 0.0009, -2.4900, 4.8045 },
        { 14, 50.0000, -0.0010, 2.4900, 50.0000, 0.0010, -2.4900, 4.8045 },
        { 15, 50.0000, -0.0010, 2.4900, 50.0000, 0.0011, -2.4900, 4.7461 },
        { 16, 50.0000, 2.5000, 0.0000, 50.0000, 0.0000, -2.5000, 4.3065 },
        { 17, 50.0000, 2.5000, 0.0000, 73.0000, 25.0000, -18.0000, 27.1492 },
        { 18, 50.0000, 2.5000, 0.0000, 61.0000, -5.0000, 29.0000, 22.8977 },
        { 19, 50.0000, 2.5000, 0.0000, 56.0000, -27.0000, -3.0000, 31.9030 },
        { 20, 50.0000, 2.5000, 0.0000, 58.0000, 24.0000, 15.0000, 19.4535 },
        { 21, 50.0000, 2.5000, 0.0000, 50.0000, 3.1736, 0.5854, 1.0000 },
        { 22, 50.0000, 2.5000, 0.0000, 50.0000, 3.2972, 0.0000, 1.0000 },
        { 23, 50.0000, 2.5000, 0.0000, 50.0000, 1.8634, 0.5757, 1.0000 },
        { 24, 50.0000, 2.5000, 0.0000, 50.0000, 3.2592, 0.3350, 1.0000 },
        { 25, 60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644 },
        { 26, 63.0109, -31.0961, -5.8663, 62.8187, -29.7946, -4.0864, 1.2630 },
        { 27, 61.2901, 3.7196, -5.3901, 61.4292, 2.2480, -4.9620, 1.8731 },
        { 28, 35.0831, -44.1164, 3.7933, 35.0232, -40.0716, 1.5901, 1.8645 },
        { 29, 22.7233, 20.0904, -46.6940, 23.0331, 14.9730, -42.5619, 2.0373 },
        { 30, 36.4612, 47.8580, 18.3852, 36.2715, 50.5065, 21.2231, 1.4146 },
        { 31, 90.8027, -2.0831, 1.4410, 91.1528, -1.6435, 0.0447, 1.4441 },
        { 32, 90.9257, -0.5406, -0.9208, 88.6381, -0.8985, -0.7239, 1.5381 },
        { 33, 6.7747, -0.2908, -2.4247, 5.8714, -0.0985, -2.2286, 0.6377 },
        { 34, 2.0776, 0.0795, -1.1350, 0.9033, -0.0636, -0.5514, 0.9082 }
    };

    [Theory]
    [MemberData(nameof(Sharma2005Ciede2000Pairs))]
    public void DeltaE00_ShouldMatchAll34Sharma2005BenchmarkPairsAndBeSymmetric(
        int pairIndex,
        double l1,
        double a1,
        double b1,
        double l2,
        double a2,
        double b2,
        double expectedDeltaE00)
    {
        var c1 = new CieLab(l1, a1, b1);
        var c2 = new CieLab(l2, a2, b2);

        var forward = ColorMeasurementCore.DeltaE00(c1, c2);
        var reverse = ColorMeasurementCore.DeltaE00(c2, c1);

        forward.Should().BeApproximately(expectedDeltaE00, 1e-4, $"Sharma pair #{pairIndex} must match published table");
        reverse.Should().BeApproximately(forward, 1e-12, $"Sharma pair #{pairIndex} must be symmetric");
    }

    [Fact]
    public void DeltaE00_WithNearZeroChromaAndSmallChromaticPairs_ShouldKeepAchromaticGateConsistent()
    {
        // One near-zero chroma color paired with a high-chroma 3rd-quadrant color (h' = 225 deg)
        // must match the exact achromatic (0, 0) result without falsely wrapping hBar to 292.5 deg.
        var subEpsilonAchromatic = new CieLab(50.0, 4e-16, 6e-16);
        var exactAchromatic = new CieLab(50.0, 0.0, 0.0);
        var chromaticThirdQuadrant = new CieLab(50.0, -10.0, -10.0);

        ColorMeasurementCore.DeltaE00(subEpsilonAchromatic, chromaticThirdQuadrant)
            .Should().BeApproximately(ColorMeasurementCore.DeltaE00(exactAchromatic, chromaticThirdQuadrant), 1e-12);

        // Two small but genuinely chromatic orthogonal colors (h1' = 0 deg, h2' = 270 deg)
        // must NOT have their product c1p*c2p (~2.25e-16) zero out dHp.
        var tinyRed = new CieLab(50.0, 1e-8, 0.0);
        var tinyBlue = new CieLab(50.0, 0.0, -1e-8);
        var tinySameHue = new CieLab(50.0, 1e-8, 0.0);

        ColorMeasurementCore.DeltaE00(tinyRed, tinyBlue).Should().BeGreaterThan(1e-8);
        ColorMeasurementCore.DeltaE00(tinyRed, tinySameHue).Should().Be(0.0);

        // Tiny negative b* whose atan2 + 360 rounds to 360.0 in IEEE-754 must normalize to 0.0 deg.
        var tinyNegativeB = new CieLab(50.0, 2.5, -1e-16);
        var exactZeroB = new CieLab(50.0, 2.5, 0.0);
        ColorMeasurementCore.DeltaE00(tinyNegativeB, exactAchromatic)
            .Should().BeApproximately(ColorMeasurementCore.DeltaE00(exactZeroB, exactAchromatic), 1e-12);
    }

    [Fact]
    public void DeltaE76_ShouldComputeExactEuclideanDistance()
    {
        var c1 = new CieLab(50.0, 10.0, -20.0);
        var c2 = new CieLab(53.0, 14.0, -8.0);

        // sqrt(3^2 + 4^2 + 12^2) = 13
        ColorMeasurementCore.DeltaE76(c1, c2).Should().BeApproximately(13.0, 1e-12);
        ColorMeasurementCore.DeltaE76(c2, c1).Should().BeApproximately(13.0, 1e-12);
    }

    [Fact]
    public void MultiDepthBgrToLabAndHsv_ShouldMaintainPhysicalScaleConsistency()
    {
        const byte b8 = 35, g8 = 115, r8 = 215;
        var lab8 = ColorMeasurementCore.Bgr8ToLab(b8, g8, r8);
        var lab16 = ColorMeasurementCore.Bgr16ToLab((ushort)(b8 * 257), (ushort)(g8 * 257), (ushort)(r8 * 257));
        var labFloat = ColorMeasurementCore.NormalizedBgrToLab(b8 / 255.0, g8 / 255.0, r8 / 255.0);

        lab16.L.Should().BeApproximately(lab8.L, 1e-12);
        lab16.A.Should().BeApproximately(lab8.A, 1e-12);
        lab16.B.Should().BeApproximately(lab8.B, 1e-12);
        labFloat.L.Should().BeApproximately(lab8.L, 1e-12);
        labFloat.A.Should().BeApproximately(lab8.A, 1e-12);
        labFloat.B.Should().BeApproximately(lab8.B, 1e-12);

        var (hueDeg, sat, val) = ColorMeasurementCore.NormalizedBgrToHsv(30.0 / 255.0, 120.0 / 255.0, 210.0 / 255.0);
        hueDeg.Should().BeApproximately(30.0, 1e-9);
        sat.Should().BeApproximately(180.0 / 210.0, 1e-9);
        val.Should().BeApproximately(210.0 / 255.0, 1e-9);
    }

    [Fact]
    public void Accumulators_ShouldComputeCircularHueMeanAcrossZeroWrapAndWelfordDeltaEStats()
    {
        var hsvAcc = ColorHsvStatsAccumulator.CreateForNormalizedDomain();
        // Red slightly above 0 deg (G > B) and red slightly below 360 deg (B > G), plus an achromatic gray pixel
        hsvAcc.AddNormalizedBgr(0.0, 0.05, 1.0); // ~3 deg
        hsvAcc.AddNormalizedBgr(0.05, 0.0, 1.0); // ~357 deg
        hsvAcc.AddNormalizedBgr(0.5, 0.5, 0.5);  // S = 0 -> excluded from HueMean, included in S/V mean

        var hsvStats = hsvAcc.BuildResult();
        hsvStats.HueValid.Should().BeTrue();
        hsvStats.SampleCount.Should().Be(2);
        (hsvStats.HueMean < 1e-6 || hsvStats.HueMean > 359.999999).Should().BeTrue();
        hsvStats.HueCircularStdDeg.Should().BeApproximately(3.0, 0.1);
        hsvStats.ValueMean.Should().BeApproximately(((1.0 + 1.0 + 0.5) / 3.0) * 100.0, 1e-9);

        var reference = new CieLab(50.0, 0.0, 0.0);
        var labAcc = new ColorLabStatsAccumulator(totalPixels: 2, reference, useCie76: true);
        labAcc.AddLab(new CieLab(52.0, 0.0, 0.0));
        labAcc.AddLab(new CieLab(56.0, 0.0, 0.0));
        var (lab, deltaE) = labAcc.BuildResult();

        lab.Mean.L.Should().BeApproximately(54.0, 1e-12);
        lab.StdDev.L.Should().BeApproximately(2.0, 1e-12);
        deltaE.Mean.Should().BeApproximately(4.0, 1e-12);
        deltaE.StdDev.Should().BeApproximately(2.0, 1e-12);
        deltaE.StdError.Should().BeApproximately(2.0 / Math.Sqrt(2.0), 1e-12);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 100, 80, true, 0, 0, 100, 80)]
    [InlineData(-10, -5, 30, 25, 100, 80, true, 0, 0, 20, 20)]
    [InlineData(85, 60, 40, 40, 100, 80, true, 85, 60, 15, 20)]
    [InlineData(100, 0, 20, 20, 100, 80, false, 0, 0, 0, 0)]
    [InlineData(-30, 0, 20, 20, 100, 80, false, 0, 0, 0, 0)]
    [InlineData(0, 0, -5, 20, 100, 80, false, 0, 0, 0, 0)]
    [InlineData(0, 0, 20, -1, 100, 80, false, 0, 0, 0, 0)]
    public void TryClipRoi_ShouldClipPartialOverlapAndRejectNegativeOrDisjointRegions(
        int x,
        int y,
        int w,
        int h,
        int imageW,
        int imageH,
        bool expectedValid,
        int expectedX,
        int expectedY,
        int expectedW,
        int expectedH)
    {
        var ok = ColorMeasurementCore.TryClipRoi(x, y, w, h, imageW, imageH, out var roi, out var error);

        ok.Should().Be(expectedValid);
        if (expectedValid)
        {
            roi.Should().Be(new ColorRoi(expectedX, expectedY, expectedW, expectedH));
            error.Should().BeEmpty();
        }
        else
        {
            error.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void ValidateParameters_ShouldRejectNonFiniteOutOfRangeLabAndMalformedRoi_WhileIgnoringLabParamsInHsvMode()
    {
        var sut = new ColorMeasurementOperator(Substitute.For<ILogger<ColorMeasurementOperator>>());

        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RefL"] = "NaN" })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RefA"] = "Infinity" })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RefB"] = "-Infinity" })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RefL"] = 100.5 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RefL"] = -0.1 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["DeltaEMethod"] = "CMC" })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RoiW"] = -1 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RoiX"] = "not-an-int" })).IsValid.Should().BeFalse();

        // HsvStats mode must ignore DeltaEMethod, RefL, RefA, RefB validation
        var hsvWithInvalidLabParams = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "HsvStats",
            ["DeltaEMethod"] = "INVALID_METHOD",
            ["RefL"] = "NaN",
            ["RefA"] = "Infinity",
            ["RefB"] = "bad-double"
        });
        sut.ValidateParameters(hsvWithInvalidLabParams).IsValid.Should().BeTrue();
    }

    [Fact]
    public void TryResolveReferenceLab_ShouldBeCultureInvariantAlignDefaultsToZeroAndRejectNonFiniteInputs()
    {
        // Default fallback without ReferenceColor or explicit RefL/A/B must be (0, 0, 0) matching [OperatorParam] DefaultValue
        var emptyOp = CreateOperator(new Dictionary<string, object>());
        ColorMeasurementCore.TryResolveReferenceLab(emptyOp, inputs: null, out var defaultRef, out _)
            .Should().BeTrue();
        defaultRef.Should().Be(new CieLab(0.0, 0.0, 0.0));

        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            using var jsonDoc = JsonDocument.Parse("""{"refL": "54.25", "refB": -12.5}""");
            var op = CreateOperator(new Dictionary<string, object>
            {
                ["RefL"] = jsonDoc.RootElement.GetProperty("refL").Clone(),
                ["RefA"] = "18.75",
                ["RefB"] = jsonDoc.RootElement.GetProperty("refB").Clone()
            });

            ColorMeasurementCore.TryResolveReferenceLab(op, inputs: null, out var parsedRef, out var err)
                .Should().BeTrue(err);
            parsedRef.Should().Be(new CieLab(54.25, 18.75, -12.5));

            // Case-insensitive partial Hashtable override
            var legacyDict = new Hashtable { ["l"] = "62.5" };
            var inputs = new Dictionary<string, object> { ["ReferenceColor"] = legacyDict };
            ColorMeasurementCore.TryResolveReferenceLab(op, inputs, out var overriddenRef, out err)
                .Should().BeTrue(err);
            overriddenRef.Should().Be(new CieLab(62.5, 18.75, -12.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        // Reject Infinity / NaN / out-of-range L* in ReferenceColor array and dictionary
        ColorMeasurementCore.TryResolveReferenceLab(
            emptyOp,
            new Dictionary<string, object> { ["ReferenceColor"] = new[] { double.PositiveInfinity, 0.0, 0.0 } },
            out _,
            out _).Should().BeFalse();

        ColorMeasurementCore.TryResolveReferenceLab(
            emptyOp,
            new Dictionary<string, object> { ["ReferenceColor"] = new Dictionary<string, object> { ["L"] = 120.0, ["A"] = 0.0, ["B"] = 0.0 } },
            out _,
            out _).Should().BeFalse();
    }

    [Fact]
    public void ColorMeasurementOperator_Metadata_ShouldDeclareVersionDependenciesImageContractsAndParameterRules()
    {
        var operatorType = typeof(ColorMeasurementOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("2.1.0");

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(ColorMeasurementCore));
        dependencies.Should().Contain(typeof(CieLabConverter));
        dependencies.Should().Contain(typeof(MeasurementStatisticsHelper));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));

        var imageContractProvider = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        imageContractProvider.Should().NotBeNull();
        imageContractProvider!.ProviderType.Should().Be(typeof(ColorMeasurementImageContractProvider));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(rule => rule.Parameter, StringComparer.OrdinalIgnoreCase);

        foreach (var paramName in new[] { "DeltaEMethod", "RefL", "RefA", "RefB" })
        {
            rules.Should().ContainKey(paramName);
            rules[paramName].DisabledWhenAll.Should().Contain("MeasurementMode!=LabDeltaE");
            rules[paramName].HiddenWhenAll.Should().Contain("MeasurementMode!=LabDeltaE");
            rules[paramName].IgnoredWhenAll.Should().Contain("MeasurementMode!=LabDeltaE");
            rules[paramName].ReasonCode.Should().Be("COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE");
        }

        foreach (var refParam in new[] { "RefL", "RefA", "RefB" })
        {
            rules[refParam].SatisfiedByInputPorts.Should().Contain("ReferenceColor");
        }

        var scannedMetadata = new OperatorFactory().GetMetadata(OperatorType.ColorMeasurement)!;
        var hsvStates = OperatorParameterConstraintEvaluator.ResolveStates(
            scannedMetadata,
            new Dictionary<string, object?> { ["MeasurementMode"] = "HsvStats" })
            .ToDictionary(state => state.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        foreach (var paramName in new[] { "DeltaEMethod", "RefL", "RefA", "RefB" })
        {
            hsvStates[paramName].EffectiveDisabled.Should().BeTrue();
            hsvStates[paramName].EffectiveVisible.Should().BeFalse();
            hsvStates[paramName].EffectiveIgnored.Should().BeTrue();
        }

        var labPendingWithPortViolations = OperatorParameterConstraintEvaluator.Validate(
            scannedMetadata,
            new Dictionary<string, object?>
            {
                ["MeasurementMode"] = "LabDeltaE",
                ["RefL"] = "<pending>",
                ["RefA"] = "<pending>",
                ["RefB"] = "<pending>"
            },
            satisfiedInputPorts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ReferenceColor" });
        labPendingWithPortViolations.Should().BeEmpty();
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("ColorMeasurementCoreTest", OperatorType.ColorMeasurement, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
