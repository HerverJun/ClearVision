using System.Net;
using System.Text.Json;
using ClearVision.Product.Infrastructure.AI;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using static ClearVision.Product.Desktop.Tests.AiModelEndpointTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public class AiProviderEndpointsTests
{
    [Fact]
    public async Task ProviderEndpoints_ShouldMaskKeyAndRejectDeleteWhileReferenced()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        using var create = await host.Client.PostAsync("/api/ai/providers", Json(new
        {
            name = "DeepSeek",
            provider = "OpenAI Compatible",
            baseUrl = "https://api.deepseek.com",
            apiKey = "provider-secret-key"
        }));
        var createJson = await create.Content.ReadAsStringAsync();
        create.StatusCode.Should().Be(HttpStatusCode.OK, createJson);
        createJson.Should().NotContain("provider-secret-key");
        using var createDoc = JsonDocument.Parse(createJson);
        var providerId = createDoc.RootElement.GetProperty("id").GetString()!;
        createDoc.RootElement.GetProperty("hasApiKey").GetBoolean().Should().BeTrue();

        using var batch = await host.Client.PostAsync($"/api/ai/providers/{providerId}/models/batch", Json(new
        {
            models = new[] { new { model = "deepseek-chat" }, new { model = "deepseek-chat" }, new { model = "deepseek-reasoner" } }
        }));
        var batchJson = await batch.Content.ReadAsStringAsync();
        batch.StatusCode.Should().Be(HttpStatusCode.OK, batchJson);
        batchJson.Should().NotContain("provider-secret-key");
        using var batchDoc = JsonDocument.Parse(batchJson);
        batchDoc.RootElement.GetProperty("added").GetArrayLength().Should().Be(2);
        batchDoc.RootElement.GetProperty("skipped").GetInt32().Should().Be(1);
        host.AiConfigStore.GetAll().Count(m => m.ProviderId == providerId).Should().Be(2);

        using var list = await host.Client.GetAsync("/api/ai/providers");
        var listJson = await list.Content.ReadAsStringAsync();
        listJson.Should().NotContain("provider-secret-key");
        using var listDoc = JsonDocument.Parse(listJson);
        listDoc.RootElement.EnumerateArray()
            .First(x => x.GetProperty("id").GetString() == providerId)
            .GetProperty("modelCount").GetInt32().Should().Be(2);

        using var blocked = await host.Client.DeleteAsync($"/api/ai/providers/{providerId}");
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var update = await host.Client.PutAsync($"/api/ai/providers/{providerId}", Json(new
        {
            name = "DeepSeek 2",
            provider = "OpenAI Compatible",
            baseUrl = "https://api2.deepseek.com"
        }));
        update.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetAll().Where(m => m.ProviderId == providerId)
            .Should().OnlyContain(m => m.BaseUrl == "https://api2.deepseek.com" && m.ApiKey == "provider-secret-key");
    }

    [Fact]
    public async Task DiscoverModels_ShouldReuseStoredKeyOnlyWhenExplicitlyRequestedAndTargetMatches()
    {
        HttpRequestMessage? captured = null;
        await using var host = await AiModelEndpointTestHost.CreateAsync((request, _) =>
        {
            captured = request;
            return Task.FromResult(JsonResponse("{\"data\":[{\"id\":\"m-b\"},{\"id\":\"m-a\"}]}"));
        });
        var provider = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "Stored",
            BaseUrl = "https://stored.example/api/paas/v4",
            ApiKey = "stored-secret-key"
        });

        using var response = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            providerId = provider.Id,
            useSavedCredentials = true,
            protocol = "openai_compatible",
            baseUrl = "https://stored.example/api/paas/v4/"
        }));

        var json = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, json);
        json.Should().NotContain("stored-secret-key");
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("models").EnumerateArray().Select(x => x.GetProperty("id").GetString())
            .Should().Equal("m-a", "m-b");
        captured!.RequestUri!.ToString().Should().Be("https://stored.example/api/paas/v4/models");
        captured.Headers.Authorization!.Parameter.Should().Be("stored-secret-key");
    }

    [Fact]
    public async Task DiscoverModels_WithLocalFakeUpstreams_ShouldBlockTargetMismatchIsolateTempKeyAndAllowBoundReuse()
    {
        await using var upstreamA = await LocalFakeUpstreamServer.StartAsync("{\"data\":[{\"id\":\"model-from-a\"}]}");
        await using var upstreamB = await LocalFakeUpstreamServer.StartAsync("{\"data\":[{\"id\":\"model-from-b\"}]}");
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        var providerA = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "Upstream A",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            BaseUrl = $"{upstreamA.BaseUrl}/v1",
            AuthMode = AiModelConfig.AuthModeBearer,
            ApiKey = "SECRET-KEY-A",
            ExtraHeaders = new Dictionary<string, string> { ["X-Tenant"] = "secret-hdr" },
            ExtraQuery = new Dictionary<string, string> { ["api_token"] = "secret-q" }
        });

        // 1. 改址复用：useSavedCredentials=true 但 baseUrl 指向 upstreamB → 400 且 upstreamB 收到 0 个请求
        using (var mismatch = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = providerA.Id,
            protocol = "openai_compatible",
            authMode = "bearer",
            baseUrl = $"{upstreamB.BaseUrl}/v1"
        })))
        {
            var mismatchJson = await mismatch.Content.ReadAsStringAsync();
            mismatch.StatusCode.Should().Be(HttpStatusCode.BadRequest, mismatchJson);
            mismatchJson.Should().NotContain("SECRET-KEY-A");
            mismatchJson.Should().NotContain("secret-hdr");
            mismatchJson.Should().NotContain("secret-q");
            using var doc = JsonDocument.Parse(mismatchJson);
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH");
            upstreamB.Requests.Should().BeEmpty();
            upstreamA.Requests.Should().BeEmpty();
        }

        // 1b. 篡改 BaseUrl query 或缺少 providerId 也必须在发出上游请求前被拦截
        using (var queryTamper = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = providerA.Id,
            protocol = "openai_compatible",
            authMode = "bearer",
            baseUrl = $"{upstreamA.BaseUrl}/v1?hijack=1"
        })))
        {
            queryTamper.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await queryTamper.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH");
            upstreamA.Requests.Should().BeEmpty();
        }

        using (var missingProvider = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            protocol = "openai_compatible",
            baseUrl = $"{upstreamA.BaseUrl}/v1"
        })))
        {
            missingProvider.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await missingProvider.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_DISCOVER_PROVIDER_REQUIRED");
            upstreamA.Requests.Should().BeEmpty();
        }

        // 2a. 临时 Key 留空（无鉴权直达 upstreamB）：绝不继承 providerA 的 ApiKey / ExtraHeaders / ExtraQuery
        using (var tempNoAuth = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = false,
            providerId = providerA.Id,
            protocol = "openai_compatible",
            authMode = "none",
            baseUrl = $"{upstreamB.BaseUrl}/v1",
            apiKey = ""
        })))
        {
            var tempJson = await tempNoAuth.Content.ReadAsStringAsync();
            tempNoAuth.StatusCode.Should().Be(HttpStatusCode.OK, tempJson);
            using var doc = JsonDocument.Parse(tempJson);
            doc.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
            upstreamB.Requests.Should().ContainSingle();
            var received = upstreamB.Requests[0];
            received.Headers.Should().NotContainKey("Authorization");
            received.Headers.Should().NotContainKey("X-Tenant");
            string.Join(";", received.Headers.Select(kv => $"{kv.Key}={kv.Value}"))
                .Should().NotContain("SECRET-KEY-A").And.NotContain("secret-hdr");
            received.QueryString.Should().NotContain("api_token").And.NotContain("secret-q");
        }

        // 2b. 临时 Key 留空（默认 bearer 模式）：绝不回退读取 stored.ApiKey，直接返回 missing_api_key
        using (var tempEmptyBearer = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = false,
            providerId = providerA.Id,
            protocol = "openai_compatible",
            baseUrl = $"{upstreamB.BaseUrl}/v1",
            apiKey = ""
        })))
        {
            tempEmptyBearer.StatusCode.Should().Be(HttpStatusCode.OK);
            using var doc = JsonDocument.Parse(await tempEmptyBearer.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("ok").GetBoolean().Should().BeFalse();
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("missing_api_key");
            upstreamB.Requests.Should().HaveCount(1);
        }

        // 3. 明确复用 + 连接一致：200 且 upstreamA 收到正确凭据与扩展头/查询参数
        using (var boundReuse = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = providerA.Id,
            protocol = "openai_compatible",
            authMode = "bearer",
            baseUrl = $"{upstreamA.BaseUrl}/v1"
        })))
        {
            var reuseJson = await boundReuse.Content.ReadAsStringAsync();
            boundReuse.StatusCode.Should().Be(HttpStatusCode.OK, reuseJson);
            reuseJson.Should().NotContain("SECRET-KEY-A");
            reuseJson.Should().NotContain("secret-hdr");
            reuseJson.Should().NotContain("secret-q");
            using var doc = JsonDocument.Parse(reuseJson);
            doc.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("models").EnumerateArray().Select(x => x.GetProperty("id").GetString())
                .Should().Equal("model-from-a");
            upstreamA.Requests.Should().ContainSingle();
            var received = upstreamA.Requests[0];
            received.Headers.Should().ContainKey("Authorization")
                .WhoseValue.Should().Be("Bearer SECRET-KEY-A");
            received.Headers.Should().ContainKey("X-Tenant")
                .WhoseValue.Should().Be("secret-hdr");
            received.QueryString.Should().Contain("api_token=secret-q");
        }
    }

    [Fact]
    public async Task DiscoverModels_HeaderKeyProvider_ShouldEnforceAuthHeaderBindingBeforeReusingCredentials()
    {
        await using var upstreamA = await LocalFakeUpstreamServer.StartAsync("{\"data\":[{\"id\":\"header-model\"}]}");
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        var provider = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "Header Key Provider",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            BaseUrl = $"{upstreamA.BaseUrl}/v1",
            AuthMode = AiModelConfig.AuthModeHeaderKey,
            AuthHeaderName = "X-Custom-Key",
            ApiKey = "SECRET-HDR-KEY"
        });

        using (var wrongHeader = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = provider.Id,
            protocol = "openai_compatible",
            authMode = "header_key",
            authHeaderName = "X-Other-Key",
            baseUrl = $"{upstreamA.BaseUrl}/v1"
        })))
        {
            wrongHeader.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await wrongHeader.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH");
            upstreamA.Requests.Should().BeEmpty();
        }

        using (var matched = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = provider.Id,
            protocol = "openai_compatible",
            authMode = "header_key",
            baseUrl = $"{upstreamA.BaseUrl}/v1"
        })))
        {
            matched.StatusCode.Should().Be(HttpStatusCode.OK);
            upstreamA.Requests.Should().ContainSingle();
            upstreamA.Requests[0].Headers.Should().ContainKey("X-Custom-Key")
                .WhoseValue.Should().Be("SECRET-HDR-KEY");
        }
    }

    [Fact]
    public async Task DiscoverModels_WithRedactedStoredBaseUrl_ShouldAllowUnchangedReuseAndRestoreRealUrlForUpstream()
    {
        await using var upstreamA = await LocalFakeUpstreamServer.StartAsync("{\"data\":[{\"id\":\"model-redacted-a\"}]}");
        await using var upstreamB = await LocalFakeUpstreamServer.StartAsync("{\"data\":[{\"id\":\"model-b\"}]}");
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        var provider = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "Redacted URL Provider",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            BaseUrl = $"{upstreamA.BaseUrl}/company-internal-openai-proxy/v1?api_key=real-secret",
            AuthMode = AiModelConfig.AuthModeBearer,
            ApiKey = "SECRET-KEY-A"
        });

        // 模拟前端从 GET /api/ai/providers 读出脱敏后的 baseUrl
        using var listResp = await host.Client.GetAsync("/api/ai/providers");
        var listJson = await listResp.Content.ReadAsStringAsync();
        listResp.StatusCode.Should().Be(HttpStatusCode.OK, listJson);
        listJson.Should().NotContain("real-secret");
        using var listDoc = JsonDocument.Parse(listJson);
        var redactedBaseUrl = listDoc.RootElement.EnumerateArray()
            .First(x => x.GetProperty("id").GetString() == provider.Id)
            .GetProperty("baseUrl").GetString()!;
        redactedBaseUrl.Should().Contain("<redacted>");
        redactedBaseUrl.Should().Contain("<redacted-token>");

        // 未改址、原样回传脱敏 baseUrl + useSavedCredentials=true → 200 且上游收到真实路径与真实 api_key=real-secret
        using (var discover = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = provider.Id,
            protocol = "openai_compatible",
            authMode = "bearer",
            baseUrl = redactedBaseUrl
        })))
        {
            var discoverJson = await discover.Content.ReadAsStringAsync();
            discover.StatusCode.Should().Be(HttpStatusCode.OK, discoverJson);
            discoverJson.Should().NotContain("real-secret");
            discoverJson.Should().NotContain("SECRET-KEY-A");
            using var doc = JsonDocument.Parse(discoverJson);
            doc.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("models").EnumerateArray().Select(x => x.GetProperty("id").GetString())
                .Should().Equal("model-redacted-a");
            upstreamA.Requests.Should().ContainSingle();
            var received = upstreamA.Requests[0];
            received.Path.Should().Be("/company-internal-openai-proxy/v1/models");
            received.Path.Should().NotContain("<redacted-token>");
            received.QueryString.Should().Contain("api_key=real-secret");
            received.QueryString.Should().NotContain("<redacted>");
            received.Headers.Should().ContainKey("Authorization")
                .WhoseValue.Should().Be("Bearer SECRET-KEY-A");
        }

        // 改址到 upstreamB 或篡改脱敏 URL 的 query 仍必须 400 拦截且不发出上游请求
        using (var hijackedHost = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = provider.Id,
            protocol = "openai_compatible",
            authMode = "bearer",
            baseUrl = $"{upstreamB.BaseUrl}/<redacted-token>/v1?api_key=<redacted>"
        })))
        {
            hijackedHost.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await hijackedHost.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH");
            upstreamB.Requests.Should().BeEmpty();
        }

        using (var hijackedQuery = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = provider.Id,
            protocol = "openai_compatible",
            authMode = "bearer",
            baseUrl = $"{redactedBaseUrl}&extra=1"
        })))
        {
            hijackedQuery.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await hijackedQuery.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH");
            upstreamA.Requests.Should().HaveCount(1);
        }
    }

    [Fact]
    public async Task DiscoverModels_WithLocalFakeUpstreams_ShouldBlockRedirectAndPreventCredentialLeak()
    {
        await using var upstreamB = await LocalFakeUpstreamServer.StartAsync("{\"data\":[{\"id\":\"model-from-b\"}]}");
        await using var upstreamA = await LocalFakeUpstreamServer.StartAsync(ctx =>
        {
            if (string.Equals(ctx.Request.Path.Value, "/v1/models", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status302Found;
                ctx.Response.Headers.Location = $"{upstreamB.BaseUrl}/v1/models";
                return Task.CompletedTask;
            }

            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        var savedModel = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "redirect-header-key-model",
            Name = "Redirect Header Key Model",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            Model = "gpt-4o-mini",
            BaseUrl = $"{upstreamA.BaseUrl}/v1",
            AuthMode = AiModelConfig.AuthModeHeaderKey,
            AuthHeaderName = "X-Custom-Auth",
            ApiKey = "SECRET-REDIRECT-KEY",
            ExtraHeaders = new Dictionary<string, string> { ["X-Tenant-Token"] = "SECRET-EXTRA-HEADER" }
        });
        savedModel.ProviderId.Should().NotBeNullOrWhiteSpace();

        using var response = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = savedModel.ProviderId,
            protocol = "openai_compatible",
            authMode = "header_key",
            authHeaderName = "X-Custom-Auth",
            baseUrl = $"{upstreamA.BaseUrl}/v1"
        }));

        var json = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, json);
        json.Should().NotContain("SECRET-REDIRECT-KEY");
        json.Should().NotContain("SECRET-EXTRA-HEADER");
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("ok").GetBoolean().Should().BeFalse();
        doc.RootElement.GetProperty("errorCode").GetString().Should().Be("redirect_not_allowed");
        doc.RootElement.GetProperty("statusCode").GetInt32().Should().Be(StatusCodes.Status302Found);
        doc.RootElement.GetProperty("message").GetString().Should().Contain("请直接配置最终上游地址");
        doc.RootElement.GetProperty("models").GetArrayLength().Should().Be(0);

        upstreamA.Requests.Should().ContainSingle();
        upstreamA.Requests[0].Path.Should().Be("/v1/models");
        upstreamA.Requests[0].Headers.Should().ContainKey("X-Custom-Auth")
            .WhoseValue.Should().Be("SECRET-REDIRECT-KEY");
        upstreamA.Requests[0].Headers.Should().ContainKey("X-Tenant-Token")
            .WhoseValue.Should().Be("SECRET-EXTRA-HEADER");
        upstreamB.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DiscoverModels_WithoutAnyKey_ShouldReportMissingKeyAndNeverCallUpstream()
    {
        var called = false;
        await using var host = await AiModelEndpointTestHost.CreateAsync((_, _) =>
        {
            called = true;
            return Task.FromResult(JsonResponse("{}"));
        });

        using var response = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            protocol = "openai_compatible",
            baseUrl = "https://x.example/v1"
        }));

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("ok").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("errorCode").GetString().Should().Be("missing_api_key");
        called.Should().BeFalse();
    }

    [Fact]
    public async Task CatalogKeyValidationAndCascadeDelete_ShouldFollowProviderFirstContract()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        using var catalogResp = await host.Client.GetAsync("/api/ai/catalog");
        catalogResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var catalogDoc = JsonDocument.Parse(await catalogResp.Content.ReadAsStringAsync());
        catalogDoc.RootElement.GetProperty("presets").GetArrayLength().Should().BeGreaterOrEqualTo(10);
        catalogDoc.RootElement.GetProperty("customProtocols").GetArrayLength().Should().Be(4);

        using var badKeyResp = await host.Client.PostAsync("/api/ai/providers", Json(new
        {
            presetId = "deepseek",
            apiKey = "DEEPSEEK_API_KEY=sk-oops"
        }));
        badKeyResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var createResp = await host.Client.PostAsync("/api/ai/providers", Json(new
        {
            presetId = "deepseek",
            apiKey = "sk-deepseek-real"
        }));
        createResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var providerId = createdDoc.RootElement.GetProperty("id").GetString()!;
        createdDoc.RootElement.GetProperty("presetId").GetString().Should().Be("deepseek");
        createdDoc.RootElement.GetProperty("baseUrl").GetString().Should().Be("https://api.deepseek.com");

        await host.Client.PostAsync($"/api/ai/providers/{providerId}/models/batch", Json(new
        {
            models = new[] { new { model = "deepseek-chat" } }
        }));

        using var cascadeDelete = await host.Client.DeleteAsync($"/api/ai/providers/{providerId}?cascade=true");
        cascadeDelete.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetProviderById(providerId).Should().BeNull();
        host.AiConfigStore.GetAll().Should().NotContain(m => m.ProviderId == providerId);
    }

    [Fact]
    public async Task DiscoverModels_WhenReusingSavedCredentials_ShouldIgnoreRequestPresetIdAndExtraHeaders()
    {
        HttpRequestMessage? captured = null;
        await using var host = await AiModelEndpointTestHost.CreateAsync((req, _) =>
        {
            captured = req;
            return Task.FromResult(JsonResponse("{\"data\":[{\"id\":\"gpt-4o\"}]}"));
        });
        var provider = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "Default OpenAI",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            BaseUrl = null,
            ApiKey = "sk-openai-real"
        });

        using var response = await host.Client.PostAsync("/api/ai/providers/discover", Json(new
        {
            useSavedCredentials = true,
            providerId = provider.Id,
            presetId = "deepseek",
            baseUrl = "",
            extraHeaders = new Dictionary<string, string> { ["X-Injected"] = "evil" }
        }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        captured!.RequestUri!.Host.Should().Be("api.openai.com");
        captured.Headers.Contains("X-Injected").Should().BeFalse();
    }

    [Fact]
    public async Task ProviderEndpoints_ForNonAdmin_ShouldBeForbidden()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync(userRole: "Operator");

        using var list = await host.Client.GetAsync("/api/ai/providers");
        using var discover = await host.Client.PostAsync("/api/ai/providers/discover", Json(new { protocol = "openai_compatible" }));

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        discover.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PartialPutProviderAndModel_ShouldNotWipeOmittedFieldsOrForceEnable()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        var provider = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "LAN Provider",
            Provider = "Anthropic",
            Protocol = AiModelConfig.ProtocolAnthropic,
            BaseUrl = "http://10.73.133.147:8000",
            ApiKey = "provider-secret"
        });
        var model = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "lan-disabled-model",
            Name = "LAN Model",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            Model = "qwen2.5-7b",
            BaseUrl = "http://10.73.133.147:8001/v1",
            ApiKey = "model-secret",
            Remark = "keep-remark",
            IsEnabled = false,
            Priority = 20
        });

        using var providerPut = await host.Client.PutAsync($"/api/ai/providers/{provider.Id}", Json(new
        {
            name = "LAN Provider Renamed"
        }));
        providerPut.StatusCode.Should().Be(HttpStatusCode.OK);
        var updatedProvider = host.AiConfigStore.GetProviderById(provider.Id)!;
        updatedProvider.Name.Should().Be("LAN Provider Renamed");
        updatedProvider.Provider.Should().Be("Anthropic");
        updatedProvider.Protocol.Should().Be(AiModelConfig.ProtocolAnthropic);
        updatedProvider.BaseUrl.Should().Be("http://10.73.133.147:8000");
        updatedProvider.ApiKey.Should().Be("provider-secret");

        using var modelPut = await host.Client.PutAsync($"/api/ai/models/{model.Id}", Json(new
        {
            priority = 3
        }));
        modelPut.StatusCode.Should().Be(HttpStatusCode.OK);
        var updatedModel = host.AiConfigStore.GetById(model.Id)!;
        updatedModel.Priority.Should().Be(3);
        updatedModel.Name.Should().Be("LAN Model");
        updatedModel.Model.Should().Be("qwen2.5-7b");
        updatedModel.BaseUrl.Should().Be("http://10.73.133.147:8001/v1");
        updatedModel.ApiKey.Should().Be("model-secret");
        updatedModel.Remark.Should().Be("keep-remark");
        updatedModel.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Wave1_ProviderEndpoints_ShouldRejectInvalidOrMetadataUrls_PreserveAuthMode_AndSanitizeSseNaN()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        // 1. 拒绝非 http/https 与云元数据地址
        foreach (var badUrl in new[] { "file:///etc/passwd", "javascript:alert(1)", "not-a-url", "http://169.254.169.254/latest/meta-data" })
        {
            using var bad = await host.Client.PostAsync("/api/ai/providers", Json(new
            {
                name = "Bad URL",
                apiFormat = "openai_chat",
                baseUrl = badUrl
            }));
            bad.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"url={badUrl}");
        }

        // 2. 携带 apiFormat 时保留显式 authMode 与 authHeaderName
        using var created = await host.Client.PostAsync("/api/ai/providers", Json(new
        {
            name = "Fab HeaderKey",
            apiFormat = "openai_responses",
            baseUrl = "http://10.10.10.10:8000/v1",
            authMode = "header_key",
            authHeaderName = "X-Fab-Key",
            apiKey = "fab-secret-123"
        }));
        var createdJson = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.OK, createdJson);
        using (var doc = JsonDocument.Parse(createdJson))
        {
            doc.RootElement.GetProperty("authMode").GetString().Should().Be("header_key");
            doc.RootElement.GetProperty("authHeaderName").GetString().Should().Be("X-Fab-Key");
        }

        // 3. VisionAgentV2Endpoints.SseJsonOptions 必须把 double.NaN/Infinity 序列化为合法 JSON 字符串（浏览器 JSON.parse 兼容）
        var sseField = typeof(ClearVision.Product.Desktop.Endpoints.VisionAgentV2Endpoints)
            .GetField("SseJsonOptions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        sseField.Should().NotBeNull();
        var sseOptions = (JsonSerializerOptions)sseField!.GetValue(null)!;
        var serialized = JsonSerializer.Serialize(new { a = double.NaN, b = double.PositiveInfinity, c = float.NegativeInfinity, d = 0.91 }, sseOptions);
        serialized.Should().Contain("\"a\":\"NaN\"").And.Contain("\"b\":\"Infinity\"").And.Contain("\"c\":\"-Infinity\"");
        using var strictDoc = JsonDocument.Parse(serialized);
        strictDoc.RootElement.GetProperty("a").GetString().Should().Be("NaN");
        strictDoc.RootElement.GetProperty("d").GetDouble().Should().BeApproximately(0.91, 1e-6);
    }
}
