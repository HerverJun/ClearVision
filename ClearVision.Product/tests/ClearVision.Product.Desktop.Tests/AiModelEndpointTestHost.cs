using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

internal static class AiModelEndpointTestHelpers
{
    public static StringContent Json(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    public static StringContent JsonContent(object payload) => Json(payload);

    public static HttpResponseMessage JsonResponse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}

internal sealed class AiModelEndpointTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private readonly string _storageDirectory;

    private readonly HttpClient _apiHttpClient;

    private readonly HttpClient _catalogHttpClient;

    private AiModelEndpointTestHost(
        WebApplication app,
        AiConfigStore aiConfigStore,
        string storageDirectory,
        HttpClient apiHttpClient,
        HttpClient catalogHttpClient)
    {
        _app = app;
        AiConfigStore = aiConfigStore;
        _storageDirectory = storageDirectory;
        _apiHttpClient = apiHttpClient;
        _catalogHttpClient = catalogHttpClient;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public AiConfigStore AiConfigStore { get; }

    public InMemoryAppConfigAuthority ConfigurationService { get; private init; } = null!;

    public AiConfigStore CreateReloadedStore()
    {
        return new AiConfigStore(
            Options.Create(new AiGenerationOptions
            {
                Provider = "OpenAI Compatible",
                Model = "gpt-4o-mini",
                ApiKey = string.Empty,
                BaseUrl = "https://api.openai.com/v1",
                TimeoutSeconds = 90
            }),
            NullLogger<AiConfigStore>.Instance,
            _storageDirectory);
    }

    public static async Task<AiModelEndpointTestHost> CreateAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? aiSendAsync = null,
        AppConfig? appConfig = null,
        string userRole = "Admin",
        IAiPersistenceFaultInjector? persistenceFaultInjector = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();

        var storageDirectory = Path.Combine(Path.GetTempPath(), $"cv-ai-model-endpoints-{Guid.NewGuid():N}");
        var effectiveConfig = appConfig ?? new AppConfig();
        effectiveConfig.Normalize();
        var configService = new InMemoryAppConfigAuthority(effectiveConfig);
        builder.Services.AddSingleton<IConfigurationService>(configService);
        builder.Services.AddSingleton(Substitute.For<ClearVision.Product.Core.Cameras.ICameraManager>());
        builder.Services.AddSingleton<AiAuxiliaryPersistenceHealth>();

        var aiConfigStore = new AiConfigStore(
            Options.Create(new AiGenerationOptions
            {
                Provider = "OpenAI Compatible",
                Model = "gpt-4o-mini",
                ApiKey = "default-key",
                BaseUrl = "https://api.openai.com/v1",
                TimeoutSeconds = 90
            }),
            NullLogger<AiConfigStore>.Instance,
            storageDirectory,
            persistenceFaultInjector);
        builder.Services.AddSingleton(aiConfigStore);
        var apiHttpClient = aiSendAsync == null
            ? new HttpClient()
            : new HttpClient(new CaptureHandler(aiSendAsync));
        var catalogHttpClient = aiSendAsync == null
            ? new HttpClient(AiUpstreamModelCatalog.CreateHttpMessageHandler())
            : new HttpClient(new CaptureHandler(aiSendAsync));
        builder.Services.AddSingleton(new AiApiClient(apiHttpClient, aiConfigStore));
        builder.Services.AddSingleton(new AiUpstreamModelCatalog(catalogHttpClient));

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Items["CurrentUser"] = new UserSession
            {
                UserId = "admin",
                Username = "admin",
                Role = userRole
            };
            await next();
        });
        app.MapSettingsEndpoints();
        await app.StartAsync();
        return new AiModelEndpointTestHost(app, aiConfigStore, storageDirectory, apiHttpClient, catalogHttpClient)
        {
            ConfigurationService = configService
        };
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        _apiHttpClient.Dispose();
        _catalogHttpClient.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (Directory.Exists(_storageDirectory))
        {
            Directory.Delete(_storageDirectory, recursive: true);
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _sendAsync;

        public CaptureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        {
            _sendAsync = sendAsync;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return _sendAsync(request, cancellationToken);
        }
    }
}

internal sealed record CapturedUpstreamRequest(
    string Method,
    string Path,
    string QueryString,
    Dictionary<string, string> Headers);

internal sealed class LocalFakeUpstreamServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<CapturedUpstreamRequest> _requests;

    private LocalFakeUpstreamServer(
        WebApplication app,
        string baseUrl,
        ConcurrentQueue<CapturedUpstreamRequest> requests)
    {
        _app = app;
        BaseUrl = baseUrl;
        _requests = requests;
    }

    public string BaseUrl { get; }

    public IReadOnlyList<CapturedUpstreamRequest> Requests => _requests.ToArray();

    public static Task<LocalFakeUpstreamServer> StartAsync(string responseJson) =>
        StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(responseJson);
        });

    public static async Task<LocalFakeUpstreamServer> StartAsync(Func<HttpContext, Task> respondAsync)
    {
        var requests = new ConcurrentQueue<CapturedUpstreamRequest>();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        app.Map("/{**catchAll}", async (HttpContext ctx) =>
        {
            var headers = ctx.Request.Headers.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.ToString(),
                StringComparer.OrdinalIgnoreCase);
            requests.Enqueue(new CapturedUpstreamRequest(
                ctx.Request.Method,
                ctx.Request.Path.ToString(),
                ctx.Request.QueryString.ToString(),
                headers));
            await respondAsync(ctx);
        });

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();
        return new LocalFakeUpstreamServer(app, address.TrimEnd('/'), requests);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed class EndpointPersistenceFaultInjector : IAiPersistenceFaultInjector
{
    public AiPersistenceStage? FailingStage { get; set; }

    public string SensitiveFailureMessage { get; set; } = "endpoint persistence fault";

    public void OnStage(AiPersistenceStage stage, string authority, string path)
    {
        if (FailingStage == stage)
        {
            throw new IOException(SensitiveFailureMessage);
        }
    }
}
