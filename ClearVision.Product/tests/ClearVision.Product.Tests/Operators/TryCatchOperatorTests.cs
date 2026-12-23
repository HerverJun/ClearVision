using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class TryCatchOperatorTests
{
    private readonly TryCatchOperator _operator;

    public TryCatchOperatorTests()
    {
        _operator = new TryCatchOperator(Substitute.For<ILogger<TryCatchOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeTryCatch()
    {
        _operator.OperatorType.Should().Be(OperatorType.TryCatch);
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithTextInput_ShouldPassThroughTryBranch()
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["Input"] = "payload"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Try"].Should().Be("payload");
        result.OutputData["HasError"].Should().Be(false);
        result.OutputData["Error"].Should().Be(string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithImageInput_ShouldKeepTryOutputUsable()
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        var image = TestHelpers.CreateTestImage();

        try
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Input"] = image
            });

            result.IsSuccess.Should().BeTrue();
            var outputImage = result.OutputData!["Try"].Should().BeOfType<ImageWrapper>().Subject;
            outputImage.GetBytes().Length.Should().BeGreaterThan(0);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitiveInputKey_ShouldNormalizeInPlaceAndPreserveUnknownKeys()
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["input"] = "payload-ci",
            ["__frameworkMeta"] = 42
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Try"].Should().Be("payload-ci");
        inputs.Should().ContainKey("Input");
        inputs.Should().NotContainKey("input");
        inputs.Should().ContainKey("__frameworkMeta");
        inputs["__frameworkMeta"].Should().Be(42);
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseCollidingInputKeys_ShouldFailWithoutCallingAddRef()
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        var image = TestHelpers.CreateTestImage();

        try
        {
            var inputs = new Dictionary<string, object>
            {
                ["Input"] = image,
                ["input"] = image
            };

            var result = await _operator.ExecuteAsync(op, inputs);

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("Ambiguous duplicate input keys");
            image.RefCount.Should().Be(0);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }
        }
    }

    [Theory]
    [InlineData("EnableCatch", "yes")]
    [InlineData("CatchOutputError", 1)]
    [InlineData("CatchOutputStackTrace", "invalid")]
    public async Task ValidateAndExecute_WithInvalidBooleanParameter_ShouldReject(string paramName, object badValue)
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, badValue, "bool"));

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithValidBooleanStringsAndJsonElements_ShouldBeValid()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"v\":false}");
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("EnableCatch", "true", "bool"));
        op.AddParameter(TestHelpers.CreateParameter("CatchOutputError", doc.RootElement.GetProperty("v").Clone(), "bool"));
        op.AddParameter(TestHelpers.CreateParameter("CatchOutputStackTrace", false, "bool"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithDuplicateParameter_ShouldReject()
    {
        var op = new Operator("test", OperatorType.TryCatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("EnableCatch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("enablecatch", false, "bool"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }
}
