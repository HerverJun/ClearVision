using System.Globalization;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class StatisticsCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_NormalizesCaseInPlaceAndPreservesFrameworkKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["value"] = 42.5,
            ["__ExecutionStateKey"] = "scope-1"
        };

        var ok = StatisticsCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("Value"));
        Assert.False(inputs.ContainsKey("value"));
        Assert.Equal(42.5, inputs["Value"]);
        Assert.Equal("scope-1", inputs["__ExecutionStateKey"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseKeys_ReturnsFalse()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Value"] = 1.0,
            ["VALUE"] = 2.0
        };

        var ok = StatisticsCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Value", error);
    }

    [Theory]
    [InlineData("WindowSize", 1)]
    [InlineData("WindowSize", 50_001)]
    [InlineData("WindowSize", true)]
    [InlineData("WindowSize", "10.5")]
    [InlineData("WindowSize", "1,000")]
    [InlineData("StateTtlMinutes", 0)]
    [InlineData("StateTtlMinutes", 10_081)]
    [InlineData("StateTtlMinutes", false)]
    [InlineData("USL", "NaN")]
    [InlineData("USL", "Infinity")]
    [InlineData("LSL", "-Infinity")]
    [InlineData("USL", "1,000.5")]
    [InlineData("LSL", true)]
    [InlineData("Reset", "maybe")]
    public void TryParseParameters_InvalidValues_ReturnsFalseWithoutClamping(string paramName, object paramValue)
    {
        var op = new Operator(Guid.NewGuid(), "Stats", OperatorType.Statistics, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, "", "string", paramValue));

        var ok = StatisticsCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryParseParameters_DeDeCulture_ParsesInvariantDecimalPoints()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var op = new Operator(Guid.NewGuid(), "Stats", OperatorType.Statistics, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "USL", "USL", "", "string", "12.5"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "LSL", "LSL", "", "string", "7.5"));

            var ok = StatisticsCore.TryParseParameters(op, out var parameters, out var error);

            Assert.True(ok, error);
            Assert.Equal(12.5, parameters.Usl);
            Assert.Equal(7.5, parameters.Lsl);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void TryParseParameters_LslEqualToUsl_ReturnsFalse()
    {
        var op = new Operator(Guid.NewGuid(), "Stats", OperatorType.Statistics, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "USL", "USL", "", "double", 10.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "LSL", "LSL", "", "double", 10.0));

        var ok = StatisticsCore.TryParseParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("USL", error);
    }

    [Fact]
    public void TryParseParameters_JsonValueBoolAndEmptyOptionalLimit_HandledCorrectly()
    {
        var op = new Operator(Guid.NewGuid(), "Stats", OperatorType.Statistics, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "USL", "USL", "", "string", JsonValue.Create("")!));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Reset", "Reset", "", "bool", JsonValue.Create(true)!));

        var ok = StatisticsCore.TryParseParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Null(parameters.Usl);
        Assert.True(parameters.Reset);
    }

    [Fact]
    public void ComputeSnapshot_ExtremeMagnitudeVariance_UsesScaledComputation()
    {
        var snapshot = StatisticsCore.ComputeSnapshot(new[] { 1e200, -1e200 });

        Assert.True(double.IsFinite(snapshot.Mean));
        Assert.True(double.IsFinite(snapshot.StdDev));
        Assert.Equal(Math.Sqrt(2.0) * 1e200, snapshot.StdDev, 1e186);
    }

    [Fact]
    public void RollingStatisticsStore_FailedSampleDoesNotPoisonWindow()
    {
        var store = new StatisticsCore.RollingStatisticsStore();
        var key = new ExecutionStateKey(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ExecutionSnapshotSource.PersistedProject);
        var parameters = new StatisticsParameters(null, null, WindowSize: 10, StateTtlMinutes: 60, Reset: false);
        var now = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(store.TryRecordAndSnapshot(key, double.MaxValue, in parameters, now, out _, out _, out _));
        Assert.False(store.TryRecordAndSnapshot(key, -double.MaxValue, in parameters, now.AddSeconds(1), out _, out _, out _));
        Assert.True(store.TryRecordAndSnapshot(key, double.MaxValue, in parameters, now.AddSeconds(2), out var recovery, out _, out var err), err);
        Assert.Equal(2, recovery.Count);
        Assert.Equal(double.MaxValue, recovery.Mean);
        Assert.Equal(0.0, recovery.StdDev);
    }

    [Fact]
    public void ComputeSnapshot_LargeOffsetRollingWindow_HasNoDriftOrNegativeVariance()
    {
        const double offset = 1e12;
        var samples = new[] { offset + 1.0, offset + 2.0, offset + 3.0 };

        var snapshot = StatisticsCore.ComputeSnapshot(samples);

        Assert.Equal(3, snapshot.Count);
        Assert.Equal(offset + 2.0, snapshot.Mean, 6);
        Assert.Equal(1.0, snapshot.StdDev, 9);
        Assert.Equal(offset + 1.0, snapshot.Min);
        Assert.Equal(offset + 3.0, snapshot.Max);
        Assert.Equal(2.0, snapshot.Range, 9);
        Assert.True(double.IsFinite(snapshot.Mean));
        Assert.True(double.IsFinite(snapshot.StdDev));
    }

    [Fact]
    public void TryComputeCapability_SingleSampleOrZeroStdDev_SkipsCapabilityWithoutNaN()
    {
        var single = StatisticsCore.ComputeSnapshot(new[] { 10.0 });
        var constant = StatisticsCore.ComputeSnapshot(new[] { 10.0, 10.0, 10.0 });

        Assert.True(StatisticsCore.TryComputeCapability(15.0, 5.0, in single, out var singleMetrics, out _));
        Assert.Null(singleMetrics);

        Assert.True(StatisticsCore.TryComputeCapability(15.0, 5.0, in constant, out var constMetrics, out _));
        Assert.Null(constMetrics);
    }

    [Fact]
    public async Task RollingStatisticsStore_ConcurrentUpdatesAndCleanup_CompletesWithoutDeadlock()
    {
        var store = new StatisticsCore.RollingStatisticsStore(cleanupInterval: TimeSpan.Zero);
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
                var now = baseUtc.AddMinutes(i);
                var snapshot = store.RecordAndSnapshot(key, 1e12 + (i % 7), windowSize: 10, stateTtlMinutes: 1, reset: false, now);
                Assert.True(double.IsFinite(snapshot.Mean));
                Assert.True(double.IsFinite(snapshot.StdDev));
                store.TryCleanupStaleStates(now.AddMinutes(2), force: true);
            }
        }));

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
    }
}
