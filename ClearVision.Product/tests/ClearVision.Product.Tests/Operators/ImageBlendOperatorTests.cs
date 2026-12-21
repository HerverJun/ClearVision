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
public class ImageBlendOperatorTests
{
    private readonly ImageBlendOperator _operator =
        new(Substitute.For<ILogger<ImageBlendOperator>>());

    [Fact]
    public void OperatorType_ShouldBeImageBlend()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageBlend);
    }

    [Fact]
    public async Task ExecuteAsync_WithSameSizeImages_ShouldBlendPixels()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Alpha", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Beta", 0.5, "double"));

        using var background = CreateSolidColorImage(2, 2, 50);
        using var foreground = CreateSolidColorImage(2, 2, 150);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Background"] = background,
            ["Foreground"] = foreground
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var pixel = outputImage.MatReadOnly.At<Vec3b>(0, 0);
        pixel.Item0.Should().Be(100);
        pixel.Item1.Should().Be(100);
        pixel.Item2.Should().Be(100);
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentSizedImages_ShouldResizeForegroundAndBlendResizedPixels()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Alpha", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Beta", 1.0, "double"));

        using var background = CreateSolidColorImage(4, 4, 10);
        using var foreground = CreateBlendPatternImage();
        using var expected = new Mat();
        Cv2.Resize(foreground.MatReadOnly, expected, new Size(4, 4));
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Background"] = background,
            ["Foreground"] = foreground
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Width.Should().Be(4);
        outputImage.Height.Should().Be(4);

        for (var y = 0; y < expected.Rows; y++)
        {
            for (var x = 0; x < expected.Cols; x++)
            {
                AssertPixel(outputImage.MatReadOnly, expected.At<Vec3b>(y, x), x, y);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithoutForeground_ShouldReturnFailure()
    {
        using var background = CreateSolidColorImage(2, 2, 50);
        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Background"] = background
        });

        result.IsSuccess.Should().BeFalse();
    }

    private static Operator CreateOperator()
    {
        return new Operator("ImageBlend", OperatorType.ImageBlend, 0, 0);
    }

    private static ImageWrapper CreateSolidColorImage(int width, int height, byte value)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, new Scalar(value, value, value));
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBlendPatternImage()
    {
        var mat = new Mat(2, 2, MatType.CV_8UC3);
        mat.Set(0, 0, new Vec3b(20, 40, 60));
        mat.Set(0, 1, new Vec3b(80, 120, 160));
        mat.Set(1, 0, new Vec3b(180, 60, 30));
        mat.Set(1, 1, new Vec3b(240, 220, 200));
        return new ImageWrapper(mat);
    }

    private static void AssertPixel(Mat actual, Vec3b expected, int x, int y)
    {
        var pixel = actual.At<Vec3b>(y, x);
        pixel.Item0.Should().Be(expected.Item0);
        pixel.Item1.Should().Be(expected.Item1);
        pixel.Item2.Should().Be(expected.Item2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ExecuteAsync_With8U16U32F_ShouldPreserveDepthAndChannels(int channels)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Alpha", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Beta", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Gamma", 0.0, "double"));

        // CV_8U
        using (var bg8 = new ImageWrapper(new Mat(2, 2, MatType.MakeType(MatType.CV_8U, channels), Scalar.All(40))))
        using (var fg8 = new ImageWrapper(new Mat(2, 2, MatType.MakeType(MatType.CV_8U, channels), Scalar.All(120))))
        {
            var res8 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg8, ["Foreground"] = fg8 });
            res8.IsSuccess.Should().BeTrue(res8.ErrorMessage);
            using var out8 = res8.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out8.MatReadOnly.Depth().Should().Be(MatType.CV_8U);
            out8.MatReadOnly.Channels().Should().Be(channels);
            out8.MatReadOnly.Reshape(1).At<byte>(0, 0).Should().Be(80);
        }

        // CV_16U
        using (var bg16 = new ImageWrapper(new Mat(2, 2, MatType.MakeType(MatType.CV_16U, channels), Scalar.All(10000))))
        using (var fg16 = new ImageWrapper(new Mat(2, 2, MatType.MakeType(MatType.CV_16U, channels), Scalar.All(30000))))
        {
            var res16 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg16, ["Foreground"] = fg16 });
            res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
            using var out16 = res16.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out16.MatReadOnly.Depth().Should().Be(MatType.CV_16U);
            out16.MatReadOnly.Channels().Should().Be(channels);
            out16.MatReadOnly.Reshape(1).At<ushort>(0, 0).Should().Be(20000);
        }

        // CV_32F
        using (var bg32 = new ImageWrapper(new Mat(2, 2, MatType.MakeType(MatType.CV_32F, channels), Scalar.All(0.25))))
        using (var fg32 = new ImageWrapper(new Mat(2, 2, MatType.MakeType(MatType.CV_32F, channels), Scalar.All(0.75))))
        {
            var res32 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg32, ["Foreground"] = fg32 });
            res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
            using var out32 = res32.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out32.MatReadOnly.Depth().Should().Be(MatType.CV_32F);
            out32.MatReadOnly.Channels().Should().Be(channels);
            out32.MatReadOnly.Reshape(1).At<float>(0, 0).Should().BeApproximately(0.5f, 1e-6f);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPositiveAndNegativeGamma_ShouldSaturate8U()
    {
        var opPos = CreateOperator();
        opPos.AddParameter(TestHelpers.CreateParameter("Alpha", 1.0, "double"));
        opPos.AddParameter(TestHelpers.CreateParameter("Beta", 1.0, "double"));
        opPos.AddParameter(TestHelpers.CreateParameter("Gamma", 100.0, "double"));

        using var bgPos = CreateSolidColorImage(2, 2, 200);
        using var fgPos = CreateSolidColorImage(2, 2, 100);
        var resPos = await _operator.ExecuteAsync(opPos, new Dictionary<string, object> { ["Background"] = bgPos, ["Foreground"] = fgPos });
        resPos.IsSuccess.Should().BeTrue(resPos.ErrorMessage);
        using var outPos = resPos.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outPos.MatReadOnly.At<Vec3b>(0, 0).Item0.Should().Be(255);

        var opNeg = CreateOperator();
        opNeg.AddParameter(TestHelpers.CreateParameter("Alpha", 1.0, "double"));
        opNeg.AddParameter(TestHelpers.CreateParameter("Beta", 1.0, "double"));
        opNeg.AddParameter(TestHelpers.CreateParameter("Gamma", -100.0, "double"));

        using var bgNeg = CreateSolidColorImage(2, 2, 20);
        using var fgNeg = CreateSolidColorImage(2, 2, 30);
        var resNeg = await _operator.ExecuteAsync(opNeg, new Dictionary<string, object> { ["Background"] = bgNeg, ["Foreground"] = fgNeg });
        resNeg.IsSuccess.Should().BeTrue(resNeg.ErrorMessage);
        using var outNeg = resNeg.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outNeg.MatReadOnly.At<Vec3b>(0, 0).Item0.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_With32FNonFiniteInput_ShouldReject()
    {
        var op = CreateOperator();
        using var bgMat = new Mat(2, 2, MatType.CV_32FC1, Scalar.All(1.0));
        bgMat.Set(0, 0, float.NaN);
        using var fgMat = new Mat(2, 2, MatType.CV_32FC1, Scalar.All(1.0));
        using var bg = new ImageWrapper(bgMat);
        using var fg = new ImageWrapper(fgMat);

        var resNaN = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg, ["Foreground"] = fg });
        resNaN.IsSuccess.Should().BeFalse();
        resNaN.ErrorMessage.Should().Contain(ImageBlendCore.FailureCodeNonFiniteInput);

        using var bgValid = new ImageWrapper(new Mat(2, 2, MatType.CV_32FC1, Scalar.All(1.0)));
        using var fgInfMat = new Mat(2, 2, MatType.CV_32FC1, Scalar.All(1.0));
        fgInfMat.Set(0, 0, float.PositiveInfinity);
        using var fgInf = new ImageWrapper(fgInfMat);

        var resInf = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bgValid, ["Foreground"] = fgInf });
        resInf.IsSuccess.Should().BeFalse();
        resInf.ErrorMessage.Should().Contain(ImageBlendCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ExecuteAsync_With32FOverflow_ShouldFailClose()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Alpha", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Beta", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Gamma", 0.0, "double"));

        using var bg = new ImageWrapper(new Mat(2, 2, MatType.CV_32FC1, Scalar.All(3.0e38)));
        using var fg = new ImageWrapper(new Mat(2, 2, MatType.CV_32FC1, Scalar.All(3.0e38)));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg, ["Foreground"] = fg });
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(ImageBlendCore.FailureCodeNonFiniteOutput);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseInputKeys_ShouldNormalizeInPlaceWithoutLeak()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Alpha", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Beta", 0.5, "double"));

        using var bg = CreateSolidColorImage(2, 2, 40);
        using var fg = CreateSolidColorImage(2, 2, 160);
        var inputs = new Dictionary<string, object>
        {
            ["background"] = bg,
            ["foreground"] = fg
        };

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        inputs.Should().ContainKey("Background");
        inputs.Should().ContainKey("Foreground");
        inputs.Should().NotContainKey("background");
        inputs.Should().NotContainKey("foreground");

        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.MatReadOnly.At<Vec3b>(0, 0).Item0.Should().Be(100);
    }

    [Fact]
    public async Task ExecuteAsync_WithMismatchedDepthOrChannels_ShouldReject()
    {
        var op = CreateOperator();
        using var bg8 = CreateSolidColorImage(2, 2, 50);
        using var fg16 = new ImageWrapper(new Mat(2, 2, MatType.CV_16UC3, Scalar.All(50)));
        var resDepth = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg8, ["Foreground"] = fg16 });
        resDepth.IsSuccess.Should().BeFalse();
        resDepth.ErrorMessage.Should().Contain(ImageBlendCore.FailureCodeTypeMismatch);

        using var bg3 = CreateSolidColorImage(2, 2, 50);
        using var fg1 = new ImageWrapper(new Mat(2, 2, MatType.CV_8UC1, Scalar.All(50)));
        var resCh = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Background"] = bg3, ["Foreground"] = fg1 });
        resCh.IsSuccess.Should().BeFalse();
        resCh.ErrorMessage.Should().Contain(ImageBlendCore.FailureCodeTypeMismatch);
    }

    [Fact]
    public void ValidateParameters_WithInvalidGamma_ShouldReturnInvalid()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Gamma", 300.0, "double"));
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();

        var opNeg = CreateOperator();
        opNeg.AddParameter(TestHelpers.CreateParameter("Gamma", -256.0, "double"));
        _operator.ValidateParameters(opNeg).IsValid.Should().BeFalse();

        var opValid = CreateOperator();
        opValid.AddParameter(TestHelpers.CreateParameter("Gamma", -255.0, "double"));
        _operator.ValidateParameters(opValid).IsValid.Should().BeTrue();
    }
}
