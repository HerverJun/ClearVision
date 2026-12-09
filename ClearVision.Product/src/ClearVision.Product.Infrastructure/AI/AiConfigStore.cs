// AiConfigStore.cs
// AI 配置存储
// 负责 AI 配置的读取、写入与默认值管理
// 作者：蘅芜君
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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

/// <summary>
/// Runtime store for AI model profiles.
/// Persists models to ai_models.json and migrates old ai_config.json on first load.
/// </summary>
public class AiConfigStore
{
    private readonly Microsoft.Extensions.Logging.ILogger<AiConfigStore> _logger;
    private readonly object _lock;
    private List<AiModelConfig> _models = new();
    private List<AiProviderConfig> _providers = new();
    private readonly AiGenerationOptions _initialOptions;
    private readonly string _modelsFilePath;
    private readonly string _modelsBackupFilePath;
    private readonly string _legacyConfigFilePath;
    private readonly string _secretsRoot;
    private readonly IAiPersistenceFaultInjector _faultInjector;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static string SanitizeLogValue(string? value)
    {
        return string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    public AiConfigStore(IOptions<AiGenerationOptions> initialOptions, Microsoft.Extensions.Logging.ILogger<AiConfigStore> logger)
        : this(initialOptions, logger, AppContext.BaseDirectory)
    {
    }

    public AiConfigStore(
        IOptions<AiGenerationOptions> initialOptions,
        Microsoft.Extensions.Logging.ILogger<AiConfigStore> logger,
        string storageDirectory)
        : this(initialOptions, logger, storageDirectory, null)
    {
    }

    internal AiConfigStore(
        IOptions<AiGenerationOptions> initialOptions,
        Microsoft.Extensions.Logging.ILogger<AiConfigStore> logger,
        string storageDirectory,
        IAiPersistenceFaultInjector? faultInjector)
    {
        _logger = logger;
        _initialOptions = CloneOptions(initialOptions.Value);
        if (string.IsNullOrWhiteSpace(storageDirectory))
            throw new ArgumentException("Storage directory must not be empty.", nameof(storageDirectory));

        Directory.CreateDirectory(storageDirectory);
        _modelsFilePath = Path.Combine(storageDirectory, "ai_models.json");
        _modelsBackupFilePath = _modelsFilePath + ".previous";
        _lock = AiPersistenceFileOperations.GetMutationGate(_modelsFilePath);
        _legacyConfigFilePath = Path.Combine(storageDirectory, "ai_config.json");
        _secretsRoot = Path.Combine(storageDirectory, "ai_model_secrets");
        _faultInjector = faultInjector ?? NoOpAiPersistenceFaultInjector.Instance;
        Directory.CreateDirectory(_secretsRoot);

        lock (_lock)
        {
            var loaded = LoadOrMigrate(_initialOptions);
            _models = loaded.Models;
            _providers = loaded.Providers;
        }
    }

    public List<AiModelConfig> GetAll()
    {
        lock (_lock)
        {
            return _models.Select(CloneModel).ToList();
        }
    }

    public AiModelConfig? GetById(string id)
    {
        lock (_lock)
        {
            var model = _models.FirstOrDefault(x => x.Id == id);
            return model == null ? null : CloneModel(model);
        }
    }

    /// <summary>
    /// Legacy compatibility helper. Returns active model as generation options.
    /// </summary>
    public AiGenerationOptions Get()
    {
        lock (_lock)
        {
            var active = _models.FirstOrDefault(x => x.IsActive && x.IsEnabled) ??
                         _models.FirstOrDefault(x => x.IsEnabled) ??
                         _models.FirstOrDefault();
            if (active == null)
                throw new InvalidOperationException("没有可用的 AI 模型配置");

            return active.ToGenerationOptions();
        }
    }

    public AiModelConfig Add(AiModelConfig model)
    {
        AiModelConfig committed;
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var candidateModel = CloneModel(model);
            if (string.IsNullOrWhiteSpace(candidateModel.Id))
            {
                candidateModel.Id = $"model_{Guid.NewGuid():N}";
            }

            if (candidateModels.Any(x => string.Equals(x.Id, candidateModel.Id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"AI model id already exists: {candidateModel.Id}");
            }

            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            if (!string.IsNullOrWhiteSpace(candidateModel.ProviderId))
            {
                var target = candidateProviders.FirstOrDefault(p =>
                        string.Equals(p.Id, candidateModel.ProviderId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"服务商 {candidateModel.ProviderId} 不存在。");
                EnsureProviderConnectionNotConflicting(candidateModel.BaseUrl, target.BaseUrl);
                target.ApplyTo(candidateModel);
            }

            StampNewModel(candidateModel);
            candidateModel.ValidateReasoningConfiguration();
            candidateModel.Capabilities = (candidateModel.Capabilities?.Clone() ?? AiModelCapabilities.Infer(candidateModel.Provider, candidateModel.Model)).Normalize();

            if (candidateModels.Count == 0)
                candidateModel.IsActive = true;

            candidateModels.Add(candidateModel);
            CommitAndActivateCandidateLocked(candidateModels, "add", candidateProviders);
            committed = CloneModel(candidateModel);
        }

        model.Id = committed.Id;
        _logger.LogInformation("[AiConfigStore] 新增模型: {Name} ({Id})", SanitizeLogValue(committed.Name), SanitizeLogValue(committed.Id));
        return committed;
    }

    /// <summary>
    /// Update model by id. Empty/null ApiKey preserves existing key.
    /// </summary>
    public AiModelConfig? Update(string id, AiModelConfig updated)
    {
        return Update(id, updated, AiApiKeyUpdateMode.Keep, updateIsEnabled: true);
    }

    public AiModelConfig? Update(
        string id,
        AiModelConfig updated,
        AiApiKeyUpdateMode apiKeyUpdateMode,
        bool updateIsEnabled = true)
    {
        AiModelConfig? committed;
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var index = candidateModels.FindIndex(x => x.Id == id);
            if (index < 0)
                return null;

            var candidate = CloneModel(candidateModels[index]);
            ApplyUpdatedValues(candidate, updated, apiKeyUpdateMode, updateIsEnabled);
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            if (!string.IsNullOrWhiteSpace(updated.ProviderId))
            {
                // 显式指定服务商：不允许同时携带与该服务商冲突的连接地址，避免静默丢弃。
                var target = candidateProviders.FirstOrDefault(p =>
                        string.Equals(p.Id, updated.ProviderId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"服务商 {updated.ProviderId} 不存在。");
                EnsureProviderConnectionNotConflicting(updated.BaseUrl, target.BaseUrl);
                target.ApplyTo(candidate);
            }
            else
            {
                // 旧接口：把连接字段写穿到所属服务商（同服务商的其它模型随之同步）。
                var owner = candidateProviders.FirstOrDefault(p => p.Id == candidate.ProviderId);
                if (owner != null)
                {
                    owner.Provider = candidate.Provider;
                    owner.Protocol = candidate.Protocol;
                    owner.BaseUrl = candidate.BaseUrl;
                    owner.AuthMode = candidate.AuthMode;
                    owner.AuthHeaderName = candidate.AuthHeaderName;
                    owner.ApiKey = candidate.ApiKey;
                    owner.ExtraHeaders = CloneStringDictionary(candidate.ExtraHeaders);
                    owner.ExtraQuery = CloneStringDictionary(candidate.ExtraQuery);
                    owner.ExtraBody = CloneJsonDictionary(candidate.ExtraBody);
                    owner.UpdatedAt = DateTimeOffset.UtcNow;
                    owner.Normalize();
                    owner.ApplyTo(candidate);
                }
            }

            candidate.UpdatedAt = DateTimeOffset.UtcNow;
            candidate.ValidateReasoningConfiguration();
            candidate.NormalizeAdvancedFields();
            candidateModels[index] = candidate;
            CommitAndActivateCandidateLocked(candidateModels, "update", candidateProviders);
            committed = CloneModel(candidate);
        }

        _logger.LogInformation("[AiConfigStore] 更新模型: {Name} ({Id})", SanitizeLogValue(updated.Name), SanitizeLogValue(id));
        return committed;
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            if (candidateModels.Count <= 1)
                throw new InvalidOperationException("至少需保留一个模型配置");

            var removedProviderId = candidateModels.FirstOrDefault(x => x.Id == id)?.ProviderId;
            var removed = candidateModels.RemoveAll(x => x.Id == id);
            if (removed == 0)
                return false;

            // 删除服务商的最后一个模型时一并删除服务商及其密钥，避免遗留无人引用的 Key。
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            if (!string.IsNullOrWhiteSpace(removedProviderId) &&
                !candidateModels.Any(x => x.ProviderId == removedProviderId))
            {
                candidateProviders.RemoveAll(x => x.Id == removedProviderId);
            }

            if (!candidateModels.Any(x => x.IsActive) && candidateModels.Count > 0)
            {
                candidateModels[0].IsActive = true;
            }

            CommitAndActivateCandidateLocked(candidateModels, "delete", candidateProviders);
        }

        _logger.LogInformation("[AiConfigStore] 删除模型: {Id}", SanitizeLogValue(id));
        return true;
    }

    public bool SetActive(string id)
    {
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var target = candidateModels.FirstOrDefault(x => x.Id == id);
            if (target == null)
                return false;

            foreach (var model in candidateModels)
                model.IsActive = model.Id == id;
            target.IsEnabled = true;
            target.UpdatedAt = DateTimeOffset.UtcNow;

            CommitAndActivateCandidateLocked(candidateModels, "activate");
        }

        _logger.LogInformation("[AiConfigStore] 激活模型切换为: {Id}", SanitizeLogValue(id));
        return true;
    }

    public bool SetDefaultForRole(string id, string role)
    {
        var normalizedRole = AiModelConfig.NormalizeRoleName(role);
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var target = candidateModels.FirstOrDefault(x => x.Id == id);
            if (target == null)
                return false;

            foreach (var model in candidateModels)
            {
                model.RoleBindings = AiModelConfig
                    .NormalizeRoleBindings(model.RoleBindings)
                    .Where(item => !string.Equals(item, normalizedRole, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (model.RoleBindings.Count == 0)
                {
                    model.RoleBindings.Add(AiModelConfig.RoleGeneration);
                }

                model.ModelRole = model.RoleBindings.FirstOrDefault() ?? AiModelConfig.RoleGeneration;
                model.UpdatedAt = DateTimeOffset.UtcNow;
            }

            target.RoleBindings = AiModelConfig.NormalizeRoleBindings(target.RoleBindings);
            if (!target.RoleBindings.Contains(normalizedRole, StringComparer.OrdinalIgnoreCase))
            {
                target.RoleBindings.Insert(0, normalizedRole);
            }

            target.ModelRole = normalizedRole;
            target.Priority = Math.Min(target.Priority ?? 100, 1);
            target.IsEnabled = true;
            target.UpdatedAt = DateTimeOffset.UtcNow;
            target.NormalizeAdvancedFields();

            CommitAndActivateCandidateLocked(candidateModels, "set_default_role");
        }

        _logger.LogInformation("[AiConfigStore] Set default model role {Role}: {Id}", SanitizeLogValue(normalizedRole), SanitizeLogValue(id));
        return true;
    }

    public AiModelConfig? UpdateTestStatus(
        string id,
        string status,
        DateTimeOffset testedAt,
        int? latencyMs)
    {
        AiModelConfig? committed;
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var model = candidateModels.FirstOrDefault(x => x.Id == id);
            if (model == null)
                return null;

            model.LastTestStatus = string.IsNullOrWhiteSpace(status) ? "untested" : status.Trim().ToLowerInvariant();
            model.LastTestAt = testedAt;
            model.LastTestLatencyMs = latencyMs;
            model.UpdatedAt = DateTimeOffset.UtcNow;
            model.NormalizeAdvancedFields();
            CommitAndActivateCandidateLocked(candidateModels, "update_test_status");
            committed = CloneModel(model);
        }

        return committed;
    }

    public List<AiModelConfig> ResetToDefaults()
    {
        List<AiModelConfig> resetModels;
        lock (_lock)
        {
            var candidateModels = CreateDefaultModels(_initialOptions);
            CommitAndActivateCandidateLocked(candidateModels, "reset", new List<AiProviderConfig>());
            resetModels = candidateModels.Select(CloneModel).ToList();
        }

        try
        {
            if (File.Exists(_legacyConfigFilePath))
            {
                File.Delete(_legacyConfigFilePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AiConfigStore] 删除旧版 ai_config.json 失败: {Message}", ex.Message);
        }

        _logger.LogInformation("[AiConfigStore] AI 模型配置已重置为默认值");
        return resetModels;
    }

    private void TryDeleteLegacyConfigFile()
    {
        try
        {
            if (File.Exists(_legacyConfigFilePath))
            {
                File.Delete(_legacyConfigFilePath);
            }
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
                // Restore the complete legacy generation first. If migration is interrupted,
                // restart can still read this active legacy document and retry safely.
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
                var migrated = new AiModelConfig
                {
                    Id = "model_migrated",
                    Name = "系统默认模型",
                    DisplayName = "Legacy default model",
                    Provider = legacy.Provider,
                    Protocol = AiModelConfig.NormalizeProtocol(null, legacy.Provider),
                    WireApi = AiModelConfig.NormalizeWireApi(legacy.WireApi),
                    AuthMode = AiModelConfig.NormalizeAuthMode(null, AiModelConfig.NormalizeProtocol(null, legacy.Provider)),
                    ApiKey = legacy.ApiKey,
                    Model = legacy.Model,
                    BaseUrl = legacy.BaseUrl,
                    TimeoutMs = legacy.TimeoutSeconds * 1000,
                    RoleBindings = new List<string> { AiModelConfig.RoleGeneration, AiModelConfig.RolePlanner },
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

    public List<AiProviderConfig> GetProviders()
    {
        lock (_lock)
        {
            return _providers.Select(x => x.Clone()).ToList();
        }
    }

    public AiProviderConfig? GetProviderById(string id)
    {
        lock (_lock)
        {
            return _providers.FirstOrDefault(x => x.Id == id)?.Clone();
        }
    }

    public AiProviderConfig AddProvider(AiProviderConfig provider)
    {
        AiProviderConfig committed;
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            var candidate = provider.Clone();
            if (string.IsNullOrWhiteSpace(candidate.Id))
            {
                candidate.Id = $"provider_{Guid.NewGuid():N}";
            }

            if (candidateProviders.Any(x => string.Equals(x.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"AI provider id already exists: {candidate.Id}");
            }

            var now = DateTimeOffset.UtcNow;
            candidate.CreatedAt = now;
            candidate.UpdatedAt = now;
            candidate.Normalize();
            candidateProviders.Add(candidate);
            CommitAndActivateCandidateLocked(candidateModels, "add_provider", candidateProviders);
            committed = candidate.Clone();
        }

        _logger.LogInformation("[AiConfigStore] 新增服务商: {Id}", SanitizeLogValue(committed.Id));
        return committed;
    }

    public AiProviderConfig? UpdateProvider(string id, AiProviderConfig updated, AiApiKeyUpdateMode apiKeyUpdateMode)
    {
        AiProviderConfig committed;
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            var target = candidateProviders.FirstOrDefault(x => x.Id == id);
            if (target == null)
                return null;

            var updatedProtocol = string.IsNullOrWhiteSpace(updated.Protocol) ? null : updated.Protocol.Trim();
            var updatedAuthMode = string.IsNullOrWhiteSpace(updated.AuthMode) ? null : updated.AuthMode.Trim();
            var updatedAuthHeaderName = string.IsNullOrWhiteSpace(updated.AuthHeaderName) ? null : updated.AuthHeaderName.Trim();
            var protocolChanged = updatedProtocol != null &&
                !string.Equals(updatedProtocol, target.Protocol, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(updated.Name))
                target.Name = updated.Name.Trim();
            if (!string.IsNullOrWhiteSpace(updated.Provider))
                target.Provider = updated.Provider.Trim();
            if (updatedProtocol != null)
                target.Protocol = updatedProtocol;
            if (!string.IsNullOrWhiteSpace(updated.BaseUrl))
                target.BaseUrl = updated.BaseUrl.Trim();
            target.AuthMode = updatedAuthMode ?? (protocolChanged ? null : target.AuthMode);
            target.AuthHeaderName = updatedAuthHeaderName ??
                (protocolChanged || updatedAuthMode != null ? null : target.AuthHeaderName);
            if (updated.ExtraHeaders != null)
                target.ExtraHeaders = CloneStringDictionary(updated.ExtraHeaders);
            if (updated.ExtraQuery != null)
                target.ExtraQuery = CloneStringDictionary(updated.ExtraQuery);
            if (updated.ExtraBody != null)
                target.ExtraBody = CloneJsonDictionary(updated.ExtraBody);

            switch (apiKeyUpdateMode)
            {
                case AiApiKeyUpdateMode.Replace:
                    if (!string.IsNullOrWhiteSpace(updated.ApiKey))
                        target.ApiKey = updated.ApiKey;
                    break;
                case AiApiKeyUpdateMode.Clear:
                    target.ApiKey = string.Empty;
                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(updated.ApiKey))
                        target.ApiKey = updated.ApiKey;
                    break;
            }

            target.UpdatedAt = DateTimeOffset.UtcNow;
            target.Normalize();
            foreach (var model in candidateModels.Where(x => x.ProviderId == id))
            {
                target.ApplyTo(model);
                model.UpdatedAt = target.UpdatedAt;
                model.NormalizeAdvancedFields();
            }

            CommitAndActivateCandidateLocked(candidateModels, "update_provider", candidateProviders);
            committed = target.Clone();
        }

        _logger.LogInformation("[AiConfigStore] 更新服务商: {Id}", SanitizeLogValue(id));
        return committed;
    }

    /// <summary>删除服务商；仍有模型引用时抛出 <see cref="InvalidOperationException"/>。</summary>
    public bool DeleteProvider(string id)
    {
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            if (!candidateProviders.Any(x => x.Id == id))
                return false;

            var referenced = candidateModels.Count(x => x.ProviderId == id);
            if (referenced > 0)
                throw new InvalidOperationException($"服务商仍被 {referenced} 个模型引用，请先删除这些模型。");

            candidateProviders.RemoveAll(x => x.Id == id);
            CommitAndActivateCandidateLocked(candidateModels, "delete_provider", candidateProviders);
        }

        _logger.LogInformation("[AiConfigStore] 删除服务商: {Id}", SanitizeLogValue(id));
        return true;
    }

    /// <summary>在同一次持久化中为服务商批量创建模型；同一服务商下已存在的模型 ID 会被跳过。</summary>
    public List<AiModelConfig>? AddModelsBatch(string providerId, IEnumerable<AiModelConfig> newModels)
    {
        var added = new List<AiModelConfig>();
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            var provider = candidateProviders.FirstOrDefault(x => x.Id == providerId);
            if (provider == null)
                return null;

            foreach (var source in newModels)
            {
                var candidate = CloneModel(source);
                candidate.Id = $"model_{Guid.NewGuid():N}";
                provider.ApplyTo(candidate);
                if (string.IsNullOrWhiteSpace(candidate.Model) ||
                    candidateModels.Any(x => x.ProviderId == providerId &&
                        string.Equals(x.Model, candidate.Model, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                StampNewModel(candidate);
                candidate.ValidateReasoningConfiguration();
                candidate.Capabilities = (candidate.Capabilities?.Clone() ??
                    AiModelCapabilities.Infer(candidate.Provider, candidate.Model)).Normalize();
                candidate.IsActive = candidateModels.Count == 0;
                candidateModels.Add(candidate);
                added.Add(candidate);
            }

            if (added.Count > 0)
            {
                CommitAndActivateCandidateLocked(candidateModels, "add_models_batch", candidateProviders);
            }
        }

        return added.Select(CloneModel).ToList();
    }

    /// <summary>
    /// 确保每个模型都挂在一个服务商下，并把服务商的连接字段写入模型运行时视图。
    /// 没有服务商的模型（旧版数据）按「协议+地址+鉴权+Key+额外字段」分组，同组共享一个服务商。
    /// </summary>
    private static List<AiProviderConfig> EnsureProviders(List<AiModelConfig> models, List<AiProviderConfig> providers)
    {
        var byId = new Dictionary<string, AiProviderConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (string.IsNullOrWhiteSpace(provider.Id))
            {
                provider.Id = $"provider_{Guid.NewGuid():N}";
            }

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
                // 确定性 ID：未迁移的旧文档每次重新加载都会得到同一个服务商 ID。
                var deterministicId = $"provider_{model.Id}";
                if (!byId.ContainsKey(deterministicId))
                {
                    derived.Id = deterministicId;
                }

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
        if (!models.Any(x => x.IsActive) && models.Count > 0)
            models[0].IsActive = true;
    }

    private static void EnsureUniqueModelIds(List<AiModelConfig> models)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            if (string.IsNullOrWhiteSpace(model.Id) || seen.Contains(model.Id))
            {
                model.Id = $"model_{Guid.NewGuid():N}";
            }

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
        {
            model.NormalizeAdvancedFields();
        }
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
            _faultInjector.OnStage(
                AiPersistenceStage.ModelCandidateStarted,
                "ai_models",
                candidateSecretDirectory);

            stage = "candidate_secrets";
            var candidateSecretStore = new DpapiFileAiApiKeySecretStore(candidateSecretDirectory);
            var secretModelIds = new List<string>();
            foreach (var provider in providers.Where(item => !string.IsNullOrWhiteSpace(item.ApiKey)))
            {
                _faultInjector.OnStage(
                    AiPersistenceStage.ModelSecretCandidateWrite,
                    "ai_models",
                    candidateSecretDirectory);
                candidateSecretStore.Save(provider.Id, provider.ApiKey);
                secretModelIds.Add(provider.Id);
            }

            _faultInjector.OnStage(
                AiPersistenceStage.ModelSecretsPrepared,
                "ai_models",
                candidateSecretDirectory);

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
                SecretProviderIds = secretModelIds
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
            var json = JsonSerializer.Serialize(document, JsonOptions);
            AiPersistenceFileOperations.WriteAllTextDurable(candidateDocumentPath, json);
            _faultInjector.OnStage(
                AiPersistenceStage.ModelDocumentPrepared,
                "ai_models",
                candidateDocumentPath);

            Directory.Move(candidateSecretDirectory, finalSecretDirectory);

            stage = "commit";
            _faultInjector.OnStage(
                AiPersistenceStage.ModelCommitStarted,
                "ai_models",
                _modelsFilePath);
            AiPersistenceFileOperations.CommitCandidate(
                candidateDocumentPath,
                _modelsFilePath,
                _modelsBackupFilePath);
            committed = true;
            _faultInjector.OnStage(
                AiPersistenceStage.ModelCommitCompleted,
                "ai_models",
                _modelsFilePath);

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
            _logger.LogError(
                ex,
                "[AiConfigStore] Durable model mutation failed at stage {Stage} during {Operation}.",
                stage,
                operation);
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

    private bool TryLoadGenerationDocument(
        string documentPath,
        out AiModelLoadResult result,
        out Exception? error)
    {
        try
        {
            var json = File.ReadAllText(documentPath);
            var document = JsonSerializer.Deserialize<AiModelGenerationDocument>(json, JsonOptions)
                ?? throw new JsonException("AI model generation document deserialized to null.");
            var isV3 = document.SchemaVersion == 3;
            if ((document.SchemaVersion != 2 && !isV3) ||
                document.Models == null ||
                document.Models.Count == 0 ||
                (isV3
                    ? document.SecretProviderIds == null || document.Providers == null
                    : document.SecretModelIds == null))
            {
                throw new InvalidDataException("AI model generation document is incomplete.");
            }

            var generationId = NormalizeGenerationId(document.GenerationId);
            var secretDirectory = ResolveSecretGenerationDirectory(generationId);
            if (!Directory.Exists(secretDirectory))
            {
                throw new DirectoryNotFoundException("The referenced AI secret generation is unavailable.");
            }

            if ((File.GetAttributes(secretDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("The referenced AI secret generation directory is not authoritative.");
            }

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
            {
                throw new InvalidDataException("The AI secret generation references an unknown model.");
            }

            var secretStore = new DpapiFileAiApiKeySecretStore(secretDirectory);
            string ReadSecret(string ownerId)
            {
                if (!secretIds.Contains(ownerId))
                {
                    return string.Empty;
                }

                if (!secretStore.TryRead(ownerId, out var apiKey))
                {
                    throw new InvalidDataException("The referenced AI secret generation is incomplete.");
                }

                return apiKey;
            }

            if (isV3)
            {
                var providerIds = providers.Select(provider => provider.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (document.Models.Any(model => string.IsNullOrWhiteSpace(model.ProviderId) || !providerIds.Contains(model.ProviderId)))
                {
                    throw new InvalidDataException("An AI model references an unknown provider.");
                }

                foreach (var provider in providers)
                {
                    provider.ApiKey = ReadSecret(provider.Id);
                    provider.Normalize();
                }
            }
            else
            {
                foreach (var model in document.Models)
                {
                    model.ApiKey = ReadSecret(model.Id);
                }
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
        if (string.IsNullOrWhiteSpace(generationId) ||
            !Guid.TryParseExact(generationId.Trim(), "N", out var parsed))
        {
            throw new InvalidDataException("AI model generation identifier is invalid.");
        }

        return parsed.ToString("N");
    }

    private string ResolveSecretGenerationDirectory(string generationId)
    {
        var canonicalRoot = Path.GetFullPath(_secretsRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(canonicalRoot, generationId));
        var requiredPrefix = canonicalRoot + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("AI model secret generation path escaped its authority root.");
        }

        return candidate;
    }

    private bool TryLoadLegacyModelList(
        string documentPath,
        out List<AiModelConfig> models,
        out Exception? error)
    {
        try
        {
            var json = File.ReadAllText(documentPath);
            models = JsonSerializer.Deserialize<List<AiModelConfig>>(json, JsonOptions)
                ?? throw new JsonException("Legacy AI model list deserialized to null.");
            if (models.Count == 0)
            {
                throw new InvalidDataException("Legacy AI model list is empty.");
            }

            EnsureUniqueModelIds(models);
            EnsureOneActive(models);
            EnsureCapabilities(models);
            EnsureAdvancedFields(models);

            var legacySecretStore = new DpapiFileAiApiKeySecretStore(_secretsRoot);
            foreach (var model in models.Where(model => string.IsNullOrWhiteSpace(model.ApiKey)))
            {
                if (legacySecretStore.TryRead(model.Id, out var apiKey))
                {
                    model.ApiKey = apiKey;
                }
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
            AiPersistenceFileOperations.WriteAllTextDurable(
                candidatePath,
                File.ReadAllText(_modelsBackupFilePath));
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
            _faultInjector.OnStage(
                AiPersistenceStage.ModelCandidateCleanupStarted,
                "ai_models",
                storageDirectory);
            foreach (var path in Directory.EnumerateFiles(storageDirectory, "ai_models.json.*.candidate"))
            {
                AiPersistenceFileOperations.TryDeleteFile(path);
            }

            if (!Directory.Exists(_secretsRoot))
            {
                return;
            }

            foreach (var path in Directory.EnumerateDirectories(_secretsRoot, ".candidate-*"))
            {
                AiPersistenceFileOperations.TryDeleteDirectory(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[AiConfigStore] Non-authoritative AI model candidate cleanup will be retried on a later mutation or restart.");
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
                if (TryLoadGenerationDocument(
                    _modelsBackupFilePath,
                    out var backup,
                    out var backupGenerationError))
                {
                    backupGenerationId = backup.GenerationId;
                }
                else if (!TryLoadLegacyModelList(
                    _modelsBackupFilePath,
                    out _,
                    out var legacyBackupError))
                {
                    // A transient sharing/permission/DPAPI failure must not turn an otherwise
                    // recoverable previous document into a permanently mixed generation by
                    // deleting the secrets it may still reference. Defer all generation pruning
                    // until the previous document can be classified and validated again.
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
                {
                    AiPersistenceFileOperations.TryDeleteFile(legacySecretPath);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[AiConfigStore] Non-authoritative AI model generation cleanup will be retried on a later mutation or restart.");
        }
    }

    private static List<AiModelConfig> CreateDefaultModels(AiGenerationOptions fallback)
    {
        var defaultModel = new AiModelConfig
        {
            Id = "model_default",
            Name = "系统默认模型",
            DisplayName = "System default model",
            Provider = fallback.Provider,
            Protocol = AiModelConfig.NormalizeProtocol(null, fallback.Provider),
            WireApi = AiModelConfig.NormalizeWireApi(fallback.WireApi),
            AuthMode = AiModelConfig.NormalizeAuthMode(null, AiModelConfig.NormalizeProtocol(null, fallback.Provider)),
            ApiKey = fallback.ApiKey,
            Model = fallback.Model,
            BaseUrl = fallback.BaseUrl,
            TimeoutMs = Math.Max(1, fallback.TimeoutSeconds) * 1000,
            RoleBindings = new List<string> { AiModelConfig.RoleGeneration, AiModelConfig.RolePlanner },
            ModelRole = AiModelConfig.RoleGeneration,
            Priority = 100,
            Capabilities = AiModelCapabilities.Infer(fallback.Provider, fallback.Model),
            Reasoning = new AiReasoningSettings(),
            IsActive = true,
            IsEnabled = true
        };
        defaultModel.NormalizeAdvancedFields();

        return new List<AiModelConfig> { defaultModel };
    }

    private static AiModelConfig CloneModelForPersistence(AiModelConfig model)
    {
        var clone = CloneModel(model);
        // 连接字段（含密钥）由服务商持久化，模型文档只保留 ProviderId。
        clone.ApiKey = string.Empty;
        clone.BaseUrl = null;
        clone.AuthHeaderName = null;
        clone.ExtraHeaders = null;
        clone.ExtraQuery = null;
        clone.ExtraBody = null;
        return clone;
    }

    private static AiModelConfig CloneModel(AiModelConfig model) => new()
    {
        Id = model.Id,
        Name = model.Name,
        DisplayName = model.DisplayName,
        Provider = model.Provider,
        ProviderId = model.ProviderId,
        ApiKey = model.ApiKey,
        Model = model.Model,
        BaseUrl = model.BaseUrl,
        TimeoutMs = model.TimeoutMs,
        Protocol = model.Protocol,
        WireApi = model.WireApi,
        AuthMode = model.AuthMode,
        AuthHeaderName = model.AuthHeaderName,
        ExtraHeaders = CloneStringDictionary(model.ExtraHeaders),
        ExtraQuery = CloneStringDictionary(model.ExtraQuery),
        ExtraBody = CloneJsonDictionary(model.ExtraBody),
        RoleBindings = model.RoleBindings == null ? null : new List<string>(model.RoleBindings),
        ModelRole = model.ModelRole,
        Priority = model.Priority,
        Remark = model.Remark,
        CreatedAt = model.CreatedAt,
        UpdatedAt = model.UpdatedAt,
        LastTestStatus = model.LastTestStatus,
        LastTestAt = model.LastTestAt,
        LastTestLatencyMs = model.LastTestLatencyMs,
        Capabilities = model.Capabilities?.Clone(),
        Reasoning = model.Reasoning?.Clone(),
        IsActive = model.IsActive,
        IsEnabled = model.IsEnabled
    };

    private static void EnsureProviderConnectionNotConflicting(string? requestedBaseUrl, string? providerBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(requestedBaseUrl))
            return;

        var normalizedRequest = requestedBaseUrl.Trim();
        var normalizedProvider = string.IsNullOrWhiteSpace(providerBaseUrl) ? null : providerBaseUrl.Trim();
        if (!string.Equals(normalizedRequest, normalizedProvider, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "指定 providerId 时不能同时修改连接地址 BaseUrl；请通过服务商接口更新，或省略 providerId 以按模型写穿。");
        }
    }

    private static void ApplyUpdatedValues(
        AiModelConfig candidate,
        AiModelConfig updated,
        AiApiKeyUpdateMode apiKeyUpdateMode,
        bool updateIsEnabled)
    {
        var providerChanged = !string.IsNullOrWhiteSpace(updated.Provider) &&
            !string.Equals(updated.Provider.Trim(), candidate.Provider, StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(updated.Name))
            candidate.Name = updated.Name.Trim();
        candidate.DisplayName = updated.DisplayName ?? candidate.DisplayName;
        if (!string.IsNullOrWhiteSpace(updated.Provider))
            candidate.Provider = updated.Provider.Trim();
        if (!string.IsNullOrWhiteSpace(updated.Model))
            candidate.Model = updated.Model.Trim();
        candidate.BaseUrl = string.IsNullOrWhiteSpace(updated.BaseUrl)
            ? candidate.BaseUrl
            : updated.BaseUrl.Trim();
        candidate.TimeoutMs = updated.TimeoutMs > 0 ? updated.TimeoutMs : candidate.TimeoutMs;
        candidate.Protocol = updated.Protocol ?? (providerChanged ? null : candidate.Protocol);
        candidate.WireApi = updated.WireApi ?? candidate.WireApi;
        candidate.AuthMode = updated.AuthMode ?? (providerChanged || updated.Protocol != null ? null : candidate.AuthMode);
        candidate.AuthHeaderName = updated.AuthHeaderName ??
            (providerChanged || updated.Protocol != null || updated.AuthMode != null ? null : candidate.AuthHeaderName);
        candidate.Priority = updated.Priority ?? candidate.Priority;
        candidate.ModelRole = updated.ModelRole ?? candidate.ModelRole;
        if (updated.Remark != null)
            candidate.Remark = updated.Remark;
        if (updateIsEnabled)
            candidate.IsEnabled = updated.IsEnabled;

        if (updated.ExtraHeaders != null)
            candidate.ExtraHeaders = CloneStringDictionary(updated.ExtraHeaders);

        if (updated.ExtraQuery != null)
            candidate.ExtraQuery = CloneStringDictionary(updated.ExtraQuery);

        if (updated.ExtraBody != null)
            candidate.ExtraBody = CloneJsonDictionary(updated.ExtraBody);

        if (updated.RoleBindings != null)
            candidate.RoleBindings = new List<string>(updated.RoleBindings);

        if (updated.Capabilities != null)
        {
            candidate.Capabilities = updated.Capabilities.Clone().Normalize();
        }

        if (updated.Reasoning != null)
        {
            candidate.Reasoning = updated.Reasoning.Clone().Normalize();
        }

        switch (apiKeyUpdateMode)
        {
            case AiApiKeyUpdateMode.Replace:
                if (!string.IsNullOrWhiteSpace(updated.ApiKey))
                {
                    candidate.ApiKey = updated.ApiKey;
                }

                break;
            case AiApiKeyUpdateMode.Clear:
                candidate.ApiKey = string.Empty;
                break;
            case AiApiKeyUpdateMode.Keep:
            default:
                if (!string.IsNullOrWhiteSpace(updated.ApiKey))
                {
                    candidate.ApiKey = updated.ApiKey;
                }

                break;
        }
    }

    private static Dictionary<string, string>? CloneStringDictionary(Dictionary<string, string>? source)
    {
        if (source == null || source.Count == 0)
            return null;

        return source.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, JsonElement>? CloneJsonDictionary(Dictionary<string, JsonElement>? source)
    {
        if (source == null || source.Count == 0)
            return null;

        var cloned = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in source)
        {
            cloned[kv.Key] = kv.Value.Clone();
        }

        return cloned;
    }

    private static AiGenerationOptions CloneOptions(AiGenerationOptions options) => new()
    {
        Provider = options.Provider,
        ApiKey = options.ApiKey,
        Model = options.Model,
        MaxRetries = options.MaxRetries,
        TimeoutSeconds = options.TimeoutSeconds,
        MaxTokens = options.MaxTokens,
        Temperature = options.Temperature,
        BaseUrl = options.BaseUrl,
        Protocol = options.Protocol,
        WireApi = options.WireApi,
        AuthMode = options.AuthMode,
        AuthHeaderName = options.AuthHeaderName,
        ExtraHeaders = CloneStringDictionary(options.ExtraHeaders),
        ExtraQuery = CloneStringDictionary(options.ExtraQuery),
        ExtraBody = CloneJsonDictionary(options.ExtraBody),
        Capabilities = options.Capabilities?.Clone(),
        ReasoningMode = options.ReasoningMode,
        ReasoningEffort = options.ReasoningEffort
    };
}
