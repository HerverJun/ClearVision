using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class LineLineDistanceOperatorTests
{
    private readonly LineLineDistanceOperator _operator;

    public LineLineDistanceOperatorTests()
    {
        _operator = new LineLineDistanceOperator(Substitute.For<ILogger<LineLineDistanceOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeLineLineDistance()
    {
        _operator.OperatorType.Should().Be(OperatorType.LineLineDistance);
    }

    [Fact]
    public async Task ExecuteAsync_DefaultSegmentModel_ShouldReturnSegmentShortestDistance()
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 10, 0),
            ["Line2"] = new LineData(20, 5, 20, 15)
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["DistanceModel"].Should().Be("Segment");
        Convert.ToDouble(result.OutputData["Distance"]).Should().BeApproximately(Math.Sqrt(125.0), 1e-3);
        result.OutputData["HasIntersection"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_InfiniteLineModel_ShouldReturnZeroWhenInfiniteLinesIntersect()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });
        var inputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 10, 0),
            ["Line2"] = new LineData(20, 5, 20, 15)
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["DistanceModel"].Should().Be("InfiniteLine");
        Convert.ToDouble(result.OutputData["Distance"]).Should().BeApproximately(0.0, 1e-6);
        result.OutputData["HasIntersection"].Should().Be(true);
        var cross = result.OutputData["Intersection"].Should().BeOfType<Position>().Subject;
        cross.X.Should().BeApproximately(20.0, 1e-6);
        cross.Y.Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public void ValidateParameters_WithInvalidThreshold_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["ParallelThreshold"] = 100.0 });
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ParallelSubpixelLines_ShouldPropagateMeasurementUncertainty()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "InfiniteLine",
            ["ParallelThreshold"] = 0.5
        });
        var inputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0.25f, 2.50f, 40.25f, 2.50f),
            ["Line2"] = new LineData(0.25f, 15.00f, 40.25f, 15.00f)
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(12.5, 1e-6);
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(0.0, 1e-6);
        var uncertaintyPx = Convert.ToDouble(result.OutputData["UncertaintyPx"]);
        uncertaintyPx.Should().BeGreaterThan(0.01);
        uncertaintyPx.Should().BeLessThan(0.20);
        Convert.ToDouble(result.OutputData["Confidence"]).Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task ExecuteAsync_CollinearOverlappingSegments_ShouldReportZeroDistanceAndMidpointIntersection()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        var inputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 5, 12, 5),
            ["Line2"] = new LineData(4, 5, 20, 5)
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().Be(0.0);
        result.OutputData["HasIntersection"].Should().Be(true);
        result.OutputData["IsParallel"].Should().Be(true);
        var intersection = result.OutputData["Intersection"].Should().BeOfType<Position>().Subject;
        intersection.X.Should().BeApproximately(8.0, 1e-6);
        intersection.Y.Should().BeApproximately(5.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_InfiniteLineNearParallel_ShouldBeSymmetricWhenSwappingLine1AndLine2()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "InfiniteLine",
            ["ParallelThreshold"] = 2.0
        });
        var tiltRad = 0.8 * Math.PI / 180.0;
        var lineA = new LineData(0f, 18f, 100f, 18f);
        var lineB = new LineData(40f, 4f, (float)(40.0 + (90.0 * Math.Cos(tiltRad))), (float)(4.0 + (90.0 * Math.Sin(tiltRad))));

        var forward = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Line1"] = lineA,
            ["Line2"] = lineB
        });
        var swapped = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Line1"] = lineB,
            ["Line2"] = lineA
        });

        forward.IsSuccess.Should().BeTrue(forward.ErrorMessage);
        swapped.IsSuccess.Should().BeTrue(swapped.ErrorMessage);
        forward.OutputData!["IsParallel"].Should().Be(true);
        swapped.OutputData!["IsParallel"].Should().Be(true);
        Convert.ToDouble(forward.OutputData["Distance"])
            .Should().BeApproximately(Convert.ToDouble(swapped.OutputData["Distance"]), 1e-9);
        Convert.ToDouble(forward.OutputData["Angle"])
            .Should().BeApproximately(Convert.ToDouble(swapped.OutputData["Angle"]), 1e-9);
        Convert.ToDouble(forward.OutputData["UncertaintyPx"])
            .Should().BeApproximately(Convert.ToDouble(swapped.OutputData["UncertaintyPx"]), 1e-9);
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonElementAndFlowExecutionNormalization_ShouldPreservePrecisionAndNoIntersectionContract()
    {
        using var doc1 = JsonDocument.Parse("""{"StartX": 100000000.25, "StartY": -100000000.5, "EndX": 100000040.25, "EndY": -100000000.5}""");
        using var doc2 = JsonDocument.Parse("""{"X1": 100000000.25, "Y1": -99999988.0, "X2": 100000040.25, "Y2": -99999988.0}""");

        var flow = new OperatorFlow("l2l-flow");
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        flow.AddOperator(op);

        using var flowService = new FlowExecutionService(
            [new LineLineDistanceOperator(NullLogger<LineLineDistanceOperator>.Instance)],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flowResult = await flowService.ExecuteFlowAsync(flow, new Dictionary<string, object>
        {
            ["Line1"] = doc1.RootElement.Clone(),
            ["Line2"] = doc2.RootElement.Clone()
        });

        flowResult.IsSuccess.Should().BeTrue(flowResult.ErrorMessage);
        var opResult = flowResult.OperatorResults.Should().ContainSingle().Subject;
        Convert.ToDouble(opResult.OutputData!["Distance"]).Should().BeApproximately(12.5, 1e-6);
        opResult.OutputData["HasIntersection"].Should().Be(false);
        var noCross = opResult.OutputData["Intersection"].Should().BeOfType<Position>().Subject;
        double.IsNaN(noCross.X).Should().BeTrue();
        double.IsNaN(noCross.Y).Should().BeTrue();
        var closest1 = opResult.OutputData["ClosestPoint1"].Should().BeOfType<Position>().Subject;
        var closest2 = opResult.OutputData["ClosestPoint2"].Should().BeOfType<Position>().Subject;
        double.IsFinite(closest1.X).Should().BeTrue();
        double.IsFinite(closest2.Y).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_OutOfRangeThresholdOrZeroLengthLine_ShouldFailClosed()
    {
        var invalidThresholdOp = CreateOperator(new Dictionary<string, object> { ["ParallelThreshold"] = 100.0 });
        var thresholdFailure = await _operator.ExecuteAsync(invalidThresholdOp, new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 10, 0),
            ["Line2"] = new LineData(0, 5, 10, 5)
        });
        thresholdFailure.IsSuccess.Should().BeFalse();

        var zeroLenFailure = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Line1"] = new LineData(4, 4, 4, 4),
            ["Line2"] = new LineData(0, 5, 10, 5)
        });
        zeroLenFailure.IsSuccess.Should().BeFalse();
        zeroLenFailure.ErrorMessage.Should().Contain("[DegenerateGeometry]");
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("L2L", OperatorType.LineLineDistance, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }
}
