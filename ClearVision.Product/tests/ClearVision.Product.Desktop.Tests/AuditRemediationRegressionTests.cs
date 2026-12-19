using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.Sync;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class AuditRemediationRegressionTests
{
    [Fact]
    public void MemoryRegistry_WhenSequence2ArrivesBefore1_ShouldHoldCursorAt0UntilGapCloses()
    {
        var registry = CreateRegistry();
        registry.UpsertRegistration("conn-1", new StationRegistrationDto
        {
            StationId = "station-gap-first",
            MachineName = "machine",
            ClientVersion = "1.0.0",
            StartedAtUtc = DateTimeOffset.UtcNow
        });

        var ack2 = registry.UpsertResultSummary("conn-1", BuildResult("station-gap-first", 2));
        ack2.AckedSequenceId.Should().Be(0);

        var ack1 = registry.UpsertResultSummary("conn-1", BuildResult("station-gap-first", 1));
        ack1.AckedSequenceId.Should().Be(2);
    }

    [Fact]
    public async Task CentralStore_WhenSequence2ArrivesBefore1_ShouldHoldCursorAt0UntilGapCloses()
    {
        var root = CreateTempDirectory("cursor-first-gap");
        var provider = CreateSqliteProvider(root);
        try
        {
            var store = CreateCentralStore(provider);
            var ack2 = store.UpsertResultSummary(BuildResult("station-db-gap", 2));
            ack2.LastPersistedSequenceId.Should().Be(0);

            var ack1 = store.UpsertResultSummary(BuildResult("station-db-gap", 1));
            ack1.LastPersistedSequenceId.Should().Be(2);
        }
        finally
        {
            await CleanupAsync(provider, root);
        }
    }

    [Fact]
    public async Task CentralStore_CommandResult_ShouldRejectInvalidTransitionAndPreserveTerminalFields()
    {
        var root = CreateTempDirectory("cmd-transition");
        var provider = CreateSqliteProvider(root);
        try
        {
            var store = CreateCentralStore(provider);
            var cmd = store.CreateCommand("station-cmd", StationCommandType.Ping, "{}", "admin", TimeSpan.FromMinutes(5));

            var invalidBeforeDelivery = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Running,
                ProgressPercent = 50,
                Message = "premature"
            });
            invalidBeforeDelivery.Should().BeNull();

            store.PollCommand("station-cmd").Should().NotBeNull();
            var accepted = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Accepted,
                ProgressPercent = 10,
                Message = "accepted"
            }, out var acceptedChanged);
            accepted.Should().NotBeNull();
            acceptedChanged.Should().BeTrue();

            var running = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Running,
                ProgressPercent = 60,
                Message = "running"
            }, out var runningChanged);
            running.Should().NotBeNull();
            runningChanged.Should().BeTrue();

            // 过时的 Accepted 重放：ACK 放行不堵队头，但不回退 Running 状态且不触发状态变更事件
            var staleAccepted = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Accepted,
                ProgressPercent = 10,
                Message = "stale accepted"
            }, out var staleAcceptedChanged);
            staleAccepted.Should().NotBeNull();
            staleAcceptedChanged.Should().BeFalse();
            staleAccepted!.Status.Should().Be(StationCommandStatus.Running);
            staleAccepted.ProgressPercent.Should().Be(60);

            var completed = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Succeeded,
                ProgressPercent = 100,
                Message = "original ok"
            }, out var completedChanged);
            completed.Should().NotBeNull();
            completedChanged.Should().BeTrue();

            // 终态后过时的 Running 重放：ACK 放行但完整保留 Succeeded 终态字段
            var staleRunning = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Running,
                ProgressPercent = 50,
                Message = "stale running"
            }, out var staleRunningChanged);
            staleRunning.Should().NotBeNull();
            staleRunningChanged.Should().BeFalse();
            staleRunning!.Status.Should().Be(StationCommandStatus.Succeeded);
            staleRunning.ResultMessage.Should().Be("original ok");

            var duplicate = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Succeeded,
                ProgressPercent = 0,
                Message = "overwritten"
            }, out var duplicateChanged);
            duplicate.Should().NotBeNull();
            duplicateChanged.Should().BeFalse();
            duplicate!.ResultMessage.Should().Be("original ok");
            duplicate.ProgressPercent.Should().Be(100);

            var invalidAfterTerminal = store.ReportCommandResult("station-cmd", new StationCommandResultDto
            {
                CommandId = cmd.CommandId,
                StationId = "station-cmd",
                Status = StationCommandStatus.Failed,
                ProgressPercent = 100,
                Message = "late failure"
            });
            invalidAfterTerminal.Should().BeNull();
        }
        finally
        {
            await CleanupAsync(provider, root);
        }
    }

    [Fact]
    public void SpoolStore_WhenStateFileCorruptedAndNoPending_ShouldBackupAndUseHighWatermark()
    {
        var root = CreateTempDirectory("spool-corrupt");
        try
        {
            var statePath = Path.Combine(root, "station-sync-state.json");
            File.WriteAllText(statePath, "{corrupt-json");

            var spool = new StationSpoolStore(
                Options.Create(new StationSyncOptions { SpoolDirectory = root, MaxBufferedResults = 100 }),
                NullLogger<StationSpoolStore>.Instance);

            Directory.GetFiles(root, "station-sync-state.json.corrupt.*").Should().ContainSingle();
            var enqueued = spool.Enqueue(BuildResult("station-corrupt", 0));
            enqueued.SequenceId.Should().BeGreaterThan(1_000_000_000L);
            spool.GetPendingUnavailableRange().ThroughSequenceId.Should().BeGreaterThan(0);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData("123456")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    public void StationIngressAuthService_ShouldAcceptLegacy6DigitAndStrongHexToken(string token)
    {
        var auth = new StationIngressAuthService(
            Options.Create(new StationIngressOptions { Enabled = true, SharedToken = token }),
            NullLogger<StationIngressAuthService>.Instance);

        var okContext = new DefaultHttpContext();
        okContext.Request.Headers[StationSyncContractDefaults.StationTokenHeaderName] = token;
        auth.TryAuthorize(okContext, out _).Should().BeTrue();

        var badContext = new DefaultHttpContext();
        badContext.Request.Headers[StationSyncContractDefaults.StationTokenHeaderName] = "wrong-token";
        auth.TryAuthorize(badContext, out _).Should().BeFalse();
    }

    [Fact]
    public void StationSyncSettingsStore_WriteAndRead_ShouldHandleMismatchedJsonTypesSafely()
    {
        var root = CreateTempDirectory("sync-settings");
        try
        {
            var path = Path.Combine(root, "station.json");
            File.WriteAllText(path, """{"StationSync":{"Enabled":"not-a-bool","StudioBaseUrl":123}}""");

            var store = new StationSyncSettingsStore(
                path,
                new StationSyncOptions { Enabled = true, StudioBaseUrl = "http://localhost:5000" });

            var loaded = store.Current;
            loaded.Enabled.Should().BeTrue();
            loaded.StudioBaseUrl.Should().Be("http://localhost:5000");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task SpoolStore_WhenStudioDatabaseResetsBehindAckedPrefix_ShouldReconcileGapAndAdvanceNewResults()
    {
        var root = CreateTempDirectory("studio-reset-reconcile");
        var dbRoot = CreateTempDirectory("studio-reset-db");
        var provider = CreateSqliteProvider(dbRoot);
        try
        {
            var spool = new StationSpoolStore(
                Options.Create(new StationSyncOptions { SpoolDirectoryPath = root, MaxBufferedResults = 100 }),
                NullLogger<StationSpoolStore>.Instance);

            var first = spool.Enqueue(BuildResult("station-reset", 0));
            var second = spool.Enqueue(BuildResult("station-reset", 0));
            first.SequenceId.Should().Be(1);
            second.SequenceId.Should().Be(2);
            spool.Acknowledge(2);

            var next = spool.Enqueue(BuildResult("station-reset", 0));
            next.SequenceId.Should().Be(3);

            // 模拟 Studio 更换新库后注册返回的游标为 0
            spool.ReconcileServerCursor(0);
            var gap = spool.GetPendingUnavailableRange();
            gap.Should().Be((1L, 2L));

            var store = CreateCentralStore(provider);
            var gapAck = store.ReportResultGap(new StationResultGapDto
            {
                StationId = "station-reset",
                DroppedFromSequenceId = gap.FromSequenceId,
                DroppedThroughSequenceId = gap.ThroughSequenceId,
                Reason = "station-spool-trim",
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            gapAck.LastPersistedSequenceId.Should().Be(2);
            spool.AcknowledgeUnavailableThrough(gap.ThroughSequenceId);
            spool.GetPendingUnavailableRange().Should().Be((0L, 0L));

            var resultAck = store.UpsertResultSummary(next);
            resultAck.LastPersistedSequenceId.Should().Be(3);
        }
        finally
        {
            await CleanupAsync(provider, dbRoot);
            TryDeleteDirectory(root);
        }
    }

    private static StationRegistryService CreateRegistry(StationCentralStore? store = null) =>
        new(
            Options.Create(new StationIngressOptions { OfflineThresholdSeconds = 60 }),
            NullLogger<StationRegistryService>.Instance,
            store);

    private static StationCentralStore CreateCentralStore(ServiceProvider provider) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<StationCentralStore>.Instance);

    private static ServiceProvider CreateSqliteProvider(string root)
    {
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "vision.db");
        var provider = new ServiceCollection()
            .AddDbContext<VisionDbContext>(options => options.UseSqlite($"Data Source={dbPath}"))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<VisionDbContext>().Database.EnsureCreated();
        return provider;
    }

    private static StationResultSummaryDto BuildResult(string stationId, long sequenceId) => new()
    {
        StationId = stationId,
        SequenceId = sequenceId,
        MessageId = $"msg-{stationId}-{sequenceId}-{Guid.NewGuid():N}",
        RunId = $"run-{sequenceId}",
        PackageId = "pkg-1",
        PackageName = "Package",
        FlowHash = "sha256:abc",
        Outcome = RuntimeRunOutcome.Ok,
        ExecutionOutcome = ExecutionOutcome.Succeeded,
        DecisionOutcome = DecisionOutcome.Ok,
        HasJudgmentSignal = true,
        ExecutionTimeMs = 10,
        DiagnosticCode = "OK",
        StartedAtUtc = DateTimeOffset.UtcNow,
        CompletedAtUtc = DateTimeOffset.UtcNow
    };

    private static string CreateTempDirectory(string suffix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ClearVisionAudit-{suffix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task CleanupAsync(ServiceProvider provider, string root)
    {
        await provider.DisposeAsync();
        TryDeleteDirectory(root);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
