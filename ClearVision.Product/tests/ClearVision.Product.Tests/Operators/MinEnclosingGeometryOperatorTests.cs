using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class MinEnclosingGeometryOperatorTests
{
    private readonly MinEnclosingGeometryOperator _operator;

    public MinEnclosingGeometryOperatorTests()
    {
        _operator = new MinEnclosingGeometryOperator(Substitute.For<ILogger<MinEnclosingGeometryOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeMinEnclosingGeometry()
    {
        _operator.OperatorType.Should().Be(OperatorType.MinEnclosingGeometry);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithCircleImage_ShouldDetectCircle()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "SmallestCircle"));

        using var image = CreateCircleTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("GeometryResult");
        (result.OutputData!["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithRectangleImage_ShouldDetectRectangle()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "MinAreaRect"));

        using var image = CreateRectangleTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        (result.OutputData!["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithRobustCircleFit_ShouldReturnSuccess()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "FitCircleRobust"));

        using var image = CreateCircleTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        (result.OutputData!["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithConvexHull_ShouldReturnSuccess()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "ConvexHull"));

        using var image = TestHelpers.CreateShapeTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        (result.OutputData!["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_FitArcCrossing180Degrees_ShouldRecoverShortArcSpanAndCircle()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "FitArc"));
        op.Parameters.Add(TestHelpers.CreateParameter("MinArea", 50));
        op.Parameters.Add(TestHelpers.CreateParameter("RansacIterations", 500));
        op.Parameters.Add(TestHelpers.CreateParameter("RansacInlierThreshold", 3.0));
        op.Parameters.Add(TestHelpers.CreateParameter("MinArcAngle", 30.0));
        op.Parameters.Add(TestHelpers.CreateParameter("MaxArcAngle", 120.0));

        // 60° circular arc spanning 150° -> 180° -> 210° across the ±180° atan2 branch cut
        using var mat = new Mat(400, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.Ellipse(mat, new Point(200, 200), new Size(100, 100), 0, 150, 210, Scalar.White, 4);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var geom = result.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToBoolean(geom["Success"]).Should().BeTrue();
        var center = geom["Center"].Should().BeOfType<Position>().Subject;
        center.X.Should().BeApproximately(200.0, 3.0);
        center.Y.Should().BeApproximately(200.0, 3.0);
        Convert.ToDouble(geom["Radius"]).Should().BeApproximately(100.0, 3.0);
        Convert.ToDouble(geom["ArcAngle"]).Should().BeInRange(50.0, 75.0);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_FitEllipseOnCollinearDegenerateContour_ShouldFailGracefullyWithoutCrash()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "FitEllipse"));
        op.Parameters.Add(TestHelpers.CreateParameter("MinArea", 0));

        // Strictly collinear 1-px horizontal line contour
        using var mat = new Mat(300, 300, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(mat, new Point(40, 150), new Point(260, 150), Scalar.White, 1);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var geom = result.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToBoolean(geom["Success"]).Should().BeFalse();
        geom["Error"].ToString().Should().ContainEquivalentOf("collinear");
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraFourChannelInput_ShouldConvertAndProduceBgrVisualization()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "SmallestCircle"));
        op.Parameters.Add(TestHelpers.CreateParameter("MinArcAngle", 280.0)); // Inactive in SmallestCircle -> must be ignored
        op.Parameters.Add(TestHelpers.CreateParameter("MaxArcAngle", 60.0));

        using var mat = new Mat(320, 320, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Circle(mat, new Point(160, 160), 70, new Scalar(255, 255, 255, 255), -1);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var geom = result.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToBoolean(geom["Success"]).Should().BeTrue();
        Convert.ToDouble(geom["Radius"]).Should().BeApproximately(70.0, 2.0);
        using var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.GetMat().Channels().Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledException()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var image = CreateCircleTestImage();
        var act = async () => await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void ValidateParameters_WithValidRansacParams_ShouldBeValid()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "FitCircleRobust"));
        op.Parameters.Add(TestHelpers.CreateParameter("RansacIterations", 500));
        op.Parameters.Add(TestHelpers.CreateParameter("RansacInlierThreshold", 2.0));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidRansacIterations_ShouldBeInvalid()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "FitCircleRobust"));
        op.Parameters.Add(TestHelpers.CreateParameter("RansacIterations", 5)); // 小于最小值10

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static ImageWrapper CreateCircleTestImage()
    {
        var mat = new Mat(400, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(200, 200), 100, Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateRectangleTestImage()
    {
        var mat = new Mat(400, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(100, 100, 200, 150), Scalar.White, -1);
        return new ImageWrapper(mat);
    }
}
