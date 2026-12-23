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
        private readonly ConcurrentQueue<(string Payload, int DelayMs)> _responses = new();
        public List<string> CapturedBodies { get; } = new();
        public string BaseUrl { get; }

        private FakeOpenAiServer(HttpListener listener, string baseUrl)
        {
            _listener = listener;
            BaseUrl = baseUrl;
            _loopTask = Task.Run(ListenLoopAsync);
        }

        public static FakeOpenAiServer Start()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var prefix = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();
            return new FakeOpenAiServer(listener, prefix.TrimEnd('/'));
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
            _responses.Enqueue(($"data: {chunk1}\n\ndata: {chunk2}\n\ndata: [DONE]\n\n", 0));
        }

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
            _responses.Enqueue(($"data: {chunk1}\n\ndata: {chunk2}\n\ndata: [DONE]\n\n", delayMs));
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
                        lock (CapturedBodies)
                        {
                            CapturedBodies.Add(body);
                        }

                        var (payload, delayMs) = _responses.TryDequeue(out var next)
                            ? next
                            : ("data: {\"id\":\"chatcmpl-fallback\",\"object\":\"chat.completion.chunk\",\"created\":1700000000,\"model\":\"gpt-test\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n", 0);
                        if (delayMs > 0)
                        {
                            await Task.Delay(delayMs, _cts.Token);
                        }

                        var bytes = Encoding.UTF8.GetBytes(payload);
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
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

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            try { await _loopTask; } catch { }
            _cts.Dispose();
        }
    }
}
