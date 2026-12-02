// AiConfigStoreTests.cs
// AiConfigStore 单元测试
// 作者：蘅芜君

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.AI;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Nightly, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "vision-agent")]
public class AiConfigStoreTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _testModelsFile;
    private readonly string _testLegacyFile;
    private readonly Microsoft.Extensions.Logging.ILogger<AiConfigStore> _mockLogger;
    private readonly IOptions<AiGenerationOptions> _mockOptions;

    public AiConfigStoreTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"cv-ai-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDir);
        _testModelsFile = Path.Combine(_testDir, "ai_models.json");
        _testLegacyFile = Path.Combine(_testDir, "ai_config.json");

        _mockLogger = Substitute.For<Microsoft.Extensions.Logging.ILogger<AiConfigStore>>();
        _mockOptions = Options.Create(new AiGenerationOptions
        {
            Provider = "TestProvider",
            ApiKey = "TestKey",
            Model = "TestModel",
            BaseUrl = "http://test",
            TimeoutSeconds = 60
        });

        CleanupFiles();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, true);
            }
        }
        catch
        {
            // ignore cleanup failures in tests
        }
    }

    private void CleanupFiles()
    {
        if (File.Exists(_testModelsFile))
            File.Delete(_testModelsFile);
        if (File.Exists(_testLegacyFile))
            File.Delete(_testLegacyFile);
    }

    private AiConfigStore CreateStore(IAiPersistenceFaultInjector? faultInjector = null)
    {
        return new AiConfigStore(_mockOptions, _mockLogger, _testDir, faultInjector);
    }

    private static Task RunOnDedicatedThread(Action action)
    {
        return Task.Factory.StartNew(
            action,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    [Fact]
    public void Constructor_WhenNoFiles_CreatesDefaultFromOptions()
    {
        // Arrange & Act
        var store = CreateStore();
        var all = store.GetAll();

        // Assert
        Assert.Single(all);
        var defaultModel = all[0];
        Assert.Equal("系统默认模型", defaultModel.Name);
        Assert.Equal("TestProvider", defaultModel.Provider);
        Assert.Equal("TestKey", defaultModel.ApiKey);
        Assert.Equal("TestModel", defaultModel.Model);
        Assert.Equal("http://test", defaultModel.BaseUrl);
        Assert.Equal(60000, defaultModel.TimeoutMs);
        Assert.True(defaultModel.IsActive);
        Assert.NotNull(defaultModel.Reasoning);
        Assert.Equal(AiReasoningModes.Auto, defaultModel.Reasoning!.Mode);
        Assert.Equal(AiReasoningEfforts.Medium, defaultModel.Reasoning.Effort);
    }

    [Fact]
    public void Save_ShouldNotPersistApiKeyInAiModelsJson()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "secret-model",
            Name = "Secret Model",
            Provider = "OpenAI Compatible",
            ApiKey = "SecretKeyForDisk",
            Model = "gpt-4o-mini"
        });

        var persistedJson = File.ReadAllText(_testModelsFile);
        Assert.DoesNotContain("SecretKeyForDisk", persistedJson);
        Assert.Contains("\"apiKey\": \"\"", persistedJson);
        Assert.Equal("SecretKeyForDisk", store.GetById("secret-model")!.ApiKey);

        var reloaded = CreateStore();
        Assert.Equal("SecretKeyForDisk", reloaded.GetById("secret-model")!.ApiKey);
    }

    [Fact]
    public void Constructor_WhenAiModelsJsonHasInlineApiKey_MigratesItToSecretStore()
    {
        var legacyModel = new AiModelConfig
        {
            Id = "legacy-inline",
            Name = "Legacy Inline",
            Provider = "OpenAI Compatible",
            ApiKey = "LegacyInlineKey",
            Model = "gpt-4o-mini",
            IsActive = true
        };
        File.WriteAllText(
            _testModelsFile,
            JsonSerializer.Serialize(new[] { legacyModel }, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var store = CreateStore();

        Assert.Equal("LegacyInlineKey", store.GetById("legacy-inline")!.ApiKey);
        var persistedJson = File.ReadAllText(_testModelsFile);
        Assert.DoesNotContain("LegacyInlineKey", persistedJson);
        Assert.Contains("\"apiKey\": \"\"", persistedJson);

        var reloaded = CreateStore();
        Assert.Equal("LegacyInlineKey", reloaded.GetById("legacy-inline")!.ApiKey);
    }

    [Fact]
    public void Add_Model_Then_GetAll_ReturnsIt()
    {
        var store = CreateStore();
        store.GetAll(); // Ignore default

        var newModel = new AiModelConfig { Id = "test1", Name = "New Model" };
        store.Add(newModel);

        var all = store.GetAll();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, m => m.Id == "test1");
    }

    [Fact]
    public void Add_DuplicateId_ShouldReject()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig { Id = "duplicate-model", Name = "First", ApiKey = "FirstKey" });

        var ex = Assert.Throws<InvalidOperationException>(() =>
            store.Add(new AiModelConfig { Id = "duplicate-model", Name = "Second", ApiKey = "SecondKey" }));

        Assert.Contains("duplicate-model", ex.Message);
        Assert.Single(store.GetAll().Where(model => model.Id == "duplicate-model"));
        Assert.Equal("FirstKey", store.GetById("duplicate-model")!.ApiKey);
    }

    [Fact]
    public void Delete_LastModel_ThrowsException()
    {
        var store = CreateStore();
        var defaultModel = store.GetAll().First();

        var ex = Assert.Throws<InvalidOperationException>(() => store.Delete(defaultModel.Id));
        Assert.Equal("至少需保留一个模型配置", ex.Message);
    }

    [Fact]
    public void Delete_ActiveModel_ActivatesFirstRemaining()
    {
        var store = CreateStore();
        var defaultModel = store.GetAll().First();

        var secondModel = new AiModelConfig { Id = "test2", IsActive = false };
        store.Add(secondModel);

        Assert.True(store.GetById(defaultModel.Id)!.IsActive);

        // Act
        store.Delete(defaultModel.Id);

        // Assert
        var remaining = store.GetAll();
        Assert.Single(remaining);
        Assert.Equal("test2", remaining[0].Id);
        Assert.True(remaining[0].IsActive);
    }

    [Fact]
    public void Delete_ModelWithApiKey_ShouldPruneSecretForFutureReloads()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "delete-secret",
            Name = "Delete Secret",
            Provider = "OpenAI Compatible",
            ApiKey = "DeletedSecretKey",
            Model = "gpt-4o-mini"
        });

        store.Delete("delete-secret");

        store.Add(new AiModelConfig
        {
            Id = "delete-secret",
            Name = "Resurrected",
            Provider = "OpenAI Compatible",
            ApiKey = string.Empty,
            Model = "gpt-4o-mini",
            IsActive = true
        });

        var reloaded = CreateStore();

        Assert.Equal(string.Empty, reloaded.GetById("delete-secret")!.ApiKey);
    }

    [Fact]
    public void SetActive_UpdatesActiveFlag()
    {
        var store = CreateStore();
        var defaultModel = store.GetAll().First();

        var modelA = new AiModelConfig { Id = "A", IsActive = false };
        var modelB = new AiModelConfig { Id = "B", IsActive = false };
        store.Add(modelA);
        store.Add(modelB);

        // Act
        store.SetActive("B");

        // Assert
        Assert.False(store.GetById(defaultModel.Id)!.IsActive);
        Assert.False(store.GetById("A")!.IsActive);
        Assert.True(store.GetById("B")!.IsActive);
    }

    [Fact]
    public void Update_WithNullApiKey_PreservesOldKey()
    {
        var store = CreateStore();
        var model = new AiModelConfig { Id = "test3", ApiKey = "RealSecretKey" };
        store.Add(model);

        var updateReq = new AiModelConfig { ApiKey = null!, Name = "Updated Name" };

        // Act
        var updated = store.Update("test3", updateReq);

        // Assert
        Assert.Equal("Updated Name", updated!.Name);
        Assert.Equal("RealSecretKey", updated.ApiKey); // Old key preserved
    }

    [Fact]
    public void Update_WithEmptyApiKey_PreservesOldKey()
    {
        var store = CreateStore();
        var model = new AiModelConfig { Id = "test4", ApiKey = "RealSecretKey" };
        store.Add(model);

        var updateReq = new AiModelConfig { ApiKey = "", Name = "Updated Name" };

        // Act
        var updated = store.Update("test4", updateReq);

        // Assert
        Assert.Equal("RealSecretKey", updated!.ApiKey); // Old key preserved
    }

    [Fact]
    public void Get_ReturnsActiveModelAsOptions()
    {
        var store = CreateStore();
        var modelA = new AiModelConfig { Id = "A", Provider = "ProviderA", Model = "ModelA", IsActive = false };
        var modelB = new AiModelConfig { Id = "B", Provider = "ProviderB", Model = "ModelB", IsActive = true };

        store.Add(modelA);
        store.Add(modelB);
        store.SetActive("B");

        var options = store.Get();
        Assert.Equal("ProviderB", options.Provider);
        Assert.Equal("ModelB", options.Model);
    }

    [Fact]
    public void Migration_FromOldSingleConfig()
    {
        // 模拟一个旧版的 ai_config.json
        var oldConfigJson = "{\"Provider\":\"LegacyProvider\",\"ApiKey\":\"LegacyKey\",\"Model\":\"LegacyModel\",\"BaseUrl\":\"http://legacy\",\"TimeoutSeconds\":120,\"MaxRetries\":3,\"MaxTokens\":2048,\"Temperature\":0.5}";
        File.WriteAllText(_testLegacyFile, oldConfigJson);

        var store = CreateStore();

        var all = store.GetAll();
        Assert.Single(all);
        var migrated = all[0];

        Assert.Equal("model_migrated", migrated.Id);
        Assert.Equal("LegacyProvider", migrated.Provider);
        Assert.Equal("LegacyKey", migrated.ApiKey);
        Assert.Equal("LegacyModel", migrated.Model);
        Assert.Equal("http://legacy", migrated.BaseUrl);
        Assert.Equal(120000, migrated.TimeoutMs);
        Assert.True(migrated.IsActive);
        Assert.NotNull(migrated.Reasoning);
        Assert.Equal(AiReasoningModes.Auto, migrated.Reasoning!.Mode);
        Assert.Equal(AiReasoningEfforts.Medium, migrated.Reasoning.Effort);
        Assert.False(File.Exists(_testLegacyFile));
        Assert.DoesNotContain("LegacyKey", File.ReadAllText(_testModelsFile));
    }

    [Fact]
    public void Update_WithReasoningSettings_PersistsNormalizedReasoning()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "reasoning-model",
            Name = "Reasoning Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.4"
        });

        var updated = store.Update("reasoning-model", new AiModelConfig
        {
            Name = "Reasoning Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.4",
            Reasoning = new AiReasoningSettings
            {
                Mode = "ON",
                Effort = "HIGH"
            }
        });

        Assert.NotNull(updated);
        Assert.NotNull(updated!.Reasoning);
        Assert.Equal(AiReasoningModes.On, updated.Reasoning!.Mode);
        Assert.Equal(AiReasoningEfforts.High, updated.Reasoning.Effort);
    }

    [Fact]
    public void Update_WhenLockedThinkingModelIsTurnedOff_ShouldThrow()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "deepseek-reasoner",
            Name = "DeepSeek Reasoner",
            Provider = "OpenAI Compatible",
            Model = "deepseek-reasoner"
        });

        var ex = Assert.Throws<InvalidOperationException>(() => store.Update("deepseek-reasoner", new AiModelConfig
        {
            Name = "DeepSeek Reasoner",
            Provider = "OpenAI Compatible",
            Model = "deepseek-reasoner",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.Off,
                Effort = AiReasoningEfforts.Medium
            }
        }));
        Assert.Contains("不支持关闭 reasoning / thinking", ex.Message);
    }

    [Fact]
    public void Update_WhenValidationFails_ShouldNotMutateStoredModel()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "gpt-5-legacy",
            Name = "GPT 5 Legacy",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.4",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.On,
                Effort = AiReasoningEfforts.High
            }
        });

        var ex = Assert.Throws<InvalidOperationException>(() => store.Update("gpt-5-legacy", new AiModelConfig
        {
            Name = "GPT 5 Legacy",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.4",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.Off,
                Effort = AiReasoningEfforts.Medium
            }
        }));

        Assert.Contains("不支持关闭 reasoning / thinking", ex.Message);
        var persisted = store.GetById("gpt-5-legacy");
        Assert.NotNull(persisted);
        Assert.Equal(AiReasoningModes.On, persisted!.Reasoning!.Mode);
        Assert.Equal(AiReasoningEfforts.High, persisted.Reasoning!.Effort);
    }

    [Fact]
    public void Update_WhenGpt51ReasoningIsTurnedOff_ShouldAllowNoneMode()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "gpt-5-1",
            Name = "GPT 5.1",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.1"
        });

        var updated = store.Update("gpt-5-1", new AiModelConfig
        {
            Name = "GPT 5.1",
            Provider = "OpenAI Compatible",
            Model = "gpt-5.1",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.Off,
                Effort = AiReasoningEfforts.Medium
            }
        });

        Assert.NotNull(updated);
        Assert.Equal(AiReasoningModes.Off, updated!.Reasoning!.Mode);
    }

    [Fact]
    public void Update_WhenGpt5ProUsesNonHighEffort_ShouldThrow()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "gpt-5-pro",
            Name = "GPT 5 Pro",
            Provider = "OpenAI Compatible",
            Model = "gpt-5-pro",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.On,
                Effort = AiReasoningEfforts.High
            }
        });

        var ex = Assert.Throws<InvalidOperationException>(() => store.Update("gpt-5-pro", new AiModelConfig
        {
            Name = "GPT 5 Pro",
            Provider = "OpenAI Compatible",
            Model = "gpt-5-pro",
            Reasoning = new AiReasoningSettings
            {
                Mode = AiReasoningModes.On,
                Effort = AiReasoningEfforts.Medium
            }
        }));

        Assert.Contains("仅支持 High 思考强度", ex.Message);
    }

    [Fact]
    public void ResetToDefaults_ShouldReplaceModelsAndDeleteLegacyFile()
    {
        File.WriteAllText(_testLegacyFile, "{\"Provider\":\"LegacyProvider\",\"ApiKey\":\"LegacyKey\",\"Model\":\"LegacyModel\",\"TimeoutSeconds\":30}");

        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "custom-model",
            Name = "Custom Model",
            Provider = "custom-provider",
            ApiKey = "custom-key",
            Model = "custom-model-name"
        });
        store.SetActive("custom-model");

        var resetModels = store.ResetToDefaults();

        Assert.Single(resetModels);
        Assert.Single(store.GetAll());
        var defaultModel = store.GetAll().Single();
        Assert.Equal("model_default", defaultModel.Id);
        Assert.Equal("系统默认模型", defaultModel.Name);
        Assert.Equal("TestProvider", defaultModel.Provider);
        Assert.Equal("TestKey", defaultModel.ApiKey);
        Assert.Equal("TestModel", defaultModel.Model);
        Assert.True(defaultModel.IsActive);
        Assert.False(File.Exists(_testLegacyFile));
        var persistedJson = File.ReadAllText(_testModelsFile);
        Assert.DoesNotContain("TestKey", persistedJson);
        Assert.DoesNotContain("custom-key", persistedJson);
    }

    [Fact]
    public void ResetToDefaults_WhenCommitFails_ShouldKeepCurrentMemoryAndDurableGeneration()
    {
        var faultInjector = new AiPersistenceTestFaultInjector();
        var store = CreateStore(faultInjector);
        store.Add(new AiModelConfig
        {
            Id = "reset-survivor",
            Name = "Reset Survivor",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "reset-survivor-secret"
        });
        store.SetActive("reset-survivor");
        var beforeJson = File.ReadAllText(_testModelsFile);
        faultInjector.FailOnce(
            AiPersistenceStage.ModelCommitStarted,
            static () => new IOException("reset commit fault"));

        var error = Assert.Throws<AiConfigPersistenceException>(() => store.ResetToDefaults());

        Assert.Equal("AI_MODEL_COMMIT_FAILED", error.ErrorCode);
        Assert.Equal("commit", error.Stage);
        Assert.Equal(beforeJson, File.ReadAllText(_testModelsFile));
        Assert.Equal("reset-survivor-secret", store.GetById("reset-survivor")!.ApiKey);
        var restarted = CreateStore();
        Assert.Equal("reset-survivor-secret", restarted.GetById("reset-survivor")!.ApiKey);
        Assert.True(restarted.GetById("reset-survivor")!.IsActive);
    }

    [Fact]
    public void Update_WithExplicitReplaceAndClearApiKey_ShouldApplyKeyOperation()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "key-model",
            Name = "Key Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "old-secret"
        });

        var replaced = store.Update("key-model", new AiModelConfig
        {
            Name = "Key Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "new-secret"
        }, AiApiKeyUpdateMode.Replace);

        Assert.Equal("new-secret", replaced!.ApiKey);

        var cleared = store.Update("key-model", new AiModelConfig
        {
            Name = "Key Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini"
        }, AiApiKeyUpdateMode.Clear);

        Assert.Equal(string.Empty, cleared!.ApiKey);
        Assert.DoesNotContain("new-secret", File.ReadAllText(_testModelsFile));
    }

    [Fact]
    public void SetDefaultForRole_ShouldBindPlannerRoleAndEnableModel()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "planner-model",
            Name = "Planner Model",
            Provider = "OpenAI Compatible",
            Model = "planner",
            IsEnabled = false,
            RoleBindings = new List<string> { AiModelConfig.RoleGeneration },
            Priority = 50
        });

        var ok = store.SetDefaultForRole("planner-model", AiModelConfig.RolePlanner);

        Assert.True(ok);
        var updated = store.GetById("planner-model")!;
        Assert.True(updated.IsEnabled);
        Assert.Contains(AiModelConfig.RolePlanner, updated.RoleBindings!);
        Assert.Equal(AiModelConfig.RolePlanner, updated.ModelRole);
        Assert.Equal(1, updated.Priority);
    }

    [Fact]
    public void Add_ProductizedFields_ShouldPersistAndHydrate()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "product-model",
            Name = "Product Model",
            DisplayName = "Workbench Planner",
            Provider = "OpenAI Compatible",
            Model = "planner",
            ModelRole = AiModelConfig.RoleShadowEval,
            RoleBindings = new List<string> { AiModelConfig.RoleShadowEval },
            Remark = "offline shadow only",
            Priority = 7,
            IsEnabled = true,
            LastTestStatus = "ok",
            LastTestAt = DateTimeOffset.UtcNow,
            LastTestLatencyMs = 42
        });

        var reloaded = CreateStore().GetById("product-model")!;

        Assert.Equal("Workbench Planner", reloaded.DisplayName);
        Assert.Equal(AiModelConfig.RoleShadowEval, reloaded.ModelRole);
        Assert.Contains(AiModelConfig.RoleShadowEval, reloaded.RoleBindings!);
        Assert.Equal("offline shadow only", reloaded.Remark);
        Assert.Equal(7, reloaded.Priority);
        Assert.True(reloaded.IsEnabled);
        Assert.Equal("ok", reloaded.LastTestStatus);
        Assert.Equal(42, reloaded.LastTestLatencyMs);
        Assert.NotNull(reloaded.CreatedAt);
        Assert.NotNull(reloaded.UpdatedAt);
    }

    [Fact]
    public void CandidateResidueCleanupFailure_ShouldBeFailSoftWithoutWeakeningAuthoritativeCandidateFailure()
    {
        var orphanDocument = _testModelsFile + ".orphan.candidate";
        File.WriteAllText(orphanDocument, "orphan");

        var faultInjector = new AiPersistenceTestFaultInjector();
        faultInjector.FailOnce(
            AiPersistenceStage.ModelCandidateCleanupStarted,
            static () => new UnauthorizedAccessException("candidate residue enumeration denied"));

        var store = CreateStore(faultInjector);

        Assert.Single(store.GetAll());
        Assert.True(File.Exists(orphanDocument));

        faultInjector.FailOnce(
            AiPersistenceStage.ModelDocumentPrepared,
            static () => new IOException("authoritative candidate document fault"));
        var error = Assert.Throws<AiConfigPersistenceException>(() => store.Add(new AiModelConfig
        {
            Id = "must-not-activate-after-authority-failure",
            Name = "Must Not Activate After Authority Failure",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "authority-failure-secret"
        }));

        Assert.Equal("AI_MODEL_CANDIDATE_PERSISTENCE_FAILED", error.ErrorCode);
        Assert.Null(store.GetById("must-not-activate-after-authority-failure"));
        Assert.Null(CreateStore().GetById("must-not-activate-after-authority-failure"));
        Assert.False(File.Exists(orphanDocument));
    }

    [Fact]
    public void Add_WhenSecretCandidateWriteFails_ShouldKeepOldMemoryAndDurableGeneration()
    {
        var faultInjector = new AiPersistenceTestFaultInjector();
        var store = CreateStore(faultInjector);
        var beforeJson = File.ReadAllText(_testModelsFile);
        const string secret = "must-never-leak-secret";
        faultInjector.FailOnce(
            AiPersistenceStage.ModelSecretCandidateWrite,
            static () => new UnauthorizedAccessException("secret candidate denied"));

        var error = Assert.Throws<AiConfigPersistenceException>(() => store.Add(new AiModelConfig
        {
            Id = "secret-failure",
            Name = "Secret Failure",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = secret
        }));

        Assert.Equal("AI_MODEL_SECRET_PERSISTENCE_FAILED", error.ErrorCode);
        Assert.Equal("candidate_secrets", error.Stage);
        Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
        Assert.Null(store.GetById("secret-failure"));
        Assert.Equal(beforeJson, File.ReadAllText(_testModelsFile));
        Assert.Null(CreateStore().GetById("secret-failure"));
        Assert.Empty(Directory.EnumerateFiles(_testDir, "*.candidate"));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_testDir, "ai_model_secrets"), ".candidate-*"));
    }

    [Fact]
    public void Add_WhenCandidateDocumentStageFails_ShouldRecoverCompleteOldGeneration()
    {
        var faultInjector = new AiPersistenceTestFaultInjector();
        var store = CreateStore(faultInjector);
        faultInjector.FailOnce(
            AiPersistenceStage.ModelDocumentPrepared,
            static () => new IOException("candidate document fault"));

        var error = Assert.Throws<AiConfigPersistenceException>(() => store.Add(new AiModelConfig
        {
            Id = "candidate-failure",
            Name = "Candidate Failure",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "candidate-secret"
        }));

        Assert.Equal("AI_MODEL_CANDIDATE_PERSISTENCE_FAILED", error.ErrorCode);
        Assert.Null(store.GetById("candidate-failure"));
        Assert.Null(CreateStore().GetById("candidate-failure"));
    }

    [Fact]
    public void Restart_AfterInterruptionBeforeCommit_ShouldKeepOldGenerationAndDiscardResidue()
    {
        var faultInjector = new AiPersistenceTestFaultInjector();
        var store = CreateStore(faultInjector);
        faultInjector.FailOnce(
            AiPersistenceStage.ModelCommitStarted,
            static () => new AiPersistenceInterruptionException("before_model_commit"));

        Assert.Throws<AiPersistenceInterruptionException>(() => store.Add(new AiModelConfig
        {
            Id = "pre-commit-crash",
            Name = "Pre Commit Crash",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "pre-commit-secret"
        }));

        Assert.Null(store.GetById("pre-commit-crash"));
        var restarted = CreateStore();
        Assert.Null(restarted.GetById("pre-commit-crash"));
        Assert.Empty(Directory.EnumerateFiles(_testDir, "ai_models.json.*.candidate"));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_testDir, "ai_model_secrets"), ".candidate-*"));
    }

    [Fact]
    public void Restart_AfterInterruptionAfterCommit_ShouldLoadCompleteNewGeneration()
    {
        var faultInjector = new AiPersistenceTestFaultInjector();
        var store = CreateStore(faultInjector);
        faultInjector.FailOnce(
            AiPersistenceStage.ModelCommitCompleted,
            static () => new AiPersistenceInterruptionException("after_model_commit"));

        Assert.Throws<AiPersistenceInterruptionException>(() => store.Add(new AiModelConfig
        {
            Id = "post-commit-crash",
            Name = "Post Commit Crash",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "post-commit-secret"
        }));

        Assert.Null(store.GetById("post-commit-crash"));
        var restarted = CreateStore();
        var recovered = restarted.GetById("post-commit-crash");
        Assert.NotNull(recovered);
        Assert.Equal("post-commit-secret", recovered!.ApiKey);
    }

    [Fact]
    public async Task ConcurrentMutations_ShouldSerializeCandidateCommitsAndPersistBoth()
    {
        var faultInjector = new AiPersistenceTestFaultInjector();
        var store = CreateStore(faultInjector);
        using var firstCandidateEntered = new ManualResetEventSlim(false);
        using var releaseFirstCandidate = new ManualResetEventSlim(false);
        using var secondMutationStarted = new ManualResetEventSlim(false);
        var candidatePaths = new List<string>();
        var candidateCount = 0;
        faultInjector.SetHandler((stage, _, path) =>
        {
            if (stage != AiPersistenceStage.ModelDocumentPrepared)
            {
                return;
            }

            lock (candidatePaths)
            {
                candidatePaths.Add(path);
            }

            if (Interlocked.Increment(ref candidateCount) == 1)
            {
                firstCandidateEntered.Set();
                Assert.True(releaseFirstCandidate.Wait(TimeSpan.FromSeconds(30)));
            }
        });

        var first = RunOnDedicatedThread(() => store.Add(new AiModelConfig
        {
            Id = "concurrent-a",
            Name = "Concurrent A",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "secret-a"
        }));
        Assert.True(firstCandidateEntered.Wait(TimeSpan.FromSeconds(5)));

        var second = RunOnDedicatedThread(() =>
        {
            secondMutationStarted.Set();
            store.Add(new AiModelConfig
            {
                Id = "concurrent-b",
                Name = "Concurrent B",
                Provider = "OpenAI Compatible",
                Model = "gpt-4o-mini",
                ApiKey = "secret-b"
            });
        });
        Assert.True(secondMutationStarted.Wait(TimeSpan.FromSeconds(5)));
        var completedBeforeRelease = await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(100)));
        Assert.NotSame(second, completedBeforeRelease);

        releaseFirstCandidate.Set();
        await Task.WhenAll(first, second);

        Assert.Equal(2, candidatePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var restarted = CreateStore();
        Assert.Equal("secret-a", restarted.GetById("concurrent-a")!.ApiKey);
        Assert.Equal("secret-b", restarted.GetById("concurrent-b")!.ApiKey);
    }

    [Fact]
    public async Task ConcurrentStoreInstances_ShouldSharePathAuthorityAndReloadDurableGeneration()
    {
        var firstFault = new AiPersistenceTestFaultInjector();
        var firstStore = CreateStore(firstFault);
        var secondStore = CreateStore();
        using var firstCandidateEntered = new ManualResetEventSlim(false);
        using var releaseFirstCandidate = new ManualResetEventSlim(false);
        using var secondMutationStarted = new ManualResetEventSlim(false);
        var blocked = 0;
        firstFault.SetHandler((stage, authority, _) =>
        {
            if (stage == AiPersistenceStage.ModelDocumentPrepared &&
                authority == "ai_models" &&
                Interlocked.Exchange(ref blocked, 1) == 0)
            {
                firstCandidateEntered.Set();
                Assert.True(releaseFirstCandidate.Wait(TimeSpan.FromSeconds(30)));
            }
        });

        var first = RunOnDedicatedThread(() => firstStore.Add(new AiModelConfig
        {
            Id = "cross-instance-one",
            Name = "Cross Instance One",
            ApiKey = "one-key"
        }));
        Assert.True(firstCandidateEntered.Wait(TimeSpan.FromSeconds(5)));
        var second = RunOnDedicatedThread(() =>
        {
            secondMutationStarted.Set();
            secondStore.Add(new AiModelConfig
            {
                Id = "cross-instance-two",
                Name = "Cross Instance Two",
                ApiKey = "two-key"
            });
        });
        Assert.True(secondMutationStarted.Wait(TimeSpan.FromSeconds(5)));
        var completedBeforeRelease = await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(100)));
        Assert.NotSame(second, completedBeforeRelease);

        releaseFirstCandidate.Set();
        await Task.WhenAll(first, second);

        var reloaded = CreateStore();
        Assert.Equal("one-key", reloaded.GetById("cross-instance-one")!.ApiKey);
        Assert.Equal("two-key", reloaded.GetById("cross-instance-two")!.ApiKey);
    }

    [Fact]
    public void AllModelMutationKinds_ShouldPersistThroughOneGenerationAuthority()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "authority-model",
            Name = "Authority Model",
            Provider = "OpenAI Compatible",
            Model = "initial",
            ApiKey = "authority-secret",
            IsEnabled = true
        });
        store.Update("authority-model", new AiModelConfig
        {
            Name = "Authority Model Updated",
            Provider = "OpenAI Compatible",
            Model = "updated",
            IsEnabled = true
        });
        Assert.True(store.SetActive("authority-model"));
        Assert.True(store.SetDefaultForRole("authority-model", AiModelConfig.RolePlanner));
        store.UpdateTestStatus("authority-model", "ok", DateTimeOffset.UtcNow, 17);

        var restarted = CreateStore();
        var persisted = restarted.GetById("authority-model")!;
        Assert.Equal("updated", persisted.Model);
        Assert.True(persisted.IsActive);
        Assert.Contains(AiModelConfig.RolePlanner, persisted.RoleBindings!);
        Assert.Equal("ok", persisted.LastTestStatus);
        Assert.Equal(17, persisted.LastTestLatencyMs);
        Assert.Equal("authority-secret", persisted.ApiKey);

        Assert.True(restarted.Delete("authority-model"));
        Assert.Null(CreateStore().GetById("authority-model"));
    }

    [Fact]
    public void Constructor_WhenActiveGenerationIsCorrupt_ShouldRecoverPreviousCompleteGeneration()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "survives-recovery",
            Name = "Survives Recovery",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "surviving-secret"
        });
        store.Add(new AiModelConfig
        {
            Id = "lost-newer-generation",
            Name = "Lost Newer Generation",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "newer-secret"
        });
        File.WriteAllText(_testModelsFile, "{corrupt-active-generation");

        var recovered = CreateStore();

        Assert.Equal("surviving-secret", recovered.GetById("survives-recovery")!.ApiKey);
        Assert.Null(recovered.GetById("lost-newer-generation"));
        using var document = JsonDocument.Parse(File.ReadAllText(_testModelsFile));
        Assert.Equal(3, document.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void Cleanup_WhenPreviousDocumentIsTemporarilyUnreadable_ShouldPreserveItsSecretsForRecovery()
    {
        var store = CreateStore();
        store.Add(new AiModelConfig
        {
            Id = "previous-recovery-anchor",
            Name = "Previous Recovery Anchor",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "previous-recovery-secret"
        });
        store.Add(new AiModelConfig
        {
            Id = "active-newer-model",
            Name = "Active Newer Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "active-newer-secret"
        });

        var previousPath = _testModelsFile + ".previous";
        using var previousDocument = JsonDocument.Parse(File.ReadAllText(previousPath));
        var previousGenerationId = previousDocument.RootElement.GetProperty("generationId").GetString()!;
        var previousSecretDirectory = Path.Combine(_testDir, "ai_model_secrets", previousGenerationId);
        Assert.True(Directory.Exists(previousSecretDirectory));

        using (File.Open(previousPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Loading the valid active generation triggers residue cleanup while `.previous`
            // is transiently unavailable. Its secret generation must be treated as unknown,
            // not as stale residue.
            _ = CreateStore();
            Assert.True(Directory.Exists(previousSecretDirectory));
        }

        File.WriteAllText(_testModelsFile, "{corrupt-active-after-transient-previous-read");

        var recovered = CreateStore();

        Assert.Equal(
            "previous-recovery-secret",
            recovered.GetById("previous-recovery-anchor")!.ApiKey);
        Assert.Null(recovered.GetById("active-newer-model"));
    }

    [Fact]
    public void Restart_WhenActiveAndPreviousLegacyListsCoexist_ShouldMigrateAuthoritativeActiveList()
    {
        var activeLegacyModel = new AiModelConfig
        {
            Id = "active-legacy-model",
            Name = "Active Legacy Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "active-legacy-secret",
            IsActive = true,
            IsEnabled = true
        };
        var previousLegacyModel = new AiModelConfig
        {
            Id = "previous-legacy-model",
            Name = "Previous Legacy Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "previous-legacy-secret",
            IsActive = true,
            IsEnabled = true
        };
        var legacyJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
        File.WriteAllText(_testModelsFile, JsonSerializer.Serialize(new[] { activeLegacyModel }, legacyJsonOptions));
        File.WriteAllText(_testModelsFile + ".previous", JsonSerializer.Serialize(new[] { previousLegacyModel }, legacyJsonOptions));

        var faultInjector = new AiPersistenceTestFaultInjector();
        faultInjector.FailOnce(
            AiPersistenceStage.ModelCommitStarted,
            static () => new AiPersistenceInterruptionException("before_legacy_migration_commit"));

        Assert.Throws<AiPersistenceInterruptionException>(() => CreateStore(faultInjector));

        var restarted = CreateStore();

        Assert.Equal("active-legacy-secret", restarted.GetById(activeLegacyModel.Id)!.ApiKey);
        Assert.Null(restarted.GetById(previousLegacyModel.Id));
        using var migratedDocument = JsonDocument.Parse(File.ReadAllText(_testModelsFile));
        Assert.Equal(3, migratedDocument.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void Constructor_WhenActiveSecretGenerationIsMissing_ShouldRecoverCompleteLegacyBackup()
    {
        var legacyModel = new AiModelConfig
        {
            Id = "legacy-backup-model",
            Name = "Legacy Backup Model",
            Provider = "OpenAI Compatible",
            Model = "gpt-4o-mini",
            ApiKey = "legacy-backup-secret",
            IsActive = true,
            IsEnabled = true
        };
        File.WriteAllText(
            _testModelsFile + ".previous",
            JsonSerializer.Serialize(new[] { legacyModel }, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));
        File.WriteAllText(
            _testModelsFile,
            JsonSerializer.Serialize(new AiModelGenerationDocument
            {
                GenerationId = "missing-secret-generation",
                Models = new List<AiModelConfig>
                {
                    new()
                    {
                        Id = legacyModel.Id,
                        Name = legacyModel.Name,
                        Provider = legacyModel.Provider,
                        Model = legacyModel.Model,
                        IsActive = true,
                        IsEnabled = true
                    }
                },
                SecretModelIds = new List<string> { legacyModel.Id }
            }, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var recovered = CreateStore();

        Assert.Equal("legacy-backup-secret", recovered.GetById(legacyModel.Id)!.ApiKey);
        using var document = JsonDocument.Parse(File.ReadAllText(_testModelsFile));
        Assert.Equal(3, document.RootElement.GetProperty("schemaVersion").GetInt32());
        var generationId = document.RootElement.GetProperty("generationId").GetString();
        Assert.True(Directory.Exists(Path.Combine(_testDir, "ai_model_secrets", generationId!)));
    }

    [Fact]
    public void Constructor_WhenGenerationIdIsNotCanonicalGuid_ShouldFailWithoutPruningSecretGenerations()
    {
        var secretsRoot = Path.Combine(_testDir, "ai_model_secrets");
        var sentinelGeneration = Guid.NewGuid().ToString("N");
        var sentinelPath = Path.Combine(secretsRoot, sentinelGeneration, "sentinel.dpapi");
        Directory.CreateDirectory(Path.GetDirectoryName(sentinelPath)!);
        File.WriteAllText(sentinelPath, "must-survive-invalid-generation");

        var invalidGenerationIds = new[]
        {
            ".",
            "..",
            "not-a-generation",
            $"nested{Path.DirectorySeparatorChar}generation",
            Path.GetFullPath(_testDir)
        };

        foreach (var invalidGenerationId in invalidGenerationIds)
        {
            File.WriteAllText(
                _testModelsFile,
                JsonSerializer.Serialize(new AiModelGenerationDocument
                {
                    GenerationId = invalidGenerationId,
                    Models = new List<AiModelConfig>
                    {
                        new()
                        {
                            Id = "invalid-generation-model",
                            Name = "Invalid Generation Model",
                            Provider = "OpenAI Compatible",
                            Model = "gpt-4o-mini",
                            IsActive = true,
                            IsEnabled = true
                        }
                    },
                    SecretModelIds = new List<string>()
                }, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true
                }));

            var failure = Assert.Throws<AiConfigPersistenceException>(() => CreateStore());

            Assert.Equal("AI_MODEL_RECOVERY_FAILED", failure.ErrorCode);
            Assert.True(File.Exists(sentinelPath));
            Assert.Equal("must-survive-invalid-generation", File.ReadAllText(sentinelPath));
        }
    }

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
    public void Update_WithoutProviderId_ShouldWriteConnectionThroughToSharedProvider()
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
            Name = "m1",
            Provider = "OpenAI Compatible",
            Model = "m-1",
            BaseUrl = "https://changed/v1",
            TimeoutMs = 120000,
            IsEnabled = true
        });

        Assert.All(
            store.GetAll().Where(m => m.ProviderId == provider.Id),
            m => Assert.Equal("https://changed/v1", m.BaseUrl));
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
    public void Delete_LastModelOfProvider_ShouldRemoveProviderAndItsSecret()
    {
        var store = CreateStore();
        var provider = store.AddProvider(new AiProviderConfig { Name = "P", BaseUrl = "https://a/v1", ApiKey = "orphan-secret" });
        var added = store.AddModelsBatch(provider.Id, new[] { new AiModelConfig { Name = "m", Model = "m-1" } })!;

        Assert.True(store.Delete(added[0].Id));

        Assert.Null(store.GetProviderById(provider.Id));
        Assert.Null(CreateStore().GetProviderById(provider.Id));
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
}
