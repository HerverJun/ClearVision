// AiBaseUrlPersistenceAndGuardTests.cs
// AI 模型 BaseUrl 持久化、部分更新保留、空地址零外发守卫与 ProviderId 冲突校验测试

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ClearVision.Product.Infrastructure.AI;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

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
public sealed class AiBaseUrlPersistenceAndGuardTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _modelsFilePath;
    private readonly Microsoft.Extensions.Logging.ILogger<AiConfigStore> _storeLogger;
    private readonly IOptions<AiGenerationOptions> _initialOptions;

    public AiBaseUrlPersistenceAndGuardTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"cv-ai-baseurl-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDir);
        _modelsFilePath = Path.Combine(_testDir, "ai_models.json");
        _storeLogger = Substitute.For<Microsoft.Extensions.Logging.ILogger<AiConfigStore>>();
        _initialOptions = Options.Create(new AiGenerationOptions
        {
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            ApiKey = string.Empty,
            Model = "default-model",
            BaseUrl = "http://127.0.0.1:8000/v1",
            TimeoutSeconds = 60
        });
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, recursive: true);
            }
        }
        catch
        {
            // ignore cleanup failures
        }
    }

    private AiConfigStore CreateStore() => new(_initialOptions, _storeLogger, _testDir);

    [Fact]
    public void SaveAndPartialUpdateWithoutBaseUrl_ShouldPreserveProviderBaseUrlOnDisk()
    {
        const string expectedBaseUrl = "http://10.73.133.147:8000/v1";
        var store = CreateStore();

        var added = store.Add(new AiModelConfig
        {
            Id = "lan-vllm",
            Name = "LAN vLLM",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            AuthMode = AiModelConfig.AuthModeNone,
            Model = "qwen2.5-7b",
            BaseUrl = expectedBaseUrl,
            ApiKey = string.Empty,
            TimeoutMs = 60000
        });

        added.BaseUrl.Should().Be(expectedBaseUrl);
        AssertProviderBaseUrlOnDisk(added.ProviderId!, expectedBaseUrl);

        // P2 regression #1: partial update with BaseUrl = null must keep saved BaseUrl
        var updatedNull = store.Update(added.Id, new AiModelConfig
        {
            Name = "LAN vLLM",
            Provider = "OpenAI Compatible",
            Model = "qwen2.5-7b",
            BaseUrl = null,
            TimeoutMs = 90000,
            IsEnabled = true
        });

        updatedNull.Should().NotBeNull();
        updatedNull!.BaseUrl.Should().Be(expectedBaseUrl);
        updatedNull.TimeoutMs.Should().Be(90000);
        AssertProviderBaseUrlOnDisk(added.ProviderId!, expectedBaseUrl);

        // P2 regression #2: partial update with whitespace BaseUrl must also keep saved BaseUrl
        var updatedWhitespace = store.Update(added.Id, new AiModelConfig
        {
            Name = "LAN vLLM",
            Provider = "OpenAI Compatible",
            Model = "qwen2.5-7b",
            BaseUrl = "   ",
            TimeoutMs = 45000,
            IsEnabled = true
        });

        updatedWhitespace.Should().NotBeNull();
        updatedWhitespace!.BaseUrl.Should().Be(expectedBaseUrl);
        AssertProviderBaseUrlOnDisk(added.ProviderId!, expectedBaseUrl);
    }

    [Fact]
    public async Task StreamCompleteAsync_WhenOpenAiCompatibleBaseUrlMissing_ShouldRejectWithoutOutboundRequest()
    {
        var outboundCallCount = 0;
        using var handler = new CountingStubHandler((_, _) =>
        {
            Interlocked.Increment(ref outboundCallCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var httpClient = new HttpClient(handler);
        var configStore = CreateStore();
        var apiClient = new AiApiClient(httpClient, configStore);

        var options = new AiGenerationOptions
        {
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            WireApi = AiModelConfig.WireApiChatCompletions,
            AuthMode = AiModelConfig.AuthModeBearer,
            ApiKey = "intranet-secret-key-must-not-leak",
            Model = "qwen2.5-7b",
            BaseUrl = null,
            TimeoutSeconds = 10
        };

        var act = async () => await apiClient.StreamCompleteAsync(
            "system",
            new List<ChatMessage> { new("user", "ping") },
            _ => { },
            options);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*BaseUrl*");
        outboundCallCount.Should().Be(0, "empty BaseUrl on OpenAI Compatible provider must never send outbound requests or leak API keys to api.openai.com");
    }

    [Fact]
    public void AddAndUpdate_WithExplicitProviderIdAndConflictingBaseUrl_ShouldThrowInsteadOfSilentDrop()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig
        {
            Name = "LAN Gateway",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            AuthMode = AiModelConfig.AuthModeNone,
            BaseUrl = "http://10.73.133.147:8000/v1",
            ApiKey = string.Empty
        });

        // Unknown ProviderId on Add must fail fast
        var addUnknown = () => store.Add(new AiModelConfig
        {
            Id = "unknown-provider-model",
            Name = "Unknown",
            Provider = "OpenAI Compatible",
            ProviderId = "provider_missing",
            Model = "m1"
        });
        addUnknown.Should().Throw<InvalidOperationException>()
            .WithMessage("*不存在*");

        // Conflicting BaseUrl with explicit ProviderId on Add must fail fast
        var addConflicting = () => store.Add(new AiModelConfig
        {
            Id = "conflict-add",
            Name = "Conflict Add",
            Provider = "OpenAI Compatible",
            ProviderId = provider.Id,
            BaseUrl = "http://10.0.0.2:8000/v1",
            Model = "m1"
        });
        addConflicting.Should().Throw<InvalidOperationException>()
            .WithMessage("*providerId*BaseUrl*");

        // Matching (or omitted) BaseUrl with explicit ProviderId succeeds
        var bound = store.Add(new AiModelConfig
        {
            Id = "bound-model",
            Name = "Bound Model",
            Provider = "OpenAI Compatible",
            ProviderId = provider.Id,
            Model = "m1"
        });
        bound.BaseUrl.Should().Be("http://10.73.133.147:8000/v1");

        // Conflicting BaseUrl with explicit ProviderId on Update must fail fast
        var updateConflicting = () => store.Update(bound.Id, new AiModelConfig
        {
            Name = "Bound Model",
            Provider = "OpenAI Compatible",
            ProviderId = provider.Id,
            BaseUrl = "http://10.0.0.2:8000/v1",
            Model = "m1"
        });
        updateConflicting.Should().Throw<InvalidOperationException>()
            .WithMessage("*providerId*BaseUrl*");
    }

    private void AssertProviderBaseUrlOnDisk(string providerId, string expectedBaseUrl)
    {
        File.Exists(_modelsFilePath).Should().BeTrue();
        using var doc = JsonDocument.Parse(File.ReadAllText(_modelsFilePath));
        var provider = doc.RootElement.GetProperty("providers")
            .EnumerateArray()
            .Single(p => string.Equals(p.GetProperty("id").GetString(), providerId, StringComparison.OrdinalIgnoreCase));
        provider.GetProperty("baseUrl").GetString().Should().Be(expectedBaseUrl);
    }

    private sealed class CountingStubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }
}
