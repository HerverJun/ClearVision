using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class CycleCounterOperatorRemediationTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorType_ShouldBeCycleCounter()
    {
        var (sut, _) = CreateSut();
        Assert.Equal(OperatorType.CycleCounter, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_ReadAction_Unlimited_ShouldReturnExpectedMetrics()
    {
        var (sut, context) = CreateSut(initialCount: 3);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Read" },
            { "MaxCycles", 0 }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(3L, Convert.ToInt64(result.OutputData!["CycleCount"]));
        Assert.Equal(0, Convert.ToInt32(result.OutputData["MaxCycles"]));
        Assert.False((bool)result.OutputData["IsLimitReached"]);
        Assert.Equal(-1L, Convert.ToInt64(result.OutputData["RemainingCycles"]));
        Assert.Equal(0d, Convert.ToDouble(result.OutputData["Progress"]));
        context.DidNotReceive().IncrementCycleCount();
        context.DidNotReceive().ResetCycleCount();
    }

    [Fact]
    public async Task ExecuteAsync_ReadAction_WithMaxCycles_ShouldComputeProgressAndRemaining()
    {
        var (sut, _) = CreateSut(initialCount: 2);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Read" },
            { "MaxCycles", 8 }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(2L, Convert.ToInt64(result.OutputData!["CycleCount"]));
        Assert.Equal(8, Convert.ToInt32(result.OutputData["MaxCycles"]));
        Assert.False((bool)result.OutputData["IsLimitReached"]);
        Assert.Equal(6L, Convert.ToInt64(result.OutputData["RemainingCycles"]));
        Assert.Equal(25d, Convert.ToDouble(result.OutputData["Progress"]));
    }

    [Fact]
    public async Task ExecuteAsync_ResetAction_ShouldResetCountToZero()
    {
        var (sut, context) = CreateSut(initialCount: 5);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Reset" },
            { "MaxCycles", 10 }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        context.Received(1).ResetCycleCount();
        Assert.Equal(0L, Convert.ToInt64(result.OutputData!["CycleCount"]));
        Assert.False((bool)result.OutputData["IsLimitReached"]);
        Assert.Equal(10L, Convert.ToInt64(result.OutputData["RemainingCycles"]));
        Assert.Equal(0d, Convert.ToDouble(result.OutputData["Progress"]));
    }

    [Fact]
    public async Task ExecuteAsync_IncrementAction_ShouldIncrementUntilMaxCyclesReached()
    {
        var (sut, context) = CreateSut(initialCount: 1);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Increment" },
            { "MaxCycles", 2 }
        });

        var first = await sut.ExecuteAsync(op, null);
        var second = await sut.ExecuteAsync(op, null);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        context.Received(1).IncrementCycleCount();
        Assert.Equal(2L, Convert.ToInt64(first.OutputData!["CycleCount"]));
        Assert.True((bool)first.OutputData["IsLimitReached"]);
        Assert.Equal(0L, Convert.ToInt64(first.OutputData["RemainingCycles"]));
        Assert.Equal(100d, Convert.ToDouble(first.OutputData["Progress"]));
        Assert.Equal(2L, Convert.ToInt64(second.OutputData!["CycleCount"]));
        Assert.True((bool)second.OutputData["IsLimitReached"]);
    }

    [Fact]
    public async Task ExecuteAsync_IncrementAction_AtLongMaxValue_ShouldReturnFailure()
    {
        var (sut, context) = CreateSut(initialCount: long.MaxValue);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Increment" },
            { "MaxCycles", 0 }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("Int64.MaxValue", result.ErrorMessage ?? string.Empty);
        context.DidNotReceive().IncrementCycleCount();
    }

    [Theory]
    [InlineData("Invalid")]
    [InlineData("")]
    public async Task ValidateParameters_And_ExecuteAsync_InvalidAction_ShouldFail(string action)
    {
        var (sut, _) = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", action }
        });

        Assert.False(sut.ValidateParameters(op).IsValid);
        var result = await sut.ExecuteAsync(op, null);
        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData("-5")]
    [InlineData("1,000")]
    [InlineData("10.5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(true)]
    [InlineData(10.5d)]
    public async Task ValidateParameters_And_ExecuteAsync_InvalidMaxCycles_ShouldFail(object maxCycles)
    {
        var (sut, _) = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Read" },
            { "MaxCycles", maxCycles }
        });

        Assert.False(sut.ValidateParameters(op).IsValid);
        var result = await sut.ExecuteAsync(op, null);
        Assert.False(result.IsSuccess);
        Assert.Contains("MaxCycles", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_MaxCycles_ValidNumericString_ShouldSucceed()
    {
        var (sut, _) = CreateSut(initialCount: 2);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Read" },
            { "MaxCycles", "5" }
        });

        Assert.True(sut.ValidateParameters(op).IsValid);
        var result = await sut.ExecuteAsync(op, null);
        Assert.True(result.IsSuccess);
        Assert.Equal(5, Convert.ToInt32(result.OutputData!["MaxCycles"]));
        Assert.Equal(3L, Convert.ToInt64(result.OutputData["RemainingCycles"]));
    }

    [Fact]
    public async Task ExecuteAsync_MaxCycles_Missing_ShouldDefaultToZero()
    {
        var (sut, _) = CreateSut(initialCount: 1);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Read" }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["MaxCycles"]));
        Assert.Equal(-1L, Convert.ToInt64(result.OutputData["RemainingCycles"]));
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentIncrementWithMaxCycles_ShouldNeverExceedLimit()
    {
        var realContext = new ClearVision.Product.Core.Services.VariableContext();
        var sut = new CycleCounterOperator(Substitute.For<ILogger<CycleCounterOperator>>(), realContext);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Action", "Increment" },
            { "MaxCycles", 25 }
        });

        var tasks = Enumerable.Range(0, 100)
            .Select(_ => Task.Run(() => sut.ExecuteAsync(op, null)))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.IsSuccess, r.ErrorMessage));
        Assert.Equal(25L, realContext.CycleCount);
    }

    private static (CycleCounterOperator Sut, IVariableContext Context) CreateSut(long initialCount = 0)
    {
        var count = initialCount;
        var context = Substitute.For<IVariableContext>();
        context.CycleCount.Returns(_ => count);
        context.When(x => x.ResetCycleCount()).Do(_ => count = 0);
        context.When(x => x.IncrementCycleCount()).Do(_ => count++);
        var sut = new CycleCounterOperator(Substitute.For<ILogger<CycleCounterOperator>>(), context);
        return (sut, context);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("CycleCounter", OperatorType.CycleCounter, 0, 0);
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
