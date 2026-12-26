using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ArcCaliperCoreTests
{
    [Fact]
    public void Metadata_AndDefaults_ShouldMatchDeclaredAttributesPortsAndGenerationDependencies()
    {
        var operatorType = typeof(ArcCaliperOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ArcCaliperImageContractProvider));

        var depTypes = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Where(a => a.DependencyType != null)
            .Select(a => a.DependencyType!)
            .ToArray();
        depTypes.Should().Contain(new[]
        {
            typeof(ArcCaliperCore),
            typeof(ArcCaliperImageContractProvider),
            typeof(CaliperMeasurementEngine),
            typeof(IndustrialCaliperKernel),
            typeof(MeasurementStatisticsHelper),
            typeof(OperatorImageDepthHelper)
        });

        var inputPorts = operatorType
            .GetCustomAttributes<InputPortAttribute>(inherit: false)
            .Select(p => p.Name)
            .ToArray();
        inputPorts.Should().Equal("Image", "CenterX", "CenterY", "Radius", "StartAngle", "EndAngle", "Transition");

        var outputPorts = operatorType
            .GetCustomAttributes<OutputPortAttribute>(inherit: false)
            .ToDictionary(p => p.Name, StringComparer.Ordinal);
        outputPorts.Keys.Should().BeEquivalentTo(new[] { "Points", "Image" });
        outputPorts["Points"].Description.Should().Contain("实测亚像素半径");

        var op = CreateOperator();
        ArcCaliperCore.TryResolveParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.AngleStep.Should().Be(ArcCaliperCore.DefaultAngleStep);
        parsed.SearchHalfLength.Should().Be(ArcCaliperCore.DefaultSearchHalfLength);
        parsed.AveragingThickness.Should().Be(ArcCaliperCore.DefaultAveragingThickness);
        parsed.MinEdgeContrast.Should().Be(ArcCaliperCore.DefaultMinEdgeContrast);
        parsed.SelectionMode.Should().Be(ArcCaliperSelectionMode.Strongest);

        var paramAttrs = operatorType
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .ToDictionary(a => a.Name, StringComparer.Ordinal);
        paramAttrs["AngleStep"].DefaultValue.Should().Be(ArcCaliperCore.DefaultAngleStep);
        paramAttrs["SearchHalfLength"].DefaultValue.Should().Be(ArcCaliperCore.DefaultSearchHalfLength);
        paramAttrs["AveragingThickness"].DefaultValue.Should().Be(ArcCaliperCore.DefaultAveragingThickness);
        paramAttrs["MinEdgeContrast"].DefaultValue.Should().Be(ArcCaliperCore.DefaultMinEdgeContrast);
        paramAttrs["SelectionMode"].DefaultValue.Should().Be(ArcCaliperCore.DefaultSelectionMode);

        ArcCaliperCore.ComputeSampleCount(ArcCaliperCore.DefaultSearchHalfLength).Should().Be(33);
        ArcCaliperCore.ComputeSampleCount(2.0).Should().Be(17);
        ArcCaliperCore.ComputeSampleCount(20.0).Should().Be(103);
    }

    [Theory]
    [InlineData("AngleStep", "NaN")]
    [InlineData("AngleStep", "Infinity")]
    [InlineData("AngleStep", "-Infinity")]
    [InlineData("AngleStep", "∞")]
    [InlineData("AngleStep", "0,5")]
    [InlineData("AngleStep", "0.09")]
    [InlineData("AngleStep", "90.01")]
    [InlineData("SearchHalfLength", "NaN")]
    [InlineData("SearchHalfLength", "Infinity")]
    [InlineData("SearchHalfLength", "∞")]
    [InlineData("SearchHalfLength", "6,5")]
    [InlineData("SearchHalfLength", "1.99")]
    [InlineData("SearchHalfLength", "200.1")]
    [InlineData("AveragingThickness", "NaN")]
    [InlineData("AveragingThickness", "0.99")]
    [InlineData("AveragingThickness", "50.01")]
    [InlineData("MinEdgeContrast", "NaN")]
    [InlineData("MinEdgeContrast", "-∞")]
    [InlineData("MinEdgeContrast", "0.99")]
    [InlineData("MinEdgeContrast", "255.01")]
    [InlineData("SelectionMode", "Nearest")]
    [InlineData("SelectionMode", "")]
    public void ValidateParameters_WithMalformedNonFiniteOrOutOfRangeValues_ShouldReject(string paramName, string rawValue)
    {
        var sut = new ArcCaliperOperator(NullLogger<ArcCaliperOperator>.Instance);
        var op = CreateOperator((paramName, rawValue));

        ArcCaliperCore.ValidateParameters(op).IsValid.Should().BeFalse();
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_UnderDeDeAndTrTrCulturesWithJsonElements_ShouldParseInvariantly()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var cultureName in new[] { "de-DE", "tr-TR" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
                using var doc = JsonDocument.Parse(
                    """{"step": "0.5", "halfLen": 12.5, "thick": "7.5", "contrast": 18.25, "mode": "INNERMOST", "nan": "NaN", "inf": "∞"}""");

                var validOp = CreateOperator(
                    ("AngleStep", doc.RootElement.GetProperty("step").Clone()),
                    ("SearchHalfLength", doc.RootElement.GetProperty("halfLen").Clone()),
                    ("AveragingThickness", doc.RootElement.GetProperty("thick").Clone()),
                    ("MinEdgeContrast", doc.RootElement.GetProperty("contrast").Clone()),
                    ("SelectionMode", doc.RootElement.GetProperty("mode").Clone()));

                ArcCaliperCore.TryResolveParameters(validOp, out var parsed, out var error).Should().BeTrue(error);
                parsed.AngleStep.Should().BeApproximately(0.5, 1e-12);
                parsed.SearchHalfLength.Should().BeApproximately(12.5, 1e-12);
                parsed.AveragingThickness.Should().BeApproximately(7.5, 1e-12);
                parsed.MinEdgeContrast.Should().BeApproximately(18.25, 1e-12);
                parsed.SelectionMode.Should().Be(ArcCaliperSelectionMode.Innermost);

                ArcCaliperCore.ValidateParameters(CreateOperator(("AngleStep", doc.RootElement.GetProperty("nan").Clone())))
                    .IsValid.Should().BeFalse();
                ArcCaliperCore.ValidateParameters(CreateOperator(("MinEdgeContrast", doc.RootElement.GetProperty("inf").Clone())))
                    .IsValid.Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void TryResolveInputs_UnderDeDeAndTrTrCultures_ShouldParseStrictNumericTypesAndRejectInvalidTransitions()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            // Omitted inputs fall back to image geometric defaults
            ArcCaliperCore.TryResolveInputs(null, 240, 160, out var defaults, out var defaultErr).Should().BeTrue(defaultErr);
            defaults.CenterX.Should().Be(120);
            defaults.CenterY.Should().Be(80);
            defaults.Radius.Should().Be(40);
            defaults.NormalizedStartAngle.Should().Be(0.0);
            defaults.ArcSpan.Should().Be(360.0);
            defaults.Polarity.Should().Be("Both");

            // Accepts long, integral double, string integer, and JsonElement numbers/strings
            using var doc = JsonDocument.Parse("""{"r": 65.0, "start": "22.5", "end": 157.5, "tr": "POSITIVE"}""");
            var validInputs = new Dictionary<string, object>
            {
                ["CenterX"] = 110L,
                ["CenterY"] = "95",
                ["Radius"] = doc.RootElement.GetProperty("r").Clone(),
                ["StartAngle"] = doc.RootElement.GetProperty("start").Clone(),
                ["EndAngle"] = doc.RootElement.GetProperty("end").Clone(),
                ["Transition"] = doc.RootElement.GetProperty("tr").Clone()
            };

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            ArcCaliperCore.TryResolveInputs(validInputs, 240, 160, out var resolved, out var err).Should().BeTrue(err);
            resolved.CenterX.Should().Be(110);
            resolved.CenterY.Should().Be(95);
            resolved.Radius.Should().Be(65);
            resolved.NormalizedStartAngle.Should().BeApproximately(22.5, 1e-12);
            resolved.ArcSpan.Should().BeApproximately(135.0, 1e-12);
            resolved.Polarity.Should().Be("DarkToLight");

            // Transition aliases under tr-TR (dotless-i resilience) and strict misspelling rejection
            ArcCaliperCore.TryParseTransitionPolarity("DARKTOLIGHT", out var p1).Should().BeTrue();
            p1.Should().Be("DarkToLight");
            ArcCaliperCore.TryParseTransitionPolarity("LIGHTTODARK", out var p2).Should().BeTrue();
            p2.Should().Be("LightToDark");
            ArcCaliperCore.TryParseTransitionPolarity("BOTH", out var p3).Should().BeTrue();
            p3.Should().Be("Both");
            ArcCaliperCore.TryParseTransitionPolarity("positiv", out _).Should().BeFalse();
            ArcCaliperCore.TryParseTransitionPolarity("negativ", out _).Should().BeFalse();

            // Fractional or malformed integer inputs must fail instead of silently falling back to Width/2
            ArcCaliperCore.TryResolveInputs(new Dictionary<string, object> { ["CenterX"] = "10.5" }, 200, 200, out _, out _)
                .Should().BeFalse();
            ArcCaliperCore.TryResolveInputs(new Dictionary<string, object> { ["CenterY"] = 10.5 }, 200, 200, out _, out _)
                .Should().BeFalse();
            ArcCaliperCore.TryResolveInputs(new Dictionary<string, object> { ["Radius"] = 0 }, 200, 200, out _, out var radErr)
                .Should().BeFalse();
            radErr.Should().Contain("Radius");

            // Non-finite or comma-decimal angles must fail with "finite"
            foreach (var badAngle in new object[] { double.NaN, double.PositiveInfinity, "NaN", "Infinity", "∞", "45,5" })
            {
                ArcCaliperCore.TryResolveInputs(
                        new Dictionary<string, object> { ["StartAngle"] = badAngle, ["EndAngle"] = 180.0 },
                        200, 200, out _, out var angleErr)
                    .Should().BeFalse();
                angleErr.Should().Contain("finite");
            }

            // Zero span must fail with "span"
            ArcCaliperCore.TryResolveInputs(
                    new Dictionary<string, object> { ["StartAngle"] = 45.0, ["EndAngle"] = 45.0 },
                    200, 200, out _, out var spanErr)
                .Should().BeFalse();
            spanErr.Should().Contain("span");
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void BuildSampleAnglesDegrees_ShouldEliminate360FullCircleSeamDuplicate_AndKeepOpenArcEndpoints()
    {
        var fullCircle = ArcCaliperCore.BuildSampleAnglesDegrees(0.0, 360.0, 1.0);
        fullCircle.Should().HaveCount(360);
        fullCircle[0].Should().BeApproximately(0.0, 1e-12);
        fullCircle[^1].Should().BeApproximately(359.0, 1e-12);

        // Verify all 360 physical directions on unit circle are distinct (no 0/360 duplicate point)
        var unitVectors = fullCircle
            .Select(deg => (X: Math.Cos(deg * Math.PI / 180.0), Y: Math.Sin(deg * Math.PI / 180.0)))
            .ToArray();
        for (var i = 0; i < unitVectors.Length; i++)
        {
            for (var j = i + 1; j < unitVectors.Length; j++)
            {
                var chord = Math.Sqrt(
                    Math.Pow(unitVectors[i].X - unitVectors[j].X, 2) +
                    Math.Pow(unitVectors[i].Y - unitVectors[j].Y, 2));
                chord.Should().BeGreaterThan(0.01);
            }
        }

        var shiftedFullCircle = ArcCaliperCore.BuildSampleAnglesDegrees(
            ArcCaliperCore.NormalizeAngleDegrees(90.0),
            ArcCaliperCore.ComputePositiveArcSpanDegrees(90.0, 450.0),
            10.0);
        shiftedFullCircle.Should().HaveCount(36);
        shiftedFullCircle[0].Should().BeApproximately(90.0, 1e-12);
        shiftedFullCircle[^1].Should().BeApproximately(440.0, 1e-12);

        var openArc = ArcCaliperCore.BuildSampleAnglesDegrees(20.0, 140.0, 1.0);
        openArc.Should().HaveCount(141);
        openArc[0].Should().BeApproximately(20.0, 1e-12);
        openArc[^1].Should().BeApproximately(160.0, 1e-12);
    }

    [Fact]
    public void IsBandWithinImage_ShouldEnforceExactFourCornerRadialAndTangentialEnvelope()
    {
        // Regression for old px < Width - 6 bug: px = 93.999 -> endX = 99.999 > 99.0 (Width - 1)
        ArcCaliperCore.IsBandWithinImage(100, 100, 87.999, 50.0, 99.999, 50.0, 5.0).Should().BeFalse();
        ArcCaliperCore.IsBandWithinImage(100, 100, 87.0, 50.0, 99.0, 50.0, 5.0).Should().BeTrue();

        // Tangential half-thickness envelope near top border y = 2.0
        // thickness = 5.0 -> halfThickness = 2.5 -> top corner y = -0.5 < 0 -> out of bounds
        ArcCaliperCore.IsBandWithinImage(100, 100, 20.0, 2.0, 32.0, 2.0, 5.0).Should().BeFalse();
        // thickness = 1.0 -> single center line (halfThickness = 0) -> y = 2.0 >= 0 -> within bounds
        ArcCaliperCore.IsBandWithinImage(100, 100, 20.0, 2.0, 32.0, 2.0, 1.0).Should().BeTrue();
    }

    [Fact]
    public void TrySelectEdge_AndSubpixelRadiusGeometry_ShouldSupportAllSelectionModesAndFlatTransform()
    {
        const int sampleCount = 33; // nominal center index = 16.0
        var candidates = new[]
        {
            new IndustrialCaliperEdge(8.25, 24.0, IndustrialCaliperPolarity.DarkToLight),
            new IndustrialCaliperEdge(15.5, 18.0, IndustrialCaliperPolarity.DarkToLight),
            new IndustrialCaliperEdge(24.75, 46.0, IndustrialCaliperPolarity.DarkToLight)
        };

        ArcCaliperCore.TrySelectEdge(candidates, ArcCaliperSelectionMode.Strongest, sampleCount, out var strongest)
            .Should().BeTrue();
        strongest.Position.Should().Be(24.75);

        ArcCaliperCore.TrySelectEdge(candidates, ArcCaliperSelectionMode.Innermost, sampleCount, out var innermost)
            .Should().BeTrue();
        innermost.Position.Should().Be(8.25);

        ArcCaliperCore.TrySelectEdge(candidates, ArcCaliperSelectionMode.Outermost, sampleCount, out var outermost)
            .Should().BeTrue();
        outermost.Position.Should().Be(24.75);

        ArcCaliperCore.TrySelectEdge(candidates, ArcCaliperSelectionMode.ClosestToNominal, sampleCount, out var closest)
            .Should().BeTrue();
        closest.Position.Should().Be(15.5);

        // Subpixel radial distance recovery along 36.87 deg ray with nominal radius = 50, searchHalfLength = 6
        var angleRad = 36.86989764584402 * Math.PI / 180.0;
        var (startX, startY, endX, endY) = ArcCaliperCore.ComputeRadialScanEndpoints(100, 100, 50, angleRad, 6.0);
        // True radius 52.25 corresponds to t = (2.25 + 6) / 12 = 0.6875 -> profilePosition = 0.6875 * 32 = 22.0
        var subpixPoint = IndustrialCaliperKernel.InterpolatePosition(
            new Position(startX, startY),
            new Position(endX, endY),
            profilePosition: 22.0,
            sampleCount: sampleCount);
        var measuredRadius = ArcCaliperCore.ComputeMeasuredRadius(100, 100, subpixPoint.X, subpixPoint.Y);
        measuredRadius.Should().BeApproximately(52.25, 1e-9);

        // Working domain linear transform: constant image -> 0f, valid range -> [0, 255]
        ArcCaliperCore.ComputeWorkingDomainTransform(4095.0, 4095.0).Should().Be((0.0, 0.0));
        var (scale, shift) = ArcCaliperCore.ComputeWorkingDomainTransform(1000.0, 5000.0);
        ((1000.0 * scale) + shift).Should().BeApproximately(0.0, 1e-12);
        ((5000.0 * scale) + shift).Should().BeApproximately(255.0, 1e-12);
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28ExactVariantsAndAvoidMinMaxPolicy()
    {
        var contracts = OperatorImageContractResolver.Resolve(typeof(ArcCaliperOperator), OperatorType.ArcCaliper);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().BeEquivalentTo(new[] { "CV_8U", "CV_16U", "CV_32F" });
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).Should().HaveCount(19);
    }

    [Fact]
    public async Task ExecuteAsync_PureManagedGuards_ShouldHandleCancellationAndInvalidParameters()
    {
        var sut = new ArcCaliperOperator(NullLogger<ArcCaliperOperator>.Instance);

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            Func<Task> act = () => sut.ExecuteAsync(CreateOperator(), null, cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        var invalidParamResult = await sut.ExecuteAsync(CreateOperator(("AngleStep", "NaN")), null);
        invalidParamResult.IsSuccess.Should().BeFalse();
        invalidParamResult.ErrorMessage.Should().Contain("AngleStep");
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("ArcCaliper", OperatorType.ArcCaliper, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    [Fact]
    public void TryResolveInputs_WhenExtremeFiniteAnglesOverflowDifferenceToInfinity_ShouldFailClosedInsteadOfNaNBypass()
    {
        double.IsNaN(ArcCaliperCore.ComputePositiveArcSpanDegrees(-1e308, 1e308)).Should().BeTrue();

        var inputs = new Dictionary<string, object>
        {
            ["StartAngle"] = -1e308,
            ["EndAngle"] = 1e308
        };
        ArcCaliperCore.TryResolveInputs(inputs, 200, 200, out _, out var error).Should().BeFalse();
        error.Should().Contain("span");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.4)]
    [InlineData(0.25)]
    public void TryDetectAndSelectEdge_Across1x25x4xOversampling_ShouldLocateContinuousStepEdgeWithin005Px(double samplePitchPx)
    {
        const double searchHalfLength = 16.0;
        const double trueEdgeOffsetPx = 12.37;
        var sampleCount = (int)Math.Round((2.0 * searchHalfLength) / samplePitchPx) + 1;
        var profile = new double[sampleCount];
        var invDenom = 1.0 / (0.6 * Math.Sqrt(2.0));
        for (var i = 0; i < sampleCount; i++)
        {
            var x = i * samplePitchPx;
            var step = 0.5 * (1.0 + ApproximateErf((x - trueEdgeOffsetPx) * invDenom));
            profile[i] = 210.0 - (170.0 * step);
        }

        var scanParams = new ArcCaliperScanParameters(1.0, searchHalfLength, 5.0, 6.0, ArcCaliperSelectionMode.Strongest);
        var ok = ArcCaliperCore.TryDetectAndSelectEdge(
            profile,
            searchHalfLength,
            "LightToDark",
            scanParams,
            CancellationToken.None,
            out var selectedEdge);

        ok.Should().BeTrue();
        Math.Abs(selectedEdge.PhysicalPositionPx - trueEdgeOffsetPx).Should().BeLessThan(0.05);
        selectedEdge.Polarity.Should().Be(CaliperEdgePolarity.LightToDark);
        selectedEdge.Strength.Should().BeGreaterThan(100.0);
    }

    private static double ApproximateErf(double x)
    {
        var sign = x < 0.0 ? -1.0 : 1.0;
        var ax = Math.Abs(x);
        var t = 1.0 / (1.0 + (0.3275911 * ax));
        var y = 1.0 - (((((((((1.061405429 * t) - 1.453152027) * t) + 1.421413741) * t) - 0.284496736) * t) + 0.254829592) * t * Math.Exp(-(ax * ax)));
        return sign * y;
    }

    [Fact]
    public void TryResolveInputs_WithOperatorParameterFallbacks_ShouldWorkWithoutPortWiringAndPreferConnectedPorts()
    {
        var inputPorts = typeof(ArcCaliperOperator)
            .GetCustomAttributes<InputPortAttribute>(inherit: false)
            .ToDictionary(p => p.Name, StringComparer.Ordinal);
        inputPorts["CenterX"].IsRequired.Should().BeFalse();
        inputPorts["CenterY"].IsRequired.Should().BeFalse();
        inputPorts["Radius"].IsRequired.Should().BeFalse();

        var op = CreateOperator(
            ("CenterX", 160),
            ("CenterY", 155),
            ("Radius", 82),
            ("StartAngle", 65.0),
            ("EndAngle", 360.0),
            ("Transition", "negative"));

        ArcCaliperCore.ValidateParameters(op).IsValid.Should().BeTrue();
        ArcCaliperCore.TryResolveInputs(op, inputs: null, imageWidth: 320, imageHeight: 320, out var fromParams, out var err)
            .Should().BeTrue(err);
        fromParams.CenterX.Should().Be(160);
        fromParams.CenterY.Should().Be(155);
        fromParams.Radius.Should().Be(82);
        fromParams.NormalizedStartAngle.Should().BeApproximately(65.0, 1e-9);
        fromParams.ArcSpan.Should().BeApproximately(295.0, 1e-9);
        fromParams.Polarity.Should().Be("LightToDark");

        // Connected input ports must override operator fallback parameters while preserving unconnected center parameter fallbacks
        var overrideInputs = new Dictionary<string, object>
        {
            ["CenterX"] = 120,
            ["Radius"] = 50,
            ["Transition"] = "positive"
        };
        ArcCaliperCore.TryResolveInputs(op, overrideInputs, 320, 320, out var overridden, out var err2)
            .Should().BeTrue(err2);
        overridden.CenterX.Should().Be(120);
        overridden.CenterY.Should().Be(155);
        overridden.Radius.Should().Be(50);
        overridden.Polarity.Should().Be("DarkToLight");

        // Connecting only Radius input must still preserve CenterX/CenterY parameter fallbacks when parameter Radius > 0
        var radiusOnlyInputs = new Dictionary<string, object> { ["Radius"] = 50 };
        ArcCaliperCore.TryResolveInputs(op, radiusOnlyInputs, 320, 320, out var radiusOnly, out var errRadiusOnly)
            .Should().BeTrue(errRadiusOnly);
        radiusOnly.CenterX.Should().Be(160);
        radiusOnly.CenterY.Should().Be(155);
        radiusOnly.Radius.Should().Be(50);

        // Parameter Radius=0 triggers automatic image-center fallback when no port is wired
        var autoOp = CreateOperator(("CenterX", 0), ("CenterY", 0), ("Radius", 0));
        ArcCaliperCore.TryResolveInputs(autoOp, inputs: null, 240, 180, out var autoResolved, out var err3)
            .Should().BeTrue(err3);
        autoResolved.CenterX.Should().Be(120);
        autoResolved.CenterY.Should().Be(90);
        autoResolved.Radius.Should().Be(45);
    }
}
