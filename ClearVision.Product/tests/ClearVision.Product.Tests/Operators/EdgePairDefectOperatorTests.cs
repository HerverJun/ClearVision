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
public class EdgePairDefectOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeEdgePairDefect()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.EdgePairDefect, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithProvidedParallelLines_ShouldHaveZeroDefects()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 20.0 },
            { "Tolerance", 1.0 },
            { "NumSamples", 25 },
            { "EdgeMethod", "Canny" }
        });

        using var image = CreateBlankImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(10, 20, 110, 20);
        inputs["Line2"] = new LineData(10, 40, 110, 40);

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["DefectCount"]));
        Assert.Equal(0.0, Convert.ToDouble(result.OutputData["MaxDeviation"]), 3);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutInputLines_ShouldPreferPairNearExpectedWidth()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 24.0 },
            { "Tolerance", 4.0 },
            { "NumSamples", 40 },
            { "EdgeMethod", "Canny" }
        });

        using var image = CreateAutoDetectPreferenceImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.InRange(Convert.ToDouble(result.OutputData!["MaxDeviation"]), 0.0, 15.0);

        var deviations = Assert.IsAssignableFrom<IReadOnlyList<double>>(result.OutputData["Deviations"]);
        Assert.Equal(40, deviations.Count);
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentSampleCounts_ShouldKeepDefectSegmentCountStable()
    {
        var sut = CreateSut();

        async Task<(int DefectCount, int DeviationCount)> RunOnceAsync(int sampleCount)
        {
            var op = CreateOperator(new Dictionary<string, object>
            {
                { "ExpectedWidth", 22.0 },
                { "Tolerance", 2.0 },
                { "NumSamples", sampleCount },
                { "EdgeMethod", "Canny" }
            });

            using var image = CreateBlankImage();
            var inputs = TestHelpers.CreateImageInputs(image);
            inputs["Line1"] = new LineData(10, 20, 110, 20);
            inputs["Line2"] = new LineData(10, 46, 110, 46);

            var result = await sut.ExecuteAsync(op, inputs);

            Assert.True(result.IsSuccess);
            Assert.NotNull(result.OutputData);
            var deviations = Assert.IsAssignableFrom<IReadOnlyList<double>>(result.OutputData!["Deviations"]);

            return (Convert.ToInt32(result.OutputData["DefectCount"]), deviations.Count);
        }

        var lowSample = await RunOnceAsync(25);
        var highSample = await RunOnceAsync(250);

        Assert.True(lowSample.DefectCount >= 1);
        Assert.True(highSample.DefectCount >= 1);
        Assert.InRange(Math.Abs(highSample.DefectCount - lowSample.DefectCount), 0, 1);
        Assert.Equal(25, lowSample.DeviationCount);
        Assert.Equal(250, highSample.DeviationCount);
    }

    [Fact]
    public async Task ExecuteAsync_WithIncompleteLineDictionary_ShouldFailGracefully()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 20.0 },
            { "Tolerance", 1.0 },
            { "NumSamples", 25 },
            { "EdgeMethod", "Canny" }
        });

        using var image = CreateBlankImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new Dictionary<string, object>
        {
            ["StartX"] = 10,
            ["StartY"] = 20
        };
        inputs["Line2"] = new Dictionary<string, object>
        {
            ["StartX"] = 10,
            ["StartY"] = 40,
            ["EndX"] = 110,
            ["EndY"] = 40
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("Failed to resolve Line1/Line2", result.ErrorMessage);
    }

    [Fact]
    public void ValidateParameters_WithInvalidEdgeMethod_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "EdgeMethod", "Laplacian" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithReversedAndStaggeredLinesOnStripeImage_ShouldAvoidFalseDefectsAndDetectRealNotchAndBump()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 20.0 },
            { "Tolerance", 2.5 },
            { "NumSamples", 91 },
            { "EdgeMethod", "Canny" }
        });

        // Clean stripe with opposite-direction and unequal/staggered reference lines
        using (var cleanMat = new Mat(120, 240, MatType.CV_8UC3, Scalar.Black))
        {
            Cv2.Rectangle(cleanMat, new Rect(15, 40, 210, 20), Scalar.White, -1);
            using var cleanWrapper = new ImageWrapper(cleanMat.Clone());
            var cleanInputs = TestHelpers.CreateImageInputs(cleanWrapper);
            cleanInputs["Line1"] = new LineData(25, 40, 205, 40);
            cleanInputs["Line2"] = new LineData(190, 60, 40, 60);

            var cleanResult = await sut.ExecuteAsync(op, cleanInputs);
            Assert.True(cleanResult.IsSuccess, cleanResult.ErrorMessage);
            using var cleanOutImg = Assert.IsType<ImageWrapper>(cleanResult.OutputData!["Image"]);
            Assert.Equal(0, Convert.ToInt32(cleanResult.OutputData["DefectCount"]));
            Assert.InRange(Convert.ToDouble(cleanResult.OutputData["MaxDeviation"]), 0.0, 1.5);
        }

        // Defective stripe with one inward notch (-5 px) and one outward bump (+5 px)
        using (var defectMat = new Mat(120, 240, MatType.CV_8UC3, Scalar.Black))
        {
            Cv2.Rectangle(defectMat, new Rect(15, 40, 210, 20), Scalar.White, -1);
            Cv2.Rectangle(defectMat, new Rect(55, 40, 20, 5), Scalar.Black, -1);
            Cv2.Rectangle(defectMat, new Rect(145, 60, 20, 5), Scalar.White, -1);
            using var defectWrapper = new ImageWrapper(defectMat.Clone());
            var defectInputs = TestHelpers.CreateImageInputs(defectWrapper);
            defectInputs["Line1"] = new LineData(25, 40, 205, 40);
            defectInputs["Line2"] = new LineData(190, 60, 40, 60);

            var defectResult = await sut.ExecuteAsync(op, defectInputs);
            Assert.True(defectResult.IsSuccess, defectResult.ErrorMessage);
            using var defectOutImg = Assert.IsType<ImageWrapper>(defectResult.OutputData!["Image"]);
            Assert.Equal(2, Convert.ToInt32(defectResult.OutputData["DefectCount"]));
            Assert.InRange(Convert.ToDouble(defectResult.OutputData["MaxDeviation"]), 3.5, 6.5);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithMalformedExplicitLineOnImageContainingHoughEdges_ShouldFailWithoutSilentFallback()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 24.0 },
            { "Tolerance", 4.0 },
            { "NumSamples", 40 },
            { "EdgeMethod", "Canny" }
        });

        using var houghCapableImage1 = CreateAutoDetectPreferenceImage();
        var malformedInputs = TestHelpers.CreateImageInputs(houghCapableImage1);
        malformedInputs["Line1"] = new Dictionary<string, object>
        {
            ["StartX"] = double.PositiveInfinity,
            ["StartY"] = 30.0,
            ["EndX"] = 220.0,
            ["EndY"] = 30.0
        };
        malformedInputs["Line2"] = new LineData(20, 54, 220, 54);

        var malformedResult = await sut.ExecuteAsync(op, malformedInputs);
        Assert.False(malformedResult.IsSuccess);
        Assert.Contains("Failed to resolve Line1/Line2", malformedResult.ErrorMessage);

        using var houghCapableImage2 = CreateAutoDetectPreferenceImage();
        var singleSideInputs = TestHelpers.CreateImageInputs(houghCapableImage2);
        singleSideInputs["Line1"] = new LineData(20, 30, 220, 30);

        var singleSideResult = await sut.ExecuteAsync(op, singleSideInputs);
        Assert.False(singleSideResult.IsSuccess);
        Assert.Contains("Failed to resolve Line1/Line2", singleSideResult.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WithCustomSobelThreshold_ShouldDetectLowContrastEdgeBump()
    {
        var sut = CreateSut();
        using var lowContrastMat = new Mat(120, 240, MatType.CV_8UC1, new Scalar(20));
        Cv2.Rectangle(lowContrastMat, new Rect(15, 40, 210, 20), new Scalar(48), -1);
        Cv2.Rectangle(lowContrastMat, new Rect(100, 60, 24, 5), new Scalar(48), -1);

        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 20.0 },
            { "Tolerance", 2.5 },
            { "NumSamples", 61 },
            { "EdgeMethod", "Sobel" },
            { "SobelThreshold", 30.0 },
            { "CannyLowThreshold", "NaN" } // ignored when EdgeMethod == Sobel
        });

        using var wrapper = new ImageWrapper(lowContrastMat.Clone());
        var inputs = TestHelpers.CreateImageInputs(wrapper);
        inputs["Line1"] = new LineData(25, 40, 205, 40);
        inputs["Line2"] = new LineData(205, 60, 25, 60);

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        Assert.Equal(1, Convert.ToInt32(result.OutputData["DefectCount"]));
        Assert.Equal(0, Convert.ToInt32(result.OutputData["MissingEdgeSampleCount"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithBgra16UAnd32FInputs_ShouldSucceedAndRejectNonFiniteFloat()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ExpectedWidth", 20.0 },
            { "Tolerance", 2.5 },
            { "NumSamples", 61 },
            { "EdgeMethod", "Canny" }
        });

        async Task AssertDepthVariantDetectsBumpAsync(Mat mat)
        {
            using var wrapper = new ImageWrapper(mat);
            var inputs = TestHelpers.CreateImageInputs(wrapper);
            inputs["Line1"] = new LineData(25, 40, 205, 40);
            inputs["Line2"] = new LineData(195, 60, 30, 60);

            var result = await sut.ExecuteAsync(op, inputs);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
            Assert.Equal(1, Convert.ToInt32(result.OutputData["DefectCount"]));
        }

        var bgra = new Mat(120, 240, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Rectangle(bgra, new Rect(15, 40, 210, 20), new Scalar(255, 255, 255, 255), -1);
        Cv2.Rectangle(bgra, new Rect(100, 60, 24, 5), new Scalar(255, 255, 255, 255), -1);
        await AssertDepthVariantDetectsBumpAsync(bgra);

        var gray16 = new Mat(120, 240, MatType.CV_16UC1, new Scalar(1000));
        Cv2.Rectangle(gray16, new Rect(15, 40, 210, 20), new Scalar(55000), -1);
        Cv2.Rectangle(gray16, new Rect(100, 60, 24, 5), new Scalar(55000), -1);
        await AssertDepthVariantDetectsBumpAsync(gray16);

        var gray32 = new Mat(120, 240, MatType.CV_32FC1, new Scalar(0.05));
        Cv2.Rectangle(gray32, new Rect(15, 40, 210, 20), new Scalar(0.95), -1);
        Cv2.Rectangle(gray32, new Rect(100, 60, 24, 5), new Scalar(0.95), -1);
        await AssertDepthVariantDetectsBumpAsync(gray32);

        var nonFinite32 = new Mat(120, 240, MatType.CV_32FC1, new Scalar(0.2));
        nonFinite32.Set(10, 10, float.NaN);
        using var nonFiniteWrapper = new ImageWrapper(nonFinite32);
        var nonFiniteInputs = TestHelpers.CreateImageInputs(nonFiniteWrapper);
        nonFiniteInputs["Line1"] = new LineData(25, 40, 205, 40);
        nonFiniteInputs["Line2"] = new LineData(25, 60, 205, 60);

        var nonFiniteResult = await sut.ExecuteAsync(op, nonFiniteInputs);
        Assert.False(nonFiniteResult.IsSuccess);
    }

    private static EdgePairDefectOperator CreateSut()
    {
        return new EdgePairDefectOperator(Substitute.For<ILogger<EdgePairDefectOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("EdgePairDefect", OperatorType.EdgePairDefect, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateBlankImage()
    {
        var mat = new Mat(120, 140, MatType.CV_8UC3, Scalar.Black);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateAutoDetectPreferenceImage()
    {
        var mat = new Mat(160, 240, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(20, 30), new Point(220, 30), Scalar.White, 2);
        Cv2.Line(mat, new Point(20, 54), new Point(220, 54), Scalar.White, 2);
        Cv2.Line(mat, new Point(20, 118), new Point(220, 118), Scalar.White, 2);
        return new ImageWrapper(mat);
    }
}
