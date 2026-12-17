using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ContourExtremaOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeContourExtrema()
    {
        var sut = CreateSut();
        sut.OperatorType.Should().Be(OperatorType.ContourExtrema);
    }

    [Fact]
    public async Task ExecuteAsync_WithAngleDirectionAndPoint2dContour_ShouldRenderCanvasAndReturnExtrema()
    {
        var sut = CreateSut();
        var op = CreateOperator(("Direction", "angle"), ("AngleDeg", 45.0));
        var contour = new[]
        {
            new Point2d(10.0, 10.0),
            new Point2d(60.0, 20.0),
            new Point2d(90.0, 90.0),
            new Point2d(25.0, 70.0)
        };

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = contour
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().NotBeNull();
            ((Point2f)result.OutputData!["MinPoint"]).Should().Be(new Point2f(10f, 10f));
            ((Point2f)result.OutputData["MaxPoint"]).Should().Be(new Point2f(90f, 90f));
            result.OutputData["MinIndex"].Should().Be(0);
            result.OutputData["MaxIndex"].Should().Be(2);
            result.OutputData["Direction"].Should().Be("angle");
            result.OutputData["ExtremaPoints"].Should().BeOfType<List<Point2f>>().Which.Should().HaveCount(2);

            var image = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            image.Width.Should().BeGreaterThanOrEqualTo(400);
            image.Height.Should().BeGreaterThanOrEqualTo(300);
            image.Channels.Should().Be(3);
        }
        finally
        {
            DisposeOutputImage(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_With1e8SpanContourInDistanceMode_ShouldAutoDownscaleCanvasWithoutOom()
    {
        var sut = CreateSut();
        var op = CreateOperator(("Direction", "distance"));
        var hugeContour = new[]
        {
            new Position(0.0, 0.0),
            new Position(1e8, 0.0),
            new Position(1e8, 5e7),
            new Position(0.0, 5e7)
        };

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = hugeContour,
            ["ReferencePoint"] = new Dictionary<string, object> { ["X"] = 100.0, ["Y"] = 0.0 }
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var image = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            image.Width.Should().BeInRange(ContourExtremaCore.MinCanvasWidth, ContourExtremaCore.MaxCanvasDimension);
            image.Height.Should().BeInRange(ContourExtremaCore.MinCanvasHeight, ContourExtremaCore.MaxCanvasDimension);
            ((double)result.OutputData["CanvasScale"]).Should().BeLessThan(1.0);
            ((double)result.OutputData["MinValue"]).Should().BeApproximately(100.0, 1e-9);
        }
        finally
        {
            DisposeOutputImage(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidDirectionOrNonFiniteCoordinates_ShouldFailClosedBeforeAllocation()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var invalidDirResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = new[] { new Point2f(10f, 20f), new Point2f(30f, 40f) },
            ["Direction"] = "diagonal_xyz"
        });
        invalidDirResult.IsSuccess.Should().BeFalse();
        invalidDirResult.ErrorMessage.Should().Contain("Direction");

        var nonFiniteResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = new[] { new Point2f(10f, 20f), new Point2f(float.NaN, 40f) },
            ["Direction"] = "horizontal"
        });
        nonFiniteResult.IsSuccess.Should().BeFalse();
        nonFiniteResult.ErrorMessage.Should().Contain("non-finite");
    }

    private static ContourExtremaOperator CreateSut() =>
        new(Substitute.For<ILogger<ContourExtremaOperator>>());

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("ContourExtrema", OperatorType.ContourExtrema, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value));
        }

        return op;
    }

    private static void DisposeOutputImage(OperatorExecutionOutput result)
    {
        if (result.OutputData?.TryGetValue("Image", out var imgObj) == true && imgObj is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
