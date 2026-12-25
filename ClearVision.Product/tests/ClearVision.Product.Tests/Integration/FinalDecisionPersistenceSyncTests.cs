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
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Repositories;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Integration;

[Collection(ProjectSaveCoordinatorTestCollections.ProjectSaveCoordinatorState)]
[TestClassification(TestDomain.General, TestPurpose.Integration, TestLane.Pr, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class FinalDecisionPersistenceSyncTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly string _root;
    private readonly DbContextOptions<VisionDbContext> _dbOptions;
    private readonly JsonFileProjectFlowStorage _flowStorage;
    private readonly string _transactionRoot;

    public FinalDecisionPersistenceSyncTests()
    {
        ProjectSaveCoordinator.ResetStaticStateForTests();
        _root = Path.Combine(Path.GetTempPath(), "ClearVision.FinalDecisionPersistenceSyncTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        var dbPath = Path.Combine(_root, "vision.db");
        _dbOptions = new DbContextOptionsBuilder<VisionDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False")
            .Options;
        _flowStorage = new JsonFileProjectFlowStorage(Path.Combine(_root, "flows"));
        _transactionRoot = Path.Combine(_root, "transactions");

        using var db = new VisionDbContext(_dbOptions);
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        ProjectSaveCoordinator.ResetStaticStateForTests();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task CreateAndUpdateFlow_WithRealSqlite_ShouldSyncDatabaseForStoredInspectionAndReflectLatestBinding()
    {
        var sourceOpId = Guid.NewGuid();
        var sourceOutPortId = Guid.NewGuid();
        var judgeOpId = Guid.NewGuid();
        var judgeInPortId = Guid.NewGuid();
        var judgeOutPortId = Guid.NewGuid();
        var paramId = Guid.NewGuid();

        // 1. 创建带流程、连线、参数和最终判定绑定的工程，验证直接同步落库。
        ProjectDto created;
        await using (var createDb = new VisionDbContext(_dbOptions))
        {
            var projectService = CreateProjectService(createDb);
            created = await projectService.CreateAsync(new CreateProjectRequest
            {
                Name = "real-sqlite-sync",
                Flow = BuildTwoOperatorFlow(
                    "FlowV1",
                    sourceOpId,
                    sourceOutPortId,
                    judgeOpId,
                    judgeInPortId,
                    judgeOutPortId,
                    paramId,
                    thresholdValue: 10,
                    trueMeansOk: true)
            });

            // 2. 在同一个 DbContext（实体已被追踪）下再次更新同 ID 算子，验证不会触发 EF Core Identity Map / 主键冲突。
            await projectService.UpdateFlowAsync(created.Id, new UpdateFlowRequest
            {
                Name = "FlowV2SameContext",
                ExpectedPersistenceRevision = created.PersistenceRevision,
                Operators = BuildTwoOperatorFlow(
                    "FlowV2SameContext",
                    sourceOpId,
                    sourceOutPortId,
                    judgeOpId,
                    judgeInPortId,
                    judgeOutPortId,
                    paramId,
                    thresholdValue: 20,
                    trueMeansOk: true).Operators,
                Connections =
                [
                    new OperatorConnectionDto
                    {
                        Id = Guid.NewGuid(),
                        SourceOperatorId = sourceOpId,
                        SourcePortId = sourceOutPortId,
                        TargetOperatorId = judgeOpId,
                        TargetPortId = judgeInPortId
                    }
                ],
                DecisionConfiguration = CreateBooleanDecision(judgeOpId, judgeOutPortId, trueMeansOk: true)
            });
        }

        // 3. 全新 DbContext 中通过 InspectionService.ExecuteSingleAsync(flow: null) 从 DB 权威快照运行，验证不读 flow.json 且判定为 OK。
        var runAfterV2 = await ExecuteStoredSingleAsync(created.Id, judgeOpId, isOkOutput: true);
        runAfterV2.Result.DecisionOutcome.Should().Be(DecisionOutcome.Ok);
        runAfterV2.ExecutedFlow.Name.Should().Be("FlowV2SameContext");
        runAfterV2.ExecutedFlow.Operators.Should().HaveCount(2);
        runAfterV2.ExecutedFlow.Connections.Should().HaveCount(1);
        runAfterV2.ExecutedFlow.Operators.Single(op => op.Id == judgeOpId)
            .Parameters.Single(p => p.Name == "ExpectedValue").Value.Should().Be("20");

        // 4. 在全新 DbContext（新请求作用域）中更新为 trueMeansOk = false 与新阈值 42。
        await using (var updateDb = new VisionDbContext(_dbOptions))
        {
            var projectService = CreateProjectService(updateDb);
            var updated = await projectService.UpdateFlowAsync(created.Id, new UpdateFlowRequest
            {
                Name = "FlowV3FreshContext",
                ExpectedPersistenceRevision = 1,
                Operators = BuildTwoOperatorFlow(
                    "FlowV3FreshContext",
                    sourceOpId,
                    sourceOutPortId,
                    judgeOpId,
                    judgeInPortId,
                    judgeOutPortId,
                    paramId,
                    thresholdValue: 42,
                    trueMeansOk: false).Operators,
                Connections =
                [
                    new OperatorConnectionDto
                    {
                        Id = Guid.NewGuid(),
                        SourceOperatorId = sourceOpId,
                        SourcePortId = sourceOutPortId,
                        TargetOperatorId = judgeOpId,
                        TargetPortId = judgeInPortId
                    }
                ],
                DecisionConfiguration = CreateBooleanDecision(judgeOpId, judgeOutPortId, trueMeansOk: false)
            });
            updated.PersistenceRevision.Should().Be(2);
        }

        // 5. 全新 DbContext 再次正式运行，应立刻按最新 DB 配置判定为 NG。
        var runAfterV3 = await ExecuteStoredSingleAsync(created.Id, judgeOpId, isOkOutput: true);
        runAfterV3.Result.DecisionOutcome.Should().Be(DecisionOutcome.Ng);
        runAfterV3.ExecutedFlow.Name.Should().Be("FlowV3FreshContext");
        runAfterV3.ExecutedFlow.Operators.Single(op => op.Id == judgeOpId)
            .Parameters.Single(p => p.Name == "ExpectedValue").Value.Should().Be("42");
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenJsonExplicitlyClearsDecisionConfiguration_ShouldClearDatabaseAndFlowJsonWithoutResurrection()
    {
        var judgeOpId = Guid.NewGuid();
        var judgeOutPortId = Guid.NewGuid();

        ProjectDto created;
        await using (var createDb = new VisionDbContext(_dbOptions))
        {
            created = await CreateProjectService(createDb).CreateAsync(new CreateProjectRequest
            {
                Name = "template-clear-sqlite",
                Flow = new OperatorFlowDto
                {
                    Name = "BeforeTemplate",
                    Operators = [CreateJudgeOperator(judgeOpId, Guid.NewGuid(), judgeOutPortId, Guid.NewGuid(), 10)],
                    Connections = [],
                    DecisionConfiguration = CreateBooleanDecision(judgeOpId, judgeOutPortId, trueMeansOk: true)
                }
            });
        }

        var clearRequestJson = JsonSerializer.Serialize(new
        {
            name = "AfterTemplate",
            expectedPersistenceRevision = created.PersistenceRevision,
            operators = new[] { CreateJudgeOperator(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 5) },
            connections = Array.Empty<object>(),
            decisionConfiguration = (DecisionConfiguration?)null
        }, JsonOptions);
        var clearRequest = JsonSerializer.Deserialize<UpdateFlowRequest>(clearRequestJson, JsonOptions)!;
        clearRequest.HasDecisionConfiguration.Should().BeTrue();

        await using (var updateDb = new VisionDbContext(_dbOptions))
        {
            var saved = await CreateProjectService(updateDb).UpdateFlowAsync(created.Id, clearRequest);
            saved.Flow!.DecisionConfiguration.Should().BeNull();
        }

        await using (var verifyDb = new VisionDbContext(_dbOptions))
        {
            var repo = new ProjectRepository(verifyDb);
            var dbProject = await repo.GetWithFlowAsync(created.Id);
            dbProject.Should().NotBeNull();
            dbProject!.Flow.Name.Should().Be("AfterTemplate");
            dbProject.Flow.DecisionConfiguration.Should().BeNull();
        }

        var fileJson = await _flowStorage.LoadFlowJsonAsync(created.Id);
        JsonSerializer.Deserialize<OperatorFlowDto>(fileJson!, JsonOptions)!.DecisionConfiguration.Should().BeNull();
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenJsonOmitsDecisionConfiguration_ShouldPreserveExistingBindingInDatabaseAndFlowJson()
    {
        var judgeOpId = Guid.NewGuid();
        var judgeInPortId = Guid.NewGuid();
        var judgeOutPortId = Guid.NewGuid();
        var paramId = Guid.NewGuid();

        ProjectDto created;
        await using (var createDb = new VisionDbContext(_dbOptions))
        {
            created = await CreateProjectService(createDb).CreateAsync(new CreateProjectRequest
            {
                Name = "omit-decision-sqlite",
                Flow = new OperatorFlowDto
                {
                    Name = "OriginalFlow",
                    Operators = [CreateJudgeOperator(judgeOpId, judgeInPortId, judgeOutPortId, paramId, 10)],
                    Connections = [],
                    DecisionConfiguration = CreateBooleanDecision(judgeOpId, judgeOutPortId, trueMeansOk: false)
                }
            });
        }

        var partialJson = JsonSerializer.Serialize(new
        {
            name = "RenamedFlow",
            expectedPersistenceRevision = created.PersistenceRevision,
            operators = new[] { CreateJudgeOperator(judgeOpId, judgeInPortId, judgeOutPortId, paramId, 15) },
            connections = Array.Empty<object>()
        }, JsonOptions);
        var partialRequest = JsonSerializer.Deserialize<UpdateFlowRequest>(partialJson, JsonOptions)!;
        partialRequest.HasDecisionConfiguration.Should().BeFalse();

        await using (var updateDb = new VisionDbContext(_dbOptions))
        {
            await CreateProjectService(updateDb).UpdateFlowAsync(created.Id, partialRequest);
        }

        await using (var verifyDb = new VisionDbContext(_dbOptions))
        {
            var repo = new ProjectRepository(verifyDb);
            var dbProject = await repo.GetWithFlowAsync(created.Id);
            dbProject.Should().NotBeNull();
            dbProject!.Flow.Name.Should().Be("RenamedFlow");
            dbProject.Flow.DecisionConfiguration.Should().NotBeNull();
            dbProject.Flow.DecisionConfiguration!.FinalDecisionBinding!.TrueMeansOk.Should().BeFalse();
        }

        var fileJson = await _flowStorage.LoadFlowJsonAsync(created.Id);
        var persistedDto = JsonSerializer.Deserialize<OperatorFlowDto>(fileJson!, JsonOptions)!;
        persistedDto.DecisionConfiguration.Should().NotBeNull();
        persistedDto.DecisionConfiguration!.FinalDecisionBinding!.TrueMeansOk.Should().BeFalse();
    }

    private ProjectService CreateProjectService(VisionDbContext db)
    {
        var repository = new ProjectRepository(db);
        var runtime = Substitute.For<IInspectionRuntimeCoordinator>();
        runtime.TryAcquireMutationLeaseAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<ProjectMutationLease?>(new ProjectMutationLease(
                call.ArgAt<Guid>(0),
                call.ArgAt<string>(1),
                () => ValueTask.CompletedTask)));
        var coordinator = new ProjectSaveCoordinator(
            repository,
            _flowStorage,
            transactionRoot: _transactionRoot);
        return new ProjectService(
            repository,
            _flowStorage,
            new OperatorFactory(),
            NullLogger<ProjectService>.Instance,
            projectVariableSessions: null,
            saveCoordinator: coordinator,
            runtimeCoordinator: runtime);
    }

    private async Task<(InspectionResult Result, OperatorFlow ExecutedFlow)> ExecuteStoredSingleAsync(
        Guid projectId,
        Guid judgeOpId,
        bool isOkOutput)
    {
        await using var db = new VisionDbContext(_dbOptions);
        var repo = new ProjectRepository(db);
        var resultRepo = Substitute.For<IInspectionResultRepository>();
        resultRepo.AddAsync(Arg.Any<InspectionResult>()).Returns(call => Task.FromResult(call.Arg<InspectionResult>()));

        OperatorFlow? capturedFlow = null;
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution
            .ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedFlow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                return Task.FromResult(new FlowExecutionResult
                {
                    IsSuccess = true,
                    ExecutionTimeMs = 6,
                    OperatorResults =
                    [
                        new OperatorExecutionResult
                        {
                            OperatorId = judgeOpId,
                            IsSuccess = true,
                            OutputData = new Dictionary<string, object> { ["IsOk"] = isOkOutput }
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
        capturedFlow.Should().NotBeNull();
        return (result, capturedFlow!);
    }

    private static OperatorFlowDto BuildTwoOperatorFlow(
        string flowName,
        Guid sourceOpId,
        Guid sourceOutPortId,
        Guid judgeOpId,
        Guid judgeInPortId,
        Guid judgeOutPortId,
        Guid paramId,
        int thresholdValue,
        bool trueMeansOk) => new()
    {
        Name = flowName,
        Operators =
        [
            new OperatorDto
            {
                Id = sourceOpId,
                Name = "Blob",
                Type = OperatorType.BlobAnalysis,
                IsEnabled = true,
                OutputPorts =
                [
                    new PortDto
                    {
                        Id = sourceOutPortId,
                        Name = "BlobCount",
                        Direction = PortDirection.Output,
                        DataType = PortDataType.Integer
                    }
                ]
            },
            CreateJudgeOperator(judgeOpId, judgeInPortId, judgeOutPortId, paramId, thresholdValue)
        ],
        Connections =
        [
            new OperatorConnectionDto
            {
                Id = Guid.NewGuid(),
                SourceOperatorId = sourceOpId,
                SourcePortId = sourceOutPortId,
                TargetOperatorId = judgeOpId,
                TargetPortId = judgeInPortId
            }
        ],
        DecisionConfiguration = CreateBooleanDecision(judgeOpId, judgeOutPortId, trueMeansOk)
    };

    private static OperatorDto CreateJudgeOperator(
        Guid judgeOpId,
        Guid judgeInPortId,
        Guid judgeOutPortId,
        Guid paramId,
        int thresholdValue) => new()
    {
        Id = judgeOpId,
        Name = "FinalJudge",
        Type = OperatorType.ResultJudgment,
        IsEnabled = true,
        InputPorts =
        [
            new PortDto
            {
                Id = judgeInPortId,
                Name = "Value",
                Direction = PortDirection.Input,
                DataType = PortDataType.Integer
            }
        ],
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
                Id = judgeOutPortId,
                Name = "IsOk",
                Direction = PortDirection.Output,
                DataType = PortDataType.Boolean
            }
        ],
        Parameters =
        [
            new ParameterDto
            {
                Id = paramId,
                Name = "ExpectedValue",
                DisplayName = "ExpectedValue",
                DataType = "string",
                DefaultValue = "10",
                Value = thresholdValue.ToString()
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
}
