// AiConfigStore.cs
// AI 配置存储：Provider-First 模型与服务商运行时存储、角色路由与 CRUD
// 作者：蘅芜君
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Infrastructure.AI;

public sealed record AiRoleRoutingSnapshot(string? ActiveModelId);

public sealed record AiRoleRoutingUpdate(string? ActiveModelId = null);

/// <summary>
/// Runtime store for AI providers and model profiles.
/// Persists to ai_models.json (Schema V3) and migrates legacy documents on first load.
/// </summary>
public partial class AiConfigStore
{
    private readonly ILogger<AiConfigStore> _logger;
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

    private static string SanitizeLogValue(string? value) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);

    public AiConfigStore(IOptions<AiGenerationOptions> initialOptions, ILogger<AiConfigStore> logger)
        : this(initialOptions, logger, AppContext.BaseDirectory)
    {
    }

    public AiConfigStore(
        IOptions<AiGenerationOptions> initialOptions,
        ILogger<AiConfigStore> logger,
        string storageDirectory)
        : this(initialOptions, logger, storageDirectory, null)
    {
    }

    internal AiConfigStore(
        IOptions<AiGenerationOptions> initialOptions,
        ILogger<AiConfigStore> logger,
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

    /// <summary>Returns active model as generation options.</summary>
    public AiGenerationOptions Get()
    {
        lock (_lock)
        {
            var active = _models.FirstOrDefault(x => x.IsActive && x.IsEnabled)
                         ?? _models.FirstOrDefault(x => x.IsEnabled)
                         ?? _models.FirstOrDefault();
            if (active == null)
                throw new InvalidOperationException("没有可用的 AI 模型配置");

            return active.ToGenerationOptions();
        }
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

    public AiRoleRoutingSnapshot GetRoleRouting()
    {
        lock (_lock)
        {
            var active = _models.FirstOrDefault(x => x.IsActive && x.IsEnabled)
                         ?? _models.FirstOrDefault(x => x.IsEnabled);
            return new AiRoleRoutingSnapshot(active?.Id);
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
                candidate.Id = $"provider_{Guid.NewGuid():N}";

            if (candidateProviders.Any(x => string.Equals(x.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"AI provider id already exists: {candidate.Id}");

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
            var updatedWireApi = string.IsNullOrWhiteSpace(updated.DefaultWireApi)
                ? null
                : AiModelConfig.NormalizeWireApi(updated.DefaultWireApi);
            var updatedAuthMode = string.IsNullOrWhiteSpace(updated.AuthMode) ? null : updated.AuthMode.Trim();
            var updatedAuthHeaderName = string.IsNullOrWhiteSpace(updated.AuthHeaderName) ? null : updated.AuthHeaderName.Trim();
            var protocolChanged = updatedProtocol != null &&
                !string.Equals(updatedProtocol, target.Protocol, StringComparison.OrdinalIgnoreCase);
            var wireApiChanged = updatedWireApi != null &&
                !string.Equals(updatedWireApi, target.DefaultWireApi, StringComparison.OrdinalIgnoreCase);

            if (updated.PresetId != null)
                target.PresetId = string.IsNullOrWhiteSpace(updated.PresetId) ? null : updated.PresetId.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(updated.Name))
                target.Name = updated.Name.Trim();
            if (!string.IsNullOrWhiteSpace(updated.Provider))
                target.Provider = updated.Provider.Trim();
            if (updatedProtocol != null)
                target.Protocol = updatedProtocol;
            if (updatedWireApi != null)
                target.DefaultWireApi = updatedWireApi;
            if (updated.BaseUrl != null)
            {
                var incomingBaseUrl = string.IsNullOrWhiteSpace(updated.BaseUrl) ? null : updated.BaseUrl.Trim();
                if (!IsUnchangedRedactedBaseUrl(incomingBaseUrl, target.BaseUrl))
                    target.BaseUrl = incomingBaseUrl;
            }
            target.AuthMode = updatedAuthMode ?? (protocolChanged ? null : target.AuthMode);
            target.AuthHeaderName = updatedAuthHeaderName ??
                (protocolChanged || updatedAuthMode != null ? null : target.AuthHeaderName);
            if (updated.ExtraHeaders != null)
                target.ExtraHeaders = MergeRedactedStringDictionary(updated.ExtraHeaders, target.ExtraHeaders);
            if (updated.ExtraQuery != null)
                target.ExtraQuery = MergeRedactedStringDictionary(updated.ExtraQuery, target.ExtraQuery);
            if (updated.ExtraBody != null)
                target.ExtraBody = MergeRedactedJsonDictionary(updated.ExtraBody, target.ExtraBody);

            switch (apiKeyUpdateMode)
            {
                case AiApiKeyUpdateMode.Replace:
                    if (!string.IsNullOrWhiteSpace(updated.ApiKey))
                        target.ApiKey = updated.ApiKey;
                    break;
                case AiApiKeyUpdateMode.Clear:
                    target.ApiKey = string.Empty;
                    break;
                case AiApiKeyUpdateMode.Keep:
                default:
                    break;
            }

            target.UpdatedAt = DateTimeOffset.UtcNow;
            target.Normalize();
            if (string.Equals(target.AuthMode, AiModelConfig.AuthModeNone, StringComparison.OrdinalIgnoreCase))
                target.ApiKey = string.Empty;
            foreach (var model in candidateModels.Where(x => x.ProviderId == id))
            {
                target.ApplyTo(model);
                if (wireApiChanged && !string.IsNullOrWhiteSpace(target.DefaultWireApi))
                    model.WireApi = target.DefaultWireApi;
                model.UpdatedAt = target.UpdatedAt;
                model.NormalizeAdvancedFields();
            }

            CommitAndActivateCandidateLocked(candidateModels, "update_provider", candidateProviders);
            committed = target.Clone();
        }

        _logger.LogInformation("[AiConfigStore] 更新服务商: {Id}", SanitizeLogValue(id));
        return committed;
    }

    /// <summary>
    /// 删除服务商。cascade=false 时若仍有模型引用抛出 <see cref="InvalidOperationException"/>；
    /// cascade=true 时一并删除旗下所有模型与对应密钥。
    /// </summary>
    public bool DeleteProvider(string id, bool cascade = false)
    {
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            if (!candidateProviders.Any(x => x.Id == id))
                return false;

            var referenced = candidateModels.Count(x => x.ProviderId == id);
            if (referenced > 0 && !cascade)
                throw new InvalidOperationException($"服务商仍被 {referenced} 个模型引用，请先删除这些模型或确认级联删除。");

            if (cascade && referenced > 0)
            {
                candidateModels.RemoveAll(x => x.ProviderId == id);
                EnsureOneActive(candidateModels);
            }

            candidateProviders.RemoveAll(x => x.Id == id);
            CommitAndActivateCandidateLocked(candidateModels, cascade ? "delete_provider_cascade" : "delete_provider", candidateProviders);
        }

        _logger.LogInformation("[AiConfigStore] 删除服务商: {Id} (cascade={Cascade})", SanitizeLogValue(id), cascade);
        return true;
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
                candidateModel.Id = $"model_{Guid.NewGuid():N}";

            if (candidateModels.Any(x => string.Equals(x.Id, candidateModel.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"AI model id already exists: {candidateModel.Id}");

            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            if (!string.IsNullOrWhiteSpace(candidateModel.ProviderId))
            {
                var target = candidateProviders.FirstOrDefault(p =>
                        string.Equals(p.Id, candidateModel.ProviderId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"服务商 {candidateModel.ProviderId} 不存在。");
                EnsureProviderConnectionNotConflicting(candidateModel.BaseUrl, target.BaseUrl);
                if (candidateModel.ModelExtraBody == null && candidateModel.ExtraBody is { Count: > 0 })
                {
                    candidateModel.ModelExtraBody = CloneJsonDictionary(candidateModel.ExtraBody);
                }
                target.ApplyTo(candidateModel);
            }

            StampNewModel(candidateModel);
            candidateModel.Capabilities = (candidateModel.Capabilities?.Clone()
                ?? AiModelCapabilities.Infer(candidateModel.Provider, candidateModel.Model)).Normalize();

            if (candidateModels.Count == 0 || !candidateModels.Any(x => x.IsActive))
                candidateModel.IsActive = true;

            candidateModels.Add(candidateModel);
            CommitAndActivateCandidateLocked(candidateModels, "add", candidateProviders);
            committed = CloneModel(candidateModel);
        }

        model.Id = committed.Id;
        _logger.LogInformation("[AiConfigStore] 新增模型: {Name} ({Id})", SanitizeLogValue(committed.Name), SanitizeLogValue(committed.Id));
        return committed;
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
                if (string.IsNullOrWhiteSpace(candidate.WireApi))
                    candidate.WireApi = provider.DefaultWireApi;
                provider.ApplyTo(candidate);
                if (string.IsNullOrWhiteSpace(candidate.Model) ||
                    candidateModels.Any(x => x.ProviderId == providerId &&
                        string.Equals(x.Model, candidate.Model, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                StampNewModel(candidate);
                candidate.Capabilities = (candidate.Capabilities?.Clone()
                    ?? AiModelCapabilities.Infer(candidate.Provider, candidate.Model)).Normalize();
                candidate.IsActive = candidateModels.Count == 0 || !candidateModels.Any(x => x.IsActive);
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
    /// 更新模型自身属性（不再把连接字段或 API Key 写穿回所属服务商）。
    /// 连接字段变更必须通过 <see cref="UpdateProvider"/> 进行。
    /// </summary>
    public AiModelConfig? Update(string id, AiModelConfig updated, bool updateIsEnabled = true, bool updateExtraBody = false)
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
            var existingModelExtraBody = candidate.ModelExtraBody;
            var existingEffectiveExtraBody = candidate.ExtraBody;
            ApplyModelOwnValues(candidate, updated, updateIsEnabled);
            if (updateExtraBody)
            {
                candidate.ModelExtraBody = MergeRedactedJsonDictionary(
                    updated.ExtraBody,
                    existingModelExtraBody ?? existingEffectiveExtraBody);
            }

            var candidateProviders = _providers.Select(x => x.Clone()).ToList();
            var explicitProviderId = string.IsNullOrWhiteSpace(updated.ProviderId) ? null : updated.ProviderId.Trim();
            var targetProviderId = explicitProviderId ?? candidate.ProviderId;

            if (!string.IsNullOrWhiteSpace(targetProviderId))
            {
                var owner = candidateProviders.FirstOrDefault(p =>
                        string.Equals(p.Id, targetProviderId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"服务商 {targetProviderId} 不存在。");
                if (explicitProviderId != null)
                    EnsureProviderConnectionNotConflicting(updated.BaseUrl, owner.BaseUrl);
                owner.ApplyTo(candidate);
            }
            else if (updateExtraBody)
            {
                candidate.ExtraBody = CloneJsonDictionary(candidate.ModelExtraBody);
            }

            candidate.UpdatedAt = DateTimeOffset.UtcNow;
            candidate.NormalizeAdvancedFields();
            candidateModels[index] = candidate;

            // 停用当前默认模型时，若有其它已启用模型则自动顺延激活，保持运行时与路由视图一致。
            if (updateIsEnabled && candidate.IsActive && !candidate.IsEnabled)
            {
                var replacement = candidateModels.FirstOrDefault(x => x.Id != candidate.Id && x.IsEnabled);
                if (replacement != null)
                {
                    candidate.IsActive = false;
                    replacement.IsActive = true;
                    replacement.UpdatedAt = candidate.UpdatedAt;
                }
            }

            CommitAndActivateCandidateLocked(candidateModels, "update", candidateProviders);
            committed = CloneModel(candidate);
        }

        _logger.LogInformation("[AiConfigStore] 更新模型: {Name} ({Id})", SanitizeLogValue(updated.Name), SanitizeLogValue(id));
        return committed;
    }

    /// <summary>删除单个模型；保留所属服务商及其密钥。</summary>
    public bool Delete(string id)
    {
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();
            var removed = candidateModels.RemoveAll(x => x.Id == id);
            if (removed == 0)
                return false;

            EnsureOneActive(candidateModels);
            CommitAndActivateCandidateLocked(candidateModels, "delete");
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

    public AiRoleRoutingSnapshot UpdateRoleRouting(AiRoleRoutingUpdate update)
    {
        lock (_lock)
        {
            ReloadAuthoritativeModelsLocked();
            var candidateModels = _models.Select(CloneModel).ToList();

            if (!string.IsNullOrWhiteSpace(update.ActiveModelId))
            {
                var target = candidateModels.FirstOrDefault(x => x.Id == update.ActiveModelId.Trim())
                    ?? throw new InvalidOperationException($"模型 {update.ActiveModelId} 不存在。");
                foreach (var model in candidateModels)
                    model.IsActive = model.Id == target.Id;
                target.IsEnabled = true;
                target.UpdatedAt = DateTimeOffset.UtcNow;
            }

            CommitAndActivateCandidateLocked(candidateModels, "update_role_routing");
            var active = _models.FirstOrDefault(x => x.IsActive && x.IsEnabled)
                         ?? _models.FirstOrDefault(x => x.IsEnabled);
            return new AiRoleRoutingSnapshot(active?.Id);
        }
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

        TryDeleteLegacyConfigFile();
        _logger.LogInformation("[AiConfigStore] AI 模型配置已重置为默认值");
        return resetModels;
    }

    private static void ApplyModelOwnValues(AiModelConfig candidate, AiModelConfig updated, bool updateIsEnabled)
    {
        if (!string.IsNullOrWhiteSpace(updated.Name))
            candidate.Name = updated.Name.Trim();
        if (updated.DisplayName != null)
            candidate.DisplayName = string.IsNullOrWhiteSpace(updated.DisplayName) ? null : updated.DisplayName.Trim();
        if (!string.IsNullOrWhiteSpace(updated.Model))
            candidate.Model = updated.Model.Trim();
        if (updated.TimeoutMs > 0)
            candidate.TimeoutMs = updated.TimeoutMs;
        if (!string.IsNullOrWhiteSpace(updated.WireApi))
            candidate.WireApi = updated.WireApi;
        if (updated.Priority.HasValue)
            candidate.Priority = updated.Priority;
        if (!string.IsNullOrWhiteSpace(updated.ModelRole))
            candidate.ModelRole = updated.ModelRole;
        if (updated.Remark != null)
            candidate.Remark = updated.Remark;
        if (updateIsEnabled)
            candidate.IsEnabled = updated.IsEnabled;
        if (updated.RoleBindings != null)
            candidate.RoleBindings = new List<string>(updated.RoleBindings);
        if (updated.Capabilities != null)
            candidate.Capabilities = updated.Capabilities.Clone().Normalize();
        if (updated.Reasoning != null)
            candidate.Reasoning = updated.Reasoning.Clone().Normalize();
    }

    private static Dictionary<string, string>? MergeRedactedStringDictionary(
        Dictionary<string, string>? incoming,
        Dictionary<string, string>? existing)
    {
        if (incoming == null || incoming.Count == 0)
            return null;

        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in incoming)
        {
            if (string.Equals(value?.Trim(), "<redacted>", StringComparison.OrdinalIgnoreCase) &&
                existing != null && existing.TryGetValue(key, out var stored))
            {
                merged[key] = stored;
            }
            else if (existing != null && existing.TryGetValue(key, out var storedVal) &&
                     !string.IsNullOrEmpty(storedVal) &&
                     string.Equals(value, AiSecretSanitizer.Redact(storedVal), StringComparison.Ordinal) &&
                     !string.Equals(storedVal, value, StringComparison.Ordinal))
            {
                merged[key] = storedVal;
            }
            else
            {
                merged[key] = value ?? string.Empty;
            }
        }

        return merged;
    }

    private static Dictionary<string, JsonElement>? MergeRedactedJsonDictionary(
        Dictionary<string, JsonElement>? incoming,
        Dictionary<string, JsonElement>? existing)
    {
        if (incoming == null || incoming.Count == 0)
            return null;

        var merged = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in incoming)
        {
            JsonElement stored = default;
            var hasExisting = existing != null && existing.TryGetValue(key, out stored);
            merged[key] = MergeRedactedJsonElement(value, hasExisting ? stored : null);
        }

        return merged;
    }

    private static JsonElement MergeRedactedJsonElement(JsonElement incoming, JsonElement? existing)
    {
        if (incoming.ValueKind == JsonValueKind.String &&
            string.Equals(incoming.GetString()?.Trim(), "<redacted>", StringComparison.OrdinalIgnoreCase) &&
            existing.HasValue)
        {
            return existing.Value.Clone();
        }

        if (incoming.ValueKind == JsonValueKind.Object &&
            existing is { ValueKind: JsonValueKind.Object } existingObj)
        {
            var existingProps = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in existingObj.EnumerateObject())
            {
                existingProps[prop.Name] = prop.Value;
            }

            var mergedObj = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var prop in incoming.EnumerateObject())
            {
                var hasExisting = existingProps.TryGetValue(prop.Name, out var storedProp);
                mergedObj[prop.Name] = MergeRedactedJsonElement(prop.Value, hasExisting ? storedProp : null);
            }

            return JsonSerializer.SerializeToElement(mergedObj);
        }

        if (incoming.ValueKind == JsonValueKind.Array &&
            existing is { ValueKind: JsonValueKind.Array } existingArr)
        {
            var existingItems = existingArr.EnumerateArray().ToList();
            var mergedItems = new List<JsonElement>();
            var index = 0;
            foreach (var item in incoming.EnumerateArray())
            {
                JsonElement? storedItem = index < existingItems.Count ? existingItems[index] : null;
                mergedItems.Add(MergeRedactedJsonElement(item, storedItem));
                index++;
            }

            return JsonSerializer.SerializeToElement(mergedItems);
        }

        return incoming.Clone();
    }

    private static bool IsUnchangedRedactedBaseUrl(string? incomingBaseUrl, string? storedBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(incomingBaseUrl) || string.IsNullOrWhiteSpace(storedBaseUrl))
            return false;

        var redacted = AiSecretSanitizer.Redact(storedBaseUrl);
        return !string.Equals(redacted, storedBaseUrl, StringComparison.Ordinal) &&
               string.Equals(incomingBaseUrl, redacted, StringComparison.Ordinal);
    }

    private static void EnsureProviderConnectionNotConflicting(string? requestedBaseUrl, string? providerBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(requestedBaseUrl))
            return;

        var normalizedRequest = requestedBaseUrl.Trim();
        if (IsUnchangedRedactedBaseUrl(normalizedRequest, providerBaseUrl))
            return;

        var normalizedProvider = string.IsNullOrWhiteSpace(providerBaseUrl) ? null : providerBaseUrl.Trim();
        if (!string.Equals(normalizedRequest, normalizedProvider, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "指定 providerId 时不能同时修改连接地址 BaseUrl；请通过服务商接口更新。");
        }
    }
}
