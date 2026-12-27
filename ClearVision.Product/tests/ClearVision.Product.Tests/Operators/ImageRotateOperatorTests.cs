// ImageRotateOperatorTests.cs
// ImageRotateOperator测试

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageRotateOperatorTests
{
    private readonly ImageRotateOperator _operator;

    public ImageRotateOperatorTests()
    {
        _operator = new ImageRotateOperator(Substitute.For<ILogger<ImageRotateOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeImageRotate()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageRotate);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.ImageRotate, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ImageRotate, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.ImageRotate, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_8UC3")]
    [InlineData("CV_8UC4")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16UC3")]
    [InlineData("CV_16UC4")]
    [InlineData("CV_16SC1")]
    [InlineData("CV_16SC3")]
    [InlineData("CV_16SC4")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_32FC3")]
    [InlineData("CV_32FC4")]
    [InlineData("CV_64FC1")]
    [InlineData("CV_64FC3")]
    [InlineData("CV_64FC4")]
    public async Task ExecuteAsync_WithAdmittedDepthAndChannel_ShouldPreserveTypeAndExact90DegSize(string matTypeName)
    {
        var op = new Operator("测试90度保位深", OperatorType.ImageRotate, 0, 0);
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Angle", "旋转角度", string.Empty, "double", 90.0));
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "AutoResize", "自动调整尺寸", string.Empty, "bool", true));

        var matType = matTypeName switch
        {
            "CV_8UC1" => OpenCvSharp.MatType.CV_8UC1,
            "CV_8UC3" => OpenCvSharp.MatType.CV_8UC3,
            "CV_8UC4" => OpenCvSharp.MatType.CV_8UC4,
            "CV_16UC1" => OpenCvSharp.MatType.CV_16UC1,
            "CV_16UC3" => OpenCvSharp.MatType.CV_16UC3,
            "CV_16UC4" => OpenCvSharp.MatType.CV_16UC4,
            "CV_16SC1" => OpenCvSharp.MatType.CV_16SC1,
            "CV_16SC3" => OpenCvSharp.MatType.CV_16SC3,
            "CV_16SC4" => OpenCvSharp.MatType.CV_16SC4,
            "CV_32FC1" => OpenCvSharp.MatType.CV_32FC1,
            "CV_32FC3" => OpenCvSharp.MatType.CV_32FC3,
            "CV_32FC4" => OpenCvSharp.MatType.CV_32FC4,
            "CV_64FC1" => OpenCvSharp.MatType.CV_64FC1,
            "CV_64FC3" => OpenCvSharp.MatType.CV_64FC3,
            "CV_64FC4" => OpenCvSharp.MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName), matTypeName, null)
        };
        using var src = new OpenCvSharp.Mat(60, 100, matType, OpenCvSharp.Scalar.All(10));
        using var wrapper = new ImageWrapper(src);
        var inputs = new Dictionary<string, object> { ["Image"] = wrapper };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Image");
        using var outWrapper = (ImageWrapper)result.OutputData!["Image"];
        var dst = outWrapper.GetMat();
        dst.Type().Should().Be(matType);
        dst.Width.Should().Be(60);
        dst.Height.Should().Be(100);
    }

    [Fact]
    public async Task ExecuteAsync_WithAutoResizeFalse_ShouldKeepOriginalDimensions()
    {
        var op = new Operator("测试关闭自适应", OperatorType.ImageRotate, 0, 0);
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Angle", "旋转角度", string.Empty, "double", 90.0));
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "AutoResize", "自动调整尺寸", string.Empty, "bool", false));

        using var src = new OpenCvSharp.Mat(60, 100, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(128));
        using var wrapper = new ImageWrapper(src);
        var inputs = new Dictionary<string, object> { ["Image"] = wrapper };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outWrapper = (ImageWrapper)result.OutputData!["Image"];
        var dst = outWrapper.GetMat();
        dst.Width.Should().Be(100);
        dst.Height.Should().Be(60);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32Input_ShouldFail()
    {
        var op = new Operator("测试NaN拦截32F", OperatorType.ImageRotate, 0, 0);
        using var src = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_32FC1, OpenCvSharp.Scalar.All(1.0));
        src.Set(4, 4, float.NaN);
        using var wrapper = new ImageWrapper(src);
        var inputs = new Dictionary<string, object> { ["Image"] = wrapper };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("NONFINITE");
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat64Input_ShouldFail()
    {
        var op = new Operator("测试Inf拦截64F", OperatorType.ImageRotate, 0, 0);
        using var src = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.Scalar.All(1.0));
        src.Set(2, 2, double.PositiveInfinity);
        using var wrapper = new ImageWrapper(src);
        var inputs = new Dictionary<string, object> { ["Image"] = wrapper };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("NONFINITE");
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImagePortKey_ShouldNormalizeInPlaceAndSucceed()
    {
        var op = new Operator("测试小写键规范化", OperatorType.ImageRotate, 0, 0);
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Angle", "旋转角度", string.Empty, "double", 180.0));

        using var src = new OpenCvSharp.Mat(40, 80, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(200));
        using var wrapper = new ImageWrapper(src);
        var inputs = new Dictionary<string, object> { ["image"] = wrapper };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
        using var outWrapper = (ImageWrapper)result.OutputData!["Image"];
        var dst = outWrapper.GetMat();
        dst.Width.Should().Be(80);
        dst.Height.Should().Be(40);
    }

    [Theory]
    [InlineData(90.0, 40, 80)]
    [InlineData(-90.0, 40, 80)]
    [InlineData(180.0, 80, 40)]
    public async Task ExecuteAsync_RightAngleRotationsOnUniformBrightImage_ShouldHaveZeroBlackBorderArtifact(
        double angle, int expectedW, int expectedH)
    {
        var op = new Operator("测试直角旋转零黑边", OperatorType.ImageRotate, 0, 0);
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Angle", "旋转角度", string.Empty, "double", angle));
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "AutoResize", "自动调整", string.Empty, "bool", true));

        using var src = new OpenCvSharp.Mat(40, 80, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(220));
        using var wrapper = new ImageWrapper(src);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outWrapper = (ImageWrapper)result.OutputData!["Image"];
        var dst = outWrapper.GetMat();
        dst.Width.Should().Be(expectedW);
        dst.Height.Should().Be(expectedH);
        OpenCvSharp.Cv2.MinMaxLoc(dst, out double minVal, out double maxVal);
        minVal.Should().Be(220.0);
        maxVal.Should().Be(220.0);
    }
}
