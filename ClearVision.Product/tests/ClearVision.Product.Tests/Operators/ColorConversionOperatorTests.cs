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

    [Fact]
    public async Task ExecuteAsync_WithOptionPipeSyntax_ShouldSucceed_AndRejectInvalidNumericOrSourceChannels()
    {
        var pipeOp = new Operator("选项管道", OperatorType.ColorConversion, 0, 0);
        pipeOp.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "BGR2Lab|BGR转Lab"));

        using var bgrMat = new Mat(8, 8, MatType.CV_8UC3, new Scalar(40, 120, 200));
        using var pipeWrapper = new ImageWrapper(bgrMat.Clone());
        var pipeResult = await _operator.ExecuteAsync(pipeOp, TestHelpers.CreateImageInputs(pipeWrapper));

        pipeResult.IsSuccess.Should().BeTrue(pipeResult.ErrorMessage);
        pipeResult.OutputData!["ConversionCode"].Should().Be("BGR2Lab");
        pipeResult.OutputData["Channels"].Should().Be(3);
        using var pipeOut = pipeResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        pipeOut.GetMat().Type().Should().Be(MatType.CV_8UC3);

        var numericCodeOp = new Operator("数字转换码", OperatorType.ColorConversion, 0, 0);
        numericCodeOp.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", 6));
        using var numWrapper = new ImageWrapper(bgrMat.Clone());
        var numericResult = await _operator.ExecuteAsync(numericCodeOp, TestHelpers.CreateImageInputs(numWrapper));
        numericResult.IsSuccess.Should().BeFalse();
        numericResult.ErrorMessage.Should().Contain("不支持的颜色转换代码");

        var badChannelsOp = new Operator("非法源通道", OperatorType.ColorConversion, 0, 0);
        badChannelsOp.AddParameter(new Parameter(Guid.NewGuid(), "SourceChannels", "SourceChannels", string.Empty, "int", 2));
        using var chWrapper = new ImageWrapper(bgrMat.Clone());
        var badChannelsResult = await _operator.ExecuteAsync(badChannelsOp, TestHelpers.CreateImageInputs(chWrapper));
        badChannelsResult.IsSuccess.Should().BeFalse();
        badChannelsResult.ErrorMessage.Should().Contain("源通道数必须是1、3或4");
    }

    [Fact]
    public async Task ExecuteAsync_WithCv16ULinearAndChannelConversions_ShouldPreserveFull16BitPrecision()
    {
        using var src16A = new Mat(8, 8, MatType.CV_16UC3, new Scalar(10000, 30000, 50000));
        using var src16B = new Mat(8, 8, MatType.CV_16UC3, new Scalar(10000, 30016, 50000));

        var grayOp = new Operator("16U灰度", OperatorType.ColorConversion, 0, 0);
        grayOp.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "BGR2GRAY"));

        using var wrapA = new ImageWrapper(src16A.Clone());
        using var wrapB = new ImageWrapper(src16B.Clone());
        var resA = await _operator.ExecuteAsync(grayOp, TestHelpers.CreateImageInputs(wrapA));
        var resB = await _operator.ExecuteAsync(grayOp, TestHelpers.CreateImageInputs(wrapB));

        resA.IsSuccess.Should().BeTrue(resA.ErrorMessage);
        resB.IsSuccess.Should().BeTrue(resB.ErrorMessage);
        resA.OutputData!["InputBitDepth"].Should().Be("CV_16U");
        resA.OutputData["Channels"].Should().Be(1);

        using var outA = resA.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var outB = resB.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outA.GetMat().Type().Should().Be(MatType.CV_16UC1);
        outB.GetMat().At<ushort>(4, 4).Should().BeGreaterThan(outA.GetMat().At<ushort>(4, 4));

        string[] linear16UCodes = ["BGR2BGRA", "BGR2RGBA", "BGR2RGB", "BGR2YUV", "BGR2XYZ"];
        foreach (var code in linear16UCodes)
        {
            var op = new Operator($"16U_{code}", OperatorType.ColorConversion, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", code));
            using var wrap = new ImageWrapper(src16A.Clone());
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap));
            res.IsSuccess.Should().BeTrue($"{code} should support CV_16U: {res.ErrorMessage}");
            using var outImg = res.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImg.GetMat().Depth().Should().Be(MatType.CV_16U);
        }
    }

    [Theory]
    [InlineData("BGR2HSV")]
    [InlineData("HSV2BGR")]
    [InlineData("BGR2Lab")]
    [InlineData("Lab2BGR")]
    [InlineData("BGR2HLS")]
    [InlineData("HLS2BGR")]
    public async Task ExecuteAsync_WithCv16UNonlinearPerceptualSpaces_ShouldFailClosedWithoutOpenCvCrash(string conversionCode)
    {
        var op = new Operator("16U非线性拦截", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", conversionCode));

        using var src16 = new Mat(8, 8, MatType.CV_16UC3, new Scalar(12000, 28000, 46000));
        using var wrapper = new ImageWrapper(src16.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(ColorConversionCore.FailureCodeModeDepthUnsupported);
    }

    [Fact]
    public async Task ExecuteAsync_WithCv32FFiniteAndNonFiniteInputs_ShouldRoundTripFiniteAndRejectNaNOrInfinity()
    {
        using var src32 = new Mat(8, 8, MatType.CV_32FC3, new Scalar(0.2, 0.5, 0.8));

        var toHsvOp = new Operator("32F_BGR2HSV", OperatorType.ColorConversion, 0, 0);
        toHsvOp.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "BGR2HSV"));
        using var srcWrap = new ImageWrapper(src32.Clone());
        var hsvRes = await _operator.ExecuteAsync(toHsvOp, TestHelpers.CreateImageInputs(srcWrap));
        hsvRes.IsSuccess.Should().BeTrue(hsvRes.ErrorMessage);

        using var hsvOut = hsvRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        hsvOut.GetMat().Type().Should().Be(MatType.CV_32FC3);

        var backOp = new Operator("32F_HSV2BGR", OperatorType.ColorConversion, 0, 0);
        backOp.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "HSV2BGR"));
        using var hsvClone = new ImageWrapper(hsvOut.GetMat().Clone());
        var bgrRes = await _operator.ExecuteAsync(backOp, TestHelpers.CreateImageInputs(hsvClone));
        bgrRes.IsSuccess.Should().BeTrue(bgrRes.ErrorMessage);

        using var bgrOut = bgrRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var px = bgrOut.GetMat().At<Vec3f>(4, 4);
        px.Item0.Should().BeApproximately(0.2f, 1e-4f);
        px.Item1.Should().BeApproximately(0.5f, 1e-4f);
        px.Item2.Should().BeApproximately(0.8f, 1e-4f);

        foreach (var badValue in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            using var badMat = src32.Clone();
            badMat.Set(3, 3, new Vec3f(0.2f, badValue, 0.8f));
            using var badWrap = new ImageWrapper(badMat.Clone());

            var badRes = await _operator.ExecuteAsync(toHsvOp, TestHelpers.CreateImageInputs(badWrap));
            badRes.IsSuccess.Should().BeFalse();
            badRes.ErrorMessage.Should().Contain(ColorConversionCore.FailureCodeNonFiniteInput);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedBitDepthsAndTwoChannelLayout_ShouldFailClosed()
    {
        var op = new Operator("契约拦截", OperatorType.ColorConversion, 0, 0);

        MatType[] unsupportedTypes = [MatType.CV_64FC3, MatType.CV_16SC3, MatType.CV_32SC3, MatType.CV_8SC3];
        foreach (var matType in unsupportedTypes)
        {
            using var badDepthMat = new Mat(8, 8, matType, new Scalar(10, 20, 30));
            using var wrap = new ImageWrapper(badDepthMat.Clone());
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain(ColorConversionCore.FailureCodeDepthUnsupported);
        }

        using var twoChMat = new Mat(8, 8, MatType.CV_8UC2, new Scalar(10, 20));
        using var twoChWrap = new ImageWrapper(twoChMat.Clone());
        var twoChRes = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(twoChWrap));
        twoChRes.IsSuccess.Should().BeFalse();
        twoChRes.ErrorMessage.Should().Contain(ColorConversionCore.FailureCodeChannelsUnsupported);
    }
}
