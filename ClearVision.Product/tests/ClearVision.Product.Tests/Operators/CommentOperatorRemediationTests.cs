using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class CommentOperatorRemediationTests
{
    private readonly CommentOperator _operator;

    public CommentOperatorRemediationTests()
    {
        _operator = new CommentOperator(Substitute.For<ILogger<CommentOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeComment()
    {
        _operator.OperatorType.Should().Be(OperatorType.Comment);
    }

    [Fact]
    public async Task ExecuteAsync_Default_ShouldEmitEmptyOutputAndMessage()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Output"].Should().Be(string.Empty);
        result.OutputData["Message"].Should().Be(string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithTextAndInput_ShouldPassThroughAndEmitMessage()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Text", "stage-note", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = "payload"
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Output"].Should().Be("payload");
        result.OutputData["Message"].Should().Be("stage-note");
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitiveInputKey_ShouldNormalizeInPlaceAndPreserveUnknownKeys()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["INPUT"] = "ci-payload",
            ["__frameworkMeta"] = "keep"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Output"].Should().Be("ci-payload");
        inputs.Should().ContainKey("Input");
        inputs.Should().NotContainKey("INPUT");
        inputs.Should().ContainKey("__frameworkMeta");
        inputs["__frameworkMeta"].Should().Be("keep");
    }

    [Fact]
    public async Task ExecuteAsync_WithImageInput_ShouldKeepOutputUsable()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
        var image = TestHelpers.CreateTestImage();

        try
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Input"] = image
            });

            result.IsSuccess.Should().BeTrue();
            var outputImage = result.OutputData!["Output"].Should().BeOfType<ImageWrapper>().Subject;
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
    public async Task ExecuteAsync_WithDuplicateCaseCollidingInputKeys_ShouldFailWithoutCallingAddRef()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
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

    [Fact]
    public void ValidateParameters_WithMaxTextLength_ShouldBeValidAndExceedingShouldReject()
    {
        var validOp = new Operator("comment", OperatorType.Comment, 0, 0);
        validOp.AddParameter(TestHelpers.CreateParameter("Text", new string('a', 4096), "string"));
        _operator.ValidateParameters(validOp).IsValid.Should().BeTrue();

        var invalidOp = new Operator("comment", OperatorType.Comment, 0, 0);
        invalidOp.AddParameter(TestHelpers.CreateParameter("Text", new string('a', 4097), "string"));
        var validation = _operator.ValidateParameters(invalidOp);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(error => error.Contains("4096"));
    }

    [Fact]
    public async Task ValidateAndExecute_WithNonStringTextParameter_ShouldReject()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Text", 12345, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAndExecute_WithJsonStringText_ShouldSucceed()
    {
        using var doc = JsonDocument.Parse("{\"t\":\"json-note\"}");
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Text", doc.RootElement.GetProperty("t").Clone(), "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Message"].Should().Be("json-note");
    }

    [Fact]
    public void ValidateParameters_WithDuplicateTextParameter_ShouldReject()
    {
        var op = new Operator("comment", OperatorType.Comment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Text", "one", "string"));
        op.AddParameter(TestHelpers.CreateParameter("text", "two", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }
}
