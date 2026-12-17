using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint6_Phase3")]
public class ParallelLineFindOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeParallelLineFind()
    {
        Assert.Equal(OperatorType.ParallelLineFind, CreateSut().OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithParallelEdgesAndClutter_ShouldReturnTrueRailPair()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AngleTolerance", 8.0 },
            { "MinLength", 40.0 },
            { "MinDistance", 5.0 },
            { "MaxDistance", 80.0 }
        });

        using var image = CreateLineImage(withClutter: true);
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, Convert.ToInt32(result.OutputData!["PairCount"]));
        Assert.InRange(Convert.ToDouble(result.OutputData["Distance"]), 20.0, 40.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithDisjointParallelSegments_ShouldRejectPair()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AngleTolerance", 5.0 },
            { "MinLength", 30.0 },
            { "MinDistance", 5.0 },
            { "MaxDistance", 80.0 }
        });

        using var image = CreateDisjointParallelImage();
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["PairCount"]));
    }

    [Fact]
    public void ValidateParameters_WithInvalidDistanceRange_ShouldReturnInvalid()
    {
        var validation = CreateSut().ValidateParameters(CreateOperator(new Dictionary<string, object>
        {
            { "MinDistance", 50.0 },
            { "MaxDistance", 10.0 }
        }));

        Assert.False(validation.IsValid);
    }

    [Theory]
    [InlineData(50.0, 10.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(-1.0, 40.0)]
    public async Task ExecuteAsync_WithInvalidDistanceBounds_ShouldFailClosedInsteadOfReturningEmptySuccess(
        double minDistance,
        double maxDistance)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinDistance", minDistance },
            { "MaxDistance", maxDistance }
        });

        using var image = CreateLineImage(withClutter: false);
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteAsync_WithCollinearDisjointBrokenSegments_ShouldNotMisclassifyAsParallelPair()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AngleTolerance", 6.0 },
            { "MinLength", 35.0 },
            { "MinDistance", 10.0 },
            { "MaxDistance", 140.0 },
            { "MaxLineGap", 5.0 }
        });

        using var mat = new Mat(140, 220, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(15, 70), new Point(75, 70), Scalar.White, 2);
        Cv2.Line(mat, new Point(135, 70), new Point(195, 70), Scalar.White, 2);
        using var wrapper = new ImageWrapper(mat.Clone());

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        Assert.False(Convert.ToBoolean(result.OutputData["Found"]));
        Assert.Equal(0, Convert.ToInt32(result.OutputData["PairCount"]));
        Assert.Equal(0.0, Convert.ToDouble(result.OutputData["Distance"]));
    }

    [Fact]
    public async Task ExecuteAsync_WhenNoLinesDetected_ShouldExposeConsistentFiniteOutputKeys()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AngleTolerance", 5.0 },
            { "MinLength", 40.0 },
            { "MinDistance", 5.0 },
            { "MaxDistance", 80.0 }
        });

        using var blankMat = new Mat(120, 160, MatType.CV_8UC1, Scalar.Black);
        using var blankWrapper = new ImageWrapper(blankMat.Clone());
        var emptyResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(blankWrapper));

        using var railWrapper = CreateLineImage(withClutter: false);
        var foundResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(railWrapper));

        Assert.True(emptyResult.IsSuccess, emptyResult.ErrorMessage);
        Assert.True(foundResult.IsSuccess, foundResult.ErrorMessage);

        using var emptyImg = Assert.IsType<ImageWrapper>(emptyResult.OutputData!["Image"]);
        using var foundImg = Assert.IsType<ImageWrapper>(foundResult.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, emptyImg.GetMat().Type());
        Assert.Equal(MatType.CV_8UC3, foundImg.GetMat().Type());

        Assert.Equal(
            foundResult.OutputData.Keys.OrderBy(k => k, StringComparer.Ordinal),
            emptyResult.OutputData.Keys.OrderBy(k => k, StringComparer.Ordinal));

        Assert.False(Convert.ToBoolean(emptyResult.OutputData["Found"]));
        Assert.Equal(0, Convert.ToInt32(emptyResult.OutputData["PairCount"]));
        Assert.Equal(0.0, Convert.ToDouble(emptyResult.OutputData["Distance"]));
        Assert.Equal(0.0, Convert.ToDouble(emptyResult.OutputData["Angle"]));
        Assert.Equal(0f, Assert.IsType<LineData>(emptyResult.OutputData["Line1"]).Length);
        Assert.Equal(0f, Assert.IsType<LineData>(emptyResult.OutputData["Line2"]).Length);
        Assert.Equal(0f, Assert.IsType<LineData>(emptyResult.OutputData["CenterLine"]).Length);

        Assert.True(Convert.ToBoolean(foundResult.OutputData["Found"]));
        Assert.True(Assert.IsType<LineData>(foundResult.OutputData["CenterLine"]).Length > 80f);
    }

    [Fact]
    public async Task ExecuteAsync_WithExternalLinesMode_ShouldAlignReversedPairIgnoreHiddenCannyAndFailClosedOnMalformedLines()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "InputMode", "ExternalLines" },
            { "AngleTolerance", 5.0 },
            { "MinLength", 40.0 },
            { "MinDistance", 10.0 },
            { "MaxDistance", 50.0 },
            { "CannyLowThreshold", "NaN" }
        });

        using var canvas = new ImageWrapper(new Mat(120, 200, MatType.CV_8UC1, Scalar.Black));
        var inputs = TestHelpers.CreateImageInputs(canvas);
        inputs["Lines"] = new[]
        {
            new LineData(20, 35, 180, 35),
            new LineData(180, 65, 20, 65)
        };

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        Assert.Equal(1, Convert.ToInt32(result.OutputData["PairCount"]));
        Assert.Equal(30.0, Convert.ToDouble(result.OutputData["Distance"]), 4);

        var line1 = Assert.IsType<LineData>(result.OutputData["Line1"]);
        var line2 = Assert.IsType<LineData>(result.OutputData["Line2"]);
        var centerLine = Assert.IsType<LineData>(result.OutputData["CenterLine"]);
        Assert.True(((line1.EndX - line1.StartX) * (line2.EndX - line2.StartX)) > 0f);
        Assert.Equal(50f, centerLine.MidY, 2);
        Assert.Equal(160f, centerLine.Length, 2);

        using var badCanvas = new ImageWrapper(new Mat(120, 200, MatType.CV_8UC1, Scalar.Black));
        var malformedInputs = TestHelpers.CreateImageInputs(badCanvas);
        malformedInputs["Lines"] = new[] { new LineData(float.NaN, 10, 100, 10) };
        var malformedResult = await sut.ExecuteAsync(op, malformedInputs);
        Assert.False(malformedResult.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_With8U16U32FAcross134Channels_ShouldDetectRailsAndRejectNonFiniteFloat()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AngleTolerance", 8.0 },
            { "MinLength", 40.0 },
            { "MinDistance", 5.0 },
            { "MaxDistance", 80.0 }
        });

        var supportedTypes = new[]
        {
            (MatType.CV_8UC1, new Scalar(10), new Scalar(240)),
            (MatType.CV_8UC3, new Scalar(10, 10, 10), new Scalar(240, 240, 240)),
            (MatType.CV_8UC4, new Scalar(10, 10, 10, 255), new Scalar(240, 240, 240, 255)),
            (MatType.CV_16UC1, new Scalar(1000), new Scalar(58000)),
            (MatType.CV_16UC3, new Scalar(1000, 1000, 1000), new Scalar(58000, 58000, 58000)),
            (MatType.CV_16UC4, new Scalar(1000, 1000, 1000, 65535), new Scalar(58000, 58000, 58000, 65535)),
            (MatType.CV_32FC1, new Scalar(0.05), new Scalar(0.95)),
            (MatType.CV_32FC3, new Scalar(0.05, 0.05, 0.05), new Scalar(0.95, 0.95, 0.95)),
            (MatType.CV_32FC4, new Scalar(0.05, 0.05, 0.05, 1.0), new Scalar(0.95, 0.95, 0.95, 1.0))
        };

        foreach (var (matType, bg, fg) in supportedTypes)
        {
            var mat = new Mat(140, 200, matType, bg);
            Cv2.Line(mat, new Point(20, 35), new Point(180, 35), fg, 2);
            Cv2.Line(mat, new Point(20, 65), new Point(180, 65), fg, 2);
            using var wrapper = new ImageWrapper(mat);

            var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
            Assert.True(result.IsSuccess, $"{matType} failed: {result.ErrorMessage}");
            using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
            Assert.Equal(1, Convert.ToInt32(result.OutputData["PairCount"]));
            Assert.InRange(Convert.ToDouble(result.OutputData["Distance"]), 20.0, 40.0);
        }

        var nan32 = new Mat(140, 200, MatType.CV_32FC1, new Scalar(0.2));
        nan32.Set(12, 15, float.NaN);
        using var nanWrapper = new ImageWrapper(nan32);
        var nanResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(nanWrapper));
        Assert.False(nanResult.IsSuccess);

        var inf32Bgra = new Mat(140, 200, MatType.CV_32FC4, new Scalar(0.2, 0.2, 0.2, 1.0));
        inf32Bgra.Set(8, 8, new Vec4f(0.2f, 0.2f, 0.2f, float.PositiveInfinity));
        using var infWrapper = new ImageWrapper(inf32Bgra);
        var infResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(infWrapper));
        Assert.False(infResult.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_ExternalLinesWithExtremeCoordinates_ShouldClipOverlayWithoutFixedPointOverflow()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["InputMode"] = "ExternalLines",
            ["MinDistance"] = 10.0,
            ["MaxDistance"] = 100.0,
            ["MinLength"] = 20.0
        });

        using var canvas = new ImageWrapper(new Mat(140, 200, MatType.CV_8UC3, Scalar.Black));
        var inputs = TestHelpers.CreateImageInputs(canvas);
        inputs["Lines"] = new List<LineData>
        {
            new(-100_000f, 40f, 100_000f, 40f),
            new(-100_000f, 80f, 100_000f, 80f)
        };

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(true, result.OutputData!["Found"]);
        Assert.Equal(40.0, Convert.ToDouble(result.OutputData["Distance"]), 3);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    private static ParallelLineFindOperator CreateSut() => new(Substitute.For<ILogger<ParallelLineFindOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ParallelLineFind", OperatorType.ParallelLineFind, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateLineImage(bool withClutter)
    {
        var mat = new Mat(140, 200, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(20, 35), new Point(180, 35), Scalar.White, 2);
        Cv2.Line(mat, new Point(20, 65), new Point(180, 65), Scalar.White, 2);
        if (withClutter)
        {
            Cv2.Line(mat, new Point(40, 10), new Point(40, 120), Scalar.White, 2);
            Cv2.Line(mat, new Point(160, 15), new Point(160, 125), Scalar.White, 2);
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateDisjointParallelImage()
    {
        var mat = new Mat(140, 200, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(10, 40), new Point(70, 40), Scalar.White, 2);
        Cv2.Line(mat, new Point(130, 75), new Point(190, 75), Scalar.White, 2);
        return new ImageWrapper(mat);
    }
}
