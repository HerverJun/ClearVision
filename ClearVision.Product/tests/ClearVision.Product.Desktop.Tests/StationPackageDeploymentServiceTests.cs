using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Enums;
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
public sealed class StationPackageDeploymentServiceTests
{
    [Fact]
    public async Task VerifyHashAsync_ShouldRejectDownloadedPackageHashMismatch()
    {
        var packagePath = Path.Combine(Path.GetTempPath(), "ClearVisionPackageHashTests", $"{Guid.NewGuid():N}.cvpkg");
        Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!);
        await File.WriteAllTextAsync(packagePath, "package-bytes");

        try
        {
            var method = typeof(StationPackageDeploymentService).GetMethod(
                "VerifyHashAsync",
                BindingFlags.NonPublic | BindingFlags.Static);
            method.Should().NotBeNull();

            var wrongHash = "sha256:" + new string('0', 64);
            var task = (Task)method!.Invoke(null, [packagePath, wrongHash, CancellationToken.None])!;
            Func<Task> act = async () => await task;

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*hash does not match*");
        }
        finally
        {
            if (File.Exists(packagePath))
            {
                File.Delete(packagePath);
            }
        }
    }

    [Fact]
    public async Task VerifyHashAsync_ShouldRejectMissingHash()
    {
        var packagePath = Path.Combine(Path.GetTempPath(), "ClearVisionPackageHashTests", $"{Guid.NewGuid():N}.cvpkg");
        Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!);
        await File.WriteAllTextAsync(packagePath, "package-bytes");

        try
        {
            var method = typeof(StationPackageDeploymentService).GetMethod(
                "VerifyHashAsync",
                BindingFlags.NonPublic | BindingFlags.Static);
            method.Should().NotBeNull();

            var task = (Task)method!.Invoke(null, [packagePath, null, CancellationToken.None])!;
            Func<Task> act = async () => await task;

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*missing sha256*");
        }
        finally
        {
            if (File.Exists(packagePath))
            {
                File.Delete(packagePath);
            }
        }
    }

    [Fact]
    public async Task VerifyHashAsync_ShouldAcceptMatchingSha256WithOrWithoutPrefix()
    {
        var packagePath = Path.Combine(Path.GetTempPath(), "ClearVisionPackageHashTests", $"{Guid.NewGuid():N}.cvpkg");
        Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!);
        await File.WriteAllTextAsync(packagePath, "package-bytes");

        try
        {
            await using var stream = File.OpenRead(packagePath);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
            var method = typeof(StationPackageDeploymentService).GetMethod(
                "VerifyHashAsync",
                BindingFlags.NonPublic | BindingFlags.Static);

            await ((Task)method!.Invoke(null, [packagePath, hash, CancellationToken.None])!);
            await ((Task)method.Invoke(null, [packagePath, $"sha256:{hash}", CancellationToken.None])!);
        }
        finally
        {
            if (File.Exists(packagePath))
            {
                File.Delete(packagePath);
            }
        }
    }

    [Fact]
    public void SanitizePackageFileSegment_ShouldRemovePathSeparators()
    {
        var method = typeof(StationPackageDeploymentService).GetMethod(
            "SanitizePackageFileSegment",
            BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();

        var result = (string)method!.Invoke(null, ["../pkg\\evil"])!;

        result.Should().NotContain("..");
        result.Should().NotContain(Path.DirectorySeparatorChar.ToString());
        result.Should().NotContain(Path.AltDirectorySeparatorChar.ToString());
        result.Should().Be("_pkg_evil");
    }

    [Fact]
    public void RollBack_ShouldRemoveFailedActive_WhenNoLastKnownGoodExists()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionPackageRollbackTests", Guid.NewGuid().ToString("N"));
        var activeRoot = Path.Combine(root, "active");
        var lastKnownGoodRoot = Path.Combine(root, "last-known-good");
        Directory.CreateDirectory(activeRoot);
        File.WriteAllText(Path.Combine(activeRoot, "package.json"), "failed-active");

        try
        {
            InvokeRollBack(activeRoot, lastKnownGoodRoot);

            Directory.Exists(activeRoot).Should().BeFalse("a failed first deployment must not leave an invalid active package on disk.");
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
    public void RollBack_ShouldRestoreLastKnownGood_WhenAvailable()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionPackageRollbackTests", Guid.NewGuid().ToString("N"));
        var activeRoot = Path.Combine(root, "active");
        var lastKnownGoodRoot = Path.Combine(root, "last-known-good");
        Directory.CreateDirectory(activeRoot);
        Directory.CreateDirectory(lastKnownGoodRoot);
        File.WriteAllText(Path.Combine(activeRoot, "package.json"), "failed-active");
        File.WriteAllText(Path.Combine(lastKnownGoodRoot, "package.json"), "last-known-good");

        try
        {
            InvokeRollBack(activeRoot, lastKnownGoodRoot);

            File.ReadAllText(Path.Combine(activeRoot, "package.json")).Should().Be("last-known-good");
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
    public async Task LoadPackageWithLocalProfileAsync_ShouldApplyPersistedSiteProfile()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionPackageProfileLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var operatorId = Guid.NewGuid();
            var exporter = new RuntimePackageExporter(
                new ClearVision.Product.Infrastructure.Services.OperatorFactory(),
                NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                TargetRootDirectory = root,
                Project = new ProjectDto
                {
                    Id = Guid.NewGuid(),
                    Name = "profile-load",
                    Flow = new OperatorFlowDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "main",
                        Operators =
                        [
                            new OperatorDto
                            {
                                Id = operatorId,
                                Name = "TemplateMatch",
                                Type = OperatorType.TemplateMatching,
                                Parameters =
                                [
                                    new ParameterDto
                                    {
                                        Id = Guid.NewGuid(),
                                        Name = "threshold",
                                        DisplayName = "Match threshold",
                                        DataType = "double",
                                        Value = 0.8d,
                                        DefaultValue = 0.8d,
                                        MinValue = 0.0d,
                                        MaxValue = 1.0d,
                                        IsRequired = true
                                    }
                                ]
                            }
                        ]
                    }
                }.WithStringDecisionBinding()
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            var package = await loader.LoadAsync(export.PackageRootPath);
            var siteProfileStore = new StationSiteProfileStore(Path.Combine(root, "station"));
            var parameterId = $"node.{operatorId:D}.threshold";
            siteProfileStore.Save(package, new RuntimeSiteProfile
            {
                PackageId = package.Manifest.PackageId,
                FlowHash = package.Manifest.FlowHash,
                Overrides =
                [
                    new RuntimeParameterOverride
                    {
                        ParameterId = parameterId,
                        Value = JsonSerializer.SerializeToElement(0.9d)
                    }
                ]
            });

            await using var runtimeHost = RuntimeHost.CreateForDirectExecution(
                CreateValidatingFlowExecutionService(),
                loader,
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance);
            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions
                {
                    PackageDirectory = Path.Combine(root, "packages"),
                    StudioHubUrl = "http://localhost/hubs/station-ingest"
                }),
                runtimeHost,
                new StationLocalSettingsStore(Path.Combine(root, "settings")),
                siteProfileStore,
                NullLogger<StationPackageDeploymentService>.Instance);

            var method = typeof(StationPackageDeploymentService).GetMethod(
                "LoadPackageWithLocalProfileAsync",
                BindingFlags.NonPublic | BindingFlags.Instance);
            method.Should().NotBeNull();
            await ((Task)method!.Invoke(service, [export.PackageRootPath, CancellationToken.None])!);

            var activeProfile = runtimeHost.ActiveSiteProfile;
            activeProfile.Should().NotBeNull();
            activeProfile!.Overrides.Should().ContainSingle();
            activeProfile.Overrides.Single().ParameterId.Should().Be(parameterId);
            activeProfile.Overrides.Single().Value.GetDouble().Should().Be(0.9d);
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
    public async Task LoadPackageWithLocalProfileAsync_ShouldLoadRuntimePackageCalibrationAssets()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionPackageAssetLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string assetId = "asset-station-load";
            const string bundleId = "bundle-station-load";
            var exporter = new RuntimePackageExporter(
                new ClearVision.Product.Infrastructure.Services.OperatorFactory(),
                NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                TargetRootDirectory = root,
                Project = CreateProjectWithCalibrationAsset("station-asset-load", assetId, bundleId)
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            await using var runtimeHost = RuntimeHost.CreateForDirectExecution(
                CreateValidatingFlowExecutionService(),
                loader,
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance);
            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions
                {
                    PackageDirectory = Path.Combine(root, "packages"),
                    StudioHubUrl = "http://localhost/hubs/station-ingest"
                }),
                runtimeHost,
                new StationLocalSettingsStore(Path.Combine(root, "settings")),
                new StationSiteProfileStore(Path.Combine(root, "station")),
                NullLogger<StationPackageDeploymentService>.Instance);

            var method = typeof(StationPackageDeploymentService).GetMethod(
                "LoadPackageWithLocalProfileAsync",
                BindingFlags.NonPublic | BindingFlags.Instance);
            method.Should().NotBeNull();
            await ((Task)method!.Invoke(service, [export.PackageRootPath, CancellationToken.None])!);

            runtimeHost.LoadedPackage.Should().NotBeNull();
            runtimeHost.LoadedPackage!.AssetContext.TryGetCalibrationBundleByAssetId(assetId, out var asset).Should().BeTrue();
            asset.BundleId.Should().Be(bundleId);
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
    public async Task TrimArchiveDirectories_ShouldKeepOnlyLatestFiveArchives()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionPackageArchiveTrimTests", Guid.NewGuid().ToString("N"));
        var archiveRoot = Path.Combine(root, "archive");
        Directory.CreateDirectory(archiveRoot);
        try
        {
            for (var i = 1; i <= 8; i++)
            {
                var dir = Path.Combine(archiveRoot, $"pkg-2026010100000{i}");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "marker.txt"), i.ToString());
                Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow.AddMinutes(i));
            }

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            await using var runtimeHost = RuntimeHost.CreateForDirectExecution(
                CreateValidatingFlowExecutionService(),
                loader,
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance);
            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions
                {
                    PackageDirectory = root,
                    StudioHubUrl = "http://localhost/hubs/station-ingest"
                }),
                runtimeHost,
                new StationLocalSettingsStore(Path.Combine(root, "settings")),
                new StationSiteProfileStore(Path.Combine(root, "station")),
                NullLogger<StationPackageDeploymentService>.Instance);

            var trimMethod = typeof(StationPackageDeploymentService).GetMethod(
                "TrimArchiveDirectories",
                BindingFlags.NonPublic | BindingFlags.Instance)!;
            trimMethod.Invoke(service, [archiveRoot, 5]);

            Directory.GetDirectories(archiveRoot).Length.Should().Be(5);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void InvokeRollBack(string activeRoot, string lastKnownGoodRoot)
    {
        var method = typeof(StationPackageDeploymentService).GetMethod(
            "RollBack",
            BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();
        method!.Invoke(null, [activeRoot, lastKnownGoodRoot]);
    }

    private static IFlowExecutionService CreateValidatingFlowExecutionService()
    {
        var service = Substitute.For<IFlowExecutionService>();
        service.ValidateSnapshot(Arg.Any<ExecutionSnapshot>())
            .Returns(new FlowValidationResult { IsValid = true });
        return service;
    }

    private static ProjectDto CreateProjectWithCalibrationAsset(string name, string assetId, string bundleId, int revision = 3)
    {
        var payload = CreateCalibrationPayload(bundleId);
        return new ProjectDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            PersistenceRevision = revision,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "asset-load-flow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "Result",
                        Type = OperatorType.ResultOutput
                    }
                ]
            },
            Assets = new ProjectAssetsDto
            {
                CalibrationAssets =
                [
                    new ProjectCalibrationAssetDto
                    {
                        AssetId = assetId,
                        Kind = "CalibrationBundleV2",
                        Version = "2.0",
                        Producer = "StationPackageDeploymentServiceTests",
                        SourceDraftSessionId = "station-load",
                        ImageIdentity = "image:none",
                        ContentHash = ProjectAssetJson.ComputePayloadHash(payload),
                        ProjectRevision = revision,
                        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                        Status = "authority",
                        Payload = payload
                    }
                ]
            }
        }.WithStringDecisionBinding();
    }

    private static JsonElement CreateCalibrationPayload(string bundleId) =>
        JsonSerializer.SerializeToElement(
            new
            {
                schemaVersion = 2,
                bundleId,
                calibrationKind = "rigidTransform2D",
                transformModel = "scaleOffset",
                sourceFrame = "image",
                targetFrame = "world",
                unit = "mm",
                transform2D = new
                {
                    model = "scaleOffset",
                    matrix = new[]
                    {
                        new[] { 0.02d, 0.0d, 0.0d },
                        new[] { 0.0d, 0.02d, 0.0d }
                    }
                },
                quality = new
                {
                    accepted = true,
                    meanError = 0.05d,
                    maxError = 0.09d,
                    inlierCount = 8,
                    totalSampleCount = 8,
                    diagnostics = Array.Empty<string>()
                },
                producerOperator = "StationPackageDeploymentServiceTests"
            });

    [Fact]
    public void CreateHttpMessageHandler_ShouldDisableProxyForStationLinks()
    {
        using var deployHandler = StationPackageDeploymentService.CreateHttpMessageHandler();
        using var probeHandler = StationStudioConnectionTester.CreateHttpMessageHandler();

        deployHandler.UseProxy.Should().BeFalse();
        probeHandler.UseProxy.Should().BeFalse();
    }

    [Fact]
    public async Task RollbackAsync_ShouldRestoreLastKnownGoodPackageAndUpdateSettings()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionPackageRollbackCmdTests", Guid.NewGuid().ToString("N"));
        try
        {
            var exporter = new RuntimePackageExporter(
                Substitute.For<IOperatorFactory>(),
                NullLogger<RuntimePackageExporter>.Instance);

            var oldProject = CreateProjectWithCalibrationAsset("RollbackProject", "asset-1", "bundle-1", revision: 1);
            var newProject = CreateProjectWithCalibrationAsset("RollbackProject", "asset-2", "bundle-2", revision: 2);
            newProject.Id = oldProject.Id;

            var oldExport = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = oldProject,
                TargetRootDirectory = Path.Combine(root, "exports-old")
            });
            var newExport = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = newProject,
                TargetRootDirectory = Path.Combine(root, "exports-new")
            });

            var packageRoot = Path.Combine(root, "packages");
            var activeRoot = Path.Combine(packageRoot, "active");
            var lastKnownGoodRoot = Path.Combine(packageRoot, "last-known-good");
            Directory.CreateDirectory(packageRoot);
            CopyDirectoryRecursive(newExport.PackageRootPath, activeRoot);
            CopyDirectoryRecursive(oldExport.PackageRootPath, lastKnownGoodRoot);

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            await using var runtimeHost = RuntimeHost.CreateForDirectExecution(
                CreateValidatingFlowExecutionService(),
                loader,
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance);
            var settingsStore = new StationLocalSettingsStore(Path.Combine(root, "settings"));
            var service = new StationPackageDeploymentService(
                Options.Create(new StationSyncOptions
                {
                    PackageDirectory = packageRoot,
                    StudioHubUrl = "http://localhost/hubs/station-ingest"
                }),
                runtimeHost,
                settingsStore,
                new StationSiteProfileStore(Path.Combine(root, "station")),
                NullLogger<StationPackageDeploymentService>.Instance);

            await runtimeHost.LoadPackageAsync(activeRoot, RuntimePathTrustMode.UserInteractiveSelection);
            runtimeHost.LoadedPackage!.Manifest.PackageVersion.Should().Be("1.0.2");

            var message = await service.RollbackAsync(CancellationToken.None);

            message.Should().Contain("1.0.1");
            runtimeHost.LoadedPackage.Should().NotBeNull();
            runtimeHost.LoadedPackage!.Manifest.PackageId.Should().Be(oldExport.Manifest.PackageId);
            runtimeHost.LoadedPackage.Manifest.PackageVersion.Should().Be("1.0.1");
            settingsStore.Current.CurrentPackageVersion.Should().Be("1.0.1");
            settingsStore.Current.LastGoodPackagePath.Should().Be(activeRoot);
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
    public async Task LoadOrCreate_ShouldInheritAcrossPackageUpgradeAndRestoreSnapshotOnRollback()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionSiteProfileUpgradeRollbackTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var projectId = Guid.NewGuid();
            var op1Id = Guid.NewGuid();
            var op2Id = Guid.NewGuid();
            var op3Id = Guid.NewGuid();
            var exporter = new RuntimePackageExporter(
                new ClearVision.Product.Infrastructure.Services.OperatorFactory(),
                NullLogger<RuntimePackageExporter>.Instance);
            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);

            var exportA = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                TargetRootDirectory = Path.Combine(root, "exports-a"),
                Project = CreateThresholdProject(projectId, "upgrade-rollback", revision: 1, [op1Id, op2Id])
            });
            var exportB = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                TargetRootDirectory = Path.Combine(root, "exports-b"),
                Project = CreateThresholdProject(projectId, "upgrade-rollback", revision: 2, [op1Id])
            });
            var exportC = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                TargetRootDirectory = Path.Combine(root, "exports-c"),
                Project = CreateThresholdProject(projectId, "upgrade-rollback", revision: 3, [op1Id, op3Id])
            });

            var packageA = await loader.LoadAsync(exportA.PackageRootPath);
            var packageB = await loader.LoadAsync(exportB.PackageRootPath);
            var packageC = await loader.LoadAsync(exportC.PackageRootPath);
            packageB.Manifest.PackageId.Should().NotBe(packageA.Manifest.PackageId);
            packageB.Manifest.FlowHash.Should().NotBe(packageA.Manifest.FlowHash);

            var store = new StationSiteProfileStore(Path.Combine(root, "station"));
            var param1 = $"node.{op1Id:D}.threshold";
            var param2 = $"node.{op2Id:D}.threshold";

            var savedA = store.Save(packageA, new RuntimeSiteProfile
            {
                Overrides =
                [
                    new RuntimeParameterOverride { ParameterId = param1, Value = JsonSerializer.SerializeToElement(0.91d) },
                    new RuntimeParameterOverride { ParameterId = param2, Value = JsonSerializer.SerializeToElement(0.65d) }
                ]
            });
            RuntimeParameterValidator.Validate(packageA.ParameterSchema, savedA).IsValid.Should().BeTrue();
            File.Exists(store.GetProfilePath(packageA)).Should().BeTrue();
            File.Exists(store.GetLegacyProfilePath(packageA)).Should().BeTrue();

            var inheritedB = store.LoadOrCreate(packageB);
            inheritedB.PackageId.Should().Be(packageB.Manifest.PackageId);
            inheritedB.PackageVersion.Should().Be(packageB.Manifest.PackageVersion);
            inheritedB.FlowHash.Should().Be(packageB.Manifest.FlowHash);
            inheritedB.Overrides.Should().ContainSingle(x => x.ParameterId == param1 && Math.Abs(x.Value.GetDouble() - 0.91d) < 1e-9);
            RuntimeParameterValidator.Validate(packageB.ParameterSchema, inheritedB).IsValid.Should().BeTrue();

            var savedB = store.Save(packageB, new RuntimeSiteProfile
            {
                Revision = inheritedB.Revision,
                Overrides = [new RuntimeParameterOverride { ParameterId = param1, Value = JsonSerializer.SerializeToElement(0.73d) }]
            });
            RuntimeParameterValidator.Validate(packageB.ParameterSchema, savedB).IsValid.Should().BeTrue();

            var inheritedC = store.LoadOrCreate(packageC);
            inheritedC.PackageId.Should().Be(packageC.Manifest.PackageId);
            inheritedC.FlowHash.Should().Be(packageC.Manifest.FlowHash);
            inheritedC.Overrides.Should().ContainSingle(x => x.ParameterId == param1 && Math.Abs(x.Value.GetDouble() - 0.73d) < 1e-9);
            RuntimeParameterValidator.Validate(packageC.ParameterSchema, inheritedC).IsValid.Should().BeTrue();

            var importedToC = store.Import(packageC, JsonSerializer.Serialize(savedB));
            importedToC.PackageId.Should().Be(packageC.Manifest.PackageId);
            importedToC.FlowHash.Should().Be(packageC.Manifest.FlowHash);
            RuntimeParameterValidator.Validate(packageC.ParameterSchema, importedToC).IsValid.Should().BeTrue();

            var restoredA = store.LoadOrCreate(packageA);
            restoredA.PackageId.Should().Be(packageA.Manifest.PackageId);
            restoredA.PackageVersion.Should().Be(packageA.Manifest.PackageVersion);
            restoredA.FlowHash.Should().Be(packageA.Manifest.FlowHash);
            restoredA.Overrides.Should().HaveCount(2);
            restoredA.Overrides.Single(x => x.ParameterId == param1).Value.GetDouble().Should().BeApproximately(0.91d, 1e-9);
            restoredA.Overrides.Single(x => x.ParameterId == param2).Value.GetDouble().Should().BeApproximately(0.65d, 1e-9);
            RuntimeParameterValidator.Validate(packageA.ParameterSchema, restoredA).IsValid.Should().BeTrue();

            var stillInheritedC = store.LoadOrCreate(packageC);
            stillInheritedC.Overrides.Should().ContainSingle(x => x.ParameterId == param1 && Math.Abs(x.Value.GetDouble() - 0.73d) < 1e-9);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static ProjectDto CreateThresholdProject(Guid projectId, string name, int revision, Guid[] operatorIds)
    {
        return new ProjectDto
        {
            Id = projectId,
            Name = name,
            PersistenceRevision = revision,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "main",
                Operators = operatorIds.Select((id, index) => new OperatorDto
                {
                    Id = id,
                    Name = $"TemplateMatch_{index + 1}",
                    Type = OperatorType.TemplateMatching,
                    Parameters =
                    [
                        new ParameterDto
                        {
                            Id = Guid.NewGuid(),
                            Name = "threshold",
                            DisplayName = "Match threshold",
                            DataType = "double",
                            Value = 0.8d,
                            DefaultValue = 0.8d,
                            MinValue = 0.0d,
                            MaxValue = 1.0d,
                            IsRequired = true
                        }
                    ]
                }).ToList()
            }
        }.WithStringDecisionBinding();
    }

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
