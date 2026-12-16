// ColorConversionOperatorTests.cs
// ColorConversionOperatorTests测试
// 作者：蘅芜君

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
public class ColorConversionOperatorTests
{
    private readonly ColorConversionOperator _operator;

    public ColorConversionOperatorTests()
    {
        _operator = new ColorConversionOperator(Substitute.For<ILogger<ColorConversionOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeColorConversion()
    {
        _operator.OperatorType.Should().Be(OperatorType.ColorConversion);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("BGRA2BGR", 4, 3)]
    [InlineData("RGBA2BGR", 4, 3)]
    [InlineData("BGRA2GRAY", 4, 1)]
    [InlineData("RGBA2GRAY", 4, 1)]
    [InlineData("BGR2BGRA", 3, 4)]
    [InlineData("bgr2lab", 3, 3)]
    [InlineData("Lab2BGR", 3, 3)]
    [InlineData("LAB2BGR", 3, 3)]
    public async Task ExecuteAsync_FourChannelAndCaseInsensitiveConversions_ShouldProduceExpectedChannelCount(
        string conversionCode,
        int sourceChannels,
        int expectedOutputChannels)
    {
        var op = new Operator("颜色转换", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", conversionCode));

        var srcType = sourceChannels == 4 ? MatType.CV_8UC4 : MatType.CV_8UC3;
        using var srcMat = new Mat(16, 16, srcType, new Scalar(20, 80, 200, 128));
        using var wrapper = new ImageWrapper(srcMat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.GetMat().Channels().Should().Be(expectedOutputChannels);
        result.OutputData["Channels"].Should().Be(expectedOutputChannels);
    }

    [Fact]
    public async Task ExecuteAsync_WithMismatchedSourceChannelCount_ShouldReturnClearFailureInsteadOfThrowing()
    {
        var op = new Operator("通道失配", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "BGRA2BGR"));

        using var bgrMat = new Mat(12, 12, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var wrapper = new ImageWrapper(bgrMat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("4");
        result.ErrorMessage.Should().Contain("3");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnknownConversionCode_ShouldReturnExplicitFailureWithoutSilentFallback()
    {
        var op = new Operator("未知转换码", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "UNKNOWN2FOO"));

        using var image = TestHelpers.CreateTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("UNKNOWN2FOO");
    }
}
