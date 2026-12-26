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
[Trait("Category", "Sprint6_Phase3")]
public class BlobLabelingOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeBlobLabeling()
    {
        Assert.Equal(OperatorType.BlobLabeling, CreateSut().OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithImageBlobs_ShouldReturnLabels()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "LabelBy", "Area" }, { "DrawLabels", true } });
        using var image = CreateBlobImage();

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) >= 1);
        Assert.True(result.OutputData.ContainsKey("Labels"));
    }

    [Fact]
    public async Task ExecuteAsync_WithProvidedBlobs_ShouldPreferInputBlobs()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "LabelBy", "Position" } });
        using var image = new ImageWrapper(new Mat(120, 160, MatType.CV_8UC3, Scalar.Black));
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Blobs"] = new List<Dictionary<string, object>>
        {
            new() { { "X", 10 }, { "Y", 10 }, { "Width", 20 }, { "Height", 20 } },
            new() { { "X", 80 }, { "Y", 70 }, { "Width", 30 }, { "Height", 25 } }
        };

        var result = await CreateSut().ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, Convert.ToInt32(result.OutputData!["Count"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidThresholds_ShouldFail()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Thresholds", "[{\"Name\":\"A\",\"Min\":10,\"Max\":1}]" } });
        using var image = CreateBlobImage();

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void ValidateParameters_WithInvalidLabelBy_ShouldReturnInvalid()
    {
        Assert.False(CreateSut().ValidateParameters(CreateOperator(new Dictionary<string, object> { { "LabelBy", "Color" } })).IsValid);
    }

    [Theory]
    [InlineData("CV_8U", 1, "Otsu")]
    [InlineData("CV_8U", 3, "Otsu")]
    [InlineData("CV_8U", 4, "Otsu")]
    [InlineData("CV_16U", 1, "Otsu")]
    [InlineData("CV_16U", 3, "Otsu")]
    [InlineData("CV_16U", 4, "Otsu")]
    [InlineData("CV_32F", 1, "Otsu")]
    [InlineData("CV_32F", 3, "Otsu")]
    [InlineData("CV_32F", 4, "Otsu")]
    [InlineData("CV_8U", 1, "InputBinary")]
    [InlineData("CV_8U", 3, "InputBinary")]
    [InlineData("CV_8U", 4, "InputBinary")]
    [InlineData("CV_16U", 1, "InputBinary")]
    [InlineData("CV_16U", 3, "InputBinary")]
    [InlineData("CV_16U", 4, "InputBinary")]
    [InlineData("CV_32F", 1, "InputBinary")]
    [InlineData("CV_32F", 3, "InputBinary")]
    [InlineData("CV_32F", 4, "InputBinary")]
    public async Task ExecuteAsync_AcrossSupportedDepthsChannelsAndThresholdModes_ShouldSegmentAndOutputBgr8Canvas(
        string depthName,
        int channels,
        string thresholdMode)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["LabelBy"] = "Area",
            ["ThresholdMode"] = thresholdMode,
            ["DrawLabels"] = true
        });
        using var image = CreateTypedBlobImage(depthName, channels);

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(result.OutputData!["Count"]));

        var labels = Assert.IsType<List<Dictionary<string, object>>>(result.OutputData["Labels"]);
        Assert.Equal(2, labels.Count);
        Assert.Equal(1, labels[0]["Index"]);
        Assert.Equal(2, labels[1]["Index"]);
        Assert.All(labels, item =>
        {
            Assert.True(double.IsFinite(Convert.ToDouble(item["Area"])));
            Assert.True(double.IsFinite(Convert.ToDouble(item["Circularity"])));
            Assert.True(double.IsFinite(Convert.ToDouble(item["AspectRatio"])));
            Assert.True(double.IsFinite(Convert.ToDouble(item["CenterX"])));
            Assert.True(double.IsFinite(Convert.ToDouble(item["CenterY"])));
        });

        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        var outMat = outImg.GetMat();
        Assert.Equal(MatType.CV_8UC3, outMat.Type());
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloat32Image_ShouldFailClosed(float badPixel)
    {
        var op = CreateOperator(new Dictionary<string, object> { ["ThresholdMode"] = "Otsu" });
        var mat = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0.0));
        Cv2.Rectangle(mat, new Rect(12, 12, 20, 20), new Scalar(1.0), -1);
        mat.Set(5, 5, badPixel);
        using var image = new ImageWrapper(mat);

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_WhenBlobsConnected_ShouldBypassInvalidThresholdModeAndFailClosedOnNullOrCorruptedBlobs()
    {
        var sut = CreateSut();

        // 1. Connected valid Blobs ignores invalid ThresholdMode completely.
        var opWithInvalidThresholdMode = CreateOperator(new Dictionary<string, object>
        {
            ["LabelBy"] = "Position",
            ["ThresholdMode"] = "InvalidBrokenThresholdMode",
            ["DrawLabels"] = true
        });
        using var baseImage = CreateBlobImage();
        var validBlobsInputs = TestHelpers.CreateImageInputs(baseImage);
        validBlobsInputs["Blobs"] = new List<Dictionary<string, object>>
        {
            new() { ["X"] = 12, ["Y"] = 8, ["Width"] = 16, ["Height"] = 16 }
        };

        var isolatedResult = await sut.ExecuteAsync(opWithInvalidThresholdMode, validBlobsInputs);
        Assert.True(isolatedResult.IsSuccess, isolatedResult.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(isolatedResult.OutputData!["Count"]));
        using var isolatedOutImg = Assert.IsType<ImageWrapper>(isolatedResult.OutputData["Image"]);

        // 2. Explicitly present null Blobs must fail closed immediately (must NOT fallback to segmenting baseImage).
        using var imageForNullBlobs = CreateBlobImage();
        var nullBlobsInputs = TestHelpers.CreateImageInputs(imageForNullBlobs);
        nullBlobsInputs["Blobs"] = null!;
        var nullBlobsResult = await sut.ExecuteAsync(CreateOperator(), nullBlobsInputs);
        Assert.False(nullBlobsResult.IsSuccess);

        // 3. Corrupted Blobs dictionary (non-positive width or non-finite area) must fail closed.
        using var imageForCorruptBlobs = CreateBlobImage();
        var corruptBlobsInputs = TestHelpers.CreateImageInputs(imageForCorruptBlobs);
        corruptBlobsInputs["Blobs"] = new List<Dictionary<string, object>>
        {
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 0, ["Height"] = 20 }
        };
        var corruptResult = await sut.ExecuteAsync(CreateOperator(), corruptBlobsInputs);
        Assert.False(corruptResult.IsSuccess);
    }

    [Theory]
    [InlineData("ThresholdMode", "InvalidMode")]
    [InlineData("LabelBy", "Color")]
    [InlineData("DrawLabels", "not-a-boolean")]
    [InlineData("Thresholds", "[{\"Name\":\"MissingBounds\"}]")]
    public async Task ExecuteAsync_WhenBlobsDisconnectedAndParametersInvalid_ShouldFailClosed(
        string paramName,
        object invalidValue)
    {
        var op = CreateOperator(new Dictionary<string, object> { [paramName] = invalidValue });
        using var image = CreateBlobImage();

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
    }

    private static BlobLabelingOperator CreateSut() => new(Substitute.For<ILogger<BlobLabelingOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("BlobLabeling", OperatorType.BlobLabeling, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    [Fact]
    public async Task ExecuteAsync_ExternalBlobsWithFarOffScreenCoordinates_ShouldClassifyWithoutDrawingOverflow()
    {
        var sut = new BlobLabelingOperator(Substitute.For<ILogger<BlobLabelingOperator>>());
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["LabelBy"] = "Area",
            ["DrawLabels"] = true
        });

        using var image = CreateBlobImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Blobs"] = new List<Dictionary<string, object>>
        {
            new() { ["X"] = 100_000, ["Y"] = 100_000, ["Width"] = 50, ["Height"] = 50, ["Area"] = 2500.0 },
            new() { ["X"] = -50_000, ["Y"] = 20, ["Width"] = 50_060, ["Height"] = 30, ["Area"] = 120.0 }
        };

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(2, result.OutputData!["Count"]);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_ExternalContourWithIntMinValueVertex_ShouldSkipDrawWithoutOverflowException()
    {
        var sut = new BlobLabelingOperator(Substitute.For<ILogger<BlobLabelingOperator>>());
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["LabelBy"] = "Area",
            ["DrawLabels"] = true
        });

        using var image = CreateBlobImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Blobs"] = new List<object>
        {
            new Point[]
            {
                new(int.MinValue, 10),
                new(int.MinValue + 1024, 10),
                new(int.MinValue + 1024, 1034),
                new(int.MinValue, 1034)
            }
        };

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(1, result.OutputData!["Count"]);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    private static ImageWrapper CreateBlobImage()
    {
        var mat = new Mat(120, 160, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(40, 60), 15, Scalar.White, -1);
        Cv2.Rectangle(mat, new Rect(90, 40, 30, 40), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTypedBlobImage(string depthName, int channels)
    {
        var matType = (depthName, channels) switch
        {
            ("CV_8U", 1) => MatType.CV_8UC1,
            ("CV_8U", 3) => MatType.CV_8UC3,
            ("CV_8U", 4) => MatType.CV_8UC4,
            ("CV_16U", 1) => MatType.CV_16UC1,
            ("CV_16U", 3) => MatType.CV_16UC3,
            ("CV_16U", 4) => MatType.CV_16UC4,
            ("CV_32F", 1) => MatType.CV_32FC1,
            ("CV_32F", 3) => MatType.CV_32FC3,
            ("CV_32F", 4) => MatType.CV_32FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(depthName))
        };

        var fgValue = depthName switch
        {
            "CV_8U" => 255.0,
            "CV_16U" => 48000.0,
            "CV_32F" => 0.85,
            _ => 255.0
        };

        var background = channels == 4 ? new Scalar(0, 0, 0, fgValue) : Scalar.All(0);
        var foreground = channels == 4 ? new Scalar(fgValue, fgValue, fgValue, fgValue) : Scalar.All(fgValue);

        var mat = new Mat(120, 160, matType, background);
        Cv2.Circle(mat, new Point(40, 60), 15, foreground, -1);
        Cv2.Rectangle(mat, new Rect(90, 40, 30, 40), foreground, -1);
        return new ImageWrapper(mat);
    }
}
