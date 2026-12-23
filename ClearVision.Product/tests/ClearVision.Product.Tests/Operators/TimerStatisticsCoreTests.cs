using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class TimerStatisticsCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_NormalizesTriggerAndPreservesFrameworkKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["trigger"] = "go",
            ["__ExecutionStateKey"] = "scope-timer"
        };

        var ok = TimerStatisticsCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("Trigger"));
        Assert.False(inputs.ContainsKey("trigger"));
        Assert.Equal("go", inputs["Trigger"]);
        Assert.Equal("scope-timer", inputs["__ExecutionStateKey"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseKeys_ReturnsFalse()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Trigger"] = 1,
            ["TRIGGER"] = 2
        };

        var ok = TimerStatisticsCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Trigger", error);
    }

    [Theory]
    [InlineData("Mode", "Unknown")]
    [InlineData("Mode", 123)]
    [InlineData("ResetInterval", -1)]
    [InlineData("ResetInterval", 1_000_001)]
    [InlineData("ResetInterval", "10.5")]
    [InlineData("ResetInterval", true)]
    [InlineData("StateTtlMinutes", -1)]
    [InlineData("StateTtlMinutes", 10_081)]
    [InlineData("StateTtlMinutes", "1,000")]
    [InlineData("StateTtlMinutes", false)]
    [InlineData("Reset", "invalid-bool")]
    public void TryParseParameters_InvalidValues_ReturnsFalseWithoutClamping(string paramName, object paramValue)
    {
        var op = new Operator(Guid.NewGuid(), "Timer", OperatorType.TimerStatistics, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, "", "string", paramValue));

        var ok = TimerStatisticsCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryValidateTriggerInput_NonFiniteFloat_ReturnsFalse()
    {
        Assert.False(TimerStatisticsCore.TryValidateTriggerInput(
            new Dictionary<string, object> { ["Trigger"] = double.NaN },
            out _));
        Assert.False(TimerStatisticsCore.TryValidateTriggerInput(
            new Dictionary<string, object> { ["Trigger"] = double.PositiveInfinity },
            out _));
        Assert.False(TimerStatisticsCore.TryValidateTriggerInput(
            new Dictionary<string, object> { ["Trigger"] = float.NegativeInfinity },
            out _));
        Assert.True(TimerStatisticsCore.TryValidateTriggerInput(
            new Dictionary<string, object> { ["Trigger"] = 42.0 },
            out _));
        Assert.False(TimerStatisticsCore.TryValidateTriggerInput(
            new Dictionary<string, object> { ["Trigger"] = JsonValue.Create(double.NaN)! },
            out _));

        using var modeDoc = JsonDocument.Parse("\"Cumulative\"");
        var opElem = new Operator(Guid.NewGuid(), "Timer", OperatorType.TimerStatistics, 0, 0);
        opElem.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "", "string", modeDoc.RootElement));
        Assert.True(TimerStatisticsCore.TryParseParameters(opElem, out var elemParams, out var elemErr), elemErr);
        Assert.Equal(TimerStatisticsMode.Cumulative, elemParams.Mode);

        var opNode = new Operator(Guid.NewGuid(), "Timer", OperatorType.TimerStatistics, 0, 0);
        opNode.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "", "string", JsonValue.Create("Cumulative")!));
        Assert.True(TimerStatisticsCore.TryParseParameters(opNode, out var nodeParams, out var nodeErr), nodeErr);
        Assert.Equal(TimerStatisticsMode.Cumulative, nodeParams.Mode);
    }

    [Fact]
    public async Task TimerStatisticsStore_ConcurrentUpdatesAndTtlCleanup_CompletesWithoutDeadlock()
    {
        var store = new TimerStatisticsCore.TimerStatisticsStore();
        var parameters = new TimerStatisticsParameters(
            TimerStatisticsMode.Cumulative,
            ResetInterval: 5,
            StateTtlMinutes: 0,
            Reset: false);
        var baseUtc = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        var projectId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var flowId = Guid.NewGuid();
        var runId = Guid.NewGuid();

        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                var key = new ExecutionStateKey(
                    projectId,
                    sessionId,
                    flowId,
                    runId,
                    new Guid(worker + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)(i % 5)),
                    ExecutionSnapshotSource.PersistedProject);
                var now = baseUtc.AddMilliseconds(i * 10);
                var ok = store.TryRecord(key, parameters, now, out var snapshot, out var error);
                Assert.True(ok, error);
                Assert.True(double.IsFinite(snapshot.ElapsedMs));
                Assert.True(double.IsFinite(snapshot.TotalMs));
                Assert.True(double.IsFinite(snapshot.AverageMs));
            }
        }));

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
    }
}
