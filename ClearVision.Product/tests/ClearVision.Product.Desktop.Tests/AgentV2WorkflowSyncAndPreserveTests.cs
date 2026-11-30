using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.DependencyInjection;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class AgentV2WorkflowSyncAndPreserveTests
{
    private static ServiceProvider CreateCoreProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning));
        services.AddVisionRuntimeCoreServices();
        return services.BuildServiceProvider();
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cv-agent-v2-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CreateSyntheticPng(string dir, string fileName)
    {
        var path = Path.Combine(dir, fileName);
        using var mat = new Mat(120, 160, MatType.CV_8UC3, new Scalar(20, 20, 20));
        Cv2.Circle(mat, new Point(50, 60), 18, new Scalar(240, 240, 240), -1);
        Cv2.Circle(mat, new Point(110, 60), 18, new Scalar(240, 240, 240), -1);
        Cv2.ImWrite(path, mat);
        return path;
    }

    private static JsonElement BuildExistingProjectFlowJson(
        out Guid flowId,
        out Guid acqId,
        out Guid thId,
        out Guid blobId,
        out Guid conn1Id,
        out Guid conn2Id,
        out Guid conn3Id,
        out Guid thParamId,
        out Guid acqOutPortId,
        out Guid thInPortId,
        double thresholdValue = 120)
    {
        flowId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        acqId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        thId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        blobId = Guid.Parse("44444444-4444-4444-4444-444444444444");

        acqOutPortId = Guid.Parse("aaaaaaaa-0001-0001-0001-000000000001");
        thInPortId = Guid.Parse("aaaaaaaa-0002-0002-0002-000000000001");
        var thOutPortId = Guid.Parse("aaaaaaaa-0002-0002-0002-000000000002");
        var blobInPortId = Guid.Parse("aaaaaaaa-0003-0003-0003-000000000001");
        var blobSrcPortId = Guid.Parse("aaaaaaaa-0003-0003-0003-000000000002");

        conn1Id = Guid.Parse("bbbbbbbb-0001-0001-0001-000000000001");
        conn2Id = Guid.Parse("bbbbbbbb-0002-0002-0002-000000000002");
        conn3Id = Guid.Parse("bbbbbbbb-0003-0003-0003-000000000003");
        thParamId = Guid.Parse("cccccccc-0001-0001-0001-000000000001");

        var payload = new
        {
            id = flowId,
            name = "工程A_零件计数流程",
            decisionConfiguration = new
            {
                schemaVersion = "1.0",
                mode = "ExplicitRules",
                aggregation = "AllMustPass",
                rules = new[]
                {
                    new
                    {
                        id = "rule_part_count",
                        name = "零件数下限判定",
                        operatorId = blobId,
                        outputKey = "BlobCount",
                        condition = "GreaterThanOrEqual",
                        targetValue = 2
                    }
                }
            },
            operators = new object[]
            {
                new
                {
                    id = acqId,
                    name = "工位A采图",
                    type = "ImageAcquisition",
                    x = 120,
                    y = 200,
                    isEnabled = true,
                    metadata = new { stationTag = "ST-A", note = "保留原采图元数据" },
                    inputPorts = Array.Empty<object>(),
                    outputPorts = new[]
                    {
                        new { id = acqOutPortId, name = "Image", dataType = "Image", direction = 1, isRequired = false }
                    },
                    parameters = Array.Empty<object>()
                },
                new
                {
                    id = thId,
                    name = "固定阈值分割",
                    type = "Thresholding",
                    x = 380,
                    y = 200,
                    isEnabled = true,
                    metadata = new { owner = "engineer-a", lockedLayout = true },
                    inputPorts = new[]
                    {
                        new { id = thInPortId, name = "Image", dataType = "Image", direction = 0, isRequired = true }
                    },
                    outputPorts = new[]
                    {
                        new { id = thOutPortId, name = "Image", dataType = "Image", direction = 1, isRequired = false }
                    },
                    parameters = new[]
                    {
                        new { id = thParamId, name = "Threshold", displayName = "阈值", dataType = "double", value = thresholdValue, defaultValue = 127.0 }
                    }
                },
                new
                {
                    id = blobId,
                    name = "斑点计数",
                    type = "BlobAnalysis",
                    x = 640,
                    y = 200,
                    isEnabled = true,
                    metadata = new { metricRole = "primary-counter" },
                    inputPorts = new[]
                    {
                        new { id = blobInPortId, name = "Image", dataType = "Image", direction = 0, isRequired = true },
                        new { id = blobSrcPortId, name = "SourceImage", dataType = "Image", direction = 0, isRequired = false }
                    },
                    outputPorts = new[]
                    {
                        new { id = Guid.Parse("aaaaaaaa-0003-0003-0003-000000000003"), name = "Image", dataType = "Image", direction = 1, isRequired = false }
                    },
                    parameters = new[]
                    {
                        new { id = Guid.Parse("cccccccc-0002-0002-0002-000000000002"), name = "MinArea", displayName = "最小面积", dataType = "int", value = 100, defaultValue = 100 }
                    }
                }
            },
            connections = new[]
            {
                new { id = conn1Id, sourceOperatorId = acqId, sourcePortId = acqOutPortId, targetOperatorId = thId, targetPortId = thInPortId },
                new { id = conn2Id, sourceOperatorId = thId, sourcePortId = thOutPortId, targetOperatorId = blobId, targetPortId = blobInPortId },
                new { id = conn3Id, sourceOperatorId = acqId, sourcePortId = acqOutPortId, targetOperatorId = blobId, targetPortId = blobSrcPortId }
            }
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task PatchSingleParameterOnExistingFlow_PreservesDecisionConfigMetadataAndAllOriginalIds()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var operatorFactory = provider.GetRequiredService<IOperatorFactory>();
            var state = new AgentV2SessionState(tempDir);

            var origJson = BuildExistingProjectFlowJson(
                out var flowId,
                out var acqId,
                out var thId,
                out var blobId,
                out var conn1Id,
                out var conn2Id,
                out var conn3Id,
                out var thParamId,
                out var acqOutPortId,
                out var thInPortId,
                thresholdValue: 120);

            var loaded = AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(origJson, operatorFactory, state);
            loaded.Should().BeTrue();
            state.CurrentFlow.Should().NotBeNull();

            var draftBuilder = new AgentV2FlowDraftBuilder(operatorFactory);
            var patchDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"Threshold": 165}""")!;
            var (success, changes, errors, _) = draftBuilder.PatchNodeParameters(state, "th", patchDict);

            success.Should().BeTrue();
            errors.Should().BeEmpty();
            changes.Should().ContainSingle(c => c.ParameterName == "Threshold" && c.OldValue == "120" && c.NewValue == "165");

            var exported = AgentV2FlowDtoMapper.ExportFlowForFrontend(state);
            exported.Should().NotBeNull();

            var exportedJson = JsonNode.Parse(JsonSerializer.Serialize(exported))!.AsObject();
            exportedJson["id"]!.GetValue<string>().Should().Be(flowId.ToString());
            exportedJson["name"]!.GetValue<string>().Should().Be("工程A_零件计数流程");

            // 1. 判定配置原样保留
            var decision = exportedJson["decisionConfiguration"]!.AsObject();
            decision["mode"]!.GetValue<string>().Should().Be("ExplicitRules");
            decision["aggregation"]!.GetValue<string>().Should().Be("AllMustPass");
            var rule = decision["rules"]!.AsArray()[0]!.AsObject();
            rule["id"]!.GetValue<string>().Should().Be("rule_part_count");
            rule["operatorId"]!.GetValue<string>().Should().Be(blobId.ToString());
            rule["targetValue"]!.GetValue<int>().Should().Be(2);

            // 2. 节点 ID、坐标、Metadata、端口 ID、参数 ID 全部原样保留，仅 Threshold.value 改为 165
            var ops = exportedJson["operators"]!.AsArray();
            ops.Should().HaveCount(3);

            var acqNode = ops[0]!.AsObject();
            acqNode["id"]!.GetValue<string>().Should().Be(acqId.ToString());
            acqNode["metadata"]!["stationTag"]!.GetValue<string>().Should().Be("ST-A");
            acqNode["outputPorts"]![0]!["id"]!.GetValue<string>().Should().Be(acqOutPortId.ToString());

            var thNode = ops[1]!.AsObject();
            thNode["id"]!.GetValue<string>().Should().Be(thId.ToString());
            thNode["metadata"]!["owner"]!.GetValue<string>().Should().Be("engineer-a");
            thNode["metadata"]!["lockedLayout"]!.GetValue<bool>().Should().BeTrue();
            thNode["inputPorts"]![0]!["id"]!.GetValue<string>().Should().Be(thInPortId.ToString());
            var thParam = thNode["parameters"]![0]!.AsObject();
            thParam["id"]!.GetValue<string>().Should().Be(thParamId.ToString());
            thParam["value"]!.GetValue<double>().Should().Be(165);

            var blobNode = ops[2]!.AsObject();
            blobNode["id"]!.GetValue<string>().Should().Be(blobId.ToString());
            blobNode["metadata"]!["metricRole"]!.GetValue<string>().Should().Be("primary-counter");
            blobNode["parameters"]![0]!["value"]!.GetValue<int>().Should().Be(100);

            // 3. 连线 ID 全部原样保留
            var conns = exportedJson["connections"]!.AsArray();
            conns.Should().HaveCount(3);
            conns[0]!["id"]!.GetValue<string>().Should().Be(conn1Id.ToString());
            conns[1]!["id"]!.GetValue<string>().Should().Be(conn2Id.ToString());
            conns[2]!["id"]!.GetValue<string>().Should().Be(conn3Id.ToString());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunFlowOnImage_RejectsArbitraryFilePath_AndAcceptsOnlySessionRegisteredImageId()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            await using var scope = provider.CreateAsyncScope();
            var operatorFactory = scope.ServiceProvider.GetRequiredService<IOperatorFactory>();
            var executionEngine = scope.ServiceProvider.GetRequiredService<IFlowExecutionEngine>();

            var externalImagePath = CreateSyntheticPng(tempDir, "unregistered_disk_file.png");
            var sessionImagePath = CreateSyntheticPng(tempDir, "session_selected.png");

            var state = new AgentV2SessionState(Path.Combine(tempDir, "session-artifacts"));
            var origJson = BuildExistingProjectFlowJson(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(origJson, operatorFactory, state).Should().BeTrue();

            var registered = state.RegisterSampleImageFromFile(sessionImagePath);

            var tools = new AgentV2VisionTools(
                operatorFactory,
                new AgentV2FlowDraftBuilder(operatorFactory),
                new AgentV2SandboxRunner(executionEngine),
                state);

            // 1. 传入真实存在但未在本会话注册的本地磁盘路径，必须被拒绝
            var rejectedJson = await tools.RunFlowOnImage(sampleImageId: externalImagePath);
            using (var doc = JsonDocument.Parse(rejectedJson))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                doc.RootElement.GetProperty("error").GetString().Should().Contain("imageId");
            }

            // 2. 传入本会话已注册的 imageId，必须正常执行成功
            var okJson = await tools.RunFlowOnImage(sampleImageId: registered.ImageId);
            using (var doc = JsonDocument.Parse(okJson))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                doc.RootElement.GetProperty("sampleImageId").GetString().Should().Be(registered.ImageId);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SessionManager_SyncsManualCanvasEdits_AndIsolatesProjectSwitch()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var operatorFactory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(
                Options.Create(new AiGenerationOptions()),
                NullLogger<AiConfigStore>.Instance,
                tempDir);
            var manager = new AgentV2SessionManager(scopeFactory, operatorFactory, configStore);

            // 工程 A 初始阈值 120
            var flowA120 = BuildExistingProjectFlowJson(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, thresholdValue: 120);
            var session = manager.CreateSession(flowA120, projectId: "proj-A", canvasFlowHash: "hash-a-120");
            session.State.BoundProjectId.Should().Be("proj-A");
            session.State.CurrentFlow!.Operators.First(o => o.Name == "固定阈值分割")
                .Parameters.First(p => p.Name == "Threshold").GetValue().Should().Be(120.0);

            // 同工程手改画布（阈值手动改成 210，hash 变为 hash-a-210）：借助内部加载检查同步后最新流程
            var flowA210 = BuildExistingProjectFlowJson(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, thresholdValue: 210);
            // 通过配置一个不可达模型或只验证 SessionManager 同步前阶段：此处直接通过公开无模型时先走 CreateSession 与 Switch
            // 为确保真实走到 StreamTurnAsync 的 SynchronizeCanvasAndProject，配置一个临时启用模型并取消令牌以在调用外部网络前立即完成同步
            configStore.Add(new AiModelConfig
            {
                Name = "stub-sync-test",
                Model = "gpt-6.1-sol",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiResponses,
                BaseUrl = "http://127.0.0.1:1/v1",
                ApiKey = "test-placeholder",
                IsEnabled = true,
                IsActive = true
            });

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await foreach (var _ in manager.StreamTurnAsync(
                    session,
                    "读取当前流程",
                    currentCanvasFlow: flowA210,
                    projectId: "proj-A",
                    canvasFlowHash: "hash-a-210",
                    requestAborted: CancellationToken.None))
                {
                    // 连接 127.0.0.1:1 快速失败即可，同步已在调用模型前完成
                }
            }

            session.State.CurrentFlow!.Operators.First(o => o.Name == "固定阈值分割")
                .Parameters.First(p => p.Name == "Threshold").GetValue().Should().Be(210.0);

            // 切换到工程 B（结构不同：仅含 Filtering 算子）
            using var flowBDoc = JsonDocument.Parse("""
                {
                  "id": "99999999-9999-9999-9999-999999999999",
                  "name": "工程B_滤波流程",
                  "operators": [
                    {
                      "id": "88888888-8888-8888-8888-888888888888",
                      "name": "工程B高斯滤波",
                      "type": "Filtering",
                      "x": 160,
                      "y": 160,
                      "isEnabled": true,
                      "inputPorts": [],
                      "outputPorts": [],
                      "parameters": [
                        { "name": "KernelSize", "dataType": "int", "value": 7 }
                      ]
                    }
                  ],
                  "connections": []
                }
                """);

            await foreach (var _ in manager.StreamTurnAsync(
                session,
                "读取当前流程",
                currentCanvasFlow: flowBDoc.RootElement.Clone(),
                projectId: "proj-B",
                canvasFlowHash: "hash-b-1",
                requestAborted: CancellationToken.None))
            {
            }

            session.State.BoundProjectId.Should().Be("proj-B");
            session.State.CurrentFlow!.Name.Should().Be("工程B_滤波流程");
            session.State.CurrentFlow.Operators.Should().ContainSingle(o => o.Name == "工程B高斯滤波");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
