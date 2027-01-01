using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station;
using ClearVision.Product.Station.Sync;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StationPackageRollbackAndPreflightTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ClearVisionRollbackSafetyTests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RollbackAsync_WhenPreRollbackBackupFailsMidway_ShouldLeaveOriginalActivePackageIntact()
    {
        var (packageRoot, activeRoot, _, _, runtimeHost, settingsStore, siteProfileStore) =
            await PrepareTwoVersionPackagesAsync("backup-midway");

        await using (runtimeHost)
        {
            await runtimeHost.LoadPackageAsync(activeRoot, RuntimePathTrustMode.UserInteractiveSelection);
            var originalFiles = SnapshotRelativeFiles(activeRoot);
            var originalPackageId = runtimeHost.LoadedPackage!.Manifest.PackageId;

            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions { PackageDirectory = packageRoot, StudioHubUrl = "http://localhost/hubs/station-ingest" }),
                runtimeHost,
                settingsStore,
                siteProfileStore,
                NullLogger<StationPackageDeploymentService>.Instance,
                httpClientFactory: null,
                configurationService: null,
                copyDirectoryOverride: (src, dst) =>
                {
                    if (Path.GetFileName(dst).StartsWith(".pre-rollback-", StringComparison.Ordinal))
                    {
                        // 模拟备份中途已创建目录并写入部分文件后发生 I/O 异常
                        Directory.CreateDirectory(dst);
                        File.WriteAllText(Path.Combine(dst, "partial.tmp"), "incomplete");
                        throw new IOException("Simulated disk full during pre-rollback backup");
                    }
                    CopyDirectoryRecursive(src, dst);
                },
                moveDirectoryOverride: null);

            var act = async () => await service.RollbackAsync(CancellationToken.None);
            await act.Should().ThrowAsync<IOException>().WithMessage("*pre-rollback backup*");

            // 原 activeRoot 必须 100% 完整未受损，且未残留半截备份目录
            SnapshotRelativeFiles(activeRoot).Should().BeEquivalentTo(originalFiles);
            runtimeHost.LoadedPackage.Should().NotBeNull();
            runtimeHost.LoadedPackage!.Manifest.PackageId.Should().Be(originalPackageId);
            Directory.GetDirectories(packageRoot, ".pre-rollback-*").Should().BeEmpty();
            Directory.GetDirectories(packageRoot, ".rollback-staging-*").Should().BeEmpty();
        }
    }

    [Fact]
    public async Task RollbackAsync_WhenActiveDirectorySwitchFailsMidway_ShouldRestoreOriginalActivePackage()
    {
        var (packageRoot, activeRoot, _, _, runtimeHost, settingsStore, siteProfileStore) =
            await PrepareTwoVersionPackagesAsync("switch-midway");

        await using (runtimeHost)
        {
            await runtimeHost.LoadPackageAsync(activeRoot, RuntimePathTrustMode.UserInteractiveSelection);
            var originalFiles = SnapshotRelativeFiles(activeRoot);
            var originalPackageId = runtimeHost.LoadedPackage!.Manifest.PackageId;

            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions { PackageDirectory = packageRoot, StudioHubUrl = "http://localhost/hubs/station-ingest" }),
                runtimeHost,
                settingsStore,
                siteProfileStore,
                NullLogger<StationPackageDeploymentService>.Instance,
                httpClientFactory: null,
                configurationService: null,
                copyDirectoryOverride: null,
                moveDirectoryOverride: (src, dst) =>
                {
                    if (string.Equals(Path.GetFullPath(dst), Path.GetFullPath(activeRoot), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("Simulated move failure while switching active directory");
                    }
                    Directory.Move(src, dst);
                });

            var act = async () => await service.RollbackAsync(CancellationToken.None);
            await act.Should().ThrowAsync<IOException>().WithMessage("*switching active directory*");

            SnapshotRelativeFiles(activeRoot).Should().BeEquivalentTo(originalFiles);
            runtimeHost.LoadedPackage.Should().NotBeNull();
            runtimeHost.LoadedPackage!.Manifest.PackageId.Should().Be(originalPackageId);
            Directory.GetDirectories(packageRoot, ".rollback-*").Should().BeEmpty();
        }
    }

    [Fact]
    public async Task RollbackAsync_WhenRollbackTargetLoadFails_ShouldRestoreAndReloadOriginalActivePackage()
    {
        var (packageRoot, activeRoot, lastKnownGoodRoot, _, runtimeHost, settingsStore, siteProfileStore) =
            await PrepareTwoVersionPackagesAsync("load-fail");

        // 破坏 last-known-good 内的 flow.json，使其通过存在性检查但在 RuntimeHost.LoadPackageAsync 阶段失败
        var lkgFlow = Path.Combine(lastKnownGoodRoot, "flow.json");
        File.WriteAllText(lkgFlow, "{ invalid-json");

        await using (runtimeHost)
        {
            await runtimeHost.LoadPackageAsync(activeRoot, RuntimePathTrustMode.UserInteractiveSelection);
            var originalFiles = SnapshotRelativeFiles(activeRoot);
            var originalPackageId = runtimeHost.LoadedPackage!.Manifest.PackageId;

            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions { PackageDirectory = packageRoot, StudioHubUrl = "http://localhost/hubs/station-ingest" }),
                runtimeHost,
                settingsStore,
                siteProfileStore,
                NullLogger<StationPackageDeploymentService>.Instance);

            var act = async () => await service.RollbackAsync(CancellationToken.None);
            await act.Should().ThrowAsync<Exception>();

            SnapshotRelativeFiles(activeRoot).Should().BeEquivalentTo(originalFiles);
            runtimeHost.LoadedPackage.Should().NotBeNull();
            runtimeHost.LoadedPackage!.Manifest.PackageId.Should().Be(originalPackageId);
            runtimeHost.LoadedPackage.Manifest.PackageVersion.Should().Be("1.0.2");
        }
    }

    [Fact]
    public async Task RollbackAsync_WhenProtectionStopPlcIsUnwritable_ShouldIncludePreflightWarningInMessage()
    {
        var (packageRoot, activeRoot, _, _, runtimeHost, settingsStore, siteProfileStore) =
            await PrepareTwoVersionPackagesAsync(
                "preflight-warn",
                runtimeConfig: new RuntimeConfig
                {
                    ApplyProtectionRules = true,
                    ProtectionStopPlcProfileId = "plc-stop",
                    ProtectionStopPlcAddress = "DB1.DBW10",
                    ProtectionStopPlcValue = "1"
                });

        var localConfig = new AppConfig();
        localConfig.ExecutionResources.PlcProfiles.Add(new PlcExecutionResourceProfile
        {
            Id = "plc-stop",
            Name = "PLC Stop",
            Protocol = ExecutionPlcProtocols.SiemensS7,
            Enabled = true,
            Host = "127.0.0.1",
            Port = 102,
            Bindings =
            [
                new PlcExecutionResourceBinding
                {
                    Address = "DB1.DBW10",
                    DataType = "Word",
                    CanRead = true,
                    CanWrite = false
                }
            ]
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(localConfig);

        await using (runtimeHost)
        {
            await runtimeHost.LoadPackageAsync(activeRoot, RuntimePathTrustMode.UserInteractiveSelection);
            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions { PackageDirectory = packageRoot, StudioHubUrl = "http://localhost/hubs/station-ingest" }),
                runtimeHost,
                settingsStore,
                siteProfileStore,
                NullLogger<StationPackageDeploymentService>.Instance,
                httpClientFactory: null,
                configurationService: configService);

            var result = await service.RollbackAsync(CancellationToken.None);
            result.Should().Contain("预检提醒").And.Contain("保护停机 PLC 输出不可写").And.Contain("CanWrite");
        }
    }

    private async Task<(
        string PackageRoot,
        string ActiveRoot,
        string LastKnownGoodRoot,
        Guid ProjectId,
        RuntimeHost RuntimeHost,
        StationLocalSettingsStore SettingsStore,
        StationSiteProfileStore SiteProfileStore)>
        PrepareTwoVersionPackagesAsync(string name, RuntimeConfig? runtimeConfig = null)
    {
        var baseDir = Path.Combine(_root, name);
        Directory.CreateDirectory(baseDir);

        var exporter = new RuntimePackageExporter(
            Substitute.For<IOperatorFactory>(),
            NullLogger<RuntimePackageExporter>.Instance);

        var projectId = Guid.NewGuid();
        var oldProject = CreateSimpleProject(projectId, $"Pkg_{name}", revision: 1);
        var newProject = CreateSimpleProject(projectId, $"Pkg_{name}", revision: 2);

        var oldExport = await exporter.ExportAsync(new RuntimePackageExportRequest
        {
            Project = oldProject,
            TargetRootDirectory = Path.Combine(baseDir, "export-v1"),
            RuntimeConfig = runtimeConfig
        });
        var newExport = await exporter.ExportAsync(new RuntimePackageExportRequest
        {
            Project = newProject,
            TargetRootDirectory = Path.Combine(baseDir, "export-v2"),
            RuntimeConfig = runtimeConfig
        });

        var packageRoot = Path.Combine(baseDir, "packages");
        var activeRoot = Path.Combine(packageRoot, "active");
        var lastKnownGoodRoot = Path.Combine(packageRoot, "last-known-good");
        Directory.CreateDirectory(packageRoot);
        CopyDirectoryRecursive(newExport.PackageRootPath, activeRoot);
        CopyDirectoryRecursive(oldExport.PackageRootPath, lastKnownGoodRoot);
        File.WriteAllText(Path.Combine(activeRoot, "extra-asset.dat"), "must-survive-rollback-failure");

        var flowService = Substitute.For<IFlowExecutionService>();
        flowService.ValidateSnapshot(Arg.Any<ExecutionSnapshot>()).Returns(new FlowValidationResult { IsValid = true });
        var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
        var runtimeHost = RuntimeHost.CreateForDirectExecution(
            flowService,
            loader,
            new RuntimeResultNormalizer(),
            NullLogger<RuntimeHost>.Instance);
        var settingsStore = new StationLocalSettingsStore(Path.Combine(baseDir, "settings"));
        var siteProfileStore = new StationSiteProfileStore(Path.Combine(baseDir, "station"));

        return (packageRoot, activeRoot, lastKnownGoodRoot, projectId, runtimeHost, settingsStore, siteProfileStore);
    }

    private static ProjectDto CreateSimpleProject(Guid projectId, string name, int revision) =>
        new ProjectDto
        {
            Id = projectId,
            Name = name,
            PersistenceRevision = revision,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "main",
                Operators = [new OperatorDto { Id = Guid.NewGuid(), Name = "Result", Type = OperatorType.ResultOutput }]
            }
        }.WithStringDecisionBinding();

    private static Dictionary<string, string> SnapshotRelativeFiles(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(root, path),
                File.ReadAllText,
                StringComparer.OrdinalIgnoreCase);

    private static void CopyDirectoryRecursive(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            var dst = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(file, dst, overwrite: true);
        }
    }
}
