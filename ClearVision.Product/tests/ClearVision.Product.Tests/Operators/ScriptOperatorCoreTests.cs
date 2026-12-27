using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ScriptOperatorCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseInPlaceAndPreserveUnknownKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["input1"] = 3.5,
            ["INPUT2"] = 4.5,
            ["Code"] = "injected",
            ["Timeout"] = 999
        };

        var ok = ScriptOperatorCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Input1").WhoseValue.Should().Be(3.5);
        inputs.Should().ContainKey("Input2").WhoseValue.Should().Be(4.5);
        inputs.Should().NotContainKey("input1");
        inputs.Should().NotContainKey("INPUT2");
        inputs.Should().ContainKey("Code").WhoseValue.Should().Be("injected");
        inputs.Should().ContainKey("Timeout").WhoseValue.Should().Be(999);
    }

    [Fact]
    public void TryNormalizeInputPorts_WithDuplicateCaseInsensitiveKeys_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Input1"] = 1.0,
            ["input1"] = 2.0
        };

        var ok = ScriptOperatorCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Input1");
    }

    [Fact]
    public void TryExecute_ShouldIsolateContextFromInjectedFrameworkKeys()
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", "Output1 = Timeout + 1", 1000);
        var inputs = new Dictionary<string, object>
        {
            ["Input1"] = 2.0,
            ["Timeout"] = 500,
            ["Code"] = "ignored"
        };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.UnresolvedVariableCode + ":");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(120001)]
    [InlineData(true)]
    [InlineData(100.5)]
    [InlineData("1,000")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("abc")]
    public void TryParseParameters_WithInvalidOrOutOfRangeTimeout_ShouldFailWithoutClamping(object invalidTimeout)
    {
        var op = CreateOperator("Output1 = 1", invalidTimeout);

        var ok = ScriptOperatorCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Timeout");
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryExecute_WithInvalidNumericInputString_ShouldFail(string rawInput)
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", "Output1 = Input1 + 1", 1000);
        var inputs = new Dictionary<string, object> { ["Input1"] = rawInput };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidExpressionCode + ":");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void TryExecute_WithNonFiniteInputValue_ShouldFailEvenOnPassThrough(object badValue)
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", "Output1 = Input1", 1000);
        var inputs = new Dictionary<string, object> { ["Input1"] = badValue };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidExpressionCode + ":");
    }

    [Theory]
    [InlineData("Output1 = true + 1")]
    [InlineData("Output1 = 1 - false")]
    [InlineData("Output1 = true * 2")]
    [InlineData("Output1 = Input1 + 1")]
    [InlineData("Output1 = -true")]
    [InlineData("Output1 = true > 0")]
    public void TryExecute_WithBooleanInArithmeticOrOrdering_ShouldFail(string code)
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", code, 1000);
        var inputs = new Dictionary<string, object> { ["Input1"] = true };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidExpressionCode + ":");
    }

    [Fact]
    public void TryExecute_WithBooleanInLogicAndEquality_ShouldSucceed()
    {
        var parameters = new ScriptOperatorCore.ScriptParameters(
            "CSharpExpression",
            "Output1 = (Input1 and not false) or (Input2 > 5); Output2 = Input1 == true",
            1000);
        var inputs = new Dictionary<string, object>
        {
            ["Input1"] = true,
            ["Input2"] = 10
        };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out var outputs, out var error, CancellationToken.None);

        ok.Should().BeTrue(error);
        outputs["Output1"].Should().Be(true);
        outputs["Output2"].Should().Be(true);
    }

    [Theory]
    [InlineData("Output1 = 10 / 0")]
    [InlineData("Output1 = 10 / -0.0")]
    [InlineData("Output1 = 10 / Input1")]
    [InlineData("Output1 = 10 % 0")]
    [InlineData("Output1 = 10 % Input1")]
    public void TryExecute_WithDivisionOrModuloByZero_ShouldFail(string code)
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", code, 1000);
        var inputs = new Dictionary<string, object> { ["Input1"] = 0.0 };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidExpressionCode + ":");
    }

    [Theory]
    [InlineData("Output1 = 1e308 * 10")]
    [InlineData("Output1 = 1e308 + 1e308")]
    [InlineData("Output1 = 1,5 + 1")]
    [InlineData("Output1 = NaN")]
    [InlineData("Output1 = Infinity")]
    public void TryExecute_WithOverflowEuropeanCommaOrNonFiniteLiteral_ShouldFail(string code)
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", code, 1000);

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs: null, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidExpressionCode + ":");
    }

    [Fact]
    public void TryExecute_WithScientificNotationAndUnarySign_ShouldSucceed()
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", "Output1 = 2.5E+2 + -1e-2", 1000);

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs: null, out var outputs, out var error, CancellationToken.None);

        ok.Should().BeTrue(error);
        Convert.ToDouble(outputs["Output1"]).Should().BeApproximately(249.99, 1e-9);
    }

    [Fact]
    public void TryExecute_With500NestedParentheses_ShouldFailGracefullyWithoutStackOverflow()
    {
        var deepExpr = "Output1 = " + new string('(', 500) + "1" + new string(')', 500);
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", deepExpr, 1000);

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs: null, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidExpressionCode + ":");
    }

    [Fact]
    public void TryExecute_WhenCancellationTokenAlreadyCanceled_ShouldThrowOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", "Output1 = 1 + 2", 1000);

        var act = () => ScriptOperatorCore.TryExecute(parameters, inputs: null, out _, out _, cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    [Theory]
    [InlineData("true = 1")]
    [InlineData("false = 0")]
    [InlineData("null = 1")]
    public void TryExecute_AssignToReservedKeyword_ShouldFail(string code)
    {
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", code, 1000);

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs: null, out _, out var error, CancellationToken.None);

        ok.Should().BeFalse();
        error.Should().StartWith(ScriptOperatorCore.InvalidAssignmentCode + ":");
    }

    [Fact]
    public void TryExecute_WithJsonScalarInputs_ShouldUnwrapAndEvaluate()
    {
        using var doc = JsonDocument.Parse("2.5");
        var parameters = new ScriptOperatorCore.ScriptParameters("CSharpExpression", "Output1 = Input1 + Input2", 1000);
        var inputs = new Dictionary<string, object>
        {
            ["Input1"] = doc.RootElement,
            ["Input2"] = JsonValue.Create(7.5)!
        };

        var ok = ScriptOperatorCore.TryExecute(parameters, inputs, out var outputs, out var error, CancellationToken.None);

        ok.Should().BeTrue(error);
        Convert.ToDouble(outputs["Output1"]).Should().BeApproximately(10.0, 1e-9);
    }

    [Fact]
    public void TryExecute_AssignNullToOutputs_ShouldWriteNullBackToContext()
    {
        var overwriteNull = new ScriptOperatorCore.ScriptParameters(
            "CSharpExpression",
            "Output1 = 1; Output1 = null; Output2 = Output1 == null",
            1000);
        ScriptOperatorCore.TryExecute(overwriteNull, null, out var out1, out var err1, CancellationToken.None)
            .Should().BeTrue(err1);
        out1["Output1"].Should().Be(string.Empty);
        out1["Output2"].Should().Be(true);

        var initialNull = new ScriptOperatorCore.ScriptParameters(
            "CSharpExpression",
            "Output1 = null; Output2 = Output1 == null",
            1000);
        ScriptOperatorCore.TryExecute(initialNull, null, out var out2, out var err2, CancellationToken.None)
            .Should().BeTrue(err2);
        out2["Output2"].Should().Be(true);

        var implicitNull = new ScriptOperatorCore.ScriptParameters(
            "CSharpExpression",
            "Output1 = 5; null; Output2 = Output1 == null",
            1000);
        ScriptOperatorCore.TryExecute(implicitNull, null, out var out3, out var err3, CancellationToken.None)
            .Should().BeTrue(err3);
        out3["Output2"].Should().Be(true);
    }

    private static Operator CreateOperator(string code, object timeout)
    {
        var op = new Operator("Script", OperatorType.ScriptOperator, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ScriptLanguage", "ScriptLanguage", string.Empty, "enum", "CSharpExpression"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Code", "Code", string.Empty, "string", code));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Timeout", "Timeout", string.Empty, "int", timeout));
        return op;
    }
}
