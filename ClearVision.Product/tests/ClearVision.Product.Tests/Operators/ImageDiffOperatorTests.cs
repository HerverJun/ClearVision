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

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageDiffOperatorTests
{
    private readonly ImageDiffOperator _operator =
        new(Substitute.For<ILogger<ImageDiffOperator>>());

    [Fact]
    public void OperatorType_ShouldBeImageDiff()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageDiff);
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentImages_ShouldReturnFullDiffRate()
    {
        using var baseImage = CreateGrayImage(3, 3, 0);
        using var compareImage = CreateGrayImage(3, 3, 255);
        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = baseImage,
            ["CompareImage"] = compareImage
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("DiffRate");
        Convert.ToDouble(result.OutputData!["DiffRate"]).Should().Be(1.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithIdenticalImages_ShouldReturnZeroDiffRate()
    {
        using var baseImage = CreateGrayImage(3, 3, 128);
        using var compareImage = CreateGrayImage(3, 3, 128);
        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = baseImage,
            ["CompareImage"] = compareImage
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["DiffRate"]).Should().Be(0.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMismatchedSizes_ShouldReturnFailure()
    {
        using var baseImage = CreateGrayImage(3, 3, 0);
        using var compareImage = CreateGrayImage(4, 4, 255);
        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = baseImage,
            ["CompareImage"] = compareImage
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithBlueChannel1GrayStep_ShouldDetectNonZeroDiffRate()
    {
        using var matA = new Mat(2, 2, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var matB = matA.Clone();
        matB.Set(0, 1, new Vec3b(11, 20, 30));

        using var baseImage = new ImageWrapper(matA.Clone());
        using var compareImage = new ImageWrapper(matB.Clone());

        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = baseImage,
            ["CompareImage"] = compareImage
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["DiffRate"]).Should().BeApproximately(0.25, 1e-12);
        DisposeOutputImages(result);
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraAlphaOnlyDifference_ShouldDetectNonZeroDiffRate()
    {
        using var matA = new Mat(2, 2, MatType.CV_8UC4, new Scalar(40, 50, 60, 255));
        using var matB = matA.Clone();
        matB.Set(1, 0, new Vec4b(40, 50, 60, 250));

        using var baseImage = new ImageWrapper(matA.Clone());
        using var compareImage = new ImageWrapper(matB.Clone());

        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = baseImage,
            ["CompareImage"] = compareImage
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["DiffRate"]).Should().BeApproximately(0.25, 1e-12);
        DisposeOutputImages(result);
    }

    [Fact]
    public async Task ExecuteAsync_With16UC3And32FC1SubGrayDiff_ShouldPreserveDepthAndDetectDiff()
    {
        using var mat16A = new Mat(2, 2, MatType.CV_16UC3, new Scalar(1000, 2000, 3000));
        using var mat16B = mat16A.Clone();
        mat16B.Set(0, 0, new Vec3w(1001, 2000, 3000));

        using var wrap16A = new ImageWrapper(mat16A.Clone());
        using var wrap16B = new ImageWrapper(mat16B.Clone());
        var res16 = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = wrap16A,
            ["CompareImage"] = wrap16B
        });
        res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
        Convert.ToDouble(res16.OutputData!["DiffRate"]).Should().BeApproximately(0.25, 1e-12);
        res16.OutputData["DiffImage"].Should().BeOfType<ImageWrapper>().Subject.GetMat().Type().Should().Be(MatType.CV_16UC3);
        DisposeOutputImages(res16);

        using var mat32A = new Mat(2, 2, MatType.CV_32FC1, new Scalar(0.5f));
        using var mat32B = mat32A.Clone();
        mat32B.Set(1, 1, 0.5f + 1e-4f);

        using var wrap32A = new ImageWrapper(mat32A.Clone());
        using var wrap32B = new ImageWrapper(mat32B.Clone());
        var res32 = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = wrap32A,
            ["CompareImage"] = wrap32B
        });
        res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
        Convert.ToDouble(res32.OutputData!["DiffRate"]).Should().BeApproximately(0.25, 1e-12);
        res32.OutputData["DiffImage"].Should().BeOfType<ImageWrapper>().Subject.GetMat().Type().Should().Be(MatType.CV_32FC1);
        DisposeOutputImages(res32);
    }

    [Fact]
    public async Task ExecuteAsync_WithDepthOrChannelMismatch_ShouldFailClosed()
    {
        using var gray8 = CreateGrayImage(4, 4, 10);
        using var bgr8 = new ImageWrapper(new Mat(4, 4, MatType.CV_8UC3, new Scalar(10, 10, 10)));
        var chRes = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = gray8,
            ["CompareImage"] = bgr8
        });
        chRes.IsSuccess.Should().BeFalse();
        chRes.ErrorMessage.Should().Contain(ImageDiffCore.FailureCodeFormatMismatch);

        using var bgr8b = new ImageWrapper(new Mat(4, 4, MatType.CV_8UC3, new Scalar(10, 10, 10)));
        using var bgr16 = new ImageWrapper(new Mat(4, 4, MatType.CV_16UC3, new Scalar(10, 10, 10)));
        var depthRes = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = bgr8b,
            ["CompareImage"] = bgr16
        });
        depthRes.IsSuccess.Should().BeFalse();
        depthRes.ErrorMessage.Should().Contain(ImageDiffCore.FailureCodeFormatMismatch);
    }

    [Fact]
    public async Task ExecuteAsync_WithFloatNaNInputAndOverflowOutput_ShouldFailClosed()
    {
        using var nanMat = new Mat(2, 2, MatType.CV_32FC1, new Scalar(0.0f));
        nanMat.Set(0, 0, float.NaN);
        using var okMat = new Mat(2, 2, MatType.CV_32FC1, new Scalar(0.0f));

        using var nanWrap = new ImageWrapper(nanMat.Clone());
        using var okWrap = new ImageWrapper(okMat.Clone());
        var nanRes = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = nanWrap,
            ["CompareImage"] = okWrap
        });
        nanRes.IsSuccess.Should().BeFalse();
        nanRes.ErrorMessage.Should().Contain(ImageDiffCore.FailureCodeNonFiniteInput);

        using var negHuge = new ImageWrapper(new Mat(2, 2, MatType.CV_32FC1, new Scalar(-3.0e38f)));
        using var posHuge = new ImageWrapper(new Mat(2, 2, MatType.CV_32FC1, new Scalar(3.0e38f)));
        var overflowRes = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = negHuge,
            ["CompareImage"] = posHuge
        });
        overflowRes.IsSuccess.Should().BeFalse();
        overflowRes.ErrorMessage.Should().Contain(ImageDiffCore.FailureCodeNonFiniteOutput);
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitivePorts_ShouldNormalizeAndSucceed()
    {
        using var baseImage = CreateGrayImage(3, 3, 100);
        using var compareImage = CreateGrayImage(3, 3, 100);

        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["baseimage"] = baseImage,
            ["COMPAREIMAGE"] = compareImage
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["DiffRate"]).Should().Be(0.0);
        DisposeOutputImages(result);
    }

    [Fact]
    public async Task ExecuteAsync_OutputImageAndDiffImage_ShouldBeDistinctSharedViewsWithIndependentLifetime()
    {
        using var baseImage = CreateGrayImage(8, 8, 10);
        using var compareImage = CreateGrayImage(8, 8, 30);

        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["BaseImage"] = baseImage,
            ["CompareImage"] = compareImage
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var imageWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var diffWrapper = result.OutputData["DiffImage"].Should().BeOfType<ImageWrapper>().Subject;

        ReferenceEquals(imageWrapper, diffWrapper).Should().BeFalse();
        imageWrapper.Dispose();
        diffWrapper.GetMat().At<byte>(0, 0).Should().Be(20);
        diffWrapper.Dispose();
    }

    private static void DisposeOutputImages(OperatorExecutionOutput result)
    {
        if (result.OutputData is null)
        {
            return;
        }

        if (result.OutputData.TryGetValue("DiffImage", out var diffImg) && diffImg is ImageWrapper diffWrapper)
        {
            diffWrapper.Dispose();
        }

        if (result.OutputData.TryGetValue("Image", out var img) && img is ImageWrapper imgWrapper)
        {
            imgWrapper.Dispose();
        }
    }

    private static Operator CreateOperator()
    {
        return new Operator("ImageDiff", OperatorType.ImageDiff, 0, 0);
    }

    private static ImageWrapper CreateGrayImage(int width, int height, byte value)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1, new Scalar(value));
        return new ImageWrapper(mat);
    }
}
