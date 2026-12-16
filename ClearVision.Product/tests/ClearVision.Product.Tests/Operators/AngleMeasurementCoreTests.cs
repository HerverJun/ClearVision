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
using FluentAssertions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class AngleMeasurementCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_GenerationDependencies_ImageContracts_AndSingleParameterCnfRules()
    {
        var operatorType = typeof(AngleMeasurementOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var imageContractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        imageContractAttr.Should().NotBeNull();
        imageContractAttr!.ProviderType.Should().Be(typeof(AngleMeasurementImageContractProvider));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(new[]
        {
            typeof(AngleMeasurementCore),
            typeof(AngleMeasurementImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(MeasurementGeometryHelper),
            typeof(OperatorImageDepthHelper)
        });

        var ruleAttributes = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttributes.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(group => group.Count() == 1, "each parameter must have at most one CNF rule");

        var rulesByParam = ruleAttributes.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["Point1X"].SatisfiedByInputPorts.Should().BeEquivalentTo("Point1", "Line1", "Line2");
        rulesByParam["Point1Y"].SatisfiedByInputPorts.Should().BeEquivalentTo("Point1", "Line1", "Line2");
        rulesByParam["Point2X"].SatisfiedByInputPorts.Should().BeEquivalentTo("Point2", "Line1", "Line2");
        rulesByParam["Point2Y"].SatisfiedByInputPorts.Should().BeEquivalentTo("Point2", "Line1", "Line2");
        rulesByParam["Point3X"].SatisfiedByInputPorts.Should().BeEquivalentTo("Point3", "Line1", "Line2");
        rulesByParam["Point3Y"].SatisfiedByInputPorts.Should().BeEquivalentTo("Point3", "Line1", "Line2");
        rulesByParam["Unit"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);

        var contracts = OperatorImageContractResolver.Resolve(operatorType, OperatorType.AngleMeasurement);
        var imageContract = contracts.Should().ContainSingle().Subject;
        imageContract.InputPort.Should().Be("Image");
        imageContract.SupportedDepths.Should().BeEquivalentTo("CV_8U", "CV_16U", "CV_32F");
        imageContract.SupportedChannels.Should().BeEquivalentTo(new[] { 1, 3, 4 });
        imageContract.NativeDepths.Should().Equal("CV_8U");
        imageContract.OutputDepthPolicy.Should().Contain("CV_8UC3");
        imageContract.Variants.Should().ContainSingle(v =>
            v.Depth == "CV_32F" &&
            v.Channels == 4 &&
            v.Admission == ImageContractAdmission.Allowed &&
            v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite);
        imageContract.Variants.Should().ContainSingle(v =>
            v.Depth == "CV_16U" &&
            v.Channels == 2 &&
            v.Admission == ImageContractAdmission.Rejected &&
            v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var scannedMetadata = new OperatorFactory().GetMetadata(OperatorType.AngleMeasurement)!;
        var violations = OperatorParameterConstraintEvaluator.Validate(
            scannedMetadata,
            new Dictionary<string, object?>
            {
                ["Point1X"] = "<pending>",
                ["Point1Y"] = "<pending>",
                ["Point2X"] = "<pending>",
                ["Point2Y"] = "<pending>",
                ["Point3X"] = "<pending>",
                ["Point3Y"] = "<pending>",
                ["Unit"] = "Degree"
            },
            satisfiedInputPorts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Line1", "Line2" });
        violations.Should().BeEmpty();
    }

    [Fact]
    public void TryMeasure_SingleSidedOrInvalidLinePort_ShouldFailClosedWithoutFallingBackToPointsOrDefaults()
    {
        var op = CreateOperator();
        var validPointsAndSingleLine1 = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 100, 0),
            ["Point1"] = new Position(0, 0),
            ["Point2"] = new Position(50, 50),
            ["Point3"] = new Position(100, 0)
        };

        AngleMeasurementCore.TryMeasure(op, validPointsAndSingleLine1, out _, out var err1)
            .Should().BeFalse();
        err1.Should().Contain("Line2");

        var singleLine2Only = new Dictionary<string, object>
        {
            ["Line2"] = new LineData(0, 0, 0, 100)
        };
        AngleMeasurementCore.TryMeasure(op, singleLine2Only, out _, out var err2)
            .Should().BeFalse();
        err2.Should().Contain("Line1");

        var nullSecondLine = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 100, 0),
            ["Line2"] = null!
        };
        AngleMeasurementCore.TryMeasure(op, nullSecondLine, out _, out var errNull)
            .Should().BeFalse();
        errNull.Should().Contain("Line2");

        var invalidTypeLine = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 100, 0),
            ["Line2"] = "not-a-line"
        };
        AngleMeasurementCore.TryMeasure(op, invalidTypeLine, out _, out var errBadType)
            .Should().BeFalse();
        errBadType.Should().Contain("Line2");

        // Incomplete line dictionary (mixing StartX without EndX/EndY) must fail closed
        var incompleteDictLine = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 100, 0),
            ["Line2"] = new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["X2"] = 50.0, ["Y2"] = 50.0 }
        };
        AngleMeasurementCore.TryMeasure(op, incompleteDictLine, out _, out _)
            .Should().BeFalse();

        // When both Line1 and Line2 are valid, hidden/overridden fallback coordinate parameters must remain isolated.
        var opWithBrokenFallback = CreateOperator(("Point1X", "invalid_hidden_coord"));
        var bothValidLines = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 100, 0),
            ["Line2"] = new LineData(0, 0, 0, 100)
        };
        AngleMeasurementCore.TryMeasure(opWithBrokenFallback, bothValidLines, out var isolatedResult, out var isolatedErr)
            .Should().BeTrue(isolatedErr);
        isolatedResult.AngleDegrees.Should().BeApproximately(90.0, 1e-9);
    }

    [Fact]
    public void TryMeasure_PartialPointPorts_ShouldFailClosedWithoutMixingFallbackParameters()
    {
        var op = CreateOperator();

        var onlyPoint1 = new Dictionary<string, object>
        {
            ["Point1"] = new Position(10, 20)
        };
        AngleMeasurementCore.TryMeasure(op, onlyPoint1, out _, out var err1)
            .Should().BeFalse();
        err1.Should().Contain("partial");

        var onlyPoint1And2 = new Dictionary<string, object>
        {
            ["Point1"] = new Position(0, 0),
            ["Point2"] = new Position(50, 50)
        };
        AngleMeasurementCore.TryMeasure(op, onlyPoint1And2, out _, out var err12)
            .Should().BeFalse();
        err12.Should().Contain("Point3");

        var onlyPoint2And3 = new Dictionary<string, object>
        {
            ["Point2"] = new Position(50, 50),
            ["Point3"] = new Position(100, 50)
        };
        AngleMeasurementCore.TryMeasure(op, onlyPoint2And3, out _, out _)
            .Should().BeFalse();

        var nullPoint3 = new Dictionary<string, object>
        {
            ["Point1"] = new Position(0, 0),
            ["Point2"] = new Position(50, 50),
            ["Point3"] = null!
        };
        AngleMeasurementCore.TryMeasure(op, nullPoint3, out _, out var errNull)
            .Should().BeFalse();
        errNull.Should().Contain("non-null");

        // Complete 3-point ports should isolate fallback coordinate parameters.
        var opWithInvalidFallback = CreateOperator(("Point3Y", "not_a_number"));
        var allThreePoints = new Dictionary<string, object>
        {
            ["Point1"] = new Position(0, 0),
            ["Point2"] = new Position(10, 0),
            ["Point3"] = new Position(10, 10)
        };
        AngleMeasurementCore.TryMeasure(opWithInvalidFallback, allThreePoints, out var result, out var okErr)
            .Should().BeTrue(okErr);
        result.InputMode.Should().Be("ThreePointsInput");
        result.AngleDegrees.Should().BeApproximately(90.0, 1e-9);
    }

    [Fact]
    public void TryMeasure_ZeroLengthSegments_CoincidentVertices_AndNonFiniteCoordinates_ShouldFailClosed()
    {
        var op = CreateOperator();

        // Zero-length Line1 (previously slipped through as parallel 0 deg!)
        var zeroLine1 = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(25, 25, 25, 25),
            ["Line2"] = new LineData(0, 0, 100, 0)
        };
        AngleMeasurementCore.TryMeasure(op, zeroLine1, out _, out var zeroLineErr)
            .Should().BeFalse();
        zeroLineErr.Should().Contain("DegenerateGeometry");

        // Near-zero Line2 (< 1e-6 px) via dictionary
        var nearZeroLine2 = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 100, 0),
            ["Line2"] = new Dictionary<string, object>
            {
                ["StartX"] = 10.0,
                ["StartY"] = 10.0,
                ["EndX"] = 10.0 + 5e-7,
                ["EndY"] = 10.0
            }
        };
        AngleMeasurementCore.TryMeasure(op, nearZeroLine2, out _, out var nearZeroLineErr)
            .Should().BeFalse();
        nearZeroLineErr.Should().Contain("DegenerateGeometry");

        // Non-finite LineData
        var nanLine = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(float.NaN, 0, 100, 0),
            ["Line2"] = new LineData(0, 0, 0, 100)
        };
        AngleMeasurementCore.TryMeasure(op, nanLine, out _, out var nanLineErr)
            .Should().BeFalse();
        nanLineErr.Should().Contain("DegenerateGeometry");

        // Near-zero arm in ThreePoints mode (< 1e-6 px)
        var nearZeroArmPoints = new Dictionary<string, object>
        {
            ["Point1"] = new Position(50.0, 50.0),
            ["Point2"] = new Position(50.0 + 4e-7, 50.0),
            ["Point3"] = new Position(100.0, 50.0)
        };
        AngleMeasurementCore.TryMeasure(op, nearZeroArmPoints, out _, out var nearZeroArmErr)
            .Should().BeFalse();
        nearZeroArmErr.Should().Contain("DegenerateGeometry");

        // Second arm coincident with vertex Point2 == Point3
        var secondArmZero = new Dictionary<string, object>
        {
            ["Point1"] = new Position(10.0, 50.0),
            ["Point2"] = new Position(60.0, 50.0),
            ["Point3"] = new Position(60.0, 50.0)
        };
        AngleMeasurementCore.TryMeasure(op, secondArmZero, out _, out var secondArmErr)
            .Should().BeFalse();
        secondArmErr.Should().Contain("DegenerateGeometry");

        // Non-finite Point2d / Position
        var infPointInputs = new Dictionary<string, object>
        {
            ["Point1"] = new Point2d(0.0, 0.0),
            ["Point2"] = new Point2d(double.PositiveInfinity, 10.0),
            ["Point3"] = new Point2d(20.0, 10.0)
        };
        AngleMeasurementCore.TryMeasure(op, infPointInputs, out _, out var infPointErr)
            .Should().BeFalse();
        infPointErr.Should().Contain("DegenerateGeometry");

        // Regression fix: valid intersecting V-corner lines meeting at Line1.Start and Line2.End must NOT fail,
        // and uncertainty must be invariant to swapping Start/End orientation!
        var sharedCornerLines = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(50.0f, 50.0f, 110.0f, 50.0f),
            ["Line2"] = new LineData(110.0f, 110.0f, 50.0f, 50.0f)
        };
        var reversedCornerLines = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(110.0f, 50.0f, 50.0f, 50.0f),
            ["Line2"] = new LineData(50.0f, 50.0f, 110.0f, 110.0f)
        };
        AngleMeasurementCore.TryMeasure(op, sharedCornerLines, out var cornerResult, out var cornerErr)
            .Should().BeTrue(cornerErr);
        AngleMeasurementCore.TryMeasure(op, reversedCornerLines, out var reversedResult, out var reversedErr)
            .Should().BeTrue(reversedErr);

        cornerResult.AngleDegrees.Should().BeApproximately(45.0, 1e-6);
        cornerResult.HasIntersection.Should().BeTrue();
        cornerResult.Vertex.X.Should().BeApproximately(50.0, 1e-6);
        cornerResult.Vertex.Y.Should().BeApproximately(50.0, 1e-6);
        cornerResult.UncertaintyDeg.Should().BeApproximately(reversedResult.UncertaintyDeg, 1e-12);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(30.0)]
    [InlineData(45.0)]
    [InlineData(60.0)]
    [InlineData(90.0)]
    [InlineData(120.0)]
    [InlineData(135.0)]
    [InlineData(180.0)]
    public void TryMeasure_ThreePointAnglesAcross0To180_ShouldMatchExactDegreesAndRadians(double targetDegrees)
    {
        var degOp = CreateOperator(("Unit", "Degree"));
        var radOp = CreateOperator(("Unit", "Radian"));
        var targetRad = targetDegrees * Math.PI / 180.0;
        const double armRadius = 100.0;

        var inputs = new Dictionary<string, object>
        {
            ["Point1"] = new Position(50.0 + armRadius, 50.0),
            ["Point2"] = new Position(50.0, 50.0),
            ["Point3"] = new Position(50.0 + (armRadius * Math.Cos(targetRad)), 50.0 + (armRadius * Math.Sin(targetRad)))
        };

        AngleMeasurementCore.TryMeasure(degOp, inputs, out var degRes, out var err1).Should().BeTrue(err1);
        AngleMeasurementCore.TryMeasure(radOp, inputs, out var radRes, out var err2).Should().BeTrue(err2);

        degRes.Angle.Should().BeApproximately(targetDegrees, 1e-10);
        radRes.Angle.Should().BeApproximately(targetRad, 1e-12);
        degRes.AngleRadians.Should().BeApproximately(targetRad, 1e-12);
        radRes.AngleDegrees.Should().BeApproximately(targetDegrees, 1e-10);
    }

    [Fact]
    public void TryMeasure_ParallelLines_AndPointTypeSigmaHierarchy_ShouldBeExactAndFinite()
    {
        var degOp = CreateOperator(("Unit", "Degree"));

        // Anti-parallel horizontal lines: undirected line direction angle is 0, no intersection
        var parallelInputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(10.0f, 20.0f, 90.0f, 20.0f),
            ["Line2"] = new LineData(110.0f, 60.0f, 30.0f, 60.0f)
        };

        AngleMeasurementCore.TryMeasure(degOp, parallelInputs, out var parallelDeg, out var errDeg)
            .Should().BeTrue(errDeg);
        parallelDeg.HasIntersection.Should().BeFalse();
        parallelDeg.InputMode.Should().Be("TwoLinesNoIntersection");
        parallelDeg.Angle.Should().Be(0.0);
        parallelDeg.AngleDegrees.Should().Be(0.0);
        parallelDeg.AngleRadians.Should().Be(0.0);
        double.IsFinite(parallelDeg.Vertex.X).Should().BeTrue();
        double.IsFinite(parallelDeg.Vertex.Y).Should().BeTrue();
        parallelDeg.Vertex.X.Should().BeApproximately(60.0, 1e-6);
        parallelDeg.Vertex.Y.Should().BeApproximately(40.0, 1e-6);
        double.IsFinite(parallelDeg.UncertaintyDeg).Should().BeTrue();
        double.IsFinite(parallelDeg.Confidence).Should().BeTrue();

        var parallelPlan = AngleMeasurementCore.BuildOverlayPlan(parallelDeg, 200, 120);
        parallelPlan.HasVertexMarker.Should().BeFalse();
        parallelPlan.Segments.Should().NotContain(s => s.Role == AngleOverlayColorRole.ExtensionGuide);

        // Point2d (sigma 0.05) < Point2f (sigma 0.08) < Point (sigma 0.5) uncertainty hierarchy
        AngleMeasurementCore.TryMeasure(
            degOp,
            new Dictionary<string, object>
            {
                ["Point1"] = new Point2d(0, 0),
                ["Point2"] = new Point2d(20, 0),
                ["Point3"] = new Point2d(20, 20)
            },
            out var p2dRes,
            out _).Should().BeTrue();
        AngleMeasurementCore.TryMeasure(
            degOp,
            new Dictionary<string, object>
            {
                ["Point1"] = new Point2f(0, 0),
                ["Point2"] = new Point2f(20, 0),
                ["Point3"] = new Point2f(20, 20)
            },
            out var p2fRes,
            out _).Should().BeTrue();
        AngleMeasurementCore.TryMeasure(
            degOp,
            new Dictionary<string, object>
            {
                ["Point1"] = new Point(0, 0),
                ["Point2"] = new Point(20, 0),
                ["Point3"] = new Point(20, 20)
            },
            out var ptIntRes,
            out _).Should().BeTrue();

        p2dRes.UncertaintyDeg.Should().BeLessThan(p2fRes.UncertaintyDeg);
        p2fRes.UncertaintyDeg.Should().BeLessThan(ptIntRes.UncertaintyDeg);
    }

    [Fact]
    public void BuildOverlayPlan_WithFarIntersectionAt1e7_AndFarThreePointCoords_ShouldClipWithinSafeEnvelope()
    {
        var op = CreateOperator(("Unit", "Degree"));

        // Line1 along Y = 50; Line2 starts at (0, 60) with tiny downward slope -1e-6 -> intersects at X = 1e7, Y = 50!
        var nearParallelFarInputs = new Dictionary<string, object>
        {
            ["Line1"] = new Dictionary<string, object>
            {
                ["StartX"] = 20.0,
                ["StartY"] = 50.0,
                ["EndX"] = 180.0,
                ["EndY"] = 50.0
            },
            ["Line2"] = new Dictionary<string, object>
            {
                ["StartX"] = 20.0,
                ["StartY"] = 60.0 - (20.0 * 1e-6),
                ["EndX"] = 180.0,
                ["EndY"] = 60.0 - (180.0 * 1e-6)
            }
        };

        AngleMeasurementCore.TryMeasure(op, nearParallelFarInputs, out var measurement, out var error)
            .Should().BeTrue(error);
        measurement.HasIntersection.Should().BeTrue();
        measurement.Vertex.X.Should().BeApproximately(1e7, 1.0);
        measurement.Vertex.Y.Should().BeApproximately(50.0, 1e-6);

        var plan = AngleMeasurementCore.BuildOverlayPlan(measurement, imageWidth: 320, imageHeight: 240);

        // Far intersection is outside safe viewport, so vertex circle and arc MUST NOT be emitted!
        plan.HasVertexMarker.Should().BeFalse();
        plan.Circles.Should().BeEmpty();
        plan.ArcPolyline.Should().BeEmpty();

        // Clipped dashed extension guides MUST be emitted and stay strictly within [-16384, 16384].
        plan.Segments.Should().Contain(s => s.Role == AngleOverlayColorRole.ExtensionGuide);
        foreach (var seg in plan.Segments)
        {
            seg.StartX.Should().BeInRange(-AngleMeasurementCore.SafeFixedPointDrawLimit, AngleMeasurementCore.SafeFixedPointDrawLimit);
            seg.StartY.Should().BeInRange(-AngleMeasurementCore.SafeFixedPointDrawLimit, AngleMeasurementCore.SafeFixedPointDrawLimit);
            seg.EndX.Should().BeInRange(-AngleMeasurementCore.SafeFixedPointDrawLimit, AngleMeasurementCore.SafeFixedPointDrawLimit);
            seg.EndY.Should().BeInRange(-AngleMeasurementCore.SafeFixedPointDrawLimit, AngleMeasurementCore.SafeFixedPointDrawLimit);
        }

        plan.LabelAnchor.X.Should().BeInRange(0, 319);
        plan.LabelAnchor.Y.Should().BeInRange(0, 239);

        // Three-point mode with far off-screen vertex at 1e7 must also clip safely into [-16384, 16384]
        AngleMeasurementCore.TryMeasure(
            op,
            new Dictionary<string, object>
            {
                ["Point1"] = new Position(40.0, 60.0),
                ["Point2"] = new Position(1e7, 60.0),
                ["Point3"] = new Position(40.0, 120.0)
            },
            out var farThreePt,
            out var farThreeErr).Should().BeTrue(farThreeErr);
        var threePtPlan = AngleMeasurementCore.BuildOverlayPlan(farThreePt, 320, 240);
        threePtPlan.HasVertexMarker.Should().BeFalse();
        threePtPlan.Circles.Should().OnlyContain(c =>
            c.CenterX >= -AngleMeasurementCore.SafeFixedPointDrawLimit &&
            c.CenterX <= AngleMeasurementCore.SafeFixedPointDrawLimit &&
            c.CenterY >= -AngleMeasurementCore.SafeFixedPointDrawLimit &&
            c.CenterY <= AngleMeasurementCore.SafeFixedPointDrawLimit);
        threePtPlan.Segments.Should().OnlyContain(s =>
            s.StartX >= -AngleMeasurementCore.SafeFixedPointDrawLimit &&
            s.StartX <= AngleMeasurementCore.SafeFixedPointDrawLimit &&
            s.EndX >= -AngleMeasurementCore.SafeFixedPointDrawLimit &&
            s.EndX <= AngleMeasurementCore.SafeFixedPointDrawLimit);

        // Direct Liang-Barsky check with extreme +-1e8 coordinates and non-finite coordinates
        var viewport = AngleMeasurementCore.CreateSafeViewport(4096, 4096, marginPx: 128.0);
        AngleMeasurementCore.TryClipSegmentLiangBarsky(-1e8, -1e8, 1e8, 1e8, viewport, out var clipped)
            .Should().BeTrue();
        clipped.StartX.Should().BeInRange(-AngleMeasurementCore.SafeFixedPointDrawLimit, AngleMeasurementCore.SafeFixedPointDrawLimit);
        clipped.EndX.Should().BeInRange(-AngleMeasurementCore.SafeFixedPointDrawLimit, AngleMeasurementCore.SafeFixedPointDrawLimit);

        AngleMeasurementCore.TryClipSegmentLiangBarsky(1e6, 1e6, 2e6, 1e6, viewport, out _)
            .Should().BeFalse();
        AngleMeasurementCore.TryClipSegmentLiangBarsky(double.NaN, 0, 10, 10, viewport, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void TryMeasure_AndValidateParameters_UnderTurkishCulture_ShouldUseInvariantCultureAndRejectInvalidNumbers()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var turkish = CultureInfo.GetCultureInfo("tr-TR");
            CultureInfo.CurrentCulture = turkish;
            CultureInfo.CurrentUICulture = turkish;

            using var doc = JsonDocument.Parse("""{"unit":"RADIAN","p1x":"10.5","p3x":20.5,"pt":{"x":10.25,"y":"20.25"},"line":{"x1":0.5,"y1":10.0,"x2":80.5,"y2":10.0}}""");
            var op = CreateOperator(
                ("Unit", doc.RootElement.GetProperty("unit").Clone()),
                ("Point1X", doc.RootElement.GetProperty("p1x").Clone()),
                ("Point1Y", "20.5"),
                ("Point2X", 10.5),
                ("Point2Y", 10.5),
                ("Point3X", doc.RootElement.GetProperty("p3x").Clone()),
                ("Point3Y", "10.5"));

            AngleMeasurementCore.ValidateParameters(op).IsValid.Should().BeTrue();
            AngleMeasurementCore.TryMeasure(op, inputs: null, out var fallbackResult, out var err)
                .Should().BeTrue(err);
            fallbackResult.CanonicalUnit.Should().Be("Radian");
            fallbackResult.InputMode.Should().Be("ThreePointsParameters");
            fallbackResult.Angle.Should().BeApproximately(Math.PI / 2.0, 1e-12);

            var plan = AngleMeasurementCore.BuildOverlayPlan(fallbackResult, 160, 120);
            plan.LabelText.Should().Be("Angle: 1.5708 Radian");

            // Point string, JsonElement object & legacy Hashtable inputs under tr-TR
            var portInputs = new Dictionary<string, object>
            {
                ["point1"] = doc.RootElement.GetProperty("pt").Clone(),
                ["point2"] = new Hashtable { ["x"] = "10.25", ["y"] = "10.25" },
                ["point3"] = new Point2f(20.25f, 10.25f)
            };
            AngleMeasurementCore.TryMeasure(op, portInputs, out var portResult, out var portErr)
                .Should().BeTrue(portErr);
            portResult.AngleDegrees.Should().BeApproximately(90.0, 1e-6);

            // JsonElement line object under tr-TR
            var jsonLineInputs = new Dictionary<string, object>
            {
                ["Line1"] = doc.RootElement.GetProperty("line").Clone(),
                ["Line2"] = new LineData(40.5f, 0.0f, 40.5f, 80.0f)
            };
            AngleMeasurementCore.TryMeasure(op, jsonLineInputs, out var lineResult, out var lineErr)
                .Should().BeTrue(lineErr);
            lineResult.AngleDegrees.Should().BeApproximately(90.0, 1e-6);

            // Fallback coordinates (Point1X..Point3Y) are overridable via Line1/Line2 or Point1/Point2/Point3 ports:
            // ValidateParameters (called without connection context by ValidateFlow / RuntimePackageExporter) defers them,
            // while TryMeasure fails closed when no ports override them and succeeds when geometry ports are connected.
            foreach (var badFallbackOp in new[]
                     {
                         CreateOperator(("Point1X", "10,5")),
                         CreateOperator(("Point1Y", true)),
                         CreateOperator(("Point2Y", "Infinity"))
                     })
            {
                AngleMeasurementCore.ValidateParameters(badFallbackOp).IsValid.Should().BeTrue();
                AngleMeasurementCore.TryMeasure(badFallbackOp, inputs: null, out _, out _).Should().BeFalse();
                AngleMeasurementCore.TryMeasure(badFallbackOp, jsonLineInputs, out var overriddenLineRes, out var overriddenErr)
                    .Should().BeTrue(overriddenErr);
                overriddenLineRes.AngleDegrees.Should().BeApproximately(90.0, 1e-6);
            }

            var invalidUnitOp = CreateOperator(("Unit", "Grad"));
            AngleMeasurementCore.ValidateParameters(invalidUnitOp).IsValid.Should().BeFalse();
            AngleMeasurementCore.TryMeasure(invalidUnitOp, inputs: null, out _, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("AngleMeasurementCoreTest", OperatorType.AngleMeasurement, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
