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

    [Fact]
    public async Task ExecuteAsync_WithCv16SAndCv64FMultiChannelInputs_ShouldFitGeometryAndProduceBgr8Canvas()
    {
        var cases = new[]
        {
            (Type: MatType.CV_16SC3, Operation: "SmallestCircle", Bg: new Scalar(-2000, -2000, -2000), Fg: new Scalar(20000, 20000, 20000)),
            (Type: MatType.CV_16SC4, Operation: "MinAreaRect", Bg: new Scalar(-1000, -1000, -1000, 0), Fg: new Scalar(15000, 15000, 15000, 0)),
            (Type: MatType.CV_64FC3, Operation: "SmallestCircle", Bg: new Scalar(-10.0, -10.0, -10.0), Fg: new Scalar(100.0, 100.0, 100.0)),
            (Type: MatType.CV_64FC4, Operation: "FitArc", Bg: new Scalar(-5.0, -5.0, -5.0, 0.0), Fg: new Scalar(50.0, 50.0, 50.0, 0.0))
        };

        foreach (var (matType, operation, bg, fg) in cases)
        {
            using var mat = new Mat(240, 240, matType, bg);
            if (operation == "FitArc")
            {
                Cv2.Ellipse(mat, new Point(120, 120), new Size(60, 60), 0, 20, 140, fg, 4);
            }
            else if (operation == "MinAreaRect")
            {
                Cv2.Rectangle(mat, new Rect(60, 70, 120, 90), fg, -1);
            }
            else
            {
                Cv2.Circle(mat, new Point(120, 120), 55, fg, -1);
            }

            using var image = new ImageWrapper(mat);
            var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter("Operation", operation));
            op.Parameters.Add(TestHelpers.CreateParameter("MinArea", 30));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue($"{matType}/{operation}: {result.ErrorMessage}");
            var geom = result.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
            Convert.ToBoolean(geom["Success"]).Should().BeTrue($"{matType}/{operation}");
            using var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInputs_ShouldRejectWithNonFiniteErrorCode()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "SmallestCircle"));

        using var mat32 = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0));
        mat32.Set(10, 10, float.NaN);
        using var img32 = new ImageWrapper(mat32);
        var res32 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img32));
        res32.IsSuccess.Should().BeFalse();
        res32.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");

        using var mat64 = new Mat(64, 64, MatType.CV_64FC1, new Scalar(0));
        mat64.Set(20, 20, double.PositiveInfinity);
        using var img64 = new ImageWrapper(mat64);
        var res64 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img64));
        res64.IsSuccess.Should().BeFalse();
        res64.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedChannelsAndDepths_ShouldRejectWithContractCodes()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);

        using var c2Mat = new Mat(64, 64, MatType.CV_8UC2, new Scalar(0, 0));
        using var c2Img = new ImageWrapper(c2Mat);
        var c2Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(c2Img));
        c2Res.IsSuccess.Should().BeFalse();
        c2Res.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        using var s8Mat = new Mat(64, 64, MatType.CV_8SC1, new Scalar(0));
        using var s8Img = new ImageWrapper(s8Mat);
        var s8Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(s8Img));
        s8Res.IsSuccess.Should().BeFalse();
        s8Res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        using var s32Mat = new Mat(64, 64, MatType.CV_32SC1, new Scalar(0));
        using var s32Img = new ImageWrapper(s32Mat);
        var s32Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(s32Img));
        s32Res.IsSuccess.Should().BeFalse();
        s32Res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithInjectedParameterKeysAndSpatialContextSidecar_ShouldSucceed()
    {
        var op = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Operation", "SmallestCircle"));

        using var image = CreateCircleTestImage();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = image,
            ["Operation"] = "SmallestCircle",
            ["Threshold"] = 127.0,
            ["__spatial_context__"] = new Dictionary<string, object> { ["roiOffsetX"] = 12 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("GeometryResult");
        (result.OutputData!["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithWideCanvasTargetBeyond18000Px_ShouldSolveAndDrawWithoutOverflow()
    {
        using var wide = new Mat(120, 20000, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(wide, new Point(18500, 60), 30, Scalar.White, -1);
        using var image = new ImageWrapper(wide);

        var opCircle = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        opCircle.Parameters.Add(TestHelpers.CreateParameter("Operation", "SmallestCircle"));
        opCircle.Parameters.Add(TestHelpers.CreateParameter("MinArea", 50));

        var circleRes = await _operator.ExecuteAsync(opCircle, TestHelpers.CreateImageInputs(image));
        circleRes.IsSuccess.Should().BeTrue(circleRes.ErrorMessage);
        var circleGeom = circleRes.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToBoolean(circleGeom["Success"]).Should().BeTrue();
        var center = circleGeom["Center"].Should().BeOfType<Position>().Subject;
        center.X.Should().BeApproximately(18500.0, 2.0);
        center.Y.Should().BeApproximately(60.0, 2.0);
        Convert.ToDouble(circleGeom["Radius"]).Should().BeApproximately(30.0, 2.0);
        (circleRes.OutputData["Image"] as ImageWrapper)?.Dispose();

        image.AddRef();
        var opRect = new Operator("MinEnclosingGeometry", OperatorType.MinEnclosingGeometry, 0, 0);
        opRect.Parameters.Add(TestHelpers.CreateParameter("Operation", "MinAreaRect"));
        opRect.Parameters.Add(TestHelpers.CreateParameter("MinArea", 50));

        var rectRes = await _operator.ExecuteAsync(opRect, TestHelpers.CreateImageInputs(image));
        rectRes.IsSuccess.Should().BeTrue(rectRes.ErrorMessage);
        var rectGeom = rectRes.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToBoolean(rectGeom["Success"]).Should().BeTrue();
        (rectRes.OutputData["Image"] as ImageWrapper)?.Dispose();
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
