using ClearVision.Product.Infrastructure.AI;
using FluentAssertions;

namespace ClearVision.Product.Tests.AI;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "vision-agent")]
public sealed class AiSecretSanitizerTests
{
    [Fact]
    public void Redact_ShouldRemoveApiKeysAndBearerTokens()
    {
        var bearerToken = "sk" + "-secret-token";
        var apiKey = "cpa" + "-key";
        var authHeader = "Authorization";
        var bearerPrefix = "Bearer";
        var input = $"{authHeader}: {bearerPrefix} {bearerToken} x-api-key: {apiKey} apiKey=\"hidden\" token=abc123456789";

        var output = AiSecretSanitizer.Redact(input);

        output.Should().NotContain(bearerToken);
        output.Should().NotContain(apiKey);
        output.Should().NotContain("hidden");
        output.Should().NotContain("abc123456789");
        output.Should().Contain("<redacted>");
    }

    [Fact]
    public void Redact_ShouldRemoveUrlQueryAndTokenPathFragments()
    {
        var tokenPath = "sk" + "-abc123456789";
        var input = $"https://user:pass@10.1.2.3/v1/{tokenPath}/chat?api_key=secret&token=secret2";

        var output = AiSecretSanitizer.Redact(input);

        output.Should().NotContain("secret");
        output.Should().NotContain(tokenPath);
        output.Should().Contain("<redacted>");
    }

    [Fact]
    public void RedactBaseUrlForReport_ShouldHideHostPathQueryAndUserInfo()
    {
        var output = AiSecretSanitizer.RedactBaseUrlForReport(
            "https://user:pass@10.20.30.40/cpa/v1/chat/completions?api_key=secret");

        output.Should().Be("https://<redacted-host>/<redacted-path>");
    }

    [Fact]
    public void Redact_ShouldCatchBareKeysShortBearerAzureHeaderBasicAuth_AndPreserveOtherQueryParamsAndModelPaths()
    {
        var input = "err sk-proj-1234567890ab sk-ant-abcdef123456 AIzaSyA12345678901234567890 " +
                    "Bearer abcd Ocp-Apim-Subscription-Key: az-sub-secret " +
                    "x-api-key: prefix&remaining-secret x-api-key: #whole-secret " +
                    "https://fabuser:fabpass@10.1.2.3/deployments/gpt-4o-mini-2024-07-18/chat?api-key=az-q-secret&refresh_token=rt-q-secret&api-version=2024-06-01 " +
                    "{\"client_secret\":\"cs-val\",\"password\":\"pw-val\"}";

        var output = AiSecretSanitizer.Redact(input);

        output.Should().NotContain("sk-proj-1234567890ab");
        output.Should().NotContain("sk-ant-abcdef123456");
        output.Should().NotContain("AIzaSyA12345678901234567890");
        output.Should().NotContain("Bearer abcd");
        output.Should().NotContain("az-sub-secret");
        output.Should().NotContain("remaining-secret");
        output.Should().NotContain("whole-secret");
        output.Should().NotContain("fabpass");
        output.Should().NotContain("az-q-secret");
        output.Should().NotContain("rt-q-secret");
        output.Should().NotContain("cs-val");
        output.Should().NotContain("pw-val");
        output.Should().Contain("&api-version=2024-06-01");
        output.Should().Contain("/deployments/gpt-4o-mini-2024-07-18/chat");
    }

    [Fact]
    public void Wave1_BaseUrlValidation_CustomProtocolAuthMode_AndRedactedExtraHeaderPreservation()
    {
        // 1. 允许厂内私有网段与回环，拒绝非法 scheme 与云元数据 169.254.169.254
        AiEndpointResolver.TryValidateHttpBaseUrl("http://10.20.30.40:8000/v1", false, out _).Should().BeTrue();
        AiEndpointResolver.TryValidateHttpBaseUrl("http://192.168.1.50:11434", false, out _).Should().BeTrue();
        AiEndpointResolver.TryValidateHttpBaseUrl("file:///etc/passwd", true, out _).Should().BeFalse();
        AiEndpointResolver.TryValidateHttpBaseUrl("javascript:alert(1)", true, out _).Should().BeFalse();
        AiEndpointResolver.TryValidateHttpBaseUrl("not-a-url", true, out _).Should().BeFalse();
        AiEndpointResolver.TryValidateHttpBaseUrl("http://169.254.169.254/latest/meta-data", true, out _).Should().BeFalse();

        // 2. ApplyCustomProtocol 不覆写用户显式指定的 authMode 与 authHeaderName
        var noneProvider = new AiProviderConfig { AuthMode = AiModelConfig.AuthModeNone };
        AiProviderCatalog.ApplyCustomProtocol(noneProvider, AiProviderCatalog.CustomOpenAiChat);
        noneProvider.AuthMode.Should().Be(AiModelConfig.AuthModeNone);

        var hdrProvider = new AiProviderConfig { AuthMode = AiModelConfig.AuthModeHeaderKey, AuthHeaderName = "X-Fab-Key" };
        AiProviderCatalog.ApplyCustomProtocol(hdrProvider, AiProviderCatalog.CustomOpenAiResponses);
        hdrProvider.AuthMode.Should().Be(AiModelConfig.AuthModeHeaderKey);
        hdrProvider.AuthHeaderName.Should().Be("X-Fab-Key");

        // 3. UpdateProvider 收到 <redacted> 扩展头/查询参数时保留原真值不被覆写
        var tempDir = Path.Combine(Path.GetTempPath(), "cv-wave1-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AiConfigStore(
                Microsoft.Extensions.Options.Options.Create(new AiGenerationOptions()),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<AiConfigStore>.Instance,
                tempDir);
            var created = store.AddProvider(new AiProviderConfig
            {
                Name = "Fab Azure",
                Protocol = AiModelConfig.ProtocolOpenAiCompatible,
                BaseUrl = "http://10.1.2.3:8080/v1",
                AuthMode = AiModelConfig.AuthModeNone,
                ExtraHeaders = new Dictionary<string, string> { ["Ocp-Apim-Subscription-Key"] = "real-az-key", ["X-Trace"] = "v1" },
                ExtraQuery = new Dictionary<string, string> { ["api-key"] = "real-q-key" }
            });
            var updated = store.UpdateProvider(created.Id, new AiProviderConfig
            {
                Name = "Fab Azure Edited",
                ExtraHeaders = new Dictionary<string, string> { ["Ocp-Apim-Subscription-Key"] = "<redacted>", ["X-Trace"] = "v2" },
                ExtraQuery = new Dictionary<string, string> { ["api-key"] = "<redacted>" }
            }, AiApiKeyUpdateMode.Keep)!;
            updated.ExtraHeaders!["Ocp-Apim-Subscription-Key"].Should().Be("real-az-key");
            updated.ExtraHeaders["X-Trace"].Should().Be("v2");
            updated.ExtraQuery!["api-key"].Should().Be("real-q-key");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
