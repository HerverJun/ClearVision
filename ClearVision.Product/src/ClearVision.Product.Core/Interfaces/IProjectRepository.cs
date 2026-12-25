// IProjectRepository.cs
// 更新工程流程
// 作者：蘅芜君

using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Core.Interfaces;

/// <summary>
/// 工程仓储接口
/// </summary>
public interface IProjectRepository : IRepository<Project>
{
    /// <summary>
    /// Re-read a project from the database without returning an already tracked instance.
    /// </summary>
    Task<Project?> GetByIdFreshAsync(Guid id);

    /// <summary>
    /// Re-read a database-current tracked project instance for save-time updates.
    /// </summary>
    Task<Project?> GetByIdForUpdateAsync(Guid id);

    /// <summary>
    /// 根据名称查找工程
    /// </summary>
    Task<Project?> GetByNameAsync(string name);

    /// <summary>
    /// 获取最近打开的工程列表
    /// </summary>
    Task<IEnumerable<Project>> GetRecentlyOpenedAsync(int count = 10);

    /// <summary>
    /// 搜索工程
    /// </summary>
    Task<IEnumerable<Project>> SearchAsync(string keyword);

    /// <summary>
    /// 获取工程及其流程
    /// </summary>
    Task<Project?> GetWithFlowAsync(Guid id);

    /// <summary>
    /// 更新工程流程
    /// </summary>
    Task UpdateFlowAsync(Project project);

    /// <summary>
    /// 查询数据库中已被其他工程（含软删除工程）占用的算子/端口/参数主键，避免复制/导入/套用模板触发全表唯一主键冲突。
    /// </summary>
    Task<FlowIdentityConflicts> FindConflictingFlowIdentitiesAsync(
        Guid excludeProjectId,
        IReadOnlyCollection<Guid> operatorIds,
        IReadOnlyCollection<Guid> inputPortIds,
        IReadOnlyCollection<Guid> outputPortIds,
        IReadOnlyCollection<Guid> parameterIds) =>
        Task.FromResult(FlowIdentityConflicts.Empty);
}

public sealed record FlowIdentityConflicts(
    IReadOnlySet<Guid> OperatorIds,
    IReadOnlySet<Guid> InputPortIds,
    IReadOnlySet<Guid> OutputPortIds,
    IReadOnlySet<Guid> ParameterIds)
{
    public static FlowIdentityConflicts Empty { get; } = new(
        new HashSet<Guid>(),
        new HashSet<Guid>(),
        new HashSet<Guid>(),
        new HashSet<Guid>());

    public bool HasAny =>
        OperatorIds.Count > 0 ||
        InputPortIds.Count > 0 ||
        OutputPortIds.Count > 0 ||
        ParameterIds.Count > 0;
}
