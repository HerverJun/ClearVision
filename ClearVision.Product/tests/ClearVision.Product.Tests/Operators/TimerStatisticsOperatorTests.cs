using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class TimerStatisticsOperatorTests : IDisposable
{
    private readonly TimerStatisticsOperator _operator;
    private readonly IDisposable _authorityScope;

    public TimerStatisticsOperatorTests()
    {
        _authorityScope = TestExecutionAuthorityScope.Enter();
        _operator = new TimerStatisticsOperator(Substitute.For<ILogger<TimerStatisticsOperator>>());
    }

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorType_ShouldBeTimerStatistics()
    {
        Assert.Equal(OperatorType.TimerStatistics, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithCumulativeMode_ShouldAccumulate()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "Cumulative" },
            { "ResetInterval", 0 }
        });

        await _operator.ExecuteAsync(op, null);
        await Task.Delay(25);
        var result = await _operator.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(2, (int)result.OutputData!["Count"]);
        Assert.True(Convert.ToDouble(result.OutputData["TotalMs"]) >= Convert.ToDouble(result.OutputData["AverageMs"]));
        Assert.Equal("Project/Session/Flow/Run/Operator", result.OutputData["StateScope"]);
        Assert.Equal(120, (int)result.OutputData["StateTtlMinutes"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentOperatorIds_ShouldKeepIndependentState()
    {
        var opA = CreateOperator(Guid.NewGuid(), new Dictionary<string, object> { { "Mode", "Cumulative" } });
        var opB = CreateOperator(Guid.NewGuid(), new Dictionary<string, object> { { "Mode", "Cumulative" } });

        await _operator.ExecuteAsync(opA, null);
        await _operator.ExecuteAsync(opA, null);
        var resultB = await _operator.ExecuteAsync(opB, null);

        Assert.True(resultB.IsSuccess);
        Assert.Equal(1, (int)resultB.OutputData!["Count"]);
        Assert.Contains(opB.Id.ToString(), Assert.IsType<string>(resultB.OutputData["StateKey"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithReset_ShouldClearCumulativeState()
    {
        var operatorId = Guid.NewGuid();
        var op = CreateOperator(operatorId, new Dictionary<string, object> { { "Mode", "Cumulative" } });

        await _operator.ExecuteAsync(op, null);
        await _operator.ExecuteAsync(op, null);

        var resetOp = CreateOperator(operatorId, new Dictionary<string, object>
        {
            { "Mode", "Cumulative" },
            { "Reset", true }
        });
        var resetResult = await _operator.ExecuteAsync(resetOp, null);
        var afterReset = await _operator.ExecuteAsync(op, null);

        Assert.True(resetResult.IsSuccess);
        Assert.Equal(0, (int)resetResult.OutputData!["Count"]);
        Assert.Equal(0.0, Convert.ToDouble(resetResult.OutputData["TotalMs"]));
        Assert.True((bool)resetResult.OutputData["ResetApplied"]);
        Assert.Equal(1, (int)afterReset.OutputData!["Count"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithExpiredTtl_ShouldDropOldOperatorState()
    {
        var opA = CreateOperator(Guid.NewGuid(), new Dictionary<string, object>
        {
            { "Mode", "Cumulative" },
            { "StateTtlMinutes", 0 }
        });
        var opB = CreateOperator(Guid.NewGuid(), new Dictionary<string, object> { { "Mode", "Cumulative" } });

        await _operator.ExecuteAsync(opA, null);
        await Task.Delay(5);
        await _operator.ExecuteAsync(opB, null);
        var resultA = await _operator.ExecuteAsync(opA, null);

        Assert.True(resultA.IsSuccess);
        Assert.Equal(1, (int)resultA.OutputData!["Count"]);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "Invalid" } });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseTriggerWithFrameworkKey_NormalizesAndPassesThrough()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "SingleShot" } });
        var inputs = new Dictionary<string, object>
        {
            ["trigger"] = "pulse",
            ["__ExecutionStateKey"] = "framework-timer"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal("pulse", result.OutputData!["Trigger"]);
        Assert.Equal("framework-timer", inputs["__ExecutionStateKey"]);
        Assert.True(inputs.ContainsKey("Trigger"));
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateCaseTriggerKeys_Fails()
    {
        var op = CreateOperator();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Trigger"] = 1,
            ["trigger"] = 2
        });

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_OutOfRangeStateTtlMinutes_FailsWithoutClamping()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["StateTtlMinutes"] = 10_081
        });

        var result = await _operator.ExecuteAsync(op, null);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_NonFiniteTrigger_Fails()
    {
        var op = CreateOperator();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Trigger"] = double.NaN
        });

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_DifferentExecutionScopes_IsolateState()
    {
        var sharedOperatorId = Guid.NewGuid();
        var op = CreateOperator(sharedOperatorId, new Dictionary<string, object> { { "Mode", "Cumulative" } });

        using (TestExecutionAuthorityScope.Enter())
        {
            var r1 = await _operator.ExecuteAsync(op, null);
            var r2 = await _operator.ExecuteAsync(op, null);
            Assert.True(r1.IsSuccess);
            Assert.True(r2.IsSuccess);
            Assert.Equal(2, (int)r2.OutputData!["Count"]);
        }

        using (TestExecutionAuthorityScope.Enter())
        {
            var rOther = await _operator.ExecuteAsync(op, null);
            Assert.True(rOther.IsSuccess);
            Assert.Equal(1, (int)rOther.OutputData!["Count"]);
        }
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        return CreateOperator(Guid.NewGuid(), parameters);
    }

    private static Operator CreateOperator(Guid id, Dictionary<string, object>? parameters = null)
    {
        var op = new Operator(id, "Timer", OperatorType.TimerStatistics, 0, 0);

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
