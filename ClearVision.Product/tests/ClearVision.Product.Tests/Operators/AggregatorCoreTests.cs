using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase1;DataProcessingPhase2")]
public class AggregatorCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitiveAndPreservesExtraKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["value1"] = 10,
            ["VALUE2"] = 20,
            ["Mode"] = "Average",
            ["Extra"] = "keep"
        };

        var ok = AggregatorCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("Value1"));
        Assert.True(inputs.ContainsKey("Value2"));
        Assert.False(inputs.ContainsKey("value1"));
        Assert.False(inputs.ContainsKey("VALUE2"));
        Assert.Equal("Average", inputs["Mode"]);
        Assert.Equal("keep", inputs["Extra"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseKey_ReturnsFalse()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = 1,
            ["value1"] = 2
        };

        var ok = AggregatorCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Value1", error);
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("abc")]
    public void TryConvertToFiniteDouble_InvalidOrThousandsString_ReturnsFalse(string text)
    {
        var ok = AggregatorCore.TryConvertToFiniteDouble(text, out _, out var isExplicitNonFinite);

        Assert.False(ok);
        Assert.False(isExplicitNonFinite);
    }

    [Fact]
    public void TryConvertToFiniteDouble_Bool_ReturnsFalse()
    {
        Assert.False(AggregatorCore.TryConvertToFiniteDouble(true, out _, out _));
        Assert.False(AggregatorCore.TryConvertToFiniteDouble(false, out _, out _));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void TryConvertToFiniteDouble_ExplicitNonFiniteDouble_FlagsError(double value)
    {
        var ok = AggregatorCore.TryConvertToFiniteDouble(value, out _, out var isExplicitNonFinite);

        Assert.False(ok);
        Assert.True(isExplicitNonFinite);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void TryConvertToFiniteDouble_ExplicitNonFiniteFloat_FlagsError(float value)
    {
        var ok = AggregatorCore.TryConvertToFiniteDouble(value, out _, out var isExplicitNonFinite);

        Assert.False(ok);
        Assert.True(isExplicitNonFinite);
    }

    [Fact]
    public void TryComputeStatistics_Overflow_ReturnsFalse()
    {
        var values = new[] { double.MaxValue, double.MaxValue };

        var ok = AggregatorCore.TryComputeStatistics(values, out _, out _, out _, out var error);

        Assert.False(ok);
        Assert.Contains("overflow", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryComputeStatistics_NonAverageModeIgnoresSumOverflowAndCancelingAverageSucceeds()
    {
        var maxValues = new[] { double.MaxValue, double.MaxValue };
        Assert.True(AggregatorCore.TryComputeStatistics(maxValues, requireFiniteAverage: false, out var max, out var min, out var avg, out var err), err);
        Assert.Equal(double.MaxValue, max);
        Assert.Equal(double.MaxValue, min);
        Assert.Equal(0.0, avg);

        var canceling = new[] { 1e308, 1e308, -1e308 };
        Assert.True(AggregatorCore.TryComputeStatistics(canceling, requireFiniteAverage: true, out var cMax, out var cMin, out var cAvg, out var cErr), cErr);
        Assert.Equal(1e308, cMax);
        Assert.Equal(-1e308, cMin);
        Assert.Equal(1e308 / 3.0, cAvg, 1e295);
    }

    [Fact]
    public void TryConvertToFiniteDouble_JsonElementNullAndUInt64_HandledSafely()
    {
        using var nullDoc = JsonDocument.Parse("null");
        Assert.False(AggregatorCore.TryConvertToFiniteDouble(nullDoc.RootElement, out _, out var isNonFinite));
        Assert.False(isNonFinite);

        Assert.True(AggregatorCore.TryConvertToFiniteDouble(JsonValue.Create(12345678901234567168UL)!, out var exactUlVal, out _));
        Assert.Equal(12345678901234567168.0, exactUlVal);

        // .NET 8 x64 without AVX-512 rounds ulong >= 2^63 to double via signed conversion + 2^64 (up to 1 ULP).
        Assert.True(AggregatorCore.TryConvertToFiniteDouble(JsonValue.Create(12345678901234567890UL)!, out var ulVal, out _));
        Assert.InRange(ulVal, Math.BitDecrement(12345678901234567890.0), Math.BitIncrement(12345678901234567890.0));
    }

    [Fact]
    public void ValidateParameters_MatchesTryParseMode()
    {
        var validOp = new Operator("agg", OperatorType.Aggregator, 0, 0);
        validOp.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Mode", "string", "Min", true));
        Assert.True(AggregatorCore.ValidateParameters(validOp).IsValid);

        var invalidOp = new Operator("agg", OperatorType.Aggregator, 0, 0);
        invalidOp.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Mode", "string", "Sum", true));
        Assert.False(AggregatorCore.ValidateParameters(invalidOp).IsValid);
    }
}
