using System.Net;
using System.Net.Sockets;
using System.Text;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

/// <summary>
/// 工业机器人握手防旧周期结果复用专项验证（真实回环 TCP Socket + RobotPoseFormat + FlowExecutionService）：
/// 覆盖六种异常工况并明确区分 ClearVision 底层保证与流程/机器人端程序责任边界。
/// </summary>
[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Collection(RuntimeConcurrencyCollection.Name)]
public sealed class RobotHandshakeAntiReuseIntegrationTests
{
    [Fact]
    public async Task Case1_DuplicateRequestSameSeq_ShouldDemonstrateStatelessTransportAndClientNoPostWriteRetry()
    {
        // A. Server 侧无应用层去重：同一 Seq 重发两次，若不清理缓冲，底层按 FIFO 返回两次；流程/机器人端必须做幂等去重
        var port = AllocateLoopbackPort();
        await using var manager = CreateServerManager("srv-dup", port, timeoutMs: 1000);
        var tcpOp = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, manager);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        (await manager.StartServerAsync("srv-dup", cts.Token)).Success.Should().BeTrue();

        using var robot = new TcpClient();
        await robot.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var stream = robot.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes("TRIG,501\nTRIG,501\n"), cts.Token);

        var r1 = await tcpOp.ExecuteAsync(CreateTcpOp("srv-dup", "ReceiveOnly", drainBeforeReceive: false), null, cts.Token);
        var r2 = await tcpOp.ExecuteAsync(CreateTcpOp("srv-dup", "ReceiveOnly", drainBeforeReceive: false), null, cts.Token);
        r1.IsSuccess.Should().BeTrue();
        r2.IsSuccess.Should().BeTrue();
        r1.OutputData!["Response"].Should().Be("TRIG,501");
        r2.OutputData!["Response"].Should().Be("TRIG,501");

        // B. Client 侧写后断开绝不自动重发（防止同一位姿被重复发给机器人）
        using var peer = new TcpListener(IPAddress.Loopback, 0);
        peer.Start();
        var peerPort = ((IPEndPoint)peer.LocalEndpoint).Port;
        var acceptedCount = 0;
        var receivedFrames = new List<string>();
        var acceptTask = Task.Run(async () =>
        {
            using var client = await peer.AcceptTcpClientAsync(cts.Token);
            Interlocked.Increment(ref acceptedCount);
            using var s = client.GetStream();
            var buf = new byte[64];
            var n = await s.ReadAsync(buf, cts.Token);
            receivedFrames.Add(Encoding.UTF8.GetString(buf, 0, n));
            // 收到后立即断开不回包，验证 Client 绝不重连重发同一帧
            client.Close();
        }, cts.Token);

        await using var clientManager = CreateClientManager("cli-noretry", peerPort, timeoutMs: 800, reconnect: true);
        var clientOp = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, clientManager);
        var sendRes = await clientOp.ExecuteAsync(CreateTcpOp("cli-noretry", "SendAndReceive", sendData: "501,OK,1,2,3,0,0,0"), null, cts.Token);
        await acceptTask;

        sendRes.IsSuccess.Should().BeFalse("write already left socket before peer closed; must NOT retry");
        Volatile.Read(ref acceptedCount).Should().Be(1);
        receivedFrames.Should().ContainSingle().Which.Should().Be("501,OK,1,2,3,0,0,0\n");
    }

    [Fact]
    public async Task Case2_LateOldResponseAfterTimeout_ClientSendAndReceiveShouldDropOldSessionAndNeverContaminateNextCycle()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            // 第 1 次连接：收到 Seq=101 后故意延迟超过客户端超时时间才回旧包
            using (var c1 = await listener.AcceptTcpClientAsync(cts.Token))
            using (var s1 = c1.GetStream())
            {
                var req1 = await ReadLineAsync(s1, cts.Token);
                req1.Should().Be("REQ,101");
                await Task.Delay(350, cts.Token);
                try { await s1.WriteAsync(Encoding.UTF8.GetBytes("RESP,101,STALE\n"), cts.Token); } catch { }
            }

            // 第 2 次连接（客户端超时销毁旧会话后新建连接）：立即回 Seq=102 新包
            using (var c2 = await listener.AcceptTcpClientAsync(cts.Token))
            using (var s2 = c2.GetStream())
            {
                var req2 = await ReadLineAsync(s2, cts.Token);
                req2.Should().Be("REQ,102");
                await s2.WriteAsync(Encoding.UTF8.GetBytes("RESP,102,FRESH\n"), cts.Token);
            }
        }, cts.Token);

        await using var manager = CreateClientManager("cli-late", port, timeoutMs: 180, reconnect: true);
        var tcpOp = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, manager);

        var first = await tcpOp.ExecuteAsync(CreateTcpOp("cli-late", "SendAndReceive", sendData: "REQ,101", timeoutMs: 180), null, cts.Token);
        first.IsSuccess.Should().BeFalse("cycle 101 timed out");

        await Task.Delay(250, cts.Token); // 等待迟到旧包已在旧连接发出
        var second = await tcpOp.ExecuteAsync(CreateTcpOp("cli-late", "SendAndReceive", sendData: "REQ,102", timeoutMs: 1000), null, cts.Token);
        await serverTask;

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        second.OutputData!["Response"].Should().Be("RESP,102,FRESH");
    }

    [Fact]
    public async Task Case3_OutOfOrderResponsesAndMultiClientIsolation_ShouldPreserveSeqAndEnforceTargetEndpoint()
    {
        // A. 传输层不校验应用层 Seq：若同一连接乱序回包，响应中携带的 Seq 可供流程/机器人侧立即发现不匹配
        var port = AllocateLoopbackPort();
        await using var manager = CreateServerManager("srv-ooo", port, timeoutMs: 1000);
        var tcpOp = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, manager);
        var poseOp = new RobotPoseFormatOperator(NullLogger<RobotPoseFormatOperator>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        (await manager.StartServerAsync("srv-ooo", cts.Token)).Success.Should().BeTrue();

        using var robotA = new TcpClient();
        await robotA.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamA = robotA.GetStream();
        var epA = robotA.Client.LocalEndPoint!.ToString()!;

        using var robotB = new TcpClient();
        await robotB.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamB = robotB.GetStream();
        var epB = robotB.Client.LocalEndPoint!.ToString()!;
        await Task.Delay(40, cts.Token);

        // 两个机器人乱序触发，TargetClientEndpoint 保证互不串台且各自报文绑定准确 Seq
        await streamB.WriteAsync(Encoding.UTF8.GetBytes("TRIG,B200\n"), cts.Token);
        await streamA.WriteAsync(Encoding.UTF8.GetBytes("TRIG,A100\n"), cts.Token);

        var rxA = await tcpOp.ExecuteAsync(CreateTcpOp("srv-ooo", "ReceiveOnly", targetEndpoint: epA), null, cts.Token);
        rxA.IsSuccess.Should().BeTrue(rxA.ErrorMessage);
        rxA.OutputData!["Response"].Should().Be("TRIG,A100");

        var fmtA = await poseOp.ExecuteAsync(CreatePoseOp(), new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["RequestRawText"] = rxA.OutputData["Response"],
            ["X"] = 10.0, ["Y"] = 20.0, ["Z"] = 30.0, ["Rx"] = 0.0, ["Ry"] = 0.0, ["Rz"] = 90.0
        }, cts.Token);
        fmtA.IsSuccess.Should().BeTrue(fmtA.ErrorMessage);
        fmtA.OutputData!["Seq"].Should().Be("A100");
        fmtA.OutputData["FormattedText"].Should().Be("A100,OK,10.000,20.000,30.000,0.000,0.000,90.000");

        var txA = await tcpOp.ExecuteAsync(CreateTcpOp("srv-ooo", "SendOnly", sendData: (string)fmtA.OutputData["FormattedText"], targetEndpoint: epA), null, cts.Token);
        txA.IsSuccess.Should().BeTrue(txA.ErrorMessage);
        (await ReadLineAsync(streamA, cts.Token)).Should().Be("A100,OK,10.000,20.000,30.000,0.000,0.000,90.000");

        var rxB = await tcpOp.ExecuteAsync(CreateTcpOp("srv-ooo", "ReceiveOnly", targetEndpoint: epB), null, cts.Token);
        rxB.IsSuccess.Should().BeTrue(rxB.ErrorMessage);
        rxB.OutputData!["Response"].Should().Be("TRIG,B200");
    }

    [Fact]
    public async Task Case4_DisconnectAndReconnect_ServerDrainBeforeReceiveShouldPurgeStaleArchivedFrames()
    {
        var port = AllocateLoopbackPort();
        await using var manager = CreateServerManager("srv-reconn", port, timeoutMs: 800);
        var tcpOp = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, manager);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        (await manager.StartServerAsync("srv-reconn", cts.Token)).Success.Should().BeTrue();

        // 旧连接发完旧触发后立即断线（触发服务端 _disconnectedUnread 归档）
        using (var oldRobot = new TcpClient())
        {
            await oldRobot.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            await using var oldStream = oldRobot.GetStream();
            await oldStream.WriteAsync(Encoding.UTF8.GetBytes("TRIG,OLD_99\n"), cts.Token);
            await Task.Delay(50, cts.Token);
        }

        await Task.Delay(80, cts.Token);

        // 重连新连接并准备发新触发
        using var newRobot = new TcpClient();
        await newRobot.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var newStream = newRobot.GetStream();
        await Task.Delay(40, cts.Token);

        // 开启 DrainBeforeReceive=true：启动新周期前清空所有旧连接残留，然后发新触发 TRIG,NEW_100
        var rxTask = tcpOp.ExecuteAsync(CreateTcpOp("srv-reconn", "ReceiveOnly", drainBeforeReceive: true, timeoutMs: 1500), null, cts.Token);
        await Task.Delay(80, cts.Token);
        await newStream.WriteAsync(Encoding.UTF8.GetBytes("TRIG,NEW_100\n"), cts.Token);

        var rx = await rxTask;
        rx.IsSuccess.Should().BeTrue(rx.ErrorMessage);
        rx.OutputData!["Response"].Should().Be("TRIG,NEW_100", "DrainBeforeReceive must discard archived frames from disconnected old socket");
    }

    [Fact]
    public async Task Case5_MissingSeq_ShouldFailClosedInRobotPoseFormat()
    {
        var poseOp = new RobotPoseFormatOperator(NullLogger<RobotPoseFormatOperator>.Instance);
        var res = await poseOp.ExecuteAsync(CreatePoseOp(), new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["RequestRawText"] = "TRIG_WITHOUT_DELIM",
            ["X"] = 100.0, ["Y"] = 200.0, ["Z"] = 50.0, ["Rx"] = 0.0, ["Ry"] = 0.0, ["Rz"] = 0.0
        });
        res.IsSuccess.Should().BeFalse("missing Seq must never emit an un-sequenced OK motion reply");
    }

    [Fact]
    public async Task Case6_PreviousCycleIsolation_SuccessFollowedByFailureMustNeverReusePreviousPoseAndDebugCacheExcludesTcp()
    {
        var poseOp = new RobotPoseFormatOperator(NullLogger<RobotPoseFormatOperator>.Instance);
        var flow = new OperatorFlow("RobotAntiReuseFlow");
        var fmtNode = CreatePoseOp();
        flow.AddOperator(fmtNode);

        var flowService = new FlowExecutionService(
            [poseOp],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        // 周期 1：成功定位，产出大坐标 (150, 260, 80)
        var cycle1 = await flowService.ExecuteFlowAsync(flow, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["RequestRawText"] = "TRIG,901",
            ["X"] = 150.0, ["Y"] = 260.0, ["Z"] = 80.0, ["Rx"] = 1.0, ["Ry"] = 2.0, ["Rz"] = 3.0
        });
        cycle1.IsSuccess.Should().BeTrue(cycle1.ErrorMessage);
        cycle1.OutputData!["FormattedText"].Should().Be("901,OK,150.000,260.000,80.000,1.000,2.000,3.000");

        // 周期 2：定位失败（不传坐标），绝不能残留周期 1 的 150/260/80，必须输出带新序号 902 的安全 NG 报文
        var cycle2 = await flowService.ExecuteFlowAsync(flow, new Dictionary<string, object>
        {
            ["IsSuccess"] = false,
            ["RequestRawText"] = "TRIG,902"
        });
        cycle2.IsSuccess.Should().BeTrue(cycle2.ErrorMessage);
        cycle2.OutputData!["FormattedText"].Should().Be("902,NG,0,0,0,0,0,0");
        cycle2.OutputData["IsSuccess"].Should().Be(false);

        // 周期 3：误标 IsSuccess=true 但未提供新坐标，严禁复用旧坐标或静默补零
        var cycle3 = await flowService.ExecuteFlowAsync(flow, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["RequestRawText"] = "TRIG,903"
        });
        cycle3.IsSuccess.Should().BeFalse("missing pose on cycle 3 must fail closed");

        // 验证调试缓存明确排除通信算子（TcpCommunication / SerialCommunication / PLC）
        var method = typeof(FlowExecutionService).GetMethod(
            "CanUseDebugIntermediateCache",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        method.Should().NotBeNull();
        foreach (var commType in new[]
        {
            OperatorType.TcpCommunication,
            OperatorType.SerialCommunication,
            OperatorType.SiemensS7Communication,
            OperatorType.MitsubishiMcCommunication,
            OperatorType.OmronFinsCommunication,
            OperatorType.ModbusCommunication
        })
        {
            var canCache = (bool)method!.Invoke(null, [new Operator("comm", commType, 0, 0), null])!;
            canCache.Should().BeFalse($"{commType} has external IO state and must not reuse debug intermediate cache");
        }
    }

    private static int AllocateLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static TcpDeviceManager CreateServerManager(string profileId, int port, int timeoutMs)
    {
        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = profileId,
            Name = profileId,
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeServer,
            LocalHost = "127.0.0.1",
            LocalPort = port,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingLf,
            StripDelimiter = true,
            TimeoutMs = timeoutMs
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        return new TcpDeviceManager(configService, NullLogger<TcpDeviceManager>.Instance);
    }

    private static TcpDeviceManager CreateClientManager(string profileId, int port, int timeoutMs, bool reconnect)
    {
        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = profileId,
            Name = profileId,
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingLf,
            StripDelimiter = true,
            TimeoutMs = timeoutMs,
            Reconnect = reconnect
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        return new TcpDeviceManager(configService, NullLogger<TcpDeviceManager>.Instance);
    }

    private static Operator CreateTcpOp(
        string profileId,
        string operation,
        string? sendData = null,
        bool drainBeforeReceive = false,
        string? targetEndpoint = null,
        int? timeoutMs = null)
    {
        var op = new Operator("tcp", OperatorType.TcpCommunication, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ProfileId", profileId, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Operation", operation, "enum"));
        if (sendData != null) op.AddParameter(TestHelpers.CreateParameter("SendData", sendData, "string"));
        if (drainBeforeReceive) op.AddParameter(TestHelpers.CreateParameter("DrainBeforeReceive", true, "bool"));
        if (!string.IsNullOrWhiteSpace(targetEndpoint)) op.AddParameter(TestHelpers.CreateParameter("TargetClientEndpoint", targetEndpoint, "string"));
        if (timeoutMs.HasValue) op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", timeoutMs.Value, "int"));
        return op;
    }

    private static Operator CreatePoseOp()
    {
        var op = new Operator("pose", OperatorType.RobotPoseFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("TemplateMode", "CSV", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("PoseMode", "Pose6D", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("RequireSeq", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("Precision", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FailureReplyTemplate", RobotPoseFormatCore.DefaultFailureReplyTemplate, "string"));
        op.AddParameter(TestHelpers.CreateParameter("SeqDelimiter", ",", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SeqTokenIndex", 1, "int"));
        return op;
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(buf, ct);
            if (n == 0) break;
            if (buf[0] == (byte)'\n') break;
            if (buf[0] != (byte)'\r') sb.Append((char)buf[0]);
        }
        return sb.ToString();
    }
}
