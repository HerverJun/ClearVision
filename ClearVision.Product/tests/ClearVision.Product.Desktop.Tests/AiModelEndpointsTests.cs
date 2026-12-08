using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.AI.Tools;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.AI.Tools;
using FluentAssertions;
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

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]

public class AiModelEndpointsTests
{
    [Fact]
    public async Task GetAiModels_ShouldReturnReasoningAndSupportMetadata()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "gpt5",
            Name = "GPT 5.4",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.4",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.On,
                Effort = AiReasoningEfforts.High
            }
        });

        using var response = await host.Client.GetAsync("/api/ai/models");

        var responseJson = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, responseJson);
        responseJson.Should().NotContain("default-key");
        using var document = JsonDocument.Parse(responseJson);
        var models = document.RootElement;
        models.ValueKind.Should().Be(JsonValueKind.Array);
        var defaultModel = models.EnumerateArray().First(x => x.GetProperty("id").GetString() == "model_default");
        defaultModel.TryGetProperty("apiKey", out _).Should().BeFalse();
        defaultModel.GetProperty("hasApiKey").GetBoolean().Should().BeTrue();
        var gpt5 = models.EnumerateArray().First(x => x.GetProperty("id").GetString() == "gpt5");
        gpt5.GetProperty("reasoning").GetProperty("mode").GetString().Should().Be("on");
        gpt5.GetProperty("reasoning").GetProperty("effort").GetString().Should().Be("high");
        gpt5.GetProperty("wireApi").GetString().Should().Be("chat_completions");
        gpt5.GetProperty("reasoningSupport").GetProperty("familyId").GetString().Should().Be("openai_gpt5");
        gpt5.GetProperty("reasoningSupport").GetProperty("supportsExplicitMode").GetBoolean().Should().BeTrue();
        gpt5.GetProperty("reasoningSupport").GetProperty("supportsEffort").GetBoolean().Should().BeTrue();
        gpt5.GetProperty("reasoningSupport").GetProperty("allowedModes").EnumerateArray().Select(x => x.GetString())
            .Should().BeEquivalentTo(["auto", "on"]);
        gpt5.GetProperty("reasoningSupport").GetProperty("allowedEfforts").EnumerateArray().Select(x => x.GetString())
            .Should().BeEquivalentTo(["low", "medium", "high", "xhigh"]);
    }

    [Fact]
    public async Task GetAiModels_ForOperator_ShouldReturnSafeModelDtoWithoutAuthMaterial()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync(userRole: "Operator");
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "secret-model",
            Name = "Secret Model",
            DisplayName = "Secret Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o",
            BaseUrl = "https://internal-gateway.example/v1",
            AuthHeaderName = "Authorization",
            ExtraHeaders = new Dictionary<string, string> { ["authorization"] = "Bearer secret-token" },
            ExtraQuery = new Dictionary<string, string> { ["token"] = "query-secret" },
            ExtraBody = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                """{"token":"body-secret","safe":"value"}""")
        });

        using var response = await host.Client.GetAsync("/api/ai/models");

        var responseJson = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, responseJson);
        responseJson.Should().NotContain("secret-token");
        responseJson.Should().NotContain("query-secret");
        responseJson.Should().NotContain("body-secret");
        using var document = JsonDocument.Parse(responseJson);
        var model = document.RootElement.EnumerateArray().First(x => x.GetProperty("id").GetString() == "secret-model");
        model.GetProperty("displayName").GetString().Should().Be("Secret Model");
        model.TryGetProperty("baseUrl", out _).Should().BeFalse();
        model.TryGetProperty("authHeaderName", out _).Should().BeFalse();
        model.TryGetProperty("extraHeaders", out _).Should().BeFalse();
        model.TryGetProperty("extraQuery", out _).Should().BeFalse();
        model.TryGetProperty("extraBody", out _).Should().BeFalse();
    }

    [Fact]
    public async Task GetAiModels_ForAdmin_ShouldMaskSensitiveExtraFields()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "admin-secret-model",
            Name = "Admin Secret Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o",
            BaseUrl = "https://internal-gateway.example/v1?token=url-secret",
            AuthHeaderName = "Authorization",
            ExtraHeaders = new Dictionary<string, string> { ["authorization"] = "Bearer header-secret", ["x-api-key"] = "api-secret" },
            ExtraQuery = new Dictionary<string, string> { ["token"] = "query-secret" },
            ExtraBody = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                """{"token":"body-secret","safe":"value"}""")
        });

        using var response = await host.Client.GetAsync("/api/ai/models");

        var responseJson = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, responseJson);
        responseJson.Should().NotContain("url-secret");
        responseJson.Should().NotContain("header-secret");
        responseJson.Should().NotContain("api-secret");
        responseJson.Should().NotContain("query-secret");
        responseJson.Should().NotContain("body-secret");
        using var document = JsonDocument.Parse(responseJson);
        var model = document.RootElement.EnumerateArray().First(x => x.GetProperty("id").GetString() == "admin-secret-model");
        model.GetProperty("baseUrl").GetString().Should().Contain("<redacted>");
        model.GetProperty("extraHeaders").GetProperty("authorization").GetString().Should().Be("<redacted>");
        model.GetProperty("extraHeaders").GetProperty("x-api-key").GetString().Should().Be("<redacted>");
        model.GetProperty("extraQuery").GetProperty("token").GetString().Should().Be("<redacted>");
        model.GetProperty("extraBody").GetProperty("token").GetString().Should().Be("<redacted>");
    }

    [Fact]
    public async Task UpdateAiModel_ShouldRejectTurningOffLockedReasonerModel()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "deepseek-reasoner",
            Name = "DeepSeek Reasoner",
            Provider = "OpenAI Compatible",
            Model = "deepseek-reasoner"
        });

        var payload = JsonSerializer.Serialize(new
        {
            name = "DeepSeek Reasoner",
            provider = "OpenAI Compatible",
            model = "deepseek-reasoner",
            baseUrl = "https://api.deepseek.com",
            apiKey = "test-key",
            timeoutMs = 120000,
            reasoning = new
            {
                mode = "off",
                effort = "medium"
            }
        });

        using var response = await host.Client.PutAsync(
            "/api/ai/models/deepseek-reasoner",
            new StringContent(payload, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain("不支持关闭 reasoning / thinking");

        using var modelsResponse = await host.Client.GetAsync("/api/ai/models");
        modelsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await modelsResponse.Content.ReadAsStringAsync());
        var model = document.RootElement.EnumerateArray().First(x => x.GetProperty("id").GetString() == "deepseek-reasoner");
        model.GetProperty("reasoning").GetProperty("mode").GetString().Should().Be("auto");
        model.GetProperty("hasApiKey").GetBoolean().Should().BeFalse();
        host.AiConfigStore.GetById("deepseek-reasoner")!.ApiKey.Should().BeEmpty();
    }

    [Fact]
    public async Task TestAiModel_ShouldMentionJsonWhenUsingOpenAiJsonObjectMode()
    {
        string? capturedRequestJson = null;
        await using var host = await AiModelEndpointTestHost.CreateAsync(async (request, cancellationToken) =>
        {
            capturedRequestJson = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                {
                  "choices": [
                    {
                      "message": {
                        "content": "{\"ok\":true}"
                      }
                    }
                  ]
                }
                """, Encoding.UTF8, "application/json")
            };
        });
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "deepseek-chat",
            Name = "DeepSeek Chat",
            Provider = "OpenAI Compatible",
            Model = "deepseek-chat",
            BaseUrl = "https://api.deepseek.com",
            ApiKey = "test-key"
        });

        using var response = await host.Client.PostAsync(
            "/api/ai/models/deepseek-chat/test",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var responseDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        responseDocument.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        capturedRequestJson.Should().NotBeNullOrWhiteSpace();
        using var requestDocument = JsonDocument.Parse(capturedRequestJson!);
        requestDocument.RootElement.GetProperty("response_format").GetProperty("type").GetString()
            .Should().Be("json_object");
        var promptText = string.Join(
            "\n",
            requestDocument.RootElement.GetProperty("messages").EnumerateArray()
                .Select(message => message.GetProperty("content").GetString()));
        promptText.ToLowerInvariant().Should().Contain("json");
    }

    [Fact]
    public async Task TestAiModel_ShouldRejectUnexpectedHealthCheckContent()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                {
                  "choices": [
                    {
                      "message": {
                        "content": "OK"
                      }
                    }
                  ]
                }
                """, Encoding.UTF8, "application/json")
            }));
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "deepseek-chat",
            Name = "DeepSeek Chat",
            Provider = "OpenAI Compatible",
            Model = "deepseek-chat",
            BaseUrl = "https://api.deepseek.com",
            ApiKey = "test-key"
        });

        using var response = await host.Client.PostAsync(
            "/api/ai/models/deepseek-chat/test",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var responseDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        responseDocument.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        responseDocument.RootElement.GetProperty("message").GetString()
            .Should().Contain("不是预期的 JSON health-check 响应");
    }

    [Fact]
    public async Task CreateAiModel_ShouldPersistSecretAndNeverReturnApiKey()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        var payload = JsonSerializer.Serialize(new
        {
            name = "Created Model",
            provider = "OpenAI Compatible",
            model = "gpt-4o-mini",
            baseUrl = "https://api.openai.com/v1",
            wireApi = "responses",
            apiKey = "created-secret-key",
            timeoutMs = 90000
        });

        using var response = await host.Client.PostAsync(
            "/api/ai/models",
            new StringContent(payload, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var responseJson = await response.Content.ReadAsStringAsync();
        responseJson.Should().NotContain("created-secret-key");
        using var createDocument = JsonDocument.Parse(responseJson);
        var createdId = createDocument.RootElement.TryGetProperty("id", out var idProperty)
            ? idProperty.GetString()
            : createDocument.RootElement.GetProperty("Id").GetString();
        createdId.Should().NotBeNullOrWhiteSpace();
        host.AiConfigStore.GetById(createdId!)!.ApiKey.Should().Be("created-secret-key");

        using var modelsResponse = await host.Client.GetAsync("/api/ai/models");
        var modelsJson = await modelsResponse.Content.ReadAsStringAsync();
        modelsJson.Should().NotContain("created-secret-key");
        using var modelsDocument = JsonDocument.Parse(modelsJson);
        var createdModel = modelsDocument.RootElement.EnumerateArray().First(x => x.GetProperty("id").GetString() == createdId);
        createdModel.TryGetProperty("apiKey", out _).Should().BeFalse();
        createdModel.GetProperty("hasApiKey").GetBoolean().Should().BeTrue();
        createdModel.GetProperty("wireApi").GetString().Should().Be("responses");

        var reloaded = host.CreateReloadedStore();
        reloaded.GetById(createdId!)!.ApiKey.Should().Be("created-secret-key");
        reloaded.GetById(createdId!)!.WireApi.Should().Be("responses");
    }

    [Fact]
    public async Task CreateAiModel_SecretPersistenceFailure_ShouldReturnStructured503WithoutActivatingCandidate()
    {
        const string secret = "create-endpoint-secret-never-leak";
        var fault = new EndpointPersistenceFaultInjector();
        await using var host = await AiModelEndpointTestHost.CreateAsync(persistenceFaultInjector: fault);
        fault.FailingStage = AiPersistenceStage.ModelSecretCandidateWrite;
        fault.SensitiveFailureMessage = $"secret write failed: {secret}";

        using var response = await host.Client.PostAsync(
            "/api/ai/models",
            JsonContent(new
            {
                name = "Failed Candidate",
                provider = "OpenAI Compatible",
                model = "gpt-4o-mini",
                baseUrl = "https://api.openai.com/v1",
                apiKey = secret
            }));

        var responseJson = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, responseJson);
        responseJson.Should().NotContain(secret);
        using var document = JsonDocument.Parse(responseJson);
        var root = document.RootElement;
        root.GetProperty("errorCode").GetString().Should().Be("AI_MODEL_SECRET_PERSISTENCE_FAILED");
        root.GetProperty("retryable").GetBoolean().Should().BeTrue();
        root.GetProperty("stage").GetString().Should().Be("candidate_secrets");
        root.GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        host.AiConfigStore.GetAll().Should().NotContain(model => model.Name == "Failed Candidate");
        host.CreateReloadedStore().GetAll().Should().NotContain(model => model.Name == "Failed Candidate");
    }

    [Fact]
    public async Task ActivateAndDefaultModel_PersistenceFailure_ShouldReturnStructured503AndKeepOldGeneration()
    {
        const string sensitiveFault = "activation-default-secret-never-leak";
        var fault = new EndpointPersistenceFaultInjector();
        await using var host = await AiModelEndpointTestHost.CreateAsync(persistenceFaultInjector: fault);
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "old-planner",
            Name = "Old Planner",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            RoleBindings = [AiModelConfig.RolePlanner]
        });
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "candidate-planner",
            Name = "Candidate Planner",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            RoleBindings = [AiModelConfig.RoleGeneration]
        });
        var activeBefore = host.AiConfigStore.GetAll().Single(model => model.IsActive).Id;
        fault.FailingStage = AiPersistenceStage.ModelDocumentPrepared;
        fault.SensitiveFailureMessage = sensitiveFault;

        using var activate = await host.Client.PostAsync(
            "/api/ai/models/candidate-planner/activate",
            JsonContent(new { }));
        using var makeDefault = await host.Client.PostAsync(
            "/api/ai/models/candidate-planner/default-planner",
            JsonContent(new { }));

        foreach (var response in new[] { activate, makeDefault })
        {
            var responseJson = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, responseJson);
            responseJson.Should().NotContain(sensitiveFault);
            using var document = JsonDocument.Parse(responseJson);
            document.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_MODEL_CANDIDATE_PERSISTENCE_FAILED");
            document.RootElement.GetProperty("retryable").GetBoolean().Should().BeTrue();
            document.RootElement.GetProperty("stage").GetString().Should().Be("candidate_document");
            document.RootElement.GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        }

        var inMemory = host.AiConfigStore.GetAll();
        inMemory.Single(model => model.IsActive).Id.Should().Be(activeBefore);
        inMemory.Single(model => model.Id == "old-planner").RoleBindings.Should().Contain(AiModelConfig.RolePlanner);
        inMemory.Single(model => model.Id == "candidate-planner").RoleBindings.Should().NotContain(AiModelConfig.RolePlanner);
        var reloaded = host.CreateReloadedStore().GetAll();
        reloaded.Single(model => model.IsActive).Id.Should().Be(activeBefore);
        reloaded.Single(model => model.Id == "old-planner").RoleBindings.Should().Contain(AiModelConfig.RolePlanner);
        reloaded.Single(model => model.Id == "candidate-planner").RoleBindings.Should().NotContain(AiModelConfig.RolePlanner);
    }

    [Fact]
    public async Task TestAiModel_StatusPersistenceFailure_ShouldReturnStructured503AndKeepUntestedState()
    {
        const string apiKey = "test-status-secret-never-leak";
        var fault = new EndpointPersistenceFaultInjector();
        await using var host = await AiModelEndpointTestHost.CreateAsync(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"}}]}",
                    Encoding.UTF8,
                    "application/json")
            }),
            persistenceFaultInjector: fault);
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "test-status-candidate",
            Name = "Test Status Candidate",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = apiKey
        });
        fault.FailingStage = AiPersistenceStage.ModelCommitStarted;
        fault.SensitiveFailureMessage = $"test status commit failed: {apiKey}";

        using var response = await host.Client.PostAsync(
            "/api/ai/models/test-status-candidate/test",
            JsonContent(new { }));

        var responseJson = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, responseJson);
        responseJson.Should().NotContain(apiKey);
        using var document = JsonDocument.Parse(responseJson);
        document.RootElement.GetProperty("errorCode").GetString().Should().Be("AI_MODEL_COMMIT_FAILED");
        document.RootElement.GetProperty("retryable").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("stage").GetString().Should().Be("commit");
        document.RootElement.GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        var inMemory = host.AiConfigStore.GetById("test-status-candidate")!;
        inMemory.LastTestStatus.Should().Be("untested");
        inMemory.LastTestAt.Should().BeNull();
        inMemory.LastTestLatencyMs.Should().BeNull();
        var reloaded = host.CreateReloadedStore().GetById("test-status-candidate")!;
        reloaded.LastTestStatus.Should().Be("untested");
        reloaded.LastTestAt.Should().BeNull();
        reloaded.LastTestLatencyMs.Should().BeNull();
    }

    [Fact]
    public async Task UpdateAiModel_ShouldKeepReplaceClearKeyAndRoutePlannerShadowRoles()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        var originalKey = "old" + "-endpoint-key";
        var replacementKey = "new" + "-endpoint-key";
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "route-model",
            Name = "Route Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = originalKey,
            RoleBindings = new List<string> { AiModelConfig.RoleGeneration },
            IsEnabled = true,
            Priority = 20
        });

        using var keepResponse = await host.Client.PutAsync(
            "/api/ai/models/route-model",
            JsonContent(new
            {
                name = "Route Model",
                provider = "OpenAI Compatible",
                model = "gpt-4o-mini",
                baseUrl = "https://api.openai.com/v1",
                apiKey = "",
                apiKeyOperation = "keep",
                roleBindings = new[] { "planner" },
                isEnabled = true,
                priority = 10
            }));
        keepResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetById("route-model")!.ApiKey.Should().Be(originalKey);

        using var replaceResponse = await host.Client.PutAsync(
            "/api/ai/models/route-model",
            JsonContent(new
            {
                name = "Route Model",
                provider = "OpenAI Compatible",
                model = "gpt-4o-mini",
                baseUrl = "https://api.openai.com/v1",
                apiKey = replacementKey,
                apiKeyOperation = "replace",
                roleBindings = new[] { "planner", "vision-agent-shadow-eval" },
                isEnabled = true,
                priority = 5
            }));
        replaceResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetById("route-model")!.ApiKey.Should().Be(replacementKey);

        using var plannerResponse = await host.Client.PostAsync("/api/ai/models/route-model/default-planner", JsonContent(new { }));
        plannerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetById("route-model")!.RoleBindings.Should().Contain(AiModelConfig.RolePlanner);

        using var shadowResponse = await host.Client.PostAsync("/api/ai/models/route-model/default-shadow-eval", JsonContent(new { }));
        shadowResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetById("route-model")!.RoleBindings.Should().Contain(AiModelConfig.RoleShadowEval);

        using var clearResponse = await host.Client.PutAsync(
            "/api/ai/models/route-model",
            JsonContent(new
            {
                name = "Route Model",
                provider = "OpenAI Compatible",
                model = "gpt-4o-mini",
                baseUrl = "https://api.openai.com/v1",
                apiKey = "",
                apiKeyOperation = "clear",
                roleBindings = new[] { "planner", "vision-agent-shadow-eval" },
                isEnabled = true,
                priority = 5
            }));
        clearResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        host.AiConfigStore.GetById("route-model")!.ApiKey.Should().BeEmpty();

        using var modelsResponse = await host.Client.GetAsync("/api/ai/models");
        var modelsJson = await modelsResponse.Content.ReadAsStringAsync();
        modelsJson.Should().NotContain(originalKey);
        modelsJson.Should().NotContain(replacementKey);
        using var modelsDocument = JsonDocument.Parse(modelsJson);
        var model = modelsDocument.RootElement.EnumerateArray().First(x => x.GetProperty("id").GetString() == "route-model");
        model.TryGetProperty("apiKey", out _).Should().BeFalse();
        model.GetProperty("hasApiKey").GetBoolean().Should().BeFalse();
        model.GetProperty("apiKeyMasked").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task TestAiModel_ShouldClassifyMissingKeyInvalidBaseUrlAuthAndTimeout()
    {
        await using var missingHost = await AiModelEndpointTestHost.CreateAsync();
        missingHost.AiConfigStore.Add(new AiModelConfig
        {
            Id = "missing-key",
            Name = "Missing Key",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = ""
        });
        using var missingResponse = await missingHost.Client.PostAsync("/api/ai/models/missing-key/test", JsonContent(new { }));
        var missingJson = await missingResponse.Content.ReadAsStringAsync();
        using (var missingDocument = JsonDocument.Parse(missingJson))
        {
            missingDocument.RootElement.GetProperty("connectionOk").GetBoolean().Should().BeFalse();
            missingDocument.RootElement.GetProperty("errorCode").GetString().Should().Be("missing_api_key");
            missingJson.Should().NotContain("api.openai.com/v1");
        }

        await using var invalidHost = await AiModelEndpointTestHost.CreateAsync();
        invalidHost.AiConfigStore.Add(new AiModelConfig
        {
            Id = "invalid-base",
            Name = "Invalid Base",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            BaseUrl = "not a url",
            ApiKey = "key"
        });
        using var invalidResponse = await invalidHost.Client.PostAsync("/api/ai/models/invalid-base/test", JsonContent(new { }));
        using (var invalidDocument = JsonDocument.Parse(await invalidResponse.Content.ReadAsStringAsync()))
        {
            invalidDocument.RootElement.GetProperty("errorCode").GetString().Should().Be("base_url_error");
        }

        await using var authHost = await AiModelEndpointTestHost.CreateAsync((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{\"error\":\"denied\"}", Encoding.UTF8, "application/json")
            }));
        authHost.AiConfigStore.Add(new AiModelConfig
        {
            Id = "auth-fail",
            Name = "Auth Fail",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "key"
        });
        using var authResponse = await authHost.Client.PostAsync("/api/ai/models/auth-fail/test", JsonContent(new { }));
        using (var authDocument = JsonDocument.Parse(await authResponse.Content.ReadAsStringAsync()))
        {
            authDocument.RootElement.GetProperty("errorCode").GetString().Should().Be("auth_failed");
            authDocument.RootElement.GetProperty("sanitizedMessage").GetString().Should().NotContain("key");
        }

        await using var timeoutHost = await AiModelEndpointTestHost.CreateAsync(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        timeoutHost.AiConfigStore.Add(new AiModelConfig
        {
            Id = "timeout-model",
            Name = "Timeout Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "key",
            TimeoutMs = 1000
        });
        using var timeoutResponse = await timeoutHost.Client.PostAsync("/api/ai/models/timeout-model/test", JsonContent(new { }));
        using (var timeoutDocument = JsonDocument.Parse(await timeoutResponse.Content.ReadAsStringAsync()))
        {
            timeoutDocument.RootElement.GetProperty("errorCode").GetString().Should().Be("timeout");
        }
    }

    [Fact]
    public async Task TestAiModel_WhenBaseUrlIsEmpty_ShouldReturnBaseUrlErrorWithoutOutboundRequest()
    {
        var outboundCallCount = 0;
        await using var host = await AiModelEndpointTestHost.CreateAsync((_, _) =>
        {
            Interlocked.Increment(ref outboundCallCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "empty-base-url",
            Name = "Empty BaseUrl",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            AuthMode = AiModelConfig.AuthModeBearer,
            Model = "qwen2.5-7b",
            BaseUrl = null,
            ApiKey = "intranet-secret-key"
        });

        using var response = await host.Client.PostAsync("/api/ai/models/empty-base-url/test", JsonContent(new { }));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("connectionOk").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("errorCode").GetString().Should().Be("base_url_error");
        document.RootElement.GetProperty("latencyMs").GetInt64().Should().Be(0);
        outboundCallCount.Should().Be(0);
    }

    [Fact]
    public async Task PutAiModel_WithoutBaseUrl_ShouldPreserveSavedProviderBaseUrl()
    {
        const string lanBaseUrl = "http://10.73.133.147:8000/v1";
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        var created = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "lan-model",
            Name = "LAN Model",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            AuthMode = AiModelConfig.AuthModeNone,
            Model = "qwen2.5-7b",
            BaseUrl = lanBaseUrl,
            ApiKey = string.Empty,
            TimeoutMs = 60000
        });

        using var updateResponse = await host.Client.PutAsync(
            $"/api/ai/models/{created.Id}",
            JsonContent(new
            {
                name = "LAN Model",
                provider = "OpenAI Compatible",
                model = "qwen2.5-7b",
                timeoutMs = 90000
            }));
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var reloaded = host.AiConfigStore.GetById(created.Id);
        reloaded.Should().NotBeNull();
        reloaded!.BaseUrl.Should().Be(lanBaseUrl);
        reloaded.TimeoutMs.Should().Be(90000);
        host.AiConfigStore.GetProviderById(reloaded.ProviderId!)!.BaseUrl.Should().Be(lanBaseUrl);
    }

    [Fact]
    public async Task PostOrPutAiModel_WithProviderIdAndConflictingBaseUrl_ShouldReturnBadRequest()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        var provider = host.AiConfigStore.AddProvider(new AiProviderConfig
        {
            Name = "LAN Provider",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            AuthMode = AiModelConfig.AuthModeNone,
            BaseUrl = "http://10.73.133.147:8000/v1",
            ApiKey = string.Empty
        });

        using var postConflict = await host.Client.PostAsync(
            "/api/ai/models",
            JsonContent(new
            {
                name = "Conflict Create",
                provider = "OpenAI Compatible",
                providerId = provider.Id,
                model = "qwen2.5-7b",
                baseUrl = "http://10.0.0.2:8000/v1"
            }));
        postConflict.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var bound = host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "bound-endpoint-model",
            Name = "Bound",
            Provider = "OpenAI Compatible",
            ProviderId = provider.Id,
            Model = "qwen2.5-7b"
        });

        using var putConflict = await host.Client.PutAsync(
            $"/api/ai/models/{bound.Id}",
            JsonContent(new
            {
                name = "Bound",
                provider = "OpenAI Compatible",
                providerId = provider.Id,
                model = "qwen2.5-7b",
                baseUrl = "http://10.0.0.2:8000/v1"
            }));
        putConflict.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PreviewReasoningSupport_ShouldReturnServerResolvedAllowedModesAndEfforts()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();
        var payload = JsonSerializer.Serialize(new
        {
            provider = "OpenAI Compatible",
            model = "gpt-5.1-mini",
            baseUrl = "https://api.openai.com/v1",
            protocol = (string?)null
        });

        using var response = await host.Client.PostAsync(
            "/api/ai/reasoning-support",
            new StringContent(payload, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("familyId").GetString().Should().Be("openai_gpt5");
        document.RootElement.GetProperty("allowedModes").EnumerateArray().Select(x => x.GetString())
            .Should().BeEquivalentTo(["auto", "off", "on"]);
        document.RootElement.GetProperty("allowedEfforts").EnumerateArray().Select(x => x.GetString())
            .Should().BeEquivalentTo(["low", "medium", "high"]);
    }

    [Fact]
    public async Task RuntimePreviewPilotEndpoints_ShouldManageConfigCatalogAndReadinessWithoutLeakingSecrets()
    {
        var appConfig = new AppConfig
        {
            Cameras =
            [
                new CameraBindingConfig
                {
                    Id = "cam-a",
                    DisplayName = "Line Camera",
                    IpAddress = string.Empty
                }
            ],
            Runtime = new RuntimeConfig
            {
                RuntimePreviewPilot = new RuntimePreviewPilotConfig
                {
                    Enabled = true,
                    AllowedCameraBindingIds = ["cam-a"],
                    AllowedTemplateIds = ["template-a"]
                }
            }
        };
        appConfig.Normalize();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);
        host.AiConfigStore.Add(new AiModelConfig
        {
            Id = "model-a",
            Name = "Shadow Model",
            Provider = "OpenAI Compatible",
            BaseUrl = "https://example.invalid/v1",
            ApiKey = "runtime-preview-secret"
        });

        using var getConfigResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/config");
        getConfigResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var invalidPutResponse = await host.Client.PutAsync(
            "/api/settings/runtime-preview-pilot/config",
            JsonContent(new
            {
                expectedRevision = appConfig.Revision,
                enabled = true,
                mode = "metadata_only",
                allowedCameraBindingIds = new[] { "redacted-ip-token" },
                denyExternalPath = true,
                denyImageBytes = true
            }));
        invalidPutResponse.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        using var validPutResponse = await host.Client.PutAsync(
            "/api/settings/runtime-preview-pilot/config",
            JsonContent(new
            {
                expectedRevision = appConfig.Revision,
                enabled = true,
                mode = "metadata_only",
                allowedCameraBindingIds = new[] { "cam-a" },
                allowedTemplateIds = new[] { "template-a" },
                fallbackToOffline = true,
                denyExternalPath = true,
                denyImageBytes = true
            }));
        validPutResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var catalogResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/catalog");
        catalogResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var catalogJson = await catalogResponse.Content.ReadAsStringAsync();
        catalogJson.Should().Contain("cam-a");
        catalogJson.Should().Contain("model-a");
        catalogJson.Should().Contain("<redacted>");
        catalogJson.Should().NotContain("runtime-preview-secret");
        catalogJson.Should().NotContain("redacted-ip-token");
        catalogJson.Should().NotContain("example.invalid/v1");

        using var readyResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/readiness",
            JsonContent(new
            {
                config = new
                {
                    enabled = true,
                    mode = "metadata_only",
                    allowedCameraBindingIds = new[] { "cam-a" },
                    allowedTemplateIds = new[] { "template-a" },
                    fallbackToOffline = true,
                    denyExternalPath = true,
                    denyImageBytes = true
                },
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new
                {
                    flow = RuntimePreviewFlow("cam-a", templateId: "template-a")
                }
            }));
        readyResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var readyDocument = JsonDocument.Parse(await readyResponse.Content.ReadAsStringAsync()))
        {
            var readiness = readyDocument.RootElement.GetProperty("readiness");
            readiness.GetProperty("status").GetString().Should().Be("ready");
            readiness.GetProperty("canRunMetadataPilot").GetBoolean().Should().BeTrue();
            readiness.GetProperty("workflowDraftAllowed").GetBoolean().Should().BeTrue();
        }

        using var deniedResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/readiness",
            JsonContent(new
            {
                config = new
                {
                    enabled = true,
                    mode = "metadata_only",
                    allowedCameraBindingIds = new[] { "cam-a" },
                    fallbackToOffline = true,
                    denyExternalPath = true,
                    denyImageBytes = true
                },
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new
                {
                    flow = RuntimePreviewFlow("cam-a", templatePath: "external:/blocked-template")
                }
            }));
        deniedResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var deniedJson = await deniedResponse.Content.ReadAsStringAsync();
        deniedJson.Should().NotContain("secret");
        deniedJson.Should().NotContain(".png");
        using (var deniedDocument = JsonDocument.Parse(deniedJson))
        {
            var readiness = deniedDocument.RootElement.GetProperty("readiness");
            readiness.GetProperty("status").GetString().Should().Be("denied");
            readiness.GetProperty("canRunMetadataPilot").GetBoolean().Should().BeFalse();
            readiness.GetProperty("fallback").GetProperty("used").GetBoolean().Should().BeFalse();
        }
    }

    [Fact]
    public async Task RuntimePreviewPilotReadinessEndpoint_ShouldRequireAdminBrokerGate()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync(userRole: "Engineer");

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/readiness",
            JsonContent(new
            {
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a") }
            }));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("runtime_preview_endpoint_admin_required");
        json.Should().NotContain("secret");
    }

    [Fact]
    public async Task RuntimePreviewPilotSessionEndpoints_ShouldRunMetadataSimulationAndReturnReport()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);
        host.Client.DefaultRequestHeaders.Add("X-CV-Developer-UI", "true");

        using var simulateResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/simulate",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true
            }));

        simulateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var simulateJson = await simulateResponse.Content.ReadAsStringAsync();
        simulateJson.Should().Contain("session_created");
        simulateJson.Should().Contain("simulation_completed");
        simulateJson.Should().Contain("report_generated");
        simulateJson.Should().NotContain("redacted-ip-token");
        using var simulateDocument = JsonDocument.Parse(simulateJson);
        var report = simulateDocument.RootElement.GetProperty("report");
        report.GetProperty("previewReady").GetBoolean().Should().BeTrue();
        report.GetProperty("realResourcesTouched").GetBoolean().Should().BeFalse();
        report.GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        var sessionId = simulateDocument.RootElement.GetProperty("session").GetProperty("sessionId").GetString();
        sessionId.Should().NotBeNullOrWhiteSpace();

        using var listResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/sessions");
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var listJson = await listResponse.Content.ReadAsStringAsync();
        listJson.Should().Contain(sessionId!);

        using var reportResponse = await host.Client.GetAsync($"/api/settings/runtime-preview-pilot/sessions/{sessionId}/report");
        reportResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var reportJson = await reportResponse.Content.ReadAsStringAsync();
        reportJson.Should().Contain("runtime_preview_session_metadata");
        reportJson.Should().NotContain("blocked-template");
    }

    [Fact]
    public async Task RuntimePreviewPilotSessionCancel_ShouldRecordCancelledStatus()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);
        using var createResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true
            }));
        createResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var createDocument = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var sessionId = createDocument.RootElement.GetProperty("session").GetProperty("sessionId").GetString();

        using var cancelResponse = await host.Client.PostAsync(
            $"/api/settings/runtime-preview-pilot/sessions/{sessionId}/cancel",
            JsonContent(new { }));

        cancelResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var cancelDocument = JsonDocument.Parse(await cancelResponse.Content.ReadAsStringAsync());
        cancelDocument.RootElement.GetProperty("session").GetProperty("status").GetString()
            .Should().Be(RuntimePreviewSessionStatuses.Cancelled);
    }

    [Fact]
    public async Task RuntimePreviewPilotSessionSimulation_ShouldDenyDangerousPathWithoutArtifact()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/simulate",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templatePath: "external:/blocked-template") },
                runtimePreviewConsent = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().NotContain("secret");
        json.Should().NotContain("blocked-template");
        using var document = JsonDocument.Parse(json);
        var report = document.RootElement.GetProperty("report");
        report.GetProperty("previewReady").GetBoolean().Should().BeFalse();
        report.GetProperty("realResourcesTouched").GetBoolean().Should().BeFalse();
        report.GetProperty("permissionDecision").GetProperty("dangerousDenied").GetBoolean().Should().BeTrue();
        report.GetProperty("simulation").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task RuntimePreviewPilotSessionSimulation_ShouldKeepWorkflowDraftAllowedWhenNotReady()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/simulate",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                arguments = new { flow = RuntimePreviewFlow("cam-missing", templateId: "template-a") },
                runtimePreviewConsent = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("report");
        report.GetProperty("previewReady").GetBoolean().Should().BeFalse();
        report.GetProperty("readiness").GetProperty("workflowDraftAllowed").GetBoolean().Should().BeTrue();
        report.GetProperty("readiness").GetProperty("pendingActions").GetArrayLength().Should().BeGreaterThan(0);
        report.GetProperty("permissionDecision").GetProperty("status").GetString().Should().Be("denied");
    }

    [Fact]
    public async Task RuntimePreviewPilotSessionReplayExportAndDeployReadiness_ShouldRemainMetadataOnly()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var simulateResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/simulate",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true
            }));
        simulateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var simulateDocument = JsonDocument.Parse(await simulateResponse.Content.ReadAsStringAsync());
        var sessionId = simulateDocument.RootElement.GetProperty("session").GetProperty("sessionId").GetString();

        using var replayResponse = await host.Client.GetAsync($"/api/settings/runtime-preview-pilot/sessions/{sessionId}/replay");
        replayResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayJson = await replayResponse.Content.ReadAsStringAsync();
        replayJson.Should().Contain("session_replayed");
        replayJson.Should().Contain("\"realResourcesTouched\":false");
        replayJson.Should().NotContain("redacted-ip-token");

        using var exportResponse = await host.Client.GetAsync($"/api/settings/runtime-preview-pilot/sessions/{sessionId}/report/export");
        exportResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var exportJson = await exportResponse.Content.ReadAsStringAsync();
        exportJson.Should().Contain("metadata-only.json");
        exportJson.Should().Contain("\"metadataOnly\":true");
        exportJson.Should().NotContain("blocked-template");

        using var deployResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/deploy-readiness",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true,
                requireReplay = true
            }));
        deployResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var deployDocument = JsonDocument.Parse(await deployResponse.Content.ReadAsStringAsync());
        var readinessReport = deployDocument.RootElement.GetProperty("deployReadinessReport");
        readinessReport.GetProperty("readyForDeployment").GetBoolean().Should().BeTrue();
        readinessReport.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        readinessReport.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();
        readinessReport.GetProperty("realResourcesTouched").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task RuntimePreviewPilotDeployReadiness_ShouldKeepDraftEditableWhenPrecheckNotReady()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/deploy-readiness",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-missing", templateId: "template-a") },
                runtimePreviewConsent = true,
                requireReplay = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("deployReadinessReport");
        report.GetProperty("previewReady").GetBoolean().Should().BeFalse();
        report.GetProperty("readyForDeployment").GetBoolean().Should().BeFalse();
        report.GetProperty("deploymentBlocked").GetBoolean().Should().BeTrue();
        report.GetProperty("workflowDraftAllowed").GetBoolean().Should().BeTrue();
        report.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task RuntimePreviewPilotScenarioEvidenceEndpoint_ShouldReturnSafeBusinessScenarioSet()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/scenario-evidence");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("wire_sequence");
        json.Should().Contain("template_matching");
        json.Should().Contain("hole_distance");
        json.Should().Contain("remote_control_detection");
        json.Should().Contain("allowlist_mismatch");
        json.Should().Contain("\"caseCount\":15");
        json.Should().Contain("\"realResourcesTouched\":false");
        json.Should().NotContain("redacted-ip-token");
        json.Should().NotContain("DB1");
        json.Should().NotContain("external:/");
    }

    [Fact]
    public async Task RuntimePreviewPilotRetentionCleanupEndpoint_ShouldReturnPersistentGovernanceEvidence()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);
        await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/simulate",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true
            }));

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/retention/cleanup",
            JsonContent(new { retentionDays = 30, maxSessions = 200 }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var cleanup = document.RootElement.GetProperty("cleanup");
        cleanup.GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        cleanup.GetProperty("realResourcesTouched").GetBoolean().Should().BeFalse();
        cleanup.GetProperty("sessionsBefore").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task RuntimePreviewPilotV11Endpoints_ShouldRequireAdminBrokerGate()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync(userRole: "Engineer");

        using var replayResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/sessions/rp_session_missing/replay");
        using var exportResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/sessions/rp_session_missing/report/export");
        using var deployResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/deploy-readiness",
            JsonContent(new { arguments = new { flow = RuntimePreviewFlow("cam-a") }, runtimePreviewConsent = true }));
        using var scenarioResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/scenario-evidence");
        using var cleanupResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/retention/cleanup",
            JsonContent(new { retentionDays = 30, maxSessions = 200 }));

        replayResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        exportResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        deployResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        scenarioResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        cleanupResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RuntimePreviewPilotV12Endpoints_ShouldReturnScenarioCorpusPackageReadinessAndGovernanceEvidence()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var corpusResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/scenario-corpus");
        corpusResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var corpusJson = await corpusResponse.Content.ReadAsStringAsync();
        corpusJson.Should().Contain("\"caseCount\":15");
        corpusJson.Should().Contain("draft_editable_package_blocked");
        corpusJson.Should().NotContain("redacted-ip-token");

        using var packageResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/package-readiness",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true
            }));
        packageResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var packageDocument = JsonDocument.Parse(await packageResponse.Content.ReadAsStringAsync());
        var packageReport = packageDocument.RootElement.GetProperty("packageReadinessReport");
        var sessionId = packageReport.GetProperty("sessionId").GetString();
        packageReport.GetProperty("readyForPackage").GetBoolean().Should().BeTrue();
        packageReport.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        packageReport.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();

        using var indexResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/governance/index");
        indexResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var indexJson = await indexResponse.Content.ReadAsStringAsync();
        indexJson.Should().Contain("jsonl.v4");
        indexJson.Should().Contain("packageReadinessReportCount");
        indexJson.Should().Contain("manifestDryRunReportCount");

        using var lookupResponse = await host.Client.GetAsync($"/api/settings/runtime-preview-pilot/governance/lookup?sessionId={sessionId}&caseId=RP-SC-001");
        lookupResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var lookupJson = await lookupResponse.Content.ReadAsStringAsync();
        lookupJson.Should().Contain("packageReadinessReport");
        lookupJson.Should().Contain("wire_sequence");

        using var explanationResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/agent-explanation-benchmark");
        explanationResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var explanationJson = await explanationResponse.Content.ReadAsStringAsync();
        explanationJson.Should().Contain("\"accepted\":true");
        explanationJson.Should().Contain("nextEngineerAction");
    }

    [Fact]
    public async Task RuntimePreviewPilotPackageReadiness_ShouldBlockNotReadyWithoutCreatingPackage()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/package-readiness",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-missing", templateId: "template-a") },
                runtimePreviewConsent = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("packageReadinessReport");
        report.GetProperty("readyForPackage").GetBoolean().Should().BeFalse();
        report.GetProperty("packageBlocked").GetBoolean().Should().BeTrue();
        report.GetProperty("workflowDraftAllowed").GetBoolean().Should().BeTrue();
        report.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        report.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();
        report.GetProperty("riskSummary").GetString().Should().Contain("blocked");
    }

    [Fact]
    public async Task RuntimePreviewPilotV12Endpoints_ShouldRequireAdminBrokerGate()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync(userRole: "Engineer");

        using var corpusResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/scenario-corpus");
        using var packageResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/package-readiness",
            JsonContent(new { arguments = new { flow = RuntimePreviewFlow("cam-a") }, runtimePreviewConsent = true }));
        using var indexResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/governance/index");
        using var exportResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/governance/export");
        using var lookupResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/governance/lookup?caseId=RP-SC-001");
        using var explanationResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/agent-explanation-benchmark");

        corpusResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        packageResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        indexResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        exportResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        lookupResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        explanationResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RuntimePreviewPilotV13Endpoints_ShouldReturnRedactedCorpusManifestDryRunAndLookup()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var corpusResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/redacted-flow-corpus");
        corpusResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var corpusJson = await corpusResponse.Content.ReadAsStringAsync();
        using var corpusDocument = JsonDocument.Parse(corpusJson);
        corpusDocument.RootElement.GetProperty("corpus").GetProperty("caseCount").GetInt32()
            .Should().BeGreaterThanOrEqualTo(60);
        corpusJson.Should().Contain("remote_control_defect");
        corpusJson.Should().Contain("image_bytes_denied_final");
        corpusJson.Should().Contain("stationProfileId");
        corpusJson.Should().Contain("expectedReleaseReviewDecision");
        corpusJson.Should().NotContain("redacted-ip-token");
        corpusJson.Should().NotContain("base64_image_denied");
        corpusJson.Should().NotContain(".cvpkg");

        using var manifestResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/manifest-dry-run",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true
            }));
        manifestResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var manifestDocument = JsonDocument.Parse(await manifestResponse.Content.ReadAsStringAsync());
        var manifest = manifestDocument.RootElement.GetProperty("manifestDryRunReport");
        var manifestId = manifest.GetProperty("manifestId").GetString();
        manifest.GetProperty("packageReviewAllowed").GetBoolean().Should().BeTrue();
        manifest.GetProperty("manifestArtifactGenerated").GetBoolean().Should().BeFalse();
        manifest.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        manifest.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();
        manifest.GetProperty("dependencyTrace").GetArrayLength().Should().BeGreaterThan(0);

        using var lookupResponse = await host.Client.GetAsync($"/api/settings/runtime-preview-pilot/governance/lookup?manifestId={manifestId}&caseId=RP-RF-001");
        lookupResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var lookupJson = await lookupResponse.Content.ReadAsStringAsync();
        lookupJson.Should().Contain("manifest");
        lookupJson.Should().Contain("redactedFlowCase");
        lookupJson.Should().NotContain(".cvpkg");
    }

    [Fact]
    public async Task RuntimePreviewPilotV14Endpoints_ShouldReturnStationProfilesContractsPreReleaseReviewAndLookup()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var profilesResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/station-profiles");
        profilesResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var profilesJson = await profilesResponse.Content.ReadAsStringAsync();
        profilesJson.Should().Contain("sp-release-standard-v14");
        profilesJson.Should().Contain("\"plcWriteAllowed\":false");
        profilesJson.Should().Contain("\"networkPolicy\":\"redacted\"");
        profilesJson.Should().NotContain("redacted-ip-token");

        using var registryResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/operator-contract-registry");
        registryResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var registryJson = await registryResponse.Content.ReadAsStringAsync();
        registryJson.Should().Contain("ImageAcquisition");
        registryJson.Should().Contain("TemplateMatching");
        registryJson.Should().Contain("CircleMeasurement");
        registryJson.Should().Contain("MeasureDistance");
        registryJson.Should().Contain("DeepLearning");
        registryJson.Should().Contain("ResultOutput");
        registryJson.Should().Contain("operator-contract-registry.final.metadata-only");

        using var reviewResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/pre-release-review",
            JsonContent(new
            {
                caseId = "RP-RF-ENDPOINT",
                stationProfileId = "sp-release-standard-v14",
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-a", templateId: "template-a") },
                runtimePreviewConsent = true,
                requireReplay = true
            }));
        reviewResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var reviewDocument = JsonDocument.Parse(await reviewResponse.Content.ReadAsStringAsync());
        var review = reviewDocument.RootElement.GetProperty("preReleaseReviewReport");
        var reviewId = review.GetProperty("reviewId").GetString();
        var manifestId = review.GetProperty("manifestId").GetString();
        review.GetProperty("caseId").GetString().Should().Be("RP-RF-ENDPOINT");
        review.GetProperty("stationProfileId").GetString().Should().Be("sp-release-standard-v14");
        review.GetProperty("readinessStatus").GetString().Should().Be("ready");
        review.GetProperty("packageReviewAllowed").GetBoolean().Should().BeTrue();
        review.GetProperty("stationCompatible").GetBoolean().Should().BeTrue();
        review.GetProperty("operatorContractsSatisfied").GetBoolean().Should().BeTrue();
        review.GetProperty("releaseReviewAllowed").GetBoolean().Should().BeTrue();
        review.GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        review.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        review.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();
        review.GetProperty("realResourcesTouched").GetBoolean().Should().BeFalse();
        reviewDocument.RootElement.GetProperty("stationCompatibilityReport").GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
        reviewDocument.RootElement.GetProperty("operatorContractValidationReport").GetProperty("operatorContractsSatisfied").GetBoolean().Should().BeTrue();

        using var lookupResponse = await host.Client.GetAsync($"/api/settings/runtime-preview-pilot/governance/lookup?reviewId={reviewId}&manifestId={manifestId}&stationProfileId=sp-release-standard-v14&caseId=RP-RF-ENDPOINT");
        lookupResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var lookupJson = await lookupResponse.Content.ReadAsStringAsync();
        lookupJson.Should().Contain("preReleaseReview");
        lookupJson.Should().Contain("stationProfileReports");
        lookupJson.Should().Contain("RP-RF-ENDPOINT");
        lookupJson.Should().NotContain(".cvpkg");
    }

    [Theory]
    [InlineData("/api/settings/runtime-preview-pilot/redacted-flow-corpus", "image_bytes_denied_final")]
    [InlineData("/api/settings/runtime-preview-pilot/redacted-flow-corpus", "remote_control_defect")]
    [InlineData("/api/settings/runtime-preview-pilot/station-profiles", "sp-release-standard-v14")]
    [InlineData("/api/settings/runtime-preview-pilot/station-profiles", "\"plcWriteAllowed\":false")]
    [InlineData("/api/settings/runtime-preview-pilot/station-profiles", "\"networkPolicy\":\"redacted\"")]
    [InlineData("/api/settings/runtime-preview-pilot/operator-contract-registry", "operator-contract-registry.final.metadata-only")]
    [InlineData("/api/settings/runtime-preview-pilot/operator-contract-registry", "TemplateMatching")]
    [InlineData("/api/settings/runtime-preview-pilot/operator-contract-registry", "DeepLearning")]
    [InlineData("/api/settings/runtime-preview-pilot/operator-contract-registry", "ResultOutput")]
    [InlineData("/api/settings/runtime-preview-pilot/agent-explanation-benchmark", "nextEngineerAction")]
    [InlineData("/api/settings/runtime-preview-pilot/agent-explanation-benchmark", "stationCompatibilityExplanation")]
    [InlineData("/api/settings/runtime-preview-pilot/agent-explanation-benchmark", "releaseDecisionExplanation")]
    public async Task RuntimePreviewPilotFinalReadOnlyEndpoints_ShouldExposeMetadataOnlyContracts(
        string endpoint,
        string expectedToken)
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.GetAsync(endpoint);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain(expectedToken);
        json.Should().Contain("\"metadataOnly\":true");
        json.Should().Contain("\"realResourcesTouched\":false");
        json.Should().NotContain("redacted-ip-token");
        json.Should().NotContain("base64_image_denied");
        json.Should().NotContain(".cvpkg");
    }

    [Fact]
    public async Task RuntimePreviewPilotManifestDryRun_ShouldBlockMissingDependenciesWithoutPackageArtifact()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/manifest-dry-run",
            JsonContent(new
            {
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewFlow("cam-missing", templateId: "template-a") },
                runtimePreviewConsent = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var manifest = document.RootElement.GetProperty("manifestDryRunReport");
        manifest.GetProperty("packageReviewAllowed").GetBoolean().Should().BeFalse();
        manifest.GetProperty("workflowDraftAllowed").GetBoolean().Should().BeTrue();
        manifest.GetProperty("manifestArtifactGenerated").GetBoolean().Should().BeFalse();
        manifest.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        manifest.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();
        manifest.GetProperty("blockedReasons").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task RuntimePreviewPilotPreReleaseReview_ShouldRequireApprovalForCompatibleDeepLearning()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/pre-release-review",
            JsonContent(new
            {
                caseId = "RP-RF-ENDPOINT-DL",
                stationProfileId = "sp-dl-review-v14",
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewModelFlow("cam-a", "model-a") },
                runtimePreviewConsent = true,
                requireReplay = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("preReleaseReviewReport");
        report.GetProperty("packageReviewAllowed").GetBoolean().Should().BeTrue();
        report.GetProperty("stationCompatible").GetBoolean().Should().BeTrue();
        report.GetProperty("operatorContractsSatisfied").GetBoolean().Should().BeTrue();
        report.GetProperty("releaseReviewAllowed").GetBoolean().Should().BeFalse();
        report.GetProperty("requiresEngineerApproval").GetBoolean().Should().BeTrue();
        report.GetProperty("engineerActions").GetArrayLength().Should().BeGreaterThan(0);
        report.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        report.GetProperty("realResourcesTouched").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task RuntimePreviewPilotPreReleaseReview_ShouldBlockDeepLearningOnTraditionalStation()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/pre-release-review",
            JsonContent(new
            {
                caseId = "RP-RF-ENDPOINT-DL-BLOCKED",
                stationProfileId = "sp-release-standard-v14",
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewModelFlow("cam-a", "model-a") },
                runtimePreviewConsent = true,
                requireReplay = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("preReleaseReviewReport");
        report.GetProperty("stationCompatible").GetBoolean().Should().BeFalse();
        report.GetProperty("releaseReviewAllowed").GetBoolean().Should().BeFalse();
        report.GetProperty("blockedReasons").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(reason => reason!.Contains("DeepLearning", StringComparison.OrdinalIgnoreCase));
        report.GetProperty("packageCreated").GetBoolean().Should().BeFalse();
        report.GetProperty("deploymentExecuted").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task RuntimePreviewPilotPreReleaseReview_ShouldBlockMissingOperatorContractParameter()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/pre-release-review",
            JsonContent(new
            {
                caseId = "RP-RF-ENDPOINT-CONTRACT-BLOCKED",
                stationProfileId = "sp-release-standard-v14",
                config = appConfig.Runtime.RuntimePreviewPilot,
                toolName = RuntimePreviewResourceAllowlistResolver.MetadataToolName,
                arguments = new { flow = RuntimePreviewMissingTemplateFlow("cam-a") },
                runtimePreviewConsent = true,
                requireReplay = true
            }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("preReleaseReviewReport");
        report.GetProperty("operatorContractsSatisfied").GetBoolean().Should().BeFalse();
        report.GetProperty("releaseReviewAllowed").GetBoolean().Should().BeFalse();
        report.GetProperty("blockedReasons").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(reason => reason!.Contains("TemplateId", StringComparison.OrdinalIgnoreCase));
        document.RootElement.GetProperty("operatorContractValidationReport").GetProperty("metadataOnly").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task RuntimePreviewPilotGovernanceLookup_ShouldReturnStationProfileByStationProfileId()
    {
        var appConfig = RuntimePreviewEndpointConfig();
        await using var host = await AiModelEndpointTestHost.CreateAsync(appConfig: appConfig);

        using var response = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/governance/lookup?stationProfileId=sp-release-standard-v14");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("stationProfile");
        json.Should().Contain("sp-release-standard-v14");
        json.Should().Contain("\"networkPolicy\":\"redacted\"");
        json.Should().NotContain("redacted-ip-token");
    }

    [Fact]
    public async Task RuntimePreviewPilotV13Endpoints_ShouldRequireAdminBrokerGate()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync(userRole: "Engineer");

        using var corpusResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/redacted-flow-corpus");
        using var manifestResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/manifest-dry-run",
            JsonContent(new { arguments = new { flow = RuntimePreviewFlow("cam-a") }, runtimePreviewConsent = true }));
        using var lookupResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/governance/lookup?manifestId=rp_manifest_dry_run_test");
        using var profilesResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/station-profiles");
        using var registryResponse = await host.Client.GetAsync("/api/settings/runtime-preview-pilot/operator-contract-registry");
        using var reviewResponse = await host.Client.PostAsync(
            "/api/settings/runtime-preview-pilot/sessions/pre-release-review",
            JsonContent(new { arguments = new { flow = RuntimePreviewFlow("cam-a") }, runtimePreviewConsent = true }));

        corpusResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        manifestResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        lookupResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        profilesResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        registryResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        reviewResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static StringContent JsonContent(object payload)
    {
        return new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
    }

    private static object RuntimePreviewFlow(
        string cameraBindingId,
        string? templateId = null,
        string? templatePath = null)
    {
        var templateParameters = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(templatePath))
        {
            templateParameters["TemplatePath"] = templatePath;
        }
        else
        {
            templateParameters["TemplateId"] = templateId ?? "template-a";
        }

        return new
        {
            operators = new object[]
            {
                new
                {
                    tempId = "op_cam",
                    operatorType = "ImageAcquisition",
                    parameters = new Dictionary<string, string>
                    {
                        ["SourceType"] = "Camera",
                        ["CameraBindingId"] = cameraBindingId
                    }
                },
                new
                {
                    tempId = "op_template",
                    operatorType = "TemplateMatching",
                    parameters = templateParameters
                }
            },
            connections = new object[]
            {
                new
                {
                    sourceTempId = "op_cam",
                    sourcePortName = "Image",
                    targetTempId = "op_template",
                    targetPortName = "Image"
                }
            }
        };
    }

    private static object RuntimePreviewModelFlow(string cameraBindingId, string modelId)
    {
        return new
        {
            operators = new object[]
            {
                new
                {
                    tempId = "op_cam",
                    operatorType = "ImageAcquisition",
                    parameters = new Dictionary<string, string>
                    {
                        ["SourceType"] = "Camera",
                        ["CameraBindingId"] = cameraBindingId
                    }
                },
                new
                {
                    tempId = "op_model",
                    operatorType = "DeepLearning",
                    parameters = new Dictionary<string, string>
                    {
                        ["ModelId"] = modelId,
                        ["ModelKind"] = "detection"
                    }
                },
                new
                {
                    tempId = "op_output",
                    operatorType = "ResultOutput",
                    parameters = new Dictionary<string, string>
                    {
                        ["OutputChannelId"] = "qa-metadata"
                    }
                }
            },
            connections = Array.Empty<object>()
        };
    }

    private static object RuntimePreviewMissingTemplateFlow(string cameraBindingId)
    {
        return new
        {
            operators = new object[]
            {
                new
                {
                    tempId = "op_cam",
                    operatorType = "ImageAcquisition",
                    parameters = new Dictionary<string, string>
                    {
                        ["SourceType"] = "Camera",
                        ["CameraBindingId"] = cameraBindingId
                    }
                },
                new
                {
                    tempId = "op_template",
                    operatorType = "TemplateMatching",
                    parameters = new Dictionary<string, string>()
                },
                new
                {
                    tempId = "op_output",
                    operatorType = "ResultOutput",
                    parameters = new Dictionary<string, string>
                    {
                        ["OutputChannelId"] = "qa-metadata"
                    }
                }
            },
            connections = Array.Empty<object>()
        };
    }

    private static AppConfig RuntimePreviewEndpointConfig()
    {
        var appConfig = new AppConfig
        {
            Cameras =
            [
                new CameraBindingConfig
                {
                    Id = "cam-a",
                    DisplayName = "Line Camera",
                    IpAddress = string.Empty
                }
            ],
            Runtime = new RuntimeConfig
            {
                RuntimePreviewPilot = new RuntimePreviewPilotConfig
                {
                    Enabled = true,
                    Mode = RuntimePreviewPilotConfig.ModeMetadataOnly,
                    AllowedCameraBindingIds = ["cam-a"],
                    AllowedTemplateIds = ["template-a"],
                    AllowedModelIds = ["model-a"],
                    FallbackToOffline = true,
                    DenyExternalPath = true,
                    DenyImageBytes = true
                }
            }
        };
        appConfig.Normalize();
        return appConfig;
    }

    private static StringContent Json(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static HttpResponseMessage JsonResponse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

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
    public async Task EndpointPreview_ShouldReturnResolvedUrlsFromSingleRuleSource()
    {
        await using var host = await AiModelEndpointTestHost.CreateAsync();

        using var response = await host.Client.PostAsync("/api/ai/endpoint-preview", Json(new
        {
            protocol = "openai_compatible",
            baseUrl = "https://open.bigmodel.cn/api/paas/v4"
        }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("chatUrl").GetString()
            .Should().Be("https://open.bigmodel.cn/api/paas/v4/chat/completions");
        document.RootElement.GetProperty("modelsUrl").GetString()
            .Should().Be("https://open.bigmodel.cn/api/paas/v4/models");
        document.RootElement.GetProperty("modelsSupported").GetBoolean().Should().BeTrue();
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

    private sealed class AiModelEndpointTestHost : IAsyncDisposable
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
            builder.Services.AddSingleton(new RuntimePreviewGovernanceStore(Path.Combine(storageDirectory, "runtime-preview-governance")));
            builder.Services.AddSingleton<RuntimePreviewPilotResourceCatalog>();
            builder.Services.AddSingleton<RuntimePreviewSessionStore>();
            builder.Services.AddSingleton<RuntimePreviewAuditTrail>();
            builder.Services.AddSingleton<RuntimePreviewReportArchive>();
            builder.Services.AddSingleton<RuntimePreviewResourceBroker>();
            builder.Services.AddSingleton<RuntimePreviewPermissionBroker>();
            builder.Services.AddSingleton<RuntimePreviewResourceAllowlistResolver>();
            builder.Services.AddSingleton<RuntimePreviewPilotReadinessGate>();
            builder.Services.AddSingleton<RuntimePreviewSimulatedExecutionHarness>();
            builder.Services.AddSingleton(new RuntimePackagePrecheckTool());
            builder.Services.AddSingleton<RuntimePreviewGovernanceMaintenanceService>();
            builder.Services.AddSingleton<RuntimePreviewDeployReadinessService>();
            builder.Services.AddSingleton<RuntimePackageManifestDryRunService>();
            builder.Services.AddSingleton<RuntimePreviewScenarioEvidenceService>();
            builder.Services.AddSingleton<RuntimePreviewPackageReadinessBridge>();
            builder.Services.AddSingleton<RuntimePreviewScenarioCorpusService>();
            builder.Services.AddSingleton<RuntimePreviewRedactedFlowCorpusService>();
            builder.Services.AddSingleton<RuntimePreviewStationProfileCatalog>();
            builder.Services.AddSingleton<RuntimePreviewOperatorContractRegistry>();
            builder.Services.AddSingleton<RuntimePreviewStationCompatibilityDryRunService>();
            builder.Services.AddSingleton<RuntimePreviewPreReleaseReviewService>();
            builder.Services.AddSingleton<RuntimePreviewAgentExplanationService>();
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

    private sealed record CapturedUpstreamRequest(
        string Method,
        string Path,
        string QueryString,
        Dictionary<string, string> Headers);

    private sealed class LocalFakeUpstreamServer : IAsyncDisposable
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

    private sealed class EndpointPersistenceFaultInjector : IAiPersistenceFaultInjector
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
}
