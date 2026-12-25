using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Infrastructure.DependencyInjection;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station;
using ClearVision.Product.Station.Sync;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using IConfigurationService = ClearVision.Product.Core.Interfaces.IConfigurationService;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StationStabilityFoundationTests
{
    [Fact]
    public async Task StationServiceGraph_ShouldPassStrictDiScopeValidationWithoutCaptiveDependencies()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationDiValidationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddVisionRuntimeCoreServices();
            // ExecutionAdmissionService / OperatorPreviewService in AddVisionRuntimeCoreServices depend on IProjectRepository,
            // which is registered as Scoped in Studio and unused by Station. Registering a Scoped substitute keeps strict
            // ValidateOnBuild + ValidateScopes checking intact so any captive dependency in Station singletons still fails.
            services.AddScoped(_ => NSubstitute.Substitute.For<IProjectRepository>());
            services.AddSingleton<RuntimePackageValidator>();
            services.AddSingleton<RuntimePackageLoader>();
            services.AddSingleton<RuntimeResultNormalizer>();
            services.AddSingleton<IProjectVariableStateStore>(_ =>
                new JsonFileProjectVariableStateStore(Path.Combine(root, "vars")));
            services.AddSingleton<RuntimeHost>();
            services.AddSingleton<IConfigurationService>(sp => new JsonConfigurationService(
                sp.GetRequiredService<ILogger<JsonConfigurationService>>(),
                StationHardwareSettingsService.ResolveHardwareConfigPath(root)));
            services.AddSingleton<ICommunicationProfileService, CommunicationProfileService>();
            services.AddSingleton<StationHardwareSettingsService>();

            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            provider.GetRequiredService<RuntimeHost>().Should().NotBeNull();
            provider.GetRequiredService<StationHardwareSettingsService>().Should().NotBeNull();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ResolveHardwareConfigPath_ShouldMigrateLegacyBaseDirectoryConfigToStationAppData()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationConfigMigrationTests", Guid.NewGuid().ToString("N"));
        var appDataRoot = Path.Combine(root, "appdata");
        var legacyBaseDir = Path.Combine(root, "install");
        Directory.CreateDirectory(legacyBaseDir);
        try
        {
            const string legacyContent = """{"activeCameraId":"cam-legacy"}""";
            File.WriteAllText(Path.Combine(legacyBaseDir, "config.json"), legacyContent, Encoding.UTF8);

            var resolved = StationHardwareSettingsService.ResolveHardwareConfigPath(appDataRoot, legacyBaseDir);

            resolved.Should().Be(StationSettingsPaths.GetStationHardwareConfigPath(appDataRoot));
            File.Exists(resolved).Should().BeTrue();
            File.ReadAllText(resolved, Encoding.UTF8).Should().Be(legacyContent);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void StationFileLoggerProvider_ShouldWriteRollingLogAndAllowConcurrentReadForCollectLogs()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "ClearVisionStationFileLoggerTests", Guid.NewGuid().ToString("N"));
        try
        {
            using var provider = new StationFileLoggerProvider(logDir, LogLevel.Information);
            var logger = provider.CreateLogger("StationTest");
            logger.LogInformation("Station startup diagnostic entry.");

            var logFile = Directory.EnumerateFiles(logDir, "station-*.log").Should().ContainSingle().Subject;
            using var readStream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(readStream, Encoding.UTF8);
            reader.ReadToEnd().Should().Contain("Station startup diagnostic entry.");
        }
        finally
        {
            if (Directory.Exists(logDir))
            {
                Directory.Delete(logDir, recursive: true);
            }
        }
    }

    [Fact]
    public void StationResultMapper_ShouldCapPrimaryOutputsPreviewTotalBytes()
    {
        var outputs = new Dictionary<string, object?>();
        for (var i = 0; i < 32; i++)
        {
            outputs[$"Field_{i:D2}"] = new string('中', 450);
        }

        var result = new RuntimeNormalizedResult
        {
            RunId = "run-large-preview",
            PackageId = "pkg-1",
            PackageName = "Pkg",
            FlowHash = "sha256:abc",
            ImageId = "img-1",
            PrimaryOutputs = outputs,
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow
        };
        var identity = new StationIdentityContext
        {
            StationId = "station-1",
            LineName = "line-1",
            CurrentPackageVersion = "1.0.0"
        };

        var summary = StationResultMapper.ToSummary(result, identity);
        var serializedBytes = Encoding.UTF8.GetByteCount(
            System.Text.Json.JsonSerializer.Serialize(summary.PrimaryOutputsPreview));

        summary.PrimaryOutputsPreview.Count.Should().BeLessThan(32);
        serializedBytes.Should().BeLessThanOrEqualTo(20 * 1024);
    }

    [Fact]
    public void StationSpoolStore_IncrementalByteBudget_ShouldTrimOverflowAccurately()
    {
        var spoolDir = Path.Combine(Path.GetTempPath(), "ClearVisionStationSpoolBudgetTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spoolDir);
        try
        {
            var store = new StationSpoolStore(
                Options.Create(new StationSyncOptions
                {
                    SpoolDirectoryPath = spoolDir,
                    MaxBufferedResults = 5,
                    MaxSpoolMb = 1,
                    MaxSpoolDays = 7
                }),
                NullLogger<StationSpoolStore>.Instance);

            for (var i = 1; i <= 8; i++)
            {
                store.Enqueue(new StationResultSummaryDto
                {
                    StationId = "station-spool",
                    RunId = $"run-{i}",
                    PackageId = "pkg-1",
                    FlowHash = "sha256:abc",
                    ImageId = $"img-{i}",
                    DiagnosticMessage = $"msg-{i}",
                    StartedAtUtc = DateTimeOffset.UtcNow,
                    CompletedAtUtc = DateTimeOffset.UtcNow
                });
            }

            store.PendingCount.Should().Be(5);
            store.GetPendingBatch(10).Select(item => item.SequenceId).Should().Equal(4, 5, 6, 7, 8);
            store.GetPendingUnavailableRange().Should().Be((1, 3));

            store.Acknowledge(6);
            store.PendingCount.Should().Be(2);
            store.GetPendingBatch(10).Select(item => item.SequenceId).Should().Equal(7, 8);
        }
        finally
        {
            if (Directory.Exists(spoolDir))
            {
                Directory.Delete(spoolDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task StationDiagnosticsEndpoints_ShouldUploadWithStationTokenAndAllowLanIsolationPrefix()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddLogging();
        builder.Services.Configure<StationIngressOptions>(options =>
        {
            options.Enabled = true;
            options.ListenMode = StationIngressListenMode.Lan;
            options.SharedToken = "diag-secret-token";
        });
        builder.Services.AddSingleton<StationIngressAuthService>();
        builder.Services.AddSingleton<StationRegistryService>();
        builder.Services.AddSingleton<StationPackageStore>();
        builder.Services.AddSingleton<StationCentralStore>();

        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.10.88");
            await next();
        });
        app.UseMiddleware<StationIngressIsolationMiddleware>();
        app.MapStationEndpoints();
        await app.StartAsync();

        var client = app.GetTestClient();
        var stationId = "diag-test-" + Guid.NewGuid().ToString("N")[..8];
        var commandId = "cmd-" + Guid.NewGuid().ToString("N")[..8];

        using var zipBuffer = new MemoryStream();
        using (var archive = new ZipArchive(zipBuffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("station-test.log");
            await using var writer = new StreamWriter(entry.Open());
            await writer.WriteAsync("hello station log");
        }

        var zipBytes = zipBuffer.ToArray();

        try
        {
            using var unauthorizedRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/station-ingest/stations/{stationId}/diagnostics/logs?commandId={commandId}")
            {
                Content = new ByteArrayContent(zipBytes)
            };
            using var unauthorizedResponse = await client.SendAsync(unauthorizedRequest);
            unauthorizedResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var authorizedRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/station-ingest/stations/{stationId}/diagnostics/logs?commandId={commandId}")
            {
                Content = new ByteArrayContent(zipBytes)
            };
            authorizedRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            authorizedRequest.Headers.TryAddWithoutValidation(
                StationSyncContractDefaults.StationTokenHeaderName,
                "diag-secret-token");

            using var uploadResponse = await client.SendAsync(authorizedRequest);
            uploadResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await uploadResponse.Content.ReadAsStringAsync();
            body.Should().Contain($"/api/stations/{stationId}/diagnostics/logs/collectlogs-{commandId}.zip");
        }
        finally
        {
            var diagDir = Path.Combine(StationSettingsPaths.GetStudioStationDiagnosticsDirectory(), stationId);
            if (Directory.Exists(diagDir))
            {
                Directory.Delete(diagDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task StationHardwareSettingsService_MissingOrUnauthorizedTcpProfile_ShouldFailPreflightUntilAuthorized()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationTcpPreflightTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var configPath = Path.Combine(root, "station-config.json");
            var configService = new JsonConfigurationService(
                NullLogger<JsonConfigurationService>.Instance,
                configPath);
            var commService = new CommunicationProfileService(
                configService,
                NSubstitute.Substitute.For<ICommunicationLifecycleCoordinator>(),
                NullLogger<CommunicationProfileService>.Instance);
            var cameraManager = NSubstitute.Substitute.For<ICameraManager>();
            var hardwareService = new StationHardwareSettingsService(
                configService,
                cameraManager,
                commService,
                NullLogger<StationHardwareSettingsService>.Instance);

            var initial = await hardwareService.LoadAsync();
            var package = new RuntimePackage
            {
                RootPath = root,
                Manifest = new RuntimePackageManifest
                {
                    PackageId = "pkg-tcp-preflight",
                    PackageName = "TCP PreFlight Package",
                    FlowHash = "abcdef1234567890"
                },
                Flow = new OperatorFlowDto
                {
                    Id = Guid.NewGuid(),
                    Name = "tcp-flow",
                    Operators =
                    [
                        new OperatorDto
                        {
                            Id = Guid.NewGuid(),
                            Name = "MES上报",
                            Type = OperatorType.TcpCommunication,
                            IsEnabled = true,
                            Parameters =
                            [
                                new ParameterDto { Name = "ProfileId", DataType = "string", Value = "tcp-mes" },
                                new ParameterDto { Name = "Operation", DataType = "enum", Value = "SendAndReceive" }
                            ]
                        }
                    ]
                },
                FlowBytes = [],
                RuntimeProfile = new RuntimeProfile(),
                ValidationReport = new RuntimeValidationReport(),
                ParameterSchema = new RuntimeParameterSchema(),
                DefaultSiteProfile = new RuntimeSiteProfile(),
                GlobalVariables = new ProjectGlobalVariableSchema(),
                DeviceRequirements = new RuntimeStationProfileRequirements
                {
                    SchemaVersion = 1,
                    PackageId = "pkg-tcp-preflight",
                    FlowHash = "abcdef1234567890",
                    RequiredTcpProfiles =
                    [
                        new RuntimeRequiredTcpProfile
                        {
                            ProfileId = "tcp-mes",
                            RequiredOperations = ["SendAndReceive"]
                        }
                    ]
                }
            };

            // 1. 未配置 TCP Profile 时，工作站预检必须报缺失
            var missing = hardwareService.EvaluateDevicePreflight(package);
            missing.IsReady.Should().BeFalse();
            missing.Issues.Should().Contain(i => i.Code == "TCP_PROFILE_NOT_FOUND" && i.ResourceId == "tcp-mes");
            RuntimeDevicePreflightEvaluator.FormatCompactSummary(missing).Should().Contain("tcp-mes");

            // 2. 配置了 TCP Profile 但未授权 SendAndReceive 时，预检报未授权
            var savedUnauthorized = await hardwareService.SaveCommunicationProfilesAsync(
                [],
                [
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-mes",
                        Name = "MES通道",
                        Enabled = true,
                        Mode = TcpCommunicationProfile.ModeClient,
                        RemoteHost = "127.0.0.1",
                        RemotePort = 19001,
                        AllowedOperations = ["ReceiveOnly"]
                    }
                ],
                [],
                initial.Revision);

            var unauthorized = hardwareService.EvaluateDevicePreflight(package);
            unauthorized.IsReady.Should().BeFalse();
            unauthorized.Issues.Should().Contain(i =>
                i.Code == "TCP_OPERATION_NOT_ALLOWED" &&
                i.ResourceId == "tcp-mes:SendAndReceive");

            // 3. 补齐授权后，GetCurrentConfig 与预检立即可用
            await hardwareService.SaveCommunicationProfilesAsync(
                [],
                [
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-mes",
                        Name = "MES通道",
                        Enabled = true,
                        Mode = TcpCommunicationProfile.ModeClient,
                        RemoteHost = "127.0.0.1",
                        RemotePort = 19001,
                        AllowedOperations = ["SendAndReceive"]
                    }
                ],
                [],
                savedUnauthorized.Revision);

            hardwareService.GetCurrentConfig().ExecutionResources.TcpProfiles
                .Should().ContainSingle(p => p.Id == "tcp-mes");
            var ready = hardwareService.EvaluateDevicePreflight(package);
            ready.IsReady.Should().BeTrue();
            ready.Issues.Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
