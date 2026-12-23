using System.Diagnostics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class DelayOperatorRemediationTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorType_ShouldBeDelay()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.Delay, sut.OperatorType);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(60_001)]
    [InlineData("1,000")]
    [InlineData("10.5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(true)]
    [InlineData(10.5d)]
    public async Task ValidateParameters_And_ExecuteAsync_InvalidMilliseconds_ShouldFail(object milliseconds)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Milliseconds", milliseconds }
        });

        Assert.False(sut.ValidateParameters(op).IsValid);
        var result = await sut.ExecuteAsync(op, null);
        Assert.False(result.IsSuccess);
        Assert.Contains("Milliseconds", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_ZeroMilliseconds_WithoutInput_ReturnsEmptyStringAndNonNegativeElapsed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Milliseconds", 0 }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(string.Empty, result.OutputData!["Output"]);
        Assert.True(Convert.ToInt32(result.OutputData["ElapsedMs"]) >= 0);
    }

    [Fact]
    public async Task ExecuteAsync_CaseInsensitiveInputPort_ShouldNormalizeAndPreserveValueAndExtraKeys()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Milliseconds", 0 }
        });
        var payload = new object();
        var inputs = new Dictionary<string, object>
        {
            { "input", payload },
            { "__FrameworkKey", 42 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Same(payload, result.OutputData!["Output"]);
        Assert.True(inputs.ContainsKey("Input"));
        Assert.False(inputs.ContainsKey("input"));
        Assert.Equal(42, inputs["__FrameworkKey"]);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateInputPortKeys_ShouldFailBeforeEnteringDelay()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Milliseconds", 5_000 }
        });
        var inputs = new Dictionary<string, object>
        {
            { "Input", "a" },
            { "input", "b" }
        };

        var sw = Stopwatch.StartNew();
        var result = await sut.ExecuteAsync(op, inputs);
        sw.Stop();

        Assert.False(result.IsSuccess);
        Assert.Contains("Conflicting", result.ErrorMessage ?? string.Empty);
        Assert.True(sw.ElapsedMilliseconds < 1_000, $"Expected fast failure before delay, took {sw.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task ExecuteAsync_ShortDelay_ShouldSucceedWithMonotonicElapsedMs()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Milliseconds", "15" }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["ElapsedMs"]) >= 0);
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldNotHang()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Milliseconds", 10_000 }
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sut.ExecuteAsync(op, null, cts.Token));
    }

    private static DelayOperator CreateSut()
    {
        return new DelayOperator(Substitute.For<ILogger<DelayOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("Delay", OperatorType.Delay, 0, 0);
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
