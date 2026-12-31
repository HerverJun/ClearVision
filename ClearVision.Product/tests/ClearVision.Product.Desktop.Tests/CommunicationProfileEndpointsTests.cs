using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Services;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class CommunicationProfileEndpointsTests
{
    [Fact]
    public async Task PutAndGetProfiles_ShouldPersistUnifiedProfilesAndInvalidateLifecycle()
    {
        await using var host = await TestHostFixture.CreateAsync(new AppConfig());

        using var putResponse = await host.Client.PutAsJsonAsync("/api/communication/profiles", new
        {
            expectedRevision = 0L,
            plcProfiles = new[]
            {
                new
                {
                    id = "modbus-1",
                    name = "Modbus 网关",
                    enabled = true,
                    protocol = "MODBUS_TCP",
                    host = "192.168.1.50",
                    port = 502,
                    unitId = 1,
                    byteOrder = "CDAB",
                    bindings = new[]
                    {
                        new
                        {
                            address = "100",
                            dataType = "Float",
                            canRead = true,
                            canWrite = true,
                            maxElementCount = 4,
                            allowedFunctionCodes = new[] { "ReadHolding", "WriteMultiple" }
                        }
                    }
                }
            },
            tcpProfiles = new[]
            {
                new
                {
                    id = "tcp-robot",
                    name = "机械手 TCP",
                    enabled = true,
                    mode = "Client",
                    remoteHost = "192.168.1.60",
                    remotePort = 9000,
                    encoding = "GBK",
                    frameMode = "Line",
                    lineEnding = "CRLF",
                    timeoutMs = 3000,
                    reconnect = true,
                    connectOnStartup = true
                }
            },
            serialProfiles = new[]
            {
                new
                {
                    id = "com-scanner",
                    name = "扫码枪",
                    enabled = true,
                    portName = "COM3",
                    baudRate = 115200,
                    dataBits = 8,
                    stopBits = "One",
                    parity = "None"
                }
            }
        });

        putResponse.StatusCode.Should().Be(HttpStatusCode.OK, await putResponse.Content.ReadAsStringAsync());
        await host.Lifecycle.Received(1).OnProfilesUpdatedAsync(Arg.Any<ExecutionResourceProfilesConfig>(), Arg.Any<CancellationToken>());

        using var getOptions = await host.Client.GetAsync("/api/communication/profiles/options");
        getOptions.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await getOptions.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("plcProfiles").GetArrayLength().Should().Be(1);
        doc.RootElement.GetProperty("tcpProfiles").GetArrayLength().Should().Be(1);
        doc.RootElement.GetProperty("serialProfiles").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task PutProfiles_WithEmptyTcpHostOrInvalidPlcAddress_ShouldReturn422AndNotMutate()
    {
        await using var host = await TestHostFixture.CreateAsync(new AppConfig());

        using var putResponse = await host.Client.PutAsJsonAsync("/api/communication/profiles", new
        {
            expectedRevision = 0L,
            plcProfiles = new[]
            {
                new
                {
                    id = "s7-bad",
                    enabled = true,
                    protocol = "S7",
                    host = "192.168.1.10",
                    port = 102,
                    cpuType = "S71200",
                    rack = 0,
                    slot = 1,
                    bindings = new[]
                    {
                        new { address = "INVALID_ADDR", dataType = "Word", canRead = true, canWrite = false, maxElementCount = 1 }
                    }
                }
            },
            tcpProfiles = new[]
            {
                new
                {
                    id = "tcp-bad",
                    name = "Bad TCP",
                    enabled = true,
                    mode = "Client",
                    remoteHost = "",
                    remotePort = 9000,
                    timeoutMs = 3000
                }
            },
            serialProfiles = Array.Empty<object>()
        });

        putResponse.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        host.ConfigAuthority.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task PutProfiles_WithStaleRevision_ShouldReturn409Conflict()
    {
        var initial = new AppConfig { Revision = 5 };
        await using var host = await TestHostFixture.CreateAsync(initial);

        using var putResponse = await host.Client.PutAsJsonAsync("/api/communication/profiles", new
        {
            expectedRevision = 4L,
            plcProfiles = Array.Empty<object>(),
            tcpProfiles = Array.Empty<object>(),
            serialProfiles = Array.Empty<object>()
        });

        putResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task PutProfiles_AsOperator_ShouldReturn403Forbidden()
    {
        await using var host = await TestHostFixture.CreateAsync(new AppConfig(), role: "Operator");

        using var putResponse = await host.Client.PutAsJsonAsync("/api/communication/profiles", new
        {
            expectedRevision = 0L,
            plcProfiles = Array.Empty<object>(),
            tcpProfiles = Array.Empty<object>(),
            serialProfiles = Array.Empty<object>()
        });

        putResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PutProfiles_AsEngineer_ShouldSucceedWithCanOperateHardwarePolicy()
    {
        await using var host = await TestHostFixture.CreateAsync(new AppConfig(), role: "Engineer");

        using var putResponse = await host.Client.PutAsJsonAsync("/api/communication/profiles", new
        {
            expectedRevision = 0L,
            plcProfiles = Array.Empty<object>(),
            tcpProfiles = Array.Empty<object>(),
            serialProfiles = Array.Empty<object>()
        });

        putResponse.StatusCode.Should().Be(HttpStatusCode.OK, await putResponse.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TestPlcConnection_WithDraftBodyAndTestDraftEndpoint_ShouldProbeWithoutPersistingOrClearingPools()
    {
        var initial = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "s7-saved",
                        Name = "Saved S7",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "10.0.0.10",
                        Port = 102,
                        CpuType = "S71200",
                        Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW0", DataType = "Word", CanRead = true, MaxElementCount = 1 }]
                    }
                ]
            }
        };

        var probedHosts = new List<string>();
        await using var host = await TestHostFixture.CreateAsync(
            initial,
            plcProbe: (profile, _) =>
            {
                probedHosts.Add(profile.Host);
                return Task.FromResult((true, $"probed:{profile.Host}"));
            });

        // 1. 带表单草稿 Body 时探测草稿 IP，不覆盖已保存配置且不清全池
        using var draftOverrideResponse = await host.Client.PostAsJsonAsync("/api/communication/plc/s7-saved/test", new
        {
            id = "s7-saved",
            protocol = "S7",
            host = "10.0.0.99",
            port = 1102,
            cpuType = "S7200Smart",
            rack = 0,
            slot = 1
        });
        draftOverrideResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await draftOverrideResponse.Content.ReadAsStringAsync()).Should().Contain("probed:10.0.0.99");

        // 2. 专用 test-draft 端点
        using var testDraftResponse = await host.Client.PostAsJsonAsync("/api/communication/plc/test-draft", new
        {
            protocol = "MC",
            host = "10.0.0.88",
            port = 5002,
            mcAddressMode = "IqF_Octal"
        });
        testDraftResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await testDraftResponse.Content.ReadAsStringAsync()).Should().Contain("probed:10.0.0.88");

        host.ConfigAuthority.MutationCount.Should().Be(0);
        await host.Lifecycle.DidNotReceive().OnProfilesUpdatedAsync(Arg.Any<ExecutionResourceProfilesConfig>(), Arg.Any<CancellationToken>());
        probedHosts.Should().Equal("10.0.0.99", "10.0.0.88");
    }

    [Fact]
    public async Task SerialPortsAndTestDraftEndpoints_ShouldEnumerateAndProbeCrossPlatformPorts()
    {
        await using var host = await TestHostFixture.CreateAsync(
            new AppConfig(),
            serialProbe: (profile, _) => Task.FromResult((true, $"serial-ok:{profile.PortName}:{profile.BaudRate}")));

        using var portsResp = await host.Client.GetAsync("/api/communication/serial/ports");
        portsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var portsDoc = JsonDocument.Parse(await portsResp.Content.ReadAsStringAsync());
        portsDoc.RootElement.TryGetProperty("ports", out _).Should().BeTrue();

        using var draftResp = await host.Client.PostAsJsonAsync("/api/communication/serial/test-draft", new
        {
            portName = "/dev/ttyUSB0",
            baudRate = 115200,
            dataBits = 8,
            stopBits = "One",
            parity = "None"
        });
        draftResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await draftResp.Content.ReadAsStringAsync();
        json.Should().Contain("\"success\":true");
        json.Should().Contain("serial-ok:/dev/ttyUSB0:115200");

        // 跨平台发现过滤与大小写保真契约验证
        var linuxPorts = SerialPhotoelectricPortDiscovery.DiscoverFromPortNames(
            ["COM3", "/dev/ttyS0", "/dev/ttyUSB1", "/dev/ttyUSB0", "/dev/ttyACM0", "/dev/ttyprintk"],
            isWindows: false,
            isLinux: true);
        linuxPorts.Select(p => p.PortName).Should().Equal("/dev/ttyUSB0", "/dev/ttyUSB1", "/dev/ttyACM0", "/dev/ttyS0");

        var winPorts = SerialPhotoelectricPortDiscovery.DiscoverFromPortNames(
            ["com10", "COM2", "/dev/ttyUSB0"],
            isWindows: true,
            isLinux: false);
        winPorts.Select(p => p.PortName).Should().Equal("COM2", "COM10");
    }

    [Fact]
    public async Task TestPlcConnection_ShouldSupportSavedModbusTcpProfile()
    {
        var initial = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "modbus-probe",
                        Name = "Modbus Probe",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 502,
                        UnitId = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "0",
                                DataType = "Word",
                                CanRead = true,
                                AllowedFunctionCodes = ["ReadHolding"]
                            }
                        ]
                    }
                ]
            }
        };

        await using var host = await TestHostFixture.CreateAsync(
            initial,
            plcProbe: (profile, _) => Task.FromResult((true, $"probed:{profile.Protocol}:{profile.Id}")));

        using var response = await host.Client.PostAsync("/api/communication/plc/modbus-probe/test", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("\"success\":true");
        json.Should().Contain("probed:MODBUS_TCP:modbus-probe");
    }

    private sealed class TestHostFixture : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private TestHostFixture(
            WebApplication app,
            InMemoryAppConfigAuthority configAuthority,
            ICommunicationLifecycleCoordinator lifecycle,
            ITcpDeviceManager tcpDeviceManager)
        {
            _app = app;
            ConfigAuthority = configAuthority;
            Lifecycle = lifecycle;
            TcpDeviceManager = tcpDeviceManager;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }
        public InMemoryAppConfigAuthority ConfigAuthority { get; }
        public ICommunicationLifecycleCoordinator Lifecycle { get; }
        public ITcpDeviceManager TcpDeviceManager { get; }

        public static async Task<TestHostFixture> CreateAsync(
            AppConfig initialConfig,
            string role = "Admin",
            Func<PlcExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? plcProbe = null,
            Func<SerialExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? serialProbe = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });
            builder.WebHost.UseTestServer();

            var configAuthority = new InMemoryAppConfigAuthority(initialConfig);
            var lifecycle = Substitute.For<ICommunicationLifecycleCoordinator>();
            var tcpDeviceManager = Substitute.For<ITcpDeviceManager>();
            var profileService = new CommunicationProfileService(
                configAuthority,
                lifecycle,
                NullLogger<CommunicationProfileService>.Instance,
                plcProbe,
                serialProbe);

            builder.Services.AddSingleton<IConfigurationService>(configAuthority);
            builder.Services.AddSingleton<ICommunicationLifecycleCoordinator>(lifecycle);
            builder.Services.AddSingleton<ITcpDeviceManager>(tcpDeviceManager);
            builder.Services.AddSingleton<ICommunicationProfileService>(profileService);

            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Items["CurrentUser"] = new ClearVision.Product.Application.Services.UserSession
                {
                    UserId = role.ToLowerInvariant(),
                    Username = role.ToLowerInvariant(),
                    Role = role
                };
                await next();
            });
            app.MapCommunicationProfileEndpoints();
            await app.StartAsync();

            return new TestHostFixture(app, configAuthority, lifecycle, tcpDeviceManager);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
