using System.Net;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Infrastructure.AI;
using FluentAssertions;
using static ClearVision.Product.Desktop.Tests.AiModelEndpointTestHelpers;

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

}
