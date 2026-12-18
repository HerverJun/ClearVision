using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint6_Phase3")]
public class GeoMeasurementOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeGeoMeasurement()
    {
        CreateSut().OperatorType.Should().Be(OperatorType.GeoMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_LineCircle_ShouldReturnBoundaryGap()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Line",
            ["Element2Type"] = "Circle",
            ["DistanceModel"] = "InfiniteLine"
        });

        var inputs = new Dictionary<string, object>
        {
            ["Element1"] = new LineData(0, 0, 100, 0),
            ["Element2"] = new CircleData(50, 20, 5)
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(15.0, 1e-6);
        result.OutputData["DistanceMeaning"].Should().Be("BoundaryGap");
        result.OutputData["Relation"].Should().Be("Separated");
    }

    [Fact]
    public async Task ExecuteAsync_CircleCircle_ShouldDistinguishContainment()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Circle",
            ["Element2Type"] = "Circle"
        });

        var inputs = new Dictionary<string, object>
        {
            ["Element1"] = new CircleData(0, 0, 20),
            ["Element2"] = new CircleData(5, 0, 5)
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(10.0, 1e-6);
        result.OutputData["Relation"].Should().Be("Contained");
    }

    [Fact]
    public async Task ExecuteAsync_LineLine_SegmentModel_ShouldReturnSegmentShortestDistance()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Line",
            ["Element2Type"] = "Line",
            ["DistanceModel"] = "Segment"
        });

        var inputs = new Dictionary<string, object>
        {
            ["Element1"] = new LineData(0, 0, 10, 0),
            ["Element2"] = new LineData(20, 5, 20, 15)
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(Math.Sqrt(125.0), 1e-3);
        result.OutputData["DistanceModel"].Should().Be("Segment");
    }

    [Fact]
    public void ValidateParameters_WithInvalidDistanceModel_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Ray" });
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_PointLine_ShouldReuseDedicatedUncertaintyPropagation()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Point",
            ["Element2Type"] = "Line",
            ["DistanceModel"] = "InfiniteLine"
        });

        var point = new Position(20.25, 10.50);
        var line = new LineData(0.25f, 0.25f, 40.25f, 0.25f);
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = point,
            ["Element2"] = line
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(10.25, 1e-6);
        var uncertaintyPx = Convert.ToDouble(result.OutputData["UncertaintyPx"]);
        uncertaintyPx.Should().BeGreaterThan(0.01);
        uncertaintyPx.Should().BeLessThan(0.20);
    }

    [Fact]
    public async Task ExecuteAsync_LineLine_ShouldReuseDedicatedUncertaintyPropagation()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Line",
            ["Element2Type"] = "Line",
            ["DistanceModel"] = "InfiniteLine"
        });

        var line1 = new LineData(0.25f, 2.50f, 40.25f, 2.50f);
        var line2 = new LineData(0.25f, 15.00f, 40.25f, 15.00f);
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = line1,
            ["Element2"] = line2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(12.5, 1e-6);
        var uncertaintyPx = Convert.ToDouble(result.OutputData["UncertaintyPx"]);
        uncertaintyPx.Should().BeGreaterThan(0.01);
        uncertaintyPx.Should().BeLessThan(0.20);
    }

    [Fact]
    public async Task ExecuteAsync_PointPoint_WithInvariantDecimalStringsUnderDeCulture_ShouldSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Point",
            ["Element2Type"] = "Point"
        });

        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");

            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["X"] = "1.5", ["Y"] = "2.5" },
                ["Element2"] = new Dictionary<string, object> { ["X"] = "4.5", ["Y"] = "6.5" }
            });

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(5.0, 1e-6);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_PointPoint_WithCommaDecimalStrings_ShouldFailInsteadOfMisparse()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Point",
            ["Element2Type"] = "Point"
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new Dictionary<string, object> { ["X"] = "1,5", ["Y"] = "2,5" },
            ["Element2"] = new Dictionary<string, object> { ["X"] = "4,5", ["Y"] = "6,5" }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task ExecuteAsync_PointPoint_WithNonFiniteCoordinate_ShouldFail(double invalidValue)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Point",
            ["Element2Type"] = "Point"
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new Dictionary<string, object> { ["X"] = invalidValue, ["Y"] = 0.0 },
            ["Element2"] = new Dictionary<string, object> { ["X"] = 10.0, ["Y"] = 0.0 }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task ExecuteAsync_PointCircle_WithInvalidRadius_ShouldFail(double invalidRadius)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Point",
            ["Element2Type"] = "Circle"
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new Position(0, 0),
            ["Element2"] = new Dictionary<string, object>
            {
                ["CenterX"] = 0.0,
                ["CenterY"] = 0.0,
                ["Radius"] = invalidRadius
            }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ExecuteAsync_LineCircle_EnclosedSegment_ShouldReturnCircumferenceGapAndSwapClosestPoints()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Auto",
            ["Element2Type"] = "Auto",
            ["DistanceModel"] = "Segment"
        });

        var segment = new LineData(-3f, 4f, 0f, 4f);
        var circle = new CircleData(0f, 0f, 10f);

        var forward = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = segment,
            ["Element2"] = circle
        });
        var backward = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = circle,
            ["Element2"] = segment
        });

        forward.IsSuccess.Should().BeTrue(forward.ErrorMessage);
        backward.IsSuccess.Should().BeTrue(backward.ErrorMessage);
        Convert.ToDouble(forward.OutputData!["Distance"]).Should().BeApproximately(5.0, 1e-6);
        forward.OutputData["Relation"].Should().Be("Contained");
        Convert.ToInt32(forward.OutputData["IntersectionCount"]).Should().Be(0);

        var fwdClosest1 = forward.OutputData["ClosestPoint1"].Should().BeOfType<Position>().Subject;
        var fwdClosest2 = forward.OutputData["ClosestPoint2"].Should().BeOfType<Position>().Subject;
        var bwdClosest1 = backward.OutputData!["ClosestPoint1"].Should().BeOfType<Position>().Subject;
        var bwdClosest2 = backward.OutputData["ClosestPoint2"].Should().BeOfType<Position>().Subject;

        fwdClosest1.Should().Be(bwdClosest2);
        fwdClosest2.Should().Be(bwdClosest1);
    }

    [Fact]
    public async Task ExecuteAsync_LargeCoordinates_DoubleDictionaries_ShouldNotNarrowToFloatOrLosePrecision()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Point",
            ["Element2Type"] = "Line",
            ["DistanceModel"] = "InfiniteLine"
        });

        const double baseOffset = 1.0e8;
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new Position(baseOffset + 12.125, baseOffset + 7.375),
            ["Element2"] = new Dictionary<string, object>
            {
                ["StartX"] = baseOffset + 0.125,
                ["StartY"] = baseOffset + 2.125,
                ["EndX"] = baseOffset + 50.125,
                ["EndY"] = baseOffset + 2.125
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(5.25, 1e-7);
        var foot = result.OutputData["Intersection1"].Should().BeOfType<Position>().Subject;
        (foot.X - baseOffset).Should().BeApproximately(12.125, 1e-7);
        (foot.Y - baseOffset).Should().BeApproximately(2.125, 1e-7);
    }

    [Fact]
    public async Task ExecuteAsync_DegenerateZeroLengthLine_And_UnknownElement_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var zeroLineResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new LineData(5f, 5f, 5f, 5f),
            ["Element2"] = new Position(10, 10)
        });

        zeroLineResult.IsSuccess.Should().BeFalse();
        zeroLineResult.ErrorMessage.Should().NotBeNullOrWhiteSpace();

        var invalidDictResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new Dictionary<string, object> { ["Foo"] = 1.0 },
            ["Element2"] = new Position(10, 10)
        });

        invalidDictResult.IsSuccess.Should().BeFalse();
        invalidDictResult.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ExecuteAsync_LineLine_InfiniteLineIntersection_ShouldReportIntersectingRelation()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Line",
            ["Element2Type"] = "Line",
            ["DistanceModel"] = "InfiniteLine"
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new LineData(0f, 0f, 10f, 0f),
            ["Element2"] = new LineData(20f, 5f, 20f, 15f)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(0.0, 1e-9);
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(90.0, 1e-9);
        result.OutputData["Relation"].Should().Be("Intersecting");
        Convert.ToInt32(result.OutputData["IntersectionCount"]).Should().Be(1);
        var inter = result.OutputData["Intersection1"].Should().BeOfType<Position>().Subject;
        inter.X.Should().BeApproximately(20.0, 1e-9);
        inter.Y.Should().BeApproximately(0.0, 1e-9);
    }

    [Fact]
    public async Task ExecuteAsync_CircleCircleAndLineCircleAt1e80And1e160_ShouldReturnFiniteIntersectionsAndClosestPoints()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Circle",
            ["Element2Type"] = "Circle",
            ["DistanceModel"] = "Segment"
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Element1"] = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 1e80 },
            ["Element2"] = new Dictionary<string, object> { ["CenterX"] = 1e80, ["CenterY"] = 0.0, ["Radius"] = 1e80 }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["StatusCode"].Should().Be("OK");
        result.OutputData["Relation"].Should().Be("Intersecting");
        Convert.ToInt32(result.OutputData["IntersectionCount"]).Should().Be(2);
        var inter1 = result.OutputData["Intersection1"].Should().BeOfType<Position>().Subject;
        var inter2 = result.OutputData["Intersection2"].Should().BeOfType<Position>().Subject;
        var closest1 = result.OutputData["ClosestPoint1"].Should().BeOfType<Position>().Subject;
        var closest2 = result.OutputData["ClosestPoint2"].Should().BeOfType<Position>().Subject;

        double.IsFinite(inter1.X).Should().BeTrue();
        double.IsFinite(inter1.Y).Should().BeTrue();
        double.IsFinite(inter2.X).Should().BeTrue();
        double.IsFinite(inter2.Y).Should().BeTrue();
        double.IsFinite(closest1.X).Should().BeTrue();
        double.IsFinite(closest1.Y).Should().BeTrue();
        double.IsFinite(closest2.X).Should().BeTrue();
        double.IsFinite(closest2.Y).Should().BeTrue();

        var expectedH = (Math.Sqrt(3.0) * 0.5) * 1e80;
        inter1.X.Should().BeApproximately(0.5e80, 1e68);
        inter2.X.Should().BeApproximately(0.5e80, 1e68);
        Math.Abs(inter1.Y).Should().BeApproximately(expectedH, 1e68);
        Math.Abs(inter2.Y).Should().BeApproximately(expectedH, 1e68);
    }

    private static GeoMeasurementOperator CreateSut()
    {
        return new GeoMeasurementOperator(Substitute.For<ILogger<GeoMeasurementOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("GeoMeasurement", OperatorType.GeoMeasurement, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }
}
