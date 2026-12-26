using System.Text.Json;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Cameras;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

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
public sealed class AgentV2DeviceAndTopologyTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cv-agent-v2-phase2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 忽略临时目录清理异常
        }
    }

    private static CameraManager CreateConfiguredCameraManager()
    {
        var manager = new CameraManager(
            NullLoggerFactory.Instance,
            static (_, _) => null,
            static () => []);
        manager.LoadBindings(
            [
                new CameraBindingConfig
                {
                    Id = "cam-top",
                    DisplayName = "顶视定位相机",
                    Description = "产线主工位顶部高拍相机",
                    SerialNumber = "SN-TOP-SECRET-999",
                    IpAddress = "10.20.30.40",
                    IsEnabled = true,
                    TriggerMode = "Hardware",
                    PixelFormat = "RGB8",
                    SerialPhotoelectricPortName = "COM7"
                },
                new CameraBindingConfig
                {
                    Id = "cam-disabled",
                    DisplayName = "停用侧视相机",
                    Description = "备用工位停用中",
                    SerialNumber = "SN-DISABLED-888",
                    IpAddress = "10.20.30.41",
                    IsEnabled = false
                }
            ],
            activeCameraId: "cam-top");
        return manager;
    }

    private static AppConfig CreateIndustrialAppConfig()
    {
        var config = new AppConfig();
        config.ExecutionResources.PlcProfiles =
        [
            new PlcExecutionResourceProfile
            {
                Id = "plc-mb-1",
                Name = "一号线 Modbus PLC",
                Description = "负责拍照触发与 NG 剔除回写",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.ModbusTcp,
                Host = "192.168.50.10",
                Port = 502,
                UnitId = 1,
                ByteOrder = "ABCD",
                AllowSandboxLiveTest = false,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "100",
                        Name = "判定结果回写字",
                        Description = "1=OK, 0=NG",
                        DataType = "Int16",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 2,
                        AllowedFunctionCodes = ["ReadHolding", "WriteSingle", "WriteMultiple"]
                    },
                    new PlcExecutionResourceBinding
                    {
                        Address = "200",
                        Name = "工位到位触发字",
                        Description = "1=允许触发拍照",
                        DataType = "Int16",
                        CanRead = true,
                        CanWrite = false,
                        MaxElementCount = 1,
                        AllowedFunctionCodes = ["ReadHolding"]
                    }
                ]
            }
        ];
        config.ExecutionResources.TcpProfiles =
        [
            new TcpCommunicationProfile
            {
                Id = "tcp-mes-1",
                Name = "MES 条码上报服务",
                Description = "接收检测结果 ASCII 报文",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "192.168.50.20",
                RemotePort = 9100,
                Encoding = "UTF8",
                FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
                Delimiter = "\\r\\n",
                StripDelimiter = true,
                AllowedOperations = ["SendOnly", "SendAndReceive"],
                SampleResponse = "ACK_OK",
                AllowSandboxLiveTest = false
            }
        ];
        return config;
    }

    private static (
        AgentV2VisionTools Tools,
        AgentV2SessionState State,
        IOperatorFactory Factory,
        CameraManager CameraManager,
        List<AgentV2ProgressEvent> Events) CreateHarness(string tempDir, bool includeDeviceCatalog = true)
    {
        var cameraManager = CreateConfiguredCameraManager();
        var appConfig = CreateIndustrialAppConfig();

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(appConfig);
        var resourceResolver = new ServerExecutionResourceProfileResolver(configService);

        var commService = Substitute.For<ICommunicationProfileService>();
        commService.GetProfilesAsync(Arg.Any<CancellationToken>()).Returns(
            new CommunicationProfilesSnapshot(
                IsHealthy: true,
                ErrorCode: null,
                ErrorMessage: null,
                Revision: 1,
                PlcProfiles: appConfig.ExecutionResources.PlcProfiles,
                TcpProfiles: appConfig.ExecutionResources.TcpProfiles,
                SerialProfiles: Array.Empty<SerialExecutionResourceProfile>()));

        var deviceCatalog = includeDeviceCatalog
            ? new AgentV2DeviceCatalogProvider(commService, cameraManager)
            : null;

        var factory = new OperatorFactory();
        var executors = new IOperatorExecutor[]
        {
            new ImageAcquisitionOperator(NullLogger<ImageAcquisitionOperator>.Instance, cameraManager),
            new GaussianBlurOperator(NullLogger<GaussianBlurOperator>.Instance),
            new MorphologicalOperationOperator(NullLogger<MorphologicalOperationOperator>.Instance),
            new BlobDetectionOperator(NullLogger<BlobDetectionOperator>.Instance),
            new ResultJudgmentOperator(NullLogger<ResultJudgmentOperator>.Instance),
            new ModbusCommunicationOperator(NullLogger<ModbusCommunicationOperator>.Instance, resourceResolver),
            new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, Substitute.For<ITcpDeviceManager>(), resourceResolver)
        };

        var flowLinter = new FlowLinter();
        var executionService = Substitute.For<IFlowExecutionService>();
        var state = new AgentV2SessionState(tempDir);
        var events = new List<AgentV2ProgressEvent>();
        Func<string, (bool Valid, string? Error)>? validateCameraBinding = deviceCatalog != null
            ? deviceCatalog.ValidateCameraBinding
            : null;
        var draftBuilder = new AgentV2FlowDraftBuilder(
            factory,
            executors,
            flowLinter,
            validateCameraBinding);
        var tools = new AgentV2VisionTools(
            factory,
            draftBuilder,
            new AgentV2SandboxRunner(executionService),
            state,
            ev => events.Add(ev),
            deviceCatalogProvider: deviceCatalog);

        return (tools, state, factory, cameraManager, events);
    }

    [Fact]
    public async Task CreateAITools_ShouldRegisterNineTools_AndListConfiguredDevicesShouldFallbackWhenCatalogNull()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, _, _, cameraManager, events) = CreateHarness(tempDir, includeDeviceCatalog: false);
            using var cameraScope = cameraManager;

            var aiTools = tools.CreateAITools();
            aiTools.Should().HaveCount(11);
            aiTools.Select(t => t.Name).Should().Contain(
            [
                "SearchOperators",
                "GetOperatorSpec",
                "GetFlowDesignPatterns",
                "ListConfiguredDevices",
                "GetCurrentFlow",
                "SetFlowDraft",
                "EditFlowTopology",
                "PatchNodeParameters",
                "RunFlowOnImage",
                "RunRobustnessCheck",
                "InspectNodeImage"
            ]);

            var json = await tools.ListConfiguredDevices("all");
            using var doc = JsonDocument.Parse(json);
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("deviceType").GetString().Should().Be("all");
            doc.RootElement.GetProperty("cameras").GetArrayLength().Should().Be(0);
            doc.RootElement.GetProperty("plcProfiles").GetArrayLength().Should().Be(0);
            doc.RootElement.GetProperty("tcpProfiles").GetArrayLength().Should().Be(0);
            doc.RootElement.GetProperty("message").GetString().Should().Contain("未注入设备目录服务");

            events.Should().Contain(e => e.Kind == "tool_call" && e.Message.Contains("list_configured_devices"));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task ListConfiguredDevices_ShouldReturnSanitizedCameraPlcTcp_AndPreserveCameraDescriptionThroughCameraManager()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, _, _, cameraManager, events) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            // 验证 CameraManager.LoadBindings + NormalizeBindings 修复后不再丢弃 Description
            var storedBindings = cameraManager.GetBindings();
            storedBindings.Single(b => b.Id == "cam-top").Description.Should().Be("产线主工位顶部高拍相机");
            storedBindings.Single(b => b.Id == "cam-disabled").Description.Should().Be("备用工位停用中");

            var json = await tools.ListConfiguredDevices("all");
            events.Should().Contain(e => e.Kind == "tool_call" && e.Message.Contains("list_configured_devices"));

            // 脱敏断言：不暴露物理序列号、生产 IP、端口或串口路径
            json.Should().NotContain("SN-TOP-SECRET-999");
            json.Should().NotContain("10.20.30.40");
            json.Should().NotContain("COM7");
            json.Should().NotContain("192.168.50.10");
            json.Should().NotContain("192.168.50.20");
            json.Should().NotContain("9100");

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            root.GetProperty("success").GetBoolean().Should().BeTrue();

            var cameras = root.GetProperty("cameras");
            cameras.GetArrayLength().Should().Be(1);
            cameras[0].GetProperty("cameraId").GetString().Should().Be("cam-top");
            cameras[0].GetProperty("displayName").GetString().Should().Be("顶视定位相机");
            cameras[0].GetProperty("description").GetString().Should().Be("产线主工位顶部高拍相机");
            cameras[0].GetProperty("isConfigured").GetBoolean().Should().BeTrue();

            var plcs = root.GetProperty("plcProfiles");
            plcs.GetArrayLength().Should().Be(1);
            var plc = plcs[0];
            plc.GetProperty("profileId").GetString().Should().Be("plc-mb-1");
            plc.GetProperty("recommendedOperatorType").GetString().Should().Be("ModbusCommunication");
            var bindings = plc.GetProperty("bindings");
            bindings.GetArrayLength().Should().Be(2);
            bindings[0].GetProperty("address").GetString().Should().Be("100");
            bindings[0].GetProperty("name").GetString().Should().Be("判定结果回写字");
            bindings[0].GetProperty("description").GetString().Should().Be("1=OK, 0=NG");
            bindings[0].GetProperty("canWrite").GetBoolean().Should().BeTrue();

            var tcps = root.GetProperty("tcpProfiles");
            tcps.GetArrayLength().Should().Be(1);
            var tcp = tcps[0];
            tcp.GetProperty("profileId").GetString().Should().Be("tcp-mes-1");
            tcp.GetProperty("allowedOperations").EnumerateArray().Select(e => e.GetString())
                .Should().Equal("SendOnly", "SendAndReceive");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void GetOperatorSpec_ShouldExposeResourceKindAndSideEffects()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, _, _, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            using (var modbusDoc = JsonDocument.Parse(tools.GetOperatorSpec("ModbusCommunication")))
            {
                var root = modbusDoc.RootElement;
                root.GetProperty("found").GetBoolean().Should().BeTrue();
                root.GetProperty("sideEffects").EnumerateArray().Select(e => e.GetString())
                    .Should().Equal("NetworkRead");

                var parameters = root.GetProperty("parameters").EnumerateArray().ToList();
                var profileIdParam = parameters.Single(p => p.GetProperty("name").GetString() == "ProfileId");
                profileIdParam.GetProperty("resourceKind").GetString().Should().Be("plc_profile");

                var regAddrParam = parameters.Single(p => p.GetProperty("name").GetString() == "RegisterAddress");
                regAddrParam.GetProperty("resourceKind").GetString().Should().Be("plc_address");

                var timeoutParam = parameters.Single(p => p.GetProperty("name").GetString() == "TimeoutMs");
                timeoutParam.TryGetProperty("resourceKind", out _).Should().BeFalse("非资源参数不应输出空的 resourceKind 字段");
            }

            using (var tcpDoc = JsonDocument.Parse(tools.GetOperatorSpec("TcpCommunication")))
            {
                var root = tcpDoc.RootElement;
                root.GetProperty("sideEffects").EnumerateArray().Select(e => e.GetString())
                    .Should().Equal("NetworkWrite");
                var profileIdParam = root.GetProperty("parameters").EnumerateArray()
                    .Single(p => p.GetProperty("name").GetString() == "ProfileId");
                profileIdParam.GetProperty("resourceKind").GetString().Should().Be("tcp_profile");
            }

            using (var blobDoc = JsonDocument.Parse(tools.GetOperatorSpec("BlobAnalysis")))
            {
                blobDoc.RootElement.GetProperty("sideEffects").EnumerateArray().Select(e => e.GetString())
                    .Should().Equal("None");
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void SetFlowDraft_ShouldPassForValidCameraBlobJudgmentModbusWriteFlow()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, state, _, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            var nodesJson = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"blob","operatorType":"BlobAnalysis","parameters":{"MinArea":200}},
                  {"alias":"judge","operatorType":"ResultJudgment","parameters":{"Condition":"GreaterOrEqual","ExpectValue":"1"}},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"cam","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"},
                  {"sourceNode":"judge","sourcePort":"JudgmentValue","targetNode":"plc_out","targetPort":"Data"}
                ]
                """;

            using var doc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson, "工业闭环检测"));
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("operatorCount").GetInt32().Should().Be(4);
            doc.RootElement.GetProperty("connectionCount").GetInt32().Should().Be(3);
            state.CurrentFlow.Should().NotBeNull();
            state.CurrentFlow!.Operators.Should().HaveCount(4);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void SetFlowDraft_ShouldBlockInvalidBindingsRawEndpointsAndUnsafePlcWrite_WhileAllowingHeadPlcRead()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, _, _, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            // 1. 不存在的 CameraId 被拦截
            var missingCamNodes = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-nonexistent"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"}
                ]
                """;
            var simpleConn = """[{"sourceNode":"cam","sourcePort":"Image","targetNode":"blob","targetPort":"Image"}]""";
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(missingCamNodes, simpleConn)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("cam-nonexistent") && e.Contains("cam-top"));
            }

            // 2. 禁用的 CameraId 被拦截
            var disabledCamNodes = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-disabled"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"}
                ]
                """;
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(disabledCamNodes, simpleConn)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("cam-disabled") && e.Contains("禁用"));
            }

            // 3. 不存在的 PLC ProfileId 被拦截
            var missingPlcNodes = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-unknown","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            var guardedConns = """
                [
                  {"sourceNode":"cam","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"},
                  {"sourceNode":"judge","sourcePort":"JudgmentValue","targetNode":"plc_out","targetPort":"Data"}
                ]
                """;
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(missingPlcNodes, guardedConns)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("RESOURCE_PLC_PROFILE_NOT_FOUND"));
            }

            // 4. 裸 IP / Port 被拦截
            var rawIpPlcNodes = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","IpAddress":"192.168.50.10","Port":502,"FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(rawIpPlcNodes, guardedConns)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("IpAddress"));
                errs.Should().Contain(e => e != null && e.Contains("Port"));
            }

            // 5. 无 ResultJudgment / ConditionalBranch 裸连 PLC Write 触发 SAFETY_001 强阻断
            var unguardedWriteNodes = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            var unguardedWriteConns = """
                [
                  {"sourceNode":"cam","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"plc_out","targetPort":"Data"}
                ]
                """;
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(unguardedWriteNodes, unguardedWriteConns)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("SAFETY_001"));
            }

            // 6. 流程头部放只读 PLC Read 触发（无上游判定）不应被 SAFETY_001 误拦
            var headPlcReadNodes = """
                [
                  {"alias":"plc_trigger","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"ReadHolding","RegisterAddress":200,"RegisterCount":1}},
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            using (var doc = JsonDocument.Parse(tools.SetFlowDraft(headPlcReadNodes, guardedConns)))
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                doc.RootElement.GetProperty("operatorCount").GetInt32().Should().Be(5);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void EditFlowTopology_ShouldReplaceMiddleOperatorWhilePreservingHeadTailAndDecisionConfig_AndRollbackOnFailure()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, state, _, cameraManager, events) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            // 先构建：Camera -> Filtering -> BlobAnalysis -> ResultJudgment -> Modbus(Write)
            var initialNodes = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"flt","operatorType":"Filtering","parameters":{"KernelSize":7}},
                  {"alias":"blob","operatorType":"BlobAnalysis","parameters":{"MinArea":300}},
                  {"alias":"judge","operatorType":"ResultJudgment","parameters":{"Condition":"GreaterOrEqual","ExpectValue":"1"}},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            var initialConns = """
                [
                  {"sourceNode":"cam","sourcePort":"Image","targetNode":"flt","targetPort":"Image"},
                  {"sourceNode":"flt","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"},
                  {"sourceNode":"judge","sourcePort":"JudgmentValue","targetNode":"plc_out","targetPort":"Data"}
                ]
                """;

            using (var initDoc = JsonDocument.Parse(tools.SetFlowDraft(initialNodes, initialConns, "产线闭环")))
            {
                initDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            var flow = state.CurrentFlow!;
            var origCam = flow.Operators.Single(o => o.Id == state.AliasToNodeId["cam"]);
            var origJudge = flow.Operators.Single(o => o.Id == state.AliasToNodeId["judge"]);
            var origPlc = flow.Operators.Single(o => o.Id == state.AliasToNodeId["plc_out"]);

            // 设置自定义坐标、Metadata 与 DecisionConfiguration
            origCam.UpdatePosition(42.5, 88.5);
            origCam.Metadata = new Dictionary<string, object?> { ["station"] = "ST-01" };
            origPlc.UpdatePosition(1234.0, 567.0);
            origPlc.Metadata = new Dictionary<string, object?> { ["rack"] = "PLC-A" };
            var isOkPort = origJudge.OutputPorts.Single(p => p.Name == "IsOk");
            flow.DecisionConfiguration = new DecisionConfiguration
            {
                MissingDecisionPolicy = MissingDecisionPolicy.Invalid,
                FinalDecisionBinding = new FinalDecisionBinding
                {
                    SourceOperatorId = origJudge.Id,
                    SourceOutputPortId = isOkPort.Id,
                    SourceOutputName = isOkPort.Name,
                    DataType = DecisionValueType.Boolean,
                    Rule = DecisionInterpretationRule.Boolean,
                    TrueMeansOk = true
                }
            };

            var origCamId = origCam.Id;
            var origPlcId = origPlc.Id;
            var origJudgeId = origJudge.Id;

            events.Clear();

            // 1. 原子替换中间 Filtering 为 MorphologicalOperation，并顺便调整 blob.MinArea
            var editJson = """
                {
                  "removeNodes": ["flt"],
                  "addNodes": [
                    {
                      "alias": "morph",
                      "operatorType": "MorphologicalOperation",
                      "parameters": { "Operation": "Open", "KernelWidth": 5, "KernelHeight": 5 }
                    }
                  ],
                  "addConnections": [
                    { "sourceNode": "cam", "sourcePort": "Image", "targetNode": "morph", "targetPort": "Image" },
                    { "sourceNode": "morph", "sourcePort": "Image", "targetNode": "blob", "targetPort": "Image" }
                  ],
                  "updateParameters": {
                    "blob": { "MinArea": 450 }
                  }
                }
                """;

            using (var editDoc = JsonDocument.Parse(tools.EditFlowTopology(editJson)))
            {
                var root = editDoc.RootElement;
                root.GetProperty("success").GetBoolean().Should().BeTrue();
                root.GetProperty("addedAliases").EnumerateArray().Select(e => e.GetString()).Should().Equal("morph");
                root.GetProperty("removedAliases").EnumerateArray().Select(e => e.GetString()).Should().Equal("flt");
                root.GetProperty("operatorCount").GetInt32().Should().Be(5);
                root.GetProperty("connectionCount").GetInt32().Should().Be(4);
            }

            events.Should().Contain(e => e.Kind == "parameter_changed" && e.Message.Contains("MinArea"));
            events.Should().Contain(e => e.Kind == "flow_draft_updated");

            var updatedFlow = state.CurrentFlow!;
            var preservedCam = updatedFlow.Operators.Single(o => o.Id == state.AliasToNodeId["cam"]);
            var preservedPlc = updatedFlow.Operators.Single(o => o.Id == state.AliasToNodeId["plc_out"]);
            var preservedBlob = updatedFlow.Operators.Single(o => o.Id == state.AliasToNodeId["blob"]);

            // 头尾节点 GUID、坐标、参数与 Metadata 100% 保留
            preservedCam.Id.Should().Be(origCamId);
            preservedCam.Position.X.Should().Be(42.5);
            preservedCam.Position.Y.Should().Be(88.5);
            preservedCam.Parameters.Single(p => p.Name == "CameraId").GetValue().Should().Be("cam-top");
            preservedCam.Metadata.Should().ContainKey("station").WhoseValue.Should().Be("ST-01");

            preservedPlc.Id.Should().Be(origPlcId);
            preservedPlc.Position.X.Should().Be(1234.0);
            preservedPlc.Position.Y.Should().Be(567.0);
            preservedPlc.Parameters.Single(p => p.Name == "ProfileId").GetValue().Should().Be("plc-mb-1");
            preservedPlc.Parameters.Single(p => p.Name == "RegisterAddress").GetValue().Should().Be(100);
            preservedPlc.Metadata.Should().ContainKey("rack").WhoseValue.Should().Be("PLC-A");

            // DecisionConfiguration 100% 保留
            updatedFlow.DecisionConfiguration.Should().NotBeNull();
            updatedFlow.DecisionConfiguration!.MissingDecisionPolicy.Should().Be(MissingDecisionPolicy.Invalid);
            updatedFlow.DecisionConfiguration.FinalDecisionBinding.Should().NotBeNull();
            updatedFlow.DecisionConfiguration.FinalDecisionBinding!.SourceOperatorId.Should().Be(origJudgeId);
            updatedFlow.DecisionConfiguration.FinalDecisionBinding.SourceOutputPortId.Should().Be(isOkPort.Id);
            updatedFlow.DecisionConfiguration.FinalDecisionBinding.SourceOutputName.Should().Be("IsOk");

            // 中间算子已替换且参数变更已生效
            state.AliasToNodeId.Should().ContainKey("morph").And.NotContainKey("flt");
            preservedBlob.Parameters.Single(p => p.Name == "MinArea").GetValue().Should().Be(450);

            // 2. 非法编辑失败时原草稿零污染回滚（移除 judge 直连 plc_out 触发 SAFETY_001，同时试图改动 blob.MinArea）
            var revBeforeFail = state.DraftBuildRevision;
            var mutationBeforeFail = state.FlowMutationRevision;
            var paramChangesBeforeFail = state.ParameterChanges.Count;
            var nodeIdsBeforeFail = updatedFlow.Operators.Select(o => o.Id).ToHashSet();

            var unsafeEditJson = """
                {
                  "removeNodes": ["judge"],
                  "addConnections": [
                    { "sourceNode": "blob", "sourcePort": "BlobCount", "targetNode": "plc_out", "targetPort": "Data" }
                  ],
                  "updateParameters": {
                    "blob": { "MinArea": 999 }
                  }
                }
                """;
            using (var failDoc = JsonDocument.Parse(tools.EditFlowTopology(unsafeEditJson)))
            {
                failDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = failDoc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("SAFETY_001"));
            }

            // 未知 JSON 字段也被 JsonUnmappedMemberHandling.Disallow 拒绝
            using (var badFieldDoc = JsonDocument.Parse(tools.EditFlowTopology("""{"unknownField":[]}""")))
            {
                badFieldDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
            }

            // 验证零污染回滚
            state.DraftBuildRevision.Should().Be(revBeforeFail);
            state.FlowMutationRevision.Should().Be(mutationBeforeFail);
            state.ParameterChanges.Should().HaveCount(paramChangesBeforeFail);
            state.CurrentFlow!.Operators.Select(o => o.Id).ToHashSet().Should().BeEquivalentTo(nodeIdsBeforeFail);
            state.AliasToNodeId.Should().ContainKey("judge");
            state.CurrentFlow.Operators.Single(o => o.Id == state.AliasToNodeId["blob"])
                .Parameters.Single(p => p.Name == "MinArea").GetValue().Should().Be(450);
            state.CurrentFlow.DecisionConfiguration!.FinalDecisionBinding!.SourceOperatorId.Should().Be(origJudgeId);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void GetCurrentFlow_ShouldReturnDecisionConfigurationSummaryAndIsIoNodeFlags()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, state, _, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            var nodesJson = """
                [
                  {"alias":"cam","operatorType":"ImageAcquisition","parameters":{"SourceType":"Camera","CameraId":"cam-top"}},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"cam","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"},
                  {"sourceNode":"judge","sourcePort":"JudgmentValue","targetNode":"plc_out","targetPort":"Data"}
                ]
                """;

            using (var setDoc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson)))
            {
                setDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            }

            var flow = state.CurrentFlow!;
            var judgeOp = flow.Operators.Single(o => o.Id == state.AliasToNodeId["judge"]);
            var isOkPort = judgeOp.OutputPorts.Single(p => p.Name == "IsOk");
            flow.DecisionConfiguration = new DecisionConfiguration
            {
                MissingDecisionPolicy = MissingDecisionPolicy.NotApplicable,
                FinalDecisionBinding = new FinalDecisionBinding
                {
                    SourceOperatorId = judgeOp.Id,
                    SourceOutputPortId = isOkPort.Id,
                    SourceOutputName = isOkPort.Name,
                    DataType = DecisionValueType.Boolean,
                    Rule = DecisionInterpretationRule.Boolean,
                    TrueMeansOk = true
                }
            };

            using var doc = JsonDocument.Parse(tools.GetCurrentFlow());
            var root = doc.RootElement;
            root.GetProperty("hasFlow").GetBoolean().Should().BeTrue();
            root.GetProperty("hasDecisionConfiguration").GetBoolean().Should().BeTrue();

            var decisionCfg = root.GetProperty("decisionConfiguration");
            decisionCfg.GetProperty("sourceNode").GetString().Should().Be("judge");
            decisionCfg.GetProperty("sourcePort").GetString().Should().Be("IsOk");
            decisionCfg.GetProperty("missingDecisionPolicy").GetString().Should().Be("NotApplicable");

            var nodesByAlias = root.GetProperty("nodes").EnumerateArray()
                .ToDictionary(n => n.GetProperty("alias").GetString()!, n => n);
            nodesByAlias["cam"].GetProperty("isIoNode").GetBoolean().Should().BeTrue();
            nodesByAlias["blob"].GetProperty("isIoNode").GetBoolean().Should().BeFalse();
            nodesByAlias["judge"].GetProperty("isIoNode").GetBoolean().Should().BeFalse();
            nodesByAlias["plc_out"].GetProperty("isIoNode").GetBoolean().Should().BeTrue();

            // 额外验证无 FinalDecisionBinding 与纯文件占位 ImageAcquisition 的表现
            flow.DecisionConfiguration = null;
            using var fileOnlyDoc = JsonDocument.Parse(tools.SetFlowDraft(
                """[{"alias":"acq_file","operatorType":"ImageAcquisition"}]""",
                "[]"));
            fileOnlyDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

            using var flow2Doc = JsonDocument.Parse(tools.GetCurrentFlow());
            flow2Doc.RootElement.GetProperty("decisionConfiguration").ValueKind.Should().Be(JsonValueKind.Null);
            flow2Doc.RootElement.GetProperty("nodes")[0].GetProperty("isIoNode").GetBoolean().Should().BeFalse();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void EditFlowTopology_WithDisabledUncheckedPlcWriteNode_ShouldNotBlockUnrelatedEdits()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, state, factory, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            var flow = new OperatorFlow("ImportedWithDisabledWrite");
            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "采图", 0, 0);
            var blob = factory.CreateOperator(OperatorType.BlobAnalysis, "斑点分析", 150, 0);
            var disabledWrite = factory.CreateOperator(OperatorType.ModbusCommunication, "已禁用写节点", 300, 0);
            disabledWrite.UpdateParameter("ProfileId", "plc-mb-1");
            disabledWrite.UpdateParameter("FunctionCode", "WriteSingle");
            disabledWrite.UpdateParameter("RegisterAddress", 100);
            disabledWrite.UpdateParameter("WriteValue", "1");
            disabledWrite.Disable();

            flow.AddOperator(acq);
            flow.AddOperator(blob);
            flow.AddOperator(disabledWrite);
            flow.AddConnection(new OperatorConnection(
                acq.Id,
                acq.OutputPorts.Single(p => p.Name == "Image").Id,
                blob.Id,
                blob.InputPorts.Single(p => p.Name == "Image").Id));
            flow.AddConnection(new OperatorConnection(
                blob.Id,
                blob.OutputPorts.Single(p => p.Name == "BlobCount").Id,
                disabledWrite.Id,
                disabledWrite.InputPorts.Single(p => p.Name == "Data").Id));

            state.CurrentFlow = flow;
            state.AliasToNodeId["acq"] = acq.Id;
            state.NodeIdToAlias[acq.Id] = "acq";
            state.AliasToNodeId["blob"] = blob.Id;
            state.NodeIdToAlias[blob.Id] = "blob";
            state.AliasToNodeId["disabled_plc"] = disabledWrite.Id;
            state.NodeIdToAlias[disabledWrite.Id] = "disabled_plc";

            var editJson = """
                {
                  "updateParameters": {
                    "blob": { "MinArea": 320 }
                  }
                }
                """;
            using var doc = JsonDocument.Parse(tools.EditFlowTopology(editJson));
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(doc.RootElement.GetRawText());
            state.CurrentFlow.Operators.Single(o => o.Id == blob.Id)
                .Parameters.Single(p => p.Name == "MinArea").GetValue().Should().Be(320);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void PatchNodeParameters_ConvertingUnguardedPlcReadToWrite_ShouldBeBlockedBySafety001AndPreserveOriginalParam()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, state, _, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            // 先建一个合法的无前置守护只读 PLC 节点（plc-mb-1 地址 100 同时授权读和写）
            var nodesJson = """
                [
                  {"alias":"plc_node","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"ReadHolding","RegisterAddress":100}},
                  {"alias":"acq","operatorType":"ImageAcquisition"}
                ]
                """;
            using (var setDoc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, "[]")))
            {
                setDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(setDoc.RootElement.GetRawText());
            }

            // 尝试通过 PatchNodeParameters 把它改成无守护的 WriteSingle，应触发 SAFETY_001 强阻断并保留原 ReadHolding
            using (var patchDoc = JsonDocument.Parse(tools.PatchNodeParameters(
                "plc_node",
                """{"FunctionCode":"WriteSingle","WriteValue":"1"}""")))
            {
                patchDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                var errs = patchDoc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
                errs.Should().Contain(e => e != null && e.Contains("SAFETY_001"));
            }

            var plcOp = state.CurrentFlow!.Operators.Single(o => o.Id == state.AliasToNodeId["plc_node"]);
            plcOp.Parameters.Single(p => p.Name == "FunctionCode").GetValue()?.ToString().Should().Be("ReadHolding");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void SetFlowDraft_ResultJudgmentThroughStringFormatOrTypeConvertToCommWrite_ShouldBeAllowed()
    {
        var tempDir = CreateTempDir();
        try
        {
            var (tools, _, _, cameraManager, _) = CreateHarness(tempDir);
            using var cameraScope = cameraManager;

            var nodesJson = """
                [
                  {"alias":"acq","operatorType":"ImageAcquisition"},
                  {"alias":"blob","operatorType":"BlobAnalysis"},
                  {"alias":"judge","operatorType":"ResultJudgment"},
                  {"alias":"fmt","operatorType":"StringFormat","parameters":{"Template":"RES,{0}"}},
                  {"alias":"tcp_out","operatorType":"TcpCommunication","parameters":{"ProfileId":"tcp-mes-1","Operation":"SendOnly"}},
                  {"alias":"conv","operatorType":"TypeConvert"},
                  {"alias":"plc_out","operatorType":"ModbusCommunication","parameters":{"ProfileId":"plc-mb-1","FunctionCode":"WriteSingle","RegisterAddress":100,"WriteValue":"1"}}
                ]
                """;
            var connsJson = """
                [
                  {"sourceNode":"acq","sourcePort":"Image","targetNode":"blob","targetPort":"Image"},
                  {"sourceNode":"blob","sourcePort":"BlobCount","targetNode":"judge","targetPort":"Value"},
                  {"sourceNode":"judge","sourcePort":"JudgmentValue","targetNode":"fmt","targetPort":"Arg1"},
                  {"sourceNode":"fmt","sourcePort":"Result","targetNode":"tcp_out","targetPort":"Data"},
                  {"sourceNode":"judge","sourcePort":"JudgmentValue","targetNode":"conv","targetPort":"Input"},
                  {"sourceNode":"conv","sourcePort":"Output","targetNode":"plc_out","targetPort":"Data"}
                ]
                """;

            using var doc = JsonDocument.Parse(tools.SetFlowDraft(nodesJson, connsJson));
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(doc.RootElement.GetRawText());
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }
}
