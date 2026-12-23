// AiEndpointResolverTests.cs
// AI 上游地址解析器测试

using ClearVision.Product.Infrastructure.AI;
using Xunit;

namespace ClearVision.Product.Tests.AI;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "vision-agent")]
public class AiEndpointResolverTests
{
    [Theory]
    [InlineData(null, "https://api.openai.com/v1/chat/completions")]
    [InlineData("", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.deepseek.com", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.deepseek.com/v1", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.deepseek.com/v1/", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://host/v1/chat/completions", "https://host/v1/chat/completions")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4/chat/completions")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3", "https://ark.cn-beijing.volces.com/api/v3/chat/completions")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions")]
    [InlineData("http://localhost:1234", "http://localhost:1234/v1/chat/completions")]
    [InlineData("https://host/proxy?token=a", "https://host/proxy/v1/chat/completions?token=a")]
    public void ResolveOpenAiChatUrl_ShouldNormalize(string? baseUrl, string expected)
    {
        Assert.Equal(expected, AiEndpointResolver.ResolveOpenAiChatUrl(baseUrl));
    }

    [Theory]
    [InlineData("https://host/v1", "https://host/v1/responses")]
    [InlineData("https://host/v1/chat/completions", "https://host/v1/responses")]
    [InlineData("https://host/v1/responses", "https://host/v1/responses")]
    public void ResolveOpenAiResponsesUrl_ShouldNormalize(string baseUrl, string expected)
    {
        Assert.Equal(expected, AiEndpointResolver.ResolveOpenAiResponsesUrl(baseUrl));
    }

    [Theory]
    [InlineData(null, "https://api.anthropic.com/v1/messages")]
    [InlineData("https://api.anthropic.com", "https://api.anthropic.com/v1/messages")]
    [InlineData("https://api.anthropic.com/v1", "https://api.anthropic.com/v1/messages")]
    [InlineData("https://api.anthropic.com/v1/messages", "https://api.anthropic.com/v1/messages")]
    public void ResolveAnthropicMessagesUrl_ShouldNormalize(string? baseUrl, string expected)
    {
        Assert.Equal(expected, AiEndpointResolver.ResolveAnthropicMessagesUrl(baseUrl));
    }

    [Theory]
    [InlineData(null, "http://localhost:11434/api/chat")]
    [InlineData("http://10.0.0.5:11434", "http://10.0.0.5:11434/api/chat")]
    [InlineData("http://10.0.0.5:11434/api/chat", "http://10.0.0.5:11434/api/chat")]
    public void ResolveOllamaChatUrl_ShouldNormalize(string? baseUrl, string expected)
    {
        Assert.Equal(expected, AiEndpointResolver.ResolveOllamaChatUrl(baseUrl));
    }

    [Theory]
    [InlineData("openai_compatible", "https://host/v1/chat/completions", "https://host/v1/models")]
    [InlineData("openai_compatible", "https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4/models")]
    [InlineData("anthropic", "https://api.anthropic.com", "https://api.anthropic.com/v1/models")]
    [InlineData("anthropic", "https://api.anthropic.com/v1/messages", "https://api.anthropic.com/v1/models")]
    [InlineData("ollama_native", "http://localhost:11434/api/chat", "http://localhost:11434/api/tags")]
    [InlineData("azure_openai", "https://x.openai.azure.com", null)]
    public void ResolveModelsUrl_ShouldFollowProtocol(string protocol, string baseUrl, string? expected)
    {
        Assert.Equal(expected, AiEndpointResolver.ResolveModelsUrl(protocol, baseUrl));
    }

    [Theory]
    [InlineData(null, "https://api.openai.com/v1")]
    [InlineData("https://host/v1/chat/completions", "https://host/v1")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4")]
    [InlineData("https://host/proxy?token=a", "https://host/proxy/v1?token=a")]
    public void ResolveOpenAiBaseUrl_ShouldKeepQueryAndDropEndpointSuffix(string? baseUrl, string expected)
    {
        Assert.Equal(expected, AiEndpointResolver.ResolveOpenAiBaseUrl(baseUrl));
    }

    [Fact]
    public void AppendQuery_ShouldEncodeAndMergeWithExistingQuery()
    {
        var url = AiEndpointResolver.AppendQuery(
            "https://host/v1/models?a=1",
            new Dictionary<string, string> { ["api version"] = "x y" });

        Assert.Equal("https://host/v1/models?a=1&api+version=x+y", url);
    }

    [Fact]
    public void Wave3_StripFragment_AndDeduplicateAppendQueryKeys()
    {
        var chatUrl = AiEndpointResolver.ResolveOpenAiChatUrl("https://fab-gw.local/v1/chat/completions?tenant=cn#section");
        Assert.Equal("https://fab-gw.local/v1/chat/completions?tenant=cn", chatUrl);

        var dedupUrl = AiEndpointResolver.AppendQuery(
            "https://fab-gw.local/v1/models?limit=10&tenant=cn#frag",
            new Dictionary<string, string> { ["limit"] = "50" });
        Assert.Equal("https://fab-gw.local/v1/models?tenant=cn&limit=50", dedupUrl);
    }
}
