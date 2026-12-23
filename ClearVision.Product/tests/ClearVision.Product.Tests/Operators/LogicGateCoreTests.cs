using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class LogicGateCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitiveAndPreservesExtraKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["inputa"] = true,
            ["INPUTB"] = false,
            ["ExtraKey"] = "keep"
        };

        var ok = LogicGateCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.Equal(3, inputs.Count);
        Assert.True(inputs.ContainsKey("InputA"));
        Assert.True(inputs.ContainsKey("InputB"));
        Assert.Equal("keep", inputs["ExtraKey"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseInsensitiveKeys_ReturnsConflictError()
    {
        var inputs = new Dictionary<string, object>
        {
            ["InputB"] = true,
            ["inputb"] = false
        };

        var ok = LogicGateCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("InputB", error);
        Assert.Contains("冲突", error);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-5L, true)]
    [InlineData(0.0, false)]
    [InlineData(1.5, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(" 1 ", true)]
    [InlineData("0", false)]
    [InlineData("yes", true)]
    [InlineData("no", false)]
    [InlineData("ON", true)]
    [InlineData("off", false)]
    public void TryConvertToBool_ValidValues_ConvertsAsExpected(object raw, bool expected)
    {
        var ok = LogicGateCore.TryConvertToBool(raw, out var actual);

        Assert.True(ok);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("abc")]
    [InlineData("")]
    public void TryConvertToBool_InvalidOrNonFiniteValues_ReturnsFalse(object raw)
    {
        Assert.False(LogicGateCore.TryConvertToBool(raw, out _));
    }

    [Fact]
    public void TryConvertToBool_NullAndComplexObject_ReturnsFalse()
    {
        Assert.False(LogicGateCore.TryConvertToBool(null, out _));
        Assert.False(LogicGateCore.TryConvertToBool(new object(), out _));
    }

    [Fact]
    public void TryParseParameters_InvalidOperation_ReturnsFalse()
    {
        var op = new Operator(Guid.NewGuid(), "lg", OperatorType.LogicGate, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "string", "XNOR"));

        var ok = LogicGateCore.TryParseParameters(op, out _, out var error);
        var validation = LogicGateCore.ValidateParameters(op);

        Assert.False(ok);
        Assert.False(validation.IsValid);
        Assert.Contains("Operation", error);
    }

    [Fact]
    public void TryConvertToBool_TinyFiniteFloatLongStringAndJsonScalars_HandledCorrectly()
    {
        Assert.True(LogicGateCore.TryConvertToBool(double.Epsilon, out var posTinyDouble) && posTinyDouble);
        Assert.True(LogicGateCore.TryConvertToBool(-double.Epsilon, out var negTinyDouble) && negTinyDouble);
        Assert.True(LogicGateCore.TryConvertToBool(float.Epsilon, out var posTinyFloat) && posTinyFloat);
        Assert.True(LogicGateCore.TryConvertToBool(-float.Epsilon, out var negTinyFloat) && negTinyFloat);
        Assert.True(LogicGateCore.TryConvertToBool("4294967296", out var largeIntText) && largeIntText);

        using var trueDoc = JsonDocument.Parse("true");
        Assert.True(LogicGateCore.TryConvertToBool(trueDoc.RootElement, out var elemTrue) && elemTrue);
        Assert.True(LogicGateCore.TryConvertToBool(JsonValue.Create(0.5)!, out var nodeNum) && nodeNum);
        Assert.False(LogicGateCore.TryConvertToBool(JsonValue.Create(double.NaN)!, out _));

        Assert.True(LogicGateCore.Evaluate("NOR", false, false));
        Assert.False(LogicGateCore.Evaluate("NOR", true, false));
        Assert.False(LogicGateCore.Evaluate("NOR", false, true));
        Assert.False(LogicGateCore.Evaluate("NOR", true, true));
    }
}
