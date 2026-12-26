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
public class ThresholdingOperatorTests
{
    private readonly ThresholdOperator _operator =
        new(Substitute.For<ILogger<ThresholdOperator>>());

    [Fact]
    public void OperatorType_ShouldMapToThresholding()
    {
        _operator.OperatorType.Should().Be(OperatorType.Thresholding);
    }

    [Fact]
    public async Task ExecuteAsync_WithBinaryThreshold_ShouldReturnSingleChannelMask()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 100.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MaxValue", 255.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Type", (int)ThresholdTypes.Binary, "int"));

        using var image = CreateTwoToneImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Channels.Should().Be(1);
        outputImage.MatReadOnly.At<byte>(0, 0).Should().Be(0);
        outputImage.MatReadOnly.At<byte>(0, 1).Should().Be(255);
        result.OutputData["ActualThreshold"].Should().Be(100.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithOtsu_ShouldExposeOtsuThreshold()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("UseOtsu", true, "bool"));

        using var image = CreateTwoToneImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("OtsuThreshold");
        result.OutputData.Should().ContainKey("ActualThreshold");
    }

    [Fact]
    public async Task ExecuteAsync_WithTriangleAndUseOtsu_ShouldReturnFailure()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Type", (int)ThresholdTypes.Triangle, "int"));
        op.AddParameter(TestHelpers.CreateParameter("UseOtsu", true, "bool"));

        using var image = CreateTwoToneImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("UseOtsu");
    }

    [Fact]
    public async Task ExecuteAsync_WithByteArrayInput_ShouldReleaseTemporaryWrapper()
    {
        var op = CreateOperator();
        using var image = CreateTwoToneImage();
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = image.GetBytes()
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var temporaryInputWrapper = inputs["Image"].Should().BeOfType<ImageWrapper>().Subject;
        temporaryInputWrapper.RefCount.Should().Be(0);
        var readReleasedWrapper = () => temporaryInputWrapper.GetMat();
        readReleasedWrapper.Should().Throw<ObjectDisposedException>();
    }

    private static Operator CreateOperator()
    {
        return new Operator("Thresholding", OperatorType.Thresholding, 0, 0);
    }

    private static ImageWrapper CreateTwoToneImage()
    {
        var mat = new Mat(1, 2, MatType.CV_8UC1);
        mat.Set(0, 0, (byte)50);
        mat.Set(0, 1, (byte)200);
        return new ImageWrapper(mat);
    }

    [Theory]
    [InlineData("Binary", "CV_8U")]
    [InlineData("BinaryInv", "CV_8U")]
    [InlineData("Trunc", "CV_8U")]
    [InlineData("ToZero", "CV_8U")]
    [InlineData("ToZeroInv", "CV_8U")]
    [InlineData("Binary", "CV_16U")]
    [InlineData("BinaryInv", "CV_16U")]
    [InlineData("Trunc", "CV_16U")]
    [InlineData("ToZero", "CV_16U")]
    [InlineData("ToZeroInv", "CV_16U")]
    [InlineData("Binary", "CV_16S")]
    [InlineData("BinaryInv", "CV_16S")]
    [InlineData("Trunc", "CV_16S")]
    [InlineData("ToZero", "CV_16S")]
    [InlineData("ToZeroInv", "CV_16S")]
    [InlineData("Binary", "CV_32F")]
    [InlineData("BinaryInv", "CV_32F")]
    [InlineData("Trunc", "CV_32F")]
    [InlineData("ToZero", "CV_32F")]
    [InlineData("ToZeroInv", "CV_32F")]
    [InlineData("Binary", "CV_64F")]
    [InlineData("BinaryInv", "CV_64F")]
    [InlineData("Trunc", "CV_64F")]
    [InlineData("ToZero", "CV_64F")]
    [InlineData("ToZeroInv", "CV_64F")]
    public async Task ExecuteAsync_FixedModesAcrossAllFiveDepths_ShouldPreserveDepthAndMatchExpectedPixels(
        string modeName,
        string depthName)
    {
        var (low, thresh, high, maxVal) = GetDepthSampleTuple(depthName);
        using var wrapper = CreateThreeSampleC1Wrapper(depthName, low, thresh, high);

        var op = CreateConfiguredOperator(
            ("Threshold", thresh),
            ("MaxValue", maxVal),
            ("Type", modeName));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotContainKey("OtsuThreshold");
        result.OutputData!["ColorConversion"].Should().Be("None");
        result.OutputData["OutputDepthPolicy"].Should().Be("PreserveAdmittedGrayDepth");
        Convert.ToDouble(result.OutputData["ActualThreshold"]).Should().BeApproximately(thresh, 1e-6);

        using var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = outWrapper.MatReadOnly;
        outMat.Channels().Should().Be(1);
        ImageInputRuntimeContractEvaluator.ToDepthName(outMat.Depth()).Should().Be(depthName);

        var p0 = ReadPixelAsDouble(outMat, 0, 0);
        var p1 = ReadPixelAsDouble(outMat, 0, 1);
        var p2 = ReadPixelAsDouble(outMat, 0, 2);

        var (exp0, exp1, exp2) = modeName switch
        {
            "Binary" => (0.0, 0.0, maxVal),
            "BinaryInv" => (maxVal, maxVal, 0.0),
            "Trunc" => (low, thresh, thresh),
            "ToZero" => (0.0, 0.0, high),
            "ToZeroInv" => (low, thresh, 0.0),
            _ => throw new ArgumentOutOfRangeException(nameof(modeName))
        };

        p0.Should().BeApproximately(exp0, 1e-5);
        p1.Should().BeApproximately(exp1, 1e-5);
        p2.Should().BeApproximately(exp2, 1e-5);
    }

    [Theory]
    [InlineData("CV_8U", true)]
    [InlineData("CV_16U", true)]
    [InlineData("CV_16S", false)]
    [InlineData("CV_32F", false)]
    [InlineData("CV_64F", false)]
    public async Task ExecuteAsync_WithStringOtsuMode_ShouldEnforceDepthContractAndExposeOtsuThreshold(
        string depthName,
        bool expectedSuccess)
    {
        var (low, thresh, high, maxVal) = GetDepthSampleTuple(depthName);
        using var wrapper = CreateThreeSampleC1Wrapper(depthName, low, thresh, high);
        var op = CreateConfiguredOperator(
            ("Threshold", 0.0),
            ("MaxValue", maxVal),
            ("Type", "Otsu"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().Be(expectedSuccess, result.ErrorMessage);
        if (expectedSuccess)
        {
            using var outWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            ImageInputRuntimeContractEvaluator.ToDepthName(outWrapper.MatReadOnly.Depth()).Should().Be(depthName);
            result.OutputData.Should().ContainKey("OtsuThreshold");
            result.OutputData["OtsuThreshold"].Should().Be(result.OutputData["ActualThreshold"]);
        }
        else
        {
            result.ErrorMessage.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");
            result.ErrorMessage.Should().NotContainEquivalentOf("OpenCV");
        }
    }

    [Theory]
    [InlineData("CV_8U", true)]
    [InlineData("CV_16U", false)]
    [InlineData("CV_32F", false)]
    public async Task ExecuteAsync_WithStringTriangleMode_ShouldAllowOnly8UAndRejectHigherDepths(
        string depthName,
        bool expectedSuccess)
    {
        var (low, thresh, high, maxVal) = GetDepthSampleTuple(depthName);
        using var wrapper = CreateThreeSampleC1Wrapper(depthName, low, thresh, high);
        var op = CreateConfiguredOperator(
            ("Threshold", 0.0),
            ("MaxValue", maxVal),
            ("Type", "Triangle"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().Be(expectedSuccess, result.ErrorMessage);
        if (expectedSuccess)
        {
            using var outWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outWrapper.MatReadOnly.Type().Should().Be(MatType.CV_8UC1);
            result.OutputData.Should().ContainKey("ActualThreshold");
            result.OutputData.Should().NotContainKey("OtsuThreshold");
        }
        else
        {
            result.ErrorMessage.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");
            result.ErrorMessage.Should().NotContainEquivalentOf("OpenCV");
        }
    }

    [Theory]
    [InlineData("CV_32F", double.NaN)]
    [InlineData("CV_32F", double.PositiveInfinity)]
    [InlineData("CV_64F", double.NaN)]
    [InlineData("CV_64F", double.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloatingPixels_ShouldRejectWithStableCode(
        string depthName,
        double badPixel)
    {
        using var wrapper = CreateThreeSampleC1Wrapper(depthName, 0.2, badPixel, 0.8);
        var op = CreateConfiguredOperator(("Threshold", 0.5), ("MaxValue", 1.0), ("Type", "Binary"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("IMAGE_NONFINITE_INPUT");
        result.ErrorMessage.Should().NotContainEquivalentOf("OpenCV");
    }

    [Fact]
    public async Task ExecuteAsync_OnCv32F_WithDoubleExceedingFloat32MaxValue_ShouldRejectWithDynamicRangeUndefined()
    {
        using var wrapper32 = CreateThreeSampleC1Wrapper("CV_32F", 0.1, 0.5, 0.9);
        var opOverflowThresh = CreateConfiguredOperator(("Threshold", 1e100), ("MaxValue", 1.0), ("Type", 0));

        var result32 = await _operator.ExecuteAsync(opOverflowThresh, new Dictionary<string, object> { ["Image"] = wrapper32 });

        result32.IsSuccess.Should().BeFalse();
        result32.ErrorMessage.Should().StartWith("IMAGE_DYNAMIC_RANGE_UNDEFINED");

        using var wrapper64 = CreateThreeSampleC1Wrapper("CV_64F", 0.1, 0.5, 1e101);
        var result64 = await _operator.ExecuteAsync(opOverflowThresh, new Dictionary<string, object> { ["Image"] = wrapper64 });
        result64.IsSuccess.Should().BeTrue(result64.ErrorMessage);
        using var out64 = result64.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        out64.MatReadOnly.At<double>(0, 2).Should().Be(1.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImageKey_ShouldEnforceContractAndReleaseInputRefCount()
    {
        using var floatMat = new Mat(2, 2, MatType.CV_32FC1, Scalar.All(0.5f));
        var badInputs = new Dictionary<string, object>
        {
            ["image"] = new ImageWrapper(floatMat.Clone())
        };
        var otsuOp = CreateConfiguredOperator(("Type", "Otsu"), ("MaxValue", 1.0));

        var rejected = await _operator.ExecuteAsync(otsuOp, badInputs);

        rejected.IsSuccess.Should().BeFalse();
        rejected.ErrorMessage.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");
        badInputs["Image"].Should().BeOfType<ImageWrapper>().Which.RefCount.Should().Be(0);

        using var validImage = CreateTwoToneImage();
        var okInputs = new Dictionary<string, object>
        {
            ["image"] = validImage
        };
        var binInvOp = CreateConfiguredOperator(
            ("Threshold", 100.0),
            ("MaxValue", 255.0),
            ("Type", "BinaryInv"));

        var accepted = await _operator.ExecuteAsync(binInvOp, okInputs);

        accepted.IsSuccess.Should().BeTrue(accepted.ErrorMessage);
        using var outImg = accepted.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.MatReadOnly.At<byte>(0, 0).Should().Be(255);
        outImg.MatReadOnly.At<byte>(0, 1).Should().Be(0);
        validImage.RefCount.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMalformedParameterValues_ShouldFailClosedInsteadOfFallingBackToDefaults()
    {
        using var image1 = CreateTwoToneImage();
        var badThreshResult = await _operator.ExecuteAsync(
            CreateConfiguredOperator(("Threshold", "abc")),
            TestHelpers.CreateImageInputs(image1));
        badThreshResult.IsSuccess.Should().BeFalse();

        using var image2 = CreateTwoToneImage();
        var boolThreshResult = await _operator.ExecuteAsync(
            CreateConfiguredOperator(("Threshold", true)),
            TestHelpers.CreateImageInputs(image2));
        boolThreshResult.IsSuccess.Should().BeFalse();

        using var image3 = CreateTwoToneImage();
        var badTypeResult = await _operator.ExecuteAsync(
            CreateConfiguredOperator(("Type", "NotAThresholdMode")),
            TestHelpers.CreateImageInputs(image3));
        badTypeResult.IsSuccess.Should().BeFalse();
    }

    private static Operator CreateConfiguredOperator(params (string Name, object Value)[] parameters)
    {
        var op = CreateOperator();
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value, isRequired: false));
        }

        return op;
    }

    private static (double Low, double Threshold, double High, double MaxValue) GetDepthSampleTuple(string depthName) =>
        depthName switch
        {
            "CV_8U" => (40.0, 100.0, 200.0, 255.0),
            "CV_16U" => (500.0, 2000.0, 40000.0, 60000.0),
            "CV_16S" => (-1200.0, -200.0, 1500.0, 20000.0),
            "CV_32F" => (-0.25, 0.5, 1.25, 1.0),
            "CV_64F" => (-2.5, 0.5, 3.5, 1.0),
            _ => throw new ArgumentOutOfRangeException(nameof(depthName))
        };

    private static ImageWrapper CreateThreeSampleC1Wrapper(string depthName, double v0, double v1, double v2)
    {
        switch (depthName)
        {
            case "CV_8U":
            {
                var mat = new Mat(1, 3, MatType.CV_8UC1);
                mat.Set(0, 0, (byte)v0);
                mat.Set(0, 1, (byte)v1);
                mat.Set(0, 2, (byte)v2);
                return new ImageWrapper(mat);
            }
            case "CV_16U":
            {
                var mat = new Mat(1, 3, MatType.CV_16UC1);
                mat.Set(0, 0, (ushort)v0);
                mat.Set(0, 1, (ushort)v1);
                mat.Set(0, 2, (ushort)v2);
                return new ImageWrapper(mat);
            }
            case "CV_16S":
            {
                var mat = new Mat(1, 3, MatType.CV_16SC1);
                mat.Set(0, 0, (short)v0);
                mat.Set(0, 1, (short)v1);
                mat.Set(0, 2, (short)v2);
                return new ImageWrapper(mat);
            }
            case "CV_32F":
            {
                var mat = new Mat(1, 3, MatType.CV_32FC1);
                mat.Set(0, 0, (float)v0);
                mat.Set(0, 1, (float)v1);
                mat.Set(0, 2, (float)v2);
                return new ImageWrapper(mat);
            }
            case "CV_64F":
            {
                var mat = new Mat(1, 3, MatType.CV_64FC1);
                mat.Set(0, 0, v0);
                mat.Set(0, 1, v1);
                mat.Set(0, 2, v2);
                return new ImageWrapper(mat);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(depthName));
        }
    }

    [Fact]
    public async Task ExecuteAsync_ViaOperatorBaseReference_WithPipeLabelAndNamedType_ShouldNotDivergeFromValidateParameters()
    {
        OperatorBase baseExecutor = _operator;
        var pipeOtsuOp = CreateConfiguredOperator(("Type", "8|Otsu (大津最大类间方差)"), ("MaxValue", 255.0));
        baseExecutor.ValidateParameters(pipeOtsuOp).IsValid.Should().BeTrue();

        using var validImage = CreateTwoToneImage();
        var okResult = await baseExecutor.ExecuteAsync(pipeOtsuOp, new Dictionary<string, object> { ["Image"] = validImage });
        okResult.IsSuccess.Should().BeTrue(okResult.ErrorMessage);
        using var outImg = okResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.MatReadOnly.Type().Should().Be(MatType.CV_8UC1);

        var namedInvOp = CreateConfiguredOperator(("Type", "BinaryInv"), ("Threshold", 100.0), ("MaxValue", 255.0));
        using var validImage2 = CreateTwoToneImage();
        var invResult = await baseExecutor.ExecuteAsync(namedInvOp, new Dictionary<string, object> { ["Image"] = validImage2 });
        invResult.IsSuccess.Should().BeTrue(invResult.ErrorMessage);
        using var invOut = invResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        invOut.MatReadOnly.At<byte>(0, 0).Should().Be(255);
    }

    [Theory]
    [InlineData(8)]  // Binary | Otsu
    [InlineData(9)]  // BinaryInv | Otsu
    [InlineData(16)] // Binary | Triangle
    [InlineData(17)] // BinaryInv | Triangle
    public async Task ExecuteAsync_AutoThresholdOnConstantNonZeroFlatImage_ShouldReturnEmptyMask(int typeCode)
    {
        var op = CreateConfiguredOperator(("Type", typeCode), ("MaxValue", 255.0));
        using var flat = new ImageWrapper(new Mat(48, 48, MatType.CV_8UC1, Scalar.All(128)));
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = flat });
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        Cv2.CountNonZero(output.MatReadOnly).Should().Be(0);
    }

    private static double ReadPixelAsDouble(Mat mat, int row, int col)
    {
        var depth = mat.Depth();
        if (depth == MatType.CV_8U) return mat.At<byte>(row, col);
        if (depth == MatType.CV_16U) return mat.At<ushort>(row, col);
        if (depth == MatType.CV_16S) return mat.At<short>(row, col);
        if (depth == MatType.CV_32F) return mat.At<float>(row, col);
        if (depth == MatType.CV_64F) return mat.At<double>(row, col);
        throw new NotSupportedException($"Unsupported depth: {depth}");
    }
}
