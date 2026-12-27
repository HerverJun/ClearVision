using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class TypeConvertCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_LowercaseInput_NormalizesInPlaceAndPreservesExtraKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["input"] = "42",
            ["Template"] = "ignored"
        };

        var ok = TypeConvertCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("Input"));
        Assert.False(inputs.ContainsKey("input"));
        Assert.Equal("42", inputs["Input"]);
        Assert.Equal("ignored", inputs["Template"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseVariants_ReturnsFailure()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Input"] = "1",
            ["input"] = "2"
        };

        var ok = TypeConvertCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Input", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryNormalizeInputPorts_LegacyValueKey_NotAliasedToInput()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Value"] = 42
        };

        var ok = TypeConvertCore.TryNormalizeInputPorts(inputs, out _);

        Assert.True(ok);
        Assert.False(inputs.ContainsKey("Input"));
        Assert.True(inputs.ContainsKey("Value"));
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("1,000")]
    [InlineData("$100")]
    public void TryConvertToFloat_DirtyLocaleOrCurrencyStrings_NotParsedAsNumbers(string text)
    {
        var ok = TypeConvertCore.TryConvertToFloat(text, out var value, out var error);

        Assert.True(ok, error);
        Assert.Equal(0f, value);
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("$100")]
    [InlineData("1,5")]
    public void TryConvertToInteger_DirtyLocaleOrCurrencyStrings_NotParsedAsNumbers(string text)
    {
        var ok = TypeConvertCore.TryConvertToInteger(text, out var value, out var error);

        Assert.True(ok, error);
        Assert.Equal(0, value);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryConvertAll_NonFiniteString_ReturnsFailure(string text)
    {
        var ok = TypeConvertCore.TryConvertAll(text, "", out _, out var error);

        Assert.False(ok);
        Assert.Contains("non-finite", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryConvertAll_NonFiniteDoubleAndFloat_ReturnsFailure()
    {
        Assert.False(TypeConvertCore.TryConvertAll(double.NaN, "", out _, out _));
        Assert.False(TypeConvertCore.TryConvertAll(double.PositiveInfinity, "", out _, out _));
        Assert.False(TypeConvertCore.TryConvertAll(double.NegativeInfinity, "", out _, out _));
        Assert.False(TypeConvertCore.TryConvertAll(float.NaN, "", out _, out _));
        Assert.False(TypeConvertCore.TryConvertAll(float.PositiveInfinity, "", out _, out _));
    }

    [Fact]
    public void TryConvertAll_OverflowToFloatOrInt_ReturnsFailure()
    {
        Assert.False(TypeConvertCore.TryConvertToFloat(double.MaxValue, out _, out _));
        Assert.False(TypeConvertCore.TryConvertToInteger(1e20, out _, out _));
        Assert.False(TypeConvertCore.TryConvertToInteger(long.MaxValue, out _, out _));
        Assert.False(TypeConvertCore.TryConvertToInteger((double)int.MaxValue + 1.0, out _, out _));
    }

    [Fact]
    public void TryConvertToString_InvalidFormat_ReturnsFailure()
    {
        var ok = TypeConvertCore.TryConvertToString(3.14, "Q", out _, out var error);

        Assert.False(ok);
        Assert.Contains("Format", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void TryConvertAll_UnderCommaDecimalCulture_UsesInvariantCulture(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName);

            var ok = TypeConvertCore.TryConvertAll(3.14, "", out var result, out var error);

            Assert.True(ok, error);
            Assert.Equal("3.14", result.AsString);
            Assert.Equal(3.14f, result.AsFloat);
            Assert.Equal(3, result.AsInteger);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ValidateParameters_InvalidTargetTypeOrFormat_ReturnsInvalid()
    {
        var badTarget = new Operator(Guid.NewGuid(), "tc", OperatorType.TypeConvert, 0, 0);
        badTarget.AddParameter(new Parameter(Guid.NewGuid(), "TargetType", "TargetType", "", "string", "Decimal", isRequired: false));
        Assert.False(TypeConvertCore.ValidateParameters(badTarget).IsValid);

        var badFormat = new Operator(Guid.NewGuid(), "tc", OperatorType.TypeConvert, 0, 0);
        badFormat.AddParameter(new Parameter(Guid.NewGuid(), "Format", "Format", "", "string", "Q", isRequired: false));
        Assert.False(TypeConvertCore.ValidateParameters(badFormat).IsValid);
    }

    [Fact]
    public void TryConvertAll_LargeLongAndDigitsInStringMode_SucceedWithoutUnrelatedOverflow()
    {
        var okTs = TypeConvertCore.TryConvertAll(1734950400000L, "", "String", out var tsResult, out var tsError);
        Assert.True(okTs, tsError);
        Assert.Equal("1734950400000", tsResult.AsString);
        Assert.Equal(0, tsResult.AsInteger);
        Assert.True(tsResult.AsBoolean);

        var okBig = TypeConvertCore.TryConvertAll(new string('9', 40), "", "String", out var bigResult, out var bigError);
        Assert.True(okBig, bigError);
        Assert.Equal(new string('9', 40), bigResult.AsString);
        Assert.Equal(0f, bigResult.AsFloat);
        Assert.Equal(0, bigResult.AsInteger);

        Assert.False(TypeConvertCore.TryConvertToInteger("3000000000", out _, out var intStrErr));
        Assert.Contains("overflow", intStrErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(TypeConvertCore.TryConvertToFloat("3.5e38", out _, out var fltOverflowErr));
        Assert.Contains("overflow", fltOverflowErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryConvertAll_JsonUInt64GuidFormatAndBooleanCommaString_HandledCorrectly()
    {
        using var uintDoc = JsonDocument.Parse("12345678901234567890");
        Assert.True(TypeConvertCore.TryConvertAll(uintDoc.RootElement, "", "String", out var uintRes, out var uintErr), uintErr);
        Assert.Equal("12345678901234567890", uintRes.AsString);

        var guidOp = new Operator(Guid.NewGuid(), "tc", OperatorType.TypeConvert, 0, 0);
        guidOp.AddParameter(new Parameter(Guid.NewGuid(), "Format", "Format", "", "string", "B"));
        Assert.True(TypeConvertCore.ValidateParameters(guidOp).IsValid);

        Assert.True(TypeConvertCore.ConvertToBoolean("0,0"));
        Assert.True(TypeConvertCore.ConvertToBoolean(double.Epsilon));
        Assert.True(TypeConvertCore.ConvertToBoolean(float.Epsilon));
    }

    [Fact]
    public async Task TryConvertToInteger_OverflowStringsAndJsonNull_ShouldFailClosed()
    {
        Assert.False(TypeConvertCore.TryConvertToInteger("99999999999999999999", out _, out var bigIntErr));
        Assert.Contains("overflow", bigIntErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(TypeConvertCore.TryConvertToInteger("1e20", out _, out var sciErr));
        Assert.Contains("overflow", sciErr, StringComparison.OrdinalIgnoreCase);

        var op = new Operator(Guid.NewGuid(), "tc", OperatorType.TypeConvert, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "TargetType", "TargetType", "", "string", "String"));
        var sut = new TypeConvertOperator(Microsoft.Extensions.Logging.Abstractions.NullLogger<TypeConvertOperator>.Instance);
        using var nullDoc = JsonDocument.Parse("null");
        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input"] = nullDoc.RootElement });
        Assert.False(res.IsSuccess);
    }
}
