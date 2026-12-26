using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint5_Phase2")]
public class RectangleDetectionOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeRectangleDetection()
    {
        Assert.Equal(OperatorType.RectangleDetection, CreateSut().OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithRectangleImage_ShouldExposeNormalizedGeometry()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "AngleTolerance", 20.0 },
            { "ApproxEpsilon", 0.02 }
        });

        using var image = CreateRectangleImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) >= 1);
        Assert.True(Convert.ToDouble(result.OutputData["LongSide"]) >= Convert.ToDouble(result.OutputData["ShortSide"]));
        Assert.InRange(Convert.ToDouble(result.OutputData["NormalizedAngle"]), -90.0, 90.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMultipleNoisyRectangles_ShouldDetectMoreThanOne()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 300 },
            { "MaxArea", 200000 },
            { "AngleTolerance", 25.0 },
            { "ApproxEpsilon", 0.02 }
        });

        using var image = CreateMultipleRectangleImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) >= 2);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldExposeRefinedFloatingPointVertices()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 200 },
            { "MaxArea", 200000 },
            { "AngleTolerance", 25.0 },
            { "ApproxEpsilon", 0.02 }
        });

        using var image = CreateBlurredRectangleImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        var rectangles = Assert.IsType<List<Dictionary<string, object>>>(result.OutputData!["Rectangles"]);
        var points = Assert.IsType<List<Dictionary<string, object>>>(rectangles[0]["Points"]);
        Assert.Equal(4, points.Count);
        Assert.All(points, point =>
        {
            Assert.InRange(Convert.ToDouble(point["X"]), 0.0, 240.0);
            Assert.InRange(Convert.ToDouble(point["Y"]), 0.0, 220.0);
        });
    }

    [Fact]
    public void ValidateParameters_WithInvalidAreaRange_ShouldReturnInvalid()
    {
        var validation = CreateSut().ValidateParameters(CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 1000 },
            { "MaxArea", 100 }
        }));

        Assert.False(validation.IsValid);
    }

    [Theory]
    [InlineData("CV_8U", 1)]
    [InlineData("CV_8U", 3)]
    [InlineData("CV_8U", 4)]
    [InlineData("CV_16U", 1)]
    [InlineData("CV_16U", 3)]
    [InlineData("CV_16U", 4)]
    [InlineData("CV_32F", 1)]
    [InlineData("CV_32F", 3)]
    [InlineData("CV_32F", 4)]
    public async Task ExecuteAsync_AcrossDepthsAndChannels_ShouldDetectRectangleAndOutputBgr8Canvas(
        string depthName,
        int channels)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "AngleTolerance", 15.0 },
            { "ApproxEpsilon", 0.02 }
        });

        using var image = CreateFilledRectangleImageWithDepthAndChannels(depthName, channels);
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(result.OutputData!["Count"]));
        Assert.InRange(Convert.ToDouble(result.OutputData["LongSide"]), 110.0, 130.0);
        Assert.InRange(Convert.ToDouble(result.OutputData["ShortSide"]), 60.0, 80.0);
        Assert.InRange(Convert.ToDouble(result.OutputData["Width"]), 60.0, 130.0);
        Assert.InRange(Convert.ToDouble(result.OutputData["Height"]), 60.0, 130.0);
        Assert.Equal(240, Convert.ToInt32(result.OutputData["ImageWidth"]));
        Assert.Equal(220, Convert.ToInt32(result.OutputData["ImageHeight"]));

        using var outputWrapper = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        var visMat = outputWrapper.GetMat();
        Assert.Equal(MatType.CV_8UC3, visMat.Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithSquareTargets_ShouldKeepNormalizedAngleDeterministicInMinus45To45()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "AngleTolerance", 15.0 },
            { "ApproxEpsilon", 0.02 }
        });

        using var axisSquareMat = new Mat(240, 240, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(axisSquareMat, new Rect(80, 80, 80, 80), Scalar.White, -1);
        using var axisSquare = new ImageWrapper(axisSquareMat.Clone());

        var axisResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(axisSquare));
        Assert.True(axisResult.IsSuccess, axisResult.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(axisResult.OutputData!["Count"]));
        var axisAngle = Convert.ToDouble(axisResult.OutputData["NormalizedAngle"]);
        Assert.InRange(axisAngle, -45.0, 44.999999999);
        Assert.InRange(axisAngle, -2.0, 2.0);

        var rectangles = Assert.IsType<List<Dictionary<string, object>>>(axisResult.OutputData["Rectangles"]);
        var points = Assert.IsType<List<Dictionary<string, object>>>(rectangles[0]["Points"]);
        Assert.InRange(Convert.ToDouble(points[0]["X"]), 75.0, 85.0);
        Assert.InRange(Convert.ToDouble(points[0]["Y"]), 75.0, 85.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrUnsupportedDepth_ShouldFailClosed()
    {
        var op = CreateOperator();

        using var nanMat = new Mat(120, 120, MatType.CV_32FC1, new Scalar(0.0));
        nanMat.Set(40, 50, float.NaN);
        using var nanImage = new ImageWrapper(nanMat.Clone());
        var nanResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(nanImage));
        Assert.False(nanResult.IsSuccess);

        using var infMat = new Mat(120, 120, MatType.CV_32FC3, new Scalar(0.2, 0.2, 0.2));
        infMat.Set(30, 30, new Vec3f(0.1f, float.PositiveInfinity, 0.1f));
        using var infImage = new ImageWrapper(infMat.Clone());
        var infResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(infImage));
        Assert.False(infResult.IsSuccess);

        using var f64Mat = new Mat(120, 120, MatType.CV_64FC1, new Scalar(0.5));
        using var f64Image = new ImageWrapper(f64Mat.Clone());
        var f64Result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(f64Image));
        Assert.False(f64Result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidAreaOrFractionalParameters_ShouldFailClosedInsteadOfFallingBack()
    {
        Dictionary<string, object>[] invalidConfigs =
        [
            new() { { "MinArea", 2000 }, { "MaxArea", 500 } },
            new() { { "MinArea", 0 }, { "MaxArea", 0 } },
            new() { { "MinArea", 100.5 }, { "MaxArea", 5000 } },
            new() { { "AngleTolerance", 95.0 } },
            new() { { "ApproxEpsilon", 0.0 } }
        ];

        foreach (var config in invalidConfigs)
        {
            using var image = CreateRectangleImage();
            var op = CreateOperator(config);
            Assert.False(CreateSut().ValidateParameters(op).IsValid);
            var execResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
            Assert.False(execResult.IsSuccess);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithSteepTrapezoid_ShouldRejectOutOfRightAngleTolerance()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "AngleTolerance", 15.0 },
            { "ApproxEpsilon", 0.02 }
        });

        using var mat = new Mat(220, 240, MatType.CV_8UC1, Scalar.Black);
        var trapezoid = new[]
        {
            new Point(75, 60),
            new Point(165, 60),
            new Point(205, 150),
            new Point(35, 150)
        };
        Cv2.FillConvexPoly(mat, trapezoid, Scalar.White);
        using var wrapper = new ImageWrapper(mat.Clone());

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["Count"]));
        Assert.Equal(0.0, Convert.ToDouble(result.OutputData["Width"]));
        Assert.Equal(0.0, Convert.ToDouble(result.OutputData["Height"]));
    }

    private static RectangleDetectionOperator CreateSut() => new(Substitute.For<ILogger<RectangleDetectionOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("RectangleDetection", OperatorType.RectangleDetection, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateRectangleImage()
    {
        var mat = new Mat(220, 240, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(50, 60, 100, 70), Scalar.White, 3);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateMultipleRectangleImage()
    {
        var mat = new Mat(240, 260, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 30, 90, 60), Scalar.White, 3);
        Cv2.Rectangle(mat, new Rect(140, 110, 80, 50), Scalar.White, 3);
        var rng = new Random(42);
        for (var i = 0; i < 120; i++)
        {
            mat.Set(rng.Next(mat.Rows), rng.Next(mat.Cols), new Vec3b(255, 255, 255));
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBlurredRectangleImage()
    {
        var mat = new Mat(220, 240, MatType.CV_8UC3, Scalar.Black);
        using var baseShape = new Mat(220, 240, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(baseShape, new Rect(60, 70, 100, 60), Scalar.White, -1);
        using var rotation = Cv2.GetRotationMatrix2D(new Point2f(120, 110), 11.7, 1.0);
        Cv2.WarpAffine(baseShape, mat, rotation, baseShape.Size(), InterpolationFlags.Linear, BorderTypes.Constant);
        using var blurred = new Mat();
        Cv2.GaussianBlur(mat, blurred, new Size(9, 9), 1.8);
        return new ImageWrapper(blurred.Clone());
    }

    private static ImageWrapper CreateFilledRectangleImageWithDepthAndChannels(string depthName, int channels)
    {
        using var base8u = new Mat(220, 240, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(base8u, new Rect(60, 75, 120, 70), Scalar.White, -1);

        using var singleDepth = new Mat();
        MatType singleType;
        Scalar alphaScalar;
        switch (depthName)
        {
            case "CV_16U":
                singleType = MatType.CV_16UC1;
                base8u.ConvertTo(singleDepth, singleType, 257.0);
                alphaScalar = new Scalar(ushort.MaxValue);
                break;
            case "CV_32F":
                singleType = MatType.CV_32FC1;
                base8u.ConvertTo(singleDepth, singleType, 1.0 / 255.0);
                alphaScalar = new Scalar(1.0);
                break;
            default:
                singleType = MatType.CV_8UC1;
                base8u.CopyTo(singleDepth);
                alphaScalar = new Scalar(255);
                break;
        }

        if (channels == 1)
        {
            return new ImageWrapper(singleDepth.Clone());
        }

        var merged = new Mat();
        if (channels == 3)
        {
            Cv2.Merge(new[] { singleDepth, singleDepth, singleDepth }, merged);
            return new ImageWrapper(merged);
        }

        using var alpha = new Mat(singleDepth.Rows, singleDepth.Cols, singleType, alphaScalar);
        Cv2.Merge(new[] { singleDepth, singleDepth, singleDepth, alpha }, merged);
        return new ImageWrapper(merged);
    }

    [Fact]
    public async Task ExecuteAsync_NearBorderRectangleWithin2PxMargin_ShouldShrinkSubPixWindowAndDetect()
    {
        var op = new Operator("rect_near_border", OperatorType.RectangleDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", "", "double", 500.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MaxArea", "MaxArea", "", "double", 100000.0));

        using var img = new Mat(120, 120, MatType.CV_8UC1, Scalar.Black);
        // Rectangle placed only 2px from image border (inside 5x5 CornerSubPix margin)
        Cv2.Rectangle(img, new Rect(2, 2, 70, 50), Scalar.White, -1);

        using var wrapper = new ImageWrapper(img.Clone());
        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(result.OutputData!["Count"]));
    }
}
