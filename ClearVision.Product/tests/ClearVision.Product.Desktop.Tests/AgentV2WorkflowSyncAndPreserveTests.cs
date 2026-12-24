using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.DependencyInjection;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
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
            var executionService = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();

            var externalImagePath = CreateSyntheticPng(tempDir, "unregistered_disk_file.png");
            var sessionImagePath = CreateSyntheticPng(tempDir, "session_selected.png");

            var state = new AgentV2SessionState(Path.Combine(tempDir, "session-artifacts"));
            var origJson = BuildExistingProjectFlowJson(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(origJson, operatorFactory, state).Should().BeTrue();

            var registered = state.RegisterSampleImageFromFile(sessionImagePath);

            var tools = new AgentV2VisionTools(
                operatorFactory,
                new AgentV2FlowDraftBuilder(operatorFactory),
                new AgentV2SandboxRunner(executionService),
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

    [Fact]
    public async Task ChatStream_WithInvalidExplicitModelId_ShouldReturnErrorImmediatelyWithoutCallingAnyUpstream()
    {
        await using var upstreamA = await LocalFakeAgentUpstream.StartAsync();
        await using var upstreamB = await LocalFakeAgentUpstream.StartAsync();
        await using var host = await VisionAgentV2EndpointTestHost.CreateAsync();

        var modelB = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "model-active-b",
            Name = "Active Upstream B",
            DisplayName = "Active Upstream B",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            WireApi = AiModelConfig.WireApiChatCompletions,
            Model = "gpt-b",
            BaseUrl = $"{upstreamB.BaseUrl}/v1",
            ApiKey = "key-b",
            IsEnabled = true,
            IsActive = true
        });
        host.AiConfigStore.SetActive(modelB.Id).Should().BeTrue();
        host.AiConfigStore.Delete("model_default").Should().BeTrue();

        var modelA = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "model-disabled-a",
            Name = "Disabled Upstream A",
            DisplayName = "停用模型A",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            WireApi = AiModelConfig.WireApiChatCompletions,
            Model = "gpt-a",
            BaseUrl = $"{upstreamA.BaseUrl}/v1",
            ApiKey = "key-a",
            IsEnabled = false
        });

        var modelC = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "model-deleted-c",
            Name = "Deleted Model C",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            Model = "gpt-c",
            BaseUrl = $"{upstreamA.BaseUrl}/v1",
            ApiKey = "key-c",
            IsEnabled = true
        });
        host.AiConfigStore.Delete(modelC.Id).Should().BeTrue();

        var modelD = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "model-anthropic-d",
            Name = "Anthropic Model D",
            DisplayName = "Claude模型D",
            Provider = "Anthropic Claude",
            Protocol = AiModelConfig.ProtocolAnthropic,
            Model = "claude-3-7-sonnet",
            BaseUrl = $"{upstreamA.BaseUrl}/v1",
            ApiKey = "key-d",
            IsEnabled = true
        });

        // 创建会话并上传样本图
        using var createSessionResp = await host.Client.PostAsync("/api/ai-v2/sessions", JsonContent(new { projectId = "proj-sec" }));
        createSessionResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var sessionDoc = JsonDocument.Parse(await createSessionResp.Content.ReadAsStringAsync());
        var sessionId = sessionDoc.RootElement.GetProperty("sessionId").GetString()!;

        var pngPath = CreateSyntheticPng(host.TempDir, "sensitive_sample.png");
        var pngBase64 = Convert.ToBase64String(await File.ReadAllBytesAsync(pngPath));
        using var attachResp = await host.Client.PostAsync(
            $"/api/ai-v2/sessions/{sessionId}/attachments",
            JsonContent(new { fileName = "sensitive_sample.png", dataBase64 = pngBase64 }));
        attachResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var attachDoc = JsonDocument.Parse(await attachResp.Content.ReadAsStringAsync());
        var imageId = attachDoc.RootElement.GetProperty("imageId").GetString()!;

        var invalidCases = new[]
        {
            (ModelId: modelA.Id, ExpectedText: "已停用"),
            (ModelId: modelC.Id, ExpectedText: "不存在或已被删除"),
            (ModelId: modelD.Id, ExpectedText: "不兼容 Agent V2")
        };

        foreach (var (invalidModelId, expectedText) in invalidCases)
        {
            // 首次发送 + 模拟旧轮次重试均必须硬拦截且绝不触碰任何上游
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var streamResp = await host.Client.PostAsync(
                    $"/api/ai-v2/sessions/{sessionId}/chat/stream",
                    JsonContent(new
                    {
                        message = attempt == 0 ? "分析这张产线样本图" : "重试上一轮分析",
                        imageId,
                        modelId = invalidModelId
                    }));

                streamResp.StatusCode.Should().Be(HttpStatusCode.OK);
                var sseBody = await streamResp.Content.ReadAsStringAsync();
                sseBody.Should().Contain("event: error");
                sseBody.Should().NotContain("event: done");
                sseBody.Should().NotContain("event: user_image_attached");
                var errorMessage = ExtractFirstSseEventMessage(sseBody);
                errorMessage.Should().Contain(expectedText);
            }
        }

        // 无显式 modelId 且所有启用模型都不兼容 Agent V2 时，同样直接产出 error 且不触碰任何上游
        var disabledB = host.AiConfigStore.GetById(modelB.Id)!;
        disabledB.IsEnabled = false;
        host.AiConfigStore.Update(modelB.Id, disabledB);

        using (var noCompatibleResp = await host.Client.PostAsync(
            $"/api/ai-v2/sessions/{sessionId}/chat/stream",
            JsonContent(new
            {
                message = "自动选择模型",
                imageId
            })))
        {
            noCompatibleResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var sseBody = await noCompatibleResp.Content.ReadAsStringAsync();
            sseBody.Should().Contain("event: error");
            sseBody.Should().NotContain("event: done");
            ExtractFirstSseEventMessage(sseBody).Should().Contain("OpenAI");
        }

        upstreamA.RequestCount.Should().Be(0);
        upstreamB.RequestCount.Should().Be(0);
    }

    private static string ExtractFirstSseEventMessage(string sseBody)
    {
        var dataLine = sseBody
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("data:", StringComparison.Ordinal));
        dataLine.Should().NotBeNull($"SSE 响应应包含 data 行，实际内容:\n{sseBody}");
        var json = dataLine!["data:".Length..].Trim();
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("message").GetString() ?? string.Empty;
    }

    [Fact]
    public async Task DeleteSessionAttachment_ShouldSyncAvailableAndDefaultSamples_WhilePreservingHistoryPreview()
    {
        await using var host = await VisionAgentV2EndpointTestHost.CreateAsync();

        var existingFlow = BuildExistingProjectFlowJson(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
        using var createResp = await host.Client.PostAsync(
            "/api/ai-v2/sessions",
            JsonContent(new { projectId = "proj-attach", currentFlow = existingFlow }));
        createResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var createDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var sessionId = createDoc.RootElement.GetProperty("sessionId").GetString()!;

        var png1Bytes = await File.ReadAllBytesAsync(CreateSyntheticPng(host.TempDir, "sample_1.png"));
        var png2Bytes = await File.ReadAllBytesAsync(CreateSyntheticPng(host.TempDir, "sample_2.png"));

        using var upload1 = await host.Client.PostAsync(
            $"/api/ai-v2/sessions/{sessionId}/attachments",
            JsonContent(new { fileName = "sample_1.png", dataBase64 = Convert.ToBase64String(png1Bytes) }));
        upload1.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc1 = JsonDocument.Parse(await upload1.Content.ReadAsStringAsync());
        var id1 = doc1.RootElement.GetProperty("imageId").GetString()!;

        using var upload2 = await host.Client.PostAsync(
            $"/api/ai-v2/sessions/{sessionId}/attachments",
            JsonContent(new { fileName = "sample_2.png", dataBase64 = Convert.ToBase64String(png2Bytes) }));
        upload2.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc2 = JsonDocument.Parse(await upload2.Content.ReadAsStringAsync());
        var id2 = doc2.RootElement.GetProperty("imageId").GetString()!;

        var managed = host.SessionManager.GetSession(sessionId, "test-engineer")!;
        managed.State.DefaultSampleImageId.Should().Be(id2);

        // 移除第 2 张样本：默认样本回退到 id1，但历史预览 id2 仍可 200 访问
        using (var del2 = await host.Client.DeleteAsync($"/api/ai-v2/sessions/{sessionId}/attachments/{id2}"))
        {
            var body = await del2.Content.ReadAsStringAsync();
            del2.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var doc = JsonDocument.Parse(body);
            doc.RootElement.GetProperty("removed").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("defaultSampleImageId").GetString().Should().Be(id1);
            doc.RootElement.GetProperty("availableSampleImageIds").EnumerateArray().Select(x => x.GetString())
                .Should().Equal(id1);
        }

        using (var preview2 = await host.Client.GetAsync($"/api/ai-v2/sessions/{sessionId}/images/{id2}"))
        {
            preview2.StatusCode.Should().Be(HttpStatusCode.OK);
            (await preview2.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
        }

        // 移除最后一张样本 id1：默认样本与路径均置 null，RunFlowOnImage(null) 提示重新选图，历史预览 id1 仍 200
        using (var del1 = await host.Client.DeleteAsync($"/api/ai-v2/sessions/{sessionId}/attachments/{id1}"))
        {
            var body = await del1.Content.ReadAsStringAsync();
            del1.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var doc = JsonDocument.Parse(body);
            doc.RootElement.GetProperty("removed").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("defaultSampleImageId").ValueKind.Should().Be(JsonValueKind.Null);
            doc.RootElement.GetProperty("availableSampleImageIds").GetArrayLength().Should().Be(0);
        }

        managed.State.DefaultSampleImageId.Should().BeNull();
        managed.State.DefaultSampleImagePath.Should().BeNull();

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var operatorFactory = scope.ServiceProvider.GetRequiredService<IOperatorFactory>();
            var executionService = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
            var tools = new AgentV2VisionTools(
                operatorFactory,
                new AgentV2FlowDraftBuilder(operatorFactory),
                new AgentV2SandboxRunner(executionService),
                managed.State);

            var noSampleJson = await tools.RunFlowOnImage(sampleImageId: null);
            using var noSampleDoc = JsonDocument.Parse(noSampleJson);
            noSampleDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
            noSampleDoc.RootElement.GetProperty("error").GetString().Should().Contain("尚未选择样本图");

            var removedSampleJson = await tools.RunFlowOnImage(sampleImageId: id1);
            using var removedSampleDoc = JsonDocument.Parse(removedSampleJson);
            removedSampleDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        }

        using (var preview1 = await host.Client.GetAsync($"/api/ai-v2/sessions/{sessionId}/images/{id1}"))
        {
            preview1.StatusCode.Should().Be(HttpStatusCode.OK);
            (await preview1.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
        }

        // 不存在的会话删除附件应返回 404
        using var notFound = await host.Client.DeleteAsync($"/api/ai-v2/sessions/missing-session-id/attachments/{id1}");
        notFound.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BindSampleImageAndMarkAppliedEndpoints_ShouldPersistSampleAndSyncSession()
    {
        await using var host = await VisionAgentV2EndpointTestHost.CreateAsync();
        string? persistedPathToClean = null;
        try
        {
            using var createResp = await host.Client.PostAsync("/api/ai-v2/sessions", JsonContent(new { }));
            createResp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var createDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
            var sessionId = createDoc.RootElement.GetProperty("sessionId").GetString()!;

            var pngBytes = await File.ReadAllBytesAsync(CreateSyntheticPng(host.TempDir, "upload_sample.png"));
            using var uploadResp = await host.Client.PostAsync(
                $"/api/ai-v2/sessions/{sessionId}/attachments",
                JsonContent(new { fileName = "upload_sample.png", dataBase64 = Convert.ToBase64String(pngBytes) }));
            uploadResp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var uploadDoc = JsonDocument.Parse(await uploadResp.Content.ReadAsStringAsync());
            var imageId = uploadDoc.RootElement.GetProperty("imageId").GetString()!;

            using var bindResp = await host.Client.PostAsync(
                $"/api/ai-v2/sessions/{sessionId}/bind-sample-image",
                JsonContent(new { projectId = "proj-created-1", imageId }));
            bindResp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var bindDoc = JsonDocument.Parse(await bindResp.Content.ReadAsStringAsync());
            bindDoc.RootElement.GetProperty("bound").GetBoolean().Should().BeTrue();
            bindDoc.RootElement.GetProperty("source").GetString().Should().Be("persisted_upload");
            var boundPath = bindDoc.RootElement.GetProperty("filePath").GetString()!;
            File.Exists(boundPath).Should().BeTrue();
            persistedPathToClean = boundPath;

            var appliedFlowPayload = new
            {
                id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                name = "应用后同步流程",
                operators = new[]
                {
                    new
                    {
                        id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                        name = "图像采集",
                        type = "ImageAcquisition",
                        parameters = new object[]
                        {
                            new { name = "SourceType", dataType = "enum", value = "File" },
                            new { name = "FilePath", dataType = "file", value = boundPath }
                        }
                    }
                },
                connections = Array.Empty<object>()
            };

            using var appliedResp = await host.Client.PostAsync(
                $"/api/ai-v2/sessions/{sessionId}/applied",
                JsonContent(new { projectId = "proj-created-1", canvasFlowHash = "hash-synced-1", appliedFlow = appliedFlowPayload }));
            appliedResp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var appliedDoc = JsonDocument.Parse(await appliedResp.Content.ReadAsStringAsync());
            appliedDoc.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
            appliedDoc.RootElement.GetProperty("projectId").GetString().Should().Be("proj-created-1");
            appliedDoc.RootElement.GetProperty("hasUnappliedDraft").GetBoolean().Should().BeFalse();
            var syncedManaged = host.SessionManager.GetSession(sessionId, "test-engineer")!;
            syncedManaged.State.LastSyncedCanvasFlowHash.Should().Be("hash-synced-1");
            syncedManaged.State.CurrentFlow!.Operators.First().Parameters.First(p => p.Name == "FilePath").GetValue().Should().Be(boundPath);
        }
        finally
        {
            if (!string.IsNullOrEmpty(persistedPathToClean) && File.Exists(persistedPathToClean))
            {
                File.Delete(persistedPathToClean);
                var parent = Path.GetDirectoryName(persistedPathToClean);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                {
                    Directory.Delete(parent);
                }
            }
        }
    }

    [Fact]
    public async Task MultiImageSandbox_RealImageDiff_ShouldDistinguishTwoDifferentImages_AndRecordNodeSampleBindings()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var executionService = provider.GetRequiredService<IFlowExecutionService>();
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory);
            var tools = new AgentV2VisionTools(factory, builder, new AgentV2SandboxRunner(executionService), state);

            // 生成两张同尺寸但内容不同的真实 PNG（基准图 vs 新增高亮缺陷块的对比图）
            var basePath = CreateSyntheticPng(tempDir, "base.png");
            var comparePath = Path.Combine(tempDir, "compare.png");
            using (var mat = Cv2.ImRead(basePath, ImreadModes.Color))
            {
                Cv2.Rectangle(mat, new OpenCvSharp.Rect(65, 25, 30, 30), new Scalar(0, 0, 255), -1);
                Cv2.ImWrite(comparePath, mat);
            }

            var baseArt = state.RegisterSampleImageFromFile(basePath, "base.png");
            var compareArt = state.RegisterSampleImageFromFile(comparePath, "compare.png");

            var nodesJson = """
                [
                  {"alias":"acq_base","operatorType":"ImageAcquisition","name":"基准图采集"},
                  {"alias":"acq_compare","operatorType":"ImageAcquisition","name":"对比图采集"},
                  {"alias":"diff","operatorType":"ImageDiff","name":"图像差异率分析"}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"acq_base","sourcePort":"Image","targetNode":"diff","targetPort":"BaseImage"},
                  {"sourceNode":"acq_compare","sourcePort":"Image","targetNode":"diff","targetPort":"CompareImage"}
                ]
                """;
            using (var draftDoc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson, "双图真实对比")))
            {
                draftDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            var bindingsJson = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["acq_base"] = baseArt.ImageId,
                ["acq_compare"] = compareArt.ImageId
            });
            using (var runDoc = JsonDocument.Parse(await tools.RunFlowOnImage(nodeImageBindingsJson: bindingsJson)))
            {
                runDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                var diffNode = runDoc.RootElement.GetProperty("nodes").EnumerateArray()
                    .First(n => n.GetProperty("nodeAlias").GetString() == "diff");
                diffNode.GetProperty("isSuccess").GetBoolean().Should().BeTrue();
                diffNode.GetProperty("outputs").GetProperty("DiffRate").GetDouble().Should().BeGreaterThan(0.01);

                var images = runDoc.RootElement.GetProperty("images").EnumerateArray().ToList();
                images.Should().Contain(i => i.GetProperty("nodeAlias").GetString() == "diff" && i.GetProperty("sourceKey").GetString() == "DiffImage");
                images.Should().Contain(i => i.GetProperty("nodeAlias").GetString() == "diff" && i.GetProperty("sourceKey").GetString() == "BaseImage");
                images.Should().Contain(i => i.GetProperty("nodeAlias").GetString() == "diff" && i.GetProperty("sourceKey").GetString() == "CompareImage");
            }

            var nodeBindings = state.GetActiveFlowNodeSampleBindings();
            nodeBindings[state.AliasToNodeId["acq_base"].ToString()].Should().Be(baseArt.ImageId);
            nodeBindings[state.AliasToNodeId["acq_compare"].ToString()].Should().Be(compareArt.ImageId);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static StringContent JsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private sealed class LocalFakeAgentUpstream : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ConcurrentQueue<string> _paths;

        private LocalFakeAgentUpstream(WebApplication app, string baseUrl, ConcurrentQueue<string> paths)
        {
            _app = app;
            BaseUrl = baseUrl;
            _paths = paths;
        }

        public string BaseUrl { get; }

        public int RequestCount => _paths.Count;

        public static async Task<LocalFakeAgentUpstream> StartAsync()
        {
            var paths = new ConcurrentQueue<string>();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel();
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            var app = builder.Build();
            app.Map("/{**catchAll}", async (HttpContext ctx) =>
            {
                paths.Enqueue($"{ctx.Request.Method} {ctx.Request.Path}");
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync("""{"id":"fake","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""");
            });

            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.First();
            return new LocalFakeAgentUpstream(app, address.TrimEnd('/'), paths);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class VisionAgentV2EndpointTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private VisionAgentV2EndpointTestHost(
            WebApplication app,
            AiConfigStore aiConfigStore,
            AgentV2SessionManager sessionManager,
            string tempDir)
        {
            _app = app;
            AiConfigStore = aiConfigStore;
            SessionManager = sessionManager;
            TempDir = tempDir;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public AiConfigStore AiConfigStore { get; }

        public AgentV2SessionManager SessionManager { get; }

        public IServiceProvider Services => _app.Services;

        public string TempDir { get; }

        public static async Task<VisionAgentV2EndpointTestHost> CreateAsync()
        {
            var tempDir = CreateTempDir();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Services.AddVisionRuntimeCoreServices();
            builder.Services.AddSingleton(Substitute.For<IProjectRepository>());

            var aiConfigStore = new AiConfigStore(
                Options.Create(new AiGenerationOptions
                {
                    Provider = "OpenAI Compatible",
                    Model = "gpt-4o-mini",
                    ApiKey = "default-key",
                    BaseUrl = "https://api.openai.com/v1",
                    TimeoutSeconds = 90
                }),
                NullLogger<AiConfigStore>.Instance,
                Path.Combine(tempDir, "ai-config"));
            builder.Services.AddSingleton(aiConfigStore);
            builder.Services.AddSingleton<AgentV2SessionManager>();

            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Items["CurrentUser"] = new ClearVision.Product.Desktop.Middleware.UserSession
                {
                    UserId = "test-engineer",
                    Username = "engineer",
                    Role = "Engineer"
                };
                await next();
            });
            app.MapVisionAgentV2Endpoints();
            await app.StartAsync();

            return new VisionAgentV2EndpointTestHost(
                app,
                aiConfigStore,
                app.Services.GetRequiredService<AgentV2SessionManager>(),
                tempDir);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            if (Directory.Exists(TempDir))
            {
                Directory.Delete(TempDir, recursive: true);
            }
        }
    }
}
