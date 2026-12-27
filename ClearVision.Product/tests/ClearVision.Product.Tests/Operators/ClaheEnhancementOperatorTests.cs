using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ClaheEnhancementOperatorTests
{
    private readonly ClaheEnhancementOperator _operator;

    public ClaheEnhancementOperatorTests()
    {
        _operator = new ClaheEnhancementOperator(Substitute.For<ILogger<ClaheEnhancementOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeClaheEnhancement()
    {
        _operator.OperatorType.Should().Be(OperatorType.ClaheEnhancement);
    }

    [Fact]
    public async Task ExecuteAsync_WithYChannelOverride_ShouldMatchManualYCrCbReference()
    {
        var op = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ClipLimit", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("TileWidth", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("TileHeight", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ColorSpace", "Lab", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Channel", "Y", "string"));

        using var image = CreateColorGradientImage();
        using var source = image.MatReadOnly.Clone();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["ResolvedColorSpace"].Should().Be("YCrCb");
        result.OutputData["ResolvedChannel"].Should().Be("Y");

        using var output = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var actual = output.GetMat();
        using var expected = CreateManualYChannelReference(source, 2.0, 4, 4);
        using var diff = new Mat();
        Cv2.Absdiff(actual, expected, diff);
        using var grayDiff = new Mat();
        Cv2.CvtColor(diff, grayDiff, ColorConversionCodes.BGR2GRAY);
        Cv2.CountNonZero(grayDiff).Should().Be(0);
    }

    [Fact]
    public void ValidateParameters_WithInvalidChannel_ShouldReturnInvalid()
    {
        var op = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Channel", "Hue", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("L")]
    [InlineData("V")]
    [InlineData("Y")]
    [InlineData("All")]
    public async Task ExecuteAsync_SingleChannelGrayWithExplicitColorChannels_ShouldRouteToGrayWithoutCrash(string channel)
    {
        var op = new Operator("clahe_gray", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Channel", channel, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ColorSpace", "IgnoredInvalidSpace", "string"));

        using var mat = new Mat(32, 32, MatType.CV_8UC1);
        for (var y = 0; y < mat.Rows; y++)
        for (var x = 0; x < mat.Cols; x++)
        {
            mat.Set(y, x, (byte)(100 + ((x + y) % 16)));
        }

        using var image = new ImageWrapper(mat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["ResolvedColorSpace"].Should().Be("Gray");
        result.OutputData["ResolvedChannel"].Should().Be("Gray");
        using var output = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        output.MatReadOnly.Type().Should().Be(MatType.CV_8UC1);
    }

    [Theory]
    [InlineData("Auto", "Lab", 4)]
    [InlineData("Auto", "HSV", 4)]
    [InlineData("Y", "Lab", 4)]
    [InlineData("All", "Lab", 4)]
    [InlineData("Auto", "Gray", 1)]
    public async Task ExecuteAsync_Bgra4Channel_ShouldPreserveAlphaInColorModesAndConvertInGrayMode(
        string channel,
        string colorSpace,
        int expectedChannels)
    {
        var op = new Operator("clahe_bgra", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ClipLimit", 3.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("TileWidth", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("TileHeight", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Channel", channel, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ColorSpace", colorSpace, "string"));

        using var bgra = CreateBgraGradientImage();
        using var expectedAlpha = new Mat();
        Cv2.ExtractChannel(bgra, expectedAlpha, 3);
        using var wrapper = new ImageWrapper(bgra.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var actual = output.MatReadOnly;
        actual.Channels().Should().Be(expectedChannels);

        if (expectedChannels == 4)
        {
            using var actualAlpha = new Mat();
            Cv2.ExtractChannel(actual, actualAlpha, 3);
            using var alphaDiff = new Mat();
            Cv2.Absdiff(actualAlpha, expectedAlpha, alphaDiff);
            Cv2.CountNonZero(alphaDiff).Should().Be(0, "BGRA Alpha channel must not be dropped or equalized");
        }
    }

    [Fact]
    public async Task ExecuteAsync_16BitGrayscaleAndColor_ShouldSupportValidModesAndReject16BitLabOrHsv()
    {
        // 1. 16-bit single-channel grayscale with Channel=L succeeds natively in CV_16UC1
        var grayOp = new Operator("clahe_16u_gray", OperatorType.ClaheEnhancement, 0, 0);
        grayOp.AddParameter(TestHelpers.CreateParameter("Channel", "L", "string"));
        using var gray16 = new Mat(32, 32, MatType.CV_16UC1);
        for (var y = 0; y < gray16.Rows; y++)
        for (var x = 0; x < gray16.Cols; x++)
        {
            gray16.Set(y, x, (ushort)(20000 + (x + y) * 200));
        }

        using (var grayWrapper = new ImageWrapper(gray16.Clone()))
        {
            var grayResult = await _operator.ExecuteAsync(grayOp, TestHelpers.CreateImageInputs(grayWrapper));
            grayResult.IsSuccess.Should().BeTrue(grayResult.ErrorMessage);
            using var grayOut = grayResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            grayOut.MatReadOnly.Type().Should().Be(MatType.CV_16UC1);
        }

        // 2. 16-bit 4-channel BGRA with Channel=Y (YCrCb) succeeds natively and preserves 16-bit Alpha
        using var bgra16 = new Mat(32, 32, MatType.CV_16UC4);
        for (var y = 0; y < bgra16.Rows; y++)
        for (var x = 0; x < bgra16.Cols; x++)
        {
            bgra16.Set(y, x, new Vec4w((ushort)(x * 1000), (ushort)(y * 1000), (ushort)((x + y) * 500), (ushort)(1000 + x * 500)));
        }

        using var expectedAlpha16 = new Mat();
        Cv2.ExtractChannel(bgra16, expectedAlpha16, 3);

        var yOp = new Operator("clahe_16u_y", OperatorType.ClaheEnhancement, 0, 0);
        yOp.AddParameter(TestHelpers.CreateParameter("Channel", "Y", "string"));
        using (var yWrapper = new ImageWrapper(bgra16.Clone()))
        {
            var yResult = await _operator.ExecuteAsync(yOp, TestHelpers.CreateImageInputs(yWrapper));
            yResult.IsSuccess.Should().BeTrue(yResult.ErrorMessage);
            using var yOut = yResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            yOut.MatReadOnly.Type().Should().Be(MatType.CV_16UC4);
            using var actualAlpha16 = new Mat();
            Cv2.ExtractChannel(yOut.MatReadOnly, actualAlpha16, 3);
            using var diff16 = new Mat();
            Cv2.Absdiff(actualAlpha16, expectedAlpha16, diff16);
            Cv2.CountNonZero(diff16).Should().Be(0);
        }

        // 3. 16-bit color in Lab / HSV fails closed with clear diagnostic instead of OpenCV exception
        var labOp = new Operator("clahe_16u_lab", OperatorType.ClaheEnhancement, 0, 0);
        labOp.AddParameter(TestHelpers.CreateParameter("ColorSpace", "Lab", "string"));
        using (var labWrapper = new ImageWrapper(bgra16.Clone()))
        {
            var labResult = await _operator.ExecuteAsync(labOp, TestHelpers.CreateImageInputs(labWrapper));
            labResult.IsSuccess.Should().BeFalse();
            labResult.ErrorMessage.Should().Contain("BGR2Lab");
        }
    }

    [Theory]
    [InlineData("ClipLimit", 0.0)]
    [InlineData("ClipLimit", "NaN")]
    [InlineData("ClipLimit", "Infinity")]
    [InlineData("TileWidth", 1)]
    [InlineData("Channel", "InvalidChannel")]
    [InlineData("ColorSpace", "InvalidSpace")]
    public async Task ExecuteAsync_WithInvalidParameters_ShouldReturnFailure(string paramName, object invalidValue)
    {
        var op = new Operator("clahe_invalid", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue));
        using var image = CreateColorGradientImage();

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledException()
    {
        var op = new Operator("clahe_cancel", OperatorType.ClaheEnhancement, 0, 0);
        using var image = CreateColorGradientImage();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteAsync_WithFlatConstantImages8UAnd16U_ShouldPreserveExactIdentity()
    {
        var op = new Operator("clahe_flat", OperatorType.ClaheEnhancement, 0, 0);

        using var flat8 = new Mat(32, 32, MatType.CV_8UC1, new Scalar(42));
        using var wrap8 = new ImageWrapper(flat8.Clone());
        var res8 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap8));
        res8.IsSuccess.Should().BeTrue(res8.ErrorMessage);
        using var out8 = res8.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        Cv2.MinMaxLoc(out8.GetMat(), out double min8, out double max8);
        min8.Should().Be(42);
        max8.Should().Be(42);

        using var flat16 = new Mat(32, 32, MatType.CV_16UC1, new Scalar(12345));
        using var wrap16 = new ImageWrapper(flat16.Clone());
        var res16 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap16));
        res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
        using var out16 = res16.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        Cv2.MinMaxLoc(out16.GetMat(), out double min16, out double max16);
        min16.Should().Be(12345);
        max16.Should().Be(12345);
    }

    [Fact]
    public void ValidateParameters_WithPipeLabeledEnumsAndDuplicateParameters_ShouldBehaveFailClosed()
    {
        var okOp = new Operator("clahe_pipe", OperatorType.ClaheEnhancement, 0, 0);
        okOp.AddParameter(TestHelpers.CreateParameter("Channel", "Auto|自动", "enum"));
        okOp.AddParameter(TestHelpers.CreateParameter("ColorSpace", "Lab|Lab - L通道", "enum"));
        okOp.AddParameter(TestHelpers.CreateParameter("TileWidth", System.Text.Json.JsonSerializer.SerializeToElement(8.0), "int"));
        _operator.ValidateParameters(okOp).IsValid.Should().BeTrue();

        var badPipeOp = new Operator("clahe_bad_pipe", OperatorType.ClaheEnhancement, 0, 0);
        badPipeOp.AddParameter(TestHelpers.CreateParameter("ColorSpace", "Lab|", "enum"));
        _operator.ValidateParameters(badPipeOp).IsValid.Should().BeFalse();

        var dupOp = new Operator("clahe_dup", OperatorType.ClaheEnhancement, 0, 0);
        dupOp.AddParameter(TestHelpers.CreateParameter("ClipLimit", 2.0, "double"));
        dupOp.AddParameter(TestHelpers.CreateParameter("cliplimit", 4.0, "double"));
        _operator.ValidateParameters(dupOp).IsValid.Should().BeFalse();
    }

    private static Mat CreateBgraGradientImage()
    {
        var mat = new Mat(32, 32, MatType.CV_8UC4);
        for (var y = 0; y < mat.Rows; y++)
        for (var x = 0; x < mat.Cols; x++)
        {
            mat.Set(y, x, new Vec4b(
                (byte)((x * 255) / mat.Cols),
                (byte)((y * 255) / mat.Rows),
                (byte)(((x + y) * 255) / (mat.Rows + mat.Cols)),
                (byte)((x * 7 + y * 3) % 256)));
        }

        return mat;
    }

    private static ImageWrapper CreateColorGradientImage()
    {
        var mat = new Mat(48, 64, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                mat.Set(y, x, new Vec3b(
                    (byte)((x * 255) / mat.Cols),
                    (byte)((y * 255) / mat.Rows),
                    (byte)(((x + y) * 255) / (mat.Rows + mat.Cols))));
            }
        }

        return new ImageWrapper(mat);
    }

    private static Mat CreateManualYChannelReference(Mat src, double clipLimit, int tileWidth, int tileHeight)
    {
        using var ycrcb = new Mat();
        Cv2.CvtColor(src, ycrcb, ColorConversionCodes.BGR2YCrCb);
        Cv2.Split(ycrcb, out var channels);

        try
        {
            using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tileWidth, tileHeight));
            using var enhanced = new Mat();
            clahe.Apply(channels[0], enhanced);
            channels[0].Dispose();
            channels[0] = enhanced.Clone();

            using var merged = new Mat();
            Cv2.Merge(channels, merged);

            var result = new Mat();
            Cv2.CvtColor(merged, result, ColorConversionCodes.YCrCb2BGR);
            return result;
        }
        finally
        {
            foreach (var mat in channels)
            {
                mat.Dispose();
            }
        }
    }
}
