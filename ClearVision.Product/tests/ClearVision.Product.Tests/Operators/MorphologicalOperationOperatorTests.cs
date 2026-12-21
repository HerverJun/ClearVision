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
public class MorphologicalOperationOperatorTests
{
    private readonly MorphologicalOperationOperator _operator =
        new(Substitute.For<ILogger<MorphologicalOperationOperator>>());

    [Fact]
    public void OperatorType_ShouldBeMorphologicalOperation()
    {
        _operator.OperatorType.Should().Be(OperatorType.MorphologicalOperation);
    }

    [Fact]
    public async Task ExecuteAsync_WithCloseOperation_ShouldReturnImageAndMetadata()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", "Close", "enum"));

        using var image = CreateMorphologyImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Width.Should().Be(120);
        outputImage.Height.Should().Be(120);
        result.OutputData["Operation"].Should().Be("Close");
        result.OutputData["KernelSize"].Should().Be("3x3");
    }

    [Fact]
    public async Task ExecuteAsync_WithTopHatAndEllipseKernel_ShouldHighlightSmallFeatureAndSuppressLargeRegion()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", "TopHat", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("KernelShape", "Ellipse", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("KernelWidth", 9, "int"));
        op.AddParameter(TestHelpers.CreateParameter("KernelHeight", 9, "int"));

        using var image = CreateTopHatSourceImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Width.Should().Be(41);
        outputImage.Height.Should().Be(41);
        outputImage.MatReadOnly.At<byte>(30, 30).Should().BeGreaterThan((byte)200);
        outputImage.MatReadOnly.At<byte>(12, 12).Should().Be(0);
        outputImage.MatReadOnly.At<byte>(0, 0).Should().Be(0);
        result.OutputData!["Operation"].Should().Be("TopHat");
        result.OutputData["KernelShape"].Should().Be("Ellipse");
    }

    [Fact]
    public void ValidateParameters_WithUnsupportedOperation_ShouldReturnInvalid()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", "Skeletonize", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static Operator CreateOperator()
    {
        return new Operator("MorphologicalOperation", OperatorType.MorphologicalOperation, 0, 0);
    }

    private static ImageWrapper CreateMorphologyImage()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 80, 60), new Scalar(90, 90, 90), -1);
        Cv2.Circle(mat, new Point(60, 50), 8, Scalar.White, -1);
        Cv2.Circle(mat, new Point(90, 80), 6, Scalar.Black, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTopHatSourceImage()
    {
        var mat = new Mat(41, 41, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(4, 4, 16, 16), new Scalar(120), -1);
        Cv2.Circle(mat, new Point(30, 30), 2, new Scalar(255), -1);
        return new ImageWrapper(mat);
    }

    [Fact]
    public async Task ExecuteAsync_AcrossAllSevenOperationsAndThreeShapes_ShouldNormalizeCaseAndTokenLabels()
    {
        (string RawOp, string CanonicalOp)[] operations =
        [
            ("erode|腐蚀", "Erode"),
            ("  dilate ", "Dilate"),
            ("OPEN|开运算", "Open"),
            ("close|闭运算", "Close"),
            ("gradient|形态学梯度", "Gradient"),
            ("  tophat ", "TopHat"),
            ("BLACKHAT|黑帽", "BlackHat")
        ];

        (string RawShape, string CanonicalShape)[] shapes =
        [
            ("rect|矩形", "Rect"),
            ("  cross ", "Cross"),
            ("Ellipse|椭圆形", "Ellipse")
        ];

        foreach (var (rawOp, canonicalOp) in operations)
        {
            foreach (var (rawShape, canonicalShape) in shapes)
            {
                var op = CreateOperator();
                op.AddParameter(TestHelpers.CreateParameter("Operation", rawOp, "enum"));
                op.AddParameter(TestHelpers.CreateParameter("KernelShape", rawShape, "enum"));
                op.AddParameter(TestHelpers.CreateParameter("KernelWidth", 5, "int"));
                op.AddParameter(TestHelpers.CreateParameter("KernelHeight", 5, "int"));

                using var image = CreateTopHatSourceImage();
                var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

                result.IsSuccess.Should().BeTrue($"{rawOp} + {rawShape}: {result.ErrorMessage}");
                using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                outputImage.Width.Should().Be(41);
                outputImage.Height.Should().Be(41);
                result.OutputData["Operation"].Should().Be(canonicalOp);
                result.OutputData["KernelShape"].Should().Be(canonicalShape);
                result.OutputData["KernelSize"].Should().Be("5x5");
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithAnisotropic7x1Kernel_ShouldBridgeHorizontalGapWithoutBridgingVerticalGap()
    {
        var mat = new Mat(15, 15, MatType.CV_8UC1, Scalar.Black);
        mat.Set<byte>(7, 4, 255);
        mat.Set<byte>(7, 8, 255);
        mat.Set<byte>(3, 7, 255);
        mat.Set<byte>(11, 7, 255);
        using var image = new ImageWrapper(mat);

        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", "Close", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("KernelShape", "Rect", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("KernelWidth", 7, "int"));
        op.AddParameter(TestHelpers.CreateParameter("KernelHeight", 1, "int"));

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.MatReadOnly.At<byte>(7, 6).Should().Be(255);
        outputImage.MatReadOnly.At<byte>(5, 7).Should().Be(0);
        result.OutputData["KernelSize"].Should().Be("7x1");
    }

    [Fact]
    public async Task ExecuteAsync_WithCustomAnchorAndInvalidAnchors_ShouldShiftDirectionallyOrFailClosed()
    {
        var impulseMat = new Mat(9, 9, MatType.CV_8UC1, Scalar.Black);
        impulseMat.Set<byte>(4, 4, 220);
        using var validImage = new ImageWrapper(impulseMat);

        var validOp = CreateOperator();
        validOp.AddParameter(TestHelpers.CreateParameter("Operation", "Dilate", "enum"));
        validOp.AddParameter(TestHelpers.CreateParameter("KernelShape", "Rect", "enum"));
        validOp.AddParameter(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        validOp.AddParameter(TestHelpers.CreateParameter("KernelHeight", 3, "int"));
        validOp.AddParameter(TestHelpers.CreateParameter("AnchorX", 0, "int"));
        validOp.AddParameter(TestHelpers.CreateParameter("AnchorY", 0, "int"));

        var validResult = await _operator.ExecuteAsync(validOp, TestHelpers.CreateImageInputs(validImage));
        validResult.IsSuccess.Should().BeTrue(validResult.ErrorMessage);
        using var shiftedImage = validResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        shiftedImage.MatReadOnly.At<byte>(2, 2).Should().Be(220);
        shiftedImage.MatReadOnly.At<byte>(4, 4).Should().Be(220);
        shiftedImage.MatReadOnly.At<byte>(5, 5).Should().Be(0);
        validResult.OutputData["AnchorX"].Should().Be(0);
        validResult.OutputData["AnchorY"].Should().Be(0);

        (int Ax, int Ay)[] invalidAnchors =
        [
            (-1, 1),
            (1, -1),
            (-2, -2),
            (3, 0),
            (0, 3)
        ];

        foreach (var (ax, ay) in invalidAnchors)
        {
            var badOp = CreateOperator();
            badOp.AddParameter(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
            badOp.AddParameter(TestHelpers.CreateParameter("KernelHeight", 3, "int"));
            badOp.AddParameter(TestHelpers.CreateParameter("AnchorX", ax, "int"));
            badOp.AddParameter(TestHelpers.CreateParameter("AnchorY", ay, "int"));

            _operator.ValidateParameters(badOp).IsValid.Should().BeFalse();

            using var testImg = new ImageWrapper(new Mat(9, 9, MatType.CV_8UC1, Scalar.Black));
            var badResult = await _operator.ExecuteAsync(badOp, TestHelpers.CreateImageInputs(testImg));
            badResult.IsSuccess.Should().BeFalse($"Anchor ({ax}, {ay}) must fail closed");
        }
    }

    [Fact]
    public async Task ExecuteAsync_Across8U16U32F_AndC1C3C4_ShouldPreserveBitDepthAndChannels()
    {
        MatType[] admittedTypes =
        [
            MatType.CV_8UC1, MatType.CV_8UC3, MatType.CV_8UC4,
            MatType.CV_16UC1, MatType.CV_16UC3, MatType.CV_16UC4,
            MatType.CV_32FC1, MatType.CV_32FC3, MatType.CV_32FC4
        ];

        foreach (var matType in admittedTypes)
        {
            var mat = new Mat(12, 12, matType, new Scalar(10, 20, 30, 40));
            Cv2.Rectangle(mat, new Rect(4, 4, 4, 4), new Scalar(180, 120, 60, 240), -1);
            using var wrapper = new ImageWrapper(mat);

            var op = CreateOperator();
            op.AddParameter(TestHelpers.CreateParameter("Operation", "Gradient", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("KernelShape", "Ellipse", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
            op.AddParameter(TestHelpers.CreateParameter("KernelHeight", 3, "int"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

            result.IsSuccess.Should().BeTrue($"{matType}: {result.ErrorMessage}");
            using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outputImage.MatReadOnly.Type().Should().Be(matType);
            outputImage.MatReadOnly.Channels().Should().Be(matType.Channels);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithFloat32NaNInput_OrExtremeFloatGradientOverflow_ShouldFailClosed()
    {
        var nanMat = new Mat(5, 5, MatType.CV_32FC1, new Scalar(1.0));
        nanMat.Set<float>(2, 2, float.NaN);
        using var nanImage = new ImageWrapper(nanMat);

        var dilateOp = CreateOperator();
        dilateOp.AddParameter(TestHelpers.CreateParameter("Operation", "Dilate", "enum"));
        var nanResult = await _operator.ExecuteAsync(dilateOp, TestHelpers.CreateImageInputs(nanImage));
        nanResult.IsSuccess.Should().BeFalse();
        nanResult.ErrorMessage.Should().Contain(MorphologicalOperationCore.FailureCodeNonFiniteInput);

        var extremeMat = new Mat(5, 5, MatType.CV_32FC1, new Scalar(-3e38f));
        extremeMat.Set<float>(2, 2, 3e38f);
        using var extremeImage = new ImageWrapper(extremeMat);

        var gradientOp = CreateOperator();
        gradientOp.AddParameter(TestHelpers.CreateParameter("Operation", "Gradient", "enum"));
        var overflowResult = await _operator.ExecuteAsync(gradientOp, TestHelpers.CreateImageInputs(extremeImage));
        overflowResult.IsSuccess.Should().BeFalse();
        overflowResult.ErrorMessage.Should().Contain(MorphologicalOperationCore.FailureCodeNonFiniteOutput);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImageKey_ShouldEnforceContractRejectionAndAllowSupportedInput()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", "Open", "enum"));

        using var unsupported64F = new ImageWrapper(new Mat(8, 8, MatType.CV_64FC1, new Scalar(0.5)));
        var res64F = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = unsupported64F });
        res64F.IsSuccess.Should().BeFalse();
        res64F.ErrorMessage.Should().Contain(MorphologicalOperationCore.FailureCodeDepthUnsupported);

        using var unsupportedC2 = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC2, Scalar.All(10)));
        var resC2 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = unsupportedC2 });
        resC2.IsSuccess.Should().BeFalse();
        resC2.ErrorMessage.Should().Contain(MorphologicalOperationCore.FailureCodeChannelsUnsupported);

        var nan32FMat = new Mat(8, 8, MatType.CV_32FC1, new Scalar(0.5));
        nan32FMat.Set<float>(1, 1, float.NaN);
        using var nan32F = new ImageWrapper(nan32FMat);
        var resNaN = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = nan32F });
        resNaN.IsSuccess.Should().BeFalse();
        resNaN.ErrorMessage.Should().Contain(MorphologicalOperationCore.FailureCodeNonFiniteInput);

        using var valid16UC3 = new ImageWrapper(new Mat(8, 8, MatType.CV_16UC3, new Scalar(1000, 2000, 3000)));
        var resValid = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = valid16UC3 });
        resValid.IsSuccess.Should().BeTrue(resValid.ErrorMessage);
        using var outImg = resValid.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.MatReadOnly.Type().Should().Be(MatType.CV_16UC3);
    }
}
