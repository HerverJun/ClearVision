using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Hubs;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station;
using ClearVision.Product.Station.Sync;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Integration, TestLane.Pr, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StationBusinessDispatchEndToEndTests
{
    private const string SharedToken = "e2e-dispatch-secret";

    [Fact]
    public async Task StudioToStation_FullBusinessDispatch_DeployRunAndCollectLogs_ShouldStayOnlineAndComplete()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationBusinessDispatchE2E", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "studio.db");
        var exportRoot = Path.Combine(root, "exports");
        var stationDataRoot = Path.Combine(root, "station");
        var stationLogsDir = Path.Combine(stationDataRoot, "logs");
        Directory.CreateDirectory(exportRoot);
        Directory.CreateDirectory(stationLogsDir);

        var stationId = "st-e2e-" + Guid.NewGuid().ToString("N")[..8];
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddLogging();
        builder.Services.AddSignalR(options => options.MaximumReceiveMessageSize = 512 * 1024);
        builder.Services.AddDbContext<VisionDbContext>(options => options.UseSqlite($"Data Source={dbPath}"));
        builder.Services.Configure<StationIngressOptions>(options =>
        {
            options.Enabled = true;
            options.ListenMode = StationIngressListenMode.Lan;
            options.SharedToken = SharedToken;
            options.OfflineThresholdSeconds = 15;
        });
        builder.Services.AddSingleton<StationIngressAuthService>();
        builder.Services.AddSingleton<StationCentralStore>();
        builder.Services.AddSingleton<StationRegistryService>();
        builder.Services.AddSingleton<RuntimePackageValidator>();
        builder.Services.AddSingleton<RuntimePackageLoader>();
        builder.Services.AddSingleton<IWorkflowArtifactAdmissionGate>(_ =>
        {
            var factory = new OperatorFactory();
            return new WorkflowArtifactAdmissionGate(
                new WorkflowLegacyScanner(factory),
                new WorkflowLegacyRepairService(factory),
                new NoOpQuarantineStore());
        });
        builder.Services.AddSingleton<StationPackageStore>();

        await using var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<VisionDbContext>().Database.EnsureCreatedAsync();
        }

        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Test-Admin"))
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, "admin-id"),
                    new Claim(ClaimTypes.Name, "admin"),
                    new Claim(ClaimTypes.Role, UserRole.Admin.ToString())
                ], "TestAdmin"));
            }

            await next();
        });
        app.UseMiddleware<StationIngressIsolationMiddleware>();
        app.MapHub<StationHub>(StationSyncContractDefaults.HubPath);
        app.MapStationEndpoints();
        await app.StartAsync();

        var testServer = app.GetTestServer();
        var adminClient = app.GetTestClient();
        adminClient.DefaultRequestHeaders.Add("X-Test-Admin", "1");

        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ValidateSnapshot(Arg.Any<ExecutionSnapshot>())
            .Returns(new FlowValidationResult { IsValid = true });
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<ProjectVariableExecutionContext>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(new FlowExecutionResult
            {
                IsSuccess = true,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
            });

        await using var runtimeHost = RuntimeHost.CreateForDirectExecution(
            flowExecution,
            new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance),
            new RuntimeResultNormalizer(),
            NullLogger<RuntimeHost>.Instance);

        var syncOptions = Options.Create(new StationSyncOptions
        {
            Enabled = true,
            StudioBaseUrl = "http://localhost",
            SharedToken = SharedToken,
            HeartbeatIntervalSeconds = 1,
            HealthIntervalSeconds = 1,
            SnapshotDebounceMilliseconds = 100,
            SpoolDirectoryPath = Path.Combine(stationDataRoot, "spool"),
            PackageDirectory = Path.Combine(stationDataRoot, "packages"),
            LogDirectory = stationLogsDir
        });
        var settingsStore = new StationLocalSettingsStore(Path.Combine(stationDataRoot, "settings"));
        settingsStore.UpdateStationIdentity(stationId, "line-e2e");
        var siteProfileStore = new StationSiteProfileStore(Path.Combine(stationDataRoot, "profiles"));
        var identityResolver = new StationIdentityResolver(settingsStore);
        var spoolStore = new StationSpoolStore(syncOptions, NullLogger<StationSpoolStore>.Instance);
        var commandResultSpoolStore = new StationCommandResultSpoolStore(syncOptions, NullLogger<StationCommandResultSpoolStore>.Instance);
        var commandExecutionJournalStore = new StationCommandExecutionJournalStore(syncOptions, NullLogger<StationCommandExecutionJournalStore>.Instance);
        var syncSettingsStore = new StationSyncSettingsStore(Path.Combine(stationDataRoot, "station-sync.json"), syncOptions.Value);
        var httpClientFactory = new TestServerHttpClientFactory(testServer);
        var hubClient = new StationHubClient(
            syncOptions,
            NullLogger<StationHubClient>.Instance,
            (hubUrl, token) => new SignalRStationHubConnection(
                new HubConnectionBuilder()
                    .WithUrl(hubUrl, options =>
                    {
                        options.Transports = HttpTransportType.LongPolling;
                        options.HttpMessageHandlerFactory = _ => testServer.CreateHandler();
                        options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                        options.Headers[StationSyncContractDefaults.StationTokenHeaderName] = token;
                    })
                    .Build()));
        var deploymentService = new StationPackageDeploymentService(
            syncOptions,
            runtimeHost,
            settingsStore,
            siteProfileStore,
            NullLogger<StationPackageDeploymentService>.Instance,
            httpClientFactory);
        var logRelayService = new StationLogRelayService(identityResolver, settingsStore, syncOptions);
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(new List<CameraBindingConfig>());

        using var fileLoggerProvider = new StationFileLoggerProvider(stationLogsDir, LogLevel.Information);
        fileLoggerProvider.CreateLogger("E2E").LogInformation("Station E2E log ready for collection.");

        var hostedService = new StationSyncHostedService(
            runtimeHost,
            identityResolver,
            spoolStore,
            commandResultSpoolStore,
            commandExecutionJournalStore,
            hubClient,
            deploymentService,
            logRelayService,
            settingsStore,
            siteProfileStore,
            syncSettingsStore,
            cameraManager,
            syncOptions,
            NullLogger<StationSyncHostedService>.Instance,
            httpClientFactory: httpClientFactory);

        var registry = app.Services.GetRequiredService<StationRegistryService>();
        var packageStore = app.Services.GetRequiredService<StationPackageStore>();

        try
        {
            await hostedService.StartAsync(CancellationToken.None);

            // 1. 等待工站上线注册
            await WaitUntilAsync(
                () => registry.GetStation(stationId) is { IsOnline: true, OnlineState: StationOnlineState.Online },
                TimeSpan.FromSeconds(15),
                "Station should connect and register as Online.");

            // 2. Studio 导出并导入正式运行包 -> 下发 DeployPackage -> Station 下载校验加载
            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var exported = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = CreateMinimalDecisionProject("e2e-prod-pkg"),
                TargetRootDirectory = exportRoot
            });
            var importedManifest = await packageStore.ImportRuntimePackageAsync(exported.PackageRootPath, "admin", CancellationToken.None);

            using var deployResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/deploy-package",
                new StationDeployPackageRequest { PackageId = importedManifest.PackageId });
            deployResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var deployCommand = await deployResponse.Content.ReadFromJsonAsync<StationCommandDto>();
            deployCommand.Should().NotBeNull();

            await WaitUntilAsync(
                () => registry.GetRecentCommands(stationId, 10)
                    .Any(cmd => cmd.CommandId == deployCommand!.CommandId && cmd.Status == StationCommandStatus.Succeeded),
                TimeSpan.FromSeconds(20),
                "DeployPackage command should download, validate, load and report Succeeded.");

            runtimeHost.LoadedPackage.Should().NotBeNull();
            runtimeHost.LoadedPackage!.Manifest.PackageId.Should().Be(importedManifest.PackageId);
            registry.GetStation(stationId)!.IsOnline.Should().BeTrue();

            // 3. Studio 下发 StartRuntime -> Station 执行并将结果推回 Studio
            using var runResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/commands",
                new StationCommandCreateRequest
                {
                    CommandType = StationCommandType.StartRuntime,
                    PayloadJson = "{}"
                });
            runResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var runCommand = await runResponse.Content.ReadFromJsonAsync<StationCommandDto>();
            runCommand.Should().NotBeNull();

            await WaitUntilAsync(
                () => registry.GetRecentCommands(stationId, 10)
                    .Any(cmd => cmd.CommandId == runCommand!.CommandId && cmd.Status == StationCommandStatus.Succeeded) &&
                      registry.GetRecentResults(stationId, 10).Count >= 1,
                TimeSpan.FromSeconds(20),
                "StartRuntime should execute and sync inspection result back to Studio.");

            var syncedResult = registry.GetRecentResults(stationId, 10).First();
            syncedResult.DecisionOutcome.Should().Be(DecisionOutcome.Ok);
            registry.GetStation(stationId)!.IsOnline.Should().BeTrue();

            // 4. Studio 下发 CollectLogs -> Station 打包并 HTTP 上传到 Studio -> 管理员可下载
            using var collectResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/commands",
                new StationCommandCreateRequest
                {
                    CommandType = StationCommandType.CollectLogs,
                    PayloadJson = "{}"
                });
            collectResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var collectCommand = await collectResponse.Content.ReadFromJsonAsync<StationCommandDto>();
            collectCommand.Should().NotBeNull();

            StationCommandDto? completedCollect = null;
            await WaitUntilAsync(
                () =>
                {
                    completedCollect = registry.GetRecentCommands(stationId, 10)
                        .FirstOrDefault(cmd => cmd.CommandId == collectCommand!.CommandId && cmd.Status == StationCommandStatus.Succeeded);
                    return completedCollect != null;
                },
                TimeSpan.FromSeconds(20),
                "CollectLogs should pack, upload to Studio and report studioDownloadUrl.");

            var expectedDownloadUrl = $"/api/stations/{stationId}/diagnostics/logs/collectlogs-{collectCommand!.CommandId}.zip";
            completedCollect!.ResultMessage.Should().Contain($"studioDownloadUrl={expectedDownloadUrl}");

            using var downloadZipResponse = await adminClient.GetAsync(expectedDownloadUrl);
            downloadZipResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var downloadedBytes = await downloadZipResponse.Content.ReadAsByteArrayAsync();
            using var downloadedArchive = new ZipArchive(new MemoryStream(downloadedBytes), ZipArchiveMode.Read);
            downloadedArchive.Entries.Should().Contain(entry => entry.Name.EndsWith(".log", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
            hostedService.Dispose();
            SqliteConnection.ClearAllPools();

            var diagDir = Path.Combine(StationSettingsPaths.GetStudioStationDiagnosticsDirectory(), stationId);
            TryDeleteDir(diagDir);
            TryDeleteDir(root);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout, string failureMessage)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(100);
        }

        predicate().Should().BeTrue(failureMessage);
    }

    private static ProjectDto CreateMinimalDecisionProject(string name)
    {
        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.ResultJudgment)
            ?? throw new InvalidOperationException("Missing operator metadata for ResultJudgment.");
        var operatorDto = new OperatorDto
        {
            Id = Guid.NewGuid(),
            Name = metadata.DisplayName,
            Type = metadata.Type,
            InputPorts = metadata.InputPorts.Select(port => new PortDto
            {
                Id = Guid.NewGuid(),
                Name = port.Name,
                Direction = PortDirection.Input,
                DataType = port.DataType,
                IsRequired = port.IsRequired
            }).ToList(),
            OutputPorts = metadata.OutputPorts.Select(port => new PortDto
            {
                Id = Guid.NewGuid(),
                Name = port.Name,
                Direction = PortDirection.Output,
                DataType = port.DataType
            }).ToList(),
            Parameters = metadata.Parameters.Select(parameter => new ParameterDto
            {
                Id = Guid.NewGuid(),
                Name = parameter.Name,
                DisplayName = parameter.DisplayName,
                Description = parameter.Description,
                DataType = parameter.DataType,
                Value = parameter.DefaultValue,
                DefaultValue = parameter.DefaultValue,
                MinValue = parameter.MinValue,
                MaxValue = parameter.MaxValue,
                IsRequired = parameter.IsRequired,
                Options = parameter.Options
            }).ToList()
        };

        return new ProjectDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "e2e-flow",
                Operators = [operatorDto],
                Connections = []
            }.WithStringDecisionBinding()
        };
    }

    private static void TryDeleteDir(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class TestServerHttpClientFactory(TestServer testServer) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => testServer.CreateClient();
    }

    private sealed class NoOpQuarantineStore : IWorkflowArtifactQuarantineStore
    {
        public void Preserve(WorkflowArtifactQuarantineRecord record)
        {
        }
    }
}
