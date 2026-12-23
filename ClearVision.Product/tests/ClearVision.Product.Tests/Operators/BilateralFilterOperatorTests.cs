// BilateralFilterOperatorTests.cs
// BilateralFilterOperatorTests测试
// 作者：蘅芜君

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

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
}
