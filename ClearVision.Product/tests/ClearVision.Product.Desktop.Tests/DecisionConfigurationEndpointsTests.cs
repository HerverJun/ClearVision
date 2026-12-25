using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Repositories;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[Collection(ProjectSaveCoordinatorTestCollections.ProjectSaveCoordinatorState)]
[TestClassification(TestDomain.Desktop, TestPurpose.Integration, TestLane.Pr, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class DecisionConfigurationEndpointsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ValidateEndpoint_WithDanglingConnection_ShouldReturn200AndEligibleOutputs()
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DecisionTestHost.CreateAsync(root);
            var judgeId = Guid.NewGuid();
            var isOkPortId = Guid.NewGuid();
            var request = new OperatorFlowDto
            {
                Name = "DraftWithBrokenEdge",
                Operators =
                [
                    CreateResultJudgmentOperator(judgeId, isOkPortId, "Judge")
                ],
                Connections =
                [
                    new OperatorConnectionDto
                    {
                        Id = Guid.NewGuid(),
                        SourceOperatorId = Guid.NewGuid(),
                        SourcePortId = Guid.NewGuid(),
                        TargetOperatorId = judgeId,
                        TargetPortId = Guid.NewGuid()
                    }
                ],
                DecisionConfiguration = CreateBooleanDecision(judgeId, isOkPortId, trueMeansOk: true)
            };

            using var response = await host.Client.PostAsJsonAsync(
                "/api/inspection/decision-configuration/validate",
                request);

            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("isValid").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("issues").GetArrayLength().Should().Be(0);
            var eligible = doc.RootElement.GetProperty("eligibleOutputs");
            eligible.GetArrayLength().Should().BeGreaterOrEqualTo(2);
            eligible.EnumerateArray().Should().Contain(item =>
                item.GetProperty("operatorId").GetGuid() == judgeId &&
                item.GetProperty("outputName").GetString() == "IsOk");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task ValidateEndpoint_WithDuplicateOperatorId_ShouldReturn400()
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DecisionTestHost.CreateAsync(root);
            var dupId = Guid.NewGuid();
            var request = new OperatorFlowDto
            {
                Name = "DuplicateOperators",
                Operators =
                [
                    CreateResultJudgmentOperator(dupId, Guid.NewGuid(), "JudgeA"),
                    CreateResultJudgmentOperator(dupId, Guid.NewGuid(), "JudgeB")
                ]
            };

            using var response = await host.Client.PostAsJsonAsync(
                "/api/inspection/decision-configuration/validate",
                request);

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("Duplicate operator id");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task CreateUpdateAndClearFlow_ShouldSyncDatabaseForStoredInspectionWithoutResurrectingClearedDecision()
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DecisionTestHost.CreateAsync(root);
            var judgeId = Guid.NewGuid();
            var isOkPortId = Guid.NewGuid();

            // 1. CreateAsync 携带完整流程与最终判定，应同步写入 SQLite DB，供 StoredProjectExecution 直接读取。
            var createRequest = new CreateProjectRequest
            {
                Name = "sync-db-decision-project",
                Flow = new OperatorFlowDto
                {
                    Name = "InitialFlow",
                    Operators = [CreateResultJudgmentOperator(judgeId, isOkPortId, "JudgeV1")],
                    Connections = [],
                    DecisionConfiguration = CreateBooleanDecision(judgeId, isOkPortId, trueMeansOk: true)
                }
            };
            using var createResp = await host.Client.PostAsJsonAsync("/api/projects", createRequest);
            createResp.StatusCode.Should().Be(HttpStatusCode.Created, await createResp.Content.ReadAsStringAsync());
            var created = (await createResp.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions))!;

            var firstRun = await host.ExecuteStoredSingleAsync(created.Id, judgeId, outputIsOk: true);
            firstRun.DecisionOutcome.Should().Be(DecisionOutcome.Ok);
            firstRun.ExecutedFlowName.Should().Be("InitialFlow");

            // 2. PUT /api/projects/{id}/flow 更改判定极性为 trueMeansOk=false，DB 应同步更新，再次运行立即按新版判定为 NG。
            var updatePayload = JsonSerializer.Serialize(new
            {
                name = "UpdatedFlow",
                expectedPersistenceRevision = created.PersistenceRevision,
                operators = new[] { CreateResultJudgmentOperator(judgeId, isOkPortId, "JudgeV2") },
                connections = Array.Empty<object>(),
                decisionConfiguration = CreateBooleanDecision(judgeId, isOkPortId, trueMeansOk: false)
            }, JsonOptions);
            using var updateResp = await host.Client.PutAsync(
                $"/api/projects/{created.Id}/flow",
                new StringContent(updatePayload, Encoding.UTF8, "application/json"));
            updateResp.StatusCode.Should().Be(HttpStatusCode.OK, await updateResp.Content.ReadAsStringAsync());
            using var updateDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync());
            var revAfterUpdate = updateDoc.RootElement.GetProperty("persistenceRevision").GetInt64();

            var secondRun = await host.ExecuteStoredSingleAsync(created.Id, judgeId, outputIsOk: true);
            secondRun.DecisionOutcome.Should().Be(DecisionOutcome.Ng);
            secondRun.ExecutedFlowName.Should().Be("UpdatedFlow");

            // 3. PUT /api/projects/{id}/flow 省略 decisionConfiguration 字段（旧局部调用），应保留既有绑定。
            var partialPayload = JsonSerializer.Serialize(new
            {
                name = "PartialRenamedFlow",
                expectedPersistenceRevision = revAfterUpdate,
                operators = new[] { CreateResultJudgmentOperator(judgeId, isOkPortId, "JudgeV2") },
                connections = Array.Empty<object>()
            }, JsonOptions);
            using var partialResp = await host.Client.PutAsync(
                $"/api/projects/{created.Id}/flow",
                new StringContent(partialPayload, Encoding.UTF8, "application/json"));
            partialResp.StatusCode.Should().Be(HttpStatusCode.OK, await partialResp.Content.ReadAsStringAsync());
            using var partialDoc = JsonDocument.Parse(await partialResp.Content.ReadAsStringAsync());
            var revAfterPartial = partialDoc.RootElement.GetProperty("persistenceRevision").GetInt64();

            var dbAfterPartial = await host.LoadDatabaseFlowAsync(created.Id);
            dbAfterPartial.Name.Should().Be("PartialRenamedFlow");
            dbAfterPartial.DecisionConfiguration.Should().NotBeNull();
            dbAfterPartial.DecisionConfiguration!.FinalDecisionBinding!.TrueMeansOk.Should().BeFalse();

            // 4. PUT /api/projects/{id}/flow 显式传 decisionConfiguration: null（套用无判定模板），DB 与 flow.json 均应清空且绝不复活。
            var clearPayload = JsonSerializer.Serialize(new
            {
                name = "TemplateFlow",
                expectedPersistenceRevision = revAfterPartial,
                operators = new[] { CreateResultJudgmentOperator(Guid.NewGuid(), Guid.NewGuid(), "TemplateJudge") },
                connections = Array.Empty<object>(),
                decisionConfiguration = (DecisionConfiguration?)null
            }, JsonOptions);
            using var clearResp = await host.Client.PutAsync(
                $"/api/projects/{created.Id}/flow",
                new StringContent(clearPayload, Encoding.UTF8, "application/json"));
            clearResp.StatusCode.Should().Be(HttpStatusCode.OK, await clearResp.Content.ReadAsStringAsync());

            var dbAfterClear = await host.LoadDatabaseFlowAsync(created.Id);
            dbAfterClear.Name.Should().Be("TemplateFlow");
            dbAfterClear.DecisionConfiguration.Should().BeNull();

            using var getResp = await host.Client.GetAsync($"/api/projects/{created.Id}");
            getResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var reloaded = (await getResp.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions))!;
            reloaded.Flow!.DecisionConfiguration.Should().BeNull();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task ImportCopiedProject_WithDuplicateOperatorAndPortIds_ShouldReturn201AndRemapIdentities()
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DecisionTestHost.CreateAsync(root);
            var judgeId = Guid.NewGuid();
            var isOkPortId = Guid.NewGuid();
            var sourceFlow = new OperatorFlowDto
            {
                Name = "ExportedFlow",
                Operators = [CreateResultJudgmentOperator(judgeId, isOkPortId, "Judge")],
                Connections = [],
                DecisionConfiguration = CreateBooleanDecision(judgeId, isOkPortId, trueMeansOk: true)
            };

            using var firstResp = await host.Client.PostAsJsonAsync("/api/projects", new CreateProjectRequest
            {
                Name = "source-project",
                Flow = sourceFlow
            });
            firstResp.StatusCode.Should().Be(HttpStatusCode.Created, await firstResp.Content.ReadAsStringAsync());
            var sourceProject = (await firstResp.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions))!;

            // 模拟导出再导入（保留与源工程相同的算子/端口 ID）
            using var importResp = await host.Client.PostAsJsonAsync("/api/projects", new CreateProjectRequest
            {
                Name = "imported-project",
                Flow = sourceProject.Flow
            });
            importResp.StatusCode.Should().Be(HttpStatusCode.Created, await importResp.Content.ReadAsStringAsync());
            var imported = (await importResp.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions))!;
            imported.Flow!.Id.Should().Be(imported.Id);
            var importedOp = imported.Flow.Operators.Should().ContainSingle().Subject;
            importedOp.Id.Should().NotBe(judgeId);
            var importedIsOk = importedOp.OutputPorts.Single(p => p.Name == "IsOk");
            importedIsOk.Id.Should().NotBe(isOkPortId);
            imported.Flow.DecisionConfiguration!.FinalDecisionBinding!.SourceOperatorId.Should().Be(importedOp.Id);
            imported.Flow.DecisionConfiguration.FinalDecisionBinding.SourceOutputPortId.Should().Be(importedIsOk.Id);

            var run = await host.ExecuteStoredSingleAsync(imported.Id, importedOp.Id, outputIsOk: true);
            run.DecisionOutcome.Should().Be(DecisionOutcome.Ok);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static OperatorDto CreateResultJudgmentOperator(Guid id, Guid isOkPortId, string name) => new()
    {
        Id = id,
        Name = name,
        Type = OperatorType.ResultJudgment,
        IsEnabled = true,
        OutputPorts =
        [
            new PortDto
            {
                Id = Guid.NewGuid(),
                Name = "JudgmentResult",
                Direction = PortDirection.Output,
                DataType = PortDataType.String
            },
            new PortDto
            {
                Id = isOkPortId,
                Name = "IsOk",
                Direction = PortDirection.Output,
                DataType = PortDataType.Boolean
            }
        ]
    };

    private static DecisionConfiguration CreateBooleanDecision(Guid opId, Guid portId, bool trueMeansOk) => new()
    {
        FinalDecisionBinding = new FinalDecisionBinding
        {
            SourceOperatorId = opId,
            SourceOutputPortId = portId,
            SourceOutputName = "IsOk",
            DataType = DecisionValueType.Boolean,
            Rule = DecisionInterpretationRule.Boolean,
            TrueMeansOk = trueMeansOk
        },
        MissingDecisionPolicy = MissingDecisionPolicy.Undetermined
    };

    private static string CreateTempPath() =>
        Path.Combine(Path.GetTempPath(), "ClearVision.DecisionConfigEndpoints.Tests", Guid.NewGuid().ToString("N"));

    private static void Cleanup(string root)
    {
        ProjectSaveCoordinator.ResetStaticStateForTests();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed record StoredRunOutcome(DecisionOutcome? DecisionOutcome, string ExecutedFlowName);

    private sealed class DecisionTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private DecisionTestHost(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public static async Task<DecisionTestHost> CreateAsync(string root)
        {
            ProjectSaveCoordinator.ResetStaticStateForTests();
            Directory.CreateDirectory(root);
            var databasePath = Path.Combine(root, "vision.db");
            var transactionRoot = Path.Combine(root, "transactions");
            IProjectFlowStorage flowStorage = new JsonFileProjectFlowStorage(Path.Combine(root, "flows"));
            IProjectAssetStorage assetStorage = new JsonFileProjectAssetStorage(Path.Combine(root, "assets"));
            var registry = new ProjectVariableSessionRegistry(
                new JsonFileProjectVariableStateStore(Path.Combine(root, "variable-state")));
            var runtimeCoordinator = Substitute.For<IInspectionRuntimeCoordinator>();
            runtimeCoordinator
                .TryAcquireMutationLeaseAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(call => Task.FromResult<ProjectMutationLease?>(new ProjectMutationLease(
                    call.ArgAt<Guid>(0),
                    call.ArgAt<string>(1),
                    () => ValueTask.CompletedTask)));

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });
            builder.WebHost.UseTestServer();
            builder.Services.AddDbContext<VisionDbContext>(options =>
                options.UseSqlite($"Data Source={databasePath};Pooling=False"));
            builder.Services.AddScoped<IProjectRepository, ProjectRepository>();
            builder.Services.AddSingleton(flowStorage);
            builder.Services.AddSingleton(assetStorage);
            builder.Services.AddSingleton(registry);
            builder.Services.AddSingleton(runtimeCoordinator);
            builder.Services.AddSingleton<IOperatorFactory>(new OperatorFactory());
            builder.Services.AddSingleton<ILogger<ProjectService>>(NullLogger<ProjectService>.Instance);
            builder.Services.AddScoped(services => new ProjectSaveCoordinator(
                services.GetRequiredService<IProjectRepository>(),
                flowStorage,
                registry,
                transactionRoot,
                null,
                assetStorage));
            builder.Services.AddScoped<ProjectService>();
            builder.Services.AddScoped(services => new RuntimePackageExporter(
                services.GetRequiredService<IOperatorFactory>(),
                NullLogger<RuntimePackageExporter>.Instance));
            builder.Services.AddSingleton(services => new StationPackageStore(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<StationPackageStore>.Instance));

            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Items["CurrentUser"] = new UserSession
                {
                    UserId = "decision-test-admin",
                    Username = "decision-test-admin",
                    Role = UserRole.Admin.ToString(),
                    ExpiresAt = DateTime.UtcNow.AddHours(1)
                };
                await next();
            });
            InvokePrivateEndpointMapper(app, "MapProjectEndpoints");
            ApiEndpoints.MapDecisionConfigurationEndpoints(app);

            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<VisionDbContext>().Database.EnsureCreatedAsync();
            }

            await app.StartAsync();
            return new DecisionTestHost(app);
        }

        public async Task<OperatorFlow> LoadDatabaseFlowAsync(Guid projectId)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = await repo.GetWithFlowAsync(projectId);
            project.Should().NotBeNull();
            return project!.Flow;
        }

        public async Task<StoredRunOutcome> ExecuteStoredSingleAsync(Guid projectId, Guid judgeOperatorId, bool outputIsOk)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var resultRepo = Substitute.For<IInspectionResultRepository>();
            resultRepo.AddAsync(Arg.Any<InspectionResult>()).Returns(call => Task.FromResult(call.Arg<InspectionResult>()));
            var flowExecution = Substitute.For<IFlowExecutionService>();
            string executedFlowName = string.Empty;
            flowExecution
                .ExecuteWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<bool>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var executedFlow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    executedFlowName = executedFlow.Name;
                    return Task.FromResult(new FlowExecutionResult
                    {
                        IsSuccess = true,
                        ExecutionTimeMs = 5,
                        OperatorResults =
                        [
                            new OperatorExecutionResult
                            {
                                OperatorId = judgeOperatorId,
                                IsSuccess = true,
                                OutputData = new Dictionary<string, object> { ["IsOk"] = outputIsOk }
                            }
                        ]
                    });
                });
            var neverReadFlowStorage = Substitute.For<IProjectFlowStorage>();
            var inspectionService = new InspectionService(
                resultRepo,
                repo,
                flowExecution,
                Substitute.For<IImageAcquisitionService>(),
                Substitute.For<IConfigurationService>(),
                Substitute.For<IInspectionRuntimeCoordinator>(),
                Substitute.For<IInspectionWorker>(),
                Substitute.For<IImageCacheRepository>(),
                new AnalysisDataBuilder(),
                neverReadFlowStorage,
                NullLogger<InspectionService>.Instance);

            var result = await inspectionService.ExecuteSingleAsync(projectId, [1, 2, 3, 4], flow: null);
            _ = neverReadFlowStorage.DidNotReceive().LoadFlowJsonAsync(projectId);
            return new StoredRunOutcome(result.DecisionOutcome, executedFlowName);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
        }

        private static void InvokePrivateEndpointMapper(IEndpointRouteBuilder app, string methodName)
        {
            var method = typeof(ApiEndpoints).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static);
            method.Should().NotBeNull();
            method!.Invoke(null, [app]);
        }
    }
}
