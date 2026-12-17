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
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Industrial_Remediation")]
public class ColorDetectionCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion210_GenerationDependencies_AndRemoveRandomCentersLimitation()
    {
        var operatorType = typeof(ColorDetectionOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("2.1.0");

        var algorithmInfo = operatorType.GetCustomAttribute<AlgorithmInfoAttribute>(inherit: false);
        algorithmInfo.Should().NotBeNull();
        algorithmInfo!.KnownLimitations.Should().NotContain(item =>
            item.Contains("RandomCenters", StringComparison.OrdinalIgnoreCase) ||
            item.Contains("随机波动", StringComparison.Ordinal));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(new[]
        {
            typeof(ColorDetectionCore),
            typeof(ColorDetectionImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(OperatorImageDepthHelper),
            typeof(CieLabConverter),
            typeof(ColorDifference)
        });

        var imageContractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        imageContractAttr.Should().NotBeNull();
        imageContractAttr!.ProviderType.Should().Be(typeof(ColorDetectionImageContractProvider));
    }

    [Fact]
    public void ImageContractProvider_ShouldAdmit8U16U32F_C1C3C4_WithoutMinMax_AndReject2ChAndUnsupportedDepths()
    {
        var provider = new ColorDetectionImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.ColorDetection, ["Image"], OperatorLifecycle.Experimental);

        var contract = contracts.Should().ContainSingle().Subject;
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.ImplicitConversionPolicy.Should().Contain("physical sRGB domain scaling");
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.FailureCode.Should().Be("IMAGE_DEPTH_UNSUPPORTED");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => !v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

        foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F" })
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var allowed = contract.Variants.Should().ContainSingle(v =>
                    v.Mode == "Default" && v.Depth == depth && v.Channels == ch).Subject;
                allowed.Admission.Should().Be(ImageContractAdmission.Allowed);
                if (depth == "CV_32F")
                {
                    allowed.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                    allowed.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
                }
            }

            var rejected2Ch = contract.Variants.Should().ContainSingle(v =>
                v.Mode == "Default" && v.Depth == depth && v.Channels == 2).Subject;
            rejected2Ch.Admission.Should().Be(ImageContractAdmission.Rejected);
            rejected2Ch.FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
        }

        foreach (var rejectedDepth in new[] { "CV_8S", "CV_16S", "CV_32S", "CV_64F" })
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                var rejected = contract.Variants.Should().ContainSingle(v =>
                    v.Mode == "Default" && v.Depth == rejectedDepth && v.Channels == ch).Subject;
                rejected.Admission.Should().Be(ImageContractAdmission.Rejected);
                rejected.FailureCode.Should().Be("IMAGE_DEPTH_UNSUPPORTED");
            }
        }
    }

    [Fact]
    public void ParameterRules_ShouldDeclareAtMostOneCnfRulePerParameter_AndResolveExactFiveModeVisibilityMatrix()
    {
        var ruleAttrs = typeof(ColorDetectionOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();

        // Hard invariant: at most 1 CNF rule per conditional parameter
        ruleAttrs.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);
        ruleAttrs.Should().HaveCount(12);

        var byParam = ruleAttrs.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var refParam in new[] { "RefL", "RefA", "RefB" })
        {
            byParam[refParam].SatisfiedByInputPorts.Should().Equal("ReferenceColor");
        }

        var metadata = new OperatorFactory().GetMetadata(OperatorType.ColorDetection)!;
        var expectedActiveConditionalParams = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Average"] = ["ColorSpace"],
            ["Dominant"] = ["DominantK"],
            ["Range"] = ["ColorSpace", "HueLow", "HueHigh", "SatLow", "SatHigh", "ValLow", "ValHigh"],
            ["HsvInspection"] = ["HueLow", "HueHigh", "SatLow", "SatHigh", "ValLow", "ValHigh"],
            ["LabDeltaE"] = ["DeltaEMethod", "RefL", "RefA", "RefB"]
        };

        var allConditional = byParam.Keys.ToArray();
        foreach (var (mode, activeSet) in expectedActiveConditionalParams)
        {
            var states = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["AnalysisMode"] = mode })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

            foreach (var param in allConditional)
            {
                var shouldBeActive = activeSet.Contains(param, StringComparer.OrdinalIgnoreCase);
                states[param].EffectiveDisabled.Should().Be(!shouldBeActive, $"{param} in {mode}");
                states[param].EffectiveVisible.Should().Be(shouldBeActive, $"{param} in {mode}");
                states[param].EffectiveIgnored.Should().Be(!shouldBeActive, $"{param} in {mode}");
            }
        }

        var satisfiedViolations = OperatorParameterConstraintEvaluator.Validate(
            metadata,
            new Dictionary<string, object?>
            {
                ["AnalysisMode"] = "LabDeltaE",
                ["RefL"] = "<pending>",
                ["RefA"] = "<pending>",
                ["RefB"] = "<pending>"
            },
            satisfiedInputPorts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ReferenceColor" });
        satisfiedViolations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Average")]
    [InlineData("Dominant")]
    [InlineData("Range")]
    [InlineData("HsvInspection")]
    [InlineData("LabDeltaE")]
    public void ValidateAndResolveParameters_ShouldCompletelyIsolateHiddenDirtyParametersInEveryMode(string activeMode)
    {
        var sut = new ColorDetectionOperator(Substitute.For<ILogger<ColorDetectionOperator>>());

        // Start with dirty/invalid values in EVERY conditional parameter, then override only the active mode's valid parameters.
        var parameters = new Dictionary<string, object>
        {
            ["AnalysisMode"] = activeMode,
            ["RoiX"] = 2.0,
            ["RoiY"] = 4,
            ["RoiW"] = 20,
            ["RoiH"] = 16,
            ["WhiteBalanceTolerance"] = 15.5,
            ["ColorSpace"] = "INVALID_COLOR_SPACE",
            ["HueLow"] = "corrupt-hue",
            ["HueHigh"] = -999,
            ["SatLow"] = 250,
            ["SatHigh"] = 10,
            ["ValLow"] = "NaN",
            ["ValHigh"] = 999,
            ["DominantK"] = -42,
            ["DeltaEMethod"] = "INVALID_DELTA_E",
            ["RefL"] = "NaN",
            ["RefA"] = "Infinity",
            ["RefB"] = "not-a-number"
        };

        switch (activeMode)
        {
            case "Average":
                parameters["ColorSpace"] = "Lab";
                break;
            case "Dominant":
                parameters["DominantK"] = 4.0;
                break;
            case "Range":
                parameters["ColorSpace"] = "HSV";
                parameters["HueLow"] = 170;
                parameters["HueHigh"] = 10;
                parameters["SatLow"] = 80;
                parameters["SatHigh"] = 255;
                parameters["ValLow"] = 60;
                parameters["ValHigh"] = 240;
                break;
            case "HsvInspection":
                parameters["HueLow"] = 165;
                parameters["HueHigh"] = 15;
                parameters["SatLow"] = 100;
                parameters["SatHigh"] = 255;
                parameters["ValLow"] = 100;
                parameters["ValHigh"] = 255;
                break;
            case "LabDeltaE":
                parameters["DeltaEMethod"] = "CIE76";
                parameters["RefL"] = 50.0;
                parameters["RefA"] = 12.5;
                parameters["RefB"] = -8.25;
                break;
        }

        var op = CreateOperator(parameters);
        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        ColorDetectionCore.TryResolveParameters(op, out var resolved, out var err).Should().BeTrue(err);
        resolved.CanonicalMode.Should().Be(activeMode);
    }

    [Fact]
    public void ValidateAndResolveParameters_ShouldFailClosedOnUnknownMode_InvertedThresholds_AndFractionalInts()
    {
        var sut = new ColorDetectionOperator(Substitute.For<ILogger<ColorDetectionOperator>>());

        foreach (var badParams in new Dictionary<string, object>[]
                 {
                     new() { ["AnalysisMode"] = "UnknownMode" },
                     new() { ["AnalysisMode"] = "" },
                     new() { ["AnalysisMode"] = 123 },
                     new() { ["AnalysisMode"] = "Average", ["ColorSpace"] = "CMYK" },
                     new() { ["AnalysisMode"] = "Dominant", ["DominantK"] = 0 },
                     new() { ["AnalysisMode"] = "Dominant", ["DominantK"] = 11 },
                     new() { ["AnalysisMode"] = "Dominant", ["DominantK"] = 3.5 },
                     new() { ["AnalysisMode"] = "HsvInspection", ["HueHigh"] = 181 },
                     new() { ["AnalysisMode"] = "HsvInspection", ["SatLow"] = 200, ["SatHigh"] = 100 },
                     new() { ["AnalysisMode"] = "HsvInspection", ["ValLow"] = 180, ["ValHigh"] = 50 },
                     new() { ["AnalysisMode"] = "Range", ["ColorSpace"] = "Lab", ["HueLow"] = 170, ["HueHigh"] = 10 },
                     new() { ["AnalysisMode"] = "LabDeltaE", ["DeltaEMethod"] = "CMC" },
                     new() { ["AnalysisMode"] = "Average", ["RoiW"] = -1 },
                     new() { ["AnalysisMode"] = "Average", ["RoiX"] = 1.25 },
                     new() { ["AnalysisMode"] = "Average", ["WhiteBalanceTolerance"] = "NaN" },
                     new() { ["AnalysisMode"] = "Average", ["WhiteBalanceTolerance"] = "Infinity" },
                     new() { ["AnalysisMode"] = "Average", ["WhiteBalanceTolerance"] = 256.0 }
                 })
        {
            var op = CreateOperator(badParams);
            sut.ValidateParameters(op).IsValid.Should().BeFalse();
        }

        // Range(ColorSpace=Lab) allows L channel upper bound up to 255 when HueLow <= HueHigh.
        var validLabRange = CreateOperator(new Dictionary<string, object>
        {
            ["AnalysisMode"] = "Range",
            ["ColorSpace"] = "Lab",
            ["HueLow"] = 0,
            ["HueHigh"] = 255,
            ["SatLow"] = 100,
            ["SatHigh"] = 160,
            ["ValLow"] = 100,
            ["ValHigh"] = 160
        });
        sut.ValidateParameters(validLabRange).IsValid.Should().BeTrue();
        ColorDetectionCore.TryResolveParameters(validLabRange, out var labRangeParams, out var rangeErr).Should().BeTrue(rangeErr);
        labRangeParams.HueHigh.Should().Be(255);

        // Partial or malformed static RefL/RefA/RefB must NOT fail static ValidateParameters (which lacks connection context
        // when ReferenceColor port is wired), must fail closed in TryResolveReferenceLab when ReferenceColor port is absent,
        // and must succeed when ReferenceColor port supplies a valid 3-component Lab color.
        var partialStaticRefOp = CreateOperator(new Dictionary<string, object>
        {
            ["AnalysisMode"] = "LabDeltaE",
            ["RefL"] = 50.0,
            ["RefA"] = 10.0
        });
        sut.ValidateParameters(partialStaticRefOp).IsValid.Should().BeTrue();
        ColorDetectionCore.TryResolveReferenceLab(partialStaticRefOp, inputs: null, out _, out var missingPortErr)
            .Should().BeFalse();
        missingPortErr.Should().Contain("requires a complete reference color");
        ColorDetectionCore.TryResolveReferenceLab(
                partialStaticRefOp,
                new Dictionary<string, object> { ["ReferenceColor"] = new double[] { 60.0, 5.0, -3.0 } },
                out var portLab,
                out var portRefErr)
            .Should().BeTrue(portRefErr);
        portLab.L.Should().BeApproximately(60.0, 1e-12);
    }

    [Fact]
    public void TryResolveReferenceLab_WithExplicitMalformedPortInput_ShouldFailClosedWithoutFallingBackToParameters()
    {
        // Operator has complete, valid RefL/RefA/RefB parameters configured (as Studio UI does by default).
        var opWithValidParams = CreateOperator(new Dictionary<string, object>
        {
            ["AnalysisMode"] = "LabDeltaE",
            ["RefL"] = 55.0,
            ["RefA"] = 12.0,
            ["RefB"] = -18.0
        });

        var malformedPortPayloads = new object[]
        {
            new Dictionary<string, object> { ["L"] = 60.0, ["A"] = 5.0 }, // missing B
            new Dictionary<string, object> { ["L"] = 60.0, ["A"] = double.NaN, ["B"] = 2.0 },
            new double[] { 60.0, 5.0 }, // length < 3
            new double[] { 60.0, double.PositiveInfinity, 2.0 },
            new float[] { 60f, float.NaN, 2f },
            "not-a-reference-color"
        };

        foreach (var badPayload in malformedPortPayloads)
        {
            var inputs = new Dictionary<string, object> { ["ReferenceColor"] = badPayload };
            var ok = ColorDetectionCore.TryResolveReferenceLab(opWithValidParams, inputs, out _, out var error);
            ok.Should().BeFalse();
            error.Should().ContainEquivalentOf("requires a complete reference color");
        }

        // Only when ReferenceColor is absent or null should it fall back to RefL/RefA/RefB.
        ColorDetectionCore.TryResolveReferenceLab(opWithValidParams, inputs: null, out var fallbackLab, out var fallbackErr)
            .Should().BeTrue(fallbackErr);
        fallbackLab.Should().Be(new CieLab(55.0, 12.0, -18.0));

        var nullPortInputs = new Dictionary<string, object> { ["ReferenceColor"] = null! };
        ColorDetectionCore.TryResolveReferenceLab(opWithValidParams, nullPortInputs, out var nullPortFallback, out _)
            .Should().BeTrue();
        nullPortFallback.Should().Be(new CieLab(55.0, 12.0, -18.0));
    }

    [Fact]
    public void CultureInvariance_UnderTurkishAndGermanLocales_ShouldParseModesAndFloatsDeterministically()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var cultureName in new[] { "tr-TR", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(cultureName);
                using var jsonDoc = JsonDocument.Parse("""{"L": "61.25", "A": "-14.5", "B": 22.75}""");

                var op = CreateOperator(new Dictionary<string, object>
                {
                    ["AnalysisMode"] = "hsvinspection",
                    ["HueLow"] = "170",
                    ["HueHigh"] = "10",
                    ["WhiteBalanceTolerance"] = "14.25"
                });

                ColorDetectionCore.TryResolveParameters(op, out var hsvParams, out var err).Should().BeTrue(err);
                hsvParams.CanonicalMode.Should().Be("HsvInspection");
                hsvParams.WhiteBalanceTolerance.Should().BeApproximately(14.25, 1e-12);

                var labOp = CreateOperator(new Dictionary<string, object>
                {
                    ["AnalysisMode"] = "labdeltae",
                    ["DeltaEMethod"] = "ciede2000"
                });
                ColorDetectionCore.TryResolveParameters(labOp, out var labParams, out err).Should().BeTrue(err);
                labParams.CanonicalDeltaEMethod.Should().Be("CIEDE2000");

                var inputs = new Dictionary<string, object>
                {
                    ["ReferenceColor"] = new Hashtable
                    {
                        ["l"] = "61.25",
                        ["a"] = "-14.5",
                        ["b"] = jsonDoc.RootElement.GetProperty("B").Clone()
                    }
                };
                ColorDetectionCore.TryResolveReferenceLab(labOp, inputs, out var refLab, out err).Should().BeTrue(err);
                refLab.Should().Be(new CieLab(61.25, -14.5, 22.75));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void ExtractDominantColors_ShouldBeBitExactAcrossPermutations_ImmuneToSingleOutlier_AndHandleSmallSamples()
    {
        // 1. Small 2x2 ROI with 2 unique colors and K=5 -> no upscaling, EffectiveK=2, exact 50%/50%
        ColorDetectionCore.ComputeDownsampleDimensions(2, 2).Should().Be((2, 2));
        ColorDetectionCore.ComputeDownsampleDimensions(200, 3).Should().Be((64, 3));

        var smallSamples = new[]
        {
            new BgrByteSample(0, 0, 255),
            new BgrByteSample(255, 0, 0),
            new BgrByteSample(0, 0, 255),
            new BgrByteSample(255, 0, 0)
        };
        var smallClusters = ColorDetectionCore.ExtractDominantColors(smallSamples, requestedK: 5);
        smallClusters.Should().HaveCount(2);
        smallClusters[0].Rank.Should().Be(1);
        smallClusters[0].Percentage.Should().Be(0.5);
        smallClusters[0].Hex.Should().Be("#FF0000");
        smallClusters[1].Rank.Should().Be(2);
        smallClusters[1].Percentage.Should().Be(0.5);
        smallClusters[1].Hex.Should().Be("#0000FF");

        // 2. Multi-cluster sample set with local jitter (K=3) + 1 single extreme white outlier pixel:
        //    600 pixels around Red, 300 around Green, 99 around Blue, 1 White outlier -> total 1000 pixels.
        var samples = new List<BgrByteSample>(1000);
        for (var i = 0; i < 600; i++)
        {
            samples.Add(new BgrByteSample((byte)(i % 3), (byte)((i / 3) % 3), (byte)(250 + (i % 6))));
        }

        for (var i = 0; i < 300; i++)
        {
            samples.Add(new BgrByteSample((byte)(i % 4), (byte)(245 + (i % 8)), (byte)((i / 4) % 4)));
        }

        for (var i = 0; i < 99; i++)
        {
            samples.Add(new BgrByteSample((byte)(240 + (i % 10)), (byte)(i % 3), (byte)((i / 3) % 3)));
        }

        samples.Add(new BgrByteSample(255, 255, 255)); // 1-pixel impulse noise outlier

        var baseline = ColorDetectionCore.ExtractDominantColors(samples.ToArray(), requestedK: 3);
        baseline.Should().HaveCount(3);
        baseline[0].Percentage.Should().BeApproximately(0.600, 0.002);
        baseline[0].R.Should().BeGreaterThan(240.0);
        baseline[1].Percentage.Should().BeApproximately(0.300, 0.002);
        baseline[1].G.Should().BeGreaterThan(240.0);
        baseline[2].Percentage.Should().BeApproximately(0.100, 0.002);
        baseline[2].B.Should().BeGreaterThan(235.0);
        baseline.Sum(c => c.Percentage).Should().BeApproximately(1.0, 1e-12);

        // Permuting pixel order with fixed seeds must produce bit-identical clusters!
        for (var seed = 100; seed < 105; seed++)
        {
            var shuffled = samples.ToArray();
            new Random(seed).Shuffle(shuffled);
            var permuted = ColorDetectionCore.ExtractDominantColors(shuffled, requestedK: 3);
            permuted.Should().Equal(baseline);
        }
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(12, 12)]
    [InlineData(60, 60)]
    [InlineData(320, 240)]
    public void ComputeDominantColorBars_ShouldNeverExceedCanvasBoundsOnTinyOrStandardImages(int width, int height)
    {
        var clusters = Enumerable.Range(1, 5)
            .Select(i => new DominantColorCluster(i, 0.2, 10 * i, 20 * i, 30 * i, $"#{30 * i:X2}{20 * i:X2}{10 * i:X2}"))
            .ToArray();

        var bars = ColorDetectionCore.ComputeDominantColorBars(width, height, clusters, maxBars: 5);
        foreach (var bar in bars)
        {
            bar.X.Should().BeGreaterThanOrEqualTo(0);
            bar.Y.Should().BeGreaterThanOrEqualTo(0);
            bar.Width.Should().BeGreaterThan(0);
            bar.Height.Should().BeGreaterThan(0);
            (bar.X + bar.Width).Should().BeLessThanOrEqualTo(width);
            (bar.Y + bar.Height).Should().BeLessThanOrEqualTo(height);
        }
    }

    [Fact]
    public void PhysicalDepthScalingAndHsvWrapOracle_ShouldMaintainExactPhysicalDomainAndRejectNonFiniteFloats()
    {
        for (var v = 0; v <= 255; v++)
        {
            ColorDetectionCore.ScaleUInt16ToByte((ushort)(v * 257)).Should().Be((byte)v);
            ColorDetectionCore.TryScaleFloat32ToByte(v / 255f, out var scaledFloat).Should().BeTrue();
            scaledFloat.Should().Be((byte)v);
        }

        ColorDetectionCore.TryScaleFloat32ToByte(-0.5f, out var clampedLow).Should().BeTrue();
        clampedLow.Should().Be(0);
        ColorDetectionCore.TryScaleFloat32ToByte(1.5f, out var clampedHigh).Should().BeTrue();
        clampedHigh.Should().Be(255);

        ColorDetectionCore.TryScaleFloat32ToByte(float.NaN, out _).Should().BeFalse();
        ColorDetectionCore.TryScaleFloat32ToByte(float.PositiveInfinity, out _).Should().BeFalse();
        ColorDetectionCore.TryScaleFloat32ToByte(float.NegativeInfinity, out _).Should().BeFalse();
        ColorDetectionCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        ColorDetectionCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        ColorDetectionCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();

        // Red wrap-around [170, 10] matches 0, 8, 175, 179 and excludes 90 (green/cyan).
        ColorDetectionCore.IsHsvPixelInRange(0, 200, 200, 170, 10, 150, 255, 150, 255).Should().BeTrue();
        ColorDetectionCore.IsHsvPixelInRange(175, 200, 200, 170, 10, 150, 255, 150, 255).Should().BeTrue();
        ColorDetectionCore.IsHsvPixelInRange(90, 200, 200, 170, 10, 150, 255, 150, 255).Should().BeFalse();
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("ColorDetectionCoreTest", OperatorType.ColorDetection, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }
}
