using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "communication", Suites = "ServicesRegression")]
public sealed class CommunicationProfileServiceTests
{
    [Fact]
    public void Validator_ShouldRejectInvalidPlcTcpAndSerialProfilesBeforeNormalization()
    {
        var plcProfiles = new List<PlcExecutionResourceProfile>
        {
            new()
            {
                Id = "plc-bad",
                Enabled = true,
                Protocol = "MODBUS_TCP",
                Host = "",
                Port = 70000,
                UnitId = 300,
                ByteOrder = "INVALID",
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "70000",
                        DataType = "Word",
                        CanRead = false,
                        CanWrite = false,
                        AllowedFunctionCodes = ["WriteSingle"],
                        MaxElementCount = 0
                    }
                ]
            }
        };

        var tcpProfiles = new List<TcpCommunicationProfile>
        {
            new()
            {
                Id = "tcp-bad",
                Name = "bad",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "",
                RemotePort = 0,
                FrameMode = TcpCommunicationProfile.FrameModeFixedLength,
                FixedLength = 0
            }
        };

        var serialProfiles = new List<SerialExecutionResourceProfile>
        {
            new()
            {
                Id = "ser-bad",
                Enabled = true,
                PortName = "",
                BaudRate = 0,
                DataBits = 9,
                StopBits = "Three",
                Parity = "Space"
            }
        };

        var errors = CommunicationProfileValidator.ValidateAll(plcProfiles, tcpProfiles, serialProfiles);

        errors.Should().Contain(e => e.Field == "plcProfiles[0].host");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].port");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].unitId");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].byteOrder");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].bindings[0].address");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].bindings[0].canRead");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].bindings[0].canWrite");
        errors.Should().Contain(e => e.Field == "plcProfiles[0].bindings[0].maxElementCount");
        errors.Should().Contain(e => e.Field.StartsWith("tcpProfiles[0].", StringComparison.Ordinal));
        errors.Should().Contain(e => e.Field == "serialProfiles[0].portName");
        errors.Should().Contain(e => e.Field == "serialProfiles[0].baudRate");
        errors.Should().Contain(e => e.Field == "serialProfiles[0].dataBits");
        errors.Should().Contain(e => e.Field == "serialProfiles[0].stopBits");
        errors.Should().Contain(e => e.Field == "serialProfiles[0].parity");
    }

    [Fact]
    public void Validator_ShouldAcceptValidProfilesIncludingUnitIdZeroAndBooleanAlias()
    {
        var plcProfiles = new List<PlcExecutionResourceProfile>
        {
            new()
            {
                Id = "plc-modbus",
                Name = "主线 Modbus",
                Enabled = true,
                Protocol = "MODBUS_TCP",
                Host = "192.168.1.10",
                Port = 502,
                UnitId = 0,
                ByteOrder = "ABCD",
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "100",
                        DataType = "Boolean",
                        CanRead = true,
                        CanWrite = true,
                        AllowedFunctionCodes = ["ReadCoils", "WriteSingle"],
                        MaxElementCount = 16
                    }
                ]
            },
            new()
            {
                Id = "plc-s7",
                Name = "主线 S7",
                Enabled = true,
                Protocol = "S7",
                Host = "192.168.1.20",
                Port = 102,
                CpuType = "S71500",
                Rack = 0,
                Slot = 1,
                HeartbeatAddress = "DB1.DBW0",
                HeartbeatIntervalMs = 5000,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "DB1.DBW100",
                        DataType = "Int16",
                        CanRead = true,
                        CanWrite = false,
                        MaxElementCount = 10
                    }
                ]
            }
        };

        var tcpProfiles = new List<TcpCommunicationProfile>
        {
            new()
            {
                Id = "tcp-robot",
                Name = "机械手 TCP",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "127.0.0.1",
                RemotePort = 9000,
                FrameMode = TcpCommunicationProfile.FrameModeLine,
                Encoding = "GBK",
                TimeoutMs = 5000
            }
        };

        var serialProfiles = new List<SerialExecutionResourceProfile>
        {
            new()
            {
                Id = "ser-scanner",
                Name = "扫码枪",
                Enabled = true,
                PortName = "COM3",
                BaudRate = 115200,
                DataBits = 8,
                StopBits = "One",
                Parity = "None"
            }
        };

        var errors = CommunicationProfileValidator.ValidateAll(plcProfiles, tcpProfiles, serialProfiles);
        errors.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveProfilesAsync_ShouldPersistAndNotifyLifecycleCoordinatorAndExposeOptions()
    {
        var tempConfigPath = Path.Combine(Path.GetTempPath(), $"cv_comm_profile_svc_{Guid.NewGuid():N}.json");
        try
        {
            var configService = new JsonConfigurationService(
                NullLogger<JsonConfigurationService>.Instance,
                tempConfigPath);
            var coordinator = Substitute.For<ICommunicationLifecycleCoordinator>();
            var sut = new CommunicationProfileService(
                configService,
                coordinator,
                NullLogger<CommunicationProfileService>.Instance);

            var initial = await sut.GetProfilesAsync();
            initial.IsHealthy.Should().BeTrue();

            var plc = new PlcExecutionResourceProfile
            {
                Id = "plc-mc-1",
                Name = "三菱工位1",
                Enabled = true,
                Protocol = "MC",
                Host = "10.0.0.5",
                Port = 6000,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "D100",
                        DataType = "Boolean",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 4
                    }
                ]
            };
            var tcp = new TcpCommunicationProfile
            {
                Id = "tcp-1",
                Name = "扫码服务端",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeServer,
                LocalHost = "127.0.0.1",
                LocalPort = 9100,
                FrameMode = TcpCommunicationProfile.FrameModeLine
            };
            var serial = new SerialExecutionResourceProfile
            {
                Id = "serial-1",
                Name = "光源控制器",
                Enabled = true,
                PortName = "COM4",
                BaudRate = 9600,
                DataBits = 8,
                StopBits = "One",
                Parity = "None"
            };

            var saved = await sut.SaveProfilesAsync(initial.Revision, [plc], [tcp], [serial]);

            saved.IsSuccess.Should().BeTrue(saved.Message);
            saved.IsNoOp.Should().BeFalse();
            saved.PlcProfiles.Should().ContainSingle().Which.Bindings[0].DataType.Should().Be("Bool");
            await coordinator.Received(1).OnProfilesUpdatedAsync(
                Arg.Is<ExecutionResourceProfilesConfig>(cfg =>
                    cfg.PlcProfiles.Count == 1 && cfg.TcpProfiles.Count == 1 && cfg.SerialProfiles.Count == 1),
                Arg.Any<CancellationToken>());

            // Identical re-save should be NoOp without triggering lifecycle reload.
            var noop = await sut.SaveProfilesAsync(saved.ActualRevision, [plc], [tcp], [serial]);
            noop.IsSuccess.Should().BeTrue();
            noop.IsNoOp.Should().BeTrue();
            await coordinator.Received(1).OnProfilesUpdatedAsync(
                Arg.Any<ExecutionResourceProfilesConfig>(),
                Arg.Any<CancellationToken>());

            // Selectable options for Studio canvas dropdowns.
            var options = await sut.GetSelectableOptionsAsync();
            options.PlcProfiles.Should().ContainSingle(o => o.Id == "plc-mc-1" && o.ProtocolOrMode == "MC" && o.EndpointSummary == "10.0.0.5:6000");
            options.TcpProfiles.Should().ContainSingle(o => o.Id == "tcp-1" && o.ProtocolOrMode == "Server" && o.EndpointSummary == "127.0.0.1:9100");
            options.SerialProfiles.Should().ContainSingle(o => o.Id == "serial-1" && o.EndpointSummary == "COM4 (9600)");
        }
        finally
        {
            if (File.Exists(tempConfigPath)) File.Delete(tempConfigPath);
            var backup = tempConfigPath + ".bak";
            if (File.Exists(backup)) File.Delete(backup);
        }
    }

    [Fact]
    public async Task TestPlcConnectionAsync_ShouldValidateProfileStateAndInvokeProbe()
    {
        var tempConfigPath = Path.Combine(Path.GetTempPath(), $"cv_comm_probe_{Guid.NewGuid():N}.json");
        try
        {
            var configService = new JsonConfigurationService(
                NullLogger<JsonConfigurationService>.Instance,
                tempConfigPath);
            var coordinator = Substitute.For<ICommunicationLifecycleCoordinator>();
            var probedIds = new List<string>();
            var sut = new CommunicationProfileService(
                configService,
                coordinator,
                NullLogger<CommunicationProfileService>.Instance,
                (profile, _) =>
                {
                    probedIds.Add(profile.Id);
                    return Task.FromResult((true, $"Probe OK: {profile.Protocol}"));
                });

            var initial = await sut.GetProfilesAsync();
            await sut.SaveProfilesAsync(
                initial.Revision,
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "enabled-plc",
                        Enabled = true,
                        Protocol = "S7",
                        Host = "127.0.0.1",
                        Port = 102,
                        Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW0", DataType = "Word", CanRead = true, MaxElementCount = 1 }]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "disabled-plc",
                        Enabled = false,
                        Protocol = "S7",
                        Host = "127.0.0.1",
                        Port = 102
                    }
                ],
                [],
                []);

            (await sut.TestPlcConnectionAsync("")).Success.Should().BeFalse();
            (await sut.TestPlcConnectionAsync("missing")).Success.Should().BeFalse();
            (await sut.TestPlcConnectionAsync("disabled-plc")).Success.Should().BeFalse();

            var ok = await sut.TestPlcConnectionAsync("ENABLED-PLC");
            ok.Success.Should().BeTrue();
            ok.Protocol.Should().Be("S7");
            ok.Message.Should().Contain("Probe OK");
            probedIds.Should().Equal("enabled-plc");
        }
        finally
        {
            if (File.Exists(tempConfigPath)) File.Delete(tempConfigPath);
            var backup = tempConfigPath + ".bak";
            if (File.Exists(backup)) File.Delete(backup);
        }
    }

    [Fact]
    public void ReviewRegressionGuards_ShouldEnforceModbusFcSymmetry_DisabledPlcEndpoint_Ipv6Ssrf_AndServerEndpointEquals()
    {
        // #10: Modbus CanRead=true with only WriteSingle must be rejected
        var asymmetricModbus = new List<PlcExecutionResourceProfile>
        {
            new()
            {
                Id = "mb-asym",
                Enabled = true,
                Protocol = "MODBUS_TCP",
                Host = "127.0.0.1",
                Port = 502,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "10",
                        DataType = "Word",
                        CanRead = true,
                        CanWrite = true,
                        AllowedFunctionCodes = ["WriteSingle"],
                        MaxElementCount = 1
                    }
                ]
            }
        };
        var modbusErrors = CommunicationProfileValidator.ValidateAll(asymmetricModbus, [], []);
        modbusErrors.Should().Contain(e => e.Field == "plcProfiles[0].bindings[0].allowedFunctionCodes");

        // #16: ResolvePlcEndpoint rejects disabled profile
        var cfg = new AppConfig();
        cfg.ExecutionResources.PlcProfiles.Add(new PlcExecutionResourceProfile
        {
            Id = "plc-off",
            Enabled = false,
            Protocol = "S7",
            Host = "127.0.0.1",
            Port = 102
        });
        var cfgSvc = Substitute.For<IConfigurationService>();
        cfgSvc.GetCurrent().Returns(cfg);
        var resolver = new ServerExecutionResourceProfileResolver(cfgSvc);
        var epRes = resolver.ResolvePlcEndpoint("plc-off");
        epRes.Resolved.Should().BeFalse();
        epRes.Code.Should().Be("RESOURCE_PLC_PROFILE_DISABLED");

        // #13: ServerExecutionResourceAuthority rejects bracketed IPv6 loopback and IPv4-mapped metadata IP
        ServerExecutionResourceAuthority.IsForbiddenAddress(System.Net.IPAddress.Parse("::1")).Should().BeTrue();
        ServerExecutionResourceAuthority.IsForbiddenAddress(System.Net.IPAddress.Parse("::ffff:169.254.169.254")).Should().BeTrue();
        ServerExecutionResourceAuthority.IsForbiddenAddress(System.Net.IPAddress.Parse("::ffff:127.0.0.1")).Should().BeTrue();

        // #17: Server TCP EndpointEquals ignores unrelated RemoteHost difference
        var serverA = new TcpCommunicationProfile { Id = "s1", Name = "S1", Mode = TcpCommunicationProfile.ModeServer, LocalHost = "0.0.0.0", LocalPort = 9000, RemoteHost = "" };
        var serverB = new TcpCommunicationProfile { Id = "s1", Name = "S1", Mode = TcpCommunicationProfile.ModeServer, LocalHost = "0.0.0.0", LocalPort = 9000, RemoteHost = "127.0.0.1" };
        serverA.EndpointEquals(serverB).Should().BeTrue();
    }
}
