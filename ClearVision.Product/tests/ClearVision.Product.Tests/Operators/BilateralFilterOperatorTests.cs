// BilateralFilterOperatorTests.cs
// BilateralFilterOperatorTests测试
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
public class BilateralFilterOperatorTests
{
    private readonly BilateralFilterOperator _operator;

    public BilateralFilterOperatorTests()
    {
        _operator = new BilateralFilterOperator(Substitute.For<ILogger<BilateralFilterOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeBilateralFilter()
    {
        _operator.OperatorType.Should().Be(OperatorType.BilateralFilter);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.BilateralFilter, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.BilateralFilter, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.BilateralFilter, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidSigmaColor_ShouldBeInvalid()
    {
        var op = new Operator("测试", OperatorType.BilateralFilter, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SigmaColor", "NaN", "double"));
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithConflictingImagePorts_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.BilateralFilter, 0, 0);
        using var image1 = TestHelpers.CreateTestImage();
        using var image2 = TestHelpers.CreateTestImage();
        image1.AddRef();
        image2.AddRef();
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = image1,
            ["image"] = image2
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("冲突");
    }

    [Fact]
    public async Task ExecuteAsync_NormalizedFloatStepEdge_WithSmallSigmaColor_ShouldPreserveContrastFarBetterThanLegacyFloor()
    {
        const int size = 33;
        const int edgeCol = 16;
        using var src = new Mat(size, size, MatType.CV_32FC1);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                src.Set(y, x, x < edgeCol ? 0.2f : 0.8f);
            }
        }

        // 归一化 [0, 1] 浮点图在 SigmaColor=0.05 时，跨边值域权重 exp(-0.6^2/(2*0.05^2)) = exp(-72) ≈ 0，边缘应几乎完全保留
        var edgePreservingOp = CreateOperator(("Diameter", 9), ("SigmaColor", 0.05), ("SigmaSpace", 5.0));
        using var preservedInput = new ImageWrapper(src.Clone());
        var preservedResult = await _operator.ExecuteAsync(edgePreservingOp, TestHelpers.CreateImageInputs(preservedInput));

        preservedResult.IsSuccess.Should().BeTrue(preservedResult.ErrorMessage);
        using var preservedImage = preservedResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var preservedMat = preservedImage.MatReadOnly;
        var preservedLeft = preservedMat.At<float>(edgeCol, edgeCol - 1);
        var preservedRight = preservedMat.At<float>(edgeCol, edgeCol);
        var preservedContrast = preservedRight - preservedLeft;

        preservedLeft.Should().BeApproximately(0.2f, 1e-4f);
        preservedRight.Should().BeApproximately(0.8f, 1e-4f);
        preservedContrast.Should().BeGreaterThan(0.59f);

        // 对照旧下限 SigmaColor=1.0：跨边值域权重 exp(-0.18) ≈ 0.835，边缘被严重混合坍塌
        var legacyFloorOp = CreateOperator(("Diameter", 9), ("SigmaColor", 1.0), ("SigmaSpace", 5.0));
        using var legacyInput = new ImageWrapper(src.Clone());
        var legacyResult = await _operator.ExecuteAsync(legacyFloorOp, TestHelpers.CreateImageInputs(legacyInput));

        legacyResult.IsSuccess.Should().BeTrue(legacyResult.ErrorMessage);
        using var legacyImage = legacyResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var legacyMat = legacyImage.MatReadOnly;
        var legacyContrast = legacyMat.At<float>(edgeCol, edgeCol) - legacyMat.At<float>(edgeCol, edgeCol - 1);

        legacyContrast.Should().BeLessThan(0.25f);
        preservedContrast.Should().BeGreaterThan(legacyContrast + 0.35f);
    }

    [Fact]
    public async Task ExecuteAsync_FlatNoiseAndStepEdge_ShouldMatchAnalyticBilateralOracleAndPreserveEdge()
    {
        // 1. 解析数值 Oracle：Diameter=3 (半径 r=1，圆盘 5 点核 {(0,0),(±1,0),(0,±1)})，
        //    左半基底 0.20f 并在 (12, 4) 嵌入微幅孤立扰动 0.24f，右半 x>=12 阶跃为 0.80f。
        const int size = 25;
        const int edgeCol = 12;
        const double sigmaColor = 0.05;
        const double sigmaSpace = 2.0;

        using var probeSrc = new Mat(size, size, MatType.CV_32FC1);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                probeSrc.Set(y, x, x < edgeCol ? 0.20f : 0.80f);
            }
        }
        probeSrc.Set(12, 4, 0.24f);

        var probeOp = CreateOperator(("Diameter", 3), ("SigmaColor", sigmaColor), ("SigmaSpace", sigmaSpace));
        using var probeInput = new ImageWrapper(probeSrc.Clone());
        var probeResult = await _operator.ExecuteAsync(probeOp, TestHelpers.CreateImageInputs(probeInput));

        probeResult.IsSuccess.Should().BeTrue(probeResult.ErrorMessage);
        using var probeOutput = probeResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var probeMat = probeOutput.MatReadOnly;

        var wSpace = Math.Exp(-1.0 / (2.0 * sigmaSpace * sigmaSpace));
        var wColorDelta = Math.Exp(-(0.04 * 0.04) / (2.0 * sigmaColor * sigmaColor));
        var wNeighbor = wSpace * wColorDelta;
        var expectedImpulseCenter = (float)((0.24 + (4.0 * wNeighbor * 0.20)) / (1.0 + (4.0 * wNeighbor)));
        var expectedOrthoNeighbor = (float)((0.20 + (3.0 * wSpace * 0.20) + (wNeighbor * 0.24)) / (1.0 + (3.0 * wSpace) + wNeighbor));

        probeMat.At<float>(12, 4).Should().BeApproximately(expectedImpulseCenter, 1e-3f);
        probeMat.At<float>(12, 3).Should().BeApproximately(expectedOrthoNeighbor, 1e-3f);
        probeMat.At<float>(12, 5).Should().BeApproximately(expectedOrthoNeighbor, 1e-3f);
        probeMat.At<float>(11, 4).Should().BeApproximately(expectedOrthoNeighbor, 1e-3f);
        probeMat.At<float>(13, 4).Should().BeApproximately(expectedOrthoNeighbor, 1e-3f);
        // 阶跃边两侧跨边值域权重 ~ exp(-72) ≈ 0，两侧精确保持
        probeMat.At<float>(12, edgeCol - 1).Should().BeApproximately(0.20f, 1e-4f);
        probeMat.At<float>(12, edgeCol).Should().BeApproximately(0.80f, 1e-4f);

        // 2. 平坦区微噪平滑 + 阶跃边保持 Oracle（左 0.20 ± 0.02 棋盘微噪，右 0.80 ± 0.02 棋盘微噪）
        using var noisyStep = new Mat(size, size, MatType.CV_32FC1);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var baseVal = x < edgeCol ? 0.20f : 0.80f;
                var noise = ((x + y) % 2 == 0) ? 0.02f : -0.02f;
                noisyStep.Set(y, x, baseVal + noise);
            }
        }

        var smoothOp = CreateOperator(("Diameter", 5), ("SigmaColor", 0.08), ("SigmaSpace", 2.0));
        using var smoothInput = new ImageWrapper(noisyStep.Clone());
        var smoothResult = await _operator.ExecuteAsync(smoothOp, TestHelpers.CreateImageInputs(smoothInput));

        smoothResult.IsSuccess.Should().BeTrue(smoothResult.ErrorMessage);
        using var smoothOutput = smoothResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var smoothMat = smoothOutput.MatReadOnly;

        using var leftInputRoi = new Mat(noisyStep, new Rect(3, 3, 6, 19));
        using var leftOutputRoi = new Mat(smoothMat, new Rect(3, 3, 6, 19));
        using var rightOutputRoi = new Mat(smoothMat, new Rect(16, 3, 6, 19));

        Cv2.MeanStdDev(leftInputRoi, out _, out var inputStd);
        Cv2.MeanStdDev(leftOutputRoi, out var leftMean, out var leftStd);
        Cv2.MeanStdDev(rightOutputRoi, out var rightMean, out var rightStd);

        inputStd.Val0.Should().BeApproximately(0.02, 1e-3);
        leftStd.Val0.Should().BeLessThan(inputStd.Val0 * 0.5);
        rightStd.Val0.Should().BeLessThan(inputStd.Val0 * 0.5);
        leftMean.Val0.Should().BeApproximately(0.20, 0.005);
        rightMean.Val0.Should().BeApproximately(0.80, 0.005);

        // 阶跃边两侧平均对比度保持接近原始 0.60（未发生跨边坍塌）
        double edgeContrastSum = 0.0;
        const int rowsMeasured = 15;
        for (var y = 5; y < 5 + rowsMeasured; y++)
        {
            edgeContrastSum += smoothMat.At<float>(y, edgeCol) - smoothMat.At<float>(y, edgeCol - 1);
        }
        (edgeContrastSum / rowsMeasured).Should().BeGreaterThan(0.54);
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("测试", OperatorType.BilateralFilter, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }
}
