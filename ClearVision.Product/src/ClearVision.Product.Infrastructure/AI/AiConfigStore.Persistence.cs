// AiConfigStore.Persistence.cs
// AI 配置存储持久化与迁移（Schema V3 + V1/V2/ai_config.json 兼容 + DPAPI 原子代次提交）
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.AI;

internal sealed class AiModelGenerationDocument
{
    public int SchemaVersion { get; set; } = 3;

    public string GenerationId { get; set; } = string.Empty;

    public List<AiProviderConfig> Providers { get; set; } = new();

    public List<AiModelConfig> Models { get; set; } = new();

    public List<string> SecretModelIds { get; set; } = new();

    public List<string> SecretProviderIds { get; set; } = new();
}

internal sealed record AiModelLoadResult(List<AiModelConfig> Models, string GenerationId, List<AiProviderConfig> Providers);

public partial class AiConfigStore
{
    private void TryDeleteLegacyConfigFile()
    {
        try
        {
            if (File.Exists(_legacyConfigFilePath))
                File.Delete(_legacyConfigFilePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AiConfigStore] 删除旧版 ai_config.json 失败: {Message}", ex.Message);
        }
    }

    private AiModelLoadResult LoadOrMigrate(AiGenerationOptions fallback)
    {
        CleanupCandidateResidue();

        if (File.Exists(_modelsFilePath))
        {
            if (TryLoadGenerationDocument(_modelsFilePath, out var active, out var activeError))
            {
                CleanupSecretGenerationResidue(active.GenerationId);
                _logger.LogInformation(
                    "[AiConfigStore] Loaded {Count} AI models from generation {GenerationId}",
                    active.Models.Count,
                    active.GenerationId);
                return active;
            }

            if (TryLoadLegacyModelList(_modelsFilePath, out var legacyModels, out var legacyError))
            {
                var legacyProviders = EnsureProviders(legacyModels, new List<AiProviderConfig>());
                var generationId = PersistGeneration(legacyModels, legacyProviders, "migrate_legacy_model_list");
                CleanupSecretGenerationResidue(generationId);
                _logger.LogInformation(
                    "[AiConfigStore] Migrated {Count} legacy AI models into generation {GenerationId}",
                    legacyModels.Count,
                    generationId);
                return new AiModelLoadResult(legacyModels, generationId, legacyProviders);
            }

            Exception? backupGenerationError = null;
            if (File.Exists(_modelsBackupFilePath) &&
                TryLoadGenerationDocument(_modelsBackupFilePath, out var recovered, out backupGenerationError))
            {
                RestoreBackupDocument();
                CleanupSecretGenerationResidue(recovered.GenerationId);
                _logger.LogWarning(
                    "[AiConfigStore] Recovered AI model generation {GenerationId} from the previous durable document.",
                    recovered.GenerationId);
                return recovered;
            }

            Exception? legacyBackupError = null;
            if (File.Exists(_modelsBackupFilePath) &&
                TryLoadLegacyModelList(_modelsBackupFilePath, out var legacyBackupModels, out legacyBackupError))
            {
                RestoreBackupDocument();
                var legacyBackupProviders = EnsureProviders(legacyBackupModels, new List<AiProviderConfig>());
                var generationId = PersistGeneration(legacyBackupModels, legacyBackupProviders, "recover_legacy_model_backup");
                CleanupSecretGenerationResidue(generationId);
                _logger.LogWarning(
                    "[AiConfigStore] Recovered {Count} AI models from the previous legacy generation into {GenerationId}.",
                    legacyBackupModels.Count,
                    generationId);
                return new AiModelLoadResult(legacyBackupModels, generationId, legacyBackupProviders);
            }

            throw new AiConfigPersistenceException(
                "AI_MODEL_RECOVERY_FAILED",
                "load",
                new AggregateException(
                    activeError ?? new InvalidDataException("Active AI model document is invalid."),
                    legacyError ?? new InvalidDataException("Legacy AI model document is invalid."),
                    backupGenerationError ?? new InvalidDataException("Previous AI model generation is invalid."),
                    legacyBackupError ?? new InvalidDataException("Previous legacy AI model document is invalid.")));
        }

        if (File.Exists(_legacyConfigFilePath))
        {
            try
            {
                var json = File.ReadAllText(_legacyConfigFilePath);
                var legacy = JsonSerializer.Deserialize<AiGenerationOptions>(json, JsonOptions)
                    ?? throw new JsonException("Legacy AI configuration deserialized to null.");
                _logger.LogInformation("[AiConfigStore] Migrating legacy ai_config.json");
                var protocol = AiModelConfig.NormalizeProtocol(null, legacy.Provider);
                var migrated = new AiModelConfig
                {
                    Id = "model_migrated",
                    Name = "系统默认模型",
                    DisplayName = "Legacy default model",
                    Provider = legacy.Provider,
                    Protocol = protocol,
                    WireApi = AiModelConfig.NormalizeWireApi(legacy.WireApi),
                    AuthMode = AiModelConfig.NormalizeAuthMode(null, protocol),
                    ApiKey = legacy.ApiKey,
                    Model = legacy.Model,
                    BaseUrl = legacy.BaseUrl,
                    TimeoutMs = legacy.TimeoutSeconds * 1000,
                    RoleBindings = new List<string> { AiModelConfig.RoleGeneration },
                    ModelRole = AiModelConfig.RoleGeneration,
                    Priority = 100,
                    Capabilities = AiModelCapabilities.Infer(legacy.Provider, legacy.Model),
                    Reasoning = new AiReasoningSettings(),
                    IsActive = true,
                    IsEnabled = true
                };
                migrated.NormalizeAdvancedFields();

                var models = new List<AiModelConfig> { migrated };
                var migratedProviders = EnsureProviders(models, new List<AiProviderConfig>());
                var generationId = PersistGeneration(models, migratedProviders, "migrate_legacy_config");
                TryDeleteLegacyConfigFile();
                CleanupSecretGenerationResidue(generationId);
                return new AiModelLoadResult(models, generationId, migratedProviders);
            }
            catch (AiConfigPersistenceException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AiConfigPersistenceException("AI_MODEL_MIGRATION_FAILED", "migration", ex);
            }
        }

        _logger.LogInformation("[AiConfigStore] Initializing AI models from appsettings defaults");
        var result = CreateDefaultModels(fallback);
        var initialProviders = EnsureProviders(result, new List<AiProviderConfig>());
        var initialGenerationId = PersistGeneration(result, initialProviders, "initialize");
        CleanupSecretGenerationResidue(initialGenerationId);
        return new AiModelLoadResult(result, initialGenerationId, initialProviders);
    }

    private static List<AiProviderConfig> EnsureProviders(List<AiModelConfig> models, List<AiProviderConfig> providers)
    {
        var byId = new Dictionary<string, AiProviderConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (string.IsNullOrWhiteSpace(provider.Id))
                provider.Id = $"provider_{Guid.NewGuid():N}";
            byId[provider.Id] = provider;
        }

        var byFingerprint = new Dictionary<string, AiProviderConfig>(StringComparer.Ordinal);
        foreach (var model in models)
        {
            if (!string.IsNullOrWhiteSpace(model.ProviderId) && byId.TryGetValue(model.ProviderId, out var owner))
            {
                owner.ApplyTo(model);
                continue;
            }

            var derived = AiProviderConfig.FromModel(model);
            var fingerprint = derived.Fingerprint();
            if (!byFingerprint.TryGetValue(fingerprint, out owner))
            {
                var deterministicId = $"provider_{model.Id}";
                if (!byId.ContainsKey(deterministicId))
                    derived.Id = deterministicId;

                owner = derived;
                providers.Add(owner);
                byId[owner.Id] = owner;
                byFingerprint[fingerprint] = owner;
            }

            owner.ApplyTo(model);
        }

        return providers;
    }

    private static void EnsureOneActive(List<AiModelConfig> models)
    {
        if (models.Count == 0 || models.Any(x => x.IsActive))
            return;

        var preferred = models.FirstOrDefault(x => x.IsEnabled) ?? models[0];
        preferred.IsActive = true;
    }

    private static void EnsureUniqueModelIds(List<AiModelConfig> models)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            if (string.IsNullOrWhiteSpace(model.Id) || seen.Contains(model.Id))
                model.Id = $"model_{Guid.NewGuid():N}";
            seen.Add(model.Id);
        }
    }

    private static void EnsureCapabilities(List<AiModelConfig> models)
    {
        foreach (var model in models)
        {
            model.Capabilities = (model.Capabilities?.Clone() ?? AiModelCapabilities.Infer(model.Provider, model.Model)).Normalize();
            model.Reasoning = (model.Reasoning?.Clone() ?? new AiReasoningSettings()).Normalize();
        }
    }

    private static void EnsureAdvancedFields(List<AiModelConfig> models)
    {
        foreach (var model in models)
            model.NormalizeAdvancedFields();
    }

    private static void StampNewModel(AiModelConfig model)
    {
        var now = DateTimeOffset.UtcNow;
        model.CreatedAt ??= now;
        model.UpdatedAt = now;
        model.LastTestStatus = string.IsNullOrWhiteSpace(model.LastTestStatus)
            ? "untested"
            : model.LastTestStatus.Trim().ToLowerInvariant();
        model.NormalizeAdvancedFields();
    }

    private void CommitAndActivateCandidateLocked(
        List<AiModelConfig> candidateModels,
        string operation,
        List<AiProviderConfig>? candidateProviders = null)
    {
        var providers = candidateProviders ?? _providers.Select(x => x.Clone()).ToList();
        EnsureProviders(candidateModels, providers);
        var durableGenerationId = PersistGeneration(candidateModels, providers, operation);
        _models = candidateModels.Select(CloneModel).ToList();
        _providers = providers.Select(x => x.Clone()).ToList();
        CleanupSecretGenerationResidue(durableGenerationId);
    }

    private void ReloadAuthoritativeModelsLocked()
    {
        var loaded = LoadOrMigrate(_initialOptions);
        _models = loaded.Models;
        _providers = loaded.Providers;
    }

    private string PersistGeneration(
        IReadOnlyList<AiModelConfig> models,
        IReadOnlyList<AiProviderConfig> providers,
        string operation)
    {
        var generationId = Guid.NewGuid().ToString("N");
        var candidateSecretDirectory = Path.Combine(_secretsRoot, $".candidate-{generationId}");
        var finalSecretDirectory = Path.Combine(_secretsRoot, generationId);
        var candidateDocumentPath = $"{_modelsFilePath}.{generationId}.candidate";
        var stage = "candidate_start";
        var committed = false;
        var interrupted = false;

        try
        {
            Directory.CreateDirectory(candidateSecretDirectory);
            _faultInjector.OnStage(AiPersistenceStage.ModelCandidateStarted, "ai_models", candidateSecretDirectory);

            stage = "candidate_secrets";
            var candidateSecretStore = new DpapiFileAiApiKeySecretStore(candidateSecretDirectory);
            var secretProviderIds = new List<string>();
            foreach (var provider in providers.Where(item => !string.IsNullOrWhiteSpace(item.ApiKey)))
            {
                _faultInjector.OnStage(AiPersistenceStage.ModelSecretCandidateWrite, "ai_models", candidateSecretDirectory);
                candidateSecretStore.Save(provider.Id, provider.ApiKey);
                secretProviderIds.Add(provider.Id);
            }

            _faultInjector.OnStage(AiPersistenceStage.ModelSecretsPrepared, "ai_models", candidateSecretDirectory);

            stage = "candidate_document";
            var document = new AiModelGenerationDocument
            {
                SchemaVersion = 3,
                GenerationId = generationId,
                Providers = providers.Select(item =>
                {
                    var clone = item.Clone();
                    clone.ApiKey = string.Empty;
                    return clone;
                }).ToList(),
                Models = models.Select(CloneModelForPersistence).ToList(),
                SecretModelIds = new List<string>(),
                SecretProviderIds = secretProviderIds
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
            var json = JsonSerializer.Serialize(document, JsonOptions);
            AiPersistenceFileOperations.WriteAllTextDurable(candidateDocumentPath, json);
            _faultInjector.OnStage(AiPersistenceStage.ModelDocumentPrepared, "ai_models", candidateDocumentPath);

            Directory.Move(candidateSecretDirectory, finalSecretDirectory);

            stage = "commit";
            _faultInjector.OnStage(AiPersistenceStage.ModelCommitStarted, "ai_models", _modelsFilePath);
            AiPersistenceFileOperations.CommitCandidate(candidateDocumentPath, _modelsFilePath, _modelsBackupFilePath);
            committed = true;
            _faultInjector.OnStage(AiPersistenceStage.ModelCommitCompleted, "ai_models", _modelsFilePath);

            return generationId;
        }
        catch (AiPersistenceInterruptionException)
        {
            interrupted = true;
            throw;
        }
        catch (Exception ex)
        {
            if (committed)
            {
                _logger.LogWarning(
                    ex,
                    "[AiConfigStore] Post-commit observation failed for generation {GenerationId}; the durable commit remains authoritative.",
                    generationId);
                return generationId;
            }

            var errorCode = stage == "candidate_secrets"
                ? "AI_MODEL_SECRET_PERSISTENCE_FAILED"
                : stage == "commit"
                    ? "AI_MODEL_COMMIT_FAILED"
                    : "AI_MODEL_CANDIDATE_PERSISTENCE_FAILED";
            _logger.LogError(ex, "[AiConfigStore] Durable model mutation failed at stage {Stage} during {Operation}.", stage, operation);
            throw new AiConfigPersistenceException(errorCode, stage, ex);
        }
        finally
        {
            if (!committed && !interrupted)
            {
                AiPersistenceFileOperations.TryDeleteFile(candidateDocumentPath);
                AiPersistenceFileOperations.TryDeleteDirectory(candidateSecretDirectory);
                AiPersistenceFileOperations.TryDeleteDirectory(finalSecretDirectory);
            }
        }
    }

    private bool TryLoadGenerationDocument(string documentPath, out AiModelLoadResult result, out Exception? error)
    {
        try
        {
            var json = File.ReadAllText(documentPath);
            var document = JsonSerializer.Deserialize<AiModelGenerationDocument>(json, JsonOptions)
                ?? throw new JsonException("AI model generation document deserialized to null.");
            var isV3 = document.SchemaVersion == 3;
            if ((document.SchemaVersion != 2 && !isV3) ||
                document.Models == null ||
                (!isV3 && document.Models.Count == 0) ||
                (isV3
                    ? document.SecretProviderIds == null || document.Providers == null
                    : document.SecretModelIds == null))
            {
                throw new InvalidDataException("AI model generation document is incomplete.");
            }

            var generationId = NormalizeGenerationId(document.GenerationId);
            var secretDirectory = ResolveSecretGenerationDirectory(generationId);
            if (!Directory.Exists(secretDirectory))
                throw new DirectoryNotFoundException("The referenced AI secret generation is unavailable.");

            if ((File.GetAttributes(secretDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The referenced AI secret generation directory is not authoritative.");

            EnsureUniqueModelIds(document.Models);
            EnsureOneActive(document.Models);

            var providers = isV3 ? document.Providers! : new List<AiProviderConfig>();
            var ownerIds = (isV3
                    ? providers.Select(provider => provider.Id)
                    : document.Models.Select(model => model.Id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var secretIds = (isV3 ? document.SecretProviderIds! : document.SecretModelIds)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!secretIds.IsSubsetOf(ownerIds))
                throw new InvalidDataException("The AI secret generation references an unknown model.");

            var secretStore = new DpapiFileAiApiKeySecretStore(secretDirectory);
            string ReadSecret(string ownerId)
            {
                if (!secretIds.Contains(ownerId))
                    return string.Empty;
                if (!secretStore.TryRead(ownerId, out var apiKey))
                    throw new InvalidDataException("The referenced AI secret generation is incomplete.");
                return apiKey;
            }

            if (isV3)
            {
                var providerIds = providers.Select(provider => provider.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (document.Models.Any(model => string.IsNullOrWhiteSpace(model.ProviderId) || !providerIds.Contains(model.ProviderId)))
                    throw new InvalidDataException("An AI model references an unknown provider.");

                foreach (var provider in providers)
                {
                    provider.ApiKey = ReadSecret(provider.Id);
                    provider.Normalize();
                }
            }
            else
            {
                foreach (var model in document.Models)
                    model.ApiKey = ReadSecret(model.Id);
            }

            EnsureProviders(document.Models, providers);
            EnsureCapabilities(document.Models);
            EnsureAdvancedFields(document.Models);

            result = new AiModelLoadResult(document.Models, generationId, providers);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            result = new AiModelLoadResult(new List<AiModelConfig>(), string.Empty, new List<AiProviderConfig>());
            error = ex;
            return false;
        }
    }

    private static string NormalizeGenerationId(string? generationId)
    {
        if (string.IsNullOrWhiteSpace(generationId) || !Guid.TryParseExact(generationId.Trim(), "N", out var parsed))
            throw new InvalidDataException("AI model generation identifier is invalid.");
        return parsed.ToString("N");
    }

    private string ResolveSecretGenerationDirectory(string generationId)
    {
        var canonicalRoot = Path.GetFullPath(_secretsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(canonicalRoot, generationId));
        var requiredPrefix = canonicalRoot + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AI model secret generation path escaped its authority root.");
        return candidate;
    }

    private bool TryLoadLegacyModelList(string documentPath, out List<AiModelConfig> models, out Exception? error)
    {
        try
        {
            var json = File.ReadAllText(documentPath);
            models = JsonSerializer.Deserialize<List<AiModelConfig>>(json, JsonOptions)
                ?? throw new JsonException("Legacy AI model list deserialized to null.");
            if (models.Count == 0)
                throw new InvalidDataException("Legacy AI model list is empty.");

            EnsureUniqueModelIds(models);
            EnsureOneActive(models);
            EnsureCapabilities(models);
            EnsureAdvancedFields(models);

            var legacySecretStore = new DpapiFileAiApiKeySecretStore(_secretsRoot);
            foreach (var model in models.Where(model => string.IsNullOrWhiteSpace(model.ApiKey)))
            {
                if (legacySecretStore.TryRead(model.Id, out var apiKey))
                    model.ApiKey = apiKey;
            }

            error = null;
            return true;
        }
        catch (Exception ex)
        {
            models = new List<AiModelConfig>();
            error = ex;
            return false;
        }
    }

    private void RestoreBackupDocument()
    {
        var candidatePath = $"{_modelsFilePath}.{Guid.NewGuid():N}.recovery.candidate";
        try
        {
            AiPersistenceFileOperations.WriteAllTextDurable(candidatePath, File.ReadAllText(_modelsBackupFilePath));
            File.Move(candidatePath, _modelsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            throw new AiConfigPersistenceException("AI_MODEL_RECOVERY_COMMIT_FAILED", "recovery", ex);
        }
        finally
        {
            AiPersistenceFileOperations.TryDeleteFile(candidatePath);
        }
    }

    private void CleanupCandidateResidue()
    {
        try
        {
            var storageDirectory = Path.GetDirectoryName(_modelsFilePath)!;
            _faultInjector.OnStage(AiPersistenceStage.ModelCandidateCleanupStarted, "ai_models", storageDirectory);
            foreach (var path in Directory.EnumerateFiles(storageDirectory, "ai_models.json.*.candidate"))
                AiPersistenceFileOperations.TryDeleteFile(path);

            if (!Directory.Exists(_secretsRoot))
                return;

            foreach (var path in Directory.EnumerateDirectories(_secretsRoot, ".candidate-*"))
                AiPersistenceFileOperations.TryDeleteDirectory(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AiConfigStore] Non-authoritative AI model candidate cleanup will be retried.");
        }
    }

    private void CleanupSecretGenerationResidue(string activeGenerationId)
    {
        try
        {
            _faultInjector.OnStage(AiPersistenceStage.CleanupStarted, "ai_models", _secretsRoot);
            string? backupGenerationId = null;
            if (File.Exists(_modelsBackupFilePath))
            {
                if (TryLoadGenerationDocument(_modelsBackupFilePath, out var backup, out var backupGenerationError))
                {
                    backupGenerationId = backup.GenerationId;
                }
                else if (!TryLoadLegacyModelList(_modelsBackupFilePath, out _, out var legacyBackupError))
                {
                    _logger.LogWarning(
                        new AggregateException(
                            backupGenerationError ?? new InvalidDataException("Previous AI model generation is not readable."),
                            legacyBackupError ?? new InvalidDataException("Previous legacy AI model document is not readable.")),
                        "[AiConfigStore] Deferred secret generation cleanup because the previous AI model document could not be verified.");
                    return;
                }
            }

            foreach (var path in Directory.EnumerateDirectories(_secretsRoot))
            {
                var name = Path.GetFileName(path);
                if (name.Equals(activeGenerationId, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(backupGenerationId) &&
                     name.Equals(backupGenerationId, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                AiPersistenceFileOperations.TryDeleteDirectory(path);
            }

            if (!string.IsNullOrWhiteSpace(backupGenerationId))
            {
                foreach (var legacySecretPath in Directory.EnumerateFiles(_secretsRoot, "*.dpapi"))
                    AiPersistenceFileOperations.TryDeleteFile(legacySecretPath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AiConfigStore] Non-authoritative AI model generation cleanup will be retried.");
        }
    }
}
