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
public class ImageComposeOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeImageCompose()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ImageCompose, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_Horizontal_ShouldIncreaseWidth()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "Horizontal" },
            { "Padding", 5 },
            { "BackgroundColor", "#000000" }
        });

        using var image1 = CreateImage(new Scalar(255, 0, 0));
        using var image2 = CreateImage(new Scalar(0, 255, 0));
        var inputs = new Dictionary<string, object> { { "Image1", image1 }, { "Image2", image2 } };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(105, Convert.ToInt32(result.OutputData!["Width"]));
        Assert.Equal(50, Convert.ToInt32(result.OutputData["Height"]));
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "Overlay" } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_Vertical_ShouldIncreaseHeight()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "Vertical" },
            { "Padding", 6 },
            { "BackgroundColor", "#112233" }
        });

        using var image1 = CreateImage(new Scalar(255, 0, 0));
        using var image2 = CreateImage(new Scalar(0, 255, 0));
        var inputs = new Dictionary<string, object> { { "Image1", image1 }, { "Image2", image2 } };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(50, Convert.ToInt32(result.OutputData["Width"]));
        Assert.Equal(106, Convert.ToInt32(result.OutputData["Height"]));
        Assert.Equal(MatType.CV_8UC3, output.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_Grid_With3Images_ShouldProduce2x2Layout()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "Grid" },
            { "Padding", 4 },
            { "BackgroundColor", "#000000" }
        });

        using var image1 = new ImageWrapper(new Mat(30, 40, MatType.CV_8UC3, new Scalar(10, 20, 30)));
        using var image2 = new ImageWrapper(new Mat(20, 50, MatType.CV_8UC3, new Scalar(40, 50, 60)));
        using var image3 = new ImageWrapper(new Mat(35, 25, MatType.CV_8UC1, new Scalar(128)));
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 },
            { "Image3", image3 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(104, Convert.ToInt32(result.OutputData["Width"]));
        Assert.Equal(74, Convert.ToInt32(result.OutputData["Height"]));
        Assert.Equal(MatType.CV_8UC3, output.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_ChannelMerge_Same16UDepth_ShouldPreserve16UC3()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "ChannelMerge" },
            { "Padding", -50 },
            { "BackgroundColor", "invalid-color" }
        });

        using var image1 = new ImageWrapper(new Mat(12, 16, MatType.CV_16UC1, new Scalar(1000)));
        using var image2 = new ImageWrapper(new Mat(12, 16, MatType.CV_16UC1, new Scalar(2000)));
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var mat = output.GetMat();
        Assert.Equal(MatType.CV_16UC3, mat.Type());
        Assert.Equal(16, mat.Cols);
        Assert.Equal(12, mat.Rows);
        var pixel = mat.At<Vec3w>(0, 0);
        Assert.Equal(1000, pixel.Item0);
        Assert.Equal(2000, pixel.Item1);
        Assert.Equal(0, pixel.Item2);
    }

    [Fact]
    public async Task ExecuteAsync_ChannelMerge_MixedDepths_ShouldOutput8UC3()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "ChannelMerge" } });

        using var image1 = new ImageWrapper(new Mat(10, 10, MatType.CV_16UC1, new Scalar(32768)));
        using var image2 = new ImageWrapper(new Mat(10, 10, MatType.CV_8UC1, new Scalar(120)));
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, output.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_ChannelMerge_MismatchedDimensions_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "ChannelMerge" } });

        using var image1 = new ImageWrapper(new Mat(10, 10, MatType.CV_8UC1, Scalar.All(10)));
        using var image2 = new ImageWrapper(new Mat(12, 10, MatType.CV_8UC1, Scalar.All(20)));
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("identical dimensions", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInput_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "Horizontal" } });

        var nanMat = new Mat(8, 8, MatType.CV_32FC1, Scalar.All(0.5));
        nanMat.Set(0, 0, float.NaN);
        using var image1 = new ImageWrapper(nanMat);
        using var image2 = new ImageWrapper(new Mat(8, 8, MatType.CV_32FC1, Scalar.All(0.25)));
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedCv64F_ShouldFailContract()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "Horizontal" } });

        using var image1 = new ImageWrapper(new Mat(8, 8, MatType.CV_64FC1, Scalar.All(0.5)));
        using var image2 = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC1, Scalar.All(128)));
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitivePorts_ShouldNormalizeAndSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "Horizontal" },
            { "Padding", 2 }
        });

        using var image1 = CreateImage(new Scalar(255, 0, 0));
        using var image2 = CreateImage(new Scalar(0, 0, 255));
        var inputs = new Dictionary<string, object>
        {
            { "image1", image1 },
            { "IMAGE2", image2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(102, Convert.ToInt32(result.OutputData["Width"]));
        Assert.Equal(50, Convert.ToInt32(result.OutputData["Height"]));
    }

    [Fact]
    public async Task ExecuteAsync_Horizontal_16UAnd32FColorAndFlatConstant_ShouldPreserveColorAndNonZeroIntensity()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "Horizontal|水平拼接" },
            { "Padding", 0 }
        });

        // 16U 纯蓝彩色图与 32F 纯平非零图（0.5f），验证既不丢色也不把纯平图坍缩为全黑 0
        using var blue16 = new ImageWrapper(new Mat(16, 16, MatType.CV_16UC3, new Scalar(60000, 0, 0)));
        using var flat32 = new ImageWrapper(new Mat(16, 16, MatType.CV_32FC1, new Scalar(0.5f)));
        var inputs = new Dictionary<string, object> { { "Image1", blue16 }, { "Image2", flat32 } };

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var mat = output.GetMat();
        Assert.Equal(MatType.CV_8UC3, mat.Type());

        var leftPixel = mat.At<Vec3b>(8, 8);
        Assert.Equal(255, leftPixel.Item0);
        Assert.Equal(0, leftPixel.Item1);
        Assert.Equal(0, leftPixel.Item2);

        var rightPixel = mat.At<Vec3b>(8, 24);
        Assert.InRange(rightPixel.Item0, 127, 129);
        Assert.Equal(rightPixel.Item0, rightPixel.Item1);
        Assert.Equal(rightPixel.Item0, rightPixel.Item2);
    }

    [Fact]
    public async Task ExecuteAsync_ChannelMerge_MixedDepthsWithFlat16U_ShouldPreserveMidGrayNotCollapseToZero()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "ChannelMerge|多通道合并" } });

        using var flat16 = new ImageWrapper(new Mat(10, 10, MatType.CV_16UC1, new Scalar(32768)));
        using var byte8 = new ImageWrapper(new Mat(10, 10, MatType.CV_8UC1, new Scalar(120)));
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image1", flat16 }, { "Image2", byte8 } });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var px = output.GetMat().At<Vec3b>(5, 5);
        Assert.InRange(px.Item0, 127, 129);
        Assert.Equal(120, px.Item1);
        Assert.Equal(0, px.Item2);
    }

    [Fact]
    public void ValidateParameters_WithMalformedPipeMode_ShouldFailClosed()
    {
        var sut = CreateSut();
        Assert.False(sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { { "Mode", "Horizontal|" } })).IsValid);
    }

    private static ImageComposeOperator CreateSut()
    {
        return new ImageComposeOperator(Substitute.For<ILogger<ImageComposeOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageCompose", OperatorType.ImageCompose, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }

    private static ImageWrapper CreateImage(Scalar color)
    {
        var mat = new Mat(50, 50, MatType.CV_8UC3, color);
        return new ImageWrapper(mat);
    }
}
