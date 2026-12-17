using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint6_Phase3")]
public class EdgeIntersectionOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeEdgeIntersection()
    {
        Assert.Equal(OperatorType.EdgeIntersection, CreateSut().OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithCrossLines_ShouldReturnIntersection()
    {
        var result = await CreateSut().ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            { "Line1", new LineData(0, 0, 10, 10) },
            { "Line2", new LineData(0, 10, 10, 0) }
        });

        Assert.True(result.IsSuccess);
        Assert.True((bool)result.OutputData!["HasIntersection"]);
        Assert.True((bool)result.OutputData["SegmentsIntersect"]);
        var point = Assert.IsType<Position>(result.OutputData["Point"]);
        Assert.Equal(5.0, point.X, 3);
        Assert.Equal(5.0, point.Y, 3);
    }

    [Fact]
    public async Task ExecuteAsync_WithDisjointSegmentsInSegmentMode_ShouldExposeInfiniteLineButRejectSegmentHit()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "IntersectionMode", "SegmentOnly" } });
        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Line1", new LineData(0, 0, 1, 0) },
            { "Line2", new LineData(2, -1, 2, 1) }
        });

        Assert.True(result.IsSuccess);
        Assert.False((bool)result.OutputData!["HasIntersection"]);
        Assert.False((bool)result.OutputData["SegmentsIntersect"]);
        var point = Assert.IsType<Position>(result.OutputData["Point"]);
        Assert.Equal(2.0, point.X, 3);
        Assert.Equal(0.0, point.Y, 3);
    }

    [Fact]
    public async Task ExecuteAsync_WithDegenerateLine_ShouldFail()
    {
        var result = await CreateSut().ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            { "Line1", new LineData(1, 1, 1, 1) },
            { "Line2", new LineData(0, 10, 10, 0) }
        });

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteLineDataOrInvalidIntersectionMode_ShouldFailClosed()
    {
        var sut = CreateSut();

        var nanLineResult = await sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            { "Line1", new LineData(float.NaN, 0, 10, 10) },
            { "Line2", new LineData(0, 10, 10, 0) }
        });
        Assert.False(nanLineResult.IsSuccess);

        var infDictResult = await sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            { "Line1", new LineData(0, 0, 10, 10) },
            {
                "Line2",
                new Dictionary<string, object>
                {
                    ["StartX"] = double.PositiveInfinity,
                    ["StartY"] = 0.0,
                    ["EndX"] = 10.0,
                    ["EndY"] = 0.0
                }
            }
        });
        Assert.False(infDictResult.IsSuccess);

        var nullHashtableResult = await sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            {
                "Line1",
                new Hashtable
                {
                    ["StartX"] = null,
                    ["StartY"] = 0.0,
                    ["EndX"] = 10.0,
                    ["EndY"] = 10.0
                }
            },
            { "Line2", new LineData(0, 10, 10, 0) }
        });
        Assert.False(nullHashtableResult.IsSuccess);

        var badModeOp = CreateOperator(new Dictionary<string, object> { { "IntersectionMode", "UnsupportedMode" } });
        Assert.False(sut.ValidateParameters(badModeOp).IsValid);

        var badModeExec = await sut.ExecuteAsync(badModeOp, new Dictionary<string, object>
        {
            { "Line1", new LineData(0, 0, 10, 10) },
            { "Line2", new LineData(0, 10, 10, 0) }
        });
        Assert.False(badModeExec.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_WithParallelAndCollinearLines_ShouldReturnSuccessWithFalseIntersectionAndZeroOrigin()
    {
        var sut = CreateSut();

        // 平行分离直线
        var parallelResult = await sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            { "Line1", new LineData(0, 5, 20, 5) },
            { "Line2", new LineData(0, 15, 20, 15) }
        });

        Assert.True(parallelResult.IsSuccess);
        Assert.False((bool)parallelResult.OutputData!["HasIntersection"]);
        Assert.False((bool)parallelResult.OutputData["SegmentsIntersect"]);
        Assert.Equal(0.0, (double)parallelResult.OutputData["Angle"], 6);
        var parallelPt = Assert.IsType<Position>(parallelResult.OutputData["Point"]);
        Assert.Equal(0.0, parallelPt.X, 6);
        Assert.Equal(0.0, parallelPt.Y, 6);

        // 共线重叠线段在 SegmentOnly 模式下同样无唯一横截交点
        var segmentOp = CreateOperator(new Dictionary<string, object> { { "IntersectionMode", "SegmentOnly" } });
        var collinearResult = await sut.ExecuteAsync(segmentOp, new Dictionary<string, object>
        {
            { "Line1", new LineData(10, 20, 30, 20) },
            { "Line2", new LineData(20, 20, 40, 20) }
        });

        Assert.True(collinearResult.IsSuccess);
        Assert.False((bool)collinearResult.OutputData!["HasIntersection"]);
        Assert.False((bool)collinearResult.OutputData["SegmentsIntersect"]);
        Assert.Equal(0.0, (double)collinearResult.OutputData["Angle"], 6);
        var collinearPt = Assert.IsType<Position>(collinearResult.OutputData["Point"]);
        Assert.Equal(0.0, collinearPt.X, 6);
        Assert.Equal(0.0, collinearPt.Y, 6);
    }

    [Fact]
    public async Task ExecuteAsync_InsideFlowExecutionService_UnderGermanCulture_ShouldNormalizeOutputsCleanly()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var factory = new OperatorFactory();
            var op = factory.CreateOperator(OperatorType.EdgeIntersection, "边线交点测试", 0, 0);
            var flow = new OperatorFlow("edge-intersection-e2e");
            flow.AddOperator(op);

            using var flowService = new FlowExecutionService(
                new[] { new EdgeIntersectionOperator(NullLogger<EdgeIntersectionOperator>.Instance) },
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());

            var inputs = new Dictionary<string, object>
            {
                ["Line1"] = JsonSerializer.SerializeToElement(new
                {
                    StartX = "100000.25",
                    StartY = "200000.5",
                    EndX = "100010.25",
                    EndY = "200000.5"
                }),
                ["Line2"] = new Dictionary<string, object>
                {
                    ["X1"] = 100004.75,
                    ["Y1"] = 199990.0,
                    ["X2"] = 100004.75,
                    ["Y2"] = 200010.0
                }
            };

            var flowResult = await flowService.ExecuteFlowAsync(flow, inputs);
            Assert.True(flowResult.IsSuccess, flowResult.ErrorMessage);

            var opResult = Assert.Single(flowResult.OperatorResults);
            Assert.True(opResult.IsSuccess);
            Assert.True((bool)opResult.OutputData!["HasIntersection"]);
            Assert.True((bool)opResult.OutputData["SegmentsIntersect"]);
            Assert.Equal(90.0, (double)opResult.OutputData["Angle"], 6);

            var pt = Assert.IsType<Position>(opResult.OutputData["Point"]);
            Assert.Equal(100004.75, pt.X, 6);
            Assert.Equal(200000.5, pt.Y, 6);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static EdgeIntersectionOperator CreateSut() => new(Substitute.For<ILogger<EdgeIntersectionOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("EdgeIntersection", OperatorType.EdgeIntersection, 0, 0);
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
