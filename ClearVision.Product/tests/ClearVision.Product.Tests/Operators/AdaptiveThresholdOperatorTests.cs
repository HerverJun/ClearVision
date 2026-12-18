using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class AdaptiveThresholdOperatorTests
{
    private readonly AdaptiveThresholdOperator _operator;

    public AdaptiveThresholdOperatorTests()
    {
        _operator = new AdaptiveThresholdOperator(Substitute.For<ILogger<AdaptiveThresholdOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeAdaptiveThreshold()
    {
        _operator.OperatorType.Should().Be(OperatorType.AdaptiveThreshold);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.AdaptiveThreshold, 0, 0);

        var result = await _operator.ExecuteAsync(op, null);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.AdaptiveThreshold, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
        (result.OutputData!["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.AdaptiveThreshold, 0, 0);

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Binary", (byte)255)]
    [InlineData("BinaryInv", (byte)0)]
    public async Task ExecuteAsync_WithUniformImage_ShouldRespectThresholdPolarity_AndKeepSingleChannelOutput(
        string thresholdType,
        byte expectedValue)
    {
        var op = new Operator("adaptive", OperatorType.AdaptiveThreshold, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdType", thresholdType, "string"));
        op.AddParameter(TestHelpers.CreateParameter("AdaptiveMethod", "Mean", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BlockSize", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("C", 2.0, "double"));

        using var image = CreateUniformGrayImage(128);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Channels.Should().Be(1);

        var output = outputImage.MatReadOnly;
        Cv2.CountNonZero(output).Should().Be(expectedValue == 0 ? 0 : output.Rows * output.Cols);
        output.At<byte>(0, 0).Should().Be(expectedValue);
    }

    [Theory]
    [InlineData("BlockSize", 4)]
    [InlineData("BlockSize", 10)]
    [InlineData("BlockSize", 2)]
    [InlineData("BlockSize", 257)]
    [InlineData("MaxValue", -1.0)]
    [InlineData("MaxValue", 256.0)]
    [InlineData("MaxValue", "NaN")]
    [InlineData("C", "NaN")]
    [InlineData("C", "Infinity")]
    [InlineData("C", -65536.0)]
    [InlineData("C", 65536.0)]
    [InlineData("AdaptiveMethod", "Median")]
    [InlineData("ThresholdType", "Otsu")]
    public async Task ExecuteAsync_WithInvalidOrEvenParameters_ShouldFailClosed(string paramName, object badValue)
    {
        var op = new Operator("adaptive_invalid", OperatorType.AdaptiveThreshold, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, badValue, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();

        using var input = CreateUniformGrayImage(128);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));

        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("Mean")]
    [InlineData("Gaussian")]
    public async Task ExecuteAsync_With16UMicroContrastUnderFullDynamicRange_ShouldPreservePrecision_AndMatchManagedCore(
        string adaptiveMethod)
    {
        const int width = 21;
        const int height = 21;
        var raw = new ushort[width * height];
        Array.Fill(raw, (ushort)30000);
        raw[0] = 0;
        raw[1] = 0;
        raw[width] = 0;
        raw[width + 1] = 0;
        raw[(height * width) - 1] = ushort.MaxValue;
        raw[(height * width) - 2] = ushort.MaxValue;
        raw[((height - 1) * width) - 1] = ushort.MaxValue;
        raw[((height - 1) * width) - 2] = ushort.MaxValue;

        const int defectX = 10;
        const int defectY = 10;
        raw[(defectY * width) + defectX] = 30060;

        var mat16 = new Mat(height, width, MatType.CV_16UC1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                mat16.Set(y, x, raw[(y * width) + x]);
            }
        }

        var op = new Operator("adaptive_16u", OperatorType.AdaptiveThreshold, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("AdaptiveMethod", adaptiveMethod, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ThresholdType", "Binary", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("BlockSize", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("C", -15.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MaxValue", 255.0, "double"));

        AdaptiveThresholdCore.TryParseParameters(op, out var coreParams, out var parseErr).Should().BeTrue(parseErr);
        AdaptiveThresholdCore.TryApplyUInt16(raw, width, height, coreParams, out var expected16, out var coreErr)
            .Should().BeTrue(coreErr);

        using var inputWrapper = new ImageWrapper(mat16);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(inputWrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = outputWrapper.MatReadOnly;
        outMat.Type().Should().Be(MatType.CV_16UC1);
        outMat.At<ushort>(defectY, defectX).Should().Be(ushort.MaxValue);
        outMat.At<ushort>(8, 8).Should().Be(0);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                outMat.At<ushort>(y, x).Should().Be(expected16[(y * width) + x], $"pixel ({x},{y})");
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_With32FSubtleContrast_AndMultiChannel16U32F_ShouldPreserveSourceDepth()
    {
        const int width = 15;
        const int height = 15;
        var mat32 = new Mat(height, width, MatType.CV_32FC1, new Scalar(0.4500));
        mat32.Set(0, 0, 0.0f);
        mat32.Set(height - 1, width - 1, 1.0f);
        mat32.Set(7, 7, 0.4510f);

        var op32 = new Operator("adaptive_32f", OperatorType.AdaptiveThreshold, 0, 0);
        op32.AddParameter(TestHelpers.CreateParameter("AdaptiveMethod", "Gaussian", "enum"));
        op32.AddParameter(TestHelpers.CreateParameter("ThresholdType", "Binary", "enum"));
        op32.AddParameter(TestHelpers.CreateParameter("BlockSize", 5, "int"));
        op32.AddParameter(TestHelpers.CreateParameter("C", -0.0003, "double"));
        op32.AddParameter(TestHelpers.CreateParameter("MaxValue", 127.5, "double"));

        using var wrapper32 = new ImageWrapper(mat32);
        var res32 = await _operator.ExecuteAsync(op32, TestHelpers.CreateImageInputs(wrapper32));
        res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
        using (var out32 = res32.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            out32.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
            out32.MatReadOnly.At<float>(7, 7).Should().BeApproximately(0.5f, 1e-5f);
            out32.MatReadOnly.At<float>(5, 5).Should().Be(0.0f);
        }

        // 16UC3 BGR -> CV_16UC1
        var opDefault = new Operator("adaptive_16uc3", OperatorType.AdaptiveThreshold, 0, 0);
        var bgr16 = new Mat(11, 11, MatType.CV_16UC3, new Scalar(20000, 20000, 20000));
        using var wrapper16C3 = new ImageWrapper(bgr16);
        var res16C3 = await _operator.ExecuteAsync(opDefault, TestHelpers.CreateImageInputs(wrapper16C3));
        res16C3.IsSuccess.Should().BeTrue(res16C3.ErrorMessage);
        using (var out16C3 = res16C3.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            out16C3.MatReadOnly.Type().Should().Be(MatType.CV_16UC1);
            out16C3.MatReadOnly.At<ushort>(5, 5).Should().Be(ushort.MaxValue);
        }

        // 32FC4 BGRA -> CV_32FC1
        var bgra32 = new Mat(11, 11, MatType.CV_32FC4, new Scalar(0.5, 0.5, 0.5, 1.0));
        using var wrapper32C4 = new ImageWrapper(bgra32);
        var res32C4 = await _operator.ExecuteAsync(opDefault, TestHelpers.CreateImageInputs(wrapper32C4));
        res32C4.IsSuccess.Should().BeTrue(res32C4.ErrorMessage);
        using (var out32C4 = res32C4.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            out32C4.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
            out32C4.MatReadOnly.At<float>(5, 5).Should().BeApproximately(1.0f, 1e-5f);
        }
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task ExecuteAsync_With32FNonFiniteValues_ShouldFailClosed(float badPixel)
    {
        var op = new Operator("adaptive_nonfinite", OperatorType.AdaptiveThreshold, 0, 0);
        var mat = new Mat(9, 9, MatType.CV_32FC1, new Scalar(0.5));
        mat.Set(4, 4, badPixel);

        using var wrapper = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(AdaptiveThresholdCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedDepthOrChannelCount_ShouldFailClosed()
    {
        var op = new Operator("adaptive_unsupported", OperatorType.AdaptiveThreshold, 0, 0);

        using (var wrapper64F = new ImageWrapper(new Mat(9, 9, MatType.CV_64FC1, new Scalar(0.5))))
        {
            var res64F = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper64F));
            res64F.IsSuccess.Should().BeFalse();
        }

        using (var wrapper8UC2 = new ImageWrapper(new Mat(9, 9, MatType.CV_8UC2, new Scalar(100, 100))))
        {
            var res8UC2 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper8UC2));
            res8UC2.IsSuccess.Should().BeFalse();
        }
    }

    private static ImageWrapper CreateUniformGrayImage(byte value)
    {
        var mat = new Mat(9, 9, MatType.CV_8UC1, new Scalar(value));
        return new ImageWrapper(mat);
    }
}
