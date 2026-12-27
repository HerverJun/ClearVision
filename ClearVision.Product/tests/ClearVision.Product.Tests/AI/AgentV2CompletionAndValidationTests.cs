using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ClearVision.Product.Tests.AI;

[TestClassification(
    TestDomain.Ai,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "vision-agent")]
public sealed class AgentV2CompletionAndValidationTests
{
    private static ServiceProvider CreateCoreProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<IOperatorFactory, OperatorFactory>();
        services.AddSingleton<FlowLinter>();
        services.AddSingleton<IFlowExecutionService>(_ => Substitute.For<IFlowExecutionService>());
        services.AddSingleton<IOperatorExecutor>(sp =>
            new ImageAcquisitionOperator(
                sp.GetRequiredService<ILogger<ImageAcquisitionOperator>>(),
                Substitute.For<ICameraManager>()));
        services.AddSingleton<IOperatorExecutor>(sp =>
            new ThresholdOperator(sp.GetRequiredService<ILogger<ThresholdOperator>>()));
        services.AddSingleton<IOperatorExecutor>(sp =>
            new BlobDetectionOperator(sp.GetRequiredService<ILogger<BlobDetectionOperator>>()));
        return services.BuildServiceProvider();
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cv-agent-v2-unit", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task SetFlowDraft_ShouldRejectUnknownFieldNames_AndWarnWhenRebuildResetsTunedParams()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var executors = provider.GetServices<IOperatorExecutor>();
            var executionService = provider.GetRequiredService<IFlowExecutionService>();
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory, executors);
            var tools = new AgentV2VisionTools(factory, builder, new AgentV2SandboxRunner(executionService), state);

            // 1. 错误字段名 "params" 必须被硬拒绝，避免参数静默丢失
            var badNodesJson = """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"th","operatorType":"Thresholding","params":{"Threshold":88}}]""";
            var connsJson = """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"th","targetPort":"Image"}]""";
            using (var badDoc = JsonDocument.Parse(tools.SetFlowDraft(badNodesJson, connsJson)))
            {
                badDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                badDoc.RootElement.GetProperty("errors")[0].GetString().Should().Contain("parameters");
            }

            // 2. 正确字段名构建 v1 + 调参 BlobAnalysis.MinArea
            var v1Nodes = """
                [
                  {"alias":"acq","operatorType":"ImageAcquisition"},
                  {"alias":"th","operatorType":"Thresholding","parameters":{"Threshold":95}},
                  {"alias":"blob","operatorType":"BlobAnalysis","parameters":{"MinArea":120}}
                ]
                """;
            var v1Conns = """
                [
                  {"sourceNode":"acq","sourcePort":"Image","targetNode":"th","targetPort":"Image"},
                  {"sourceNode":"th","sourcePort":"Image","targetNode":"blob","targetPort":"Image"}
                ]
                """;
            using (var okDoc = JsonDocument.Parse(tools.SetFlowDraft(v1Nodes, v1Conns)))
            {
                okDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                okDoc.RootElement.GetProperty("draftRevision").GetInt32().Should().Be(1);
            }

            var patchJson = tools.PatchNodeParameters("blob", """{"MinArea": 420}""");
            using (var patchDoc = JsonDocument.Parse(patchJson))
            {
                patchDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                patchDoc.RootElement.GetProperty("changes")[0].GetProperty("draftRevision").GetInt32().Should().Be(1);
            }

            // 3. v2 重建时未携带 blob.MinArea：应显式告警先前调参已被重置回默认值
            var v2Nodes = """
                [
                  {"alias":"acq","operatorType":"ImageAcquisition"},
                  {"alias":"th","operatorType":"Thresholding","parameters":{"Threshold":95}},
                  {"alias":"blob","operatorType":"BlobAnalysis"}
                ]
                """;
            using (var v2Doc = JsonDocument.Parse(tools.SetFlowDraft(v2Nodes, v1Conns)))
            {
                v2Doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                v2Doc.RootElement.GetProperty("draftRevision").GetInt32().Should().Be(2);
                var warnings = v2Doc.RootElement.GetProperty("warnings").EnumerateArray().Select(x => x.GetString()).ToList();
                warnings.Should().Contain(w => w != null && w.Contains("blob.MinArea") && w.Contains("恢复为默认值"));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PatchNodeParameters_ShouldBeAtomic_EnforceNumericBounds_AndReportConstraintWarnings()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var executors = provider.GetServices<IOperatorExecutor>();
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory, executors);

            var build = builder.BuildDraft(
                [
                    new DraftNodeInput("acq", "ImageAcquisition"),
                    new DraftNodeInput("blob", "BlobAnalysis")
                ],
                [new DraftConnectionInput("acq", "Image", "blob", "Image")],
                state);
            build.Success.Should().BeTrue();

            var blobOp = state.CurrentFlow!.Operators.First(o => o.Type == OperatorType.BlobAnalysis);
            var originalMinArea = blobOp.Parameters.First(p => p.Name == "MinArea").GetValue();

            // 1. 同一批包含合法 MinArea=300 与越界 MinCircularity=1.5 (> Max 1.0)：必须原子失败，MinArea 不得被部分写入
            var mixedPatch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"MinArea": 300, "MinCircularity": 1.5}""")!;
            var (ok, changes, errors, _) = builder.PatchNodeParameters(state, "blob", mixedPatch);
            ok.Should().BeFalse();
            changes.Should().BeEmpty();
            errors.Should().Contain(e => e.Contains("MinCircularity") && e.Contains("最大值"));
            blobOp.Parameters.First(p => p.Name == "MinArea").GetValue().Should().Be(originalMinArea);

            // 2. Otsu 模式下显式传 DynamicLocal 专属参数 BgKernelSize：应通过并提示依赖约束未生效告警
            var dynamicOnlyPatch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"SegmentationMode": "Otsu", "BgKernelSize": 71}""")!;
            var (ok2, changes2, errors2, warnings2) = builder.PatchNodeParameters(state, "blob", dynamicOnlyPatch);
            ok2.Should().BeTrue();
            errors2.Should().BeEmpty();
            changes2.Should().NotBeEmpty();
            warnings2.Should().Contain(w => w.Contains("BgKernelSize") && w.Contains("未生效"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GetOperatorSpec_ShouldSupportBatchCommaQuery_AndReturnConstraintMetadata()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var executionService = provider.GetRequiredService<IFlowExecutionService>();
            var state = new AgentV2SessionState(tempDir);
            var tools = new AgentV2VisionTools(factory, new AgentV2FlowDraftBuilder(factory), new AgentV2SandboxRunner(executionService), state);

            using (var single = JsonDocument.Parse(tools.GetOperatorSpec("BlobAnalysis")))
            {
                single.RootElement.GetProperty("found").GetBoolean().Should().BeTrue();
                single.RootElement.GetProperty("operatorType").GetString().Should().Be("BlobAnalysis");
                var bgParam = single.RootElement.GetProperty("parameters").EnumerateArray()
                    .First(p => p.GetProperty("name").GetString() == "BgKernelSize");
                bgParam.TryGetProperty("constraints", out var cProp).Should().BeTrue();
                cProp.ValueKind.Should().Be(JsonValueKind.Array);
                cProp.GetArrayLength().Should().BeGreaterThan(0);
            }

            using (var batch = JsonDocument.Parse(tools.GetOperatorSpec("ImageAcquisition, Thresholding, BlobAnalysis")))
            {
                batch.RootElement.GetProperty("found").GetBoolean().Should().BeTrue();
                batch.RootElement.GetProperty("count").GetInt32().Should().Be(3);
                batch.RootElement.GetProperty("operators").GetArrayLength().Should().Be(3);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ToolImageObservationClient_ShouldNotMutateInputList_PruneOldToolImages_AndInjectClosingNotice()
    {
        var tempDir = CreateTempDir();
        try
        {
            var state = new AgentV2SessionState(tempDir);
            var tracker = new AgentV2TurnExecutionTracker(maxToolIterations: 2);
            var capturedMessages = new List<IList<AiChatMessage>>();
            var inner = new FakeChatClient(msgs =>
            {
                capturedMessages.Add(msgs.ToList());
                return new ChatResponse(new AiChatMessage(ChatRole.Assistant, "done"));
            });

            var client = new ToolImageObservationDelegatingChatClient(inner, state, tracker: tracker);
            var originalList = new List<AiChatMessage>
            {
                new(ChatRole.User, [new TextContent("[用户上传样本原图]"), new DataContent(new byte[] { 1, 2, 3 }, "image/jpeg")]),
                new(ChatRole.User, [new TextContent("以下是刚刚工具在沙盒中执行流程后生成的真实图像 #1"), new DataContent(new byte[] { 4, 5 }, "image/jpeg")]),
                new(ChatRole.User, [new TextContent("以下是刚刚工具在沙盒中执行流程后生成的真实图像 #2"), new DataContent(new byte[] { 6, 7 }, "image/jpeg")]),
                new(ChatRole.User, [new TextContent("以下是刚刚工具在沙盒中执行流程后生成的真实图像 #3"), new DataContent(new byte[] { 8, 9 }, "image/jpeg")])
            };

            // 模拟已执行完 2 轮工具且本次 Tools 被框架剥离
            tracker.BeginModelCall(hasTools: true);
            tracker.CompleteModelCall(emittedFunctionCalls: true, ChatFinishReason.ToolCalls, string.Empty);
            tracker.BeginModelCall(hasTools: true);
            tracker.CompleteModelCall(emittedFunctionCalls: true, ChatFinishReason.ToolCalls, string.Empty);

            await client.GetResponseAsync(originalList, new ChatOptions { Tools = null });

            // 1. 原始输入列表长度与内容均不得被原地修改
            originalList.Should().HaveCount(4);
            originalList[1].Contents.OfType<DataContent>().Should().HaveCount(1);

            // 2. 实际发送给下游的列表：用户原图保留，最早的工具图 #1 被降级为文字占位，#2/#3 保留，且末尾注入收口指令
            tracker.HitToolsStrippedFinalPass.Should().BeTrue();
            var sent = capturedMessages.Single();
            sent[0].Contents.OfType<DataContent>().Should().HaveCount(1);
            sent[1].Contents.OfType<DataContent>().Should().BeEmpty();
            sent[1].Text.Should().Contain("早期试跑结果图已归档");
            sent[2].Contents.OfType<DataContent>().Should().HaveCount(1);
            sent[3].Contents.OfType<DataContent>().Should().HaveCount(1);
            sent[^1].Text.Should().Contain("系统收口指令");

            // 3. 模拟后续非图像工具调用：retained 观察缓存在不修改输入列表的前提下持续保留最近 2 张结果图，更早的自动降级为文字占位
            state.AddRetainedTurnObservation(new AgentV2RetainedVisualObservation(
                new AgentV2ImageArtifact("r1_blob", 1, "blob", Guid.NewGuid(), "Blob", OperatorType.BlobAnalysis, AgentV2ImageRole.RenderedOverlay, "Image", Path.Combine(tempDir, "r1.png"), 100, 100, "run1"),
                "rendered_overlay", [10, 11], 100, 100));
            state.AddRetainedTurnObservation(new AgentV2RetainedVisualObservation(
                new AgentV2ImageArtifact("r2_blob", 2, "blob", Guid.NewGuid(), "Blob", OperatorType.BlobAnalysis, AgentV2ImageRole.RenderedOverlay, "Image", Path.Combine(tempDir, "r2.png"), 100, 100, "run2"),
                "rendered_overlay", [12, 13], 100, 100));
            state.AddRetainedTurnObservation(new AgentV2RetainedVisualObservation(
                new AgentV2ImageArtifact("r3_blob", 3, "blob", Guid.NewGuid(), "Blob", OperatorType.BlobAnalysis, AgentV2ImageRole.RenderedOverlay, "Image", Path.Combine(tempDir, "r3.png"), 100, 100, "run3"),
                "rendered_overlay", [14, 15], 100, 100));

            var plainFollowUp = new List<AiChatMessage> { new(ChatRole.User, "继续检查参数") };
            await client.GetResponseAsync(plainFollowUp, new ChatOptions { Tools = null });
            plainFollowUp.Should().HaveCount(1);
            var followUpSent = capturedMessages.Last();
            var injectedObs = followUpSent[^1];
            injectedObs.Contents.OfType<DataContent>().Should().HaveCount(2);
            injectedObs.Text.Should().Contain("run=#1").And.Contain("早期试跑结果图已归档");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BindSampleImageForApply_ShouldPreferOriginalFile_AndPersistUploadedCopy()
    {
        var tempDir = CreateTempDir();
        string? persistedFileToClean = null;
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);

            var managed = manager.CreateSession(projectId: "proj-bind-test");

            // 1. 带原始本地路径的选图：直接返回原路径
            var origPath = Path.Combine(tempDir, "picked_orig.png");
            var cachePath = Path.Combine(managed.State.ArtifactDirectory, "sample_1.png");
            await File.WriteAllBytesAsync(origPath, [137, 80, 78, 71]);
            await File.WriteAllBytesAsync(cachePath, [137, 80, 78, 71]);
            managed.State.RegisterSampleImage(new AgentV2ImageArtifact(
                "sample_orig", 0, "user", Guid.Empty, "picked_orig.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload",
                cachePath, 100, 100, "orig", OriginalSourcePath: origPath));

            var resOrig = await manager.BindSampleImageForApplyAsync(managed, "proj-bind-test", "sample_orig");
            resOrig.Bound.Should().BeTrue();
            resOrig.Source.Should().Be("original_file");
            resOrig.FilePath.Should().Be(Path.GetFullPath(origPath));

            // 2. 粘贴/拖拽上传图（无 OriginalSourcePath）：持久化拷贝到 App_Data/ProjectSamples
            var uploadCache = Path.Combine(managed.State.ArtifactDirectory, "upload_2.png");
            await File.WriteAllBytesAsync(uploadCache, [137, 80, 78, 71, 1, 2]);
            managed.State.RegisterSampleImage(new AgentV2ImageArtifact(
                "upload_2", 0, "user", Guid.Empty, "clip.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload",
                uploadCache, 100, 100, "upload"));

            var resUpload = await manager.BindSampleImageForApplyAsync(managed, "proj-bind-test", "upload_2");
            resUpload.Bound.Should().BeTrue();
            resUpload.Source.Should().Be("persisted_upload");
            resUpload.FilePath.Should().NotBeNullOrWhiteSpace();
            resUpload.FilePath!.Should().Contain("ProjectSamples");
            File.Exists(resUpload.FilePath).Should().BeTrue();
            persistedFileToClean = resUpload.FilePath;
        }
        finally
        {
            if (!string.IsNullOrEmpty(persistedFileToClean) && File.Exists(persistedFileToClean))
            {
                File.Delete(persistedFileToClean);
                var parentDir = Path.GetDirectoryName(persistedFileToClean);
                if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir) && !Directory.EnumerateFileSystemEntries(parentDir).Any())
                {
                    Directory.Delete(parentDir);
                }
            }
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StreamTurnAsync_ShouldDetectMaxIterations_TriggerSummaryFallback_ForwardReasoningAndExtraBody_AndResetSessionOnModelSwitch()
    {
        var tempDir = CreateTempDir();
        await using var fakeUpstream = FakeOpenAiServer.Start();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);

            var modelA = configStore.Add(new AiModelConfig
            {
                Id = "m-gpt5-a",
                Name = "GPT-5 Test",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-5.2",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                ApiKey = "",
                IsEnabled = true,
                IsActive = true,
                Reasoning = new AiReasoningSettings { Mode = AiReasoningModes.On, Effort = "high" },
                ExtraBody = new Dictionary<string, JsonElement>
                {
                    ["custom_trace_tag"] = JsonDocument.Parse("\"agent-v2-test\"").RootElement.Clone()
                }
            });

            var modelB = configStore.Add(new AiModelConfig
            {
                Id = "m-b",
                Name = "Model B",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-4o-mini",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                ApiKey = "",
                IsEnabled = true
            });

            // 第 1 次调工具 get_operator_spec，第 2 次（达到 maxToolIterations=1 剥离 tools）故意仍输出空/悬空 tool_calls，第 3 次（收口补救）返回完整中文总结
            fakeUpstream.EnqueueSseToolCall("call_1", "GetOperatorSpec", """{"operatorType":"Thresholding"}""");
            fakeUpstream.EnqueueSseToolCall("call_2", "GetOperatorSpec", """{"operatorType":"BlobAnalysis"}""");
            fakeUpstream.EnqueueSseText("【实测结果】已完成收口总结。");

            var managed = manager.CreateSession(projectId: "proj-iter");
            var events = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed,
                "分析算子",
                projectId: "proj-iter",
                modelId: modelA.Id,
                maxToolIterations: 1))
            {
                events.Add(ev);
            }

            // 1. 验证 ExtraBody 与 Reasoning 字段确实透传到上游请求体
            fakeUpstream.CapturedBodies.Should().NotBeEmpty();
            using (var reqDoc = JsonDocument.Parse(fakeUpstream.CapturedBodies[0]))
            {
                reqDoc.RootElement.GetProperty("custom_trace_tag").GetString().Should().Be("agent-v2-test");
                reqDoc.RootElement.GetProperty("reasoning_effort").GetString().Should().Be("high");
            }

            // 2. 验证触顶状态诚实回报 + 自动无工具收口总结生效
            var doneEv = events.Last(e => e.Kind == "done");
            using var doneDoc = JsonDocument.Parse(JsonSerializer.Serialize(doneEv.Data));
            doneDoc.RootElement.GetProperty("completionStatus").GetString().Should().Be(AgentV2CompletionStatus.MaxIterationsReached);
            doneDoc.RootElement.GetProperty("toolIterationsUsed").GetInt32().Should().Be(1);
            doneDoc.RootElement.GetProperty("completionNotice").GetString().Should().Contain("1/1 步");
            doneDoc.RootElement.GetProperty("assistantText").GetString().Should().Contain("已完成收口总结");

            // 2.5 验证同一模型仅刷新测试状态或设为默认模型后重试，不误报「已切换模型」也不重置活跃 AgentSession
            fakeUpstream.EnqueueSseText("同模型恢复回复。");
            var eventsWarm = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed,
                "继续分析",
                projectId: "proj-iter",
                modelId: modelA.Id,
                maxToolIterations: 2))
            {
                eventsWarm.Add(ev);
            }

            eventsWarm.Should().NotContain(e => e.Kind == "canvas_synced" && e.Message.Contains("已切换模型"));
            var sessionBeforeMetadataUpdate = managed.AgentSession;
            sessionBeforeMetadataUpdate.Should().NotBeNull();

            configStore.UpdateTestStatus(modelA.Id, "ok", DateTimeOffset.UtcNow, 42);
            configStore.SetActive(modelA.Id);
            fakeUpstream.EnqueueSseText("同模型重试回复。");
            var eventsSameModel = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed,
                "再次分析",
                projectId: "proj-iter",
                modelId: modelA.Id,
                maxToolIterations: 2))
            {
                eventsSameModel.Add(ev);
            }

            ReferenceEquals(sessionBeforeMetadataUpdate, managed.AgentSession).Should().BeTrue();
            eventsSameModel.Should().NotContain(e => e.Kind == "canvas_synced" && e.Message.Contains("已切换模型"));

            // 3. 验证切换模型会自动重置 AgentSession 并发出同步提示
            var sessionBeforeSwitch = managed.AgentSession;
            fakeUpstream.EnqueueSseText("已切到模型B回复。");
            var events2 = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed,
                "你好",
                projectId: "proj-iter",
                modelId: modelB.Id,
                maxToolIterations: 2))
            {
                events2.Add(ev);
            }

            ReferenceEquals(sessionBeforeSwitch, managed.AgentSession).Should().BeFalse();
            events2.Should().Contain(e => e.Kind == "canvas_synced" && e.Message.Contains("已切换模型"));

            // 4. 验证 MarkFlowApplied 不传 appliedFlow 时失效哈希（避免 CurrentFlow 滞后误判），传 appliedFlow 时同步实际落盘画布（含注入后的 FilePath）
            manager.MarkFlowApplied(managed, "proj-iter", "hash-without-flow");
            managed.State.BoundProjectId.Should().Be("proj-iter");
            managed.State.LastSyncedCanvasFlowHash.Should().BeNull();
            managed.State.HasUnappliedDraft.Should().BeFalse();

            // 模拟先构建草稿 v1，再构建不同草稿 v2，但用户回点应用了注入 FilePath 后的 v1：CurrentFlow 必须同步为 v1
            var draftBuilder = new AgentV2FlowDraftBuilder(factory);
            draftBuilder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition"), new DraftNodeInput("blob", "BlobAnalysis")],
                [new DraftConnectionInput("acq", "Image", "blob", "Image")],
                managed.State,
                "草稿v2").Success.Should().BeTrue();
            using var appliedV1Doc = JsonDocument.Parse("""
                {
                  "id": "11111111-1111-1111-1111-111111111111",
                  "name": "已应用草稿v1",
                  "operators": [
                    {
                      "id": "22222222-2222-2222-2222-222222222222",
                      "name": "图像采集",
                      "type": "ImageAcquisition",
                      "parameters": [
                        { "name": "SourceType", "dataType": "enum", "value": "File" },
                        { "name": "FilePath", "dataType": "file", "value": "C:/App_Data/ProjectSamples/proj-iter/sample.png" }
                      ]
                    }
                  ],
                  "connections": []
                }
                """);
            manager.MarkFlowApplied(managed, "proj-iter", "hash-applied-v1", appliedV1Doc.RootElement.Clone(), expectedTurnSequence: managed.State.TurnSequence)
                .Should().BeTrue();
            managed.State.LastSyncedCanvasFlowHash.Should().Be("hash-applied-v1");
            managed.State.CurrentFlow!.Name.Should().Be("已应用草稿v1");
            managed.State.CurrentFlow.Operators.Should().ContainSingle(o => o.Type == OperatorType.ImageAcquisition);
            managed.State.CurrentFlow.Operators[0].Parameters.First(p => p.Name == "FilePath").GetValue()
                .Should().Be("C:/App_Data/ProjectSamples/proj-iter/sample.png");

            // 5. 并发保护：当 TurnLock 被运行中轮次占用，或 expectedTurnSequence 落后于当前 TurnSequence 时，拒绝覆盖 CurrentFlow
            await managed.TurnLock.WaitAsync();
            try
            {
                (await manager.MarkFlowAppliedAsync(managed, "proj-other", "hash-stale"))
                    .Should().BeFalse();
                managed.State.BoundProjectId.Should().Be("proj-iter");
            }
            finally
            {
                managed.TurnLock.Release();
            }

            managed.State.NextTurnSequence();
            (await manager.MarkFlowAppliedAsync(managed, "proj-stale", "hash-stale-seq", expectedTurnSequence: managed.State.TurnSequence - 1))
                .Should().BeFalse();
            managed.State.BoundProjectId.Should().Be("proj-iter");
            managed.State.CurrentFlow!.Name.Should().Be("已应用草稿v1");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SessionRollbackSnapshot_ShouldRestoreFlowAndHistoryOnCancelOrFailure()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory);

            builder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition"), new DraftNodeInput("th", "Thresholding")],
                [new DraftConnectionInput("acq", "Image", "th", "Image")],
                state).Success.Should().BeTrue();
            state.MarkSandboxRunVerified();

            var snapshot = state.CaptureFlowRollbackSnapshot();

            // 模拟本轮中途修改参数但随后取消
            var patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"Threshold": 55}""")!;
            builder.PatchNodeParameters(state, "th", patch).Success.Should().BeTrue();
            state.ParameterChanges.Should().HaveCount(1);
            state.HasUnverifiedDraftChanges.Should().BeTrue();

            state.RestoreFlowRollbackSnapshot(snapshot);
            state.ParameterChanges.Should().BeEmpty();
            state.HasUnverifiedDraftChanges.Should().BeFalse();
            state.CurrentFlow!.Operators.First(o => o.Type == OperatorType.Thresholding)
                .Parameters.First(p => p.Name == "Threshold").GetValue().Should().Be(127.0);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StreamTurnAsync_ShouldCancelAndReleaseLock_WhenConsumerAbortsEarlyOrDiScopeThrows()
    {
        var tempDir = CreateTempDir();
        await using var fakeUpstream = FakeOpenAiServer.Start();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            var model = configStore.Add(new AiModelConfig
            {
                Id = "m-lock-test",
                Name = "Lock Test",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-4o-mini",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                ApiKey = "",
                IsEnabled = true,
                IsActive = true
            });

            // 场景 1：消费端提前 break 模拟下游序列化/连接异常退出，必须主动取消后台任务并释放 TurnLock，且后续轮次不报“正在运行中”
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var managed = manager.CreateSession(projectId: "proj-lock");
            fakeUpstream.EnqueueDelayedSseText("慢响应内容", delayMs: 8000);
            fakeUpstream.EnqueueSseText("第二轮正常完成");

            using (var abortCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350)))
            {
                try
                {
                    await foreach (var _ in manager.StreamTurnAsync(
                        managed,
                        "第一轮慢请求",
                        projectId: "proj-lock",
                        modelId: model.Id,
                        requestAborted: abortCts.Token))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }

            managed.TurnLock.CurrentCount.Should().Be(1, "消费端退出后必须取消后台任务并释放 TurnLock");

            var secondTurnEvents = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed,
                "第二轮紧接着发",
                projectId: "proj-lock",
                modelId: model.Id))
            {
                secondTurnEvents.Add(ev);
            }

            secondTurnEvents.Should().Contain(e => e.Kind == "done");
            secondTurnEvents.Should().NotContain(e => e.Kind == "error" && e.Message.Contains("正在运行中"));

            // 场景 2：DI Scope 解析阶段直接抛异常时，TurnLock 也必须被 finally 释放且不永久卡死
            var brokenScopeFactory = Substitute.For<IServiceScopeFactory>();
            brokenScopeFactory.CreateScope().Returns(_ => throw new InvalidOperationException("DI boom"));
            var brokenManager = new AgentV2SessionManager(brokenScopeFactory, factory, configStore);
            var brokenSession = brokenManager.CreateSession(projectId: "proj-di-fail");

            var failEvents = new List<AgentV2ProgressEvent>();
            await foreach (var ev in brokenManager.StreamTurnAsync(brokenSession, "触发DI失败", modelId: model.Id))
            {
                failEvents.Add(ev);
            }

            failEvents.Should().Contain(e => e.Kind == "error" && e.Message.Contains("DI boom"));
            brokenSession.TurnLock.CurrentCount.Should().Be(1);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Wave1_ChatClientFactory_ShouldEnforceBaseUrl_AndHonorNoneHeaderKeyAndCustomAuthorizationHeaders()
    {
        var tempDir = CreateTempDir();
        await using var fakeUpstream = FakeOpenAiServer.Start();
        try
        {
            var state = new AgentV2SessionState(tempDir);

            // 1. 私有/托管模型空 BaseUrl 必须拦截，严禁回退公网 api.openai.com 外发 ApiKey
            var blankBaseModel = new AiModelConfig
            {
                Id = "m-blank",
                ProviderId = "prov-fab",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                Model = "qwen-vl",
                BaseUrl = "   ",
                ApiKey = "sk-fab-secret-123456"
            };
            var actBlank = () => AgentV2ChatClientFactory.CreateChatClient(blankBaseModel, state);
            actBlank.Should().Throw<InvalidOperationException>().WithMessage("*BaseUrl*");

            // 2. AuthMode=none 绝不能发送 Authorization: Bearer no-key
            fakeUpstream.EnqueueSseText("ok-none");
            var noneClient = AgentV2ChatClientFactory.CreateChatClient(new AiModelConfig
            {
                Id = "m-none",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                Model = "vllm-local",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                AuthMode = AiModelConfig.AuthModeNone,
                ApiKey = ""
            }, state, enableFunctionInvocation: false);
            await foreach (var _ in noneClient.GetStreamingResponseAsync([new AiChatMessage(ChatRole.User, "hi")])) { }
            fakeUpstream.CapturedHeaders.Last().ContainsKey("Authorization").Should().BeFalse();

            // 3. AuthMode=header_key 仅发自定义头 X-Fab-Key，且绝不双发 Authorization: Bearer
            fakeUpstream.EnqueueSseText("ok-hdr");
            var hdrClient = AgentV2ChatClientFactory.CreateChatClient(new AiModelConfig
            {
                Id = "m-hdr",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                Model = "fab-model",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                AuthMode = AiModelConfig.AuthModeHeaderKey,
                AuthHeaderName = "X-Fab-Key",
                ApiKey = "fab-secret-999"
            }, state, enableFunctionInvocation: false);
            await foreach (var _ in hdrClient.GetStreamingResponseAsync([new AiChatMessage(ChatRole.User, "hi")])) { }
            var hdrReq = fakeUpstream.CapturedHeaders.Last();
            hdrReq.ContainsKey("Authorization").Should().BeFalse();
            hdrReq["X-Fab-Key"].Should().Be("fab-secret-999");

            // 4. ExtraHeaders["Authorization"] 位于 BeforeTransport 生效，且重试时 ExtraQuery 幂等不重复追加
            fakeUpstream.EnqueueHttpStatus(503, """{"error":{"message":"temporary overload"}}""");
            fakeUpstream.EnqueueSseText("ok-extra-auth-retry");
            var customAuthClient = AgentV2ChatClientFactory.CreateChatClient(new AiModelConfig
            {
                Id = "m-extra",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                Model = "fab-model",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                AuthMode = AiModelConfig.AuthModeBearer,
                ApiKey = "ignored-key",
                ExtraHeaders = new Dictionary<string, string> { ["Authorization"] = "Custom fab-jwt-token" },
                ExtraQuery = new Dictionary<string, string> { ["api-version"] = "2025-01-01" }
            }, state, enableFunctionInvocation: false);
            await foreach (var _ in customAuthClient.GetStreamingResponseAsync([new AiChatMessage(ChatRole.User, "hi")])) { }
            fakeUpstream.CapturedHeaders.Last()["Authorization"].Should().Be("Custom fab-jwt-token");
            fakeUpstream.CapturedUrls.Last().Should().EndWith("?api-version=2025-01-01");
            fakeUpstream.CapturedUrls.Last().Split("api-version=").Should().HaveCount(2, "重试时 ExtraQuery 必须幂等，不得重复拼接");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Wave1_HangingToolCalls_ShouldUseIsolatedSummary_AndKeepStrictGatewaySessionHealthy()
    {
        var tempDir = CreateTempDir();
        await using var fakeUpstream = FakeOpenAiServer.Start(strictToolPairing: true);
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            var model = configStore.Add(new AiModelConfig
            {
                Id = "m-strict-gw",
                Name = "Strict GW",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-5.2",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                ApiKey = "",
                IsEnabled = true,
                IsActive = true
            });

            // Turn 1: 第 1 步执行工具，第 2 步触顶且输出未执行悬空 tool_calls，第 3 步独立无毒化收口总结
            fakeUpstream.EnqueueSseToolCall("call_1", "GetOperatorSpec", """{"operatorType":"Thresholding"}""");
            fakeUpstream.EnqueueSseToolCall("call_hanging", "GetOperatorSpec", """{"operatorType":"BlobAnalysis"}""");
            fakeUpstream.EnqueueSseText("【实测结果】已通过独立干净会话完成无毒化收口。");
            // Turn 2: 紧接追问必须通过严格网关校验返回 200，绝不能因悬空 tool_calls 报 400
            fakeUpstream.EnqueueSseText("Turn 2 正常完成，会话未被毒化。");

            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var managed = manager.CreateSession(projectId: "proj-strict");

            var t1Events = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(managed, "第一轮调试", projectId: "proj-strict", modelId: model.Id, maxToolIterations: 1))
            {
                t1Events.Add(ev);
            }

            var t1Done = t1Events.Last(e => e.Kind == "done");
            using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(t1Done.Data)))
            {
                doc.RootElement.GetProperty("assistantText").GetString().Should().Contain("无毒化收口");
                doc.RootElement.GetProperty("completionNotice").GetString().Should().NotContain("400");
            }

            var t2Events = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(managed, "第二轮追问", projectId: "proj-strict", modelId: model.Id, maxToolIterations: 2))
            {
                t2Events.Add(ev);
            }

            t2Events.Should().Contain(e => e.Kind == "done");
            t2Events.Should().NotContain(e => e.Kind == "error");
            fakeUpstream.StrictViolationCount.Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Wave1_SandboxSideEffects_MetadataClone_AppliedFlow_Paths_AndNumericValidation()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory, provider.GetServices<IOperatorExecutor>());

            // 1. CycleCounter 必须标为 StateWrite，OnnxInference 必须归一并标为 FileRead
            var cycleOp = factory.CreateOperator(OperatorType.CycleCounter, "计数", 0, 0);
            ExecutionSideEffectCatalog.GetCapabilities(cycleOp).HasFlag(ExecutionSideEffect.StateWrite).Should().BeTrue();
            var legacyOnnxOp = new Operator(Guid.NewGuid(), "旧推理", OperatorType.OnnxInference, 0, 0);
            ExecutionSideEffectCatalog.GetCapabilities(legacyOnnxOp).HasFlag(ExecutionSideEffect.FileRead).Should().BeTrue();

            // 2. CloneFlow 必须完整保留 Operator.Metadata（回滚快照不再丢失元数据）
            var srcFlow = new OperatorFlow("meta-flow");
            var metaOp = factory.CreateOperator(OperatorType.Thresholding, "二值化", 10, 20);
            metaOp.Metadata = new Dictionary<string, object?> { ["waferLot"] = "LOT-2026A", ["stage"] = 2 };
            srcFlow.AddOperator(metaOp);
            var clonedFlow = ExecutionFlowIdentity.CloneFlow(srcFlow);
            clonedFlow.Operators[0].Metadata.Should().NotBeNull();
            clonedFlow.Operators[0].Metadata!["waferLot"].Should().Be("LOT-2026A");
            clonedFlow.Operators[0].Metadata!["stage"].Should().Be(2);

            // 3. SandboxRunner 必须放行隔离作用域的 CycleCounter / Run 级 VariableWrite，同时继续跳过 Project 级 VariableWrite、空 ForEach 及含 Modbus 子图的 ForEach
            var stubExec = Substitute.For<IFlowExecutionService>();
            stubExec.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            OperatorFlow? executedSandboxFlow = null;
            stubExec.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    executedSandboxFlow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    return Task.FromResult(new FlowDebugExecutionResult { IsSuccess = true, DebugOperatorResults = [] });
                });
            var sandboxFlow = new OperatorFlow("sandbox-side-effects");
            var acqOp = factory.CreateOperator(OperatorType.ImageAcquisition, "采集", 0, 0);
            var runVarWrite = factory.CreateOperator(OperatorType.VariableWrite, "运行变量写", 50, 0);
            runVarWrite.UpdateParameter("Scope", "Run");
            runVarWrite.UpdateParameter("VariableName", "tmp_flag");
            var projectVarWrite = factory.CreateOperator(OperatorType.VariableWrite, "项目变量写", 75, 0);
            projectVarWrite.UpdateParameter("Scope", "Project");
            projectVarWrite.UpdateParameter("VariableName", "prod_counter");
            var emptyForEach = factory.CreateOperator(OperatorType.ForEach, "空循环", 100, 0);
            var nestedForEach = factory.CreateOperator(OperatorType.ForEach, "通信循环", 200, 0);
            var subGraphJson = """{"Name":"Sub","Operators":[{"Id":"33333333-3333-3333-3333-333333333333","Name":"PLC写","Type":"ModbusCommunication","IsEnabled":true,"Parameters":[]}],"Connections":[]}""";
            var subGraphParam = nestedForEach.Parameters.FirstOrDefault(p => string.Equals(p.Name, "SubGraph", StringComparison.OrdinalIgnoreCase));
            if (subGraphParam != null)
            {
                subGraphParam.SetValue(subGraphJson);
            }
            else
            {
                nestedForEach.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "SubGraph", "子流程", "嵌套子图", "json", subGraphJson));
            }
            sandboxFlow.AddOperator(acqOp);
            sandboxFlow.AddOperator(cycleOp);
            sandboxFlow.AddOperator(runVarWrite);
            sandboxFlow.AddOperator(projectVarWrite);
            sandboxFlow.AddOperator(emptyForEach);
            sandboxFlow.AddOperator(nestedForEach);
            var samplePng = Path.Combine(tempDir, "sample.png");
            await File.WriteAllBytesAsync(samplePng, [137, 80, 78, 71]);
            var sandboxRunner = new AgentV2SandboxRunner(stubExec);
            var runRec = await sandboxRunner.RunAsync(state, sandboxFlow, samplePng, enqueueVisualObservation: false);
            runRec.SkippedSideEffectNodes.Should().NotContain(s => s.Contains("CycleCounter"));
            runRec.SkippedSideEffectNodes.Should().Contain(s => s.Contains("ProjectScopeStateWrite"));
            runRec.SkippedSideEffectNodes.Should().Contain(s => s.Contains("EmptyOrInvalidSubGraph"));
            runRec.SkippedSideEffectNodes.Should().Contain(s => s.Contains("ModbusCommunication"));
            executedSandboxFlow!.Operators.First(o => o.Id == cycleOp.Id).IsEnabled.Should().BeTrue();
            executedSandboxFlow.Operators.First(o => o.Id == runVarWrite.Id).IsEnabled.Should().BeTrue();
            executedSandboxFlow.Operators.First(o => o.Id == projectVarWrite.Id).IsEnabled.Should().BeFalse();
            executedSandboxFlow.Operators.First(o => o.Id == emptyForEach.Id).IsEnabled.Should().BeFalse();
            executedSandboxFlow.Operators.First(o => o.Id == nestedForEach.Id).IsEnabled.Should().BeFalse();

            // 4. NaN / Infinity / int 溢出 / int 小数 / UNC FilePath 均必须被硬拒绝而非崩溃或静默篡改
            var buildRes = builder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition"), new DraftNodeInput("blob", "BlobAnalysis")],
                [new DraftConnectionInput("acq", "Image", "blob", "Image")],
                state);
            buildRes.Success.Should().BeTrue();
            var badNaN = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"MinCircularity": "NaN"}""")!;
            builder.PatchNodeParameters(state, "blob", badNaN).Success.Should().BeFalse();
            var badInf = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"MinCircularity": "Infinity"}""")!;
            builder.PatchNodeParameters(state, "blob", badInf).Success.Should().BeFalse();
            var badOverflow = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"MinArea": 1e20}""")!;
            builder.PatchNodeParameters(state, "blob", badOverflow).Success.Should().BeFalse();
            var badFraction = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"MinArea": 123.6}""")!;
            builder.PatchNodeParameters(state, "blob", badFraction).Success.Should().BeFalse();
            var badUnc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"FilePath": "\\\\evil\\share\\a.png"}""")!;
            builder.PatchNodeParameters(state, "acq", badUnc).Success.Should().BeFalse();

            // 5. 本地路径安全：拒绝非图像扩展名与符号链接；DELETE 后不可再绑定
            var managed = manager.CreateSession(projectId: "proj-sec");
            var secretTxt = Path.Combine(tempDir, "secret.json");
            await File.WriteAllTextAsync(secretTxt, "{\"secret\":1}");
            var actNonImg = () => manager.RegisterImageFile(managed, secretTxt);
            actNonImg.Should().Throw<ArgumentException>();

            var symPath = Path.Combine(tempDir, "link.png");
            try
            {
                File.CreateSymbolicLink(symPath, secretTxt);
                var actSym = () => manager.RegisterImageFile(managed, symPath);
                actSym.Should().Throw<ArgumentException>().WithMessage("*符号链接*");
            }
            catch (IOException)
            {
                // Windows 无开发者模式/管理员权限时 CreateSymbolicLink 可能抛权限异常，忽略
            }

            managed.State.RegisterSampleImage(new AgentV2ImageArtifact(
                "upload_del_test", 0, "user", Guid.Empty, "a.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePng, 10, 10, "test"));
            manager.RemoveSampleImage(managed, "upload_del_test").Should().BeTrue();
            var bindAfterDelete = await manager.BindSampleImageForApplyAsync(managed, "proj-sec", "upload_del_test");
            bindAfterDelete.Bound.Should().BeFalse();

            // 6. POST /applied 传畸形 appliedFlow 必须返回 synced=false 且保留原有 CurrentFlow
            builder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition")],
                [],
                managed.State,
                "保留草稿").Success.Should().BeTrue();
            using var badAppliedObj = JsonDocument.Parse("""{"foo":"bar"}""");
            (await manager.MarkFlowAppliedAsync(managed, "proj-sec", "h-bad", badAppliedObj.RootElement.Clone()))
                .Should().BeFalse();
            managed.State.CurrentFlow.Should().NotBeNull();
            managed.State.CurrentFlow!.Operators.Should().HaveCount(1);
            using var badAppliedArr = JsonDocument.Parse("[]");
            (await manager.MarkFlowAppliedAsync(managed, "proj-sec", "h-arr", badAppliedArr.RootElement.Clone()))
                .Should().BeFalse();
            managed.State.CurrentFlow!.Operators.Should().HaveCount(1);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Wave2_SessionIsolation_EmptyCanvasDraftPreservation_ZeroChangeCancel_AndClientTurnIdBinding()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var server = FakeOpenAiServer.Start();
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            configStore.Add(new AiModelConfig
            {
                Id = "m-wave2",
                Name = "Wave2Model",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-test",
                ApiKey = "",
                BaseUrl = $"{server.BaseUrl}/v1",
                IsEnabled = true,
                IsActive = true
            });
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var managed = manager.CreateSession(projectId: "proj-A");
            var samplePng = Path.Combine(tempDir, "wafer-a.png");
            await File.WriteAllBytesAsync(samplePng, [137, 80, 78, 71]);
            managed.State.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_a", 0, "user", Guid.Empty, "wafer-a.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePng, 10, 10, "A"));

            // 1. 空白画布上存在未应用草稿时，后续轮次附带空 currentCanvasFlow 不得清空草稿
            var builder = new AgentV2FlowDraftBuilder(factory, provider.GetServices<IOperatorExecutor>());
            builder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition"), new DraftNodeInput("th", "Thresholding")],
                [new DraftConnectionInput("acq", "Image", "th", "Image")],
                managed.State,
                "未应用草稿").Success.Should().BeTrue();
            managed.State.HasUnappliedDraft.Should().BeTrue();

            using var emptyCanvas = JsonDocument.Parse("""{"operators":[],"connections":[]}""");
            server.EnqueueSseText("草稿已保留");
            await foreach (var _ in manager.StreamTurnAsync(
                managed, "请说明当前草稿", imageId: null, currentCanvasFlow: emptyCanvas.RootElement.Clone(),
                projectId: "proj-A", canvasFlowHash: null, modelId: "m-wave2", clientTurnId: "turn-1"))
            {
            }
            managed.State.CurrentFlow.Should().NotBeNull();
            managed.State.CurrentFlow!.Operators.Should().HaveCount(2);

            // 2. 零改动取消后保留前序对话记忆（下一轮上游请求仍包含历史用户消息）
            server.EnqueueDelayedSseText("慢响应", delayMs: 2500);
            var cancelEvents = new List<AgentV2ProgressEvent>();
            using var turn2Cts = new CancellationTokenSource();
            var cancelTurnTask = Task.Run(async () =>
            {
                await foreach (var ev in manager.StreamTurnAsync(
                    managed, "第二轮取消测试", imageId: null, currentCanvasFlow: emptyCanvas.RootElement.Clone(),
                    projectId: "proj-A", canvasFlowHash: null, modelId: "m-wave2",
                    requestAborted: turn2Cts.Token, clientTurnId: "turn-2"))
                {
                    cancelEvents.Add(ev);
                }
            });
            await Task.Delay(150);
            // 旧 clientTurnId 延迟 /cancel 必须被忽略，不误杀当前轮次
            manager.CancelActiveTurn(managed.State.SessionId, expectedClientTurnId: "turn-1").Should().BeFalse();
            // 匹配当前 clientTurnId 精准取消
            manager.CancelActiveTurn(managed.State.SessionId, expectedClientTurnId: "turn-2").Should().BeTrue();
            await cancelTurnTask;
            cancelEvents.Should().Contain(e => e.Kind == "cancelled");

            server.EnqueueSseText("记忆保留成功");
            await foreach (var _ in manager.StreamTurnAsync(
                managed, "第三轮检验记忆", imageId: null, currentCanvasFlow: emptyCanvas.RootElement.Clone(),
                projectId: "proj-A", canvasFlowHash: null, modelId: "m-wave2", clientTurnId: "turn-3"))
            {
            }
            server.CapturedBodies.Last().Should().Contain("请说明当前草稿");

            // 3. 跨工程切换到 proj-B：切工程前已为 proj-B 上传的新样本图必须保留，同时 proj-A 的旧样本图、调参/试跑与草稿修订号必须清空
            var samplePngB = Path.Combine(tempDir, "wafer-b.png");
            await File.WriteAllBytesAsync(samplePngB, [137, 80, 78, 71]);
            managed.State.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_b", 0, "user", Guid.Empty, "wafer-b.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePngB, 10, 10, "B"),
                projectId: "proj-B",
                hasExplicitProject: true);
            managed.State.ParameterChanges.Add(new AgentV2ParameterChange(1, "th", Guid.NewGuid(), "th", "Threshold", "128", "90", DateTimeOffset.UtcNow, 1));
            server.EnqueueSseText("已切换到 B 工程并使用新样本");
            var switchEvents = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed, "分析 B 工程", imageId: null, currentCanvasFlow: emptyCanvas.RootElement.Clone(),
                projectId: "proj-B", canvasFlowHash: null, modelId: "m-wave2", clientTurnId: "turn-4"))
            {
                switchEvents.Add(ev);
            }
            switchEvents.Should().Contain(e => e.Kind == "done");
            managed.State.BoundProjectId.Should().Be("proj-B");
            managed.State.SessionSampleImages.Keys.Should().Contain("img_b").And.NotContain("img_a");
            managed.State.TryResolveSessionSampleImage("img_b", out var resolvedB, out _).Should().BeTrue();
            resolvedB!.ImageId.Should().Be("img_b");
            managed.State.TryResolveSessionSampleImage("img_a", out _, out _).Should().BeFalse();
            managed.State.DefaultSampleImageId.Should().Be("img_b");
            managed.State.ParameterChanges.Should().BeEmpty();
            managed.State.DraftBuildRevision.Should().Be(0);

            // 3b. 再次切到无新样本的 proj-D，proj-B 的样本图必须被彻底清空
            server.EnqueueSseText("已切换到 D 工程");
            await foreach (var _ in manager.StreamTurnAsync(
                managed, "分析 D 工程", imageId: null, currentCanvasFlow: emptyCanvas.RootElement.Clone(),
                projectId: "proj-D", canvasFlowHash: null, modelId: "m-wave2", clientTurnId: "turn-5"))
            {
            }
            managed.State.BoundProjectId.Should().Be("proj-D");
            managed.State.SessionSampleImages.Should().BeEmpty();

            // 4. 跨工程 /applied 必须清空工程级试跑/调参并重置会话防串料
            managed.State.ParameterChanges.Add(new AgentV2ParameterChange(1, "th", Guid.NewGuid(), "th", "Threshold", "90", "80", DateTimeOffset.UtcNow, 1));
            using var validFlowB = JsonDocument.Parse("""{"operators":[],"connections":[]}""");
            (await manager.MarkFlowAppliedAsync(managed, "proj-C", "hash-c", validFlowB.RootElement.Clone()))
                .Should().BeTrue();
            managed.State.BoundProjectId.Should().Be("proj-C");
            managed.State.ParameterChanges.Should().BeEmpty();
            managed.State.HasUnappliedDraft.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Wave2_DraftBuilderAndTools_ShouldNormalizeAliases_PreserveMetadata_BlockStruct006_AvoidSelfDeprecation_AndReportTruncation()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var executors = provider.GetServices<IOperatorExecutor>();
            var executionService = provider.GetRequiredService<IFlowExecutionService>();
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory, executors);
            var tools = new AgentV2VisionTools(factory, builder, new AgentV2SandboxRunner(executionService), state);

            // 1. SearchOperators category 字段不为空，GetOperatorSpec 超过 8 个显式报告 truncated 与 omittedOperators
            using (var searchDoc = JsonDocument.Parse(tools.SearchOperators("ImageAcquisition")))
            {
                searchDoc.RootElement.GetProperty("operators")[0].GetProperty("category").GetString().Should().NotBeNullOrWhiteSpace();
            }
            var tenOps = "ImageAcquisition,Filtering,Thresholding,BlobAnalysis,Morphology,EdgeDetection,CaliperTool,FindCircle,DeepLearning,BoxNms";
            using (var specDoc = JsonDocument.Parse(tools.GetOperatorSpec(tenOps)))
            {
                specDoc.RootElement.GetProperty("truncated").GetBoolean().Should().BeTrue();
                specDoc.RootElement.GetProperty("omittedOperators").GetArrayLength().Should().Be(2);
            }

            // 2. 旧别名 GaussianBlur 自动归一为 Filtering，且标准 SourceType="File" 无自指弃用误报
            var aliasBuild = builder.BuildDraft(
                [
                    new DraftNodeInput("acq", "ImageAcquisition", Parameters: new Dictionary<string, JsonElement>
                    {
                        ["SourceType"] = JsonDocument.Parse("\"File\"").RootElement.Clone()
                    }),
                    new DraftNodeInput("blur", "GaussianBlur")
                ],
                [new DraftConnectionInput("acq", "Image", "blur", "Image")],
                state);
            aliasBuild.Success.Should().BeTrue();
            var blurId = state.AliasToNodeId["blur"];
            aliasBuild.Flow!.Operators.First(o => o.Id == blurId).Type.Should().Be(OperatorType.Filtering);
            aliasBuild.Warnings.Should().NotContain(w => w.Contains("已弃用，请改用 SourceType", StringComparison.OrdinalIgnoreCase));

            // 3. 重建草稿保留 DecisionConfiguration（且将 SourceOperatorId / SourceOutputPortId 正确重映射到新建节点与端口）及同别名节点 Metadata
            var oldBlurOp = state.CurrentFlow!.Operators.First(o => o.Id == blurId);
            var oldBlurOutPort = oldBlurOp.OutputPorts.First();
            state.CurrentFlow.DecisionConfiguration = new ClearVision.Product.Core.Decisions.DecisionConfiguration
            {
                FinalDecisionBinding = new ClearVision.Product.Core.Decisions.FinalDecisionBinding
                {
                    SourceOperatorId = oldBlurOp.Id,
                    SourceOutputPortId = oldBlurOutPort.Id,
                    SourceOutputName = oldBlurOutPort.Name
                }
            };
            oldBlurOp.Metadata = new Dictionary<string, object?> { ["dieZone"] = "edge-ring" };
            var rebuild = builder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition"), new DraftNodeInput("blur", "Filtering")],
                [new DraftConnectionInput("acq", "Image", "blur", "Image")],
                state);
            rebuild.Success.Should().BeTrue();
            var rebuiltBlurId = state.AliasToNodeId["blur"];
            var rebuiltBlurOp = rebuild.Flow!.Operators.First(o => o.Id == rebuiltBlurId);
            rebuiltBlurId.Should().NotBe(oldBlurOp.Id);
            rebuild.Flow.DecisionConfiguration.Should().NotBeNull();
            rebuild.Flow.DecisionConfiguration!.FinalDecisionBinding.Should().NotBeNull();
            rebuild.Flow.DecisionConfiguration.FinalDecisionBinding!.SourceOperatorId.Should().Be(rebuiltBlurOp.Id);
            rebuild.Flow.DecisionConfiguration.FinalDecisionBinding.SourceOutputPortId.Should().Be(rebuiltBlurOp.OutputPorts.First(p => p.Name == oldBlurOutPort.Name).Id);
            rebuild.Flow.DecisionConfiguration.FinalDecisionBinding.SourceOutputName.Should().Be(oldBlurOutPort.Name);
            rebuiltBlurOp.Metadata.Should().ContainKey("dieZone");

            // 3b. 重建时若删除了最终判定源节点，必须清除失效绑定并发出显式告警，避免导出悬空 ID
            var rebuildWithoutBlur = builder.BuildDraft(
                [new DraftNodeInput("acq", "ImageAcquisition")],
                [],
                state);
            rebuildWithoutBlur.Success.Should().BeTrue();
            rebuildWithoutBlur.Flow!.DecisionConfiguration.Should().NotBeNull();
            rebuildWithoutBlur.Flow.DecisionConfiguration!.FinalDecisionBinding.Should().BeNull();
            rebuildWithoutBlur.Warnings.Should().Contain(w => w.Contains("已清除失效绑定"));

            // 4. PatchNodeParameters 修改导致已连线输出不可用（STRUCT_006）必须原子阻断且不污染原参数
            var dlState = new AgentV2SessionState(tempDir);
            var dlBuild = builder.BuildDraft(
                [
                    new DraftNodeInput("acq", "ImageAcquisition"),
                    new DraftNodeInput("dl", "DeepLearning", Parameters: new Dictionary<string, JsonElement>
                    {
                        ["TaskType"] = JsonDocument.Parse("\"ObjectDetection\"").RootElement.Clone()
                    }),
                    new DraftNodeInput("nms", "BoxNms")
                ],
                [
                    new DraftConnectionInput("acq", "Image", "dl", "Image"),
                    new DraftConnectionInput("dl", "DetectionList", "nms", "Detections")
                ],
                dlState);
            dlBuild.Success.Should().BeTrue();
            var badPatch = builder.PatchNodeParameters(
                dlState,
                "dl",
                new Dictionary<string, JsonElement>
                {
                    ["TaskType"] = JsonDocument.Parse("\"ImageClassification\"").RootElement.Clone()
                });
            badPatch.Success.Should().BeFalse();
            badPatch.Errors.Should().Contain(e => e.Contains("STRUCT_006", StringComparison.OrdinalIgnoreCase));
            var dlId = dlState.AliasToNodeId["dl"];
            var dlOp = dlState.CurrentFlow!.Operators.First(o => o.Id == dlId);
            dlOp.Parameters.First(p => p.Name == "TaskType").GetValue()?.ToString().Should().Be("ObjectDetection");

            // 5. DTO 映射兼容数字枚举 type 与重复节点 ID 去重
            var dupId = Guid.NewGuid();
            using var canvasJson = JsonDocument.Parse($$"""
            {
              "name": "legacy-canvas",
              "operators": [
                { "id": "{{dupId}}", "name": "n1", "type": {{(int)OperatorType.ImageAcquisition}}, "parameters": [] },
                { "id": "{{dupId}}", "name": "n2", "type": {{(int)OperatorType.Thresholding}}, "parameters": [] }
              ],
              "connections": []
            }
            """);
            var dtoState = new AgentV2SessionState(tempDir);
            AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(canvasJson.RootElement, factory, dtoState).Should().BeTrue();
            dtoState.CurrentFlow!.Operators.Should().HaveCount(2);
            dtoState.CurrentFlow.Operators.Select(o => o.Id).Distinct().Should().HaveCount(2);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Wave2_ChatClientFactory_ShouldProtectCoreBodyFields_AndAvoidThinkingOnDeepSeekResponsesApi()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var server = FakeOpenAiServer.Start();
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            configStore.Add(new AiModelConfig
            {
                Id = "m-guard",
                Name = "GuardModel",
                Provider = "DeepSeek",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiResponses,
                Model = "deepseek-chat",
                ApiKey = "",
                BaseUrl = $"{server.BaseUrl}/v1",
                IsEnabled = true,
                Reasoning = new AiReasoningSettings { Mode = AiReasoningModes.On },
                ExtraBody = new Dictionary<string, JsonElement>
                {
                    ["model"] = JsonDocument.Parse("\"hijacked-model\"").RootElement.Clone(),
                    ["stream"] = JsonDocument.Parse("false").RootElement.Clone(),
                    ["messages"] = JsonDocument.Parse("[]").RootElement.Clone(),
                    ["tools"] = JsonDocument.Parse("[]").RootElement.Clone(),
                    ["custom_trace"] = JsonDocument.Parse("\"semicon-fab-1\"").RootElement.Clone()
                },
                IsActive = true
            });
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var managed = manager.CreateSession(projectId: null);

            server.EnqueueSseText("ok");
            await foreach (var _ in manager.StreamTurnAsync(managed, "检查协议保护", modelId: "m-guard"))
            {
            }

            server.CapturedBodies.Should().NotBeEmpty();
            using var bodyDoc = JsonDocument.Parse(server.CapturedBodies[0]);
            var root = bodyDoc.RootElement;
            root.GetProperty("model").GetString().Should().Be("deepseek-chat");
            root.GetProperty("stream").GetBoolean().Should().BeTrue();
            root.GetProperty("custom_trace").GetString().Should().Be("semicon-fab-1");
            root.TryGetProperty("thinking", out _).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeChatClient : IChatClient
    {
        private readonly Func<IEnumerable<AiChatMessage>, ChatResponse> _handler;

        public FakeChatClient(Func<IEnumerable<AiChatMessage>, ChatResponse> handler) => _handler = handler;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<AiChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(_handler(messages));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<AiChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var resp = _handler(messages);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, resp.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class FakeOpenAiServer : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private readonly ConcurrentQueue<(int StatusCode, string ContentType, string Payload, int DelayMs)> _responses = new();
        private readonly bool _strictToolPairing;
        public List<string> CapturedBodies { get; } = new();
        public List<Dictionary<string, string>> CapturedHeaders { get; } = new();
        public List<string> CapturedUrls { get; } = new();
        public int StrictViolationCount { get; private set; }
        public string BaseUrl { get; }

        private FakeOpenAiServer(HttpListener listener, string baseUrl, bool strictToolPairing)
        {
            _listener = listener;
            BaseUrl = baseUrl;
            _strictToolPairing = strictToolPairing;
            _loopTask = Task.Run(ListenLoopAsync);
        }

        public static FakeOpenAiServer Start(bool strictToolPairing = false)
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var prefix = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();
            return new FakeOpenAiServer(listener, prefix.TrimEnd('/'), strictToolPairing);
        }

        public void EnqueueSseToolCall(string callId, string functionName, string argumentsJson)
        {
            var chunk1 = JsonSerializer.Serialize(new
            {
                id = "chatcmpl-test",
                @object = "chat.completion.chunk",
                created = 1700000000,
                model = "gpt-test",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new
                        {
                            role = "assistant",
                            tool_calls = new[]
                            {
                                new
                                {
                                    index = 0,
                                    id = callId,
                                    type = "function",
                                    function = new { name = functionName, arguments = argumentsJson }
                                }
                            }
                        },
                        finish_reason = (string?)null
                    }
                }
            });
            var chunk2 = JsonSerializer.Serialize(new
            {
                id = "chatcmpl-test",
                @object = "chat.completion.chunk",
                created = 1700000000,
                model = "gpt-test",
                choices = new[] { new { index = 0, delta = new { }, finish_reason = "tool_calls" } }
            });
            _responses.Enqueue((200, "text/event-stream; charset=utf-8", $"data: {chunk1}\n\ndata: {chunk2}\n\ndata: [DONE]\n\n", 0));
        }

        public void EnqueueHttpStatus(int statusCode, string jsonBody)
            => _responses.Enqueue((statusCode, "application/json", jsonBody, 0));

        public void EnqueueSseText(string text) => EnqueueDelayedSseText(text, 0);

        public void EnqueueDelayedSseText(string text, int delayMs)
        {
            var chunk1 = JsonSerializer.Serialize(new
            {
                id = "chatcmpl-test",
                @object = "chat.completion.chunk",
                created = 1700000000,
                model = "gpt-test",
                choices = new[] { new { index = 0, delta = new { role = "assistant", content = text }, finish_reason = (string?)null } }
            });
            var chunk2 = JsonSerializer.Serialize(new
            {
                id = "chatcmpl-test",
                @object = "chat.completion.chunk",
                created = 1700000000,
                model = "gpt-test",
                choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } }
            });
            _responses.Enqueue((200, "text/event-stream; charset=utf-8", $"data: {chunk1}\n\ndata: {chunk2}\n\ndata: [DONE]\n\n", delayMs));
        }

        private async Task ListenLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                        var body = await reader.ReadToEndAsync();
                        var headerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string? key in ctx.Request.Headers.AllKeys)
                        {
                            if (!string.IsNullOrEmpty(key))
                                headerMap[key] = ctx.Request.Headers[key] ?? string.Empty;
                        }
                        lock (CapturedBodies)
                        {
                            CapturedBodies.Add(body);
                            CapturedHeaders.Add(headerMap);
                            CapturedUrls.Add(ctx.Request.RawUrl ?? string.Empty);
                        }

                        if (_strictToolPairing && HasUnpairedToolCalls(body))
                        {
                            StrictViolationCount++;
                            var errBytes = Encoding.UTF8.GetBytes("""{"error":{"message":"An assistant message with 'tool_calls' must be followed by tool messages responding to each 'tool_call_id'."}}""");
                            ctx.Response.StatusCode = 400;
                            ctx.Response.ContentType = "application/json";
                            await ctx.Response.OutputStream.WriteAsync(errBytes, _cts.Token);
                            ctx.Response.Close();
                            return;
                        }

                        var (statusCode, contentType, payload, delayMs) = _responses.TryDequeue(out var next)
                            ? next
                            : (200, "text/event-stream; charset=utf-8", "data: {\"id\":\"chatcmpl-fallback\",\"object\":\"chat.completion.chunk\",\"created\":1700000000,\"model\":\"gpt-test\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n", 0);
                        if (delayMs > 0)
                        {
                            await Task.Delay(delayMs, _cts.Token);
                        }

                        var bytes = Encoding.UTF8.GetBytes(payload);
                        ctx.Response.StatusCode = statusCode;
                        ctx.Response.ContentType = contentType;
                        await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token);
                        ctx.Response.Close();
                    }
                    catch
                    {
                        try { ctx.Response.Abort(); } catch { }
                    }
                });
            }
        }

        private static bool HasUnpairedToolCalls(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("messages", out var msgs) || msgs.ValueKind != JsonValueKind.Array)
                    return false;
                var pending = new HashSet<string>(StringComparer.Ordinal);
                foreach (var msg in msgs.EnumerateArray())
                {
                    var role = msg.TryGetProperty("role", out var r) ? r.GetString() : null;
                    if (pending.Count > 0)
                    {
                        if (role == "tool" && msg.TryGetProperty("tool_call_id", out var tcid) && tcid.GetString() is { } id)
                        {
                            pending.Remove(id);
                            continue;
                        }
                        return true;
                    }
                    if (role == "assistant" && msg.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in calls.EnumerateArray())
                        {
                            if (c.TryGetProperty("id", out var cid) && cid.GetString() is { } callId)
                                pending.Add(callId);
                        }
                    }
                }
                return pending.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            try { await _loopTask; } catch { }
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task ReasoningDeltaAndStructuredToolMetadata_ShouldEmitCleanlyWithoutLeakingProtectedData()
    {
        // 1. 仅转发 TextReasoningContent.Text，跳过空文本与 ProtectedData-only 块
        var emitted = new List<AgentV2ProgressEvent>();
        var contents = new List<AIContent>
        {
            new TextReasoningContent("先观察样本图孔洞分布，决定采用局部动态阈值"),
            new TextReasoningContent(string.Empty) { ProtectedData = "opaque-provider-signature" },
            new TextContent("正文文本不走 reasoning_delta")
        };

        AgentV2SessionManager.EmitReasoningDeltas(contents, emitted.Add);
        emitted.Should().ContainSingle();
        emitted[0].Kind.Should().Be("reasoning_delta");
        emitted[0].Message.Should().Be("先观察样本图孔洞分布，决定采用局部动态阈值");

        // 2. 工具调用在保留原始 Message 兼容性的同时，附带结构化 tool/label/detail 元数据
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();
            var executionService = provider.GetRequiredService<IFlowExecutionService>();
            var state = new AgentV2SessionState(tempDir);
            var toolEvents = new List<AgentV2ProgressEvent>();
            var tools = new AgentV2VisionTools(
                factory,
                new AgentV2FlowDraftBuilder(factory),
                new AgentV2SandboxRunner(executionService),
                state,
                toolEvents.Add);

            tools.SearchOperators("Blob");
            tools.GetOperatorSpec("BlobAnalysis");

            toolEvents.Should().HaveCount(2);
            toolEvents[0].Kind.Should().Be("tool_call");
            toolEvents[0].Message.Should().Contain("search_operators");
            using (var meta0 = JsonDocument.Parse(JsonSerializer.Serialize(toolEvents[0].Data)))
            {
                meta0.RootElement.GetProperty("tool").GetString().Should().Be("SearchOperators");
                meta0.RootElement.GetProperty("label").GetString().Should().Contain("检索");
                meta0.RootElement.GetProperty("detail").GetString().Should().Contain("Blob");
            }

            using (var meta1 = JsonDocument.Parse(JsonSerializer.Serialize(toolEvents[1].Data)))
            {
                meta1.RootElement.GetProperty("tool").GetString().Should().Be("GetOperatorSpec");
                meta1.RootElement.GetProperty("detail").GetString().Should().Be("BlobAnalysis");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task MultiImageSandbox_ShouldSupportPerNodeInputs_BlockUnboundMultiAcq_AllowOnlineTemplateMatch_AndEnforceTurnLimit()
    {
        var tempDir = CreateTempDir();
        try
        {
            await using var provider = CreateCoreProvider();
            var factory = provider.GetRequiredService<IOperatorFactory>();

            // 1. 支持在线 Template 端口的匹配算子：TemplatePath 为空时无 FileRead，非空时标为 FileRead
            var templateMatchTypes = new[]
            {
                OperatorType.ShapeMatching,
                OperatorType.AkazeFeatureMatch,
                OperatorType.OrbFeatureMatch,
                OperatorType.GradientShapeMatch,
                OperatorType.PyramidShapeMatch,
                OperatorType.PlanarMatching,
                OperatorType.LocalDeformableMatching
            };
            foreach (var matchType in templateMatchTypes)
            {
                var onlineOp = factory.CreateOperator(matchType, $"online_{matchType}", 0, 0);
                ExecutionSideEffectCatalog.GetCapabilities(onlineOp).HasFlag(ExecutionSideEffect.FileRead).Should().BeFalse(
                    $"{matchType} 未配置 TemplatePath 时通过在线 Template 端口不应触发 FileRead");

                onlineOp.UpdateParameter("TemplatePath", @"C:\templates\golden.png");
                var offlineCaps = ExecutionSideEffectCatalog.GetCapabilities(onlineOp);
                offlineCaps.HasFlag(ExecutionSideEffect.FileRead).Should().BeTrue(
                    $"{matchType} 配置 TemplatePath 时必须标为 FileRead");
                ExecutionSideEffectCatalog.GetCapabilityParameterName(onlineOp, ExecutionSideEffect.FileRead)
                    .Should().Be("TemplatePath");
            }

            // 2. 真实 FlowExecutionService + GovernedFlowExecutionService 端到端验证双 ImageAcquisition 独立样本输入（纯托管零 OpenCV 依赖）
            using var rawEngine = new FlowExecutionService(
                [new StubManagedAcquisitionExecutor(), new StubManagedImageDiffExecutor()],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);
            var state = new AgentV2SessionState(tempDir);
            var builder = new AgentV2FlowDraftBuilder(factory);
            var tools = new AgentV2VisionTools(factory, builder, new AgentV2SandboxRunner(governedExec), state);

            var basePath = Path.Combine(tempDir, "base.png");
            var comparePath = Path.Combine(tempDir, "compare.png");
            await File.WriteAllBytesAsync(basePath, Encoding.UTF8.GetBytes("BASE_IMG"));
            await File.WriteAllBytesAsync(comparePath, Encoding.UTF8.GetBytes("COMP_IMG"));
            state.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_base", 0, "user", Guid.Empty, "base.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", basePath, 64, 64, "base"));
            state.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_compare", 0, "user", Guid.Empty, "compare.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", comparePath, 64, 64, "compare"));

            var dualNodes = """
                [
                  {"alias":"acq_base","operatorType":"ImageAcquisition","name":"基准图采集"},
                  {"alias":"acq_compare","operatorType":"ImageAcquisition","name":"对比图采集"},
                  {"alias":"diff","operatorType":"ImageDiff","name":"差异对比"}
                ]
                """;
            var dualConns = """
                [
                  {"sourceNode":"acq_base","sourcePort":"Image","targetNode":"diff","targetPort":"BaseImage"},
                  {"sourceNode":"acq_compare","sourcePort":"Image","targetNode":"diff","targetPort":"CompareImage"}
                ]
                """;
            using (var draftDoc = JsonDocument.Parse(tools.SetFlowDraft(dualNodes, dualConns, "双图对比")))
            {
                draftDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            // 2a. 未传 nodeImageBindingsJson 时必须阻断，防止两个采集节点静默拿到同一张图
            using (var missingBindDoc = JsonDocument.Parse(await tools.RunFlowOnImage()))
            {
                missingBindDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                missingBindDoc.RootElement.GetProperty("error").GetString()
                    .Should().Contain("acq_base").And.Contain("acq_compare").And.Contain("nodeImageBindingsJson");
            }

            // 2b. 只绑了一个采集节点时也必须阻断并指明缺失节点
            using (var partialBindDoc = JsonDocument.Parse(await tools.RunFlowOnImage(
                nodeImageBindingsJson: """{"acq_base":"img_base"}""")))
            {
                partialBindDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                partialBindDoc.RootElement.GetProperty("error").GetString().Should().Contain("acq_compare");
            }

            // 2c. 绑定两张不同图：通过真实 GovernedFlowExecutionService + SandboxDraft，两个采集节点收到各自独立字节，DiffRate=1.0
            using (var diffDoc = JsonDocument.Parse(await tools.RunFlowOnImage(
                nodeImageBindingsJson: """{"acq_base":"img_base","acq_compare":"img_compare"}""")))
            {
                diffDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                var diffNode = diffDoc.RootElement.GetProperty("nodes").EnumerateArray()
                    .First(n => n.GetProperty("nodeAlias").GetString() == "diff");
                diffNode.GetProperty("outputs").GetProperty("DiffRate").GetDouble().Should().Be(1.0);
                diffNode.GetProperty("outputs").GetProperty("BaseTag").GetString().Should().Be("BASE_IMG");
                diffNode.GetProperty("outputs").GetProperty("CompareTag").GetString().Should().Be("COMP_IMG");
            }

            var activeBindings = state.GetActiveFlowNodeSampleBindings();
            activeBindings[state.AliasToNodeId["acq_base"].ToString()].Should().Be("img_base");
            activeBindings[state.AliasToNodeId["acq_compare"].ToString()].Should().Be("img_compare");

            // 2d. 绑定同一张图：DiffRate=0.0
            using (var sameDoc = JsonDocument.Parse(await tools.RunFlowOnImage(
                nodeImageBindingsJson: """{"acq_base":"img_base","acq_compare":"img_base"}""")))
            {
                sameDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                var diffNode = sameDoc.RootElement.GetProperty("nodes").EnumerateArray()
                    .First(n => n.GetProperty("nodeAlias").GetString() == "diff");
                diffNode.GetProperty("outputs").GetProperty("DiffRate").GetDouble().Should().Be(0.0);
            }

            // 3. 在线 Template 端口的 ShapeMatching 在沙盒内不被误禁，且残留 TemplatePath 被净化为空串
            var stubExec = Substitute.For<IFlowExecutionService>();
            stubExec.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            OperatorFlow? capturedMatchFlow = null;
            stubExec.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    capturedMatchFlow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    return Task.FromResult(new FlowDebugExecutionResult { IsSuccess = true, DebugOperatorResults = [] });
                });

            var matchState = new AgentV2SessionState(tempDir);
            matchState.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_scene", 0, "user", Guid.Empty, "scene.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", basePath, 64, 64, "scene"));
            matchState.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_tpl", 0, "user", Guid.Empty, "tpl.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", comparePath, 64, 64, "tpl"));
            var matchTools = new AgentV2VisionTools(factory, builder, new AgentV2SandboxRunner(stubExec), matchState);

            var matchNodes = """
                [
                  {"alias":"acq_scene","operatorType":"ImageAcquisition"},
                  {"alias":"acq_tpl","operatorType":"ImageAcquisition"},
                  {"alias":"match","operatorType":"ShapeMatching","parameters":{"TemplatePath":"C:\\stale\\old.png"}}
                ]
                """;
            var matchConns = """
                [
                  {"sourceNode":"acq_scene","sourcePort":"Image","targetNode":"match","targetPort":"Image"},
                  {"sourceNode":"acq_tpl","sourcePort":"Image","targetNode":"match","targetPort":"Template"}
                ]
                """;
            using (var mDraft = JsonDocument.Parse(matchTools.SetFlowDraft(matchNodes, matchConns)))
            {
                mDraft.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            // 禁止直接绑定非采集算子端口（如 match.Template），防止沙盒跑通后应用到工程丢失持久化输入
            using (var directPortBind = JsonDocument.Parse(await matchTools.RunFlowOnImage(
                nodeImageBindingsJson: """{"acq_scene":"img_scene","match.Template":"img_tpl"}""")))
            {
                directPortBind.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                directPortBind.RootElement.GetProperty("error").GetString().Should().Contain("ImageAcquisition");
            }

            using (var mRun = JsonDocument.Parse(await matchTools.RunFlowOnImage(
                nodeImageBindingsJson: """{"acq_scene":"img_scene","acq_tpl":"img_tpl"}""")))
            {
                mRun.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                mRun.RootElement.GetProperty("skippedSideEffectNodes").GetArrayLength().Should().Be(0);
            }

            var executedMatchOp = capturedMatchFlow!.Operators.First(o => o.Type == OperatorType.ShapeMatching);
            executedMatchOp.IsEnabled.Should().BeTrue();
            executedMatchOp.Parameters.First(p => p.Name == "TemplatePath").GetValue()?.ToString().Should().BeEmpty();

            // 4. StreamTurnAsync 多图上限校验（超过 MaxTurnSampleImages 返回清晰错误）
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            configStore.Add(new AiModelConfig
            {
                Id = "m-limit",
                Name = "LimitModel",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-4o",
                BaseUrl = "http://127.0.0.1:1/v1",
                IsEnabled = true,
                IsActive = true
            });
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var managed = manager.CreateSession(projectId: "proj-multi");
            var tooManyIds = Enumerable.Range(1, AgentV2SessionManager.MaxTurnSampleImages + 1).Select(i => $"img_{i}").ToList();
            var limitEvents = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(managed, "对比多图", modelId: "m-limit", imageIds: tooManyIds))
            {
                limitEvents.Add(ev);
            }
            limitEvents.Should().ContainSingle(e => e.Kind == "error" && e.Message.Contains("最多同时附带"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ContinueTurnAfterUnverifiedDraft_ShouldIsolateSummaryFallback_InjectVerificationAndResetContext_AndExposeVerificationFlags()
    {
        var tempDir = CreateTempDir();
        await using var fakeUpstream = FakeOpenAiServer.Start();
        try
        {
            var stubExec = Substitute.For<IFlowExecutionService>();
            stubExec.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            stubExec.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var flow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    var breakAt = call.Arg<DebugOptions>().BreakAtOperatorId;
                    var nodeResults = new List<OperatorDebugResult>();
                    foreach (var op in flow.GetExecutionOrder())
                    {
                        nodeResults.Add(new OperatorDebugResult
                        {
                            OperatorId = op.Id,
                            OperatorName = op.Name,
                            IsSuccess = true,
                            ExecutionTimeMs = 5,
                            OutputSnapshot = new Dictionary<string, object> { ["BlobCount"] = 3 }
                        });
                        if (breakAt.HasValue && op.Id == breakAt.Value)
                        {
                            break;
                        }
                    }
                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        ExecutionTimeMs = 10,
                        DebugOperatorResults = nodeResults,
                        OperatorResults = nodeResults.Cast<OperatorExecutionResult>().ToList()
                    });
                });

            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IOperatorFactory, OperatorFactory>();
            services.AddSingleton<FlowLinter>();
            services.AddSingleton(stubExec);
            await using var provider = services.BuildServiceProvider();

            var factory = provider.GetRequiredService<IOperatorFactory>();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            var configStore = new AiConfigStore(Options.Create(new AiGenerationOptions()), NullLogger<AiConfigStore>.Instance, tempDir);
            var model = configStore.Add(new AiModelConfig
            {
                Id = "m-continue-verify",
                Name = "Continue Verify",
                Provider = "OpenAI Compatible",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                WireApi = AiModelConfig.WireApiChatCompletions,
                Model = "gpt-5.2",
                BaseUrl = $"{fakeUpstream.BaseUrl}/v1",
                ApiKey = "",
                IsEnabled = true,
                IsActive = true
            });

            var samplePng = Path.Combine(tempDir, "sample.png");
            await File.WriteAllBytesAsync(samplePng, [137, 80, 78, 71]);

            // 1. 工具返回值直接暴露验证状态：截断试跑标注 isPartialRun=true / draftVerified=false，完整试跑后清零
            AgentV2ChatClientFactory.DefaultMaxToolIterations.Should().Be(48);
            AgentV2ChatClientFactory.MaxAllowedToolIterations.Should().BeGreaterOrEqualTo(AgentV2ChatClientFactory.DefaultMaxToolIterations);
            var toolState = new AgentV2SessionState(tempDir);
            toolState.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_tool", 0, "user", Guid.Empty, "sample.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePng, 10, 10, "sample"));
            var tools = new AgentV2VisionTools(factory, new AgentV2FlowDraftBuilder(factory), new AgentV2SandboxRunner(stubExec), toolState);

            var nodesJson = """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"th","operatorType":"Thresholding"}]""";
            var connsJson = """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"th","targetPort":"Image"}]""";
            using (var setDoc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson, "测试流程")))
            {
                setDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            using (var flowDoc1 = JsonDocument.Parse(tools.GetCurrentFlow()))
            {
                flowDoc1.RootElement.GetProperty("hasUnverifiedDraftChanges").GetBoolean().Should().BeTrue();
                flowDoc1.RootElement.GetProperty("draftRevision").GetInt32().Should().Be(1);
                flowDoc1.RootElement.GetProperty("lastRun").ValueKind.Should().Be(JsonValueKind.Null);
            }

            using (var partialRunDoc = JsonDocument.Parse(await tools.RunFlowOnImage(sampleImageId: "img_tool", stopAtNodeRef: "acq")))
            {
                partialRunDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                partialRunDoc.RootElement.GetProperty("isPartialRun").GetBoolean().Should().BeTrue();
                partialRunDoc.RootElement.GetProperty("draftVerified").GetBoolean().Should().BeFalse();
                partialRunDoc.RootElement.GetProperty("visualObservationHint").GetString().Should().Contain("stopAtNodeRef");
            }
            toolState.HasUnverifiedDraftChanges.Should().BeTrue();

            using (var fullRunDoc = JsonDocument.Parse(await tools.RunFlowOnImage(sampleImageId: "img_tool")))
            {
                fullRunDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                fullRunDoc.RootElement.GetProperty("isPartialRun").GetBoolean().Should().BeFalse();
                fullRunDoc.RootElement.GetProperty("draftVerified").GetBoolean().Should().BeTrue();
            }
            toolState.HasUnverifiedDraftChanges.Should().BeFalse();
            using (var flowDoc2 = JsonDocument.Parse(tools.GetCurrentFlow()))
            {
                flowDoc2.RootElement.GetProperty("hasUnverifiedDraftChanges").GetBoolean().Should().BeFalse();
                flowDoc2.RootElement.GetProperty("lastRun").GetProperty("isSuccess").GetBoolean().Should().BeTrue();
            }

            // 2. Turn 1 触顶且空文本触发无工具收口总结（useIsolatedSession 必须隔离主会话），不得把“禁止再调用工具”写入后续轮次
            var manager = new AgentV2SessionManager(scopeFactory, factory, configStore);
            var managed = manager.CreateSession(projectId: "proj-cont");
            managed.State.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_1", 0, "user", Guid.Empty, "sample.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePng, 10, 10, "sample"));

            var setFlowArgs = JsonSerializer.Serialize(new { nodesJson, connectionsJson = connsJson, flowName = "复杂检测流程" });
            fakeUpstream.EnqueueSseToolCall("call_set_1", "SetFlowDraft", setFlowArgs);
            fakeUpstream.EnqueueSseText(string.Empty); // 触顶剥离 tools 后返回空文本 -> 触发 RunFinalSummaryFallbackAsync
            fakeUpstream.EnqueueSseText("【实测结果】已搭完初稿，尚未试跑。");

            var t1Events = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(managed, "搭建流程", projectId: "proj-cont", modelId: model.Id, maxToolIterations: 1))
            {
                t1Events.Add(ev);
            }
            managed.State.HasUnverifiedDraftChanges.Should().BeTrue();

            // 模拟上轮异常遗留 PendingVisualObservations，验证下一轮入口会清空而不跨轮误推
            managed.State.PendingVisualObservations.Enqueue(new AgentV2ImageArtifact(
                "stale_prev_img", 99, "th", Guid.NewGuid(), "旧节点",
                OperatorType.Thresholding, AgentV2ImageRole.ActualOutput, "Image", samplePng, 10, 10, "stale"));

            // Turn 2（继续调试）：执行完整 RunFlowOnImage 并完成收口
            var capturedBeforeTurn2 = fakeUpstream.CapturedBodies.Count;
            fakeUpstream.EnqueueSseToolCall("call_run_2", "RunFlowOnImage", """{"sampleImageId":"img_1"}""");
            fakeUpstream.EnqueueSseText("已完成完整沙盒试跑验证。");

            var t2Events = new List<AgentV2ProgressEvent>();
            await foreach (var ev in manager.StreamTurnAsync(
                managed,
                "请基于当前流程草稿继续完成尚未执行的调整与沙盒试跑验证，并输出最终实测结果与生效参数总结。",
                projectId: "proj-cont",
                modelId: model.Id,
                maxToolIterations: 4))
            {
                t2Events.Add(ev);
            }

            var turn2FirstBody = fakeUpstream.CapturedBodies[capturedBeforeTurn2];
            turn2FirstBody.Should().Contain("系统验证状态").And.Contain("不传 stopAtNodeRef 的完整 RunFlowOnImage");
            turn2FirstBody.Should().NotContain("本轮工具调用已结束，禁止再调用或宣布后续工具操作");
            t2Events.Any(e => e.Kind == "vision_image_sent" && e.Data is AgentV2ImageArtifact art && art.ImageId == "stale_prev_img").Should().BeFalse();

            var t2Done = t2Events.Last(e => e.Kind == "done");
            using (var t2Doc = JsonDocument.Parse(JsonSerializer.Serialize(t2Done.Data)))
            {
                t2Doc.RootElement.GetProperty("completionStatus").GetString().Should().Be(AgentV2CompletionStatus.Completed);
                t2Doc.RootElement.GetProperty("completionNotice").ValueKind.Should().Be(JsonValueKind.Null);
                t2Doc.RootElement.GetProperty("flow").ValueKind.Should().Be(JsonValueKind.Object);
            }

            // 3. 若某轮因悬空未执行 tool_calls 结束而重置会话，下一轮必须注入同步提示
            fakeUpstream.EnqueueSseToolCall("call_spec_3", "GetOperatorSpec", """{"operatorType":"Thresholding"}""");
            fakeUpstream.EnqueueSseToolCall("call_hanging_3", "GetOperatorSpec", """{"operatorType":"BlobAnalysis"}""");
            fakeUpstream.EnqueueSseText("已临时收口。");
            await foreach (var _ in manager.StreamTurnAsync(managed, "继续检查", projectId: "proj-cont", modelId: model.Id, maxToolIterations: 1))
            {
            }

            var capturedBeforeTurn4 = fakeUpstream.CapturedBodies.Count;
            fakeUpstream.EnqueueSseText("已同步当前草稿。");
            await foreach (var _ in manager.StreamTurnAsync(managed, "再继续", projectId: "proj-cont", modelId: model.Id, maxToolIterations: 2))
            {
            }
            fakeUpstream.CapturedBodies[capturedBeforeTurn4].Should().Contain("已重置对话记忆").And.Contain("GetCurrentFlow");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SandboxRunner_ClassifiesOriginalAndPassthroughOutputsAsInput_SkipsRedundantDuplicates_AndNeverAutoObservesRawInput()
    {
        using var provider = CreateCoreProvider();
        var factory = provider.GetRequiredService<IOperatorFactory>();

        // 1. ImageAcquisition、OriginalImage 与纯原图直通节点必须归为 Input，不混入算法结果图
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.ImageAcquisition, "Image").Role
            .Should().Be(AgentV2ImageRole.Input);
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.DeepLearning, "OriginalImage").Role
            .Should().Be(AgentV2ImageRole.Input);
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.DeepLearning, "Image").Role
            .Should().Be(AgentV2ImageRole.RenderedOverlay);
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.FrameChangeTrigger, "Image").Role
            .Should().Be(AgentV2ImageRole.Input);
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.ColorMeasurement, "Image").Role
            .Should().Be(AgentV2ImageRole.Input);

        var sharpnessPassthrough = factory.CreateOperator(OperatorType.SharpnessEvaluation, "清晰度直通", 0, 0);
        sharpnessPassthrough.UpdateParameter("OutputImagePolicy", "Passthrough");
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.SharpnessEvaluation, "Image", sharpnessPassthrough).Role
            .Should().Be(AgentV2ImageRole.Input);

        var sharpnessOverlay = factory.CreateOperator(OperatorType.SharpnessEvaluation, "清晰度叠加", 0, 0);
        sharpnessOverlay.UpdateParameter("OutputImagePolicy", "FullOverlay");
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.SharpnessEvaluation, "Image", sharpnessOverlay).Role
            .Should().Be(AgentV2ImageRole.RenderedOverlay);

        // 常规算法过程图与检测叠加图保持原语义
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.Thresholding, "Image").Role
            .Should().Be(AgentV2ImageRole.ActualOutput);
        AgentV2SandboxRunner.ClassifyOutputImage(OperatorType.BlobAnalysis, "Image").Role
            .Should().Be(AgentV2ImageRole.RenderedOverlay);

        // 2. ResultOutput 透传与同节点等价副本端口应跳过，避免重复图像
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.ResultOutput, "Image", hasPrimaryImageOutput: false)
            .Should().BeTrue();
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.EdgeDetection, "Edges", hasPrimaryImageOutput: true)
            .Should().BeTrue();
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.EdgeDetection, "Edges", hasPrimaryImageOutput: false)
            .Should().BeFalse();
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.FisheyeUndistort, "UndistortedImage", hasPrimaryImageOutput: true)
            .Should().BeTrue();
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.ImageDiff, "Image", hasPrimaryImageOutput: true)
            .Should().BeTrue();
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.ImageDiff, "DiffImage", hasPrimaryImageOutput: true)
            .Should().BeFalse();
        AgentV2SandboxRunner.ShouldSkipOutputImage(OperatorType.SurfaceDefectDetection, "DefectMask", hasPrimaryImageOutput: true)
            .Should().BeFalse();

        // 3. 自动视觉观察选图绝不回传 Input 原图，优先最后一张 RenderedOverlay，其次最后一张 ActualOutput
        var acqImg = new AgentV2ImageArtifact("r1_acq", 1, "acq", Guid.NewGuid(), "图像采集", OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Image", "acq.png", 640, 480, "原图");
        var thImg = new AgentV2ImageArtifact("r1_th", 1, "th", Guid.NewGuid(), "二值化", OperatorType.Thresholding, AgentV2ImageRole.ActualOutput, "Image", "th.png", 640, 480, "二值化");
        var blobImg = new AgentV2ImageArtifact("r1_blob", 1, "blob", Guid.NewGuid(), "Blob检测", OperatorType.BlobAnalysis, AgentV2ImageRole.RenderedOverlay, "Image", "blob.png", 640, 480, "叠加");

        AgentV2SandboxRunner.SelectPreferredVisualObservation([acqImg]).Should().BeNull();
        AgentV2SandboxRunner.SelectPreferredVisualObservation([acqImg, thImg]).Should().Be(thImg);
        AgentV2SandboxRunner.SelectPreferredVisualObservation([acqImg, thImg, blobImg]).Should().Be(blobImg);
    }

    private sealed class StubManagedAcquisitionExecutor : IOperatorExecutor
    {
        public OperatorType OperatorType => OperatorType.ImageAcquisition;

        public Task<OperatorExecutionOutput> ExecuteAsync(
            Operator @operator,
            Dictionary<string, object>? inputs = null,
            CancellationToken cancellationToken = default)
        {
            if (inputs == null || !inputs.TryGetValue("Image", out var img) || img is not byte[] bytes || bytes.Length == 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Missing Image input"));
            }

            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Image"] = bytes,
                ["Tag"] = Encoding.UTF8.GetString(bytes)
            }));
        }

        public ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    private sealed class StubManagedImageDiffExecutor : IOperatorExecutor
    {
        public OperatorType OperatorType => OperatorType.ImageDiff;

        public Task<OperatorExecutionOutput> ExecuteAsync(
            Operator @operator,
            Dictionary<string, object>? inputs = null,
            CancellationToken cancellationToken = default)
        {
            if (inputs == null ||
                !inputs.TryGetValue("BaseImage", out var bObj) || bObj is not byte[] baseBytes ||
                !inputs.TryGetValue("CompareImage", out var cObj) || cObj is not byte[] compareBytes)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Missing BaseImage or CompareImage"));
            }

            var same = baseBytes.AsSpan().SequenceEqual(compareBytes);
            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["DiffRate"] = same ? 0.0 : 1.0,
                ["BaseTag"] = Encoding.UTF8.GetString(baseBytes),
                ["CompareTag"] = Encoding.UTF8.GetString(compareBytes)
            }));
        }

        public ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }
}
