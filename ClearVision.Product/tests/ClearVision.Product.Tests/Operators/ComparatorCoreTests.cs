using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ComparatorCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitiveAndPreservesExtraKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["valuea"] = 8.0,
            ["VALUEb"] = 3.0,
            ["ExtraFrameworkKey"] = 42
        };

        var ok = ComparatorCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.Equal(3, inputs.Count);
        Assert.True(inputs.ContainsKey("ValueA"));
        Assert.True(inputs.ContainsKey("ValueB"));
        Assert.Equal(42, inputs["ExtraFrameworkKey"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseInsensitiveKeys_ReturnsConflictError()
    {
        var inputs = new Dictionary<string, object>
        {
            ["ValueB"] = 1.0,
            ["valueb"] = 2.0
        };

        var ok = ComparatorCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("ValueB", error);
        Assert.Contains("冲突", error);
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("1,000")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("abc")]
    public void TryConvertToFiniteDouble_RejectsInvalidAndCommaStrings(string raw)
    {
        Assert.False(ComparatorCore.TryConvertToFiniteDouble(raw, out _, out _));
    }

    [Fact]
    public void TryConvertToFiniteDouble_RejectsBoolAndNonFiniteValues()
    {
        Assert.False(ComparatorCore.TryConvertToFiniteDouble(true, out _, out _));
        Assert.False(ComparatorCore.TryConvertToFiniteDouble(false, out _, out _));
        Assert.False(ComparatorCore.TryConvertToFiniteDouble(double.NaN, out _, out _));
        Assert.False(ComparatorCore.TryConvertToFiniteDouble(double.PositiveInfinity, out _, out _));
        Assert.False(ComparatorCore.TryConvertToFiniteDouble(double.NegativeInfinity, out _, out _));
    }

    [Fact]
    public void TryParseParameters_NegativeTolerance_ReturnsInvalid()
    {
        var op = new Operator(Guid.NewGuid(), "cmp", OperatorType.Comparator, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Condition", "Condition", "", "string", "Equal"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", "", "double", -0.1));

        var ok = ComparatorCore.TryParseParameters(op, out _, out var error);
        var validation = ComparatorCore.ValidateParameters(op);

        Assert.False(ok);
        Assert.False(validation.IsValid);
        Assert.Contains("Tolerance", error);
    }

    [Fact]
    public void TryParseParameters_RangeMinGreaterThanRangeMax_ReturnsInvalid()
    {
        var op = new Operator(Guid.NewGuid(), "cmp", OperatorType.Comparator, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Condition", "Condition", "", "string", "InRange"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RangeMin", "RangeMin", "", "double", 10.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RangeMax", "RangeMax", "", "double", 5.0));

        var ok = ComparatorCore.TryParseParameters(op, out _, out var error);
        var validation = ComparatorCore.ValidateParameters(op);

        Assert.False(ok);
        Assert.False(validation.IsValid);
        Assert.Contains("RangeMin", error);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1,5")]
    public void TryParseParameters_InvalidDoubleParamString_ReturnsInvalid(string badValue)
    {
        var op = new Operator(Guid.NewGuid(), "cmp", OperatorType.Comparator, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Condition", "Condition", "", "string", "Equal"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "CompareValue", "CompareValue", "", "string", badValue));

        var ok = ComparatorCore.TryParseParameters(op, out _, out var error);
        var validation = ComparatorCore.ValidateParameters(op);

        Assert.False(ok);
        Assert.False(validation.IsValid);
        Assert.Contains("CompareValue", error);
    }
}
