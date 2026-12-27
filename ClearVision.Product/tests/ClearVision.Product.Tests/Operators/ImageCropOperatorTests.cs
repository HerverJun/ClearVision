// ImageCropOperatorTests.cs
// ImageCropOperator测试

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
public class ImageCropOperatorTests
{
    private readonly ImageCropOperator _operator;

    public ImageCropOperatorTests()
    {
        _operator = new ImageCropOperator(Substitute.For<ILogger<ImageCropOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeImageCrop()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageCrop);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.ImageCrop, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ImageCrop, 0, 0);
        using var image = TestHelpers.CreateTestImage(400, 400);
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.ImageCrop, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_8UC1_ShouldPreserveExactSubregionPixels()
    {
        var op = CreateCropOperator(x: 2, y: 3, width: 4, height: 2);
        var mat = new Mat(6, 8, MatType.CV_8UC1);
        for (var r = 0; r < mat.Rows; r++)
        {
            for (var c = 0; c < mat.Cols; c++)
            {
                mat.Set(r, c, (byte)(r * 10 + c));
            }
        }

        using var input = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = (ImageWrapper)result.OutputData!["Image"];
        var outMat = output.GetMat();
        outMat.Type().Should().Be(MatType.CV_8UC1);
        outMat.Cols.Should().Be(4);
        outMat.Rows.Should().Be(2);
        outMat.At<byte>(0, 0).Should().Be(32);
        outMat.At<byte>(1, 3).Should().Be(45);
    }

    [Fact]
    public async Task ExecuteAsync_16UC3_ShouldPreserveExactDepthAndChannels()
    {
        var op = CreateCropOperator(x: 1, y: 1, width: 2, height: 2);
        var mat = new Mat(4, 4, MatType.CV_16UC3, new Scalar(0, 0, 0));
        mat.Set(1, 1, new Vec3w(1000, 20000, 65000));
        mat.Set(2, 2, new Vec3w(1234, 5678, 9012));

        using var input = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = (ImageWrapper)result.OutputData!["Image"];
        var outMat = output.GetMat();
        outMat.Type().Should().Be(MatType.CV_16UC3);
        outMat.At<Vec3w>(0, 0).Should().Be(new Vec3w(1000, 20000, 65000));
        outMat.At<Vec3w>(1, 1).Should().Be(new Vec3w(1234, 5678, 9012));
    }

    [Fact]
    public async Task ExecuteAsync_32FC4_ShouldPreserveAlphaChannel()
    {
        var op = CreateCropOperator(x: 1, y: 2, width: 2, height: 1);
        var mat = new Mat(4, 4, MatType.CV_32FC4, new Scalar(0f, 0f, 0f, 0f));
        mat.Set(2, 1, new Vec4f(0.1f, 0.2f, 0.3f, 0.75f));
        mat.Set(2, 2, new Vec4f(0.4f, 0.5f, 0.6f, 0.25f));

        using var input = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = (ImageWrapper)result.OutputData!["Image"];
        var outMat = output.GetMat();
        outMat.Type().Should().Be(MatType.CV_32FC4);
        outMat.At<Vec4f>(0, 0).Item3.Should().BeApproximately(0.75f, 1e-6f);
        outMat.At<Vec4f>(0, 1).Item3.Should().BeApproximately(0.25f, 1e-6f);
    }

    [Fact]
    public async Task ExecuteAsync_WithXBeyondWidthAndIntMaxSize_ShouldClampSafely()
    {
        var opCorner = CreateCropOperator(x: 500, y: 300, width: 50, height: 50);
        using var inputCorner = TestHelpers.CreateGrayTestImage(10, 8, 77);
        var cornerResult = await _operator.ExecuteAsync(opCorner, TestHelpers.CreateImageInputs(inputCorner));
        cornerResult.IsSuccess.Should().BeTrue(cornerResult.ErrorMessage);
        cornerResult.OutputData!["WasClamped"].Should().Be(true);
        cornerResult.OutputData["ClampedWidth"].Should().Be(1);
        cornerResult.OutputData["ClampedHeight"].Should().Be(1);
        using var cornerOutput = (ImageWrapper)cornerResult.OutputData["Image"];
        cornerOutput.GetMat().Cols.Should().Be(1);
        cornerOutput.GetMat().Rows.Should().Be(1);

        var opOverflow = CreateCropOperator(x: 10, y: 5, width: int.MaxValue, height: int.MaxValue);
        using var inputOverflow = TestHelpers.CreateGrayTestImage(30, 20, 99);
        var overflowResult = await _operator.ExecuteAsync(opOverflow, TestHelpers.CreateImageInputs(inputOverflow));
        overflowResult.IsSuccess.Should().BeTrue(overflowResult.ErrorMessage);
        using var overflowOutput = (ImageWrapper)overflowResult.OutputData!["Image"];
        overflowOutput.GetMat().Cols.Should().Be(20);
        overflowOutput.GetMat().Rows.Should().Be(15);
    }

    [Fact]
    public async Task ExecuteAsync_32FWithNaN_ShouldFailClosed()
    {
        var op = CreateCropOperator(x: 0, y: 0, width: 2, height: 2);
        var mat = new Mat(4, 4, MatType.CV_32FC1, new Scalar(1.0f));
        mat.Set(2, 2, float.NaN);

        using var input = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_UnsupportedDepthOrChannels_ShouldBeRejectedByContract()
    {
        var op8s = CreateCropOperator(x: 0, y: 0, width: 2, height: 2);
        using var input8s = new ImageWrapper(new Mat(4, 4, MatType.CV_8SC1, new Scalar(1)));
        var res8s = await _operator.ExecuteAsync(op8s, TestHelpers.CreateImageInputs(input8s));
        res8s.IsSuccess.Should().BeFalse();
        res8s.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        var opC2 = CreateCropOperator(x: 0, y: 0, width: 2, height: 2);
        using var inputC2 = new ImageWrapper(new Mat(4, 4, MatType.CV_8UC2, new Scalar(1, 2)));
        var resC2 = await _operator.ExecuteAsync(opC2, TestHelpers.CreateImageInputs(inputC2));
        resC2.IsSuccess.Should().BeFalse();
        resC2.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseImagePort_ShouldNormalizeAndSucceed()
    {
        var op = CreateCropOperator(x: 0, y: 0, width: 4, height: 4);
        using var input = TestHelpers.CreateGrayTestImage(10, 10, 123);
        var inputs = TestHelpers.CreateImageInputs(input, key: "image");
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = (ImageWrapper)result.OutputData!["Image"];
        output.GetMat().Cols.Should().Be(4);
        output.GetMat().Rows.Should().Be(4);
    }

    private static Operator CreateCropOperator(int x, int y, int width, int height)
    {
        var op = new Operator("测试", OperatorType.ImageCrop, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("X", x, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Y", y, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Width", width, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Height", height, "int"));
        return op;
    }
}
