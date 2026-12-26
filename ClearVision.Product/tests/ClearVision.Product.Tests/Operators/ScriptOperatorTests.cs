using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint5_Phase2")]
public class ScriptOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeScriptOperator()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ScriptOperator, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithValidExpression_ShouldReturnCalculatedOutputs()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ScriptLanguage", "CSharpExpression" },
            { "Code", "sum = Input1 + Input2; Output1 = sum; Output2 = sum * 2" },
            { "Timeout", 1000 }
        });

        var inputs = new Dictionary<string, object>
        {
            { "Input1", 2.0 },
            { "Input2", 3.0 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(5.0, Convert.ToDouble(result.OutputData!["Output1"]), 6);
        Assert.Equal(10.0, Convert.ToDouble(result.OutputData["Output2"]), 6);
    }

    [Fact]
    public void ValidateParameters_WithInvalidLanguage_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "ScriptLanguage", "Python" },
            { "Code", "Output1 = 1" }
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void Metadata_ShouldExposeOnlyCSharpExpression()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.ScriptOperator);

        metadata.Should().NotBeNull();
        metadata!.Description.Should().NotContain("脚本片段");
        metadata.Parameters.Single(parameter => parameter.Name == "ScriptLanguage")
            .Options.Should().ContainSingle()
            .Which.Value.Should().Be("CSharpExpression");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPreserveSupportedLiteralVariableArithmeticAndAssignmentSemantics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "copy = Input1; total = copy + 2.5; Output1 = total; Output2 = 'accepted'"
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input1"] = 4.5d });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Output1"]).Should().Be(7d);
        result.OutputData["Output2"].Should().Be("accepted");
    }

    [Theory]
    [InlineData("CSharpScript", ScriptOperator.UnsupportedLanguageCode)]
    [InlineData("csharpexpression", ScriptOperator.InvalidLanguageCode)]
    [InlineData("Python", ScriptOperator.InvalidLanguageCode)]
    [InlineData("", ScriptOperator.InvalidLanguageCode)]
    public async Task ValidatorAndDirectExecute_ShouldRejectUnsupportedOrInvalidLanguage(
        string language,
        string expectedCode)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = language,
            ["Code"] = "Output1 = 1"
        });

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(expectedCode + ":");
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(expectedCode + ":");
    }

    [Theory]
    [InlineData("Output1 = Math.Sqrt(Input1)", ScriptOperator.UnsupportedFunctionCode)]
    [InlineData("Output1 = Input1 +", ScriptOperator.InvalidExpressionCode)]
    [InlineData("Output1 = MissingValue + 1", ScriptOperator.UnresolvedVariableCode)]
    [InlineData("1invalid = Input1", ScriptOperator.InvalidAssignmentCode)]
    [InlineData("Output1 =", ScriptOperator.InvalidAssignmentCode)]
    public async Task ValidatorAndDirectExecute_ShouldFailClosedForInvalidExpressions(
        string code,
        string expectedCode)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = code
        });

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input1"] = 9d });

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(expectedCode + ":");
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(expectedCode + ":");
        result.OutputData.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitiveInputPorts_ShouldNormalizeInPlaceAndIsolateInjectedKeys()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = Input1 + Input2",
            ["Timeout"] = 1000
        });
        var inputs = new Dictionary<string, object>
        {
            ["input1"] = 1.5,
            ["INPUT2"] = 2.5,
            ["Code"] = "framework-injected"
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Output1"]).Should().BeApproximately(4.0, 1e-9);
        inputs.Should().ContainKey("Input1").And.ContainKey("Input2").And.ContainKey("Code");
        inputs.Should().NotContainKey("input1").And.NotContainKey("INPUT2");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseInsensitivePortKeys_ShouldFail()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = Input1"
        });
        var inputs = new Dictionary<string, object>
        {
            ["Input1"] = 1.0,
            ["input1"] = 2.0
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Input1");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(120001)]
    [InlineData("1,000")]
    [InlineData(true)]
    public async Task ValidatorAndExecute_WithInvalidTimeout_ShouldFailWithoutClamping(object invalidTimeout)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = 1",
            ["Timeout"] = invalidTimeout
        });

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await sut.ExecuteAsync(op);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Timeout");
    }

    [Theory]
    [InlineData("Output1 = 1,5")]
    [InlineData("Output1 = true + 1")]
    [InlineData("Output1 = 100 / Input1")]
    [InlineData("Output1 = 1e308 * 10")]
    public async Task ExecuteAsync_WithStrictNumericAndSafetyViolations_ShouldFail(string code)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = code,
            ["Timeout"] = 1000
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input1"] = 0.0 });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(ScriptOperator.InvalidExpressionCode + ":");
    }

    [Fact]
    public async Task ExecuteAsync_With500NestedParentheses_ShouldReturnFailureWithoutStackOverflow()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = " + new string('(', 500) + "1" + new string(')', 500),
            ["Timeout"] = 1000
        });

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(ScriptOperator.InvalidExpressionCode + ":");
    }

    [Fact]
    public async Task ExecuteAsync_WithCanceledToken_ShouldThrowOperationCanceledException()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = 1 + 2",
            ["Timeout"] = 1000
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => sut.ExecuteAsync(op, cancellationToken: cts.Token));
    }

    [Theory]
    [InlineData("Output1 = Input1 && Input2")]
    [InlineData("Output1 = !Input1")]
    [InlineData("Output1 = Input1 == 'OK'")]
    [InlineData("Output1 = 100 / (Input1 - 1)")]
    public void ValidateParameters_WithPolymorphicInputFormulas_ShouldBeValid(string code)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = code,
            ["Timeout"] = 1000
        });

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Output1 = 10 / 0")]
    [InlineData("Output1 = Input1 / 0")]
    [InlineData("Output1 = (Input1 > 5) + 1")]
    [InlineData("Output1 = (Input1 + 1) && true")]
    public void ValidateParameters_WithConcreteZeroDivisionOrTypeMismatch_ShouldBeInvalid(string code)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = code,
            ["Timeout"] = 1000
        });

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(ScriptOperator.InvalidExpressionCode + ":");
    }

    [Fact]
    public async Task ExecuteAsync_ShortCircuitLogicalOperatorsAndOutput1ContextWriteback_ShouldSucceed()
    {
        var sut = CreateSut();

        var opAnd = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = (Input1 != 0) && ((10 / Input1) > 1)",
            ["Timeout"] = 1000
        });
        var resAnd = await sut.ExecuteAsync(opAnd, new Dictionary<string, object> { ["Input1"] = 0.0 });
        resAnd.IsSuccess.Should().BeTrue(resAnd.ErrorMessage);
        resAnd.OutputData!["Output1"].Should().Be(false);

        var opOr = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = (Input1 == 0) || ((10 / Input1) > 1)",
            ["Timeout"] = 1000
        });
        var resOr = await sut.ExecuteAsync(opOr, new Dictionary<string, object> { ["Input1"] = 0.0 });
        resOr.IsSuccess.Should().BeTrue(resOr.ErrorMessage);
        resOr.OutputData!["Output1"].Should().Be(true);

        var opChain = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = Input1 * 2; Output2 = Output1 + 5",
            ["Timeout"] = 1000
        });
        var resChain = await sut.ExecuteAsync(opChain, new Dictionary<string, object> { ["Input1"] = 7.0 });
        resChain.IsSuccess.Should().BeTrue(resChain.ErrorMessage);
        resChain.OutputData!["Output1"].Should().Be(14.0);
        resChain.OutputData!["Output2"].Should().Be(19.0);
    }

    [Fact]
    public async Task ExecuteAsync_PassthroughImageWrapper_ShouldPreserveReferenceCount()
    {
        var sut = CreateSut();
        using var wrapper = new ImageWrapper(new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(42)));
        wrapper.AddRef(); // ExecuteWithLifecycleAsync will release one input reference

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ScriptLanguage"] = "CSharpExpression",
            ["Code"] = "Output1 = Input1; Output2 = Input1",
            ["Timeout"] = 1000
        });
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input1"] = wrapper });
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outImg = result.OutputData!["Output1"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.MatReadOnly.Empty().Should().BeFalse();
        outImg.Release(); // release output ownership
        wrapper.RefCount.Should().Be(1);
    }

    private static ScriptOperator CreateSut()
    {
        return new ScriptOperator(Substitute.For<ILogger<ScriptOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("Script", OperatorType.ScriptOperator, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }
}
