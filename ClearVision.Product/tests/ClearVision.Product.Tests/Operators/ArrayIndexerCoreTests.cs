using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase2")]
public class ArrayIndexerCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitiveAndDoesNotAliasItems()
    {
        var inputs = new Dictionary<string, object>
        {
            ["list"] = new List<int> { 1, 2 },
            ["Items"] = new List<int> { 3, 4 }
        };

        var ok = ArrayIndexerCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("List"));
        Assert.True(inputs.ContainsKey("Items"));
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseKey_ReturnsFalse()
    {
        var inputs = new Dictionary<string, object>
        {
            ["List"] = new List<int> { 1 },
            ["list"] = new List<int> { 2 }
        };

        var ok = ArrayIndexerCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("List", error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("1,000")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("9999999999999")]
    public void TryParseStrictInt_InvalidStringOrNull_ReturnsFalse(object? raw)
    {
        Assert.False(ArrayIndexerCore.TryParseStrictInt(raw, out _, out _));
    }

    [Fact]
    public void TryParseStrictInt_BoolAndFloatingTypes_ReturnFalse()
    {
        Assert.False(ArrayIndexerCore.TryParseStrictInt(true, out _, out _));
        Assert.False(ArrayIndexerCore.TryParseStrictInt(false, out _, out _));
        Assert.False(ArrayIndexerCore.TryParseStrictInt(1.5d, out _, out _));
        Assert.False(ArrayIndexerCore.TryParseStrictInt(1.0f, out _, out _));
        Assert.False(ArrayIndexerCore.TryParseStrictInt(2.0m, out _, out _));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("12", 12)]
    [InlineData(5, 5)]
    public void TryParseStrictInt_ValidInteger_ReturnsTrue(object raw, int expected)
    {
        var ok = ArrayIndexerCore.TryParseStrictInt(raw, out var value, out var error);

        Assert.True(ok, error);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void ValidateParameters_InvalidIndexString_ReturnsInvalid(string indexValue)
    {
        var op = new Operator("idx", OperatorType.ArrayIndexer, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Mode", "string", "Index", true));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Index", "Index", "Index", "string", indexValue, false));

        var result = ArrayIndexerCore.ValidateParameters(op);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void ValidateParameters_BoolIndex_ReturnsInvalid()
    {
        var op = new Operator("idx", OperatorType.ArrayIndexer, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Mode", "string", "Index", true));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Index", "Index", "Index", "bool", true, false));

        Assert.False(ArrayIndexerCore.ValidateParameters(op).IsValid);
    }

    [Fact]
    public void TryValidateMetric_RejectsNonFiniteAndNegativeArea()
    {
        Assert.False(ArrayIndexerCore.TryValidateMetric(float.NaN, false, "Confidence", out _));
        Assert.False(ArrayIndexerCore.TryValidateMetric(float.PositiveInfinity, false, "Confidence", out _));
        Assert.False(ArrayIndexerCore.TryValidateMetric(-1f, true, "Area", out _));
        Assert.True(ArrayIndexerCore.TryValidateMetric(0f, true, "Area", out _));
        Assert.True(ArrayIndexerCore.TryValidateMetric(0.95f, false, "Confidence", out _));
    }

    [Theory]
    [InlineData("MaxConfidence")]
    [InlineData("First")]
    [InlineData("Last")]
    [InlineData("MaxArea")]
    [InlineData("MinArea")]
    public void ValidateParameters_NonIndexModeWithEmptyOrNullIndex_ReturnsValid(string mode)
    {
        var opEmpty = new Operator("idx", OperatorType.ArrayIndexer, 0, 0);
        opEmpty.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Mode", "string", mode, true));
        opEmpty.AddParameter(new Parameter(Guid.NewGuid(), "Index", "Index", "Index", "string", "", false));
        Assert.True(ArrayIndexerCore.ValidateParameters(opEmpty).IsValid);

        var opNull = new Operator("idx", OperatorType.ArrayIndexer, 0, 0);
        opNull.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Mode", "string", mode, true));
        opNull.AddParameter(new Parameter(Guid.NewGuid(), "Index", "Index", "Index", "string", null!, false));
        Assert.True(ArrayIndexerCore.ValidateParameters(opNull).IsValid);
    }

    [Fact]
    public void TryParseStrictInt_JsonScalarValues_HandledCorrectly()
    {
        using var doc = JsonDocument.Parse("3");
        Assert.True(ArrayIndexerCore.TryParseStrictInt(doc.RootElement, out var elemVal, out _));
        Assert.Equal(3, elemVal);
        Assert.True(ArrayIndexerCore.TryParseStrictInt(JsonValue.Create(7)!, out var nodeVal, out _));
        Assert.Equal(7, nodeVal);
        Assert.False(ArrayIndexerCore.TryParseStrictInt(JsonValue.Create(true)!, out _, out _));
    }
}
