using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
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
public sealed class AgentV2SandboxCommunicationTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cv-agent-v2-comm-sandbox", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 忽略临时目录清理异常
        }
    }

    private static async Task<string> CreateDummySampleFileAsync(string dir, string name = "sample.png", string content = "IMG_OK")
    {
        var path = Path.Combine(dir, name);
        // 保持 <= 16 字节以跳过原生 OpenCV Cv2.ImDecode，纯托管运行
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content));
        return path;
    }

    private static IExecutionResourceProfileResolver CreateResolver(
        List<PlcExecutionResourceProfile>? plcProfiles = null,
        List<TcpCommunicationProfile>? tcpProfiles = null)
    {
        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles = plcProfiles ?? [],
                TcpProfiles = tcpProfiles ?? []
            }
        };
        config.Normalize();
        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        return new ServerExecutionResourceProfileResolver(configService);
    }

    private static PlcExecutionResourceProfile CreateModbusProfile(string id = "mb-line1", bool allowLive = false) => new()
    {
        Id = id,
        Name = "一号线 Modbus PLC",
        Enabled = true,
        Protocol = ExecutionPlcProtocols.ModbusTcp,
        Host = "127.0.0.1",
        Port = 5020,
        UnitId = 1,
        ByteOrder = "ABCD",
        AllowSandboxLiveTest = allowLive,
        Bindings =
        [
            new PlcExecutionResourceBinding
            {
                Address = "10",
                Name = "检测总结果",
                DataType = "Int16",
                CanRead = true,
                CanWrite = true,
                MaxElementCount = 2,
                AllowedFunctionCodes = ["ReadHolding", "WriteSingle", "WriteMultiple"]
            },
            new PlcExecutionResourceBinding
            {
                Address = "20",
                Name = "工位配方号",
                DataType = "Int16",
                CanRead = true,
                CanWrite = false,
                MaxElementCount = 1,
                AllowedFunctionCodes = ["ReadHolding"]
            }
        ]
    };

    private static void RegisterAliases(AgentV2SessionState state, params (string Alias, Operator Op)[] items)
    {
        foreach (var (alias, op) in items)
        {
            state.AliasToNodeId[alias] = op.Id;
            state.NodeIdToAlias[op.Id] = alias;
        }
    }

    private static void ConnectByName(OperatorFlow flow, Operator src, string srcPortName, Operator dst, string dstPortName)
    {
        var srcPort = src.OutputPorts.First(p => string.Equals(p.Name, srcPortName, StringComparison.OrdinalIgnoreCase));
        var dstPort = dst.InputPorts.First(p => string.Equals(p.Name, dstPortName, StringComparison.OrdinalIgnoreCase));
        flow.AddConnection(new OperatorConnection(src.Id, srcPort.Id, dst.Id, dstPort.Id));
    }

    // ─── 1. OK / NG 双分支 Dry-Run 闭环 ─────────────────────────

    [Fact]
    public async Task RunAsync_ConditionalBranchOkAndNg_ShouldExecuteActiveBranchAndSkipInactiveBranch()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var factory = new OperatorFactory();
            var resolver = CreateResolver(plcProfiles: [CreateModbusProfile()]);

            var flow = new OperatorFlow("OK_NG_Modbus_Branch");
            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 0, 0);
            var judge = factory.CreateOperator(OperatorType.ResultJudgment, "结果判定", 100, 0);
            var branch = factory.CreateOperator(OperatorType.ConditionalBranch, "OK_NG分支", 200, 0);
            var mbOk = factory.CreateOperator(OperatorType.ModbusCommunication, "写OK结果", 300, -50);
            mbOk.UpdateParameter("ProfileId", "mb-line1");
            mbOk.UpdateParameter("RegisterAddress", 10);
            mbOk.UpdateParameter("FunctionCode", "WriteSingle");
            mbOk.UpdateParameter("WriteValue", "1");

            var mbNg = factory.CreateOperator(OperatorType.ModbusCommunication, "写NG结果", 300, 50);
            mbNg.UpdateParameter("ProfileId", "mb-line1");
            mbNg.UpdateParameter("RegisterAddress", 10);
            mbNg.UpdateParameter("FunctionCode", "WriteSingle");
            mbNg.UpdateParameter("WriteValue", "2");

            flow.AddOperator(acq);
            flow.AddOperator(judge);
            flow.AddOperator(branch);
            flow.AddOperator(mbOk);
            flow.AddOperator(mbNg);
            ConnectByName(flow, judge, "JudgmentValue", branch, "Value");
            ConnectByName(flow, branch, "True", mbOk, "Data");
            ConnectByName(flow, branch, "False", mbNg, "Data");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            state.IncrementFlowMutationRevision();
            RegisterAliases(state, ("acq", acq), ("judge", judge), ("branch", branch), ("mb_ok", mbOk), ("mb_ng", mbNg));

            var simulateOk = true;
            var stubExec = Substitute.For<IFlowExecutionService>();
            stubExec.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    cancellationToken: Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    var snap = callInfo.Arg<ExecutionSnapshot>();
                    var snapFlow = snap.CreateExecutionFlow();
                    // 沙盒中通讯节点必须已被禁用，零外部网络副作用
                    snapFlow.Operators.First(o => o.Id == mbOk.Id).IsEnabled.Should().BeFalse();
                    snapFlow.Operators.First(o => o.Id == mbNg.Id).IsEnabled.Should().BeFalse();
                    snap.CapabilityManifest.Capabilities.Should().Be(ExecutionSideEffect.None);

                    var branchOut = simulateOk
                        ? new Dictionary<string, object> { ["Result"] = true, ["True"] = 1, ["False"] = null! }
                        : new Dictionary<string, object> { ["Result"] = false, ["True"] = null!, ["False"] = 2 };

                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        ExecutionTimeMs = 12,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult { OperatorId = acq.Id, OperatorName = acq.Name, IsSuccess = true, ExecutionTimeMs = 2, OutputData = new() },
                            new OperatorDebugResult { OperatorId = judge.Id, OperatorName = judge.Name, IsSuccess = true, ExecutionTimeMs = 1, OutputData = new() { ["IsOk"] = simulateOk, ["JudgmentValue"] = simulateOk ? "1" : "0" } },
                            new OperatorDebugResult { OperatorId = branch.Id, OperatorName = branch.Name, IsSuccess = true, ExecutionTimeMs = 1, OutputData = branchOut },
                            new OperatorDebugResult { OperatorId = mbOk.Id, OperatorName = mbOk.Name, IsSuccess = true, ExecutionTimeMs = 0, OutputData = new() },
                            new OperatorDebugResult { OperatorId = mbNg.Id, OperatorName = mbNg.Name, IsSuccess = true, ExecutionTimeMs = 0, OutputData = new() }
                        ]
                    });
                });

            var runner = new AgentV2SandboxRunner(stubExec, resolver);

            // 1a. OK 分支运行：仅 True 分支执行 DryRun(1)，False 分支为 SkippedBranch
            simulateOk = true;
            var okRecord = await runner.RunAsync(state, flow, samplePath);
            okRecord.IsSuccess.Should().BeTrue();
            okRecord.SkippedSideEffectNodes.Should().BeEmpty();
            okRecord.CommunicationSimulations.Should().NotBeNull().And.HaveCount(2);

            var okTrueSim = okRecord.CommunicationSimulations!.Single(s => s.NodeAlias == "mb_ok");
            okTrueSim.Mode.Should().Be("DryRun");
            okTrueSim.IsSuccess.Should().BeTrue();
            okTrueSim.Direction.Should().Be("Write");
            okTrueSim.Target.Should().Be("10 (检测总结果)");
            okTrueSim.ResolvedValue.Should().Be("1");
            okTrueSim.EncodedPreview.Should().Be("Regs[10]: 0x0001 (Int16/ABCD)");

            var okFalseSim = okRecord.CommunicationSimulations!.Single(s => s.NodeAlias == "mb_ng");
            okFalseSim.Mode.Should().Be("SkippedBranch");
            okFalseSim.IsSuccess.Should().BeTrue();
            okFalseSim.ResolvedValue.Should().BeNull();
            okFalseSim.EncodedPreview.Should().BeNull();
            okFalseSim.Note.Should().Contain("条件分支未命中");

            state.HasUnverifiedDraftChanges.Should().BeFalse();

            // 1b. NG 分支运行：仅 False 分支执行 DryRun(2)，True 分支为 SkippedBranch
            simulateOk = false;
            var ngRecord = await runner.RunAsync(state, flow, samplePath);
            ngRecord.IsSuccess.Should().BeTrue();
            ngRecord.CommunicationSimulations.Should().NotBeNull().And.HaveCount(2);

            var ngTrueSim = ngRecord.CommunicationSimulations!.Single(s => s.NodeAlias == "mb_ok");
            ngTrueSim.Mode.Should().Be("SkippedBranch");
            ngTrueSim.IsSuccess.Should().BeTrue();
            ngTrueSim.ResolvedValue.Should().BeNull();

            var ngFalseSim = ngRecord.CommunicationSimulations!.Single(s => s.NodeAlias == "mb_ng");
            ngFalseSim.Mode.Should().Be("DryRun");
            ngFalseSim.IsSuccess.Should().BeTrue();
            ngFalseSim.ResolvedValue.Should().Be("2");
            ngFalseSim.EncodedPreview.Should().Be("Regs[10]: 0x0002 (Int16/ABCD)");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // ─── 2. 类型错误当场拦截（bool 直连 Int16 寄存器）───────────

    [Fact]
    public async Task RunAsync_BoolWiredToInt16PlcRegister_ShouldFailSandboxAndKeepDraftUnverified()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var factory = new OperatorFactory();
            var resolver = CreateResolver(plcProfiles: [CreateModbusProfile()]);

            using var rawEngine = new FlowExecutionService(
                [new StubManagedAcquisitionExecutor(), new ResultJudgmentOperator(NullLogger<ResultJudgmentOperator>.Instance)],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("Bool_To_Int16_TypeError");
            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 0, 0);
            var judge = factory.CreateOperator(OperatorType.ResultJudgment, "结果判定", 100, 0);
            judge.UpdateParameter("FieldName", "Score");
            judge.UpdateParameter("Condition", "Equal");
            judge.UpdateParameter("ExpectValue", "1");

            var mbBad = factory.CreateOperator(OperatorType.ModbusCommunication, "错写寄存器", 200, 0);
            mbBad.UpdateParameter("ProfileId", "mb-line1");
            mbBad.UpdateParameter("RegisterAddress", 10);
            mbBad.UpdateParameter("FunctionCode", "WriteSingle");

            flow.AddOperator(acq);
            flow.AddOperator(judge);
            flow.AddOperator(mbBad);
            // 故意将 bool 输出 IsOk 直连 Int16 寄存器写入端
            ConnectByName(flow, judge, "IsOk", mbBad, "Data");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            state.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_s1", 0, "user", Guid.Empty, "sample.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePath, 64, 64, "sample"));
            state.IncrementFlowMutationRevision();
            RegisterAliases(state, ("acq", acq), ("judge", judge), ("mb_bad", mbBad));

            var sandboxRunner = new AgentV2SandboxRunner(governedExec, resolver);
            var tools = new AgentV2VisionTools(factory, new AgentV2FlowDraftBuilder(factory), sandboxRunner, state);

            var json = await tools.RunFlowOnImage(sampleImageId: "img_s1");
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
            doc.RootElement.GetProperty("draftVerified").GetBoolean().Should().BeFalse();
            doc.RootElement.GetProperty("errorMessage").GetString().Should().Contain("mb_bad").And.Contain("布尔");

            var commSims = doc.RootElement.GetProperty("communicationSimulations");
            commSims.GetArrayLength().Should().Be(1);
            commSims[0].GetProperty("nodeAlias").GetString().Should().Be("mb_bad");
            commSims[0].GetProperty("mode").GetString().Should().Be("DryRun");
            commSims[0].GetProperty("isSuccess").GetBoolean().Should().BeFalse();
            commSims[0].GetProperty("errorMessage").GetString().Should().Contain("布尔");

            state.HasUnverifiedDraftChanges.Should().BeTrue();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // ─── 3. 前置读/触发节点 Mock 注入 + 修复入边断流 ─────────────

    [Fact]
    public async Task RunAsync_PreTriggerAndPlcRead_ShouldInjectMockInputsAndPreserveAcquisitionSampleImage()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir, "trig_sample.png", "TRIG_IMG");
            var factory = new OperatorFactory();
            var resolver = CreateResolver(plcProfiles: [CreateModbusProfile()]);

            var acquisitionExecutor = new StubManagedAcquisitionExecutor();
            using var rawEngine = new FlowExecutionService(
                [acquisitionExecutor, new ConditionalBranchOperator(NullLogger<ConditionalBranchOperator>.Instance)],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("PreTrigger_And_Read");
            var plcRead = factory.CreateOperator(OperatorType.ModbusCommunication, "读配方号", 0, 0);
            plcRead.UpdateParameter("ProfileId", "mb-line1");
            plcRead.UpdateParameter("RegisterAddress", 20);
            plcRead.UpdateParameter("FunctionCode", "ReadHolding");
            plcRead.UpdateParameter("RegisterCount", 1);

            var trig = factory.CreateOperator(OperatorType.TriggerModule, "拍照触发", 100, 0);
            trig.UpdateParameter("TriggerMode", "ExternalSignal");

            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 200, 0);

            var cond = factory.CreateOperator(OperatorType.ConditionalBranch, "配方校验", 200, 100);
            cond.UpdateParameter("Condition", "Equal");
            cond.UpdateParameter("CompareValue", "7");

            var condTrig = factory.CreateOperator(OperatorType.ConditionalBranch, "触发信号门控", 200, 200);
            condTrig.UpdateParameter("Condition", "IsTrue");

            flow.AddOperator(plcRead);
            flow.AddOperator(trig);
            flow.AddOperator(acq);
            flow.AddOperator(cond);
            flow.AddOperator(condTrig);

            // plc_read(Value) -> trig(Signal)，trig(Timestamp) -> acq(FilePath) 使 acq 存在上游入边
            // 同时 plc_read(Value) -> cond(Value)、trig(Triggered) -> cond_trig(Value) 验证前置节点输出穿透到阶段 B 主图
            ConnectByName(flow, plcRead, "Value", trig, "Signal");
            ConnectByName(flow, trig, "Timestamp", acq, "FilePath");
            ConnectByName(flow, plcRead, "Value", cond, "Value");
            ConnectByName(flow, trig, "Triggered", condTrig, "Value");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            state.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_trig", 0, "user", Guid.Empty, "trig_sample.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePath, 64, 64, "sample"));
            state.IncrementFlowMutationRevision();
            RegisterAliases(state, ("plc_read", plcRead), ("trig", trig), ("acq", acq), ("cond", cond), ("cond_trig", condTrig));

            var sandboxRunner = new AgentV2SandboxRunner(governedExec, resolver);
            var tools = new AgentV2VisionTools(factory, new AgentV2FlowDraftBuilder(factory), sandboxRunner, state);

            // 3a. 非法 mockIoInputsJson 应返回清晰错误
            using (var badMockDoc = JsonDocument.Parse(await tools.RunFlowOnImage(
                sampleImageId: "img_trig",
                mockIoInputsJson: "[1, 2, 3]")))
            {
                badMockDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                badMockDoc.RootElement.GetProperty("error").GetString().Should().Contain("mockIoInputsJson");
            }

            // 3b. 正常注入 mockIoInputsJson：前置读值 7 + 触发 true，且 ImageAcquisition 拿到样本图 + Timestamp 不断流
            var okJson = await tools.RunFlowOnImage(
                sampleImageId: "img_trig",
                mockIoInputsJson: """{"plc_read": 7, "trig": true}""");

            using var doc = JsonDocument.Parse(okJson);
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("draftVerified").GetBoolean().Should().BeTrue();

            acquisitionExecutor.LastReceivedTag.Should().Be("TRIG_IMG");

            var commSims = doc.RootElement.GetProperty("communicationSimulations");
            commSims.GetArrayLength().Should().Be(2);
            commSims[0].GetProperty("nodeAlias").GetString().Should().Be("plc_read");
            commSims[0].GetProperty("responsePreview").GetString().Should().Be("7");
            commSims[1].GetProperty("nodeAlias").GetString().Should().Be("trig");
            commSims[1].GetProperty("responsePreview").GetString().Should().Be("True");

            var condNode = doc.RootElement.GetProperty("nodes").EnumerateArray()
                .Single(n => n.GetProperty("nodeAlias").GetString() == "cond");
            condNode.GetProperty("outputs").GetProperty("Result").GetBoolean().Should().BeTrue();
            condNode.GetProperty("outputs").GetProperty("True").GetInt32().Should().Be(7);

            var condTrigNode = doc.RootElement.GetProperty("nodes").EnumerateArray()
                .Single(n => n.GetProperty("nodeAlias").GetString() == "cond_trig");
            condTrigNode.GetProperty("outputs").GetProperty("Result").GetBoolean().Should().BeTrue();
            condTrigNode.GetProperty("outputs").GetProperty("True").GetBoolean().Should().BeTrue();

            // 3c. 前置节点模拟输入非法导致阶段 A 失败时：记录失败结果、提前清晰反馈错误且不标记已验证
            state.IncrementFlowMutationRevision();
            var failJson = await tools.RunFlowOnImage(
                sampleImageId: "img_trig",
                mockIoInputsJson: """{"plc_read": "NOT_A_NUMBER"}""");
            using var failDoc = JsonDocument.Parse(failJson);
            failDoc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
            failDoc.RootElement.GetProperty("draftVerified").GetBoolean().Should().BeFalse();
            failDoc.RootElement.GetProperty("errorMessage").GetString().Should().Contain("plc_read");
            state.HasUnverifiedDraftChanges.Should().BeTrue();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // ─── 4. 本机回环 VirtualLive 真实 Socket 协议联调 + 非法目标强制降级 ──

    [Fact]
    public async Task RunAsync_VirtualLiveTcpLoopback_ShouldTalkToRealSocket_AndDegradeUnsafeProfilesToDryRun()
    {
        var tempDir = CreateTempDir();
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var listenPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var receivedMessages = new List<string>();
        var acceptCount = 0;

        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(serverCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                Interlocked.Increment(ref acceptCount);
                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true))
                    await using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                    {
                        while (!serverCts.IsCancellationRequested)
                        {
                            string? line;
                            try
                            {
                                line = await reader.ReadLineAsync(serverCts.Token);
                            }
                            catch
                            {
                                break;
                            }

                            if (line is null) break;
                            lock (receivedMessages) receivedMessages.Add(line);
                            await writer.WriteAsync($"ACK:{line}\r\n");
                        }
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);

        TcpDeviceManager? tcpManager = null;
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var appConfig = new AppConfig
            {
                ExecutionResources = new ExecutionResourceProfilesConfig
                {
                    TcpProfiles =
                    [
                        new TcpCommunicationProfile
                        {
                            Id = "tcp-live-ok",
                            Name = "本机虚拟 TCP 设备",
                            Enabled = true,
                            Mode = TcpCommunicationProfile.ModeClient,
                            RemoteHost = "127.0.0.1",
                            RemotePort = listenPort,
                            Encoding = TcpCommunicationProfile.EncodingUtf8,
                            FrameMode = TcpCommunicationProfile.FrameModeLine,
                            LineEnding = TcpCommunicationProfile.LineEndingCrlf,
                            StripDelimiter = true,
                            TimeoutMs = 3000,
                            AllowSandboxLiveTest = true,
                            AllowedOperations = [TcpCommunicationProfile.OperationSendAndReceive],
                            SampleResponse = "DRY_FALLBACK"
                        },
                        new TcpCommunicationProfile
                        {
                            Id = "tcp-live-flag-off",
                            Name = "未勾选虚拟联调的本机 TCP",
                            Enabled = true,
                            Mode = TcpCommunicationProfile.ModeClient,
                            RemoteHost = "127.0.0.1",
                            RemotePort = listenPort,
                            Encoding = TcpCommunicationProfile.EncodingUtf8,
                            FrameMode = TcpCommunicationProfile.FrameModeLine,
                            LineEnding = TcpCommunicationProfile.LineEndingCrlf,
                            StripDelimiter = true,
                            TimeoutMs = 3000,
                            AllowSandboxLiveTest = false,
                            AllowedOperations = [TcpCommunicationProfile.OperationSendAndReceive],
                            SampleResponse = "DRY_FLAG_OFF"
                        }
                    ]
                }
            };
            appConfig.Normalize();

            var configService = Substitute.For<IConfigurationService>();
            configService.GetCurrent().Returns(appConfig);
            configService.LoadAsync().Returns(appConfig);

            var realResolver = new ServerExecutionResourceProfileResolver(configService);
            tcpManager = new TcpDeviceManager(configService, NullLogger<TcpDeviceManager>.Instance);
            var tcpExecutor = new TcpCommunicationOperator(
                NullLogger<TcpCommunicationOperator>.Instance,
                tcpManager,
                realResolver);

            var factory = new OperatorFactory();
            var stubExec = Substitute.For<IFlowExecutionService>();

            OperatorFlow BuildTcpFlow(string profileId, out Operator acq, out Operator tcpOp)
            {
                var flow = new OperatorFlow($"TcpFlow_{profileId}");
                acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 0, 0);
                tcpOp = factory.CreateOperator(OperatorType.TcpCommunication, "上报TCP结果", 200, 0);
                tcpOp.UpdateParameter("ProfileId", profileId);
                tcpOp.UpdateParameter("Operation", "SendAndReceive");
                tcpOp.UpdateParameter("SendData", "RESULT,OK");
                tcpOp.UpdateParameter("DataFormat", "Text");
                flow.AddOperator(acq);
                flow.AddOperator(tcpOp);
                return flow;
            }

            void ConfigureStubForFlow(Operator acqOp, Operator tcpOp)
            {
                stubExec.ExecuteDebugWithSnapshotAsync(
                        Arg.Any<ExecutionSnapshot>(),
                        Arg.Any<DebugOptions>(),
                        Arg.Any<Dictionary<string, object>?>(),
                        cancellationToken: Arg.Any<CancellationToken>())
                    .Returns(Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        ExecutionTimeMs = 5,
                        DebugOperatorResults =
                        [
                            new OperatorDebugResult { OperatorId = acqOp.Id, OperatorName = acqOp.Name, IsSuccess = true, ExecutionTimeMs = 2, OutputData = new() },
                            new OperatorDebugResult { OperatorId = tcpOp.Id, OperatorName = tcpOp.Name, IsSuccess = true, ExecutionTimeMs = 0, OutputData = new() }
                        ]
                    }));
            }

            var sandboxRunner = new AgentV2SandboxRunner(stubExec, realResolver, [tcpExecutor]);

            // 4a. 默认 liveTestVirtualDevices=false：走安全 DryRun，不连真实 Socket
            var flowLive = BuildTcpFlow("tcp-live-ok", out var acq1, out var tcp1);
            ConfigureStubForFlow(acq1, tcp1);
            var state1 = new AgentV2SessionState(tempDir) { CurrentFlow = flowLive };
            RegisterAliases(state1, ("acq", acq1), ("tcp_out", tcp1));

            var dryRecord = await sandboxRunner.RunAsync(state1, flowLive, samplePath, liveTestVirtualDevices: false);
            dryRecord.IsSuccess.Should().BeTrue();
            dryRecord.CommunicationSimulations.Should().ContainSingle();
            dryRecord.CommunicationSimulations![0].Mode.Should().Be("DryRun");
            dryRecord.CommunicationSimulations[0].ResponsePreview.Should().Be("DRY_FALLBACK");
            Volatile.Read(ref acceptCount).Should().Be(0);

            // 4b. liveTestVirtualDevices=true + 127.0.0.1 + AllowSandboxLiveTest=true：走真实 Socket 协议联调！
            var liveRecord = await sandboxRunner.RunAsync(state1, flowLive, samplePath, liveTestVirtualDevices: true);
            liveRecord.IsSuccess.Should().BeTrue();
            liveRecord.CommunicationSimulations.Should().ContainSingle();
            var liveSim = liveRecord.CommunicationSimulations![0];
            liveSim.Mode.Should().Be("VirtualLive");
            liveSim.IsSuccess.Should().BeTrue();
            liveSim.ResolvedValue.Should().Be("RESULT,OK");
            liveSim.ResponsePreview.Should().Be("ACK:RESULT,OK");
            liveSim.Note.Should().Contain("本机回环");

            var tcpNodeSummary = liveRecord.Nodes.Single(n => n.NodeAlias == "tcp_out");
            tcpNodeSummary.IsSuccess.Should().BeTrue();
            tcpNodeSummary.Outputs["Response"].Should().Be("ACK:RESULT,OK");

            Volatile.Read(ref acceptCount).Should().Be(1);
            lock (receivedMessages) receivedMessages.Should().Contain("RESULT,OK");

            // 4c. AllowSandboxLiveTest=false 时即使传 liveTestVirtualDevices=true 也绝不连接，强制降级 DryRun 并注明拒绝原因
            var flowFlagOff = BuildTcpFlow("tcp-live-flag-off", out var acq2, out var tcp2);
            ConfigureStubForFlow(acq2, tcp2);
            var state2 = new AgentV2SessionState(tempDir) { CurrentFlow = flowFlagOff };
            RegisterAliases(state2, ("acq", acq2), ("tcp_out", tcp2));

            var flagOffRecord = await sandboxRunner.RunAsync(state2, flowFlagOff, samplePath, liveTestVirtualDevices: true);
            flagOffRecord.IsSuccess.Should().BeTrue();
            flagOffRecord.CommunicationSimulations.Should().ContainSingle();
            var flagOffSim = flagOffRecord.CommunicationSimulations![0];
            flagOffSim.Mode.Should().Be("DryRun");
            flagOffSim.ResponsePreview.Should().Be("DRY_FLAG_OFF");
            flagOffSim.Note.Should().Contain("未勾选允许沙盒虚拟联调");
            Volatile.Read(ref acceptCount).Should().Be(1);

            // 4d. 非回环地址（192.168.1.10）即使 AllowSandboxLiveTest=true 且 liveTestVirtualDevices=true，也绝不发起真实连接
            var remoteProfile = new TcpCommunicationProfile
            {
                Id = "tcp-remote-unsafe",
                Name = "产线远程 TCP",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "192.168.1.10",
                RemotePort = 9999,
                AllowSandboxLiveTest = true,
                AllowedOperations = [TcpCommunicationProfile.OperationSendAndReceive],
                SampleResponse = "DRY_REMOTE_SAFE"
            };
            var remoteResolver = Substitute.For<IExecutionResourceProfileResolver>();
            remoteResolver.ResolveTcp("tcp-remote-unsafe", "SendAndReceive")
                .Returns(ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Allow(
                    new ResolvedTcpExecutionResource("tcp-remote-unsafe", remoteProfile)));

            var spyTcpExecutor = Substitute.For<IOperatorExecutor>();
            spyTcpExecutor.OperatorType.Returns(OperatorType.TcpCommunication);

            var flowRemote = BuildTcpFlow("tcp-remote-unsafe", out var acq3, out var tcp3);
            ConfigureStubForFlow(acq3, tcp3);
            var state3 = new AgentV2SessionState(tempDir) { CurrentFlow = flowRemote };
            RegisterAliases(state3, ("acq", acq3), ("tcp_out", tcp3));

            var remoteRunner = new AgentV2SandboxRunner(stubExec, remoteResolver, [spyTcpExecutor]);
            var remoteRecord = await remoteRunner.RunAsync(state3, flowRemote, samplePath, liveTestVirtualDevices: true);
            remoteRecord.IsSuccess.Should().BeTrue();
            remoteRecord.CommunicationSimulations.Should().ContainSingle();
            var remoteSim = remoteRecord.CommunicationSimulations![0];
            remoteSim.Mode.Should().Be("DryRun");
            remoteSim.ResponsePreview.Should().Be("DRY_REMOTE_SAFE");
            remoteSim.Note.Should().Contain("非本机回环地址");
            await spyTcpExecutor.DidNotReceiveWithAnyArgs().ExecuteAsync(default!, default, default);
        }
        finally
        {
            if (tcpManager != null) await tcpManager.DisposeAsync();
            await serverCts.CancelAsync();
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            TryDeleteDir(tempDir);
        }
    }

    // ─── 5. 本机回环 VirtualLive 三菱 MC 3E 真协议读写闭环 ─────────

    [Fact]
    public async Task RunAsync_VirtualLiveMitsubishiMcLoopback_ShouldExecuteRealPreReadAndPostWrite()
    {
        var tempDir = CreateTempDir();
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var mcPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var mcWords = new System.Collections.Concurrent.ConcurrentDictionary<int, ushort>();
        mcWords[100] = 7; // 预置 D100 = 7

        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(serverCts.Token); }
                catch { break; }

                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var header = new byte[9];
                        while (!serverCts.IsCancellationRequested)
                        {
                            try
                            {
                                await stream.ReadExactlyAsync(header, serverCts.Token);
                                var dataLen = header[7] | (header[8] << 8);
                                var payload = new byte[dataLen];
                                await stream.ReadExactlyAsync(payload, serverCts.Token);

                                var cmd = payload[2] | (payload[3] << 8);
                                var addr = payload[6] | (payload[7] << 8) | (payload[8] << 16);
                                var count = payload[10] | (payload[11] << 8);

                                byte[] respData = [];
                                if (cmd == 0x0401) // Batch Read Word
                                {
                                    respData = new byte[count * 2];
                                    for (var i = 0; i < count; i++)
                                    {
                                        var v = mcWords.GetValueOrDefault(addr + i, (ushort)0);
                                        respData[i * 2] = (byte)(v & 0xFF);
                                        respData[i * 2 + 1] = (byte)(v >> 8);
                                    }
                                }
                                else if (cmd == 0x1401) // Batch Write Word
                                {
                                    for (var i = 0; i < count && 12 + i * 2 + 1 < payload.Length; i++)
                                    {
                                        var v = (ushort)(payload[12 + i * 2] | (payload[12 + i * 2 + 1] << 8));
                                        mcWords[addr + i] = v;
                                    }
                                }

                                var resp = new byte[11 + respData.Length];
                                resp[0] = 0xD0; resp[1] = 0x00;
                                resp[2] = header[2]; resp[3] = header[3];
                                resp[4] = header[4]; resp[5] = header[5];
                                resp[6] = header[6];
                                var len = 2 + respData.Length;
                                resp[7] = (byte)(len & 0xFF);
                                resp[8] = (byte)(len >> 8);
                                resp[9] = 0x00; resp[10] = 0x00; // EndCode = OK
                                Buffer.BlockCopy(respData, 0, resp, 11, respData.Length);
                                await stream.WriteAsync(resp, serverCts.Token);
                            }
                            catch
                            {
                                break;
                            }
                        }
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);

        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var resolver = CreateResolver(plcProfiles:
            [
                new PlcExecutionResourceProfile
                {
                    Id = "mc-virtual-loop",
                    Name = "本机三菱 MC 虚拟 PLC",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.MitsubishiMc,
                    Host = "127.0.0.1",
                    Port = mcPort,
                    ByteOrder = "Default",
                    AllowSandboxLiveTest = true,
                    Bindings =
                    [
                        new PlcExecutionResourceBinding { Address = "D100", Name = "触发配方", DataType = "Word", CanRead = true, CanWrite = false, MaxElementCount = 2 },
                        new PlcExecutionResourceBinding { Address = "D101", Name = "检测回写", DataType = "Word", CanRead = true, CanWrite = true, MaxElementCount = 2 }
                    ]
                }
            ]);

            var mcExecutor = new MitsubishiMcCommunicationOperator(
                NullLogger<MitsubishiMcCommunicationOperator>.Instance,
                resolver);

            using var rawEngine = new FlowExecutionService(
                [new StubManagedAcquisitionExecutor(), new ResultJudgmentOperator(NullLogger<ResultJudgmentOperator>.Instance)],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var factory = new OperatorFactory();
            var flow = new OperatorFlow("MC_VirtualLive_RoundTrip");
            var mcRead = factory.CreateOperator(OperatorType.MitsubishiMcCommunication, "读配方", 0, 0);
            mcRead.UpdateParameter("ProfileId", "mc-virtual-loop");
            mcRead.UpdateParameter("Address", "D100");
            mcRead.UpdateParameter("Operation", "Read");

            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "采图", 100, 0);

            var judge = factory.CreateOperator(OperatorType.ResultJudgment, "配方判定", 200, 0);
            judge.UpdateParameter("FieldName", "Value");
            judge.UpdateParameter("Condition", "Equal");
            judge.UpdateParameter("ExpectValue", "7");

            var mcWrite = factory.CreateOperator(OperatorType.MitsubishiMcCommunication, "写判定结果", 300, 0);
            mcWrite.UpdateParameter("ProfileId", "mc-virtual-loop");
            mcWrite.UpdateParameter("Address", "D101");
            mcWrite.UpdateParameter("Operation", "Write");

            flow.AddOperator(mcRead);
            flow.AddOperator(acq);
            flow.AddOperator(judge);
            flow.AddOperator(mcWrite);
            ConnectByName(flow, mcRead, "Value", judge, "Value");
            ConnectByName(flow, judge, "JudgmentValue", mcWrite, "Data");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            state.IncrementFlowMutationRevision();
            RegisterAliases(state, ("mc_read", mcRead), ("acq", acq), ("judge", judge), ("mc_write", mcWrite));

            var runner = new AgentV2SandboxRunner(governedExec, resolver, [mcExecutor]);
            var record = await runner.RunAsync(state, flow, samplePath, liveTestVirtualDevices: true);

            record.IsSuccess.Should().BeTrue(record.ErrorMessage);
            record.CommunicationSimulations.Should().NotBeNull().And.HaveCount(2);

            var readSim = record.CommunicationSimulations!.Single(s => s.NodeAlias == "mc_read");
            readSim.Mode.Should().Be("VirtualLive");
            readSim.Direction.Should().Be("Read");
            readSim.IsSuccess.Should().BeTrue();
            readSim.ResponsePreview.Should().Be("7");

            var writeSim = record.CommunicationSimulations!.Single(s => s.NodeAlias == "mc_write");
            writeSim.Mode.Should().Be("VirtualLive");
            writeSim.Direction.Should().Be("Write");
            writeSim.IsSuccess.Should().BeTrue();
            writeSim.ResolvedValue.Should().Be("1");
            writeSim.EncodedPreview.Should().Be("HEX: 01 00 (Word/LittleEndian)");

            mcWords.GetValueOrDefault(101).Should().Be((ushort)1);
            state.HasUnverifiedDraftChanges.Should().BeFalse();
        }
        finally
        {
            PlcCommunicationOperatorBase.InvalidateConnectionPool();
            await serverCts.CancelAsync();
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            TryDeleteDir(tempDir);
        }
    }

    // ─── 6. 纯视觉流程零噪声 + 兼容旧构造 ─────────────────────────

    [Fact]
    public async Task RunAsync_PureVisionFlow_ShouldOmitCommunicationSimulations()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var factory = new OperatorFactory();
            using var rawEngine = new FlowExecutionService(
                [new StubManagedAcquisitionExecutor()],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("PureVision");
            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 0, 0);
            flow.AddOperator(acq);

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            state.RegisterSampleImage(new AgentV2ImageArtifact(
                "img_pure", 0, "user", Guid.Empty, "sample.png",
                OperatorType.ImageAcquisition, AgentV2ImageRole.Input, "Upload", samplePath, 64, 64, "sample"));
            RegisterAliases(state, ("acq", acq));

            // 旧 1 参构造 100% 兼容
            var legacyRunner = new AgentV2SandboxRunner(governedExec);
            var tools = new AgentV2VisionTools(factory, new AgentV2FlowDraftBuilder(factory), legacyRunner, state);

            var json = await tools.RunFlowOnImage(sampleImageId: "img_pure");
            using var doc = JsonDocument.Parse(json);
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            doc.RootElement.TryGetProperty("communicationSimulations", out _).Should().BeFalse();
            state.RunHistory.Single().CommunicationSimulations.Should().BeNull();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // ─── 7. 响应型前置通讯与交错依赖波次调度（Codex Finding 1 回归） ──

    [Fact]
    public async Task RunAsync_StaticTcpSendAndReceiveIntoConditionalBranch_ShouldRunBeforeConsumer()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var factory = new OperatorFactory();
            var resolver = CreateResolver(
                plcProfiles: [CreateModbusProfile()],
                tcpProfiles:
                [
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-ping",
                        Name = "握手通道",
                        Enabled = true,
                        Mode = TcpCommunicationProfile.ModeClient,
                        RemoteHost = "127.0.0.1",
                        RemotePort = 19000,
                        SampleResponse = "PONG"
                    }
                ]);

            var stubAcq = new StubManagedAcquisitionExecutor();
            using var rawEngine = new FlowExecutionService(
                [
                    stubAcq,
                    new ConditionalBranchOperator(NullLogger<ConditionalBranchOperator>.Instance)
                ],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("TcpPingToBranchToModbus");
            var tcpPing = factory.CreateOperator(OperatorType.TcpCommunication, "TCP握手", 0, 0);
            tcpPing.UpdateParameter("ProfileId", "tcp-ping");
            tcpPing.UpdateParameter("Operation", "SendAndReceive");
            tcpPing.UpdateParameter("SendData", "PING");

            var branch = factory.CreateOperator(OperatorType.ConditionalBranch, "校验PONG", 150, 0);
            branch.UpdateParameter("Condition", "Equal");
            branch.UpdateParameter("CompareValue", "PONG");

            var tcpOk = factory.CreateOperator(OperatorType.TcpCommunication, "回发握手成功", 300, -40);
            tcpOk.UpdateParameter("ProfileId", "tcp-ping");
            tcpOk.UpdateParameter("Operation", "SendOnly");

            var tcpNg = factory.CreateOperator(OperatorType.TcpCommunication, "回发握手失败", 300, 40);
            tcpNg.UpdateParameter("ProfileId", "tcp-ping");
            tcpNg.UpdateParameter("Operation", "SendOnly");

            flow.AddOperator(tcpPing);
            flow.AddOperator(branch);
            flow.AddOperator(tcpOk);
            flow.AddOperator(tcpNg);
            ConnectByName(flow, tcpPing, "Response", branch, "Value");
            ConnectByName(flow, branch, "True", tcpOk, "Data");
            ConnectByName(flow, branch, "False", tcpNg, "Data");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            RegisterAliases(state, ("tcp_ping", tcpPing), ("branch", branch), ("tcp_ok", tcpOk), ("tcp_ng", tcpNg));

            var sandboxRunner = new AgentV2SandboxRunner(governedExec, resolver);
            var record = await sandboxRunner.RunAsync(state, flow, samplePath);

            record.IsSuccess.Should().BeTrue(record.ErrorMessage);
            var branchSummary = record.Nodes.Single(n => n.NodeAlias == "branch");
            branchSummary.IsSuccess.Should().BeTrue();
            branchSummary.Outputs["Result"].Should().Be(true);

            record.CommunicationSimulations.Should().NotBeNull();
            var pingSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "tcp_ping");
            pingSim.Mode.Should().Be("DryRun");
            pingSim.ResponsePreview.Should().Be("PONG");

            var okSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "tcp_ok");
            okSim.Mode.Should().Be("DryRun");
            okSim.IsSuccess.Should().BeTrue();
            okSim.ResolvedValue.Should().Be("PONG");

            var ngSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "tcp_ng");
            ngSim.Mode.Should().Be("SkippedBranch");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_InterleavedNormalToTcpToBranchToModbus_ShouldExecuteInDependencyWaves()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir, "interleaved_tag.png", "INTERLEAVED_IMG");
            var factory = new OperatorFactory();
            var resolver = CreateResolver(
                plcProfiles: [CreateModbusProfile()],
                tcpProfiles:
                [
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-mes",
                        Name = "MES查询通道",
                        Enabled = true,
                        Mode = TcpCommunicationProfile.ModeClient,
                        RemoteHost = "127.0.0.1",
                        RemotePort = 19000,
                        SampleResponse = "100"
                    }
                ]);

            var stubAcq = new StubManagedAcquisitionExecutor();
            using var rawEngine = new FlowExecutionService(
                [
                    stubAcq,
                    new StringFormatOperator(NullLogger<StringFormatOperator>.Instance),
                    new ConditionalBranchOperator(NullLogger<ConditionalBranchOperator>.Instance)
                ],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("InterleavedWaveFlow");
            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 0, 0);
            var fmt = factory.CreateOperator(OperatorType.StringFormat, "拼装查询", 120, 0);
            fmt.UpdateParameter("Template", "QUERY,{0}");

            var tcpMes = factory.CreateOperator(OperatorType.TcpCommunication, "查询MES", 240, 0);
            tcpMes.UpdateParameter("ProfileId", "tcp-mes");
            tcpMes.UpdateParameter("Operation", "SendAndReceive");

            var branch = factory.CreateOperator(OperatorType.ConditionalBranch, "校验放行码", 360, 0);
            branch.UpdateParameter("Condition", "Equal");
            branch.UpdateParameter("CompareValue", "100");

            var mbWrite = factory.CreateOperator(OperatorType.ModbusCommunication, "写放行码", 480, 0);
            mbWrite.UpdateParameter("ProfileId", "mb-line1");
            mbWrite.UpdateParameter("RegisterAddress", 10);
            mbWrite.UpdateParameter("FunctionCode", "WriteSingle");
            mbWrite.UpdateParameter("WriteValue", "1");

            flow.AddOperator(acq);
            flow.AddOperator(fmt);
            flow.AddOperator(tcpMes);
            flow.AddOperator(branch);
            flow.AddOperator(mbWrite);

            ConnectByName(flow, acq, "Image", fmt, "Arg1");
            ConnectByName(flow, fmt, "Result", tcpMes, "Data");
            ConnectByName(flow, tcpMes, "Response", branch, "Value");
            ConnectByName(flow, branch, "True", mbWrite, "Data");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            RegisterAliases(state, ("acq", acq), ("fmt", fmt), ("tcp_mes", tcpMes), ("branch", branch), ("mb_write", mbWrite));

            var sandboxRunner = new AgentV2SandboxRunner(governedExec, resolver);
            var record = await sandboxRunner.RunAsync(state, flow, samplePath);

            record.IsSuccess.Should().BeTrue(record.ErrorMessage);
            var branchSummary = record.Nodes.Single(n => n.NodeAlias == "branch");
            branchSummary.IsSuccess.Should().BeTrue();
            branchSummary.Outputs["Result"].Should().Be(true);

            var tcpSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "tcp_mes");
            tcpSim.IsSuccess.Should().BeTrue();
            tcpSim.ResolvedValue.Should().StartWith("QUERY,");
            tcpSim.ResponsePreview.Should().Be("100");

            var mbSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "mb_write");
            mbSim.Mode.Should().Be("DryRun");
            mbSim.IsSuccess.Should().BeTrue();
            mbSim.ResolvedValue.Should().Be("100");
            mbSim.EncodedPreview.Should().Be("Regs[10]: 0x0064 (Int16/ABCD)");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_ExternalSignalTriggerWithInvalidUpstreamSignal_ShouldFailWithoutActivatingDownstream()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir);
            var factory = new OperatorFactory();
            var resolver = CreateResolver(plcProfiles:
            [
                new PlcExecutionResourceProfile
                {
                    Id = "mc-str-sig",
                    Name = "三菱字符串信号通道",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.MitsubishiMc,
                    Host = "127.0.0.1",
                    Port = 5000,
                    ByteOrder = "Default",
                    Bindings =
                    [
                        new PlcExecutionResourceBinding
                        {
                            Address = "D100",
                            Name = "条码字符串",
                            DataType = "String",
                            CanRead = true,
                            CanWrite = false,
                            MaxElementCount = 16
                        }
                    ]
                }
            ]);

            using var rawEngine = new FlowExecutionService(
                [new ConditionalBranchOperator(NullLogger<ConditionalBranchOperator>.Instance)],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("InvalidExternalSignalTriggerFlow");
            var plcRead = factory.CreateOperator(OperatorType.MitsubishiMcCommunication, "读条码字", 0, 0);
            plcRead.UpdateParameter("ProfileId", "mc-str-sig");
            plcRead.UpdateParameter("Address", "D100");
            plcRead.UpdateParameter("Operation", "Read");
            plcRead.UpdateParameter("Length", 4);

            var trig = factory.CreateOperator(OperatorType.TriggerModule, "外部信号触发", 150, 0);
            trig.UpdateParameter("TriggerMode", "ExternalSignal");

            var branch = factory.CreateOperator(OperatorType.ConditionalBranch, "触发门控", 300, 0);
            branch.UpdateParameter("Condition", "IsTrue");

            flow.AddOperator(plcRead);
            flow.AddOperator(trig);
            flow.AddOperator(branch);
            ConnectByName(flow, plcRead, "Value", trig, "Signal");
            ConnectByName(flow, trig, "Triggered", branch, "Value");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            RegisterAliases(state, ("plc_read", plcRead), ("trig", trig), ("branch", branch));

            var sandboxRunner = new AgentV2SandboxRunner(governedExec, resolver);
            // plc_read 返回不可解析为工业布尔的字符串 "INVALID_SIGNAL"，且未给 trig 提供 mock 覆盖，应明确判定触发失败
            using var mockDoc = JsonDocument.Parse("""{"plc_read": "INVALID_SIGNAL"}""");
            var mockInputs = mockDoc.RootElement.EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.OrdinalIgnoreCase);
            var record = await sandboxRunner.RunAsync(
                state,
                flow,
                samplePath,
                mockIoInputs: mockInputs);

            record.IsSuccess.Should().BeFalse();
            record.ErrorMessage.Should().Contain("TRIGGER_INVALID_SIGNAL");
            record.Nodes.Should().NotContain(n => n.NodeAlias == "branch");
            var trigSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "trig");
            trigSim.IsSuccess.Should().BeFalse();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_StopAtManagedCommNodeWithDownstreamOrdinaryConsumer_ShouldNotExecuteAfterStopPoint()
    {
        var tempDir = CreateTempDir();
        try
        {
            var samplePath = await CreateDummySampleFileAsync(tempDir, "stop_at_tcp.png", "STOP_TAG");
            var factory = new OperatorFactory();
            var resolver = CreateResolver(
                tcpProfiles:
                [
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-stop",
                        Name = "MES查询通道",
                        Enabled = true,
                        Mode = TcpCommunicationProfile.ModeClient,
                        RemoteHost = "127.0.0.1",
                        RemotePort = 19003,
                        SampleResponse = "ALLOW"
                    }
                ]);

            using var rawEngine = new FlowExecutionService(
                [
                    new StubManagedAcquisitionExecutor(),
                    new StringFormatOperator(NullLogger<StringFormatOperator>.Instance),
                    new ConditionalBranchOperator(NullLogger<ConditionalBranchOperator>.Instance)
                ],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());
            var governedExec = new GovernedFlowExecutionService(rawEngine);

            var flow = new OperatorFlow("StopAtManagedTcpFlow");
            var acq = factory.CreateOperator(OperatorType.ImageAcquisition, "图像采集", 0, 0);
            var fmt = factory.CreateOperator(OperatorType.StringFormat, "拼装查询", 120, 0);
            fmt.UpdateParameter("Template", "STOP,{0}");

            var tcpMes = factory.CreateOperator(OperatorType.TcpCommunication, "查询MES", 240, 0);
            tcpMes.UpdateParameter("ProfileId", "tcp-stop");
            tcpMes.UpdateParameter("Operation", "SendAndReceive");

            var branch = factory.CreateOperator(OperatorType.ConditionalBranch, "下游分支", 360, 0);
            branch.UpdateParameter("Condition", "Equal");
            branch.UpdateParameter("CompareValue", "ALLOW");

            flow.AddOperator(acq);
            flow.AddOperator(fmt);
            flow.AddOperator(tcpMes);
            flow.AddOperator(branch);
            ConnectByName(flow, acq, "Image", fmt, "Arg1");
            ConnectByName(flow, fmt, "Result", tcpMes, "Data");
            ConnectByName(flow, tcpMes, "Response", branch, "Value");

            var state = new AgentV2SessionState(tempDir) { CurrentFlow = flow };
            RegisterAliases(state, ("acq", acq), ("fmt", fmt), ("tcp_mes", tcpMes), ("branch", branch));

            var sandboxRunner = new AgentV2SandboxRunner(governedExec, resolver);
            // stopAtNodeId 停在被接管的通讯节点 tcpMes：前序 fmt 应正常产出，tcpMes 应完成仿真，下游 branch 绝不能被提前执行
            var record = await sandboxRunner.RunAsync(state, flow, samplePath, stopAtNodeId: tcpMes.Id);

            record.IsSuccess.Should().BeTrue(record.ErrorMessage);
            record.Nodes.Should().Contain(n => n.NodeAlias == "fmt" && n.IsSuccess);
            record.Nodes.Should().Contain(n => n.NodeAlias == "tcp_mes" && n.IsSuccess);
            record.Nodes.Should().NotContain(n => n.NodeAlias == "branch");

            var tcpSim = record.CommunicationSimulations!.Single(r => r.NodeAlias == "tcp_mes");
            tcpSim.IsSuccess.Should().BeTrue();
            tcpSim.ResolvedValue.Should().StartWith("STOP,");
            tcpSim.ResponsePreview.Should().Be("ALLOW");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private sealed class StubManagedAcquisitionExecutor : IOperatorExecutor
    {
        public OperatorType OperatorType => OperatorType.ImageAcquisition;
        public string? LastReceivedTag { get; private set; }
        public string? LastReceivedFilePathInput { get; private set; }

        public Task<OperatorExecutionOutput> ExecuteAsync(
            Operator @operator,
            Dictionary<string, object>? inputs = null,
            CancellationToken cancellationToken = default)
        {
            if (inputs == null || !inputs.TryGetValue("Image", out var img) || img is not byte[] bytes || bytes.Length == 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Missing Image input"));
            }

            LastReceivedTag = Encoding.UTF8.GetString(bytes);
            if (inputs.TryGetValue("FilePath", out var fp))
            {
                LastReceivedFilePathInput = fp?.ToString();
            }

            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Image"] = bytes,
                ["Tag"] = LastReceivedTag
            }));
        }

        public ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }
}
