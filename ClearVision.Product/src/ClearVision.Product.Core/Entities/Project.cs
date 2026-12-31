// Project.cs
// 更新算子流程

using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Entities.Base;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Core.Entities;

/// <summary>
/// 视觉检测工程实体 - 聚合根
/// </summary>
public class Project : AggregateRoot
{
    public const string StationUiProfileSettingsKey = "StationUiProfile";

    private static readonly JsonSerializerOptions StationUiProfileJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };
    /// <summary>
    /// 工程名称
    /// </summary>
    public string Name { get; private set; }

    /// <summary>
    /// 工程描述
    /// </summary>
    public string? Description { get; private set; }

    /// <summary>
    /// 工程版本
    /// </summary>
    public string Version { get; private set; }

    /// <summary>
    /// 算子流程
    /// </summary>
    public OperatorFlow Flow { get; private set; }

    /// <summary>
    /// 全局配置参数
    /// </summary>
    public Dictionary<string, string> GlobalSettings { get; private set; }

    public ProjectGlobalVariableSchema GlobalVariables { get; private set; }

    public long PersistenceRevision { get; private set; }

    /// <summary>
    /// 最后打开时间
    /// </summary>
    public DateTime? LastOpenedAt { get; private set; }

    private Project()
    {
        Name = string.Empty;
        Version = "1.0.0";
        // 使用相同 ID 以满足 Table Splitting 要求
        Flow = new OperatorFlow(Id, "默认流程");
        GlobalSettings = new Dictionary<string, string>();
        GlobalVariables = new ProjectGlobalVariableSchema();
        PersistenceRevision = 0;
    }

    public Project(string name, string? description = null) : this()
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("工程名称不能为空", nameof(name));

        Name = name;
        Description = description;
        ModifiedAt = DateTime.UtcNow;

        AddDomainEvent(new ProjectCreatedEvent(Id, Name));
    }

    /// <summary>
    /// 更新工程信息
    /// </summary>
    public void UpdateInfo(string name, string? description)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("工程名称不能为空", nameof(name));

        Name = name;
        Description = description;
        MarkAsModified();

        AddDomainEvent(new ProjectUpdatedEvent(Id, Name));
    }

    /// <summary>
    /// 更新版本号
    /// </summary>
    public void UpdateVersion(string version)
    {
        Version = version ?? throw new ArgumentNullException(nameof(version));
        MarkAsModified();
    }

    /// <summary>
    /// 记录打开时间
    /// </summary>
    public void RecordOpen()
    {
        LastOpenedAt = DateTime.UtcNow;
        MarkAsModified();
    }

    /// <summary>
    /// 设置全局配置
    /// </summary>
    public void SetGlobalSetting(string key, string value)
    {
        GlobalSettings[key] = value;
        MarkAsModified();
    }

    /// <summary>
    /// 获取全局配置
    /// </summary>
    public string? GetGlobalSetting(string key)
    {
        return GlobalSettings.TryGetValue(key, out var value) ? value : null;
    }

    public StationUiProfile? GetStationUiProfile()
    {
        if (GlobalSettings == null ||
            !GlobalSettings.TryGetValue(StationUiProfileSettingsKey, out var json) ||
            string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StationUiProfile>(json, StationUiProfileJsonOptions)?.Normalize();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SetStationUiProfile(StationUiProfile? profile)
    {
        var nextSettings = GlobalSettings == null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string>(GlobalSettings);

        var normalized = profile?.Normalize();
        if (normalized == null || !normalized.HasCustomConfiguration())
        {
            nextSettings.Remove(StationUiProfileSettingsKey);
        }
        else
        {
            nextSettings[StationUiProfileSettingsKey] = JsonSerializer.Serialize(normalized, StationUiProfileJsonOptions);
        }

        GlobalSettings = nextSettings;
        MarkAsModified();
    }

    public void UpdateGlobalVariables(ProjectGlobalVariableSchema? globalVariables)
    {
        GlobalVariables = globalVariables ?? new ProjectGlobalVariableSchema();
        MarkAsModified();
    }

    public void SetPersistenceRevision(long revision)
    {
        if (revision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(revision));
        }

        PersistenceRevision = revision;
    }

    /// <summary>
    /// 暂存待在下一次数据库保存时同步至关系表与 Flow_DecisionConfiguration 列的目标流程快照，
    /// 避免在仓储执行事务替换前提前篡改已被 EF Core 追踪的导航集合。
    /// </summary>
    [NotMapped]
    [JsonIgnore]
    public OperatorFlow? PendingFlowDatabaseSync { get; private set; }

    [NotMapped]
    [JsonIgnore]
    public bool HasPendingFlowDatabaseSync => PendingFlowDatabaseSync != null;

    /// <summary>
    /// 更新算子流程
    /// </summary>
    public void UpdateFlow(OperatorFlow newFlow)
    {
        if (newFlow == null)
            throw new ArgumentNullException(nameof(newFlow));

        Flow = newFlow;
        MarkAsModified();
    }

    /// <summary>
    /// 原地同步流程内容至 Table Splitting 共享主键的 Project.Flow，保留 Flow.Id == Project.Id（用于新建未追踪聚合或内存同步）。
    /// </summary>
    public void SyncFlowContent(OperatorFlow source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var cloned = ExecutionFlowIdentity.CloneFlow(source);
        Flow.Name = string.IsNullOrWhiteSpace(cloned.Name) ? Flow.Name : cloned.Name;
        Flow.DecisionConfiguration = cloned.DecisionConfiguration;
        Flow.Operators.Clear();
        foreach (var op in cloned.Operators)
        {
            op.AssignProject(Id);
            Flow.Operators.Add(op);
        }

        Flow.Connections.Clear();
        Flow.Connections.AddRange(cloned.Connections);
        MarkAsModified();
    }

    public void StageFlowDatabaseSync(OperatorFlow source)
    {
        ArgumentNullException.ThrowIfNull(source);
        PendingFlowDatabaseSync = ExecutionFlowIdentity.CloneFlow(source);
        MarkAsModified();
    }

    public void ApplyPendingFlowSyncInMemory()
    {
        if (PendingFlowDatabaseSync is not { } pending)
        {
            return;
        }

        PendingFlowDatabaseSync = null;
        SyncFlowContent(pending);
    }

    public void ClearPendingFlowDatabaseSync()
    {
        PendingFlowDatabaseSync = null;
    }
}
