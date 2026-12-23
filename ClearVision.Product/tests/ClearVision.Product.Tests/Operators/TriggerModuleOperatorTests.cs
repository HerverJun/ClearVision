using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint5_Phase2")]
public class TriggerModuleOperatorTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorType_ShouldBeTriggerModule()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.TriggerModule, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_TimerMode_ShouldRespectInterval()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "Timer" },
            { "Interval", 1000 },
            { "AutoRepeat", true }
        });

        var first = await sut.ExecuteAsync(op, null);
        var second = await sut.ExecuteAsync(op, null);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotNull(first.OutputData);
        Assert.NotNull(second.OutputData);
        Assert.True((bool)first.OutputData!["Triggered"]);
        Assert.False((bool)second.OutputData!["Triggered"]);
        Assert.Equal(1, Convert.ToInt32(second.OutputData["TriggerCount"]));
    }

    [Fact]
    public async Task ExecuteAsync_TimerMode_ShouldKeepIntervalStatePerOperatorInstance()
    {
        var sut = CreateSut();
        var parameters = new Dictionary<string, object>
        {
            { "TriggerMode", "Timer" },
            { "Interval", 1000 },
            { "AutoRepeat", true }
        };
        var firstOperator = CreateOperator(parameters);
        var secondOperator = CreateOperator(parameters);

        var firstOperatorFirstRun = await sut.ExecuteAsync(firstOperator, null);
        var firstOperatorSecondRun = await sut.ExecuteAsync(firstOperator, null);
        var secondOperatorFirstRun = await sut.ExecuteAsync(secondOperator, null);

        Assert.True(firstOperatorFirstRun.IsSuccess);
        Assert.True(firstOperatorSecondRun.IsSuccess);
        Assert.True(secondOperatorFirstRun.IsSuccess);
        Assert.True((bool)firstOperatorFirstRun.OutputData!["Triggered"]);
        Assert.False((bool)firstOperatorSecondRun.OutputData!["Triggered"]);
        Assert.True((bool)secondOperatorFirstRun.OutputData!["Triggered"]);
        Assert.Equal(1, Convert.ToInt32(secondOperatorFirstRun.OutputData["TriggerCount"]));
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "TriggerMode", "InvalidMode" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_ExternalSignalModeWithoutSignal_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "ExternalSignal" }
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>());

        Assert.False(result.IsSuccess);
        Assert.Contains("Signal input is required", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidTriggerMode_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "TriggerMode", "InvalidMode" } });

        var result = await sut.ExecuteAsync(op, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("TriggerMode", result.ErrorMessage ?? string.Empty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(3_600_001)]
    public void ValidateParameters_TimerMode_IntervalOutOfRange_ShouldReturnInvalid(int interval)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "Timer" },
            { "Interval", interval }
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("10.5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(true)]
    [InlineData(10.5d)]
    public void ValidateParameters_TimerMode_NonIntegerInterval_ShouldReturnInvalid(object interval)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "Timer" },
            { "Interval", interval }
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3_600_001)]
    [InlineData("1,000")]
    [InlineData("12.5")]
    public async Task ExecuteAsync_TimerMode_InvalidInterval_ShouldReturnFailureWithoutClamping(object interval)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "Timer" },
            { "Interval", interval }
        });

        var result = await sut.ExecuteAsync(op, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("Interval", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_ExternalSignal_CaseInsensitiveSignalPort_ShouldNormalizeAndPreserveExtraKeys()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "ExternalSignal" }
        });
        var inputs = new Dictionary<string, object>
        {
            { "signal", true },
            { "__FrameworkContext", "keep-me" }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True((bool)result.OutputData!["Triggered"]);
        Assert.Equal(1, Convert.ToInt32(result.OutputData["TriggerCount"]));
        Assert.True(inputs.ContainsKey("Signal"));
        Assert.False(inputs.ContainsKey("signal"));
        Assert.Equal("keep-me", inputs["__FrameworkContext"]);
    }

    [Fact]
    public async Task ExecuteAsync_ExternalSignal_DuplicateSignalKeys_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "ExternalSignal" }
        });
        var inputs = new Dictionary<string, object>
        {
            { "Signal", true },
            { "signal", false }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("Conflicting", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_SoftwareMode_ShouldAlwaysTriggerAndIncrementCount()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "Software" }
        });

        var first = await sut.ExecuteAsync(op, null);
        var second = await sut.ExecuteAsync(op, null);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True((bool)first.OutputData!["Triggered"]);
        Assert.True((bool)second.OutputData!["Triggered"]);
        Assert.Equal(2, Convert.ToInt32(second.OutputData["TriggerCount"]));
    }

    [Fact]
    public async Task ExecuteAsync_TimerMode_AutoRepeatFalse_ShouldTriggerOnlyOnce()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "Timer" },
            { "Interval", 1 },
            { "AutoRepeat", false }
        });

        var first = await sut.ExecuteAsync(op, null);
        await Task.Delay(15);
        var second = await sut.ExecuteAsync(op, null);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True((bool)first.OutputData!["Triggered"]);
        Assert.False((bool)second.OutputData!["Triggered"]);
        Assert.Equal(1, Convert.ToInt32(second.OutputData["TriggerCount"]));
    }

    [Fact]
    public async Task ExecuteAsync_ExternalSignal_FalseSignal_ShouldReturnSuccessWithTriggeredFalse()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "TriggerMode", "ExternalSignal" }
        });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Signal", false } });

        Assert.True(result.IsSuccess);
        Assert.False((bool)result.OutputData!["Triggered"]);
        Assert.Equal(0, Convert.ToInt32(result.OutputData["TriggerCount"]));
    }

    private static TriggerModuleOperator CreateSut()
    {
        return new TriggerModuleOperator(Substitute.For<ILogger<TriggerModuleOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("Trigger", OperatorType.TriggerModule, 0, 0);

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
