using System.Net;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class ExecutionResourceEndpointsTests
{
    [Fact]
    public async Task PutAndGetExecutionResources_OnCleanDisk_ShouldPersistAndResolveModbusAndSerial()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-exec-res-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var configPath = Path.Combine(tempDir, "config.json");
            var configService = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, configPath);
            await configService.LoadAsync();

            await using var host = await ExecutionResourceTestHost.CreateAsync(configService, UserRole.Admin);

            var getInitial = await host.Client.GetAsync("/api/settings/execution-resources");
            getInitial.StatusCode.Should().Be(HttpStatusCode.OK);
            using var initialDoc = JsonDocument.Parse(await getInitial.Content.ReadAsStringAsync());
            var revision = initialDoc.RootElement.GetProperty("revision").GetInt64();

            var payload = new
            {
                expectedRevision = revision,
                plcProfiles = new[]
                {
                    new
                    {
                        id = "modbus-line-1",
                        enabled = true,
                        protocol = "MODBUS_TCP",
                        host = "127.0.0.1",
                        port = 1502,
                        unitId = 1,
                        bindings = new[]
                        {
                            new
                            {
                                address = "100",
                                dataType = "Word",
                                canRead = true,
                                canWrite = true,
                                maxElementCount = 10,
                                allowedFunctionCodes = new[] { "ReadHolding", "WriteSingle" }
                            }
                        }
                    }
                },
                serialProfiles = new[]
                {
                    new
                    {
                        id = "scanner-com3",
                        enabled = true,
                        portName = "COM3",
                        baudRate = 115200,
                        dataBits = 8,
                        stopBits = "One",
                        parity = "None"
                    }
                }
            };

            using var putResponse = await host.Client.PutAsync(
                "/api/settings/execution-resources",
                new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));
            putResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            // 使用干净实例重新从磁盘加载，验证真实落盘与解析闭环
            var reloadedService = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, configPath);
            await reloadedService.LoadAsync();
            var resolver = new ServerExecutionResourceProfileResolver(reloadedService);

            var modbusResolved = resolver.ResolvePlc(
                "modbus-line-1",
                new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, "100", "ReadHolding", 2));
            modbusResolved.Resolved.Should().BeTrue(modbusResolved.Message);
            modbusResolved.Resource!.Port.Should().Be(1502);

            var serialResolved = resolver.ResolveSerial("scanner-com3");
            serialResolved.Resolved.Should().BeTrue(serialResolved.Message);
            serialResolved.Resource!.PortName.Should().Be("COM3");
            serialResolved.Resource.BaudRate.Should().Be(115200);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Resolver_ShouldResolveBuiltInPlcProfileByBothShortAndCompatibilityIds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-plc-compat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var configPath = Path.Combine(tempDir, "config.json");
            var configService = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, configPath);
            await configService.LoadAsync();
            var rev = configService.GetCurrent().Revision;
            await configService.MutateAsync(rev, cfg =>
            {
                cfg.Communication.S7.IpAddress = "192.168.0.10";
                cfg.Communication.S7.Port = 102;
                cfg.Communication.S7.CpuType = "S7-1200";
                cfg.Communication.S7.Mappings =
                [
                    new PlcAddressMapping { Name = "Trigger", Address = "DB1.DBW100", DataType = "Word", CanWrite = true }
                ];
            });

            var resolver = new ServerExecutionResourceProfileResolver(configService);
            var byShort = resolver.ResolvePlc("S7", new PlcExecutionResourceRequest(ExecutionPlcProtocols.SiemensS7, "DB1.DBW100", "Read", 1));
            var byCompat = resolver.ResolvePlc("communication:s7", new PlcExecutionResourceRequest(ExecutionPlcProtocols.SiemensS7, "DB1.DBW100", "Read", 1));

            byShort.Resolved.Should().BeTrue(byShort.Message);
            byCompat.Resolved.Should().BeTrue(byCompat.Message);
            byShort.Resource!.Host.Should().Be("192.168.0.10");
            byCompat.Resource!.Host.Should().Be("192.168.0.10");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PutExecutionResources_WithNonAdmin_ShouldReturn403()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-exec-403-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var configService = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, Path.Combine(tempDir, "config.json"));
            await configService.LoadAsync();
            await using var host = await ExecutionResourceTestHost.CreateAsync(configService, UserRole.Engineer);

            using var response = await host.Client.PutAsync(
                "/api/settings/execution-resources",
                new StringContent("{\"expectedRevision\":1,\"plcProfiles\":[],\"serialProfiles\":[]}", Encoding.UTF8, "application/json"));
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PutExecutionResources_WithReservedCompatibilityProfileId_ShouldReturn422()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-exec-reserved-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var configService = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, Path.Combine(tempDir, "config.json"));
            await configService.LoadAsync();
            await using var host = await ExecutionResourceTestHost.CreateAsync(configService, UserRole.Admin);

            var getInitial = await host.Client.GetAsync("/api/settings/execution-resources");
            using var initialDoc = JsonDocument.Parse(await getInitial.Content.ReadAsStringAsync());
            var revision = initialDoc.RootElement.GetProperty("revision").GetInt64();

            var payload = new
            {
                expectedRevision = revision,
                plcProfiles = new[]
                {
                    new
                    {
                        id = "communication:s7",
                        enabled = true,
                        protocol = "S7",
                        host = "127.0.0.1",
                        port = 102,
                        cpuType = "S71200",
                        rack = 0,
                        slot = 1,
                        bindings = new[]
                        {
                            new
                            {
                                address = "DB1.DBW0",
                                dataType = "Word",
                                canRead = true,
                                canWrite = false,
                                maxElementCount = 1
                            }
                        }
                    }
                },
                serialProfiles = Array.Empty<object>()
            };

            using var response = await host.Client.PutAsync(
                "/api/settings/execution-resources",
                new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class ExecutionResourceTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private ExecutionResourceTestHost(WebApplication app, HttpClient client)
        {
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<ExecutionResourceTestHost> CreateAsync(
            IConfigurationService configurationService,
            UserRole role)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton(configurationService);
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Items["CurrentUser"] = new ClearVision.Product.Application.Services.UserSession
                {
                    UserId = role.ToString().ToLowerInvariant(),
                    Username = role.ToString().ToLowerInvariant(),
                    Role = role.ToString()
                };
                await next();
            });
            app.MapExecutionResourceEndpoints();
            await app.StartAsync();
            return new ExecutionResourceTestHost(app, app.GetTestClient());
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
