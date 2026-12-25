using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "communication", Suites = "ServicesRegression")]
public sealed class CommunicationProfilePhase1Tests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.0.0.42", true)]
    [InlineData(" 127.0.0.1 ", true)]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("::1", true)]
    [InlineData("[::1]", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("plc.local", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void LoopbackHostGuard_ShouldStrictlyAcceptOnlyLoopbackHosts(string? host, bool expected)
    {
        LoopbackHostGuard.IsLoopback(host).Should().Be(expected);
    }

    [Fact]
    public async Task ValidatorAndService_ShouldRejectNonLoopbackSandboxLiveTest_ForPlcAndTcp()
    {
        var nonLoopbackPlc = new PlcExecutionResourceProfile
        {
            Id = "plc-lan",
            Name = "产线 PLC",
            Enabled = true,
            Protocol = ExecutionPlcProtocols.SiemensS7,
            Host = "192.168.1.20",
            Port = 102,
            AllowSandboxLiveTest = true,
            Bindings =
            [
                new PlcExecutionResourceBinding
                {
                    Address = "DB1.DBW100",
                    DataType = "Word",
                    CanRead = true,
                    MaxElementCount = 1
                }
            ]
        };
        var nonLoopbackTcpClient = new TcpCommunicationProfile
        {
            Id = "tcp-lan-client",
            Name = "远端机械手",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "192.168.1.30",
            RemotePort = 9000,
            AllowSandboxLiveTest = true
        };
        var nonLoopbackTcpServer = new TcpCommunicationProfile
        {
            Id = "tcp-any-server",
            Name = "全网卡服务端",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeServer,
            LocalHost = "0.0.0.0",
            LocalPort = 9001,
            AllowSandboxLiveTest = true
        };

        var errors = CommunicationProfileValidator.ValidateAll(
            [nonLoopbackPlc],
            [nonLoopbackTcpClient, nonLoopbackTcpServer],
            []);

        errors.Should().Contain(e => e.Field == "plcProfiles[0].allowSandboxLiveTest" && e.Message.Contains("回环地址"));
        errors.Should().Contain(e => e.Field == "tcpProfiles[0].allowSandboxLiveTest" && e.Message.Contains("回环地址"));
        errors.Should().Contain(e => e.Field == "tcpProfiles[1].allowSandboxLiveTest" && e.Message.Contains("回环地址"));

        var tempConfigPath = Path.Combine(Path.GetTempPath(), $"cv_comm_p1_sandbox_{Guid.NewGuid():N}.json");
        try
        {
            var svc = CreateProfileService(tempConfigPath);
            var initial = await svc.GetProfilesAsync();
            var save = await svc.SaveProfilesAsync(initial.Revision, [nonLoopbackPlc], [nonLoopbackTcpClient], []);

            save.IsSuccess.Should().BeFalse();
            save.ErrorCode.Should().Be("APP_CONFIG_VALIDATION_FAILED");
            save.Errors.Should().Contain(e => e.Field == "plcProfiles[0].allowSandboxLiveTest");
            save.Errors.Should().Contain(e => e.Field == "tcpProfiles[0].allowSandboxLiveTest");

            // 回环地址开启 AllowSandboxLiveTest 应放行
            nonLoopbackPlc.Host = "127.0.0.1";
            nonLoopbackTcpClient.RemoteHost = "localhost";
            nonLoopbackTcpServer.LocalHost = "::1";
            CommunicationProfileValidator.ValidateAll([nonLoopbackPlc], [nonLoopbackTcpClient, nonLoopbackTcpServer], [])
                .Should().BeEmpty();
        }
        finally
        {
            CleanupTempConfig(tempConfigPath);
        }
    }

    [Fact]
    public async Task TcpAllowedOperations_ShouldBeEnforcedAcrossValidatorResolverAuthorityAndManager()
    {
        // 1. Validator rejects unknown operation names
        var invalidOpProfile = new TcpCommunicationProfile
        {
            Id = "tcp-bad-op",
            Name = "非法操作权限",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 9000,
            AllowedOperations = ["ReceiveOnly", "UnknownOp"]
        };
        CommunicationProfileValidator.ValidateAll([], [invalidOpProfile], [])
            .Should().Contain(e => e.Field == "tcpProfiles[0].allowedOperations");

        // 2. Resolver enforces AllowedOperations (empty = allow all; non-empty = allowlist)
        var receiveOnlyProfile = new TcpCommunicationProfile
        {
            Id = "tcp-rx-only",
            Name = "扫码枪只读通道",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 65123,
            AllowedOperations = [TcpCommunicationProfile.OperationReceiveOnly]
        };
        var openProfile = new TcpCommunicationProfile
        {
            Id = "tcp-open",
            Name = "全权限通道",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 65124,
            AllowedOperations = []
        };

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.AddRange([receiveOnlyProfile, openProfile]);
        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        configService.LoadAsync().Returns(Task.FromResult(config));

        var resolver = new ServerExecutionResourceProfileResolver(configService);
        resolver.ResolveTcp("tcp-rx-only", "ReceiveOnly").Resolved.Should().BeTrue();
        var deniedSendAndReceive = resolver.ResolveTcp("tcp-rx-only", "SendAndReceive");
        deniedSendAndReceive.Resolved.Should().BeFalse();
        deniedSendAndReceive.Code.Should().Be("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED");

        var deniedSendOnly = resolver.ResolveTcp("tcp-rx-only", "SendOnly");
        deniedSendOnly.Resolved.Should().BeFalse();
        deniedSendOnly.Code.Should().Be("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED");

        resolver.ResolveTcp("tcp-open", "SendOnly").Resolved.Should().BeTrue();
        resolver.ResolveTcp("tcp-open", "SendAndReceive").Resolved.Should().BeTrue();

        // 3. Authority enforces Operation at preflight (including default SendAndReceive and enum label suffix)
        var authority = new ServerExecutionResourceAuthority(configService, resolver);

        var defaultOpNode = CreateTcpOperator("tcp-rx-only", operation: null);
        var defaultOpAuth = authority.Validate(CreateStoredSnapshot(defaultOpNode));
        defaultOpAuth.Allowed.Should().BeFalse();
        defaultOpAuth.Code.Should().Be("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED");

        var allowedOpNode = CreateTcpOperator("tcp-rx-only", operation: "ReceiveOnly|仅接收");
        authority.Validate(CreateStoredSnapshot(allowedOpNode)).Allowed.Should().BeTrue();

        // 4. TcpDeviceManager.SendAsync rejects unauthorized operations before connecting
        await using var manager = new TcpDeviceManager(configService, NullLogger<TcpDeviceManager>.Instance);
        var sendOnlyResult = await manager.SendAsync(
            "tcp-rx-only",
            new TcpDeviceSendRequest("PING", Operation: "SendOnly", WaitResponse: false));
        sendOnlyResult.Success.Should().BeFalse();
        sendOnlyResult.Message.Should().Contain("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED");

        var sendAndReceiveResult = await manager.SendAsync(
            "tcp-rx-only",
            new TcpDeviceSendRequest("PING", Operation: "SendAndReceive", WaitResponse: true));
        sendAndReceiveResult.Success.Should().BeFalse();
        sendAndReceiveResult.Message.Should().Contain("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED");
    }

    [Fact]
    public void ResolvePlc_ShouldPassThroughAllowSandboxLiveTestAndBindingMetadata()
    {
        var config = new AppConfig();
        config.ExecutionResources.PlcProfiles.Add(new PlcExecutionResourceProfile
        {
            Id = "plc-sim-s7",
            Name = "本地 S7 虚拟 PLC",
            Description = "工位1回环沙盒测试 PLC",
            Enabled = true,
            Protocol = ExecutionPlcProtocols.SiemensS7,
            Host = "127.0.0.1",
            Port = 102,
            CpuType = "S71200",
            Rack = 0,
            Slot = 1,
            AllowSandboxLiveTest = true,
            Bindings =
            [
                new PlcExecutionResourceBinding
                {
                    Address = "DB1.DBW100",
                    Name = "检测结果字",
                    Description = "1=OK, 2=NG",
                    DataType = "Int16",
                    CanRead = true,
                    CanWrite = true,
                    MaxElementCount = 4
                }
            ]
        });

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(configService);

        var resolved = resolver.ResolvePlc(
            "plc-sim-s7",
            new PlcExecutionResourceRequest(ExecutionPlcProtocols.SiemensS7, "DB1.DBW100", "Write", 1));

        resolved.Resolved.Should().BeTrue(resolved.Message);
        resolved.Resource.Should().NotBeNull();
        resolved.Resource!.AllowSandboxLiveTest.Should().BeTrue();
        resolved.Resource.BindingName.Should().Be("检测结果字");
        resolved.Resource.BindingDescription.Should().Be("1=OK, 2=NG");
    }

    [Fact]
    public async Task SaveAndGetSelectableOptions_ShouldPersistAndExposeDescriptionsBindingsAndSandboxFlags()
    {
        var tempConfigPath = Path.Combine(Path.GetTempPath(), $"cv_comm_p1_opts_{Guid.NewGuid():N}.json");
        try
        {
            var svc = CreateProfileService(tempConfigPath);
            var initial = await svc.GetProfilesAsync();

            var plc = new PlcExecutionResourceProfile
            {
                Id = "plc-line1",
                Name = "一号线主 PLC",
                Description = "负责拍照触发与结果回写",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.ModbusTcp,
                Host = "127.0.0.1",
                Port = 502,
                AllowSandboxLiveTest = true,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "100",
                        Name = "触发信号",
                        Description = "上升沿触发视觉拍照",
                        DataType = "Word",
                        CanRead = true,
                        CanWrite = false,
                        MaxElementCount = 2,
                        AllowedFunctionCodes = ["ReadHolding"]
                    },
                    new PlcExecutionResourceBinding
                    {
                        Address = "101",
                        Name = "OK/NG结果",
                        Description = "1=OK, 2=NG",
                        DataType = "Word",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 1,
                        AllowedFunctionCodes = ["ReadHolding", "WriteSingle"]
                    }
                ]
            };

            var tcp = new TcpCommunicationProfile
            {
                Id = "tcp-scanner",
                Name = "上料扫码枪",
                Description = "只读接收产品条码，以 CRLF 结束",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "127.0.0.1",
                RemotePort = 9200,
                FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
                Delimiter = "\\r\\n",
                StripDelimiter = true,
                AllowedOperations = [TcpCommunicationProfile.OperationReceiveOnly],
                AllowSandboxLiveTest = true
            };

            var saved = await svc.SaveProfilesAsync(initial.Revision, [plc], [tcp], []);
            saved.IsSuccess.Should().BeTrue(saved.Message);

            // Re-read persisted profiles to ensure ClonePlcProfiles / CloneTcpProfiles preserve new fields
            var reloaded = await svc.GetProfilesAsync();
            reloaded.IsHealthy.Should().BeTrue();
            var savedPlc = reloaded.PlcProfiles.Should().ContainSingle().Subject;
            savedPlc.Description.Should().Be("负责拍照触发与结果回写");
            savedPlc.AllowSandboxLiveTest.Should().BeTrue();
            savedPlc.Bindings.Should().HaveCount(2);
            savedPlc.Bindings[0].Name.Should().Be("触发信号");
            savedPlc.Bindings[0].Description.Should().Be("上升沿触发视觉拍照");
            savedPlc.Bindings[1].Name.Should().Be("OK/NG结果");
            savedPlc.Bindings[1].Description.Should().Be("1=OK, 2=NG");

            var savedTcp = reloaded.TcpProfiles.Should().ContainSingle().Subject;
            savedTcp.Description.Should().Be("只读接收产品条码，以 CRLF 结束");
            savedTcp.FrameMode.Should().Be(TcpCommunicationProfile.FrameModeDelimiter);
            savedTcp.Delimiter.Should().Be("\\r\\n");
            savedTcp.StripDelimiter.Should().BeTrue();
            savedTcp.AllowedOperations.Should().Equal(TcpCommunicationProfile.OperationReceiveOnly);
            savedTcp.AllowSandboxLiveTest.Should().BeTrue();

            // Selectable options snapshot exposes metadata for Studio & AI context
            var options = await svc.GetSelectableOptionsAsync();
            var plcOption = options.PlcProfiles.Should().ContainSingle().Subject;
            plcOption.Description.Should().Be("负责拍照触发与结果回写");
            plcOption.AllowSandboxLiveTest.Should().BeTrue();
            plcOption.Bindings.Should().HaveCount(2);
            plcOption.Bindings![0].Address.Should().Be("100");
            plcOption.Bindings[0].Name.Should().Be("触发信号");
            plcOption.Bindings[0].Description.Should().Be("上升沿触发视觉拍照");
            plcOption.Bindings[1].AllowedFunctionCodes.Should().BeEquivalentTo(["ReadHolding", "WriteSingle"]);

            var tcpOption = options.TcpProfiles.Should().ContainSingle().Subject;
            tcpOption.Description.Should().Be("只读接收产品条码，以 CRLF 结束");
            tcpOption.AllowSandboxLiveTest.Should().BeTrue();
            tcpOption.AllowedOperations.Should().Equal(TcpCommunicationProfile.OperationReceiveOnly);
        }
        finally
        {
            CleanupTempConfig(tempConfigPath);
        }
    }

    [Fact]
    public async Task TcpProfileDelimiterFrameMode_ShouldValidateAndFrameUsingUnescapedProfileDelimiterAndStripFlag()
    {
        // 1. Empty delimiter in Delimiter mode is rejected
        var emptyDelim = new TcpCommunicationProfile
        {
            Id = "tcp-empty-delim",
            Name = "空分隔符",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 9000,
            FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
            Delimiter = ""
        };
        CommunicationProfileValidator.ValidateAll([], [emptyDelim], [])
            .Should().Contain(e => e.Field == "tcpProfiles[0].delimiter");

        // 2. End-to-end loopback test without ReceiveEndModeOverride:
        //    - stripProfile: Delimiter="\\r\\n", StripDelimiter=true
        //    - keepProfile:  Delimiter="END",    StripDelimiter=false
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            // Connection 1: send coalesced two frames separated by \r\n
            using (var c1 = await listener.AcceptTcpClientAsync(cts.Token))
            await using (var s1 = c1.GetStream())
            {
                var buf = new byte[64];
                _ = await s1.ReadAsync(buf, cts.Token);
                await s1.WriteAsync(Encoding.UTF8.GetBytes("SN001\r\nSN002\r\n"), cts.Token);
                await s1.FlushAsync(cts.Token);
                await Task.Delay(250, cts.Token);
            }

            // Connection 2: send frame ending with END
            using (var c2 = await listener.AcceptTcpClientAsync(cts.Token))
            await using (var s2 = c2.GetStream())
            {
                var buf = new byte[64];
                _ = await s2.ReadAsync(buf, cts.Token);
                await s2.WriteAsync(Encoding.UTF8.GetBytes("OK:99END"), cts.Token);
                await s2.FlushAsync(cts.Token);
                await Task.Delay(150, cts.Token);
            }
        }, CancellationToken.None);

        var stripProfile = new TcpCommunicationProfile
        {
            Id = "tcp-delim-strip",
            Name = "分隔符剥离",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
            Delimiter = "\\r\\n",
            StripDelimiter = true,
            TimeoutMs = 3000
        };
        var keepProfile = new TcpCommunicationProfile
        {
            Id = "tcp-delim-keep",
            Name = "分隔符保留",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
            Delimiter = "END",
            StripDelimiter = false,
            TimeoutMs = 3000
        };

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.AddRange([stripProfile, keepProfile]);
        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        configService.LoadAsync().Returns(Task.FromResult(config));
        await using var manager = new TcpDeviceManager(configService, NullLogger<TcpDeviceManager>.Instance);

        try
        {
            var first = await manager.SendAsync(
                "tcp-delim-strip",
                new TcpDeviceSendRequest("READ", Operation: "SendAndReceive", ResponseTimeoutMs: 2500),
                cts.Token);
            first.Success.Should().BeTrue(first.Message);
            first.Response.Should().Be("SN001");
            first.BytesReceived.Should().Be(7);

            var second = await manager.SendAsync(
                "tcp-delim-strip",
                new TcpDeviceSendRequest(Operation: "ReceiveOnly", ResponseTimeoutMs: 2500),
                cts.Token);
            second.Success.Should().BeTrue(second.Message);
            second.Response.Should().Be("SN002");
            second.BytesReceived.Should().Be(7);

            // Disconnect first client before second connection so server loop advances cleanly
            await manager.DisconnectAsync("tcp-delim-strip", cts.Token);

            var kept = await manager.SendAsync(
                "tcp-delim-keep",
                new TcpDeviceSendRequest("QUERY", Operation: "SendAndReceive", StripDelimiter: true, ResponseTimeoutMs: 2500),
                cts.Token);
            kept.Success.Should().BeTrue(kept.Message);
            kept.Response.Should().Be("OK:99END");
            kept.BytesReceived.Should().Be(8);
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try
            {
                await serverTask;
            }
            catch
            {
                // Ignore server shutdown errors during cleanup.
            }
        }
    }

    private static CommunicationProfileService CreateProfileService(string configPath)
    {
        var configService = new JsonConfigurationService(
            NullLogger<JsonConfigurationService>.Instance,
            configPath);
        var coordinator = Substitute.For<ICommunicationLifecycleCoordinator>();
        return new CommunicationProfileService(
            configService,
            coordinator,
            NullLogger<CommunicationProfileService>.Instance);
    }

    private static Operator CreateTcpOperator(string profileId, string? operation)
    {
        var op = new Operator(Guid.NewGuid(), "TCP通信", OperatorType.TcpCommunication, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", string.Empty, "string", profileId));
        if (operation != null)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", string.Empty, "string", operation));
        }

        return op;
    }

    private static ExecutionSnapshot CreateStoredSnapshot(Operator @operator)
    {
        var flow = new OperatorFlow("phase1-tcp-auth");
        flow.AddOperator(@operator);
        const long revision = 1;
        var bindings = ExecutionResourceBindingManifest.Build(
            flow,
            "StoredProject",
            new Dictionary<string, string>
            {
                ["ProjectRevision"] = revision.ToString(CultureInfo.InvariantCulture)
            });
        return new ExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            revision,
            ExecutionSnapshotSource.PersistedProject,
            ExecutionRunMode.FormalPrimary,
            bindings,
            principal: ExecutionPrincipal.System("phase1-comm-test"));
    }

    private static void CleanupTempConfig(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        var backup = path + ".bak";
        if (File.Exists(backup)) File.Delete(backup);
    }
}
