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
public class AiConfigStoreDurabilityTests : AiConfigStoreTestBase
{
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
        using var secondMutationCompleted = new ManualResetEventSlim(false);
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
        try
        {
            Assert.True(firstCandidateEntered.Wait(TimeSpan.FromSeconds(5)));

            var second = RunOnDedicatedThread(() =>
            {
                secondMutationStarted.Set();
                try
                {
                    store.Add(new AiModelConfig
                    {
                        Id = "concurrent-b",
                        Name = "Concurrent B",
                        Provider = "OpenAI Compatible",
                        Model = "gpt-4o-mini",
                        ApiKey = "secret-b"
                    });
                }
                finally
                {
                    secondMutationCompleted.Set();
                }
            });
            Assert.True(secondMutationStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(secondMutationCompleted.Wait(TimeSpan.FromMilliseconds(100)));

            releaseFirstCandidate.Set();
            await Task.WhenAll(first, second);
        }
        finally
        {
            releaseFirstCandidate.Set();
        }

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
        using var secondMutationCompleted = new ManualResetEventSlim(false);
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
        try
        {
            Assert.True(firstCandidateEntered.Wait(TimeSpan.FromSeconds(5)));
            var second = RunOnDedicatedThread(() =>
            {
                secondMutationStarted.Set();
                try
                {
                    secondStore.Add(new AiModelConfig
                    {
                        Id = "cross-instance-two",
                        Name = "Cross Instance Two",
                        ApiKey = "two-key"
                    });
                }
                finally
                {
                    secondMutationCompleted.Set();
                }
            });
            Assert.True(secondMutationStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(secondMutationCompleted.Wait(TimeSpan.FromMilliseconds(100)));

            releaseFirstCandidate.Set();
            await Task.WhenAll(first, second);
        }
        finally
        {
            releaseFirstCandidate.Set();
        }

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

}
