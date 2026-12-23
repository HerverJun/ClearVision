using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform")]
public class MathOperationCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitiveAndPreservesExtraKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["valuea"] = 10.0,
            ["VALUEB"] = 5.0,
            ["CustomInjectedParam"] = "keep-me"
        };

        var ok = MathOperationCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.Equal(3, inputs.Count);
        Assert.True(inputs.ContainsKey("ValueA"));
        Assert.True(inputs.ContainsKey("ValueB"));
        Assert.True(inputs.ContainsKey("CustomInjectedParam"));
        Assert.False(inputs.ContainsKey("valuea"));
        Assert.False(inputs.ContainsKey("VALUEB"));
        Assert.Equal(10.0, inputs["ValueA"]);
        Assert.Equal(5.0, inputs["ValueB"]);
        Assert.Equal("keep-me", inputs["CustomInjectedParam"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseInsensitiveKeys_ReturnsConflictError()
    {
        var inputs = new Dictionary<string, object>
        {
            ["ValueA"] = 1.0,
            ["valuea"] = 2.0
        };

        var ok = MathOperationCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("ValueA", error);
        Assert.Contains("冲突", error);
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("1,000")]
    [InlineData("1,234.56")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("")]
    [InlineData("abc")]
    public void TryConvertToFiniteDouble_RejectsInvalidOrThousandsCommaStrings(string raw)
    {
        var ok = MathOperationCore.TryConvertToFiniteDouble(raw, out _, out _);
        Assert.False(ok);
    }

    [Fact]
    public void TryConvertToFiniteDouble_RejectsBooleanAndNonFiniteDoubles()
    {
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(true, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(false, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(double.NaN, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(double.PositiveInfinity, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(double.NegativeInfinity, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(float.NaN, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(float.PositiveInfinity, out _, out _));
    }

    [Fact]
    public void TryConvertToFiniteDouble_AcceptsStandardNumericTypesAndInvariantStrings()
    {
        Assert.True(MathOperationCore.TryConvertToFiniteDouble((byte)3, out var v1, out _));
        Assert.Equal(3.0, v1);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble((sbyte)-3, out var v2, out _));
        Assert.Equal(-3.0, v2);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble((short)4, out var v3, out _));
        Assert.Equal(4.0, v3);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble((ushort)5, out var v4, out _));
        Assert.Equal(5.0, v4);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(6, out var v5, out _));
        Assert.Equal(6.0, v5);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(7u, out var v6, out _));
        Assert.Equal(7.0, v6);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(8L, out var v7, out _));
        Assert.Equal(8.0, v7);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(9ul, out var v8, out _));
        Assert.Equal(9.0, v8);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(10.5m, out var v9, out _));
        Assert.Equal(10.5, v9);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(" 12.25 ", out var v10, out _));
        Assert.Equal(12.25, v10);
    }

    [Fact]
    public void TryParseParameters_InvalidOperation_ReturnsFalse()
    {
        var op = new Operator(Guid.NewGuid(), "math", OperatorType.MathOperation, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "string", "Unknown"));

        var ok = MathOperationCore.TryParseParameters(op, out _, out var error);
        var validation = MathOperationCore.ValidateParameters(op);

        Assert.False(ok);
        Assert.False(validation.IsValid);
        Assert.Contains("Operation", error);
    }

    [Fact]
    public void TryCompute_NegativeSqrtAndZeroDivisorAndOverflow_ReturnFalse()
    {
        Assert.False(MathOperationCore.TryCompute("Sqrt", -4, 0, out _, out var sqrtErr));
        Assert.Contains("negative", sqrtErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(MathOperationCore.TryCompute("Divide", 10, 0, out _, out var divErr));
        Assert.Contains("Divisor", divErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(MathOperationCore.TryCompute("Modulo", 10, 0, out _, out var modErr));
        Assert.Contains("Modulo", modErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(MathOperationCore.TryCompute("Power", 1e308, 2, out _, out var ovfErr));
        Assert.Contains("finite", ovfErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryConvertToFiniteDouble_JsonScalars_UnwrapsAndValidates()
    {
        using var numDoc = JsonDocument.Parse("12.5");
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(numDoc.RootElement, out var elemVal, out _));
        Assert.Equal(12.5, elemVal);
        Assert.True(MathOperationCore.TryConvertToFiniteDouble(JsonValue.Create(3.5)!, out var nodeVal, out _));
        Assert.Equal(3.5, nodeVal);
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(JsonValue.Create(true)!, out _, out _));
        Assert.False(MathOperationCore.TryConvertToFiniteDouble(JsonValue.Create(double.NaN)!, out _, out _));
    }
}
