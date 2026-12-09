// AiUpstreamModelCatalogTests.cs
// 上游模型列表获取测试（假 HttpMessageHandler，不访问网络）

using System.Net;
using System.Text;
using ClearVision.Product.Infrastructure.AI;
using Xunit;

namespace ClearVision.Product.Tests.AI;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "vision-agent")]
public class AiUpstreamModelCatalogTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses;
        public List<HttpRequestMessage> Requests { get; } = new();

        public FakeHandler(params (HttpStatusCode, string)[] responses)
        {
            _responses = new Queue<(HttpStatusCode, string)>(responses);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var (status, body) = _responses.Dequeue();
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static AiUpstreamModelCatalog Create(FakeHandler handler) => new(new HttpClient(handler));

    [Fact]
    public async Task OpenAiCompatible_ShouldParseDataAndSendBearer()
    {
        var handler = new FakeHandler((HttpStatusCode.OK,
            "{\"data\":[{\"id\":\"b-model\",\"owned_by\":\"acme\",\"created\":1700000000},{\"id\":\"a-model\",\"context_length\":8192,\"architecture\":{\"input_modalities\":[\"text\",\"image\"]}},{\"id\":\"A-MODEL\"}]}"));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig { Protocol = "openai_compatible", BaseUrl = "https://host/v1/chat/completions", ApiKey = "sk-secret" },
            CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(new[] { "a-model", "b-model" }, result.Models.Select(m => m.Id));
        Assert.Equal(8192, result.Models[0].ContextLength);
        Assert.True(result.Models[0].SupportsVision);
        Assert.Null(result.Models[1].SupportsVision);
        Assert.Equal("acme", result.Models[1].OwnedBy);
        Assert.NotNull(result.Models[1].CreatedAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://host/v1/models", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("sk-secret", request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task OpenAiCompatible_ShouldAcceptBareArrayAndStringItems()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, "[\"m1\",{\"name\":\"m2\"}]"));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig { Protocol = "openai_compatible", BaseUrl = "https://host", ApiKey = "k" },
            CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(new[] { "m1", "m2" }, result.Models.Select(m => m.Id));
    }

    [Fact]
    public async Task Anthropic_ShouldPaginateAndSendVersionHeader()
    {
        var handler = new FakeHandler(
            (HttpStatusCode.OK, "{\"data\":[{\"id\":\"claude-1\",\"display_name\":\"Claude 1\",\"capabilities\":{\"thinking\":{\"supported\":true},\"image_input\":{\"supported\":false}}}],\"has_more\":true,\"last_id\":\"claude-1\"}"),
            (HttpStatusCode.OK, "{\"data\":[{\"id\":\"claude-2\"}],\"has_more\":false,\"last_id\":\"claude-2\"}"));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig { Protocol = "anthropic", BaseUrl = "https://api.anthropic.com", ApiKey = "ak" },
            CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(2, result.Models.Count);
        Assert.Equal("Claude 1", result.Models[0].DisplayName);
        Assert.True(result.Models[0].SupportsReasoning);
        Assert.False(result.Models[0].SupportsVision);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("after_id=claude-1", handler.Requests[1].RequestUri!.Query);
        Assert.Equal("ak", handler.Requests[0].Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", handler.Requests[0].Headers.GetValues("anthropic-version").Single());
        Assert.Null(handler.Requests[0].Headers.Authorization);
    }

    [Fact]
    public async Task Ollama_ShouldUseTagsWithoutAuth()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, "{\"models\":[{\"name\":\"llama3:latest\",\"details\":{\"family\":\"llama\"}}]}"));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig { Protocol = "ollama_native", BaseUrl = "http://localhost:11434" },
            CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal("llama3:latest", result.Models.Single().Id);
        Assert.Equal("llama", result.Models.Single().OwnedBy);
        Assert.Equal("http://localhost:11434/api/tags", handler.Requests.Single().RequestUri!.ToString());
        Assert.Null(handler.Requests.Single().Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "auth_failed")]
    [InlineData(HttpStatusCode.NotFound, "models_endpoint_not_found")]
    [InlineData(HttpStatusCode.BadGateway, "provider_error")]
    public async Task HttpFailure_ShouldBeClassifiedWithoutLeakingKey(HttpStatusCode status, string expectedCode)
    {
        var handler = new FakeHandler((status, "{\"error\":\"bad key sk-secret\"}"));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig { Protocol = "openai_compatible", BaseUrl = "https://host/v1", ApiKey = "sk-secret" },
            CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(expectedCode, result.ErrorCode);
        Assert.DoesNotContain("sk-secret", result.Message);
        Assert.Empty(result.Models);
    }

    [Fact]
    public async Task InvalidInputs_ShouldFailBeforeAnyRequest()
    {
        var handler = new FakeHandler();
        var catalog = Create(handler);

        var azure = await catalog.ListAsync(new AiProviderConfig { Protocol = "azure_openai", BaseUrl = "https://x", ApiKey = "k" }, CancellationToken.None);
        var noKey = await catalog.ListAsync(new AiProviderConfig { Protocol = "openai_compatible", BaseUrl = "https://x/v1" }, CancellationToken.None);
        var badUrl = await catalog.ListAsync(new AiProviderConfig { Protocol = "openai_compatible", BaseUrl = "ftp://x", ApiKey = "k" }, CancellationToken.None);

        Assert.Equal("unsupported_protocol", azure.ErrorCode);
        Assert.Equal("missing_api_key", noKey.ErrorCode);
        Assert.Equal("base_url_error", badUrl.ErrorCode);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task NonJsonBody_ShouldReturnBadResponse()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, "<html>not json</html>"));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig { Protocol = "openai_compatible", BaseUrl = "https://host/v1", ApiKey = "k" },
            CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("bad_response", result.ErrorCode);
    }

    [Fact]
    public async Task RedirectResponse_ShouldFailWithRedirectNotAllowedAndDisableAutoRedirect()
    {
        using var primaryHandler = AiUpstreamModelCatalog.CreateHttpMessageHandler();
        var socketsHandler = Assert.IsType<SocketsHttpHandler>(primaryHandler);
        Assert.False(socketsHandler.AllowAutoRedirect);

        var handler = new FakeHandler((HttpStatusCode.Found, string.Empty));

        var result = await Create(handler).ListAsync(
            new AiProviderConfig
            {
                Protocol = "openai_compatible",
                BaseUrl = "https://host/v1",
                AuthMode = AiModelConfig.AuthModeHeaderKey,
                AuthHeaderName = "X-Custom-Auth",
                ApiKey = "sk-secret"
            },
            CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("redirect_not_allowed", result.ErrorCode);
        Assert.Equal(302, result.StatusCode);
        Assert.Contains("请直接配置最终上游地址", result.Message);
        Assert.DoesNotContain("sk-secret", result.Message);
        Assert.Empty(result.Models);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void AiHttpMessageHandler_ShouldBypassSystemProxyForIntranetAndLoopbackButRespectForPublic()
    {
        using var primaryHandler = AiUpstreamModelCatalog.CreateHttpMessageHandler();
        var socketsHandler = Assert.IsType<SocketsHttpHandler>(primaryHandler);
        Assert.NotNull(socketsHandler.Proxy);

        var proxy = new IntranetBypassWebProxy(new WebProxy("http://127.0.0.1:7890"));

        Assert.True(proxy.IsBypassed(new Uri("http://127.0.0.1:11434/api/tags")));
        Assert.True(proxy.IsBypassed(new Uri("http://localhost:8000/v1/models")));
        Assert.True(proxy.IsBypassed(new Uri("http://10.73.133.147:8000/v1/models")));
        Assert.True(proxy.IsBypassed(new Uri("http://192.168.1.20:8000/v1/models")));
        Assert.True(proxy.IsBypassed(new Uri("http://172.16.0.5:8000/v1/models")));
        Assert.True(proxy.IsBypassed(new Uri("http://vllm-internal:8000/v1/models")));
        Assert.True(proxy.IsBypassed(new Uri("http://[::1]:8000/v1/models")));
        Assert.True(proxy.IsBypassed(new Uri("http://[fd12:3456::1]:8000/v1/models")));
        Assert.Null(proxy.GetProxy(new Uri("http://10.73.133.147:8000/v1/models")));

        var publicUri = new Uri("https://api.deepseek.com/v1/models");
        Assert.False(proxy.IsBypassed(publicUri));
        Assert.Equal(new Uri("http://127.0.0.1:7890"), proxy.GetProxy(publicUri));

        var publicIpv6Uri = new Uri("https://[2606:4700:4700::1111]/v1/models");
        Assert.False(proxy.IsBypassed(publicIpv6Uri));
        Assert.Equal(new Uri("http://127.0.0.1:7890"), proxy.GetProxy(publicIpv6Uri));
    }
}
