using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Configuration;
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
public sealed class StationSimplePairingAndPushTests
{
    [Fact]
    public async Task TrustedLan_EmptyToken_FullBusinessDispatchAndZeroDelayPush_ShouldCompleteFast()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionTrustedLanE2E", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "studio.db");
        var exportRoot = Path.Combine(root, "exports");
        var stationDataRoot = Path.Combine(root, "station");
        var stationLogsDir = Path.Combine(stationDataRoot, "logs");
        Directory.CreateDirectory(exportRoot);
        Directory.CreateDirectory(stationLogsDir);

        var stationId = "st-lan-" + Guid.NewGuid().ToString("N")[..8];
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
            options.AuthMode = StationIngressAuthMode.TrustedLan;
            options.SharedToken = string.Empty;
            options.BoundAnyIp = true;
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
            if (context.Request.Headers.TryGetValue("X-Test-RemoteIp", out var remoteIp) &&
                IPAddress.TryParse(remoteIp.ToString(), out var parsedIp))
            {
                context.Connection.RemoteIpAddress = parsedIp;
            }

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
        app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
        app.MapHub<StationHub>(StationSyncContractDefaults.HubPath);
        app.MapStationEndpoints();
        await app.StartAsync();

        // Startup validator should accept Lan + TrustedLan with empty SharedToken.
        var validator = new StationIngressOptionsValidator();
        validator.Validate(null, app.Services.GetRequiredService<IOptions<StationIngressOptions>>().Value)
            .Succeeded.Should().BeTrue();

        var testServer = app.GetTestServer();
        var adminClient = app.GetTestClient();
        adminClient.DefaultRequestHeaders.Add("X-Test-Admin", "1");

        // Remote non-station endpoints must stay isolated even in TrustedLan mode.
        using (var remoteBrowserReq = new HttpRequestMessage(HttpMethod.Get, "/api/stations"))
        {
            remoteBrowserReq.Headers.Add("X-Test-RemoteIp", "192.168.10.99");
            using var remoteBrowserRes = await testServer.CreateClient().SendAsync(remoteBrowserReq);
            remoteBrowserRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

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

        // Deliberately use a 60s heartbeat interval to prove SignalR CommandAvailable push wakes Station immediately.
        var syncOptions = Options.Create(new StationSyncOptions
        {
            Enabled = true,
            StudioBaseUrl = "http://localhost",
            SharedToken = string.Empty,
            HeartbeatIntervalSeconds = 60,
            HealthIntervalSeconds = 60,
            SnapshotDebounceMilliseconds = 100,
            SpoolDirectoryPath = Path.Combine(stationDataRoot, "spool"),
            PackageDirectory = Path.Combine(stationDataRoot, "packages"),
            LogDirectory = stationLogsDir
        });
        var settingsStore = new StationLocalSettingsStore(Path.Combine(stationDataRoot, "settings"));
        settingsStore.UpdateStationIdentity(stationId, "line-trusted-lan");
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
                        if (!string.IsNullOrWhiteSpace(token))
                        {
                            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                            options.Headers[StationSyncContractDefaults.StationTokenHeaderName] = token;
                        }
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
        fileLoggerProvider.CreateLogger("TrustedLan").LogInformation("TrustedLan station log entry.");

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

            // 1. Station connects with empty token and registers online.
            await WaitUntilAsync(
                () => registry.GetStation(stationId) is { IsOnline: true, OnlineState: StationOnlineState.Online },
                TimeSpan.FromSeconds(15),
                "Station should register online without token under TrustedLan mode.");

            // Let the initial sync iteration go to sleep in WaitForNextSignalAsync (60s interval).
            await Task.Delay(600);

            // 2. Dispatch Ping and verify SignalR CommandAvailable wakes Station well under the 60s heartbeat interval.
            var sw = Stopwatch.StartNew();
            using var pingResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/commands",
                new StationCommandCreateRequest { CommandType = StationCommandType.Ping, PayloadJson = "{}" });
            pingResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var pingCmd = await pingResponse.Content.ReadFromJsonAsync<StationCommandDto>();

            await WaitUntilAsync(
                () => registry.GetRecentCommands(stationId, 10)
                    .Any(cmd => cmd.CommandId == pingCmd!.CommandId && cmd.Status == StationCommandStatus.Succeeded),
                TimeSpan.FromSeconds(10),
                "Ping command should wake up via CommandAvailable push instead of waiting 60s for next heartbeat.");
            sw.Stop();
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));

            // 3. Deploy production package + StartRuntime + CollectLogs all without token.
            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var exported = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = CreateMinimalDecisionProject("trusted-lan-pkg"),
                TargetRootDirectory = exportRoot
            });
            var importedManifest = await packageStore.ImportRuntimePackageAsync(exported.PackageRootPath, "admin", CancellationToken.None);

            using var deployResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/deploy-package",
                new StationDeployPackageRequest { PackageId = importedManifest.PackageId });
            deployResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var deployCmd = await deployResponse.Content.ReadFromJsonAsync<StationCommandDto>();

            await WaitUntilAsync(
                () => registry.GetRecentCommands(stationId, 10)
                    .Any(cmd => cmd.CommandId == deployCmd!.CommandId && cmd.Status == StationCommandStatus.Succeeded),
                TimeSpan.FromSeconds(15),
                "DeployPackage should download and activate without token under TrustedLan.");

            using var runResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/commands",
                new StationCommandCreateRequest { CommandType = StationCommandType.StartRuntime, PayloadJson = "{}" });
            runResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var runCmd = await runResponse.Content.ReadFromJsonAsync<StationCommandDto>();

            await WaitUntilAsync(
                () => registry.GetRecentCommands(stationId, 10)
                    .Any(cmd => cmd.CommandId == runCmd!.CommandId && cmd.Status == StationCommandStatus.Succeeded) &&
                      registry.GetRecentResults(stationId, 10).Count >= 1,
                TimeSpan.FromSeconds(15),
                "StartRuntime should complete and push result under TrustedLan.");

            using var collectResponse = await adminClient.PostAsJsonAsync(
                $"/api/stations/{stationId}/commands",
                new StationCommandCreateRequest { CommandType = StationCommandType.CollectLogs, PayloadJson = "{}" });
            collectResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var collectCmd = await collectResponse.Content.ReadFromJsonAsync<StationCommandDto>();

            await WaitUntilAsync(
                () => registry.GetRecentCommands(stationId, 10)
                    .Any(cmd => cmd.CommandId == collectCmd!.CommandId &&
                                cmd.Status == StationCommandStatus.Succeeded &&
                                (cmd.ResultMessage ?? string.Empty).Contains("studioDownloadUrl=", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(15),
                "CollectLogs should upload zip bundle without token under TrustedLan.");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
            hostedService.Dispose();
            SqliteConnection.ClearAllPools();
            TryDeleteDir(Path.Combine(StationSettingsPaths.GetStudioStationDiagnosticsDirectory(), stationId));
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task HotApplySettings_SamePortModeAndAuthToggle_ShouldApplyWithoutStudioRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionHotApplyTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new StationCommunicationSettingsStore(
                Path.Combine(root, "studio.json"),
                Path.Combine(root, "station-sync.json"));

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddLogging();
            builder.Services.Configure<StationIngressOptions>(options =>
            {
                options.Enabled = false;
                options.ListenMode = StationIngressListenMode.Loopback;
                options.AuthMode = StationIngressAuthMode.SharedToken;
                options.Port = 5000;
                options.BoundAnyIp = true;
            });
            builder.Services.AddSingleton(store);
            builder.Services.AddSingleton<StationIngressAuthService>();

            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-RemoteIp", out var ip) &&
                    IPAddress.TryParse(ip.ToString(), out var parsed))
                {
                    context.Connection.RemoteIpAddress = parsed;
                }

                if (context.Request.Headers.ContainsKey("X-Test-Admin"))
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, "admin"),
                        new Claim(ClaimTypes.Role, UserRole.Admin.ToString())
                    ], "TestAdmin"));
                }

                await next();
            });
            app.UseMiddleware<StationIngressIsolationMiddleware>();
            app.MapGet("/health", () => Results.Ok(new { ok = true }));
            app.MapGet("/station-auth-check", (StationIngressAuthService auth, HttpContext ctx) =>
                auth.TryAuthorize(ctx, out var reason)
                    ? Results.Ok(new { authorized = true })
                    : Results.Json(new { authorized = false, reason }, statusCode: StatusCodes.Status401Unauthorized));
            app.MapStationCommunicationEndpoints();
            await app.StartAsync();

            var client = app.GetTestClient();
            var adminClient = app.GetTestClient();
            adminClient.DefaultRequestHeaders.Add("X-Test-Admin", "1");

            // Disabled initially: remote /health is blocked with 403.
            using (var blockedReq = new HttpRequestMessage(HttpMethod.Get, "/health"))
            {
                blockedReq.Headers.Add("X-Test-RemoteIp", "192.168.1.50");
                using var blockedRes = await client.SendAsync(blockedReq);
                blockedRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            }

            // Switch to LanController + TrustedLan on same port 5000 -> hot-applied, no Studio restart needed.
            using (var putRes = await adminClient.PutAsJsonAsync("/api/station-communication/settings", new
            {
                mode = "LanController",
                authMode = "TrustedLan",
                port = 5000,
                lanHost = "192.168.1.10",
                localStationSyncEnabled = true
            }))
            {
                putRes.StatusCode.Should().Be(HttpStatusCode.OK);
                using var doc = JsonDocument.Parse(await putRes.Content.ReadAsStringAsync());
                doc.RootElement.GetProperty("authMode").GetString().Should().Be("TrustedLan");
                doc.RootElement.GetProperty("requiresRestart").GetProperty("studio").GetBoolean().Should().BeFalse();
            }

            // Remote /health and token-less station auth now succeed immediately.
            using (var openReq = new HttpRequestMessage(HttpMethod.Get, "/health"))
            {
                openReq.Headers.Add("X-Test-RemoteIp", "192.168.1.50");
                using var openRes = await client.SendAsync(openReq);
                openRes.StatusCode.Should().Be(HttpStatusCode.OK);
            }

            using (var authRes = await client.GetAsync("/station-auth-check"))
            {
                authRes.StatusCode.Should().Be(HttpStatusCode.OK);
            }

            // TrustedLan does not use a shared token; regenerate must return 400 instead of returning an unpersisted token.
            using (var regenInTrustedLanRes = await adminClient.PostAsJsonAsync(
                "/api/station-communication/token",
                new { operation = "regenerate" }))
            {
                regenInTrustedLanRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            }

            // Switch to SharedToken with a short human-friendly passcode -> hot-applied immediately.
            using (var putPasscodeRes = await adminClient.PutAsJsonAsync("/api/station-communication/settings", new
            {
                mode = "LanController",
                authMode = "SharedToken",
                port = 5000,
                lanHost = "192.168.1.10",
                localStationSyncEnabled = true,
                sharedToken = "line88"
            }))
            {
                putPasscodeRes.StatusCode.Should().Be(HttpStatusCode.OK);
                using var doc = JsonDocument.Parse(await putPasscodeRes.Content.ReadAsStringAsync());
                doc.RootElement.GetProperty("authMode").GetString().Should().Be("SharedToken");
                doc.RootElement.GetProperty("requiresRestart").GetProperty("studio").GetBoolean().Should().BeFalse();
            }

            using (var noTokenRes = await client.GetAsync("/station-auth-check"))
            {
                noTokenRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }

            using (var passcodeReq = new HttpRequestMessage(HttpMethod.Get, "/station-auth-check"))
            {
                passcodeReq.Headers.Add(StationSyncContractDefaults.StationTokenHeaderName, "line88");
                using var passcodeRes = await client.SendAsync(passcodeReq);
                passcodeRes.StatusCode.Should().Be(HttpStatusCode.OK);
            }

            // Codex P1 regression: hot-switching back to LocalLoopback must immediately revoke remote hub auth
            // even if a remote WebSocket connection bypassed the initial HTTP middleware check earlier.
            using (var loopbackRes = await adminClient.PutAsJsonAsync("/api/station-communication/settings", new
            {
                mode = "LocalLoopback",
                authMode = "TrustedLan",
                port = 5000,
                lanHost = "192.168.1.10",
                localStationSyncEnabled = true
            }))
            {
                loopbackRes.StatusCode.Should().Be(HttpStatusCode.OK);
                using var doc = JsonDocument.Parse(await loopbackRes.Content.ReadAsStringAsync());
                doc.RootElement.GetProperty("requiresRestart").GetProperty("studio").GetBoolean().Should().BeFalse();
            }

            var authService = app.Services.GetRequiredService<StationIngressAuthService>();
            var remoteHubContext = new DefaultHttpContext();
            remoteHubContext.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.50");
            authService.TryAuthorize(remoteHubContext, out var loopbackReason).Should().BeFalse();
            loopbackReason.Should().Contain("loopback");

            var localHubContext = new DefaultHttpContext();
            localHubContext.Connection.RemoteIpAddress = IPAddress.Loopback;
            authService.TryAuthorize(localHubContext, out _).Should().BeTrue();
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task LanDiscovery_ResponderAndClient_ShouldDiscoverStudioWithoutLeakingSecrets()
    {
        var options = new StationIngressOptions
        {
            Enabled = true,
            ListenMode = StationIngressListenMode.Lan,
            AuthMode = StationIngressAuthMode.TrustedLan,
            Port = 5088,
            SharedToken = "top-secret-never-leak"
        };
        var responder = new StationLanDiscoveryResponder(
            Options.Create(options),
            NullLogger<StationLanDiscoveryResponder>.Instance,
            udpPort: 0,
            bindAddress: IPAddress.Loopback);

        await responder.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(
                () => responder.BoundPort > 0,
                TimeSpan.FromSeconds(5),
                "Discovery responder should bind an ephemeral UDP port.");

            var client = new StationLanDiscoveryClient();
            var targets = new[] { new IPEndPoint(IPAddress.Loopback, responder.BoundPort) };

            var foundTrusted = await client.DiscoverAsync(TimeSpan.FromMilliseconds(500), responder.BoundPort, targets);
            foundTrusted.Should().ContainSingle();
            foundTrusted[0].Port.Should().Be(5088);
            foundTrusted[0].AuthMode.Should().Be("TrustedLan");
            foundTrusted[0].RequiresToken.Should().BeFalse();
            JsonSerializer.Serialize(foundTrusted[0]).Should().NotContain("top-secret-never-leak");

            options.AuthMode = StationIngressAuthMode.SharedToken;
            var foundProtected = await client.DiscoverAsync(TimeSpan.FromMilliseconds(500), responder.BoundPort, targets);
            foundProtected.Should().ContainSingle();
            foundProtected[0].RequiresToken.Should().BeTrue();
            JsonSerializer.Serialize(foundProtected[0]).Should().NotContain("top-secret-never-leak");

            options.Enabled = false;
            var foundDisabled = await client.DiscoverAsync(TimeSpan.FromMilliseconds(350), responder.BoundPort, targets);
            foundDisabled.Should().BeEmpty();
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
            responder.Dispose();
        }
    }

    [Theory]
    [InlineData((NetworkInterfaceType)53, "Clash", "Meta TUN Adapter", true)]
    [InlineData(NetworkInterfaceType.Ethernet, "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", true)]
    [InlineData(NetworkInterfaceType.Ethernet, "Tailscale", "WireGuard Tunnel", true)]
    [InlineData(NetworkInterfaceType.Ethernet, "VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter", true)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet", "Intel(R) Ethernet Connection", false)]
    [InlineData(NetworkInterfaceType.Wireless80211, "WLAN", "Intel(R) Wi-Fi 6E AX211", false)]
    public void LanDiscovery_IsVirtualOrNonLanInterface_ShouldFilterVirtualAndTunAdapters(
        NetworkInterfaceType interfaceType,
        string name,
        string description,
        bool expectedVirtual)
    {
        StationLanDiscoveryResponder.IsVirtualOrNonLanInterface(interfaceType, name, description)
            .Should().Be(expectedVirtual);
    }

    [Fact]
    public void LanDiscovery_AddressCache_AndClientDeduplication_ShouldReuseCacheWithinTtlAndCollapseSameStudio()
    {
        var now = new DateTimeOffset(2026, 12, 25, 16, 0, 0, TimeSpan.Zero);
        var providerCalls = 0;
        var responder = new StationLanDiscoveryResponder(
            Options.Create(new StationIngressOptions { Enabled = true, ListenMode = StationIngressListenMode.Lan, Port = 5000 }),
            NullLogger<StationLanDiscoveryResponder>.Instance,
            udpPort: 0,
            bindAddress: IPAddress.Loopback,
            localAddressProvider: () =>
            {
                providerCalls += 1;
                return [IPAddress.Parse("192.168.1.20")];
            },
            addressCacheTtl: TimeSpan.FromSeconds(10),
            utcNow: () => now);

        responder.GetCachedLocalIpv4Addresses().Should().ContainSingle().Which.Should().Be(IPAddress.Parse("192.168.1.20"));
        responder.GetCachedLocalIpv4Addresses().Should().ContainSingle();
        providerCalls.Should().Be(1);

        now = now.AddSeconds(11);
        responder.GetCachedLocalIpv4Addresses().Should().ContainSingle();
        providerCalls.Should().Be(2);

        var merged = new Dictionary<string, StationDiscoveredStudioDto>(StringComparer.OrdinalIgnoreCase);
        StationLanDiscoveryClient.MergeDiscoveredStudio(merged, new StationDiscoveredStudioDto
        {
            MachineName = "STUDIO-PC",
            Port = 5000,
            StudioBaseUrl = "http://192.168.1.20:5000",
            CandidateBaseUrls = ["http://192.168.1.20:5000"]
        });
        StationLanDiscoveryClient.MergeDiscoveredStudio(merged, new StationDiscoveredStudioDto
        {
            MachineName = "STUDIO-PC",
            Port = 5000,
            StudioBaseUrl = "http://127.0.0.1:5000",
            CandidateBaseUrls = ["http://127.0.0.1:5000", "http://192.168.1.20:5000"]
        });
        merged.Values.Should().ContainSingle();
        merged.Values.Single().StudioBaseUrl.Should().Be("http://127.0.0.1:5000");
        merged.Values.Single().CandidateBaseUrls.Should().Contain(["http://127.0.0.1:5000", "http://192.168.1.20:5000"]);
    }

    [Fact]
    public void LanDiscovery_OrderLocalIpv4Addresses_ShouldKeepVirtualSwitchAfterPreferredAndExcludeClashTun()
    {
        var ordered = StationLanDiscoveryResponder.OrderLocalIpv4Addresses(
        [
            ((NetworkInterfaceType)53, "Clash", "Meta TUN Adapter", IPAddress.Parse("198.18.0.1")),
            (NetworkInterfaceType.Ethernet, "vEthernet (External Switch)", "Hyper-V Virtual Ethernet Adapter", IPAddress.Parse("192.168.10.2")),
            (NetworkInterfaceType.Wireless80211, "WLAN", "Intel(R) Wi-Fi 6E AX211", IPAddress.Parse("10.0.0.5"))
        ]);

        ordered.Should().Equal(IPAddress.Parse("10.0.0.5"), IPAddress.Parse("192.168.10.2"));

        var responder = new StationLanDiscoveryResponder(
            Options.Create(new StationIngressOptions { Enabled = true, ListenMode = StationIngressListenMode.Lan, Port = 5000 }),
            NullLogger<StationLanDiscoveryResponder>.Instance,
            udpPort: 0,
            bindAddress: IPAddress.Loopback,
            localAddressProvider: () => ordered);

        // Station on the Hyper-V external switch LAN subnet gets the matching vEthernet endpoint instead of Wi-Fi.
        var stationLanAnnouncement = responder.BuildAnnouncement(IPAddress.Parse("192.168.10.25"));
        stationLanAnnouncement.StudioBaseUrl.Should().Be("http://192.168.10.2:5000");

        // Unrelated remote subnet falls back to the preferred physical NIC first.
        var fallbackAnnouncement = responder.BuildAnnouncement(IPAddress.Parse("172.16.0.9"));
        fallbackAnnouncement.StudioBaseUrl.Should().Be("http://10.0.0.5:5000");
    }

    [Theory]
    [InlineData("192.168.1.10", "http://192.168.1.10:5000")]
    [InlineData("192.168.1.10:5055", "http://192.168.1.10:5055")]
    [InlineData("http://192.168.1.10:5000/", "http://192.168.1.10:5000")]
    [InlineData("localhost:5000", "http://127.0.0.1:5000")]
    [InlineData("https://studio.local:8443/path", "https://studio.local:8443")]
    public void NormalizeStudioBaseUrlInput_ShouldAcceptBareIpAndHost(string rawInput, string expected)
    {
        StationLanDiscoveryClient.NormalizeStudioBaseUrlInput(rawInput).Should().Be(expected);
    }

    [Fact]
    public async Task StationSyncSettingsStore_ExternalFileChange_ShouldHotReloadAndFireEvent()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationSettingsWatchTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var settingsPath = Path.Combine(root, "station-sync.json");
        var options = new StationSyncOptions
        {
            Enabled = false,
            StudioBaseUrl = string.Empty,
            SharedToken = "old-token"
        };

        using var store = new StationSyncSettingsStore(settingsPath, options);
        var changedTcs = new TaskCompletionSource<StationSyncConnectionSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.ConnectionSettingsChanged += (_, updated) => changedTcs.TrySetResult(updated);
        store.StartWatchingExternalChanges();

        try
        {
            var externalPayload = """
                {
                  "GenerationId": "gen-external-1",
                  "StationSync": {
                    "Enabled": true,
                    "StudioBaseUrl": "http://127.0.0.1:5000",
                    "StudioHubUrl": "",
                    "SharedToken": ""
                  }
                }
                """;
            await File.WriteAllTextAsync(settingsPath, externalPayload, Encoding.UTF8);

            var completed = await Task.WhenAny(changedTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            completed.Should().Be(changedTcs.Task, "external edits to station-sync.json should hot-reload into Station");

            var updated = await changedTcs.Task;
            updated.Enabled.Should().BeTrue();
            updated.StudioBaseUrl.Should().Be("http://127.0.0.1:5000");
            updated.SharedToken.Should().BeEmpty();
            options.Enabled.Should().BeTrue();
            options.SharedToken.Should().BeEmpty();

            // Codex P2 regression: an immediate external edit right after SaveConnectionSettings must not be dropped.
            var secondChangeTcs = new TaskCompletionSource<StationSyncConnectionSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.ConnectionSettingsChanged += (_, next) =>
            {
                if (string.Equals(next.SharedToken, "after-local-save", StringComparison.Ordinal))
                {
                    secondChangeTcs.TrySetResult(next);
                }
            };

            store.SaveConnectionSettings(new StationSyncConnectionSettings
            {
                Enabled = true,
                StudioBaseUrl = "http://127.0.0.1:5000",
                SharedToken = "local-save-token"
            });

            var immediateExternalPayload = """
                {
                  "GenerationId": "gen-external-2",
                  "StationSync": {
                    "Enabled": true,
                    "StudioBaseUrl": "http://127.0.0.1:5000",
                    "StudioHubUrl": "",
                    "SharedToken": "after-local-save"
                  }
                }
                """;
            await File.WriteAllTextAsync(settingsPath, immediateExternalPayload, Encoding.UTF8);

            var secondCompleted = await Task.WhenAny(secondChangeTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            secondCompleted.Should().Be(secondChangeTcs.Task, "external edits right after SaveConnectionSettings must still hot-reload");
            options.SharedToken.Should().Be("after-local-save");
        }
        finally
        {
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
                Name = "trusted-lan-flow",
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
