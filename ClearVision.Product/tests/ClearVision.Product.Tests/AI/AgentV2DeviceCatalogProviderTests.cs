using System.Text.Json;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using FluentAssertions;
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
public sealed class AgentV2DeviceCatalogProviderTests
{
    [Fact]
    public async Task GetConfiguredDevicesAsync_ShouldReturnEnabledDevicesOnly_AndSanitizeSensitiveEndpoints()
    {
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(
        [
            new CameraBindingConfig
            {
                Id = "cam-top",
                DisplayName = "顶视相机",
                Description = "定位主工位上方拍摄",
                SerialNumber = "SN-SECRET-001",
                IpAddress = "10.10.20.30",
                IsEnabled = true,
                TriggerMode = "hardware",
                PixelFormat = "rgb8",
                SerialPhotoelectricPortName = "COM9"
            },
            new CameraBindingConfig
            {
                Id = "cam-unbound",
                DisplayName = "待绑定相机",
                Description = "未关联物理序列号",
                SerialNumber = "",
                IsEnabled = true,
                TriggerMode = "Software",
                PixelFormat = "Mono8"
            },
            new CameraBindingConfig
            {
                Id = "cam-disabled",
                DisplayName = "停用相机",
                SerialNumber = "SN-DISABLED-002",
                IsEnabled = false
            }
        ]);

        var commService = Substitute.For<ICommunicationProfileService>();
        commService.GetProfilesAsync(Arg.Any<CancellationToken>()).Returns(CreateHealthySnapshot(
            plcProfiles:
            [
                new PlcExecutionResourceProfile
                {
                    Id = "plc-line1",
                    Name = "一号线西门子 PLC",
                    Description = "负责触发拍照与回写 OK/NG",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    Host = "192.168.10.50",
                    Port = 102,
                    ByteOrder = "bigendian",
                    AllowSandboxLiveTest = false,
                    Bindings =
                    [
                        new PlcExecutionResourceBinding
                        {
                            Address = "DB1.DBW100",
                            Name = "检测结果字",
                            Description = "1=OK, 2=NG",
                            DataType = "short",
                            CanRead = true,
                            CanWrite = true,
                            MaxElementCount = 2,
                            AllowedFunctionCodes = ["ReadHolding", "WriteSingle"]
                        }
                    ]
                },
                new PlcExecutionResourceProfile
                {
                    Id = "plc-disabled",
                    Name = "停用 PLC",
                    Enabled = false,
                    Protocol = ExecutionPlcProtocols.ModbusTcp,
                    Host = "127.0.0.1",
                    Port = 502
                }
            ],
            tcpProfiles:
            [
                new TcpCommunicationProfile
                {
                    Id = "tcp-scanner",
                    Name = "上料扫码枪",
                    Description = "接收条码，以 CRLF 结尾",
                    Enabled = true,
                    Mode = "client",
                    RemoteHost = "192.168.10.60",
                    RemotePort = 9200,
                    Encoding = "utf-8",
                    FrameMode = "delimiter",
                    Delimiter = "\\r\\n",
                    StripDelimiter = true,
                    AllowedOperations = ["receiveonly", "RECEIVEONLY"],
                    SampleResponse = "SN20260001",
                    AllowSandboxLiveTest = false
                },
                new TcpCommunicationProfile
                {
                    Id = "tcp-raw",
                    Name = "裸帧机械手",
                    Enabled = true,
                    Mode = TcpCommunicationProfile.ModeServer,
                    LocalHost = "127.0.0.1",
                    LocalPort = 9300,
                    FrameMode = TcpCommunicationProfile.FrameModeRaw,
                    Delimiter = "\\r\\n",
                    StripDelimiter = false,
                    AllowedOperations = []
                },
                new TcpCommunicationProfile
                {
                    Id = "tcp-disabled",
                    Name = "停用 TCP",
                    Enabled = false,
                    Mode = TcpCommunicationProfile.ModeClient,
                    RemoteHost = "127.0.0.1",
                    RemotePort = 9400
                }
            ]));

        var provider = new AgentV2DeviceCatalogProvider(commService, cameraManager);
        var result = await provider.GetConfiguredDevicesAsync("all");

        result.Success.Should().BeTrue();
        result.DeviceType.Should().Be("all");
        result.Message.Should().BeNull();

        result.Cameras.Should().HaveCount(2);
        result.Cameras[0].Should().Be(new AgentV2CameraSummary(
            CameraId: "cam-top",
            DisplayName: "顶视相机",
            Description: "定位主工位上方拍摄",
            TriggerMode: "External",
            PixelFormat: "RGB8",
            IsConfigured: true));
        result.Cameras[1].CameraId.Should().Be("cam-unbound");
        result.Cameras[1].IsConfigured.Should().BeFalse();

        var plc = result.PlcProfiles.Should().ContainSingle().Subject;
        plc.ProfileId.Should().Be("plc-line1");
        plc.Protocol.Should().Be(ExecutionPlcProtocols.SiemensS7);
        plc.ByteOrder.Should().Be("ABCD");
        plc.RecommendedOperatorType.Should().Be("SiemensS7Communication");
        plc.IsLoopbackVirtual.Should().BeFalse();
        plc.AllowSandboxLiveTest.Should().BeFalse();
        var binding = plc.Bindings.Should().ContainSingle().Subject;
        binding.Address.Should().Be("DB1.DBW100");
        binding.Name.Should().Be("检测结果字");
        binding.Description.Should().Be("1=OK, 2=NG");
        binding.DataType.Should().Be("Int16");
        binding.CanRead.Should().BeTrue();
        binding.CanWrite.Should().BeTrue();
        binding.MaxElementCount.Should().Be(2);
        binding.AllowedFunctionCodes.Should().Equal("ReadHolding", "WriteSingle");

        result.TcpProfiles.Should().HaveCount(2);
        var scanner = result.TcpProfiles.Single(t => t.ProfileId == "tcp-scanner");
        scanner.Mode.Should().Be("Client");
        scanner.Encoding.Should().Be("UTF8");
        scanner.FrameMode.Should().Be("Delimiter");
        scanner.Delimiter.Should().Be("\\r\\n");
        scanner.StripDelimiter.Should().BeTrue();
        scanner.AllowedOperations.Should().Equal("ReceiveOnly");
        scanner.SampleResponse.Should().Be("SN20260001");

        var rawTcp = result.TcpProfiles.Single(t => t.ProfileId == "tcp-raw");
        rawTcp.FrameMode.Should().Be("Raw");
        rawTcp.Delimiter.Should().BeNull("非 Delimiter 模式不应返回分隔符");
        rawTcp.AllowedOperations.Should().Equal("SendAndReceive", "SendOnly", "ReceiveOnly");

        // 脱敏断言：序列化后的目录 JSON 不得泄露序列号、内网 IP、端口或本地串口路径
        var serialized = JsonSerializer.Serialize(result);
        serialized.Should().NotContain("SN-SECRET-001");
        serialized.Should().NotContain("10.10.20.30");
        serialized.Should().NotContain("COM9");
        serialized.Should().NotContain("192.168.10.50");
        serialized.Should().NotContain("192.168.10.60");
        serialized.Should().NotContain("9200");
        serialized.Should().NotContain("9300");
    }

    [Theory]
    [InlineData("S7", "SiemensS7Communication")]
    [InlineData("SiemensS7", "SiemensS7Communication")]
    [InlineData("MC", "MitsubishiMcCommunication")]
    [InlineData("MitsubishiMc", "MitsubishiMcCommunication")]
    [InlineData("FINS", "OmronFinsCommunication")]
    [InlineData("OmronFins", "OmronFinsCommunication")]
    [InlineData("MODBUS_TCP", "ModbusCommunication")]
    [InlineData("ModbusTcp", "ModbusCommunication")]
    [InlineData("UNKNOWN", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ResolveRecommendedPlcOperatorType_ShouldMapAllFourProtocolsAccurately(string? protocol, string expectedOperatorType)
    {
        AgentV2DeviceCatalogProvider.ResolveRecommendedPlcOperatorType(protocol)
            .Should().Be(expectedOperatorType);
    }

    [Fact]
    public async Task GetConfiguredDevicesAsync_ShouldMapAllFourPlcProtocolsInCatalog()
    {
        var commService = Substitute.For<ICommunicationProfileService>();
        commService.GetProfilesAsync(Arg.Any<CancellationToken>()).Returns(CreateHealthySnapshot(
            plcProfiles:
            [
                new PlcExecutionResourceProfile { Id = "p-s7", Enabled = true, Protocol = "S7", Host = "127.0.0.1", Port = 102 },
                new PlcExecutionResourceProfile { Id = "p-mc", Enabled = true, Protocol = "MC", Host = "127.0.0.1", Port = 6000 },
                new PlcExecutionResourceProfile { Id = "p-fins", Enabled = true, Protocol = "FINS", Host = "127.0.0.1", Port = 9600 },
                new PlcExecutionResourceProfile { Id = "p-mb", Enabled = true, Protocol = "MODBUS_TCP", Host = "127.0.0.1", Port = 502 }
            ]));

        var provider = new AgentV2DeviceCatalogProvider(commService);
        var snapshot = await provider.GetConfiguredDevicesAsync("plc");

        snapshot.Success.Should().BeTrue();
        snapshot.PlcProfiles.Select(p => (p.ProfileId, p.RecommendedOperatorType)).Should().Equal(
            ("p-s7", "SiemensS7Communication"),
            ("p-mc", "MitsubishiMcCommunication"),
            ("p-fins", "OmronFinsCommunication"),
            ("p-mb", "ModbusCommunication"));
    }

    [Fact]
    public async Task GetConfiguredDevicesAsync_ShouldForceAllowSandboxLiveTestFalse_WhenHostIsNotLoopback()
    {
        var commService = Substitute.For<ICommunicationProfileService>();
        commService.GetProfilesAsync(Arg.Any<CancellationToken>()).Returns(CreateHealthySnapshot(
            plcProfiles:
            [
                new PlcExecutionResourceProfile
                {
                    Id = "plc-lan",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    Host = "192.168.1.20",
                    Port = 102,
                    AllowSandboxLiveTest = true
                },
                new PlcExecutionResourceProfile
                {
                    Id = "plc-any",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.ModbusTcp,
                    Host = "0.0.0.0",
                    Port = 502,
                    AllowSandboxLiveTest = true
                },
                new PlcExecutionResourceProfile
                {
                    Id = "plc-loopback-enabled",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    Host = "127.0.0.1",
                    Port = 102,
                    AllowSandboxLiveTest = true
                },
                new PlcExecutionResourceProfile
                {
                    Id = "plc-loopback-disabled",
                    Enabled = true,
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    Host = "localhost",
                    Port = 102,
                    AllowSandboxLiveTest = false
                }
            ],
            tcpProfiles:
            [
                new TcpCommunicationProfile
                {
                    Id = "tcp-lan-client",
                    Enabled = true,
                    Mode = TcpCommunicationProfile.ModeClient,
                    RemoteHost = "192.168.1.30",
                    RemotePort = 9000,
                    AllowSandboxLiveTest = true
                },
                new TcpCommunicationProfile
                {
                    Id = "tcp-any-server",
                    Enabled = true,
                    Mode = TcpCommunicationProfile.ModeServer,
                    LocalHost = "0.0.0.0",
                    LocalPort = 9001,
                    AllowSandboxLiveTest = true
                },
                new TcpCommunicationProfile
                {
                    Id = "tcp-loopback-server",
                    Enabled = true,
                    Mode = TcpCommunicationProfile.ModeServer,
                    LocalHost = "::1",
                    LocalPort = 9002,
                    AllowSandboxLiveTest = true
                },
                new TcpCommunicationProfile
                {
                    Id = "tcp-loopback-client",
                    Enabled = true,
                    Mode = TcpCommunicationProfile.ModeClient,
                    RemoteHost = "localhost",
                    RemotePort = 9003,
                    AllowSandboxLiveTest = true
                }
            ]));

        var provider = new AgentV2DeviceCatalogProvider(commService);
        var snapshot = await provider.GetConfiguredDevicesAsync("all");

        snapshot.PlcProfiles.Single(p => p.ProfileId == "plc-lan").Should().Match<AgentV2PlcProfileSummary>(
            p => !p.IsLoopbackVirtual && !p.AllowSandboxLiveTest);
        snapshot.PlcProfiles.Single(p => p.ProfileId == "plc-any").Should().Match<AgentV2PlcProfileSummary>(
            p => !p.IsLoopbackVirtual && !p.AllowSandboxLiveTest);
        snapshot.PlcProfiles.Single(p => p.ProfileId == "plc-loopback-enabled").Should().Match<AgentV2PlcProfileSummary>(
            p => p.IsLoopbackVirtual && p.AllowSandboxLiveTest);
        snapshot.PlcProfiles.Single(p => p.ProfileId == "plc-loopback-disabled").Should().Match<AgentV2PlcProfileSummary>(
            p => p.IsLoopbackVirtual && !p.AllowSandboxLiveTest);

        snapshot.TcpProfiles.Single(p => p.ProfileId == "tcp-lan-client").Should().Match<AgentV2TcpProfileSummary>(
            p => !p.IsLoopbackVirtual && !p.AllowSandboxLiveTest);
        snapshot.TcpProfiles.Single(p => p.ProfileId == "tcp-any-server").Should().Match<AgentV2TcpProfileSummary>(
            p => !p.IsLoopbackVirtual && !p.AllowSandboxLiveTest);
        snapshot.TcpProfiles.Single(p => p.ProfileId == "tcp-loopback-server").Should().Match<AgentV2TcpProfileSummary>(
            p => p.IsLoopbackVirtual && p.AllowSandboxLiveTest);
        snapshot.TcpProfiles.Single(p => p.ProfileId == "tcp-loopback-client").Should().Match<AgentV2TcpProfileSummary>(
            p => p.IsLoopbackVirtual && p.AllowSandboxLiveTest);
    }

    [Fact]
    public async Task GetConfiguredDevicesAsync_ShouldFilterByDeviceType_AndRejectUnknownDeviceType()
    {
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(
        [
            new CameraBindingConfig { Id = "cam-1", DisplayName = "相机1", IsEnabled = true, SerialNumber = "SN1" }
        ]);

        var commService = Substitute.For<ICommunicationProfileService>();
        commService.GetProfilesAsync(Arg.Any<CancellationToken>()).Returns(CreateHealthySnapshot(
            plcProfiles: [new PlcExecutionResourceProfile { Id = "plc-1", Enabled = true, Protocol = "S7", Host = "127.0.0.1", Port = 102 }],
            tcpProfiles: [new TcpCommunicationProfile { Id = "tcp-1", Enabled = true, Mode = "Client", RemoteHost = "127.0.0.1", RemotePort = 9000 }]));

        var provider = new AgentV2DeviceCatalogProvider(commService, cameraManager);

        var onlyCamera = await provider.GetConfiguredDevicesAsync("CAMERA");
        onlyCamera.Success.Should().BeTrue();
        onlyCamera.DeviceType.Should().Be("camera");
        onlyCamera.Cameras.Should().ContainSingle(c => c.CameraId == "cam-1");
        onlyCamera.PlcProfiles.Should().BeEmpty();
        onlyCamera.TcpProfiles.Should().BeEmpty();
        await commService.DidNotReceive().GetProfilesAsync(Arg.Any<CancellationToken>());

        var onlyPlc = await provider.GetConfiguredDevicesAsync("plc");
        onlyPlc.Success.Should().BeTrue();
        onlyPlc.DeviceType.Should().Be("plc");
        onlyPlc.Cameras.Should().BeEmpty();
        onlyPlc.PlcProfiles.Should().ContainSingle(p => p.ProfileId == "plc-1");
        onlyPlc.TcpProfiles.Should().BeEmpty();

        var onlyTcp = await provider.GetConfiguredDevicesAsync("TCP");
        onlyTcp.Success.Should().BeTrue();
        onlyTcp.DeviceType.Should().Be("tcp");
        onlyTcp.Cameras.Should().BeEmpty();
        onlyTcp.PlcProfiles.Should().BeEmpty();
        onlyTcp.TcpProfiles.Should().ContainSingle(t => t.ProfileId == "tcp-1");

        var defaultAll = await provider.GetConfiguredDevicesAsync(null);
        defaultAll.Success.Should().BeTrue();
        defaultAll.DeviceType.Should().Be("all");
        defaultAll.Cameras.Should().HaveCount(1);
        defaultAll.PlcProfiles.Should().HaveCount(1);
        defaultAll.TcpProfiles.Should().HaveCount(1);

        var invalid = await provider.GetConfiguredDevicesAsync("serial");
        invalid.Success.Should().BeFalse();
        invalid.Cameras.Should().BeEmpty();
        invalid.PlcProfiles.Should().BeEmpty();
        invalid.TcpProfiles.Should().BeEmpty();
        invalid.Message.Should().Contain("serial").And.Contain("all");
    }

    [Fact]
    public void ValidateCameraBinding_ShouldHandleHitMissingDisabledAndNullManagerBranches()
    {
        // 1. 无 ICameraManager 时放行（不破坏离线无相机服务的纯单测）
        var noManagerProvider = new AgentV2DeviceCatalogProvider();
        var noMgrAny = noManagerProvider.ValidateCameraBinding("any-cam");
        noMgrAny.Valid.Should().BeTrue();
        noMgrAny.Error.Should().BeNull();
        var noMgrNull = noManagerProvider.ValidateCameraBinding(null);
        noMgrNull.Valid.Should().BeTrue();
        noMgrNull.Error.Should().BeNull();

        // 2. 有 ICameraManager 时严格校验启用状态与存在性
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(
        [
            new CameraBindingConfig { Id = "cam-top", DisplayName = "顶视相机", IsEnabled = true },
            new CameraBindingConfig { Id = "cam-side", DisplayName = "侧视相机", IsEnabled = false }
        ]);
        var provider = new AgentV2DeviceCatalogProvider(cameraManager: cameraManager);

        // 命中（忽略大小写与前后空白）
        var hit = provider.ValidateCameraBinding(" CAM-TOP ");
        hit.Valid.Should().BeTrue();
        hit.Error.Should().BeNull();

        // 缺失
        var missing = provider.ValidateCameraBinding("cam-unknown");
        missing.Valid.Should().BeFalse();
        missing.Error.Should().Contain("cam-unknown").And.Contain("cam-top");

        // 禁用
        var disabled = provider.ValidateCameraBinding("cam-side");
        disabled.Valid.Should().BeFalse();
        disabled.Error.Should().Contain("cam-side").And.Contain("禁用").And.Contain("cam-top");

        // 空值
        var empty = provider.ValidateCameraBinding("   ");
        empty.Valid.Should().BeFalse();
        empty.Error.Should().Contain("cam-top");
    }

    [Fact]
    public void VisionAgentV2Runner_ShouldPreserveTwoArgConstructor_AndIncludeIndustrialDeviceInstructions()
    {
        var factory = Substitute.For<IOperatorFactory>();
        var executionService = Substitute.For<IFlowExecutionService>();

        var legacyRunner = new VisionAgentV2Runner(factory, executionService);
        legacyRunner.Should().NotBeNull();

        var catalog = new AgentV2DeviceCatalogProvider();
        var extendedRunner = new VisionAgentV2Runner(factory, executionService, catalog);
        extendedRunner.Should().NotBeNull();

        VisionAgentV2Runner.DefaultSystemInstructions.Should()
            .Contain("ListConfiguredDevices")
            .And.Contain("EditFlowTopology")
            .And.Contain("ResultJudgment")
            .And.Contain("ConditionalBranch")
            .And.Contain("JudgmentValue")
            .And.Contain("StringFormat");
    }

    private static CommunicationProfilesSnapshot CreateHealthySnapshot(
        IReadOnlyList<PlcExecutionResourceProfile>? plcProfiles = null,
        IReadOnlyList<TcpCommunicationProfile>? tcpProfiles = null)
    {
        return new CommunicationProfilesSnapshot(
            IsHealthy: true,
            ErrorCode: null,
            ErrorMessage: null,
            Revision: 1,
            PlcProfiles: plcProfiles ?? Array.Empty<PlcExecutionResourceProfile>(),
            TcpProfiles: tcpProfiles ?? Array.Empty<TcpCommunicationProfile>(),
            SerialProfiles: Array.Empty<SerialExecutionResourceProfile>());
    }
}
