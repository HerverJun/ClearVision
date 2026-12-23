// GaussianBlurOperatorTests.cs
// 高斯/统一空域滤波算子端到端与回归测试

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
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
