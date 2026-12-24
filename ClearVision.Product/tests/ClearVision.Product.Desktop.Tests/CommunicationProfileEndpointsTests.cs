using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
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
            Func<PlcExecutionResourceProfile, CancellationToken, Task<(bool Success, string Message)>>? plcProbe = null)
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
                plcProbe);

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
