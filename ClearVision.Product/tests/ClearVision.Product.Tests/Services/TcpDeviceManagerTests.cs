using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression,ServicesCoverageSensitive")]
[Collection(RuntimeConcurrencyCollection.Name)]
public class TcpDeviceManagerTests
{
    [Fact]
    public async Task SendAsync_ClientProfile_ShouldConnectSendReceiveAndRecordFrames()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = RunSingleEchoServerAsync(listener, "PING", "PONG", cts.Token);
        await using var manager = CreateManager(CreateClientProfile("client", port));

        try
        {
            var result = await manager.SendAsync(
                "client",
                new TcpDeviceSendRequest("PING", WaitResponse: true, ResponseTimeoutMs: 2500),
                cts.Token);

            result.Success.Should().BeTrue(result.Message);
            result.Response.Should().Be("PONG");
            result.BytesReceived.Should().Be(4);

            var frames = await manager.GetFramesAsync("client", cts.Token);
            frames.Should().Contain(frame => frame.Direction == "Tx" && frame.Text == "PING");
            frames.Should().Contain(frame => frame.Direction == "Rx" && frame.Text == "PONG");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task SendAsync_WithGbkEncoding_ShouldEncodeAndDecodeChineseBytesAccurately()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        byte[]? receivedWireBytes = null;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            var buf = new byte[256];
            var read = await stream.ReadAsync(buf, cts.Token);
            receivedWireBytes = buf.AsSpan(0, read).ToArray();

            var reply = gbk.GetBytes("良品合格\r\n");
            await stream.WriteAsync(reply, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, CancellationToken.None);

        var profile = CreateClientProfile("gbk-dev", port);
        profile.Encoding = TcpCommunicationProfile.EncodingGbk;
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingCrlf;
        await using var manager = CreateManager(profile);

        try
        {
            var result = await manager.SendAsync(
                "gbk-dev",
                new TcpDeviceSendRequest("开始检测", StripDelimiter: true),
                cts.Token);

            result.Success.Should().BeTrue(result.Message);
            result.Response.Should().Be("良品合格");
            await serverTask;

            receivedWireBytes.Should().NotBeNull();
            receivedWireBytes.Should().Equal(gbk.GetBytes("开始检测\r\n"), "GBK 编码不得静默回退为 UTF-8");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task SendAsync_HexFormatWithDelimiters_ShouldRoundTripUppercaseHex()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = RunConcurrentEchoServerAsync(listener, cts.Token);

        var profile = CreateClientProfile("hex-dev", port);
        profile.Encoding = TcpCommunicationProfile.EncodingHex;
        await using var manager = CreateManager(profile);

        try
        {
            var result = await manager.SendAsync(
                "hex-dev",
                new TcpDeviceSendRequest("01 03-00 0A", IsHex: true, ReceiveEndModeOverride: "FixedLength", FixedLengthOverride: 4),
                cts.Token);

            result.Success.Should().BeTrue(result.Message);
            result.Response.Should().Be("0103000A");
            result.BytesReceived.Should().Be(4);
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task SendAsync_InvalidHexPayload_ShouldReturnControlledErrorWithoutConnecting()
    {
        var profile = CreateClientProfile("hex", 65000);
        profile.Encoding = TcpCommunicationProfile.EncodingHex;
        await using var manager = CreateManager(profile);

        var result = await manager.SendAsync(
            "hex",
            new TcpDeviceSendRequest("ABC", IsHex: true, WaitResponse: false));

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("HEX");
    }

    [Fact]
    public async Task SendAsync_ExplicitTextOnHexProfile_ShouldNotForceHexParsing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = RunConcurrentEchoServerAsync(listener, cts.Token);

        var profile = CreateClientProfile("hex-prof-text-req", port);
        profile.Encoding = TcpCommunicationProfile.EncodingHex;
        await using var manager = CreateManager(profile);

        try
        {
            var result = await manager.SendAsync(
                "hex-prof-text-req",
                new TcpDeviceSendRequest("PING\n", IsHex: false, ReceiveEndModeOverride: "Line", StripDelimiter: true),
                cts.Token);

            result.Success.Should().BeTrue(result.Message);
            result.Response.Should().Be("PING");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task SendAsync_ClientDrainResidualDataBeforeSend_ShouldPreventStaleSendOnlyReplyContamination()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = RunConcurrentEchoServerAsync(listener, cts.Token);
        await using var manager = CreateManager(CreateClientProfile("drain-residual", port));

        try
        {
            // 先执行一次 SendOnly，但对端回显了 "STALE_ACK" 留在本地接收缓冲区
            var first = await manager.SendAsync(
                "drain-residual",
                new TcpDeviceSendRequest("STALE_ACK", Operation: "SendOnly", WaitResponse: false),
                cts.Token);
            first.Success.Should().BeTrue(first.Message);

            // 等待对端回显到达本地 socket 缓冲区
            await Task.Delay(80, cts.Token);

            // 下一次 SendAndReceive 发送前应先排空残留的 "STALE_ACK"，只返回自己的 "FRESH_REQ"
            var second = await manager.SendAsync(
                "drain-residual",
                new TcpDeviceSendRequest("FRESH_REQ", Operation: "SendAndReceive", ResponseTimeoutMs: 2500),
                cts.Token);
            second.Success.Should().BeTrue(second.Message);
            second.Response.Should().Be("FRESH_REQ");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task SendAsync_CoalescedDelimiterFrames_ShouldPreserveLeftoverForSubsequentReceiveOnly()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            var buf = new byte[64];
            _ = await stream.ReadAsync(buf, cts.Token);
            // 模拟两帧粘包一次发出
            await stream.WriteAsync(Encoding.UTF8.GetBytes("FRAME1\r\nFRAME2\r\n"), cts.Token);
            await stream.FlushAsync(cts.Token);
            await Task.Delay(300, cts.Token);
        }, CancellationToken.None);

        await using var manager = CreateManager(CreateClientProfile("sticky", port));

        try
        {
            var first = await manager.SendAsync(
                "sticky",
                new TcpDeviceSendRequest("GO", ReceiveEndModeOverride: "Delimiter", DelimiterOverride: "\r\n", StripDelimiter: true),
                cts.Token);
            first.Success.Should().BeTrue(first.Message);
            first.Response.Should().Be("FRAME1");
            first.BytesReceived.Should().Be(8);

            var second = await manager.SendAsync(
                "sticky",
                new TcpDeviceSendRequest(Operation: "ReceiveOnly", ReceiveEndModeOverride: "Delimiter", DelimiterOverride: "\r\n", StripDelimiter: false),
                cts.Token);
            second.Success.Should().BeTrue(second.Message);
            second.Response.Should().Be("FRAME2\r\n");
            second.BytesReceived.Should().Be(8);
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task ReconcileProfilesAsync_WhenEndpointChangedDisabledOrDeleted_ShouldCloseOldSessionAndRouteToNewTarget()
    {
        using var listenerA = new TcpListener(IPAddress.Loopback, 0);
        using var listenerB = new TcpListener(IPAddress.Loopback, 0);
        listenerA.Start();
        listenerB.Start();
        var portA = ((IPEndPoint)listenerA.LocalEndpoint).Port;
        var portB = ((IPEndPoint)listenerB.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverA = RunTaggedResponderServerAsync(listenerA, "FROM_A", cts.Token);
        var serverB = RunTaggedResponderServerAsync(listenerB, "FROM_B", cts.Token);

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(CreateClientProfile("robot", portA));
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(_ => Task.FromResult(config));
        configService.GetCurrent().Returns(_ => config);
        await using var manager = new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());

        try
        {
            // 1. 连接到 A 并收发
            var resA = await manager.SendAsync("robot", new TcpDeviceSendRequest("REQ1"), cts.Token);
            resA.Success.Should().BeTrue(resA.Message);
            resA.Response.Should().Be("FROM_A");

            // 2. 修改端口为 B 并同步运行态：旧连接必须断开，不再发往 A
            var updatedProfile = CreateClientProfile("robot", portB);
            config.ExecutionResources.TcpProfiles = [updatedProfile];
            await manager.ReconcileProfilesAsync(config.ExecutionResources.TcpProfiles, cts.Token);

            (await manager.GetStatusAsync("robot", cts.Token)).IsConnected.Should().BeFalse();

            var resB = await manager.SendAsync("robot", new TcpDeviceSendRequest("REQ2"), cts.Token);
            resB.Success.Should().BeTrue(resB.Message);
            resB.Response.Should().Be("FROM_B");

            // 3. 禁用 Profile 后同步：断开连接并拒绝发送
            var disabledProfile = CreateClientProfile("robot", portB);
            disabledProfile.Enabled = false;
            config.ExecutionResources.TcpProfiles = [disabledProfile];
            await manager.ReconcileProfilesAsync(config.ExecutionResources.TcpProfiles, cts.Token);

            (await manager.GetStatusAsync("robot", cts.Token)).IsConnected.Should().BeFalse();
            (await manager.SendAsync("robot", new TcpDeviceSendRequest("REQ3"), cts.Token)).Success.Should().BeFalse();

            // 4. 删除 Profile 后同步：帧日志和状态清理
            config.ExecutionResources.TcpProfiles = [];
            await manager.ReconcileProfilesAsync(config.ExecutionResources.TcpProfiles, cts.Token);
            (await manager.GetFramesAsync("robot", cts.Token)).Should().BeEmpty();
        }
        finally
        {
            cts.Cancel();
            listenerA.Stop();
            listenerB.Stop();
            await IgnoreServerTerminationAsync(serverA);
            await IgnoreServerTerminationAsync(serverB);
        }
    }

    [Fact]
    public async Task ReconnectPolicy_FalseShouldRequireManualConnect_TrueShouldAutoReconnectOnDroppedSession()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var acceptCount = 0;
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cts.Token);
                var connIndex = Interlocked.Increment(ref acceptCount);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (client)
                        await using (var stream = client.GetStream())
                        {
                            if (connIndex == 2)
                            {
                                // 第二条连接（给 auto-reconnect 测试）：先回一包，随后主动关闭制造断连
                                var buf = new byte[64];
                                var read = await stream.ReadAsync(buf, cts.Token);
                                if (read > 0)
                                {
                                    await stream.WriteAsync(Encoding.UTF8.GetBytes("OK1"), cts.Token);
                                    await stream.FlushAsync(cts.Token);
                                }

                                // 等待一小段时间确保客户端收完后立即关连接
                                await Task.Delay(50, cts.Token);
                                return;
                            }

                            var buffer = new byte[128];
                            while (!cts.IsCancellationRequested)
                            {
                                var n = await stream.ReadAsync(buffer, cts.Token);
                                if (n == 0)
                                {
                                    break;
                                }

                                await stream.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                                await stream.FlushAsync(cts.Token);
                            }
                        }
                    }
                    catch
                    {
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);

        var manualProfile = CreateClientProfile("manual", port);
        manualProfile.Reconnect = false;

        var autoProfile = CreateClientProfile("auto", port);
        autoProfile.Reconnect = true;

        await using var manager = CreateManager(manualProfile, autoProfile);

        try
        {
            // 1. Reconnect=false 未连接时直接失败，不偷偷建连
            var beforeConnect = await manager.SendAsync("manual", new TcpDeviceSendRequest("PING"), cts.Token);
            beforeConnect.Success.Should().BeFalse();
            Volatile.Read(ref acceptCount).Should().Be(0);

            // 手动连接后发送成功
            var manualConnect = await manager.ConnectAsync("manual", cts.Token);
            manualConnect.Success.Should().BeTrue(manualConnect.Message);
            var afterConnect = await manager.SendAsync("manual", new TcpDeviceSendRequest("PING"), cts.Token);
            afterConnect.Success.Should().BeTrue(afterConnect.Message);
            afterConnect.Response.Should().Be("PING");

            // 2. Reconnect=true 自动建连，旧连接被对端关闭后下一次发送自动重连 1 次并成功
            var firstAuto = await manager.SendAsync("auto", new TcpDeviceSendRequest("HELLO"), cts.Token);
            firstAuto.Success.Should().BeTrue(firstAuto.Message);
            firstAuto.Response.Should().Be("OK1");

            // 等对端关闭 connIndex==2
            await Task.Delay(120, cts.Token);

            var secondAuto = await manager.SendAsync("auto", new TcpDeviceSendRequest("RETRY_OK"), cts.Token);
            secondAuto.Success.Should().BeTrue(secondAuto.Message);
            secondAuto.Response.Should().Be("RETRY_OK");
            Volatile.Read(ref acceptCount).Should().BeGreaterThanOrEqualTo(3);
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task StartAutoConnectProfilesAsync_ShouldConnectClientAndStartServerWithoutBlockingOnFailure()
    {
        using var targetListener = new TcpListener(IPAddress.Loopback, 0);
        targetListener.Start();
        var clientTargetPort = ((IPEndPoint)targetListener.LocalEndpoint).Port;
        var deadPort = GetFreeLoopbackPort();
        var serverPort = GetFreeLoopbackPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var targetServer = RunConcurrentEchoServerAsync(targetListener, cts.Token);

        var failedClient = CreateClientProfile("bad-startup", deadPort);
        failedClient.ConnectOnStartup = true;
        failedClient.TimeoutMs = 200;

        var goodClient = CreateClientProfile("good-startup", clientTargetPort);
        goodClient.ConnectOnStartup = true;

        var autoServer = CreateServerProfile("server-startup", serverPort);
        autoServer.ConnectOnStartup = true;

        var nonAutoClient = CreateClientProfile("lazy-client", clientTargetPort);
        nonAutoClient.ConnectOnStartup = false;

        await using var manager = CreateManager(failedClient, goodClient, autoServer, nonAutoClient);

        try
        {
            await manager.StartAutoConnectProfilesAsync(cts.Token);

            (await manager.GetStatusAsync("good-startup", cts.Token)).IsConnected.Should().BeTrue();
            (await manager.GetStatusAsync("server-startup", cts.Token)).IsListening.Should().BeTrue();
            (await manager.GetStatusAsync("lazy-client", cts.Token)).IsConnected.Should().BeFalse();
            (await manager.GetStatusAsync("bad-startup", cts.Token)).IsConnected.Should().BeFalse();
        }
        finally
        {
            cts.Cancel();
            targetListener.Stop();
            await IgnoreServerTerminationAsync(targetServer);
        }
    }

    [Fact]
    public async Task ServerMode_ShouldSupportReceiveOnlySendOnlyAndSendAndReceive()
    {
        var port = GetFreeLoopbackPort();
        var profile = CreateServerProfile("server", port);
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingLf;
        await using var manager = CreateManager(profile);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var start = await manager.StartServerAsync("server", cts.Token);
        start.Success.Should().BeTrue(start.Message);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var stream = client.GetStream();

        // 1. 客户端主动推送 -> Server ReceiveOnly 收到
        await stream.WriteAsync(Encoding.UTF8.GetBytes("HELLO_SRV\n"), cts.Token);
        await stream.FlushAsync(cts.Token);

        var received = await manager.SendAsync(
            "server",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", StripDelimiter: true, ResponseTimeoutMs: 2500),
            cts.Token);
        received.Success.Should().BeTrue(received.Message);
        received.Response.Should().Be("HELLO_SRV");
        received.BytesReceived.Should().Be(10);

        // 2. 客户端先发一帧积压旧消息，再验证 Server SendAndReceive 会清旧帧并收到真正的本次回复
        await stream.WriteAsync(Encoding.UTF8.GetBytes("STALE_OLD\n"), cts.Token);
        await stream.FlushAsync(cts.Token);
        await WaitForFramesAsync(manager, "server", f => f.Direction == "Rx" && f.Text.Contains("STALE_OLD"), cts.Token);

        var clientReplyTask = Task.Run(async () =>
        {
            var buf = new byte[64];
            var read = await stream.ReadAsync(buf, cts.Token);
            Encoding.UTF8.GetString(buf, 0, read).Should().Be("ASK_CLIENT\n");
            await stream.WriteAsync(Encoding.UTF8.GetBytes("CLIENT_ACK\n"), cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        var roundTrip = await manager.SendAsync(
            "server",
            new TcpDeviceSendRequest("ASK_CLIENT", Operation: "SendAndReceive", StripDelimiter: true, ResponseTimeoutMs: 2500),
            cts.Token);
        await clientReplyTask;

        roundTrip.Success.Should().BeTrue(roundTrip.Message);
        roundTrip.Response.Should().Be("CLIENT_ACK");
        roundTrip.BytesReceived.Should().Be(11);

        // 3. 停止 Server 后不应残留取消导致的误报 LastError
        var stop = await manager.StopServerAsync("server", cts.Token);
        stop.Success.Should().BeTrue(stop.Message);
        stop.Status!.IsListening.Should().BeFalse();
        stop.Status.LastError.Should().BeEmpty();
    }

    [Fact]
    public async Task SendAsync_WhenPeerClosesAfterReceivingCommand_ShouldNotReplayNonIdempotentPayload()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var receivedCommands = 0;
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                using var peer = await listener.AcceptTcpClientAsync(cts.Token);
                await using var stream = peer.GetStream();
                var buf = new byte[64];
                var n = await stream.ReadAsync(buf, cts.Token);
                if (n > 0)
                {
                    Interlocked.Increment(ref receivedCommands);
                }
                // 处理命令后不回包直接关闭连接
            }
        }, CancellationToken.None);

        var profile = CreateClientProfile("no-replay", port);
        profile.Reconnect = true;
        await using var manager = CreateManager(profile);

        try
        {
            var result = await manager.SendAsync("no-replay", new TcpDeviceSendRequest("FIRE_ONCE", Operation: "SendAndReceive"), cts.Token);
            result.Success.Should().BeFalse("对端收包后未回响应关闭连接时必须报告失败而非重发非幂等指令");
            Volatile.Read(ref receivedCommands).Should().Be(1, "命令已发出后绝不得自动重发第二次");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task ServerMode_MultiClientSendAndReceive_ShouldMatchTargetClientAndPreserveOtherClientMessages()
    {
        var port = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-multi", port);
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingLf;
        await using var manager = CreateManager(profile);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        (await manager.StartServerAsync("srv-multi", cts.Token)).Success.Should().BeTrue();

        using var clientA = new TcpClient();
        await clientA.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamA = clientA.GetStream();
        await Task.Delay(50, cts.Token);

        using var clientB = new TcpClient();
        await clientB.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamB = clientB.GetStream();
        await Task.Delay(50, cts.Token);

        // 客户端 A 主动推送消息，此时 Server 发向最新客户端 B 的 SendAndReceive 不得串读 A 的消息
        await streamA.WriteAsync(Encoding.UTF8.GetBytes("PUSH_FROM_A\n"), cts.Token);
        await streamA.FlushAsync(cts.Token);
        await WaitForFramesAsync(manager, "srv-multi", f => f.Direction == "Rx" && f.Text.Contains("PUSH_FROM_A"), cts.Token);

        var clientBReply = Task.Run(async () =>
        {
            var buf = new byte[64];
            var n = await streamB.ReadAsync(buf, cts.Token);
            Encoding.UTF8.GetString(buf, 0, n).Should().Be("ASK_B\n");
            await Task.Delay(40, cts.Token);
            await streamB.WriteAsync(Encoding.UTF8.GetBytes("REPLY_FROM_B\n"), cts.Token);
            await streamB.FlushAsync(cts.Token);
        }, cts.Token);

        var roundTrip = await manager.SendAsync(
            "srv-multi",
            new TcpDeviceSendRequest("ASK_B", Operation: "SendAndReceive", StripDelimiter: true, ResponseTimeoutMs: 2500),
            cts.Token);
        await clientBReply;

        roundTrip.Success.Should().BeTrue(roundTrip.Message);
        roundTrip.Response.Should().Be("REPLY_FROM_B");

        // 客户端 A 的未消费消息必须依然完整保留，可供后续 ReceiveOnly 读出
        var fromA = await manager.SendAsync(
            "srv-multi",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", StripDelimiter: true, ResponseTimeoutMs: 2500),
            cts.Token);
        fromA.Success.Should().BeTrue(fromA.Message);
        fromA.Response.Should().Be("PUSH_FROM_A");
    }

    [Fact]
    public async Task ServerMode_RequestFramingOverride_ShouldHonorFixedLengthAcrossDelayedFragments()
    {
        var port = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-fixed-override", port);
        profile.FrameMode = TcpCommunicationProfile.FrameModeRaw;
        await using var manager = CreateManager(profile);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        (await manager.StartServerAsync("srv-fixed-override", cts.Token)).Success.Should().BeTrue();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var stream = client.GetStream();

        var sendTask = Task.Run(async () =>
        {
            await Task.Delay(30, cts.Token);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("12345"), cts.Token);
            await stream.FlushAsync(cts.Token);
            await Task.Delay(60, cts.Token); // 超过 20ms Raw 静默间隔
            await stream.WriteAsync(Encoding.UTF8.GetBytes("67890"), cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        var received = await manager.SendAsync(
            "srv-fixed-override",
            new TcpDeviceSendRequest(
                Operation: "ReceiveOnly",
                ReceiveEndModeOverride: "FixedLength",
                FixedLengthOverride: 10,
                ResponseTimeoutMs: 2500),
            cts.Token);
        await sendTask;

        received.Success.Should().BeTrue(received.Message);
        received.Response.Should().Be("1234567890");
        received.BytesReceived.Should().Be(10);
    }

    [Fact]
    public async Task PartialFrameDisconnect_FixedLengthAndDelimiter_ShouldFailAndDisconnectSession()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var client = await listener.AcceptTcpClientAsync(cts.Token);
                await using var stream = client.GetStream();
                var buf = new byte[64];
                _ = await stream.ReadAsync(buf, cts.Token);
                // 仅发送 4 字节不完整数据后直接关闭连接
                await stream.WriteAsync(Encoding.UTF8.GetBytes("PART"), cts.Token);
                await stream.FlushAsync(cts.Token);
                client.Client.Shutdown(SocketShutdown.Both);
            }
        }, CancellationToken.None);

        await using var manager = CreateManager(CreateClientProfile("partial", port));

        try
        {
            var fixedResult = await manager.SendAsync(
                "partial",
                new TcpDeviceSendRequest("REQ1", ReceiveEndModeOverride: "FixedLength", FixedLengthOverride: 10),
                cts.Token);

            fixedResult.Success.Should().BeFalse("半包提前断连绝不能当成功返回");
            fixedResult.Message.Should().Contain("提前关闭");
            fixedResult.Status!.IsConnected.Should().BeFalse();
            (await manager.GetStatusAsync("partial", cts.Token)).IsConnected.Should().BeFalse();

            var delimiterResult = await manager.SendAsync(
                "partial",
                new TcpDeviceSendRequest("REQ2", ReceiveEndModeOverride: "Delimiter", DelimiterOverride: "\r\n"),
                cts.Token);

            delimiterResult.Success.Should().BeFalse("未收齐结束符即断连绝不能当成功返回");
            delimiterResult.Message.Should().Contain("提前关闭");
            delimiterResult.Status!.IsConnected.Should().BeFalse();
            (await manager.GetStatusAsync("partial", cts.Token)).IsConnected.Should().BeFalse();
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task OversizeFrameBeyond1MB_ShouldFailAndDisconnectToPreventDesync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(cts.Token);
                await using var stream = client.GetStream();
                var buf = new byte[64];
                _ = await stream.ReadAsync(buf, cts.Token);

                var chunk = new byte[65536];
                Array.Fill(chunk, (byte)'A');
                // 连续发送 17 * 64KB > 1MB 且不含结束符
                for (var i = 0; i < 17; i++)
                {
                    await stream.WriteAsync(chunk, cts.Token);
                }

                await stream.FlushAsync(cts.Token);
            }
            catch
            {
                // 客户端检测到超限后会主动断连
            }
        }, CancellationToken.None);

        await using var manager = CreateManager(CreateClientProfile("oversize", port));

        try
        {
            var result = await manager.SendAsync(
                "oversize",
                new TcpDeviceSendRequest("FLOOD", ReceiveEndModeOverride: "Delimiter", DelimiterOverride: "\r\n"),
                cts.Token);

            result.Success.Should().BeFalse();
            result.Message.Should().Contain("1MB");
            result.Status!.IsConnected.Should().BeFalse();
            (await manager.GetStatusAsync("oversize", cts.Token)).IsConnected.Should().BeFalse();
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task RawResponseReader_WithDeterministicChunks_ShouldReturnFullResponseAcrossTwentyRuns()
    {
        for (var iteration = 1; iteration <= 20; iteration++)
        {
            await using var stream = await ChunkedNetworkStream.CreateAsync(
                Encoding.UTF8.GetBytes("ACK:"),
                Encoding.UTF8.GetBytes("OK;score=98.5"));

            var response = await InvokeRawFrameReaderAsync(stream);

            Encoding.UTF8.GetString(response).Should().Be("ACK:OK;score=98.5");
            stream.ReadCount.Should().Be(2, $"run {iteration} exposes exactly two deterministic chunks");
        }
    }

    [Fact]
    public async Task StartServerAsync_WhenPortOccupied_ShouldReturnControlledError()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        await using var manager = CreateManager(CreateServerProfile("server", port));

        var result = await manager.StartServerAsync("server");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("监听失败");
    }

    [Fact]
    public async Task GetStatusAsync_ForConfiguredIdleServerProfile_ShouldReportServerMode()
    {
        var port = GetFreeLoopbackPort();
        await using var manager = CreateManager(CreateServerProfile("idle-srv", port));

        var status = await manager.GetStatusAsync("  idle-srv  ");

        status.ProfileId.Should().Be("idle-srv");
        status.Mode.Should().Be(TcpCommunicationProfile.ModeServer);
        status.IsListening.Should().BeFalse();
    }

    [Fact]
    public async Task SendAsync_ConcurrentWithDisconnect_ShouldNeverThrowObjectDisposedException()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var serverTask = RunConcurrentEchoServerAsync(listener, cts.Token);
        await using var manager = CreateManager(CreateClientProfile("stress", port));

        try
        {
            var initialConnect = await manager.ConnectAsync("stress", cts.Token);
            initialConnect.Success.Should().BeTrue(initialConnect.Message);

            var disposedExceptions = new ConcurrentBag<Exception>();
            var workers = new List<Task>();

            for (var i = 0; i < 6; i++)
            {
                var workerIndex = i;
                workers.Add(Task.Run(async () =>
                {
                    for (var round = 0; round < 15 && !cts.IsCancellationRequested; round++)
                    {
                        try
                        {
                            var send = await manager.SendAsync(
                                "stress",
                                new TcpDeviceSendRequest($"W{workerIndex}-{round}", WaitResponse: true, ResponseTimeoutMs: 1000),
                                cts.Token);
                            if (send.Message.Contains(nameof(ObjectDisposedException), StringComparison.OrdinalIgnoreCase))
                            {
                                disposedExceptions.Add(new InvalidOperationException(send.Message));
                            }
                        }
                        catch (ObjectDisposedException ex)
                        {
                            disposedExceptions.Add(ex);
                        }
                    }
                }, cts.Token));
            }

            workers.Add(Task.Run(async () =>
            {
                for (var round = 0; round < 20 && !cts.IsCancellationRequested; round++)
                {
                    try
                    {
                        await manager.DisconnectAsync("stress", cts.Token);
                        await Task.Delay(5, cts.Token);
                        await manager.ConnectAsync("stress", cts.Token);
                    }
                    catch (ObjectDisposedException ex)
                    {
                        disposedExceptions.Add(ex);
                    }
                }
            }, cts.Token));

            await Task.WhenAll(workers);
            disposedExceptions.Should().BeEmpty("并发 SendAsync 与 DisconnectAsync 不应出现 ObjectDisposedException");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task SendAsync_WhenCancelledMidRead_ShouldDiscardSessionAndPreventStaleResponseDesync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var connectionCount = 0;
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(serverCts.Token);
                var currentConn = Interlocked.Increment(ref connectionCount);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (client)
                        await using (var stream = client.GetStream())
                        {
                            var buffer = new byte[256];
                            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), serverCts.Token);
                            if (read <= 0)
                            {
                                return;
                            }

                            if (currentConn == 1)
                            {
                                await Task.Delay(400, serverCts.Token);
                            }

                            await stream.WriteAsync(buffer.AsMemory(0, read), serverCts.Token);
                            await stream.FlushAsync(serverCts.Token);
                        }
                    }
                    catch
                    {
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);

        await using var manager = CreateManager(CreateClientProfile("cancel-desync", port));

        try
        {
            var connected = await manager.ConnectAsync("cancel-desync", serverCts.Token);
            connected.Success.Should().BeTrue(connected.Message);

            using var firstCallCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
            var cancelledAction = () => manager.SendAsync(
                "cancel-desync",
                new TcpDeviceSendRequest("FIRST", WaitResponse: true, ResponseTimeoutMs: 2500),
                firstCallCts.Token);

            await cancelledAction.Should().ThrowAsync<OperationCanceledException>();

            var statusAfterCancel = await manager.GetStatusAsync("cancel-desync", serverCts.Token);
            statusAfterCancel.IsConnected.Should().BeFalse("中途取消等待响应必须丢弃旧会话");

            var second = await manager.SendAsync(
                "cancel-desync",
                new TcpDeviceSendRequest("SECOND", WaitResponse: true, ResponseTimeoutMs: 2500),
                serverCts.Token);
            second.Success.Should().BeTrue(second.Message);
            second.Response.Should().Be("SECOND");
            Volatile.Read(ref connectionCount).Should().BeGreaterThanOrEqualTo(2);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await IgnoreServerTerminationAsync(serverTask);
        }
    }

    [Fact]
    public async Task ReceiveOnly_ServerMode_WhenShortLivedClientSendsAndDisconnectsBeforeReceive_ShouldPreserveUnreadMessages()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listenPort = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-short-lived", listenPort);
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingLf;

        await using var manager = CreateManager(profile);
        var started = await manager.StartServerAsync("srv-short-lived", cts.Token);
        started.Success.Should().BeTrue(started.Message);

        using (var client = new TcpClient { NoDelay = true })
        {
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            await using var stream = client.GetStream();
            var payload = Encoding.UTF8.GetBytes("FRAME-1\nFRAME-2\n");
            await stream.WriteAsync(payload, cts.Token);
            await stream.FlushAsync(cts.Token);
        }

        // Wait until the server read loop has received the frames and observed the client disconnect.
        await WaitForFramesAsync(manager, "srv-short-lived", f => f.Direction == "Rx" && f.Text.Contains("FRAME-2"), cts.Token);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = await manager.GetStatusAsync("srv-short-lived", cts.Token);
            if (status.ConnectedClients == 0)
            {
                break;
            }

            await Task.Delay(20, cts.Token);
        }

        var first = await manager.SendAsync(
            "srv-short-lived",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 2000, StripDelimiter: true),
            cts.Token);
        first.Success.Should().BeTrue(first.Message);
        first.Response.Should().Be("FRAME-1");

        var second = await manager.SendAsync(
            "srv-short-lived",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 2000, StripDelimiter: true),
            cts.Token);
        second.Success.Should().BeTrue(second.Message);
        second.Response.Should().Be("FRAME-2");
    }

    [Fact]
    public async Task ReceiveOnly_ServerMode_WhenClientASendsPartialLineAndClientBSendsCompleteLine_ShouldReturnClientBFrame()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listenPort = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-partial-vs-complete", listenPort);
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingLf;

        await using var manager = CreateManager(profile);
        var started = await manager.StartServerAsync("srv-partial-vs-complete", cts.Token);
        started.Success.Should().BeTrue(started.Message);

        using var clientA = new TcpClient { NoDelay = true };
        using var clientB = new TcpClient { NoDelay = true };
        await clientA.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
        await clientB.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);

        await using var streamA = clientA.GetStream();
        await using var streamB = clientB.GetStream();

        // Client A sends an incomplete line without newline and stays connected.
        var partialA = Encoding.UTF8.GetBytes("PARTIAL-A");
        await streamA.WriteAsync(partialA, cts.Token);
        await streamA.FlushAsync(cts.Token);
        await Task.Delay(50, cts.Token);

        // Client B sends a complete newline-terminated frame.
        var completeB = Encoding.UTF8.GetBytes("COMPLETE-B\n");
        await streamB.WriteAsync(completeB, cts.Token);
        await streamB.FlushAsync(cts.Token);
        await WaitForFramesAsync(manager, "srv-partial-vs-complete", f => f.Direction == "Rx" && f.Text.Contains("COMPLETE-B"), cts.Token);

        var received = await manager.SendAsync(
            "srv-partial-vs-complete",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 1500, StripDelimiter: true),
            cts.Token);
        received.Success.Should().BeTrue(received.Message);
        received.Response.Should().Be("COMPLETE-B");

        // Now complete Client A's line and verify it is received intact.
        var tailA = Encoding.UTF8.GetBytes("-END\n");
        await streamA.WriteAsync(tailA, cts.Token);
        await streamA.FlushAsync(cts.Token);

        var receivedA = await manager.SendAsync(
            "srv-partial-vs-complete",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 1500, StripDelimiter: true),
            cts.Token);
        receivedA.Success.Should().BeTrue(receivedA.Message);
        receivedA.Response.Should().Be("PARTIAL-A-END");
    }

    [Fact]
    public async Task ReceiveOnly_ServerMode_ConcurrentWithSendAndReceive_ShouldNotStealTargetClientResponse()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listenPort = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-req-vs-rx", listenPort);
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingLf;

        await using var manager = CreateManager(profile);
        var started = await manager.StartServerAsync("srv-req-vs-rx", cts.Token);
        started.Success.Should().BeTrue(started.Message);

        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
        await using var stream = client.GetStream();

        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < deadline && (await manager.GetStatusAsync("srv-req-vs-rx", cts.Token)).ConnectedClients == 0)
        {
            await Task.Delay(20, cts.Token);
        }

        // Start a client responder that delays slightly so ReceiveOnly overlaps while SendAndReceive awaits the reply.
        var clientResponder = Task.Run(async () =>
        {
            var buf = new byte[128];
            var read = await stream.ReadAsync(buf, cts.Token);
            Encoding.UTF8.GetString(buf, 0, read).Should().Be("CMD\n");
            await Task.Delay(120, cts.Token);
            var reply = Encoding.UTF8.GetBytes("CMD-REPLY\n");
            await stream.WriteAsync(reply, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        var sendAndReceiveTask = manager.SendAsync(
            "srv-req-vs-rx",
            new TcpDeviceSendRequest("CMD", Operation: "SendAndReceive", ResponseTimeoutMs: 2500, StripDelimiter: true),
            cts.Token);

        // Give SendAndReceive a moment to reserve the client's buffer and transmit CMD, then issue overlapping ReceiveOnly.
        await Task.Delay(40, cts.Token);
        var receiveOnlyTask = manager.SendAsync(
            "srv-req-vs-rx",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 250, StripDelimiter: true),
            cts.Token);

        await clientResponder;
        var sendResult = await sendAndReceiveTask;
        var receiveOnlyResult = await receiveOnlyTask;

        sendResult.Success.Should().BeTrue(sendResult.Message);
        sendResult.Response.Should().Be("CMD-REPLY");
        receiveOnlyResult.Success.Should().BeFalse("ReceiveOnly must not steal an in-flight SendAndReceive response");
    }

    [Fact]
    public async Task ReceiveOnly_ServerMode_WhenBufferOverflowsLimit_ShouldFailInsteadOfReturningMisalignedFrame()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listenPort = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-overflow", listenPort);
        profile.FrameMode = TcpCommunicationProfile.FrameModeFixedLength;
        profile.FixedLength = 3;

        await using var manager = CreateManager(profile);
        var started = await manager.StartServerAsync("srv-overflow", cts.Token);
        started.Success.Should().BeTrue(started.Message);

        using (var client = new TcpClient { NoDelay = true })
        {
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            await using var stream = client.GetStream();

            // Send > 2 MB of repeated 3-byte "ABC" frames without reading, triggering buffer overflow protection.
            var pattern = new byte[3 * 1024];
            for (var i = 0; i < pattern.Length; i += 3)
            {
                pattern[i] = (byte)'A';
                pattern[i + 1] = (byte)'B';
                pattern[i + 2] = (byte)'C';
            }

            var totalSent = 0;
            try
            {
                while (totalSent <= (2 * 1024 * 1024) + (32 * 1024))
                {
                    await stream.WriteAsync(pattern, cts.Token);
                    totalSent += pattern.Length;
                }

                await stream.FlushAsync(cts.Token);
            }
            catch (IOException)
            {
                // Server disconnects the overflowing client immediately to preserve framing integrity.
            }
        }

        // Wait briefly for server read loop to disconnect and archive the overflow fault.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline && (await manager.GetStatusAsync("srv-overflow", cts.Token)).ConnectedClients > 0)
        {
            await Task.Delay(25, cts.Token);
        }

        var result = await manager.SendAsync(
            "srv-overflow",
            new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 2000),
            cts.Token);
        result.Success.Should().BeFalse("overflowed buffer must report framing desync instead of returning shifted bytes like 'BCA'");
        result.Message.Should().Contain("2MB");
    }

    [Fact]
    public async Task SendAndReceive_ServerMode_WhenTimeoutAfterWrite_ShouldRetireClientToPreventDelayedResponseContamination()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listenPort = GetFreeLoopbackPort();
        var profile = CreateServerProfile("srv-timeout-retire", listenPort);
        profile.FrameMode = TcpCommunicationProfile.FrameModeLine;
        profile.LineEnding = TcpCommunicationProfile.LineEndingLf;

        await using var manager = CreateManager(profile);
        var started = await manager.StartServerAsync("srv-timeout-retire", cts.Token);
        started.Success.Should().BeTrue(started.Message);

        using var slowClient = new TcpClient { NoDelay = true };
        await slowClient.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
        await using var slowStream = slowClient.GetStream();

        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < deadline && (await manager.GetStatusAsync("srv-timeout-retire", cts.Token)).ConnectedClients == 0)
        {
            await Task.Delay(20, cts.Token);
        }

        // First request times out after transmission; server must retire the slow client so its delayed reply cannot contaminate later requests.
        var first = await manager.SendAsync(
            "srv-timeout-retire",
            new TcpDeviceSendRequest("REQ-A", Operation: "SendAndReceive", ResponseTimeoutMs: 120, StripDelimiter: true),
            cts.Token);
        first.Success.Should().BeFalse();

        var statusAfterTimeout = await manager.GetStatusAsync("srv-timeout-retire", cts.Token);
        statusAfterTimeout.ConnectedClients.Should().Be(0, "server must retire the desynchronized client after a post-write SendAndReceive timeout");

        // Next SendAndReceive without a newly connected client must fail rather than reusing the timed-out client.
        var second = await manager.SendAsync(
            "srv-timeout-retire",
            new TcpDeviceSendRequest("REQ-B", Operation: "SendAndReceive", ResponseTimeoutMs: 300, StripDelimiter: true),
            cts.Token);
        second.Success.Should().BeFalse();
        second.Message.Should().Contain("没有已连接客户端");
    }

    private static TcpDeviceManager CreateManager(params TcpCommunicationProfile[] profiles)
    {
        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles = [.. profiles];
        config.Normalize();

        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        return new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());
    }

    private static TcpCommunicationProfile CreateClientProfile(string id, int port)
    {
        return new TcpCommunicationProfile
        {
            Id = id,
            Name = id,
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            Encoding = TcpCommunicationProfile.EncodingUtf8,
            FrameMode = TcpCommunicationProfile.FrameModeRaw,
            TimeoutMs = 2500,
            Reconnect = true
        };
    }

    private static TcpCommunicationProfile CreateServerProfile(string id, int port)
    {
        return new TcpCommunicationProfile
        {
            Id = id,
            Name = id,
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeServer,
            LocalHost = "127.0.0.1",
            LocalPort = port,
            Encoding = TcpCommunicationProfile.EncodingUtf8,
            FrameMode = TcpCommunicationProfile.FrameModeRaw,
            TimeoutMs = 2500
        };
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task RunSingleEchoServerAsync(
        TcpListener listener,
        string expectedRequest,
        string responseText,
        CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var buffer = new byte[expectedRequest.Length];
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        Encoding.UTF8.GetString(buffer, 0, offset).Should().Be(expectedRequest);
        var response = Encoding.UTF8.GetBytes(responseText);
        await stream.WriteAsync(response, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        client.Client.Shutdown(SocketShutdown.Send);
    }

    private static async Task RunTaggedResponderServerAsync(
        TcpListener listener,
        string replyTag,
        CancellationToken cancellationToken)
    {
        var replyBytes = Encoding.UTF8.GetBytes(replyTag);
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(cancellationToken);
            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var buffer = new byte[256];
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                            if (read == 0)
                            {
                                break;
                            }

                            await stream.WriteAsync(replyBytes, cancellationToken);
                            await stream.FlushAsync(cancellationToken);
                        }
                    }
                }
                catch
                {
                }
            }, CancellationToken.None);
        }
    }

    private static async Task RunConcurrentEchoServerAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(cancellationToken);
            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var buffer = new byte[256];
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                            if (read == 0)
                            {
                                break;
                            }

                            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            await stream.FlushAsync(cancellationToken);
                        }
                    }
                }
                catch
                {
                }
            }, CancellationToken.None);
        }
    }

    private static async Task<byte[]> InvokeRawFrameReaderAsync(NetworkStream stream)
    {
        var method = typeof(TcpDeviceManager).GetMethod(
            "ReadRawFrameAsync",
            BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var invocation = method!.Invoke(null, [stream, null, cts.Token]);
        invocation.Should().BeAssignableTo<Task<byte[]>>();
        return await (Task<byte[]>)invocation!;
    }

    private sealed class ChunkedNetworkStream : NetworkStream
    {
        private readonly TcpClient _owner;
        private readonly byte[][] _chunks;
        private int _nextChunk;
        private int _readCount;

        private ChunkedNetworkStream(TcpClient owner, byte[][] chunks)
            : base(owner.Client, ownsSocket: true)
        {
            _owner = owner;
            _chunks = chunks;
        }

        public int ReadCount => Volatile.Read(ref _readCount);

        public override bool DataAvailable => Volatile.Read(ref _nextChunk) < _chunks.Length;

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = Interlocked.Increment(ref _nextChunk) - 1;
            if (index >= _chunks.Length)
            {
                return ValueTask.FromResult(0);
            }

            var chunk = _chunks[index];
            if (chunk.Length > buffer.Length)
            {
                throw new InvalidOperationException("The deterministic test buffer is smaller than the next chunk.");
            }

            chunk.AsMemory().CopyTo(buffer);
            Interlocked.Increment(ref _readCount);
            return ValueTask.FromResult(chunk.Length);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _owner.Dispose();
            }
        }

        public static async Task<ChunkedNetworkStream> CreateAsync(params byte[][] chunks)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var client = new TcpClient { NoDelay = true };
            try
            {
                var endpoint = (IPEndPoint)listener.LocalEndpoint;
                var connectTask = client.ConnectAsync(endpoint.Address, endpoint.Port);
                using var peer = await listener.AcceptTcpClientAsync();
                await connectTask;
                listener.Stop();
                return new ChunkedNetworkStream(client, chunks);
            }
            catch
            {
                client.Dispose();
                listener.Stop();
                throw;
            }
        }
    }

    private static async Task<IReadOnlyList<TcpFrameLogEntry>> WaitForFramesAsync(
        TcpDeviceManager manager,
        string profileId,
        Func<TcpFrameLogEntry, bool> predicate,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var frames = await manager.GetFramesAsync(profileId, cancellationToken);
            if (frames.Any(predicate))
            {
                return frames;
            }

            await Task.Delay(25, cancellationToken);
        }

        return await manager.GetFramesAsync(profileId, cancellationToken);
    }

    private static async Task IgnoreServerTerminationAsync(Task serverTask)
    {
        try
        {
            await serverTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
