using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class ForEachCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_NullDictionary_ReturnsTrue()
    {
        var ok = ForEachCore.TryNormalizeInputPorts(null, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void TryNormalizeInputPorts_NonCanonicalItemsKey_NormalizesInPlaceAndPreservesExtraKeys()
    {
        var items = new List<object> { 1, 2 };
        var inputs = new Dictionary<string, object>
        {
            ["items"] = items,
            ["FrameworkInjectedKey"] = "keep-me"
        };

        var ok = ForEachCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.True(inputs.ContainsKey("Items"));
        Assert.False(inputs.ContainsKey("items"));
        Assert.Same(items, inputs["Items"]);
        Assert.Equal("keep-me", inputs["FrameworkInjectedKey"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateItemsKeys_RejectsConflict()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Items"] = new List<object> { 1 },
            ["items"] = new List<object> { 2 },
            ["OtherKey"] = "ignored"
        };

        var ok = ForEachCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Items", error);
    }

    [Fact]
    public void TryParseParameters_NullOperator_ReturnsFalse()
    {
        var ok = ForEachCore.TryParseParameters(null, out _, out var error);

        Assert.False(ok);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void TryParseParameters_MissingParameters_UsesDefaults()
    {
        var op = CreateBareOperator();

        var ok = ForEachCore.TryParseParameters(op, out var parameters, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.Equal("Parallel", parameters.IoMode);
        Assert.InRange(parameters.MaxParallelism, 1, 64);
        Assert.Equal(30000, parameters.TimeoutMs);
        Assert.True(parameters.FailFast);
        Assert.True(parameters.OrderResults);
    }

    [Theory]
    [InlineData("parallel", "Parallel")]
    [InlineData("SEQUENTIAL", "Sequential")]
    [InlineData("Sequential", "Sequential")]
    public void TryParseParameters_IoMode_CanonicalizesCaseInsensitively(string raw, string expected)
    {
        var op = CreateBareOperator(("IoMode", raw));

        var ok = ForEachCore.TryParseParameters(op, out var parameters, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.Equal(expected, parameters.IoMode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Batch")]
    [InlineData(123)]
    public void TryParseParameters_InvalidIoMode_ReturnsFalse(object? raw)
    {
        var op = CreateBareOperator(("IoMode", raw!));

        var ok = ForEachCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("Parallel", error);
        Assert.Contains("Sequential", error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65)]
    [InlineData("1,0")]
    [InlineData("4.5")]
    [InlineData(4.5)]
    [InlineData(true)]
    [InlineData("abc")]
    [InlineData(null)]
    public void TryParseParameters_InvalidMaxParallelism_ReturnsFalseWithoutClamping(object? raw)
    {
        var op = CreateBareOperator(("MaxParallelism", raw!));

        var ok = ForEachCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("MaxParallelism", error);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("64", 64)]
    [InlineData(8L, 8)]
    public void TryParseParameters_ValidStrictMaxParallelism_Succeeds(object raw, int expected)
    {
        var op = CreateBareOperator(("MaxParallelism", raw));

        var ok = ForEachCore.TryParseParameters(op, out var parameters, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.Equal(expected, parameters.MaxParallelism);
    }

    [Theory]
    [InlineData("Timeout", 999)]
    [InlineData("Timeout", 300001)]
    [InlineData("Timeout", "30,000")]
    [InlineData("Timeout", "1000.0")]
    [InlineData("Timeout", 1500.5)]
    [InlineData("TimeoutMs", 500)]
    [InlineData("TimeoutMs", 400000)]
    [InlineData("TimeoutMs", "2,000")]
    [InlineData("TimeoutMs", null)]
    public void TryParseParameters_InvalidTimeout_ReturnsFalseWithoutClamping(string paramName, object? raw)
    {
        var op = CreateBareOperator((paramName, raw!));

        var ok = ForEachCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains(paramName, error);
    }

    [Fact]
    public void TryParseParameters_TimeoutMsTakesPrecedenceOverTimeout()
    {
        var op = CreateBareOperator(("Timeout", 500), ("TimeoutMs", 5000));

        var ok = ForEachCore.TryParseParameters(op, out var parameters, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.Equal(5000, parameters.TimeoutMs);
    }

    [Theory]
    [InlineData("FailFast", "maybe")]
    [InlineData("FailFast", 1)]
    [InlineData("FailFast", null)]
    [InlineData("OrderResults", "yes")]
    [InlineData("OrderResults", 0)]
    [InlineData("OrderResults", null)]
    public void TryParseParameters_InvalidBoolParam_ReturnsFalse(string paramName, object? raw)
    {
        var op = CreateBareOperator((paramName, raw!));

        var ok = ForEachCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains(paramName, error);
    }

    [Fact]
    public void TryParseParameters_ValidStringBoolParams_Succeed()
    {
        var op = CreateBareOperator(("FailFast", "false"), ("OrderResults", "true"));

        var ok = ForEachCore.TryParseParameters(op, out var parameters, out var error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.False(parameters.FailFast);
        Assert.True(parameters.OrderResults);
    }

    [Theory]
    [InlineData("IoMode", "InvalidMode")]
    [InlineData("MaxParallelism", 0)]
    [InlineData("MaxParallelism", 65)]
    [InlineData("Timeout", 500)]
    [InlineData("TimeoutMs", 400000)]
    public async Task ExecuteAsync_EmptyItemsWithInvalidParameter_FailsInsteadOfShortCircuiting(
        string paramName,
        object invalidValue)
    {
        var sut = CreateOperatorInstance();
        var op = CreateBareOperator((paramName, invalidValue));
        var inputs = new Dictionary<string, object>
        {
            ["Items"] = new List<object>()
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyItemsWithLowercaseItemsKey_NormalizesInPlaceAndPreservesExtraKeys()
    {
        var sut = CreateOperatorInstance();
        var op = CreateBareOperator();
        var inputs = new Dictionary<string, object>
        {
            ["items"] = new List<object>(),
            ["UnrecognizedFrameworkKey"] = 42
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.True(inputs.ContainsKey("Items"));
        Assert.False(inputs.ContainsKey("items"));
        Assert.Equal(42, inputs["UnrecognizedFrameworkKey"]);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateItemsKeys_FailsClosed()
    {
        var sut = CreateOperatorInstance();
        var op = CreateBareOperator();
        var inputs = new Dictionary<string, object>
        {
            ["Items"] = new List<object>(),
            ["items"] = new List<object>()
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("Items", result.ErrorMessage);
    }

    [Theory]
    [InlineData(300_000, 7_159, 2_147_700_000L)]
    [InlineData(30_000, 71_583, 2_147_490_000L)]
    [InlineData(300_000, 100_000, ForEachCore.MaxCancellationDelayMs)]
    [InlineData(300_000, int.MaxValue, ForEachCore.MaxCancellationDelayMs)]
    public void ComputeParallelBatchTimeout_LargeItemCount_ShouldNotOverflowAndStayValidForCancelAfter(
        int timeoutMs,
        int itemCount,
        long expectedMs)
    {
        var timeout = ForEachCore.ComputeParallelBatchTimeout(timeoutMs, itemCount);

        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), timeout);
        Assert.True(timeout > TimeSpan.Zero);

        using var cts = new CancellationTokenSource();
        var ex = Record.Exception(() => cts.CancelAfter(timeout));
        Assert.Null(ex);
    }

    private static ForEachOperator CreateOperatorInstance()
    {
        var logger = Substitute.For<ILogger<ForEachOperator>>();
        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        return new ForEachOperator(logger, scopeFactory);
    }

    private static Operator CreateBareOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator(Guid.NewGuid(), "TestForEachCore", OperatorType.ForEach, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(
                Guid.NewGuid(),
                name,
                name,
                string.Empty,
                "object",
                value));
        }

        return op;
    }
}
