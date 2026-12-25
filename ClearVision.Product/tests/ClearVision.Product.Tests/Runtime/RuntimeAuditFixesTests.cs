using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.RuntimeAssets;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Runtime;

[TestClassification(TestDomain.Runtime, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "runtime")]
public sealed class RuntimeAuditFixesTests
{
    private static readonly byte[] ValidBmpBytes = Convert.FromBase64String(
        "Qk1GAAAAAAAAADYAAAAoAAAAAQAAAAEAAAABABgAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAP///w==");

    [Fact]
    public async Task RuntimeHost_WhenSingleRunTimesOut_ShouldClassifyAsTimedOutNotCancelled()
    {
        var root = CreateTempDirectory();
        try
        {
            var export = await ExportMinimalPackageAsync(root, "timeout-classification");
            await RewriteRuntimeProfileAsync(export.PackageRootPath, profile => profile.SingleRunTimeoutMs = 50);

            var flowExecution = Substitute.For<IFlowExecutionService>();
            flowExecution.ValidateSnapshot(Arg.Any<ExecutionSnapshot>())
                .Returns(new FlowValidationResult { IsValid = true });
            flowExecution.ExecuteWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext>(),
                    Arg.Any<bool>(),
                    Arg.Any<CancellationToken>())
                .Returns(async call =>
                {
                    var ct = call.ArgAt<CancellationToken>(4);
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    return new FlowExecutionResult { IsSuccess = true };
                });

            var writer = new RecordingResultWriter();
            await using var host = new RuntimeHost(
                flowExecution,
                new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance),
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance,
                writerFactory: null,
                resultWriterFactory: (_, _) => writer);
            await host.LoadPackageAsync(export.PackageRootPath);

            var inputPath = Path.Combine(root, "sample.bmp");
            await File.WriteAllBytesAsync(inputPath, ValidBmpBytes);

            var result = await host.RunSingleAsync(inputPath);
            var stats = host.GetSnapshot().SessionOutcomeStatistics;

            result.ExecutionOutcome.Should().Be(ExecutionOutcome.TimedOut);
            result.ReasonCode.Should().Be("TimedOut");
            result.Outcome.Should().Be(RuntimeRunOutcome.Error);
            stats.TimedOutCount.Should().Be(1);
            stats.CancelledCount.Should().Be(0);
            writer.Results.Should().ContainSingle();
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task RuntimeHost_WhenCallerCancelsDuringResultEnqueue_ShouldPersistExactlyOnce()
    {
        var root = CreateTempDirectory();
        try
        {
            var export = await ExportMinimalPackageAsync(root, "cancel-during-enqueue");
            using var runCts = new CancellationTokenSource();

            var flowExecution = Substitute.For<IFlowExecutionService>();
            flowExecution.ValidateSnapshot(Arg.Any<ExecutionSnapshot>())
                .Returns(new FlowValidationResult { IsValid = true });
            flowExecution.ExecuteWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext>(),
                    Arg.Any<bool>(),
                    Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    return Task.FromResult(new FlowExecutionResult
                    {
                        IsSuccess = true,
                        OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
                    });
                });

            var writer = new RecordingResultWriter(onEnqueue: ct =>
            {
                runCts.Cancel();
                ct.ThrowIfCancellationRequested();
            });
            await using var host = new RuntimeHost(
                flowExecution,
                new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance),
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance,
                writerFactory: null,
                resultWriterFactory: (_, _) => writer);
            await host.LoadPackageAsync(export.PackageRootPath);

            var inputPath = Path.Combine(root, "sample.bmp");
            await File.WriteAllBytesAsync(inputPath, ValidBmpBytes);

            var result = await host.RunSingleAsync(inputPath, runCts.Token);
            var stats = host.GetSnapshot().SessionOutcomeStatistics;

            writer.Results.Should().ContainSingle();
            writer.Results[0].RunId.Should().Be(result.RunId);
            stats.TotalAttemptCount.Should().Be(1);
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task PackageExporterAndLoader_WhenFileParameterHasTraversalDefaultValue_ShouldNotEscapeOnLoad()
    {
        var root = CreateTempDirectory();
        try
        {
            var sourceModelPath = Path.Combine(root, "model.bin");
            await File.WriteAllBytesAsync(sourceModelPath, [1, 2, 3, 4, 5]);

            var project = CreateProjectWithDecision("file-default-value");
            var op = project.Flow!.Operators.Single();
            op.Parameters.Add(new ParameterDto
            {
                Id = Guid.NewGuid(),
                Name = "ModelPath",
                DisplayName = "ModelPath",
                DataType = "file",
                Value = sourceModelPath,
                DefaultValue = "../legacy/default-model.bin"
            });

            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            var package = await loader.LoadAsync(export.PackageRootPath);
            var loadedParam = package.Flow.Operators.Single().Parameters.Single(p => p.Name == "ModelPath");

            loadedParam.Value!.ToString().Should().StartWith(package.RootPath);
            loadedParam.DefaultValue!.ToString().Should().Be("../legacy/default-model.bin");
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task RuntimeHost_InteractiveSelection_ShouldAllowLocalInputOutsideRestrictedRoots()
    {
        var root = CreateTempDirectory();
        var externalRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".clearvision-test-external-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(externalRoot);
        try
        {
            var export = await ExportMinimalPackageAsync(root, "interactive-path-trust");
            var copiedPackageRoot = Path.Combine(externalRoot, "exported-package");
            CopyDirectory(export.PackageRootPath, copiedPackageRoot);
            var externalImagePath = Path.Combine(externalRoot, "sample.bmp");
            await File.WriteAllBytesAsync(externalImagePath, ValidBmpBytes);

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

            await using var host = new RuntimeHost(
                flowExecution,
                new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance),
                new RuntimeResultNormalizer(),
                NullLogger<RuntimeHost>.Instance);

            var restrictedLoad = () => host.LoadPackageAsync(copiedPackageRoot);
            await restrictedLoad.Should().ThrowAsync<RuntimePackageException>();

            var loaded = await host.LoadPackageAsync(copiedPackageRoot, RuntimePathTrustMode.UserInteractiveSelection);
            loaded.RootPath.Should().Be(Path.GetFullPath(copiedPackageRoot));

            var restrictedRun = () => host.RunSingleAsync(externalImagePath);
            await restrictedRun.Should().ThrowAsync<RuntimePackageException>();

            var result = await host.RunSingleAsync(externalImagePath, RuntimePathTrustMode.UserInteractiveSelection);
            result.ExecutionOutcome.Should().Be(ExecutionOutcome.Succeeded);
        }
        finally
        {
            SafeDeleteDirectory(root);
            SafeDeleteDirectory(externalRoot);
        }
    }

    [Fact]
    public async Task RuntimeHost_WhenRegisteredAsSingletonWithScopedFlowExecution_ShouldPassStrictDiScopeValidation()
    {
        var root = CreateTempDirectory();
        try
        {
            var export = await ExportMinimalPackageAsync(root, "scoped-di-runtime-host");
            var createdScopedServices = 0;

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped<IFlowExecutionService>(_ =>
            {
                Interlocked.Increment(ref createdScopedServices);
                var mock = Substitute.For<IFlowExecutionService>();
                mock.ValidateSnapshot(Arg.Any<ExecutionSnapshot>())
                    .Returns(new FlowValidationResult { IsValid = true });
                mock.ExecuteWithSnapshotAsync(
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
                return mock;
            });
            services.AddSingleton<RuntimePackageValidator>();
            services.AddSingleton<RuntimePackageLoader>();
            services.AddSingleton<RuntimeResultNormalizer>();
            services.AddSingleton<RuntimeHost>();

            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            var host = provider.GetRequiredService<RuntimeHost>();
            await host.LoadPackageAsync(export.PackageRootPath);
            var inputPath = Path.Combine(root, "sample.bmp");
            await File.WriteAllBytesAsync(inputPath, ValidBmpBytes);

            var result = await host.RunSingleAsync(inputPath);
            result.ExecutionOutcome.Should().Be(ExecutionOutcome.Succeeded);
            createdScopedServices.Should().BeGreaterThanOrEqualTo(2);
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task PackageExporterAndLoader_ShouldSkipOutputPathsAndBundleForEachSubGraphResources()
    {
        var root = CreateTempDirectory();
        try
        {
            var nestedModelPath = Path.Combine(root, "nested-model.bin");
            await File.WriteAllBytesAsync(nestedModelPath, [7, 8, 9, 10]);
            var nonExistentOutputDir = @"C:\ClearVision\NG_Images\never-created-output";
            var nonExistentOutputFile = @"C:\ClearVision\NG_Images\never-created-dir\result.txt";

            var subFlow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "loop-body",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "NestedModelOp",
                        Type = OperatorType.ResultOutput,
                        Parameters =
                        [
                            new ParameterDto
                            {
                                Id = Guid.NewGuid(),
                                Name = "ModelPath",
                                DisplayName = "ModelPath",
                                DataType = "file",
                                Value = nestedModelPath
                            }
                        ]
                    }
                ]
            };

            var project = CreateProjectWithDecision("output-and-subgraph");
            project.Flow!.Operators.Add(new OperatorDto
            {
                Id = Guid.NewGuid(),
                Name = "SaveNgImage",
                Type = OperatorType.ImageSave,
                Parameters =
                [
                    new ParameterDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "Directory",
                        DisplayName = "Directory",
                        DataType = "string",
                        Value = nonExistentOutputDir
                    }
                ]
            });
            project.Flow.Operators.Add(new OperatorDto
            {
                Id = Guid.NewGuid(),
                Name = "SaveText",
                Type = OperatorType.TextSave,
                Parameters =
                [
                    new ParameterDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "FilePath",
                        DisplayName = "FilePath",
                        DataType = "string",
                        Value = nonExistentOutputFile
                    }
                ]
            });
            project.Flow.Operators.Add(new OperatorDto
            {
                Id = Guid.NewGuid(),
                Name = "Loop",
                Type = OperatorType.ForEach,
                Parameters =
                [
                    new ParameterDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "SubGraph",
                        DisplayName = "SubGraph",
                        DataType = "string",
                        Value = JsonSerializer.Serialize(subFlow, RuntimeJson.SerializerOptions)
                    }
                ]
            });

            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            var package = await loader.LoadAsync(export.PackageRootPath);

            var imageSaveDir = package.Flow.Operators.Single(op => op.Type == OperatorType.ImageSave)
                .Parameters.Single(p => p.Name == "Directory").Value!.ToString();
            imageSaveDir.Should().Be(nonExistentOutputDir);

            var textSavePath = package.Flow.Operators.Single(op => op.Type == OperatorType.TextSave)
                .Parameters.Single(p => p.Name == "FilePath").Value!.ToString();
            textSavePath.Should().Be(nonExistentOutputFile);

            var rebasedSubGraphJson = package.Flow.Operators.Single(op => op.Type == OperatorType.ForEach)
                .Parameters.Single(p => p.Name == "SubGraph").Value!.ToString()!;
            var rebasedSubFlow = JsonSerializer.Deserialize<OperatorFlowDto>(rebasedSubGraphJson, RuntimeJson.SerializerOptions)!;
            var rebasedModelPath = rebasedSubFlow.Operators.Single().Parameters.Single(p => p.Name == "ModelPath").Value!.ToString()!;
            rebasedModelPath.Should().StartWith(package.RootPath);
            File.Exists(rebasedModelPath).Should().BeTrue();
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task PackageExporterAndLoader_ShouldPreserveNodesEdgesSubGraphShapeWithoutLoss()
    {
        var root = CreateTempDirectory();
        try
        {
            var nestedModelPath = Path.Combine(root, "nodes-edge-model.bin");
            await File.WriteAllBytesAsync(nestedModelPath, [1, 2, 3, 4]);

            var nodeId = Guid.NewGuid();
            var nodesEdgesSubGraphJson = JsonSerializer.Serialize(new
            {
                id = Guid.NewGuid(),
                name = "nodes-edges-loop",
                nodes = new[]
                {
                    new
                    {
                        id = nodeId,
                        name = "NestedNode",
                        type = OperatorType.ResultOutput.ToString(),
                        isEnabled = true,
                        parameters = new[]
                        {
                            new
                            {
                                id = Guid.NewGuid(),
                                name = "ModelPath",
                                displayName = "ModelPath",
                                dataType = "file",
                                value = nestedModelPath
                            }
                        }
                    }
                },
                edges = Array.Empty<object>()
            });

            var project = CreateProjectWithDecision("nodes-edges-subgraph");
            project.Flow!.Operators.Add(new OperatorDto
            {
                Id = Guid.NewGuid(),
                Name = "LoopNodesEdges",
                Type = OperatorType.ForEach,
                Parameters =
                [
                    new ParameterDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "SubGraph",
                        DisplayName = "SubGraph",
                        DataType = "string",
                        Value = nodesEdgesSubGraphJson
                    }
                ]
            });

            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            var package = await loader.LoadAsync(export.PackageRootPath);

            var loadedSubGraphJson = package.Flow.Operators.Single(op => op.Type == OperatorType.ForEach)
                .Parameters.Single(p => p.Name == "SubGraph").Value!.ToString()!;
            using var doc = JsonDocument.Parse(loadedSubGraphJson);
            doc.RootElement.TryGetProperty("nodes", out var nodesEl).Should().BeTrue();
            nodesEl.GetArrayLength().Should().Be(1);
            var rebasedValue = nodesEl[0].GetProperty("parameters")[0].GetProperty("value").GetString()!;
            rebasedValue.Should().StartWith(package.RootPath);
            File.Exists(rebasedValue).Should().BeTrue();

            var entityForEach = package.ExecutionSnapshot!.CreateExecutionFlow().Operators.Single(op => op.Type == OperatorType.ForEach);
            NestedExecutionFlowCatalog.TryResolveForEachSubGraph(entityForEach, out var resolvedSubGraph, out _, out _).Should().BeTrue();
            resolvedSubGraph!.Operators.Should().ContainSingle(op => op.Id == nodeId);
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task PackageLoader_ShouldLoadSpatialAssetsIntoRuntimeAssetContext()
    {
        var root = CreateTempDirectory();
        try
        {
            var spatialPayload = JsonSerializer.SerializeToElement(new { coordinateFrame = "world", scaleMmPerPx = 0.05 });
            var project = CreateProjectWithDecision("spatial-asset-load");
            project.PersistenceRevision = 5;
            project.Assets = new ProjectAssetsDto
            {
                SpatialAssets =
                [
                    new ProjectSpatialAssetDto
                    {
                        AssetId = "spatial-1",
                        Kind = "SpatialTransformV1",
                        Version = "1.0",
                        Producer = "UnitTest",
                        SourceDraftSessionId = "draft-1",
                        ContentHash = ProjectAssetJson.ComputePayloadHash(spatialPayload),
                        ProjectRevision = 5,
                        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                        Status = "authority",
                        Payload = spatialPayload
                    }
                ]
            };

            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            var package = await loader.LoadAsync(export.PackageRootPath);

            package.AssetContext.IsEmpty.Should().BeFalse();
            package.AssetContext.SpatialAssets.Should().ContainSingle();
            package.AssetContext.TryGetSpatialAssetByAssetId("spatial-1", out var spatialAsset).Should().BeTrue();
            spatialAsset.Kind.Should().Be("SpatialTransformV1");
            spatialAsset.PayloadJson.Should().Contain("0.05");
            package.AssetContext.FindSpatialAssetsByKind("SpatialTransformV1").Should().ContainSingle();
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    [Fact]
    public async Task PackageValidator_WhenBundledResourceTamperedOrDeleted_ShouldFailValidation()
    {
        var root = CreateTempDirectory();
        try
        {
            var sourceModelPath = Path.Combine(root, "weights.bin");
            await File.WriteAllBytesAsync(sourceModelPath, [10, 20, 30, 40]);

            var project = CreateProjectWithDecision("bundled-resource-check");
            project.Flow!.Operators.Single().Parameters.Add(new ParameterDto
            {
                Id = Guid.NewGuid(),
                Name = "ModelPath",
                DisplayName = "ModelPath",
                DataType = "file",
                Value = sourceModelPath
            });

            var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
            var export = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
            var resourceFile = Directory.EnumerateFiles(
                Path.Combine(export.PackageRootPath, "assets", "resources"),
                "*",
                SearchOption.AllDirectories).Single();

            await File.WriteAllBytesAsync(resourceFile, [99, 98, 97, 96]);
            var tampered = () => loader.LoadAsync(export.PackageRootPath);
            await tampered.Should().ThrowAsync<RuntimePackageException>()
                .WithMessage("*BundledResourceHashMismatch*");

            File.Delete(resourceFile);
            var missing = () => loader.LoadAsync(export.PackageRootPath);
            await missing.Should().ThrowAsync<RuntimePackageException>()
                .WithMessage("*BundledResourceMissing*");
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public void ExecutionAdmissionService_Preview_ShouldBlockWriteOperatorInsideForEachSubGraph()
    {
        var childOp = new Operator(Guid.NewGuid(), "SaveText", OperatorType.TextSave, 0, 0);
        var subGraphJson = JsonSerializer.Serialize(new
        {
            Id = Guid.NewGuid(),
            Name = "loop-body",
            Operators = new[]
            {
                new
                {
                    Id = childOp.Id,
                    Name = childOp.Name,
                    Type = childOp.Type.ToString(),
                    IsEnabled = true
                }
            },
            Connections = Array.Empty<object>()
        });

        var forEach = new Operator(Guid.NewGuid(), "Loop", OperatorType.ForEach, 0, 0);
        var subGraphParam = new Parameter(
            Guid.NewGuid(),
            "SubGraph",
            "SubGraph",
            string.Empty,
            "string",
            subGraphJson);
        subGraphParam.SetValue(subGraphJson);
        forEach.AddParameter(subGraphParam);

        var flow = new OperatorFlow("nested-side-effect");
        flow.AddOperator(forEach);

        var admission = ExecutionAdmissionService.ValidateStandaloneFlow(flow, ExecutionAdmissionSurface.NodePreview);

        admission.IsAllowed.Should().BeFalse();
        admission.Violations.Should().ContainSingle(v => v.OperatorType == OperatorType.TextSave);
    }

    [Fact]
    public async Task GovernedFlowExecutionService_SandboxDraft_ShouldAllowProjectIndependentSideEffectFreeDebugRun()
    {
        var flow = new OperatorFlow("agent-v2-sandbox-draft");
        flow.AddOperator(new Operator(Guid.NewGuid(), "ResultJudgment", OperatorType.ResultJudgment, 0, 0));

        var engine = Substitute.For<IFlowExecutionEngine>();
        engine.ValidateFlow(Arg.Any<OperatorFlow>()).Returns(new FlowValidationResult { IsValid = true });
        engine.ExecuteFlowDebugAsync(
                Arg.Any<OperatorFlow>(),
                Arg.Any<DebugOptions>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<CancellationToken>())
            .Returns(new FlowDebugExecutionResult
            {
                DebugSessionId = Guid.NewGuid(),
                IsSuccess = true
            });

        var projectRepo = Substitute.For<IProjectRepository>();
        projectRepo.GetByIdFreshAsync(Arg.Any<Guid>()).Returns((Project?)null);
        var governed = new GovernedFlowExecutionService(
            engine,
            new ServerExecutionResourceAuthority(configurationService: null),
            projectRepo);

        var snapshot = new ExecutionSnapshot(
            projectId: flow.Id,
            flow: flow,
            persistenceRevision: 0,
            source: ExecutionSnapshotSource.SandboxDraft,
            runMode: ExecutionRunMode.Debug);

        var result = await governed.ExecuteDebugWithSnapshotAsync(
            snapshot,
            new DebugOptions { DebugSessionId = Guid.NewGuid() });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        await projectRepo.DidNotReceive().GetByIdFreshAsync(Arg.Any<Guid>());
    }

    [Fact]
    public void ExecutionAuthorityMatrix_SandboxDraft_ShouldRejectExternalSideEffectsOperatorAndFormalMode()
    {
        var ioFlow = new OperatorFlow("sandbox-with-io");
        ioFlow.AddOperator(new Operator(Guid.NewGuid(), "SaveText", OperatorType.TextSave, 0, 0));

        var ioSnapshot = new ExecutionSnapshot(
            projectId: ioFlow.Id,
            flow: ioFlow,
            persistenceRevision: 0,
            source: ExecutionSnapshotSource.SandboxDraft,
            runMode: ExecutionRunMode.Debug);
        var ioDecision = ExecutionAuthorityMatrix.Validate(ioSnapshot);
        ioDecision.Allowed.Should().BeFalse();
        ioDecision.Code.Should().Be("ADMISSION_SANDBOX_SIDE_EFFECT_BLOCKED");

        var pureFlow = new OperatorFlow("sandbox-pure");
        pureFlow.AddOperator(new Operator(Guid.NewGuid(), "ResultJudgment", OperatorType.ResultJudgment, 0, 0));

        var formalSnapshot = new ExecutionSnapshot(
            projectId: pureFlow.Id,
            flow: pureFlow,
            persistenceRevision: 0,
            source: ExecutionSnapshotSource.SandboxDraft,
            runMode: ExecutionRunMode.FormalPrimary);
        var formalDecision = ExecutionAuthorityMatrix.Validate(formalSnapshot);
        formalDecision.Allowed.Should().BeFalse();
        formalDecision.Code.Should().Be("ADMISSION_SOURCE_MODE_MISMATCH");

        var operatorSnapshot = new ExecutionSnapshot(
            projectId: pureFlow.Id,
            flow: pureFlow,
            persistenceRevision: 0,
            source: ExecutionSnapshotSource.SandboxDraft,
            runMode: ExecutionRunMode.Debug,
            principal: new ExecutionPrincipal("op-1", "Operator User", "Operator", true));
        var operatorDecision = ExecutionAuthorityMatrix.Validate(operatorSnapshot);
        operatorDecision.Allowed.Should().BeFalse();
        operatorDecision.Code.Should().Be("ADMISSION_OPERATOR_AUTHORITATIVE_SOURCE_REQUIRED");
    }

    private static async Task<RuntimePackageExportResult> ExportMinimalPackageAsync(string root, string name)
    {
        var exporter = new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance);
        return await exporter.ExportAsync(new RuntimePackageExportRequest
        {
            Project = CreateProjectWithDecision(name),
            TargetRootDirectory = root
        });
    }

    private static async Task RewriteRuntimeProfileAsync(string packageRoot, Action<RuntimeProfile> mutate)
    {
        var path = Path.Combine(packageRoot, "runtime-profile.json");
        var profile = JsonSerializer.Deserialize<RuntimeProfile>(
            await File.ReadAllTextAsync(path),
            RuntimeJson.SerializerOptions) ?? new RuntimeProfile();
        mutate(profile);
        await File.WriteAllBytesAsync(
            path,
            JsonSerializer.SerializeToUtf8Bytes(profile, RuntimeJson.SerializerOptions));
    }

    private static ProjectDto CreateProjectWithDecision(string name)
    {
        var operatorId = Guid.NewGuid();
        var decisionPortId = Guid.NewGuid();
        return new ProjectDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "audit-flow",
                DecisionConfiguration = new DecisionConfiguration
                {
                    FinalDecisionBinding = new FinalDecisionBinding
                    {
                        SourceOperatorId = operatorId,
                        SourceOutputPortId = decisionPortId,
                        SourceOutputName = "JudgmentResult",
                        DataType = DecisionValueType.String,
                        Rule = DecisionInterpretationRule.StringMap,
                        OkValue = "OK",
                        NgValue = "NG"
                    }
                },
                Operators =
                [
                    new OperatorDto
                    {
                        Id = operatorId,
                        Name = "ResultJudgment",
                        Type = OperatorType.ResultJudgment,
                        OutputPorts =
                        [
                            new PortDto
                            {
                                Id = decisionPortId,
                                Name = "JudgmentResult",
                                Direction = PortDirection.Output,
                                DataType = PortDataType.String
                            }
                        ]
                    }
                ]
            }
        };
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "ClearVision.RuntimeAuditFixesTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void SafeDeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class RecordingResultWriter : IRuntimeResultRecordWriter
    {
        private readonly Action<CancellationToken>? _onEnqueue;

        public RecordingResultWriter(Action<CancellationToken>? onEnqueue = null)
        {
            _onEnqueue = onEnqueue;
        }

        public List<RuntimeNormalizedResult> Results { get; } = [];

        public int DroppedCount => 0;

        public ValueTask<bool> EnqueueAsync(RuntimeNormalizedResult result, CancellationToken cancellationToken)
        {
            _onEnqueue?.Invoke(cancellationToken);
            Results.Add(result);
            return ValueTask.FromResult(true);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
