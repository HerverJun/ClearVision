// ImageResizeOperatorTests.cs
// ImageResizeOperator测试
// 作者：蘅芜君

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageResizeOperatorTests
{
    private readonly ImageResizeOperator _operator;

    public ImageResizeOperatorTests()
    {
        _operator = new ImageResizeOperator(Substitute.For<ILogger<ImageResizeOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeImageResize()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageResize);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.ImageResize, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ImageResize, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.ImageResize, 0, 0);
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
    public async Task ExecuteAsync_WithAdmittedDepthAndChannels_ShouldPreserveType(string matTypeName)
    {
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
        using var src = new OpenCvSharp.Mat(16, 20, matType, OpenCvSharp.Scalar.All(10));
        var op = CreateResizeOperator(("Width", 10), ("Height", 8));
        using var srcWrapper = new ImageWrapper(src.Clone());
        var inputs = TestHelpers.CreateImageInputs(srcWrapper);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var wrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var dst = wrapper.GetMat();
        dst.Type().Should().Be(matType);
        dst.Width.Should().Be(10);
        dst.Height.Should().Be(8);
    }

    [Theory]
    [InlineData("Nearest")]
    [InlineData("Linear")]
    [InlineData("Cubic")]
    [InlineData("Area")]
    [InlineData("Lanczos4")]
    public async Task ExecuteAsync_WithAllInterpolationsAndUseScale_ShouldSucceed(string interpolation)
    {
        using var src = new OpenCvSharp.Mat(20, 30, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(10, 20, 30));
        var op = CreateResizeOperator(
            ("UseScale", true),
            ("ScaleFactor", 0.5),
            ("Interpolation", interpolation),
            ("Width", -123)); // ignored when UseScale is true
        using var srcWrapper = new ImageWrapper(src.Clone());
        var inputs = TestHelpers.CreateImageInputs(srcWrapper);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var wrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var dst = wrapper.GetMat();
        dst.Width.Should().Be(15);
        dst.Height.Should().Be(10);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32OrFloat64Input_ShouldFailClosed()
    {
        using var f32 = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_32FC1, OpenCvSharp.Scalar.All(1.0));
        f32.Set(2, 2, float.NaN);
        var op = CreateResizeOperator(("Width", 4), ("Height", 4));

        using var f32Wrapper = new ImageWrapper(f32.Clone());
        var r32 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(f32Wrapper));
        r32.IsSuccess.Should().BeFalse();
        r32.ErrorMessage.Should().Contain(ImageResizeCore.NonFiniteInputFailureCode);

        using var f64 = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.Scalar.All(1.0));
        f64.Set(3, 3, double.PositiveInfinity);

        using var f64Wrapper = new ImageWrapper(f64.Clone());
        var r64 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(f64Wrapper));
        r64.IsSuccess.Should().BeFalse();
        r64.ErrorMessage.Should().Contain(ImageResizeCore.NonFiniteInputFailureCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithFloat32CubicOvershootToInfinity_ShouldFailClosed()
    {
        using var src = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_32FC1, OpenCvSharp.Scalar.All(-float.MaxValue * 0.5f));
        for (var r = 0; r < src.Rows; r++)
        {
            for (var c = 3; c < src.Cols; c++)
            {
                src.Set(r, c, float.MaxValue * 0.9f);
            }
        }

        var op = CreateResizeOperator(
            ("UseScale", true),
            ("ScaleFactor", 3.0),
            ("Interpolation", "Cubic"));

        using var srcWrapper = new ImageWrapper(src.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(srcWrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(ImageResizeCore.NonFiniteOutputFailureCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImageKey_ShouldNormalizeInPlaceWithoutLeak()
    {
        using var src = new OpenCvSharp.Mat(12, 16, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(128));
        var op = CreateResizeOperator(("Width", 8), ("Height", 6));
        using var wrapper = new ImageWrapper(src.Clone());
        var inputs = new Dictionary<string, object> { ["image"] = wrapper };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        inputs.Should().ContainKey("Image").And.NotContainKey("image");
        inputs["Image"].Should().BeSameAs(wrapper);
        using var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputWrapper.GetMat().Width.Should().Be(8);
        outputWrapper.GetMat().Height.Should().Be(6);
    }

    private static Operator CreateResizeOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("测试", OperatorType.ImageResize, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
