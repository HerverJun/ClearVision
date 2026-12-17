using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint6_Phase3")]
public class QuadrilateralFindOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeQuadrilateralFind()
    {
        Assert.Equal(OperatorType.QuadrilateralFind, CreateSut().OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnStableOrderedVertices()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 100 },
            { "MaxArea", 100000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", true }
        });

        using var image = CreateQuadImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) >= 1);
        var ordered = Assert.IsType<List<Position>>(result.OutputData["OrderedVertices"]);
        Assert.Equal(4, ordered.Count);
        var first = ordered[0];
        Assert.True(ordered.All(point => first.Y <= point.Y + 5 || first.X <= point.X + 5));
    }

    [Fact]
    public async Task ExecuteAsync_WithMultipleNoisyQuadrilaterals_ShouldFindMoreThanOne()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 100 },
            { "MaxArea", 100000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", false }
        });

        using var image = CreateMultipleQuadImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) >= 2);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldExposeRefinedOrderedVertices()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 100 },
            { "MaxArea", 100000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", true }
        });

        using var image = CreateBlurredQuadImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        var ordered = Assert.IsType<List<Position>>(result.OutputData!["OrderedVertices"]);
        Assert.Equal(4, ordered.Count);
        Assert.All(ordered, point =>
        {
            Assert.InRange(point.X, 0.0, 240.0);
            Assert.InRange(point.Y, 0.0, 200.0);
        });
    }

    [Fact]
    public void ValidateParameters_WithInvalidAreaRange_ShouldReturnInvalid()
    {
        Assert.False(CreateSut().ValidateParameters(CreateOperator(new Dictionary<string, object> { { "MinArea", 1000 }, { "MaxArea", 100 } })).IsValid);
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
    public async Task ExecuteAsync_AcrossDepthsAndChannels_ShouldDetectTrapezoidInClockwiseTlTrBrBlOrderAndOutputBgr8Canvas(
        string depthName,
        int channels)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", true }
        });

        using var image = CreateFilledTrapezoidWithDepthAndChannels(depthName, channels);
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(result.OutputData!["Count"]));
        Assert.True(Convert.ToDouble(result.OutputData["Area"]) > 5000.0);
        Assert.Equal(240, Convert.ToInt32(result.OutputData["Width"]));
        Assert.Equal(220, Convert.ToInt32(result.OutputData["Height"]));

        var vertices = Assert.IsType<List<Position>>(result.OutputData["Vertices"]);
        Assert.Equal(4, vertices.Count);

        var ordered = Assert.IsType<List<Position>>(result.OutputData["OrderedVertices"]);
        Assert.Equal(4, ordered.Count);
        Assert.InRange(ordered[0].X, 65.0, 80.0);   // TL (~72, 55)
        Assert.InRange(ordered[0].Y, 48.0, 62.0);
        Assert.InRange(ordered[1].X, 160.0, 175.0); // TR (~168, 55)
        Assert.InRange(ordered[1].Y, 48.0, 62.0);
        Assert.InRange(ordered[2].X, 192.0, 210.0); // BR (~200, 155)
        Assert.InRange(ordered[2].Y, 148.0, 162.0);
        Assert.InRange(ordered[3].X, 30.0, 48.0);   // BL (~40, 155)
        Assert.InRange(ordered[3].Y, 148.0, 162.0);

        var center = Assert.IsType<Position>(result.OutputData["Center"]);
        Assert.InRange(center.X, 112.0, 128.0);
        Assert.InRange(center.Y, 98.0, 118.0);

        using var outputWrapper = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        var visMat = outputWrapper.GetMat();
        Assert.Equal(MatType.CV_8UC3, visMat.Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrUnsupportedDepthOrChannels_ShouldFailClosedWithAuthoritativeCodes()
    {
        var op = CreateOperator();

        using var nanMat = new Mat(120, 120, MatType.CV_32FC1, new Scalar(0.0));
        nanMat.Set(40, 50, float.NaN);
        using var nanImage = new ImageWrapper(nanMat.Clone());
        var nanResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(nanImage));
        Assert.False(nanResult.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", nanResult.ErrorMessage ?? string.Empty);

        using var infMat = new Mat(120, 120, MatType.CV_32FC3, new Scalar(0.2, 0.2, 0.2));
        infMat.Set(30, 30, new Vec3f(0.1f, float.PositiveInfinity, 0.1f));
        using var infImage = new ImageWrapper(infMat.Clone());
        var infResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(infImage));
        Assert.False(infResult.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", infResult.ErrorMessage ?? string.Empty);

        using var f64Mat = new Mat(120, 120, MatType.CV_64FC1, new Scalar(0.5));
        using var f64Image = new ImageWrapper(f64Mat.Clone());
        var f64Result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(f64Image));
        Assert.False(f64Result.IsSuccess);
        Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", f64Result.ErrorMessage ?? string.Empty);

        using var c2Mat = new Mat(120, 120, MatType.CV_8UC2, new Scalar(10, 20));
        using var c2Image = new ImageWrapper(c2Mat.Clone());
        var c2Result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(c2Image));
        Assert.False(c2Result.IsSuccess);
        Assert.Contains("IMAGE_CHANNELS_UNSUPPORTED", c2Result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidParameters_ShouldFailClosedInsteadOfFallingBack()
    {
        Dictionary<string, object>[] invalidConfigs =
        [
            new() { { "MinArea", 2000 }, { "MaxArea", 500 } },
            new() { { "MinArea", 0 }, { "MaxArea", 0 } },
            new() { { "MinArea", 100.5 }, { "MaxArea", 5000 } },
            new() { { "ApproxEpsilon", 0.0 } },
            new() { { "ApproxEpsilon", 1500.0 } },
            new() { { "ConvexOnly", "not-a-bool" } }
        ];

        foreach (var config in invalidConfigs)
        {
            using var image = CreateQuadImage();
            var op = CreateOperator(config);
            Assert.False(CreateSut().ValidateParameters(op).IsValid);
            var execResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
            Assert.False(execResult.IsSuccess);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithConcaveChevron_ShouldRespectConvexOnlyAndPreserveSimpleClockwiseTopology()
    {
        using var mat = new Mat(220, 220, MatType.CV_8UC1, Scalar.Black);
        var chevron = new[]
        {
            new Point(110, 30),
            new Point(190, 175),
            new Point(110, 95),
            new Point(30, 175)
        };
        Cv2.FillPoly(mat, new[] { chevron }, Scalar.White);

        using var imageAllowConcave = new ImageWrapper(mat.Clone());
        var allowOp = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", false }
        });
        var allowResult = await CreateSut().ExecuteAsync(allowOp, TestHelpers.CreateImageInputs(imageAllowConcave));
        Assert.True(allowResult.IsSuccess, allowResult.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(allowResult.OutputData!["Count"]));
        var ordered = Assert.IsType<List<Position>>(allowResult.OutputData["OrderedVertices"]);
        Assert.Equal(4, ordered.Count);
        Assert.InRange(ordered[0].Y, 22.0, 38.0);   // Top tip
        Assert.InRange(ordered[1].X, 180.0, 200.0); // Right wing
        Assert.InRange(ordered[2].Y, 85.0, 105.0);  // Inner concave notch (not scrambled!)
        Assert.InRange(ordered[3].X, 20.0, 40.0);   // Left wing

        using var imageConvexOnly = new ImageWrapper(mat.Clone());
        var convexOp = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 500 },
            { "MaxArea", 200000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", true }
        });
        var convexResult = await CreateSut().ExecuteAsync(convexOp, TestHelpers.CreateImageInputs(imageConvexOnly));
        Assert.True(convexResult.IsSuccess, convexResult.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(convexResult.OutputData!["Count"]));
    }

    [Fact]
    public async Task ExecuteAsync_With45DegreeDiamondAndNearBorderCorners_ShouldSucceedWithoutExceptionOrKnotting()
    {
        using var diamondMat = new Mat(220, 220, MatType.CV_8UC1, Scalar.Black);
        var diamond = new[]
        {
            new Point(110, 25),
            new Point(195, 110),
            new Point(110, 195),
            new Point(25, 110)
        };
        Cv2.FillConvexPoly(diamondMat, diamond, Scalar.White);
        using var diamondImg = new ImageWrapper(diamondMat.Clone());

        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 200 },
            { "MaxArea", 200000 },
            { "ApproxEpsilon", 0.02 },
            { "ConvexOnly", true }
        });

        var diamondResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(diamondImg));
        Assert.True(diamondResult.IsSuccess, diamondResult.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(diamondResult.OutputData!["Count"]));
        var orderedDiamond = Assert.IsType<List<Position>>(diamondResult.OutputData["OrderedVertices"]);
        Assert.Equal(4, orderedDiamond.Count);
        Assert.InRange(orderedDiamond[0].Y, 18.0, 32.0);   // Top
        Assert.InRange(orderedDiamond[1].X, 188.0, 202.0); // Right
        Assert.InRange(orderedDiamond[2].Y, 188.0, 202.0); // Bottom
        Assert.InRange(orderedDiamond[3].X, 18.0, 32.0);   // Left

        // Near-border quad touching 2 px from border (must shrink/skip CornerSubPix window safely without OpenCVException)
        using var borderMat = new Mat(120, 140, MatType.CV_8UC1, Scalar.Black);
        var nearBorderPts = new[]
        {
            new Point(2, 2),
            new Point(136, 3),
            new Point(135, 116),
            new Point(3, 115)
        };
        Cv2.FillConvexPoly(borderMat, nearBorderPts, Scalar.White);
        using var borderImg = new ImageWrapper(borderMat.Clone());

        var borderResult = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(borderImg));
        Assert.True(borderResult.IsSuccess, borderResult.ErrorMessage);
    }

    private static QuadrilateralFindOperator CreateSut() => new(Substitute.For<ILogger<QuadrilateralFindOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("QuadrilateralFind", OperatorType.QuadrilateralFind, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateQuadImage()
    {
        var mat = new Mat(180, 220, MatType.CV_8UC3, Scalar.Black);
        var pts = new[] { new Point(50, 40), new Point(170, 55), new Point(150, 140), new Point(60, 130) };
        Cv2.Polylines(mat, new[] { pts }, true, Scalar.White, 3);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateMultipleQuadImage()
    {
        var mat = new Mat(220, 260, MatType.CV_8UC3, Scalar.Black);
        var pts1 = new[] { new Point(25, 35), new Point(110, 45), new Point(95, 120), new Point(30, 110) };
        var pts2 = new[] { new Point(150, 80), new Point(220, 60), new Point(235, 145), new Point(165, 160) };
        Cv2.Polylines(mat, new[] { pts1 }, true, Scalar.White, 3);
        Cv2.Polylines(mat, new[] { pts2 }, true, Scalar.White, 3);
        var rng = new Random(7);
        for (var i = 0; i < 120; i++)
        {
            mat.Set(rng.Next(mat.Rows), rng.Next(mat.Cols), new Vec3b(255, 255, 255));
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBlurredQuadImage()
    {
        var mat = new Mat(200, 240, MatType.CV_8UC3, Scalar.Black);
        using var baseShape = new Mat(200, 240, MatType.CV_8UC3, Scalar.Black);
        var pts = new[] { new Point(58, 46), new Point(176, 58), new Point(162, 150), new Point(64, 138) };
        Cv2.FillConvexPoly(baseShape, pts, Scalar.White);
        using var transform = Cv2.GetRotationMatrix2D(new Point2f(120, 100), -7.8, 1.0);
        Cv2.WarpAffine(baseShape, mat, transform, baseShape.Size(), InterpolationFlags.Linear, BorderTypes.Constant);
        using var blurred = new Mat();
        Cv2.GaussianBlur(mat, blurred, new Size(9, 9), 1.8);
        return new ImageWrapper(blurred.Clone());
    }

    private static ImageWrapper CreateFilledTrapezoidWithDepthAndChannels(string depthName, int channels)
    {
        using var base8u = new Mat(220, 240, MatType.CV_8UC1, Scalar.Black);
        var trapezoid = new[]
        {
            new Point(72, 55),
            new Point(168, 55),
            new Point(200, 155),
            new Point(40, 155)
        };
        Cv2.FillConvexPoly(base8u, trapezoid, Scalar.White);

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
}
