// ColorConversionOperatorTests.cs
// ColorConversionOperatorTests测试
// 作者：蘅芜君

using System.Globalization;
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
    [InlineData("BGR2Lab", ColorConversionCodes.BGR2Lab, "BGR2Lab")]
    [InlineData("bgr2lab", ColorConversionCodes.BGR2Lab, "BGR2Lab")]
    [InlineData("BGR2LAB", ColorConversionCodes.BGR2Lab, "BGR2Lab")]
    [InlineData("  bGr2LaB  ", ColorConversionCodes.BGR2Lab, "BGR2Lab")]
    [InlineData("Lab2BGR", ColorConversionCodes.Lab2BGR, "Lab2BGR")]
    [InlineData("lab2bgr", ColorConversionCodes.Lab2BGR, "Lab2BGR")]
    [InlineData("LAB2BGR", ColorConversionCodes.Lab2BGR, "Lab2BGR")]
    [InlineData("BGRA2BGR", ColorConversionCodes.BGRA2BGR, "BGRA2BGR")]
    [InlineData("rgba2bgr", ColorConversionCodes.RGBA2BGR, "RGBA2BGR")]
    [InlineData("bgra2gray", ColorConversionCodes.BGRA2GRAY, "BGRA2GRAY")]
    [InlineData("rgba2gray", ColorConversionCodes.RGBA2GRAY, "RGBA2GRAY")]
    [InlineData("bgr2bgra", ColorConversionCodes.BGR2BGRA, "BGR2BGRA")]
    [InlineData("bgr2hsv", ColorConversionCodes.BGR2HSV, "BGR2HSV")]
    [InlineData("hsv2bgr", ColorConversionCodes.HSV2BGR, "HSV2BGR")]
    [InlineData("bgr2gray", ColorConversionCodes.BGR2GRAY, "BGR2GRAY")]
    [InlineData("gray2bgr", ColorConversionCodes.GRAY2BGR, "GRAY2BGR")]
    [InlineData("bgr2yuv", ColorConversionCodes.BGR2YUV, "BGR2YUV")]
    [InlineData("yuv2bgr", ColorConversionCodes.YUV2BGR, "YUV2BGR")]
    [InlineData("bgr2rgb", ColorConversionCodes.BGR2RGB, "BGR2RGB")]
    [InlineData("rgb2bgr", ColorConversionCodes.RGB2BGR, "RGB2BGR")]
    [InlineData("bgr2rgba", ColorConversionCodes.BGR2RGBA, "BGR2RGBA")]
    [InlineData("bgr2xyz", ColorConversionCodes.BGR2XYZ, "BGR2XYZ")]
    [InlineData("xyz2bgr", ColorConversionCodes.XYZ2BGR, "XYZ2BGR")]
    [InlineData("bgr2hls", ColorConversionCodes.BGR2HLS, "BGR2HLS")]
    [InlineData("hls2bgr", ColorConversionCodes.HLS2BGR, "HLS2BGR")]
    public void TryResolveConversionCode_AndValidateParameters_ShouldAcceptAllSupportedCases(
        string rawCode,
        ColorConversionCodes expectedCode,
        string expectedCanonical)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            var resolved = ColorConversionOperator.TryResolveConversionCode(rawCode, out var code, out var canonical);
            resolved.Should().BeTrue();
            code.Should().Be(expectedCode);
            canonical.Should().Be(expectedCanonical);

            var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("ConversionCode", rawCode, "enum"));
            _operator.ValidateParameters(op).IsValid.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("BGR2CMYK")]
    [InlineData("UNKNOWN")]
    public void TryResolveConversionCode_AndValidateParameters_WithInvalidCode_ShouldReject(string invalidCode)
    {
        ColorConversionOperator.TryResolveConversionCode(invalidCode, out _, out _).Should().BeFalse();

        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ConversionCode", invalidCode, "enum"));
        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(msg => msg.Contains("不支持的颜色转换代码"));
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

    [Theory]
    [InlineData("BGR2Lab")]
    [InlineData("bgr2lab")]
    [InlineData("BGR2LAB")]
    public async Task ExecuteAsync_WithBgr2LabVariants_ShouldProduceThreeChannelLabInsteadOfGray(string rawCode)
    {
        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ConversionCode", rawCode, "enum"));

        using var bgrMat = new Mat(16, 16, MatType.CV_8UC3, new Scalar(30, 140, 220));
        using var expectedLab = new Mat();
        Cv2.CvtColor(bgrMat, expectedLab, ColorConversionCodes.BGR2Lab);

        using var image = new ImageWrapper(bgrMat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Channels"].Should().Be(3);
        result.OutputData["ConversionCode"].Should().Be("BGR2Lab");

        using var outputWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var actualMat = outputWrapper.GetMat();
        actualMat.Channels().Should().Be(3);
        actualMat.At<Vec3b>(8, 8).Should().Be(expectedLab.At<Vec3b>(8, 8));
    }

    [Theory]
    [InlineData("Lab2BGR")]
    [InlineData("lab2bgr")]
    [InlineData("LAB2BGR")]
    public async Task ExecuteAsync_WithLab2BgrVariants_ShouldConvertBackToBgr(string rawCode)
    {
        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ConversionCode", rawCode, "enum"));

        using var bgrSource = new Mat(16, 16, MatType.CV_8UC3, new Scalar(45, 160, 210));
        using var labMat = new Mat();
        Cv2.CvtColor(bgrSource, labMat, ColorConversionCodes.BGR2Lab);
        using var expectedBgr = new Mat();
        Cv2.CvtColor(labMat, expectedBgr, ColorConversionCodes.Lab2BGR);

        using var labWrapper = new ImageWrapper(labMat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(labWrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Channels"].Should().Be(3);
        result.OutputData["ConversionCode"].Should().Be("Lab2BGR");

        using var outputWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var actualBgr = outputWrapper.GetMat();
        actualBgr.Channels().Should().Be(3);
        actualBgr.At<Vec3b>(8, 8).Should().Be(expectedBgr.At<Vec3b>(8, 8));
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
    public async Task ExecuteAsync_WithUnsupportedConversionCode_ShouldReturnFailureInsteadOfGrayFallback()
    {
        var op = new Operator("测试", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ConversionCode", "BGR2CMYK", "enum"));

        using var image = TestHelpers.CreateTestImage(32, 32, new Scalar(20, 120, 240));
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("不支持的颜色转换代码: BGR2CMYK");
    }
}
