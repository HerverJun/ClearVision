// GaussianBlurOperatorTests.cs
// 高斯/统一空域滤波算子端到端与回归测试

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class GaussianBlurOperatorRegressionTests
{
    private readonly GaussianBlurOperator _operator;

    public GaussianBlurOperatorRegressionTests()
    {
        _operator = new GaussianBlurOperator(Substitute.For<ILogger<GaussianBlurOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeFiltering()
    {
        _operator.OperatorType.Should().Be(OperatorType.Filtering);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = CreateOperator();
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("未提供输入图像");
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImageAndLowercasePort_ShouldReturnSuccess()
    {
        var op = CreateOperator(("FilterMode", "Gaussian"), ("KernelSize", 5));
        using var image = TestHelpers.CreateTestImage();
        image.AddRef();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = image
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("FilterMode");
        result.OutputData.Should().ContainKey("FilterDiagnostics");
        using var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.MatReadOnly.Empty().Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithOutOfRangeKernelSize_ShouldRejectWithoutSilentClamping()
    {
        var op = CreateOperator(("FilterMode", "Gaussian"), ("KernelSize", 50));
        using var image = TestHelpers.CreateTestImage();
        image.AddRef();
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = image
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("核大小必须在 1-31 之间");
    }

    [Fact]
    public async Task ExecuteAsync_WithConflictingImagePorts_ShouldReturnFailure()
    {
        var op = CreateOperator();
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
    public void ValidateParameters_WithInvalidFilterModeOrBorderType_ShouldReturnInvalid()
    {
        var badMode = CreateOperator(("FilterMode", "Unknown"));
        _operator.ValidateParameters(badMode).IsValid.Should().BeFalse();

        var badBorder = CreateOperator(("FilterMode", "Gaussian"), ("BorderType", 3));
        _operator.ValidateParameters(badBorder).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_GaussianImpulse_ShouldMatchExactAnalyticKernelPeakAndConserveEnergy()
    {
        const int size = 15;
        const int center = 7;
        const int kernelSize = 5;
        const int radius = kernelSize / 2;
        const double sigma = 1.5;

        using var impulse = new Mat(size, size, MatType.CV_64FC1, Scalar.All(0.0));
        impulse.Set(center, center, 1.0);

        var op = CreateOperator(
            ("FilterMode", "Gaussian"),
            ("KernelSize", kernelSize),
            ("SigmaX", sigma),
            ("SigmaY", 0.0),
            ("BorderType", 0));

        using var input = new ImageWrapper(impulse.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = output.MatReadOnly;
        outMat.Type().Should().Be(MatType.CV_64FC1);

        // 1D 离散高斯核解析真值 g1(i) = exp(-i^2 / (2*sigma^2)) / Σ exp(-j^2 / (2*sigma^2))
        var g1 = new double[kernelSize];
        double sum1D = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            var weight = Math.Exp(-(i * i) / (2.0 * sigma * sigma));
            g1[i + radius] = weight;
            sum1D += weight;
        }
        for (var i = 0; i < kernelSize; i++)
        {
            g1[i] /= sum1D;
        }

        var expectedPeak = g1[radius] * g1[radius];
        outMat.At<double>(center, center).Should().BeApproximately(expectedPeak, 1e-9);

        double totalEnergy = 0.0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var actual = outMat.At<double>(y, x);
                totalEnergy += actual;
                var dy = y - center;
                var dx = x - center;
                if (Math.Abs(dy) <= radius && Math.Abs(dx) <= radius)
                {
                    var expected = g1[dy + radius] * g1[dx + radius];
                    actual.Should().BeApproximately(expected, 1e-9, $"pixel ({y},{x})");
                }
                else
                {
                    actual.Should().BeApproximately(0.0, 1e-12, $"outside support pixel ({y},{x})");
                }
            }
        }

        totalEnergy.Should().BeApproximately(1.0, 1e-9);
    }

    [Fact]
    public async Task ExecuteAsync_BilateralMode_WithSmallSigmaColorOnNormalizedFloatStepEdge_ShouldPreserveEdge()
    {
        const int size = 25;
        const int edgeCol = 12;
        using var src = new Mat(size, size, MatType.CV_32FC1);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                src.Set(y, x, x < edgeCol ? 0.2f : 0.8f);
            }
        }

        var op = CreateOperator(
            ("FilterMode", "Bilateral"),
            ("Diameter", 9),
            ("SigmaColor", 0.05),
            ("SigmaSpace", 5.0),
            ("BorderType", 4));

        using var input = new ImageWrapper(src.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = output.MatReadOnly;
        outMat.At<float>(edgeCol, edgeCol - 1).Should().BeApproximately(0.2f, 1e-4f);
        outMat.At<float>(edgeCol, edgeCol).Should().BeApproximately(0.8f, 1e-4f);
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("GaussianBlur", OperatorType.Filtering, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }
}
