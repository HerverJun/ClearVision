using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ComparatorOperatorBatch13Tests
{
    private readonly ComparatorOperator _operator = new(Substitute.For<ILogger<ComparatorOperator>>());

    [Fact]
    public async Task ExecuteAsync_CaseInsensitivePortsAndExtraKey_Succeeds()
    {
        var op = CreateOperator("GreaterThan");
        var inputs = new Dictionary<string, object>
        {
            ["valuea"] = 10.5,
            ["valueb"] = 4.5,
            ["FlowInjected"] = "ignored-and-preserved"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(true, result.OutputData!["Result"]);
        Assert.Equal(6.0, result.OutputData["Difference"]);
        Assert.True(inputs.ContainsKey("FlowInjected"));
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateCaseInsensitivePortKeys_FailsClosed()
    {
        var op = CreateOperator("GreaterThan");
        var inputs = new Dictionary<string, object>
        {
            ["ValueA"] = 10.0,
            ["valuea"] = 5.0
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("ValueA", result.ErrorMessage ?? string.Empty);
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("1,000")]
    public async Task ExecuteAsync_CommaFormattedInput_FailsClosed(string commaText)
    {
        var op = CreateOperator("GreaterThan");
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = commaText,
            ["ValueB"] = 1.0
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("ValueA", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_BoolOrNonFiniteInput_FailsClosed()
    {
        var op = CreateOperator("GreaterThan");

        var boolRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = true,
            ["ValueB"] = 0.0
        });
        Assert.False(boolRes.IsSuccess);

        var nanRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = double.NaN,
            ["ValueB"] = 0.0
        });
        Assert.False(nanRes.IsSuccess);

        var infRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = 1.0,
            ["ValueB"] = double.PositiveInfinity
        });
        Assert.False(infRes.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_NegativeTolerance_MatchesValidateParametersAndFails()
    {
        var op = CreateOperator("Equal");
        op.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", "", "double", -0.5));

        var validation = _operator.ValidateParameters(op);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = 1.0,
            ["ValueB"] = 1.0
        });

        Assert.False(validation.IsValid);
        Assert.False(result.IsSuccess);
        Assert.Contains("Tolerance", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_RangeMinGreaterThanRangeMax_MatchesValidateParametersAndFails()
    {
        var op = CreateOperator("InRange");
        op.AddParameter(new Parameter(Guid.NewGuid(), "RangeMin", "RangeMin", "", "double", 10.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RangeMax", "RangeMax", "", "double", 2.0));

        var validation = _operator.ValidateParameters(op);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = 5.0
        });

        Assert.False(validation.IsValid);
        Assert.False(result.IsSuccess);
        Assert.Contains("RangeMin", result.ErrorMessage ?? string.Empty);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public async Task ExecuteAsync_NonFiniteStringParameter_MatchesValidateParametersAndFails(string badValue)
    {
        var op = CreateOperator("Equal");
        op.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", "", "string", badValue));

        var validation = _operator.ValidateParameters(op);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = 1.0,
            ["ValueB"] = 1.0
        });

        Assert.False(validation.IsValid);
        Assert.False(result.IsSuccess);
        Assert.Contains("Tolerance", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_DifferenceOverflow_FailsClosed()
    {
        var op = CreateOperator("GreaterThan");
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ValueA"] = double.MaxValue,
            ["ValueB"] = -double.MaxValue
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("finite", result.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static Operator CreateOperator(string condition)
    {
        var op = new Operator(Guid.NewGuid(), "cmp-b13", OperatorType.Comparator, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Condition", "Condition", "", "string", condition));
        return op;
    }
}
