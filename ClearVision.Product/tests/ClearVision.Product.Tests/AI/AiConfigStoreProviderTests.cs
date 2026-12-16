using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.AI;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "vision-agent")]
public class AiConfigStoreProviderTests : AiConfigStoreTestBase
{
    [Fact]
    public void Constructor_WhenLegacyModelListSharesConnection_ShouldGroupIntoOneProvider()
    {
        var legacy = new[]
        {
            new AiModelConfig { Id = "m1", Name = "A", Provider = "OpenAI Compatible", Model = "gpt-a", BaseUrl = "https://x/v1", ApiKey = "k", IsActive = true },
            new AiModelConfig { Id = "m2", Name = "B", Provider = "OpenAI Compatible", Model = "gpt-b", BaseUrl = "https://X/v1/", ApiKey = "k" },
            new AiModelConfig { Id = "m3", Name = "C", Provider = "OpenAI Compatible", Model = "gpt-c", BaseUrl = "https://x/v1", ApiKey = "other" }
        };
        File.WriteAllText(_testModelsFile, JsonSerializer.Serialize(legacy, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));

        var store = CreateStore();

        var providers = store.GetProviders();
        Assert.Equal(2, providers.Count);
        Assert.Equal(store.GetById("m1")!.ProviderId, store.GetById("m2")!.ProviderId);
        Assert.NotEqual(store.GetById("m1")!.ProviderId, store.GetById("m3")!.ProviderId);
        Assert.Equal("other", store.GetById("m3")!.ApiKey);
    }

    [Fact]
    public void ProviderBatch_ShouldShareConnectionAndPersistSecretOnlyOnProvider()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig
        {
            Name = "DeepSeek",
            Provider = "OpenAI Compatible",
            BaseUrl = "https://api.deepseek.com",
            ApiKey = "provider-secret"
        });

        var added = store.AddModelsBatch(provider.Id, new[]
        {
            new AiModelConfig { Name = "chat", Model = "deepseek-chat" },
            new AiModelConfig { Name = "dup", Model = "DEEPSEEK-CHAT" },
            new AiModelConfig { Name = "reasoner", Model = "deepseek-reasoner" }
        });

        Assert.NotNull(added);
        Assert.Equal(2, added!.Count);
        Assert.All(added, m => Assert.Equal("provider-secret", m.ApiKey));
        Assert.All(added, m => Assert.Equal("https://api.deepseek.com", m.BaseUrl));

        var json = File.ReadAllText(_testModelsFile);
        Assert.DoesNotContain("provider-secret", json);
        using (var document = JsonDocument.Parse(json))
        {
            Assert.Equal(3, document.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Contains(
                document.RootElement.GetProperty("secretProviderIds").EnumerateArray(),
                item => item.GetString() == provider.Id);
        }

        var restarted = CreateStore();
        Assert.Equal(2, restarted.GetAll().Count(m => m.ProviderId == provider.Id));
        Assert.All(
            restarted.GetAll().Where(m => m.ProviderId == provider.Id),
            m => Assert.Equal("provider-secret", m.ApiKey));
    }

    [Fact]
    public void UpdateProvider_ShouldPropagateToModelsAndKeepSecretWhenKeyOmitted()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig { Name = "P", BaseUrl = "https://a/v1", ApiKey = "s1" });
        store.AddModelsBatch(provider.Id, new[] { new AiModelConfig { Name = "m", Model = "m-1" } });

        var updated = store.UpdateProvider(
            provider.Id,
            new AiProviderConfig { Name = "P2", BaseUrl = "https://b/v1" },
            AiApiKeyUpdateMode.Keep);

        Assert.NotNull(updated);
        var model = store.GetAll().Single(m => m.ProviderId == provider.Id);
        Assert.Equal("https://b/v1", model.BaseUrl);
        Assert.Equal("s1", model.ApiKey);
        Assert.Equal("s1", CreateStore().GetProviderById(provider.Id)!.ApiKey);
    }

    [Fact]
    public void DeleteProvider_WhenModelsReferenceIt_ShouldRejectThenAllowAfterModelsRemoved()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig { Name = "P", BaseUrl = "https://a/v1", ApiKey = "s1" });
        var added = store.AddModelsBatch(provider.Id, new[] { new AiModelConfig { Name = "m", Model = "m-1" } })!;

        Assert.Throws<InvalidOperationException>(() => store.DeleteProvider(provider.Id));
        Assert.Equal(added[0].ProviderId, store.GetProviderById(provider.Id)!.Id);

        var unused = store.AddProvider(new AiProviderConfig { Name = "Unused", BaseUrl = "https://b/v1" });
        Assert.True(store.DeleteProvider(unused.Id));
        Assert.Null(store.GetProviderById(unused.Id));
        Assert.False(store.DeleteProvider(unused.Id));
    }

    [Fact]
    public void Update_Model_ShouldNotWriteConnectionThroughToSharedProvider()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig { Name = "P", BaseUrl = "https://a/v1", ApiKey = "s1" });
        var added = store.AddModelsBatch(provider.Id, new[]
        {
            new AiModelConfig { Name = "m1", Model = "m-1" },
            new AiModelConfig { Name = "m2", Model = "m-2" }
        })!;

        store.Update(added[0].Id, new AiModelConfig
        {
            Name = "m1-renamed",
            Provider = "OpenAI Compatible",
            Model = "m-1",
            BaseUrl = "https://changed/v1",
            ApiKey = "hijack-key",
            TimeoutMs = 90000,
            IsEnabled = true
        });

        Assert.Equal("m1-renamed", store.GetById(added[0].Id)!.Name);
        Assert.Equal(90000, store.GetById(added[0].Id)!.TimeoutMs);
        Assert.All(
            store.GetAll().Where(m => m.ProviderId == provider.Id),
            m =>
            {
                Assert.Equal("https://a/v1", m.BaseUrl);
                Assert.Equal("s1", m.ApiKey);
            });
    }
    [Fact]
    public void ProviderIds_ForUnmigratedV2Document_ShouldStayStableAcrossReloads()
    {
        var generationId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(_testDir, "ai_model_secrets", generationId));
        File.WriteAllText(_testModelsFile, JsonSerializer.Serialize(new
        {
            schemaVersion = 2,
            generationId,
            models = new[]
            {
                new { id = "v2-model", name = "V2", provider = "OpenAI Compatible", model = "gpt-x", baseUrl = "https://v2.example/v1", isActive = true, isEnabled = true }
            },
            secretModelIds = Array.Empty<string>()
        }));

        var store = CreateStore();
        var providerId = store.GetById("v2-model")!.ProviderId!;

        // 每次变更都会从磁盘重新加载；未迁移的 v2 文档也必须得到同一个服务商 ID。
        var added = store.AddModelsBatch(providerId, new[] { new AiModelConfig { Name = "n", Model = "gpt-y" } });

        Assert.NotNull(added);
        Assert.Single(added!);
        Assert.Equal(providerId, CreateStore().GetById("v2-model")!.ProviderId);
    }

    [Fact]
    public void Delete_LastModelOfProvider_ShouldKeepProviderAndCascadeDeleteRemovesBoth()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig { Name = "P", BaseUrl = "https://a/v1", ApiKey = "provider-secret" });
        var added = store.AddModelsBatch(provider.Id, new[] { new AiModelConfig { Name = "m", Model = "m-1" } })!;

        Assert.True(store.Delete(added[0].Id));

        Assert.NotNull(store.GetProviderById(provider.Id));
        Assert.Equal("provider-secret", CreateStore().GetProviderById(provider.Id)!.ApiKey);

        store.AddModelsBatch(provider.Id, new[] { new AiModelConfig { Name = "m2", Model = "m-2" } });
        Assert.True(store.DeleteProvider(provider.Id, cascade: true));
        Assert.Null(store.GetProviderById(provider.Id));
        Assert.DoesNotContain(CreateStore().GetAll(), m => m.ProviderId == provider.Id);
    }

    [Fact]
    public void AddProvider_WithPresetId_AndRoleRouting_ShouldApplyCatalogDefaultsAndClearableRoles()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig { PresetId = "deepseek", ApiKey = "ds-key" });
        Assert.Equal("DeepSeek", provider.Name);
        Assert.Equal("https://api.deepseek.com", provider.BaseUrl);
        Assert.Equal(AiModelConfig.ProtocolOpenAiCompatible, provider.Protocol);

        var added = store.AddModelsBatch(provider.Id, new[]
        {
            new AiModelConfig { Name = "chat", Model = "deepseek-chat" },
            new AiModelConfig { Name = "reasoner", Model = "deepseek-reasoner" }
        })!;

        var routed = store.UpdateRoleRouting(new AiRoleRoutingUpdate(
            ActiveModelId: added[0].Id,
            UpdatePlanner: true,
            PlannerModelId: added[1].Id,
            UpdateFallback: true,
            FallbackModelId: added[0].Id));
        Assert.Equal(added[0].Id, routed.ActiveModelId);
        Assert.Equal(added[1].Id, routed.PlannerModelId);
        Assert.Equal(added[0].Id, routed.FallbackModelId);

        var cleared = store.UpdateRoleRouting(new AiRoleRoutingUpdate(
            UpdatePlanner: true,
            PlannerModelId: null,
            UpdateFallback: true,
            FallbackModelId: null));
        Assert.Null(cleared.PlannerModelId);
        Assert.Null(cleared.FallbackModelId);
    }

    [Fact]
    public void Update_WithUnknownProviderId_ShouldBeRejected()
    {
        var store = CreateStore();
        var model = store.GetAll().First();

        Assert.Throws<InvalidOperationException>(() => store.Update(model.Id, new AiModelConfig
        {
            Name = model.Name,
            Provider = model.Provider,
            Model = model.Model,
            ProviderId = "provider_missing",
            TimeoutMs = 120000,
            IsEnabled = true
        }));
    }

    [Fact]
    public void Constructor_WhenV3ModelReferencesMissingProvider_ShouldNotSilentlyDropConnection()
    {
        var store = CreateStore();
        store.AddProvider(new AiProviderConfig { Name = "P", BaseUrl = "https://a/v1", ApiKey = "k" });
        var json = File.ReadAllText(_testModelsFile);
        var providerId = store.GetAll().First().ProviderId!;
        File.WriteAllText(_testModelsFile, json.Replace($"\"providerId\": \"{providerId}\"", "\"providerId\": \"provider_dangling\""));
        File.Delete(_testModelsFile + ".previous");

        var failure = Assert.Throws<AiConfigPersistenceException>(() => CreateStore());

        Assert.Equal("AI_MODEL_RECOVERY_FAILED", failure.ErrorCode);
    }

    [Fact]
    public void UpdateProvider_PartialUpdate_ShouldPreserveOmittedFieldsAndSecret()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig
        {
            Name = "Intranet Claude",
            Provider = "Anthropic",
            Protocol = AiModelConfig.ProtocolAnthropic,
            BaseUrl = "http://10.73.133.147:8000",
            AuthMode = AiModelConfig.AuthModeHeaderKey,
            AuthHeaderName = "x-api-key",
            ApiKey = "keep-secret-key",
            ExtraHeaders = new Dictionary<string, string> { ["X-Env"] = "lan" }
        });

        // 仅改名称（其余字段留空/默认）不应抹除 BaseUrl、Provider、Protocol、ExtraHeaders 或密钥
        var renamed = store.UpdateProvider(
            provider.Id,
            new AiProviderConfig { Name = "Intranet Claude Renamed" },
            AiApiKeyUpdateMode.Keep);

        Assert.NotNull(renamed);
        Assert.Equal("Intranet Claude Renamed", renamed!.Name);
        Assert.Equal("Anthropic", renamed.Provider);
        Assert.Equal(AiModelConfig.ProtocolAnthropic, renamed.Protocol);
        Assert.Equal("http://10.73.133.147:8000", renamed.BaseUrl);
        Assert.Equal("keep-secret-key", renamed.ApiKey);
        Assert.Equal("lan", renamed.ExtraHeaders?["X-Env"]);

        // Replace 模式但未传有效密钥时也不应清空密钥（仅 Clear 才清空）
        var noKeyReplace = store.UpdateProvider(
            provider.Id,
            new AiProviderConfig { Name = "Intranet Claude Renamed 2", ApiKey = "   " },
            AiApiKeyUpdateMode.Replace);
        Assert.Equal("keep-secret-key", noKeyReplace!.ApiKey);
    }

    [Fact]
    public void UpdateModel_PartialUpdate_ShouldPreserveOmittedFieldsAndNotForceEnable()
    {
        var store = CreateStore();
        var added = store.Add(new AiModelConfig
        {
            Id = "disabled-lan-model",
            Name = "LAN Model",
            Provider = "OpenAI Compatible",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            Model = "qwen2.5-vl",
            BaseUrl = "http://10.73.133.147:8000/v1",
            ApiKey = "model-secret",
            Remark = "do-not-wipe",
            IsEnabled = false,
            Priority = 20
        });

        var updated = store.Update(
            added.Id,
            new AiModelConfig
            {
                Name = string.Empty,
                Provider = string.Empty,
                Model = string.Empty,
                BaseUrl = null,
                TimeoutMs = 0,
                Remark = null,
                Priority = 5,
                IsEnabled = true
            },
            updateIsEnabled: false);

        Assert.NotNull(updated);
        Assert.Equal("LAN Model", updated!.Name);
        Assert.Equal("OpenAI Compatible", updated.Provider);
        Assert.Equal("qwen2.5-vl", updated.Model);
        Assert.Equal("http://10.73.133.147:8000/v1", updated.BaseUrl);
        Assert.Equal("model-secret", updated.ApiKey);
        Assert.Equal("do-not-wipe", updated.Remark);
        Assert.False(updated.IsEnabled);
        Assert.Equal(5, updated.Priority);
    }

    [Fact]
    public void UpdateProvider_ShouldPreserveRedactedBaseUrlRespectKeepModeAndClearKeyForNoAuth()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig
        {
            Name = "Gateway",
            Protocol = AiModelConfig.ProtocolOpenAiCompatible,
            BaseUrl = "https://proxy.example/company-internal-openai-proxy/v1?api_key=real-secret",
            ApiKey = "sk-keep-me"
        });

        var redactedUrl = AiSecretSanitizer.Redact(provider.BaseUrl!);
        var kept = store.UpdateProvider(
            provider.Id,
            new AiProviderConfig { Name = "Gateway 2", BaseUrl = redactedUrl, ApiKey = "SHOULD_NOT_OVERWRITE" },
            AiApiKeyUpdateMode.Keep)!;
        Assert.Equal(provider.BaseUrl, kept.BaseUrl);
        Assert.Equal("sk-keep-me", kept.ApiKey);

        var switchedToOllama = store.UpdateProvider(
            provider.Id,
            new AiProviderConfig { Protocol = AiModelConfig.ProtocolOllamaNative },
            AiApiKeyUpdateMode.Keep)!;
        Assert.Equal(AiModelConfig.AuthModeNone, switchedToOllama.AuthMode);
        Assert.Equal(string.Empty, switchedToOllama.ApiKey);
        Assert.Equal(string.Empty, CreateStore().GetProviderById(provider.Id)!.ApiKey);
    }
}
