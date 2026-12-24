using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class MeanFilterOperatorTests
{
    private readonly MeanFilterOperator _operator;

    public MeanFilterOperatorTests()
    {
        _operator = new MeanFilterOperator(Substitute.For<ILogger<MeanFilterOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeMeanFilter()
    {
        Assert.Equal(OperatorType.MeanFilter, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = CreateOperator();
        var result = await _operator.ExecuteAsync(op, null);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = CreateOperator();
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Image"));
    }

    [Fact]
    public void ValidateParameters_WithOutOfRangeKernel_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "KernelSize", 0 }
        });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WithUnsupportedWrapBorderType_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "BorderType", 3 }
        });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
        Assert.Contains("BorderType", string.Join(";", validation.Errors));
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

        Assert.False(result.IsSuccess);
        Assert.Contains("冲突", result.ErrorMessage);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public async Task ExecuteAsync_ImpulseInput_ShouldMatchExactAnalyticUniformKernelAndConserveEnergy(int kernelSize)
    {
        const int size = 15;
        const int center = 7;

        using var impulse = new Mat(size, size, MatType.CV_32FC1, Scalar.All(0.0));
        impulse.Set(center, center, 1.0f);

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["KernelSize"] = kernelSize,
            ["BorderType"] = 0
        });

        using var input = new ImageWrapper(impulse.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        using (output)
        {
            var outMat = output.MatReadOnly;
            Assert.Equal(MatType.CV_32FC1, outMat.Type());

            // OpenCV Cv2.Blur 默认 anchor = (k/2, k/2)，对位于 center 的单点脉冲，
            // 非零支集精确为 [center - (k - 1 - anchor), center + anchor]，每个像素值精确为 1 / (k * k)。
            var anchor = kernelSize / 2;
            var minIndex = center - (kernelSize - 1 - anchor);
            var maxIndex = center + anchor;
            var expectedWeight = 1.0f / (kernelSize * kernelSize);

            var nonZeroCount = 0;
            double totalEnergy = 0.0;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var actual = outMat.At<float>(y, x);
                    totalEnergy += actual;
                    var insideSupport = y >= minIndex && y <= maxIndex && x >= minIndex && x <= maxIndex;
                    if (insideSupport)
                    {
                        nonZeroCount++;
                        Assert.InRange(Math.Abs(actual - expectedWeight), 0.0f, 1e-6f);
                    }
                    else
                    {
                        Assert.InRange(Math.Abs(actual), 0.0f, 1e-6f);
                    }
                }
            }

            Assert.Equal(kernelSize * kernelSize, nonZeroCount);
            Assert.InRange(Math.Abs(totalEnergy - 1.0), 0.0, 1e-5);
        }
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("MeanFilter", OperatorType.MeanFilter, 0, 0);

        if (parameters == null)
        {
            return op;
        }

        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
