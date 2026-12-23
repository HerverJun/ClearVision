using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class Sprint3_TypeConvertTests
{
    private readonly ILogger<TypeConvertOperator> _loggerMock;
    private readonly TypeConvertOperator _operator;

    public Sprint3_TypeConvertTests()
    {
        _loggerMock = Substitute.For<ILogger<TypeConvertOperator>>();
        _operator = new TypeConvertOperator(_loggerMock);
    }

    [Theory]
    [InlineData(42, "42")]
    [InlineData(3.14, "3.14")]
    [InlineData(true, "True")]
    public async Task TypeConvert_ToString_ReturnsCorrectString(object value, string expected)
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { { "Input", value } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.OutputData!["AsString"]);
    }

    [Theory]
    [InlineData("42", 42f)]
    [InlineData("3.14", 3.14f)]
    [InlineData(100, 100f)]
    [InlineData(true, 1f)]
    public async Task TypeConvert_ToFloat_ReturnsCorrectFloat(object value, float expected)
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { { "Input", value } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.OutputData!["AsFloat"]);
    }

    [Theory]
    [InlineData("42", 42)]
    [InlineData("100", 100)]
    [InlineData(3.9, 3)]
    [InlineData(true, 1)]
    public async Task TypeConvert_ToInteger_ReturnsCorrectInt(object value, int expected)
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { { "Input", value } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.OutputData!["AsInteger"]);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData("", false)]
    [InlineData("hello", true)]
    public async Task TypeConvert_ToBoolean_ReturnsCorrectBool(object value, bool expected)
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { { "Input", value } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.OutputData!["AsBoolean"]);
    }

    [Fact]
    public async Task TypeConvert_NumberWithFormat_ReturnsFormattedString()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Format", "F2" } });
        var inputs = new Dictionary<string, object> { { "Input", 3.14159 } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal("3.14", result.OutputData!["AsString"]);
    }

    [Fact]
    public async Task TypeConvert_EmptyInput_ReturnsFailure()
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object>();

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task TypeConvert_InputPortKey_ShouldBeSupported()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "TargetType", "Integer" } });
        var inputs = new Dictionary<string, object> { { "Input", "42" } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.OutputData!["Output"]);
    }

    [Fact]
    public async Task TypeConvert_LowercaseInputPort_NormalizesAndSucceeds()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "TargetType", "Integer" } });
        var inputs = new Dictionary<string, object> { { "input", "42" } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(42, result.OutputData!["Output"]);
    }

    [Fact]
    public async Task TypeConvert_DuplicateCaseVariantInputPort_ReturnsFailure()
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { { "Input", "1" }, { "input", "2" } };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("Input", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("$100")]
    public async Task TypeConvert_DirtyLocaleStrings_FallBackToZeroWithoutNumberStylesAny(string value)
    {
        var op = CreateOperator();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Input", value } });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0f, result.OutputData!["AsFloat"]);
        Assert.Equal(0, result.OutputData["AsInteger"]);
    }

    [Fact]
    public async Task TypeConvert_InvalidFormat_ReturnsFailure()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Format", "Q" } });
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Input", 3.14 } });

        Assert.False(result.IsSuccess);
        Assert.Contains("Format", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public async Task TypeConvert_NonFiniteString_ReturnsFailure(string value)
    {
        var op = CreateOperator();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Input", value } });

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task TypeConvert_DoubleNaNAndOverflow_ReturnsFailure()
    {
        var stringOp = CreateOperator();
        var floatOp = CreateOperator(new Dictionary<string, object> { { "TargetType", "Float" } });
        var intOp = CreateOperator(new Dictionary<string, object> { { "TargetType", "Integer" } });

        Assert.False((await _operator.ExecuteAsync(stringOp, new Dictionary<string, object> { { "Input", double.NaN } })).IsSuccess);
        Assert.False((await _operator.ExecuteAsync(floatOp, new Dictionary<string, object> { { "Input", double.MaxValue } })).IsSuccess);
        Assert.False((await _operator.ExecuteAsync(intOp, new Dictionary<string, object> { { "Input", 1e20 } })).IsSuccess);

        var tsResult = await _operator.ExecuteAsync(stringOp, new Dictionary<string, object> { { "Input", 1734950400000L } });
        Assert.True(tsResult.IsSuccess, tsResult.ErrorMessage);
        Assert.Equal("1734950400000", tsResult.OutputData!["Output"]);
        Assert.Equal(0, tsResult.OutputData["AsInteger"]);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public async Task TypeConvert_UnderCommaDecimalCulture_ReturnsInvariantString(string cultureName)
    {
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(cultureName);
            var op = CreateOperator();
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Input", 3.14 } });

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal("3.14", result.OutputData!["AsString"]);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator(Guid.NewGuid(), "TestTypeConvert", OperatorType.TypeConvert, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Format", "Format", "Output format", "string", "", isRequired: false));
        op.AddParameter(new Parameter(Guid.NewGuid(), "TargetType", "TargetType", "Target type", "string", "String", isRequired: false));

        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.UpdateParameter(key, value);
            }
        }

        return op;
    }
}
