using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;
using Xunit;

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
public sealed class AgentV2RobustnessAndDesignPatternsTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cv-agent-v2-robust", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static AgentV2ImageArtifact RegisterMockSample(AgentV2SessionState state, string tempDir, string imageId, string fileName, byte[]? content = null)
    {
        var path = Path.Combine(tempDir, $"{imageId}_{fileName}");
        File.WriteAllBytes(path, content ?? [137, 80, 78, 71, 13, 10, 26, 10]);
        var artifact = new AgentV2ImageArtifact(
            imageId,
            0,
            "user",
            Guid.Empty,
            fileName,
            OperatorType.ImageAcquisition,
            AgentV2ImageRole.Input,
            "Upload",
            path,
            640,
            480,
            "测试样本原图");
        state.RegisterSampleImage(artifact);
        return artifact;
    }

    private sealed class StubPerturbationBackend : IAgentV2ImagePerturbationBackend
    {
        public List<AgentV2PerturbationStep> AppliedSteps { get; } = [];

        public bool IsSupportedPrimitive(string type) => OpenCvImagePerturbationBackend.Instance.IsSupportedPrimitive(type);

        public byte[] ApplyPrimitive(byte[] imageBytes, AgentV2PerturbationStep step)
        {
            AppliedSteps.Add(step);
            var tag = Encoding.UTF8.GetBytes($"|prim:{step.Type}");
            return [.. imageBytes, .. tag];
        }
    }

    [Fact]
    public void ToolsAndPrompts_ShouldExpose11Tools_CategoryOverview_AndAll7VerifiedDesignPatterns()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            var tools = new AgentV2VisionTools(
                factory,
                new AgentV2FlowDraftBuilder(factory),
                new AgentV2SandboxRunner(Substitute.For<IFlowExecutionService>()),
                state);

            // 1. 暴露 11 个工具（含新增 GetFlowDesignPatterns 与 RunRobustnessCheck）
            var aiTools = tools.CreateAITools();
            aiTools.Should().HaveCount(11);
            aiTools.Select(t => t.Name).Should().Contain(["GetFlowDesignPatterns", "RunRobustnessCheck", "SearchOperators"]);

            // 2. 系统提示词升级并保留既有契约关键词
            VisionAgentV2Runner.DefaultSystemInstructions.Should()
                .Contain("GetFlowDesignPatterns")
                .And.Contain("RunRobustnessCheck")
                .And.Contain("DataProcessing")
                .And.Contain("FlowControl")
                .And.Contain("ROBUST_001")
                .And.Contain("ListConfiguredDevices")
                .And.Contain("EditFlowTopology")
                .And.Contain("ResultJudgment")
                .And.Contain("ConditionalBranch")
                .And.Contain("JudgmentValue")
                .And.Contain("StringFormat");

            // 3. SearchOperators 无参调用必须返回全部 14 分类概览（显式含 DataProcessing 与 FlowControl）
            using var searchDoc = JsonDocument.Parse(tools.SearchOperators());
            var overview = searchDoc.RootElement.GetProperty("categoryOverview").EnumerateArray().ToList();
            overview.Count.Should().BeGreaterThanOrEqualTo(12);
            var dpCat = overview.FirstOrDefault(c => c.GetProperty("category").GetString() == "DataProcessing");
            dpCat.ValueKind.Should().Be(JsonValueKind.Object);
            dpCat.GetProperty("count").GetInt32().Should().BeGreaterThanOrEqualTo(15);
            var fcCat = overview.FirstOrDefault(c => c.GetProperty("category").GetString() == "FlowControl");
            fcCat.ValueKind.Should().Be(JsonValueKind.Object);
            fcCat.GetProperty("count").GetInt32().Should().BeGreaterThanOrEqualTo(7);

            // 4. GetFlowDesignPatterns 全量索引 7 套，且所有算子名在 OperatorFactory 中真实存在
            using var idxDoc = JsonDocument.Parse(tools.GetFlowDesignPatterns());
            idxDoc.RootElement.GetProperty("mode").GetString().Should().Be("index");
            var patterns = idxDoc.RootElement.GetProperty("patterns").EnumerateArray().ToList();
            patterns.Should().HaveCount(7);
            foreach (var p in patterns)
            {
                var id = p.GetProperty("id").GetString()!;
                using var detailDoc = JsonDocument.Parse(tools.GetFlowDesignPatterns(id));
                detailDoc.RootElement.GetProperty("mode").GetString().Should().Be("detail");
                var ops = detailDoc.RootElement.GetProperty("patterns")[0].GetProperty("operators").EnumerateArray()
                    .Select(x => x.GetString()!).ToList();
                foreach (var opName in ops)
                {
                    if (opName == "ListConfiguredDevices") continue; // 工具名
                    Enum.TryParse<OperatorType>(opName, ignoreCase: false, out var parsed).Should().BeTrue($"范式 {id} 引用算子 {opName} 必须合法");
                    factory.GetMetadata(OperatorTypeAliasResolver.Resolve(parsed)).Should().NotBeNull($"范式 {id} 算子 {opName} 必须已在 OperatorFactory 注册");
                }
            }

            // 5. 中文关键词检索应命中对应范式
            using var kwDoc = JsonDocument.Parse(tools.GetFlowDesignPatterns("光照 阴影"));
            kwDoc.RootElement.GetProperty("patterns").EnumerateArray()
                .Select(x => x.GetProperty("id").GetString())
                .Should().Contain("illumination_robust_blob");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DraftBuilder_ShouldEmitNonBlockingRobustnessWarnings_AndClearWhenFixed()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var builder = new AgentV2FlowDraftBuilder(factory);
            var state = new AgentV2SessionState(tempDir);

            // 1. 裸固定阈值 + 裸裁剪 + 无判定节点 => 同时触发 ROBUST_001 / ROBUST_002 / ROBUST_003，但 Success=true 不阻塞
            var fragileRes = builder.BuildDraft(
                [
                    new DraftNodeInput("acq", "ImageAcquisition"),
                    new DraftNodeInput("crop", "ImageCrop"),
                    new DraftNodeInput("th", "Thresholding"),
                    new DraftNodeInput("blob", "BlobAnalysis")
                ],
                [
                    new DraftConnectionInput("acq", "Image", "crop", "Image"),
                    new DraftConnectionInput("crop", "Image", "th", "Image"),
                    new DraftConnectionInput("th", "Image", "blob", "Image")
                ],
                state);

            fragileRes.Success.Should().BeTrue();
            fragileRes.Errors.Should().BeEmpty();
            fragileRes.Warnings.Should().Contain(w => w.Contains("ROBUST_001"));
            fragileRes.Warnings.Should().Contain(w => w.Contains("ROBUST_002"));
            fragileRes.Warnings.Should().Contain(w => w.Contains("ROBUST_003"));

            // 2. 升级为光照校正 + Otsu 阈值 + ResultJudgment 后，ROBUST_001 / ROBUST_002 / ROBUST_003 全部消除
            var robustRes = builder.BuildDraft(
                [
                    new DraftNodeInput("acq", "ImageAcquisition"),
                    new DraftNodeInput("shade", "ShadingCorrection"),
                    new DraftNodeInput("th", "Thresholding", Parameters: JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"UseOtsu":true}""")),
                    new DraftNodeInput("blob", "BlobAnalysis"),
                    new DraftNodeInput("judge", "ResultJudgment")
                ],
                [
                    new DraftConnectionInput("acq", "Image", "shade", "Image"),
                    new DraftConnectionInput("shade", "Image", "th", "Image"),
                    new DraftConnectionInput("th", "Image", "blob", "Image"),
                    new DraftConnectionInput("blob", "BlobCount", "judge", "Value")
                ],
                state);

            robustRes.Success.Should().BeTrue();
            robustRes.Warnings.Should().NotContain(w => w.Contains("ROBUST_001"));
            robustRes.Warnings.Should().NotContain(w => w.Contains("ROBUST_002"));
            robustRes.Warnings.Should().NotContain(w => w.Contains("ROBUST_003"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DraftBuilderAndTools_ShouldAutoBindUniqueDecisionNode_SupportExplicitFinalDecision_AndRejectInvalid()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var builder = new AgentV2FlowDraftBuilder(factory);
            var state = new AgentV2SessionState(tempDir);
            var tools = new AgentV2VisionTools(
                factory,
                builder,
                new AgentV2SandboxRunner(Substitute.For<IFlowExecutionService>()),
                state);

            // 1. 含唯一 ResultJudgment 时自动绑定 IsOk 且通过 FinalDecisionResolver.Validate
            var nodesJson = """
                [
                  {"alias":"acq","operatorType":"ImageAcquisition"},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"acq","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"}
                ]
                """;
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                var dc = doc.RootElement.GetProperty("decisionConfiguration");
                dc.GetProperty("sourceNode").GetString().Should().Be("judge");
                dc.GetProperty("sourcePort").GetString().Should().Be("IsOk");
            }

            FinalDecisionResolver.Validate(state.CurrentFlow).Should().BeEmpty();
            var exportedDto = AgentV2FlowDtoMapper.ToDto(state.CurrentFlow!, state);
            exportedDto.DecisionConfiguration?.FinalDecisionBinding?.SourceOutputName.Should().Be("IsOk");

            // 2. 通过 EditFlowTopology 显式修改为数值比较绑定（BlobCount >= 2）
            var editJson = """
                {
                  "finalDecision": {
                    "sourceNode": "blob",
                    "sourcePort": "BlobCount",
                    "comparator": ">=",
                    "threshold": 2
                  }
                }
                """;
            using (var editDoc = JsonDocument.Parse(tools.EditFlowTopology(editJson)))
            {
                editDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                var dc = editDoc.RootElement.GetProperty("decisionConfiguration");
                dc.GetProperty("sourceNode").GetString().Should().Be("blob");
                dc.GetProperty("sourcePort").GetString().Should().Be("BlobCount");
                dc.GetProperty("comparator").GetString().Should().Be("GreaterThanOrEqual");
                dc.GetProperty("threshold").GetDouble().Should().Be(2);
            }
            FinalDecisionResolver.Validate(state.CurrentFlow).Should().BeEmpty();

            // 3. 非法判定源（ImageAcquisition.Image）必须被硬拒绝，且不破坏原绑定
            var badEditJson = """{"finalDecision":{"sourceNode":"acq","sourcePort":"Image"}}""";
            using (var badDoc = JsonDocument.Parse(tools.EditFlowTopology(badEditJson)))
            {
                badDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                badDoc.RootElement.GetProperty("errors").GetArrayLength().Should().BeGreaterThan(0);
            }
            state.CurrentFlow!.DecisionConfiguration!.FinalDecisionBinding!.SourceOutputName.Should().Be("BlobCount");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunRobustnessCheck_ShouldSupportComposablePrimitiveAndNativeOperatorSteps_EvaluateDrift_AndNotPolluteHistory()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            var sample1 = RegisterMockSample(state, tempDir, "upload_ok1", "ok1.png", Encoding.UTF8.GetBytes("BASE_IMAGE_BYTES"));
            var stubBackend = new StubPerturbationBackend();

            var nativeOperatorStepsExecuted = new List<OperatorType>();
            var executionService = Substitute.For<IFlowExecutionService>();
            executionService.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            executionService.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var snapshot = call.Arg<ExecutionSnapshot>();
                    var flow = snapshot.CreateExecutionFlow();
                    var inputData = call.Arg<Dictionary<string, object>?>();
                    var imgBytes = inputData != null && inputData.TryGetValue("Image", out var imgObj) && imgObj is byte[] raw ? raw : [];
                    var imgTag = Encoding.UTF8.GetString(imgBytes);

                    // 1) 单节点原生算子扰动流（agent-v2-perturbation-step）
                    if (flow.Name == "agent-v2-perturbation-step" && flow.Operators.Count == 1)
                    {
                        var perturbOp = flow.Operators[0];
                        nativeOperatorStepsExecuted.Add(perturbOp.Type);
                        var transformed = Encoding.UTF8.GetBytes($"{imgTag}|op:{perturbOp.Type}:PAD1234567890123456");
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = true,
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = perturbOp.Id,
                                    OperatorName = perturbOp.Name,
                                    IsSuccess = true,
                                    OutputData = new Dictionary<string, object> { ["Image"] = transformed }
                                }
                            ]
                        });
                    }

                    // 2) 主流程压测仿真：根据扰动标记模拟不同退化程度
                    var blobOp = flow.Operators.First(o => o.Type == OperatorType.BlobAnalysis);
                    var judgeOp = flow.Operators.First(o => o.Type == OperatorType.ResultJudgment);
                    var isShadowFlip = imgTag.Contains("prim:lighting_gradient", StringComparison.Ordinal);
                    var isRotatedDrift = imgTag.Contains("op:ImageRotate", StringComparison.Ordinal);

                    var blobCount = isShadowFlip ? 0 : 4;
                    var isOk = !isShadowFlip;
                    var widthMetric = isRotatedDrift ? 125.0 : 100.0; // +25% 漂移 -> drifted

                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult
                            {
                                OperatorId = blobOp.Id,
                                OperatorName = blobOp.Name,
                                IsSuccess = true,
                                OutputData = new Dictionary<string, object> { ["BlobCount"] = blobCount }
                            },
                            new OperatorDebugResult
                            {
                                OperatorId = judgeOp.Id,
                                OperatorName = judgeOp.Name,
                                IsSuccess = true,
                                OutputData = new Dictionary<string, object>
                                {
                                    ["IsOk"] = isOk,
                                    ["JudgmentResult"] = isOk ? "OK" : "NG",
                                    ["Width"] = widthMetric
                                }
                            }
                        ]
                    });
                });

            var builder = new AgentV2FlowDraftBuilder(factory);
            var sandboxRunner = new AgentV2SandboxRunner(executionService);
            var tools = new AgentV2VisionTools(factory, builder, sandboxRunner, state, perturbationBackend: stubBackend);

            var nodesJson = """
                [
                  {"alias":"acq","operatorType":"ImageAcquisition"},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"acq","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"}
                ]
                """;
            tools.SetFlowDraft(nodesJson, connsJson);

            // 1. 拒绝含副作用的算子作为扰动步骤
            var illegalScenario = """[{"name":"bad","steps":[{"type":"operator","operatorType":"ImageSave"}]}]""";
            using (var badDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(scenariosJson: illegalScenario)))
            {
                badDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                badDoc.RootElement.GetProperty("errors")[0].GetString().Should().Contain("ImageSave");
            }

            // 2. 串联原生算子（ImageRotate）与物理原语（brightness_contrast / lighting_gradient）
            var customScenarios = """
                [
                  {
                    "name": "mild_bright",
                    "description": "轻度亮光",
                    "steps": [{"type": "brightness_contrast", "alpha": 1.1, "beta": 10}]
                  },
                  {
                    "name": "rotate_and_blur",
                    "description": "原生旋转算子 + 高斯模糊",
                    "steps": [
                      {"type": "operator", "operatorType": "ImageRotate", "parameters": {"Angle": 4.0}},
                      {"type": "gaussian_blur", "kernelSize": 3}
                    ]
                  },
                  {
                    "name": "shadow_gradient",
                    "description": "斜向阴影导致漏检翻转",
                    "steps": [{"type": "lighting_gradient", "direction": "diagonal", "strength": -0.4}]
                  }
                ]
                """;

            using var reportDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(scenariosJson: customScenarios, sampleImageId: sample1.ImageId));
            var root = reportDoc.RootElement;
            root.GetProperty("success").GetBoolean().Should().BeTrue();
            root.GetProperty("usedDefaultBaselineScenarios").GetBoolean().Should().BeFalse();
            root.GetProperty("overallVerdict").GetString().Should().Be("fail");
            root.GetProperty("passRate").GetString().Should().Be("1/3");
            root.GetProperty("evaluationNodeAlias").GetString().Should().Be("judge");

            nativeOperatorStepsExecuted.Should().Contain(OperatorType.ImageRotate);
            stubBackend.AppliedSteps.Select(s => s.Type).Should().Contain(["brightness_contrast", "gaussian_blur", "lighting_gradient"]);

            var caseMap = root.GetProperty("cases").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
            caseMap["mild_bright"].GetProperty("status").GetString().Should().Be("stable");
            caseMap["rotate_and_blur"].GetProperty("status").GetString().Should().Be("drifted");
            caseMap["rotate_and_blur"].GetProperty("maxRelativeDriftPct").GetDouble().Should().BeApproximately(25.0, 0.1);
            caseMap["shadow_gradient"].GetProperty("status").GetString().Should().Be("failed");
            caseMap["shadow_gradient"].GetProperty("decisionConsistent").GetBoolean().Should().BeFalse();

            // 3. 压测必须静默不污染 RunHistory，不提前标记主流程为已验证，但扰动输入图可通过 InspectNodeImage(imageId) 查看
            state.RunHistory.Should().BeEmpty();
            state.HasUnverifiedDraftChanges.Should().BeTrue();
            var perturbedInputId = caseMap["shadow_gradient"].GetProperty("perturbedInputImageId").GetString();
            perturbedInputId.Should().NotBeNullOrWhiteSpace();
            using var inspectDoc = JsonDocument.Parse(tools.InspectNodeImage(imageId: perturbedInputId));
            inspectDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            inspectDoc.RootElement.GetProperty("queuedImageId").GetString().Should().Be(perturbedInputId);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunRobustnessCheck_ShouldSupportMultiSampleRegression_AndTargetedDualNodePerturbation()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            var tpl = RegisterMockSample(state, tempDir, "tpl_img", "tpl.png", Encoding.UTF8.GetBytes("TPL_ORIGINAL"));
            var scene1 = RegisterMockSample(state, tempDir, "scene_1", "s1.png", Encoding.UTF8.GetBytes("SCENE_1"));
            var scene2 = RegisterMockSample(state, tempDir, "scene_2", "s2.png", Encoding.UTF8.GetBytes("SCENE_2"));
            var stubBackend = new StubPerturbationBackend();

            var observedBindings = new List<(string TplText, string SceneText)>();
            var executionService = Substitute.For<IFlowExecutionService>();
            executionService.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            executionService.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var flow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    var options = call.Arg<DebugOptions>();
                    var tplOp = flow.Operators.First(o => o.Name == "模板采集");
                    var sceneOp = flow.Operators.First(o => o.Name == "现场采集");
                    var diffOp = flow.Operators.First(o => o.Type == OperatorType.ImageDiff);

                    var tplBytes = (byte[])options.OperatorInitialInputs![tplOp.Id]["Image"];
                    var sceneBytes = (byte[])options.OperatorInitialInputs![sceneOp.Id]["Image"];
                    observedBindings.Add((Encoding.UTF8.GetString(tplBytes), Encoding.UTF8.GetString(sceneBytes)));

                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult
                            {
                                OperatorId = diffOp.Id,
                                OperatorName = diffOp.Name,
                                IsSuccess = true,
                                OutputData = new Dictionary<string, object> { ["DiffRate"] = 0.02 }
                            }
                        ]
                    });
                });

            var tools = new AgentV2VisionTools(
                factory,
                new AgentV2FlowDraftBuilder(factory),
                new AgentV2SandboxRunner(executionService),
                state,
                perturbationBackend: stubBackend);

            var nodesJson = """
                [
                  {"alias":"acq_tpl","operatorType":"ImageAcquisition","name":"模板采集"},
                  {"alias":"acq_scene","operatorType":"ImageAcquisition","name":"现场采集"},
                  {"alias":"diff","operatorType":"ImageDiff"}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"acq_tpl","sourcePort":"Image","targetNode":"diff","targetPort":"BaseImage"},
                  {"sourceNode":"acq_scene","sourcePort":"Image","targetNode":"diff","targetPort":"CompareImage"}
                ]
                """;
            tools.SetFlowDraft(nodesJson, connsJson);

            var bindingsJson = $"{{\"acq_tpl\":\"{tpl.ImageId}\",\"acq_scene\":\"{scene1.ImageId}\"}}";
            var scenariosJson = """[{"name":"noise_only","steps":[{"type":"gaussian_noise","sigma":4}]}]""";
            using var doc = JsonDocument.Parse(await tools.RunRobustnessCheck(
                scenariosJson: scenariosJson,
                sampleImageIdsJson: $"[\"{scene2.ImageId}\"]",
                nodeImageBindingsJson: bindingsJson,
                perturbNodeAlias: "acq_scene"));

            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("pass");
            doc.RootElement.GetProperty("perturbedAcquisitionAlias").GetString().Should().Be("acq_scene");

            // 模板图在整个压测与多样本回归期间必须保持原始 TPL_ORIGINAL 不被扰动
            observedBindings.Should().HaveCount(3); // baseline + scene2 + noise_only
            observedBindings.Should().OnlyContain(b => b.TplText == "TPL_ORIGINAL");
            observedBindings[1].SceneText.Should().Be("SCENE_2");
            observedBindings[2].SceneText.Should().Contain("SCENE_1|prim:gaussian_noise");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunRobustnessCheck_ShouldDetectNumericFinalDecisionFlip_RejectFailedBaseline_AndRejectOverLimitMultiSamples()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            var baseSample = RegisterMockSample(state, tempDir, "base_ok", "base.png", Encoding.UTF8.GetBytes("BASE"));
            for (var i = 1; i <= 9; i++)
            {
                RegisterMockSample(state, tempDir, $"extra_{i}", $"e{i}.png", Encoding.UTF8.GetBytes($"EXTRA_{i}"));
            }

            var stubBackend = new StubPerturbationBackend();
            var failBaselineMode = false;

            var executionService = Substitute.For<IFlowExecutionService>();
            executionService.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            executionService.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var flow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    var widthOp = flow.Operators.First(o => o.Type == OperatorType.WidthMeasurement);
                    var inputData = call.Arg<Dictionary<string, object>?>();
                    var tag = inputData != null && inputData.TryGetValue("Image", out var obj) && obj is byte[] b
                        ? Encoding.UTF8.GetString(b)
                        : string.Empty;

                    if (failBaselineMode && tag == "BASE")
                    {
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = false,
                            ErrorMessage = "baseline failed",
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = widthOp.Id,
                                    OperatorName = widthOp.Name,
                                    IsSuccess = false,
                                    ErrorMessage = "width failed",
                                    OutputData = new Dictionary<string, object>()
                                }
                            ]
                        });
                    }

                    // 基准 Width=100 (<102 => OK)，扰动后 Width=105（仅 5% 漂移但 >=102 => NG 判定翻转！）
                    var widthVal = tag.Contains("prim:brightness_contrast", StringComparison.Ordinal) ? 105.0 : 100.0;
                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult
                            {
                                OperatorId = widthOp.Id,
                                OperatorName = widthOp.Name,
                                IsSuccess = true,
                                OutputData = new Dictionary<string, object> { ["Width"] = widthVal }
                            }
                        ]
                    });
                });

            var tools = new AgentV2VisionTools(
                factory,
                new AgentV2FlowDraftBuilder(factory),
                new AgentV2SandboxRunner(executionService),
                state,
                perturbationBackend: stubBackend);

            var nodesJson = """
                [
                  {"alias":"acq","operatorType":"ImageAcquisition"},
                  {"alias":"wm","operatorType":"WidthMeasurement"}
                ]
                """;
            var connsJson = """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"wm","targetPort":"Image"}]""";
            var finalDecisionJson = """{"sourceNode":"wm","sourcePort":"Width","comparator":"LessThan","threshold":102}""";
            using (var draftDoc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson, finalDecisionJson: finalDecisionJson)))
            {
                draftDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            // 1. P1 回归：数值型 FinalDecisionBinding (Width < 102)，100 -> 105 虽仅漂移 5% 但已发生 OK->NG 翻转，必须判 fail
            var scenariosJson = """[{"name":"slight_bright","steps":[{"type":"brightness_contrast","alpha":1.08,"beta":6}]}]""";
            using (var flipDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(scenariosJson: scenariosJson, sampleImageId: baseSample.ImageId)))
            {
                flipDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                flipDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("fail");
                flipDoc.RootElement.GetProperty("baselineKeyOutputs").GetProperty("FinalDecision").GetString().Should().Be("Ok");
                var c = flipDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("failed");
                c.GetProperty("decisionConsistent").GetBoolean().Should().BeFalse();
                c.GetProperty("keyOutputs").GetProperty("FinalDecision").GetString().Should().Be("Ng");
                c.GetProperty("diffSummary").GetString().Should().Contain("FinalDecision");
            }

            // 2. P2 回归：Baseline 执行失败但含节点摘要时，必须直接拒绝，不可拿失败输出继续对比返回 pass
            failBaselineMode = true;
            using (var failedBaseDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(scenariosJson: scenariosJson, sampleImageId: baseSample.ImageId)))
            {
                failedBaseDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                failedBaseDoc.RootElement.GetProperty("error").GetString().Should().Contain("基准原图试跑失败");
            }

            // 3. P2 回归：sampleImageIdsJson="all" 涉及 9 张样本超过 8 张上限时，必须显式报错拒绝而非静默截断
            failBaselineMode = false;
            using (var overLimitDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(sampleImageId: baseSample.ImageId, sampleImageIdsJson: "all")))
            {
                overLimitDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                overLimitDoc.RootElement.GetProperty("error").GetString().Should().Contain("超过单次上限");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunRobustnessCheck_ShouldTreatNumericResultAsMeasurementDrift_AndCompareFullLongOcrTextBeyond300Chars()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            var sample = RegisterMockSample(state, tempDir, "s1", "s1.png", Encoding.UTF8.GetBytes("OCR_AND_MATH_BASE"));
            var stubBackend = new StubPerturbationBackend();

            var prefix320 = new string('A', 320);
            var executionService = Substitute.For<IFlowExecutionService>();
            executionService.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            executionService.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var flow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    var inputData = call.Arg<Dictionary<string, object>?>();
                    var tag = inputData != null && inputData.TryGetValue("Image", out var obj) && obj is byte[] b
                        ? Encoding.UTF8.GetString(b)
                        : string.Empty;
                    var isPerturbed = tag.Contains("prim:gaussian_noise", StringComparison.Ordinal);

                    var mathOp = flow.Operators.FirstOrDefault(o => o.Type == OperatorType.MathOperation);
                    if (mathOp != null)
                    {
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = true,
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = mathOp.Id,
                                    OperatorName = mathOp.Name,
                                    IsSuccess = true,
                                    // 100.0 -> 100.8 仅 0.8% 数值漂移，绝不可当布尔判定翻转判 failed
                                    OutputData = new Dictionary<string, object> { ["Result"] = isPerturbed ? 100.8 : 100.0 }
                                }
                            ]
                        });
                    }

                    var ocrOp = flow.Operators.First(o => o.Type == OperatorType.OcrRecognition);
                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult
                            {
                                OperatorId = ocrOp.Id,
                                OperatorName = ocrOp.Name,
                                IsSuccess = true,
                                // 前 320 字符完全相同，仅第 321 位尾部字符不同（超过 CompactValue 300 字符截断线）
                                OutputData = new Dictionary<string, object> { ["Text"] = isPerturbed ? prefix320 + "Z" : prefix320 + "X" }
                            }
                        ]
                    });
                });

            var tools = new AgentV2VisionTools(
                factory,
                new AgentV2FlowDraftBuilder(factory),
                new AgentV2SandboxRunner(executionService),
                state,
                perturbationBackend: stubBackend);

            var scenarioJson = """[{"name":"noise","steps":[{"type":"gaussian_noise","sigma":5}]}]""";

            // 1. MathOperation.Result (100.0 -> 100.8) 必须走数值漂移判断为 stable/pass，不误判为 decision flip
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"math","operatorType":"MathOperation"}]""",
                """[]""");
            using (var mathDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(scenariosJson: scenarioJson, sampleImageId: sample.ImageId, targetNodeRef: "math")))
            {
                mathDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                mathDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("pass");
                var c = mathDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("stable");
                c.GetProperty("maxRelativeDriftPct").GetDouble().Should().BeApproximately(0.8, 0.05);
            }

            // 2. OCR 超长文本（321 字符，仅末尾不同）必须通过全文 SHA-256 摘要检出 textMatched=false & status=failed
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"ocr","operatorType":"OcrRecognition"}]""",
                """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"ocr","targetPort":"Image"}]""");
            using (var ocrDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(scenariosJson: scenarioJson, sampleImageId: sample.ImageId, targetNodeRef: "ocr")))
            {
                ocrDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                ocrDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("fail");
                var c = ocrDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("failed");
                c.GetProperty("textMatched").GetBoolean().Should().BeFalse();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunRobustnessCheck_ShouldCompareEmptyBaselineOcr_AndDynamicMeasurementOutputsLikeHsvStatsAndEdgePosition()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            var sample = RegisterMockSample(state, tempDir, "s_dyn", "s_dyn.png", Encoding.UTF8.GetBytes("DYN_BASE"));
            var stubBackend = new StubPerturbationBackend();

            var executionService = Substitute.For<IFlowExecutionService>();
            executionService.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            executionService.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var flow = call.Arg<ExecutionSnapshot>().CreateExecutionFlow();
                    var inputData = call.Arg<Dictionary<string, object>?>();
                    var tag = inputData != null && inputData.TryGetValue("Image", out var obj) && obj is byte[] b
                        ? Encoding.UTF8.GetString(b)
                        : string.Empty;
                    var isPerturbed = tag.Contains("prim:color_shift", StringComparison.Ordinal) ||
                                      tag.Contains("prim:translate_rotate_scale", StringComparison.Ordinal);

                    var ocrOp = flow.Operators.FirstOrDefault(o => o.Type == OperatorType.OcrRecognition);
                    if (ocrOp != null)
                    {
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = true,
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = ocrOp.Id,
                                    OperatorName = ocrOp.Name,
                                    IsSuccess = true,
                                    // 基准为空串，扰动后误识出 "GHOST"
                                    OutputData = new Dictionary<string, object> { ["Text"] = isPerturbed ? "GHOST" : string.Empty }
                                }
                            ]
                        });
                    }

                    var colorOp = flow.Operators.FirstOrDefault(o => o.Type == OperatorType.ColorMeasurement);
                    if (colorOp != null)
                    {
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = true,
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = colorOp.Id,
                                    OperatorName = colorOp.Name,
                                    IsSuccess = true,
                                    // HsvStats 模式下 DeltaE 为 NaN，仅 HueMean/SaturationMean/ValueMean 为有效数值
                                    OutputData = new Dictionary<string, object>
                                    {
                                        ["DeltaE"] = double.NaN,
                                        ["HueMean"] = isPerturbed ? 140.0 : 100.0,
                                        ["SaturationMean"] = 80.0,
                                        ["ValueMean"] = 120.0
                                    }
                                }
                            ]
                        });
                    }

                    var caliperOp = flow.Operators.FirstOrDefault(o => o.Type == OperatorType.CaliperTool);
                    if (caliperOp != null)
                    {
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = true,
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = caliperOp.Id,
                                    OperatorName = caliperOp.Name,
                                    IsSuccess = true,
                                    // 单边模式：Width=0、PairCount=0，实际测量为 EdgePosition
                                    OutputData = new Dictionary<string, object>
                                    {
                                        ["Width"] = 0.0,
                                        ["PairCount"] = 0,
                                        ["EdgePosition"] = isPerturbed ? 260.0 : 200.0
                                    }
                                }
                            ]
                        });
                    }

                    var codeOp = flow.Operators.FirstOrDefault(o => o.Type == OperatorType.CodeRecognition);
                    if (codeOp != null)
                    {
                        return Task.FromResult(new FlowDebugExecutionResult
                        {
                            IsSuccess = true,
                            DebugOperatorResults =
                            [
                                new OperatorDebugResult
                                {
                                    OperatorId = codeOp.Id,
                                    OperatorName = codeOp.Name,
                                    IsSuccess = true,
                                    // 文本和计数完全一致，仅耗时字段 DecodeElapsedMs / ProcessingTimeMs 波动 3 倍，不应误报 drifted
                                    OutputData = new Dictionary<string, object>
                                    {
                                        ["Text"] = "SN-2026-0001",
                                        ["CodeCount"] = 1,
                                        ["DecodeElapsedMs"] = isPerturbed ? 45.0 : 15.0,
                                        ["ProcessingTimeMs"] = isPerturbed ? 30.0 : 10.0
                                    }
                                }
                            ]
                        });
                    }

                    var dlOp = flow.Operators.First(o => o.Type == OperatorType.DeepLearning);
                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult
                            {
                                OperatorId = dlOp.Id,
                                OperatorName = dlOp.Name,
                                IsSuccess = true,
                                // 分类标签变化（OK_Part -> NG_Scratch）且置信度相近，同时测试基准有限指标变 NaN 时必须判 failed
                                OutputData = new Dictionary<string, object>
                                {
                                    ["TopClassLabel"] = isPerturbed ? "NG_Scratch" : "OK_Part",
                                    ["TopClassConfidence"] = isPerturbed ? 0.91 : 0.92,
                                    ["HueMean"] = isPerturbed ? double.NaN : 120.0
                                }
                            }
                        ]
                    });
                });

            var tools = new AgentV2VisionTools(
                factory,
                new AgentV2FlowDraftBuilder(factory),
                new AgentV2SandboxRunner(executionService),
                state,
                perturbationBackend: stubBackend);

            // 1. 基准空 OCR -> 扰动误识出 "GHOST" 必须判 failed
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"ocr","operatorType":"OcrRecognition"}]""",
                """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"ocr","targetPort":"Image"}]""");
            using (var emptyOcrDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(
                scenariosJson: """[{"name":"shift","steps":[{"type":"color_shift","hueShift":20}]}]""",
                sampleImageId: sample.ImageId,
                targetNodeRef: "ocr")))
            {
                emptyOcrDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("fail");
                var c = emptyOcrDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("failed");
                c.GetProperty("textMatched").GetBoolean().Should().BeFalse();
            }

            // 2. ColorMeasurement HsvStats (HueMean 100 -> 140, +40% 漂移) 必须判 drifted
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"cm","operatorType":"ColorMeasurement"}]""",
                """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"cm","targetPort":"Image"}]""");
            using (var hsvDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(
                scenariosJson: """[{"name":"color","steps":[{"type":"color_shift","hueShift":20}]}]""",
                sampleImageId: sample.ImageId,
                targetNodeRef: "cm")))
            {
                hsvDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("warning");
                var c = hsvDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("drifted");
                c.GetProperty("maxRelativeDriftPct").GetDouble().Should().BeApproximately(40.0, 0.1);
            }

            // 3. CaliperTool 单边模式 (EdgePosition 200 -> 260, +30% 漂移) 必须判 drifted
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"cal","operatorType":"CaliperTool"}]""",
                """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"cal","targetPort":"Image"}]""");
            using (var calDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(
                scenariosJson: """[{"name":"pose","steps":[{"type":"translate_rotate_scale","dx":20}]}]""",
                sampleImageId: sample.ImageId,
                targetNodeRef: "cal")))
            {
                calDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("warning");
                var c = calDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("drifted");
                c.GetProperty("maxRelativeDriftPct").GetDouble().Should().BeApproximately(30.0, 0.1);
            }

            // 4. CodeRecognition 文本与计数一致、仅耗时字段波动时必须判 stable/pass
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"code","operatorType":"CodeRecognition"}]""",
                """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"code","targetPort":"Image"}]""");
            using (var codeDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(
                scenariosJson: """[{"name":"pose","steps":[{"type":"translate_rotate_scale","dx":5}]}]""",
                sampleImageId: sample.ImageId,
                targetNodeRef: "code")))
            {
                codeDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("pass");
                var c = codeDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("stable");
                c.GetProperty("textMatched").GetBoolean().Should().BeTrue();
            }

            // 5. DeepLearning 分类标签翻转 + 有限测量值变为 NaN 必须双双检出并判 failed
            tools.SetFlowDraft(
                """[{"alias":"acq","operatorType":"ImageAcquisition"},{"alias":"dl","operatorType":"DeepLearning"}]""",
                """[{"sourceNode":"acq","sourcePort":"Image","targetNode":"dl","targetPort":"Image"}]""");
            using (var dlDoc = JsonDocument.Parse(await tools.RunRobustnessCheck(
                scenariosJson: """[{"name":"color","steps":[{"type":"color_shift","hueShift":10}]}]""",
                sampleImageId: sample.ImageId,
                targetNodeRef: "dl")))
            {
                dlDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("fail");
                var c = dlDoc.RootElement.GetProperty("cases")[0];
                c.GetProperty("status").GetString().Should().Be("failed");
                c.GetProperty("decisionConsistent").GetBoolean().Should().BeFalse();
                var diff = c.GetProperty("diffSummary").GetString()!;
                diff.Should().Contain("TopClassLabel");
                diff.Should().Contain("HueMean");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SandboxRunner_ShouldPreserveIsolatedRunVariableStateAcrossCommunicationWaves_WithoutPollutingGlobal()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var variableContext = new VariableContext();
            var executors = new IOperatorExecutor[]
            {
                new CycleCounterOperator(NullLogger<CycleCounterOperator>.Instance, variableContext),
                new ResultJudgmentOperator(NullLogger<ResultJudgmentOperator>.Instance),
                new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, variableContext),
                new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, variableContext)
            };

            using var rawEngine = new FlowExecutionService(executors, NullLogger<FlowExecutionService>.Instance, variableContext);
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var tcpProfile = new TcpCommunicationProfile
            {
                Id = "tcp-1",
                Name = "LineTcp",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "10.0.0.10",
                RemotePort = 5000,
                AllowedOperations = [TcpCommunicationProfile.OperationSendAndReceive, TcpCommunicationProfile.OperationSendOnly]
            };
            var tcpResolved = ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Allow(
                new ResolvedTcpExecutionResource("tcp-1", tcpProfile));
            var profileResolver = Substitute.For<IExecutionResourceProfileResolver>();
            profileResolver.ResolveTcp("tcp-1").Returns(tcpResolved);
            profileResolver.ResolveTcp("tcp-1", Arg.Any<string?>()).Returns(tcpResolved);

            // Wave 1: CycleCounter(Increment) + VariableWrite(Run) -> ResultJudgment -> Managed TcpCommunication(Dry-Run) -> Wave 2: VariableRead(Run) + VariableWrite(Run)
            var flow = new OperatorFlow("multi-wave-state-continuity");
            var cycleOp = factory.CreateOperator(OperatorType.CycleCounter, "循环计数", 0, 0);
            cycleOp.UpdateParameter("Action", "Increment");

            var judgeOp = factory.CreateOperator(OperatorType.ResultJudgment, "判定", 150, 0);
            judgeOp.UpdateParameter("Condition", "GreaterThan");
            judgeOp.UpdateParameter("ExpectValue", "0");

            var writeBeforeTcp = factory.CreateOperator(OperatorType.VariableWrite, "波次1写变量", 150, 120);
            writeBeforeTcp.UpdateParameter("Scope", "Run");
            writeBeforeTcp.UpdateParameter("VariableName", "wave_token");
            writeBeforeTcp.UpdateParameter("DataType", "String");
            writeBeforeTcp.UpdateParameter("UseInputValue", false);
            writeBeforeTcp.UpdateParameter("StaticValue", "FROM_WAVE_1");

            var tcpOp = factory.CreateOperator(OperatorType.TcpCommunication, "TCP发送", 300, 0);
            tcpOp.UpdateParameter("ProfileId", "tcp-1");
            tcpOp.UpdateParameter("Operation", "SendOnly");

            var writeAfterTcp = factory.CreateOperator(OperatorType.VariableWrite, "波次2写变量", 450, 0);
            writeAfterTcp.UpdateParameter("Scope", "Run");
            writeAfterTcp.UpdateParameter("VariableName", "after_tcp_flag");
            writeAfterTcp.UpdateParameter("DataType", "String");
            writeAfterTcp.UpdateParameter("UseInputValue", true);

            flow.AddOperator(cycleOp);
            flow.AddOperator(judgeOp);
            flow.AddOperator(writeBeforeTcp);
            flow.AddOperator(tcpOp);
            flow.AddOperator(writeAfterTcp);

            flow.AddConnection(new OperatorConnection(
                cycleOp.Id, cycleOp.OutputPorts.First(p => p.Name == "CycleCount").Id,
                judgeOp.Id, judgeOp.InputPorts.First(p => p.Name == "Value").Id));
            flow.AddConnection(new OperatorConnection(
                judgeOp.Id, judgeOp.OutputPorts.First(p => p.Name == "JudgmentResult").Id,
                tcpOp.Id, tcpOp.InputPorts.First(p => p.Name == "Data").Id));
            flow.AddConnection(new OperatorConnection(
                tcpOp.Id, tcpOp.OutputPorts.First(p => p.Name == "Response").Id,
                writeAfterTcp.Id, writeAfterTcp.InputPorts.First(p => p.Name == "Value").Id));

            var state = new AgentV2SessionState(tempDir);
            var samplePath = Path.Combine(tempDir, "dummy.png");
            await File.WriteAllBytesAsync(samplePath, [137, 80, 78, 71]);

            var runner = new AgentV2SandboxRunner(governedExec, profileResolver, executors);
            var record = await runner.RunAsync(state, flow, samplePath, enqueueVisualObservation: false);

            record.IsSuccess.Should().BeTrue(record.ErrorMessage);
            record.Nodes.First(n => n.NodeId == cycleOp.Id).Outputs["CycleCount"].Should().Be(1L);
            // Wave 2 的 VariableWrite 必须延续 Wave 1 的隔离 CycleCount=1，而非被重置为 0
            record.Nodes.First(n => n.NodeId == writeAfterTcp.Id).Outputs["CycleCount"].Should().Be(1L);

            // 全局上下文保持 0 污染
            variableContext.CycleCount.Should().Be(0);
            variableContext.Contains("wave_token").Should().BeFalse();
            variableContext.Contains("after_tcp_flag").Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SandboxRunner_ShouldExecuteRunScopeStateWriteInIsolation_WithoutPollutingGlobalVariableContext()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var variableContext = new VariableContext();
            variableContext.CycleCount.Should().Be(0);
            variableContext.Contains("sandbox_run_var").Should().BeFalse();

            var executors = new IOperatorExecutor[]
            {
                new CycleCounterOperator(NullLogger<CycleCounterOperator>.Instance, variableContext),
                new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, variableContext),
                new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, variableContext)
            };
            using var rawEngine = new FlowExecutionService(executors, NullLogger<FlowExecutionService>.Instance, variableContext);
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("sandbox-state-write-clean");
            var cycleOp = factory.CreateOperator(OperatorType.CycleCounter, "循环计数", 0, 0);
            cycleOp.UpdateParameter("Action", "Increment");

            var writeOp = factory.CreateOperator(OperatorType.VariableWrite, "写入运行变量", 200, 0);
            writeOp.UpdateParameter("Scope", "Run");
            writeOp.UpdateParameter("VariableName", "sandbox_run_var");
            writeOp.UpdateParameter("DataType", "Int");
            writeOp.UpdateParameter("UseInputValue", false);
            writeOp.UpdateParameter("StaticValue", "7");

            var incOp = factory.CreateOperator(OperatorType.VariableIncrement, "递增运行变量", 400, 0);
            incOp.UpdateParameter("Scope", "Run");
            incOp.UpdateParameter("VariableName", "sandbox_inc_var");
            incOp.UpdateParameter("Delta", 3);

            flow.AddOperator(cycleOp);
            flow.AddOperator(writeOp);
            flow.AddOperator(incOp);

            var state = new AgentV2SessionState(tempDir);
            var samplePath = Path.Combine(tempDir, "dummy.png");
            await File.WriteAllBytesAsync(samplePath, [137, 80, 78, 71]);

            var runner = new AgentV2SandboxRunner(governedExec, executors: executors);
            var record = await runner.RunAsync(state, flow, samplePath, enqueueVisualObservation: false);

            record.IsSuccess.Should().BeTrue(record.ErrorMessage);
            record.SkippedSideEffectNodes.Should().BeEmpty();
            record.Nodes.First(n => n.NodeId == cycleOp.Id).Outputs["CycleCount"].Should().Be(1L);
            record.Nodes.First(n => n.NodeId == writeOp.Id).Outputs["Value"].Should().Be(7L);
            record.Nodes.First(n => n.NodeId == incOp.Id).Outputs["NewValue"].Should().Be(3L);

            // 核心安全断言：SandboxDraft 独立 AsyncLocal 作用域绝不污染全局 IVariableContext
            variableContext.CycleCount.Should().Be(0);
            variableContext.Contains("sandbox_run_var").Should().BeFalse();
            variableContext.Contains("sandbox_inc_var").Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OpenCvPerturbationBackend_ShouldApplyAll13DeterministicPrimitives_OnWindowsRuntime()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var canvas = new Mat(120, 160, MatType.CV_8UC3, new Scalar(120, 100, 80));
        Cv2.Rectangle(canvas, new OpenCvSharp.Rect(40, 30, 60, 50), new Scalar(220, 180, 60), -1);
        Cv2.Circle(canvas, new OpenCvSharp.Point(110, 70), 18, new Scalar(40, 200, 210), -1);
        Cv2.ImEncode(".png", canvas, out var srcBytes);

        var testSteps = new (string Type, string ParamsJson)[]
        {
            ("brightness_contrast", """{"alpha":1.15,"beta":18}"""),
            ("gamma", """{"gamma":1.4}"""),
            ("lighting_gradient", """{"direction":"diagonal","strength":-0.35}"""),
            ("glare", """{"xRatio":0.5,"yRatio":0.5,"radiusRatio":0.2,"intensity":100}"""),
            ("translate_rotate_scale", """{"dx":8,"dy":-6,"angleDeg":3.5,"scale":1.04}"""),
            ("perspective", """{"direction":"tilt","strength":0.06}"""),
            ("gaussian_blur", """{"kernelSize":5,"sigma":1.2}"""),
            ("motion_blur", """{"length":9,"angleDeg":20}"""),
            ("gaussian_noise", """{"sigma":8,"seed":123}"""),
            ("salt_pepper", """{"density":0.02,"seed":123}"""),
            ("occlusion", """{"xRatio":0.3,"yRatio":0.3,"wRatio":0.15,"hRatio":0.15,"fill":"black"}"""),
            ("color_shift", """{"hueShift":12,"satScale":1.2,"valScale":0.9}"""),
            ("jpeg_compress", """{"quality":40}""")
        };

        testSteps.Select(x => x.Type).Should().BeEquivalentTo(OpenCvImagePerturbationBackend.SupportedPrimitiveNames);

        foreach (var (type, json) in testSteps)
        {
            using var doc = JsonDocument.Parse(json);
            var dict = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.OrdinalIgnoreCase);
            var step = new AgentV2PerturbationStep(type, null, dict);

            var out1 = OpenCvImagePerturbationBackend.Instance.ApplyPrimitive(srcBytes, step);
            var out2 = OpenCvImagePerturbationBackend.Instance.ApplyPrimitive(srcBytes, step);
            out1.Should().NotBeEmpty($"{type} 必须产出有效图像字节");
            out1.Should().Equal(out2, $"{type} 必须具备确定性可复现输出");

            using var decoded = Cv2.ImDecode(out1, ImreadModes.Color);
            decoded.Empty().Should().BeFalse($"{type} 输出必须是合法解码图像");
            decoded.Width.Should().Be(160);
            decoded.Height.Should().Be(120);
        }
    }

    [Fact]
    public void SandboxRunner_ShouldClassifyWave1OverlayOperatorsAsRenderedOverlay()
    {
        var expectedOverlayOps = new[]
        {
            OperatorType.ArcCaliper,
            OperatorType.GeometricFitting,
            OperatorType.GeometricTolerance,
            OperatorType.Measurement,
            OperatorType.MinEnclosingGeometry,
            OperatorType.PhaseClosure
        };

        foreach (var opType in expectedOverlayOps)
        {
            var (role, _) = AgentV2SandboxRunner.ClassifyOutputImage(opType, "Image");
            role.Should().Be(AgentV2ImageRole.RenderedOverlay, $"{opType} 将检测标注直接绘制在 Image 输出图上");
        }
    }

    [Fact]
    public async Task RunRobustnessCheck_ShouldIgnoreDiagnosticResidualAndUncertaintyDriftWhenPrimaryMetricIsStable()
    {
        var tempDir = CreateTempDir();
        try
        {
            var factory = new OperatorFactory();
            var state = new AgentV2SessionState(tempDir);
            RegisterMockSample(state, tempDir, "upload_caliper", "caliper.png", Encoding.UTF8.GetBytes("BASE_CALIPER"));
            var stubBackend = new StubPerturbationBackend();

            var executionService = Substitute.For<IFlowExecutionService>();
            executionService.ClearDebugCacheAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
            executionService.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var snapshot = call.Arg<ExecutionSnapshot>();
                    var flow = snapshot.CreateExecutionFlow();
                    var inputData = call.Arg<Dictionary<string, object>?>();
                    var imgTag = inputData != null && inputData.TryGetValue("Image", out var imgObj) && imgObj is byte[] raw
                        ? Encoding.UTF8.GetString(raw)
                        : string.Empty;
                    var isPerturbed = imgTag.Contains("PERTURB", StringComparison.OrdinalIgnoreCase);

                    var nodeResults = new List<OperatorDebugResult>();
                    foreach (var op in flow.GetExecutionOrder())
                    {
                        var outputs = op.Type switch
                        {
                            OperatorType.ImageAcquisition => new Dictionary<string, object> { ["Image"] = new byte[32] },
                            OperatorType.CaliperTool => new Dictionary<string, object>
                            {
                                ["Width"] = isPerturbed ? 46.70 : 46.66, // 仅 0.08% 业务漂移
                                ["PairCount"] = 1,
                                ["FitResidual"] = isPerturbed ? 35.0 : 12.0, // 诊断残差变化 +191%
                                ["UncertaintyPx"] = isPerturbed ? 0.65 : 0.25, // 诊断不确定度变化 +160%
                                ["Confidence"] = isPerturbed ? 0.60 : 1.0
                            },
                            _ => new Dictionary<string, object>()
                        };
                        nodeResults.Add(new OperatorDebugResult
                        {
                            OperatorId = op.Id,
                            OperatorName = op.Name,
                            IsSuccess = true,
                            ExecutionTimeMs = 5,
                            OutputData = outputs
                        });
                    }

                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugOperatorResults = nodeResults
                    });
                });

            var draftBuilder = new AgentV2FlowDraftBuilder(factory);
            var sandbox = new AgentV2SandboxRunner(executionService);
            var tools = new AgentV2VisionTools(factory, draftBuilder, sandbox, state, perturbationBackend: stubBackend);

            var nodesJson = """
                [
                  { "alias": "acq", "operatorType": "ImageAcquisition" },
                  { "alias": "caliper", "operatorType": "CaliperTool" }
                ]
                """;
            var connsJson = """[{ "sourceNode": "acq", "sourcePort": "Image", "targetNode": "caliper", "targetPort": "Image" }]""";
            using (var draftDoc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson, "caliper_rob")))
            {
                draftDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            var scenariosJson = """[{"name":"blur_noise","steps":[{"type":"gaussian_noise","sigma":6}]}]""";
            var robJson = await tools.RunRobustnessCheck(scenariosJson: scenariosJson);
            using var robDoc = JsonDocument.Parse(robJson);
            robDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            robDoc.RootElement.GetProperty("overallVerdict").GetString().Should().Be("pass");
            robDoc.RootElement.GetProperty("passRate").GetString().Should().Be("1/1");
            robDoc.RootElement.GetProperty("cases")[0].GetProperty("maxRelativeDriftPct").GetDouble().Should().BeLessThan(1.0);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
