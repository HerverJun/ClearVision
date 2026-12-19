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
public class ImageStitchingOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeImageStitching()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ImageStitching, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_ManualMode_ShouldReturnMergedImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 25.0 },
            { "BlendMode", "Linear" }
        });

        using var img1 = CreateImage1();
        using var img2 = CreateImage2();
        var inputs = new Dictionary<string, object>
        {
            { "Image1", img1 },
            { "Image2", img2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(Convert.ToDouble(result.OutputData!["OverlapRatio"]) > 0);
        Assert.True(Convert.ToInt32(result.OutputData["Width"]) > 120);
        Assert.Equal("FeatherDistanceBlend", result.OutputData["BlendImplementation"]);
    }

    [Fact]
    public async Task ExecuteAsync_MultiBandMode_ShouldUseDifferentBlendImplementationThanLinear()
    {
        var sut = CreateSut();
        using var linearImg1 = CreateTexturedExposureImage(leftImage: true);
        using var linearImg2 = CreateTexturedExposureImage(leftImage: false);
        var linearInputs = new Dictionary<string, object>
        {
            { "Image1", linearImg1 },
            { "Image2", linearImg2 }
        };

        var linear = await sut.ExecuteAsync(CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 50.0 },
            { "BlendMode", "Linear" }
        }), linearInputs);

        using var multiBandImg1 = CreateTexturedExposureImage(leftImage: true);
        using var multiBandImg2 = CreateTexturedExposureImage(leftImage: false);
        var multiBandInputs = new Dictionary<string, object>
        {
            { "Image1", multiBandImg1 },
            { "Image2", multiBandImg2 }
        };

        var multiBand = await sut.ExecuteAsync(CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 50.0 },
            { "BlendMode", "MultiBand" }
        }), multiBandInputs);

        Assert.True(linear.IsSuccess);
        Assert.True(multiBand.IsSuccess);
        Assert.Equal("FeatherDistanceBlend", linear.OutputData!["BlendImplementation"]);
        Assert.Equal("LaplacianPyramidMultiBand", multiBand.OutputData!["BlendImplementation"]);

        var linearImage = Assert.IsType<ImageWrapper>(linear.OutputData["Image"]);
        var multiBandImage = Assert.IsType<ImageWrapper>(multiBand.OutputData["Image"]);
        using var diff = new Mat();
        Cv2.Absdiff(linearImage.GetMat(), multiBandImage.GetMat(), diff);
        var meanDiff = Cv2.Mean(diff);
        var totalMeanDiff = meanDiff.Val0 + meanDiff.Val1 + meanDiff.Val2;
        Assert.True(totalMeanDiff > 0.1, $"Expected MultiBand output to differ from Linear/Feather output, got mean diff {totalMeanDiff:F4}.");
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "HomographyOnly" } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    private static ImageStitchingOperator CreateSut()
    {
        return new ImageStitchingOperator(Substitute.For<ILogger<ImageStitchingOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageStitching", OperatorType.ImageStitching, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }

    private static ImageWrapper CreateImage1()
    {
        var mat = new Mat(80, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 60, 30), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateImage2()
    {
        var mat = new Mat(80, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(10, 20, 60, 30), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTexturedExposureImage(bool leftImage)
    {
        var mat = new Mat(96, 96, MatType.CV_8UC3, Scalar.Black);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var checker = ((x / 6) + (y / 6)) % 2 == 0 ? 70 : 0;
                var ramp = leftImage ? x : 95 - x;
                var exposure = leftImage ? 80 : 130;
                var value = (byte)Math.Clamp(exposure + checker + ramp, 0, 255);
                mat.Set(y, x, new Vec3b(value, (byte)Math.Clamp(value * 0.8, 0, 255), (byte)Math.Clamp(value * 0.6, 0, 255)));
            }
        }

        return new ImageWrapper(mat);
    }

    [Theory]
    [InlineData("Linear")]
    [InlineData("MultiBand")]
    public async Task ExecuteAsync_With16UAnd32FInputs_ShouldPreserveBitDepthAndSucceed(string blendMode)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 25.0 },
            { "BlendMode", blendMode }
        });

        using (var img1 = new ImageWrapper(new Mat(48, 64, MatType.CV_16UC3, new Scalar(12000, 18000, 24000))))
        using (var img2 = new ImageWrapper(new Mat(48, 64, MatType.CV_16UC3, new Scalar(16000, 22000, 28000))))
        {
            var result16 = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                { "Image1", img1 },
                { "Image2", img2 }
            });
            Assert.True(result16.IsSuccess, result16.ErrorMessage);
            using var stitched16 = Assert.IsType<ImageWrapper>(result16.OutputData!["Image"]);
            Assert.Equal(MatType.CV_16UC3, stitched16.GetMat().Type());
        }

        using (var img1 = new ImageWrapper(new Mat(48, 64, MatType.CV_32FC1, new Scalar(0.3))))
        using (var img2 = new ImageWrapper(new Mat(48, 64, MatType.CV_32FC1, new Scalar(0.6))))
        {
            var result32 = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                { "Image1", img1 },
                { "Image2", img2 }
            });
            Assert.True(result32.IsSuccess, result32.ErrorMessage);
            using var stitched32 = Assert.IsType<ImageWrapper>(result32.OutputData!["Image"]);
            Assert.Equal(MatType.CV_32FC1, stitched32.GetMat().Type());
        }
    }

    [Fact]
    public async Task ExecuteAsync_With32FNonFiniteInput_ShouldFailWithNonFiniteCode()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 20.0 },
            { "BlendMode", "Linear" }
        });

        var nanMat = new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5));
        nanMat.Set(5, 5, float.NaN);
        using var img1 = new ImageWrapper(nanMat);
        using var img2 = new ImageWrapper(new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5)));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Image1", img1 },
            { "Image2", img2 }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains(ImageStitchingCore.FailureCodeNonFiniteInput, result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WithTinyImagesInMultiBandMode_ShouldAdaptPyramidLevelsWithoutThrowing()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 50.0 },
            { "BlendMode", "MultiBand" }
        });

        using var img1 = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC3, new Scalar(80, 120, 160)));
        using var img2 = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC3, new Scalar(120, 160, 200)));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Image1", img1 },
            { "Image2", img2 }
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var stitched = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, stitched.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithNonCanonicalLowercaseKeys_ShouldNormalizeAndSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 20.0 },
            { "BlendMode", "Linear" }
        });

        using var img1 = CreateImage1();
        using var img2 = CreateImage2();
        var inputs = new Dictionary<string, object>
        {
            { "image1", img1 },
            { "IMAGE2", img2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(inputs.ContainsKey("Image1"));
        Assert.True(inputs.ContainsKey("Image2"));
        Assert.False(inputs.ContainsKey("image1"));
        Assert.False(inputs.ContainsKey("IMAGE2"));
    }

    [Fact]
    public async Task ExecuteAsync_WithPreCancelledToken_ShouldThrowOperationCanceledException()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 25.0 },
            { "BlendMode", "MultiBand" }
        });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var img1 = CreateImage1();
        using var img2 = CreateImage2();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                { "Image1", img1 },
                { "Image2", img2 }
            }, cts.Token));
    }
}
