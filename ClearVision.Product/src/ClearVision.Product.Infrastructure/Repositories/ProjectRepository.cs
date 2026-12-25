// ProjectRepository.cs
// 更新工程流程 - 显式处理 EF Core 变更追踪
// 作者：蘅芜君

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ClearVision.Product.Infrastructure.Repositories;

/// <summary>
/// 工程仓储实现
/// </summary>
public class ProjectRepository : RepositoryBase<Project>, IProjectRepository
{
    public ProjectRepository(Data.VisionDbContext context) : base(context)
    {
    }

    public override async Task<Project> AddAsync(Project entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var created = await base.AddAsync(entity);
        created.ClearPendingFlowDatabaseSync();
        return created;
    }

    public override async Task UpdateAsync(Project entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (entity.PendingFlowDatabaseSync is not { } pendingFlow)
        {
            await base.UpdateAsync(entity);
            return;
        }

        var targetFlow = ExecutionFlowIdentity.CloneFlow(pendingFlow);
        var entry = _context.Entry(entity);
        if (entry.State == EntityState.Detached)
        {
            _dbSet.Attach(entity);
            entry.State = EntityState.Modified;
        }

        var supportsTransactions = !string.Equals(
            _context.Database.ProviderName,
            "Microsoft.EntityFrameworkCore.InMemory",
            StringComparison.Ordinal);
        var ownsTransaction = supportsTransactions && _context.Database.CurrentTransaction == null;
        await using var transaction = ownsTransaction
            ? await _context.Database.BeginTransactionAsync()
            : null;

        try
        {
            // Table Splitting 下，未经 Include(p => p.Flow) 加载的 Project 其默认 Flow 仅是未追踪壳且 Flow.Id 可能与 Project.Id 不一致；
            // 必须先通过 Reference(p => p.Flow).LoadAsync() 加载权威 OperatorFlow（会自动随 Owner 加载 OwnsMany Connections）。
            var flowReference = entry.Reference(p => p.Flow);
            if (!flowReference.IsLoaded)
            {
                await flowReference.LoadAsync();
            }

            var existingOperators = await _context.Operators
                .Where(op => op.ProjectId == entity.Id)
                .Include(op => op.InputPorts)
                .Include(op => op.OutputPorts)
                .Include(op => op.Parameters)
                .ToListAsync();
            if (existingOperators.Count > 0)
            {
                _context.Operators.RemoveRange(existingOperators);
            }

            if (entity.Flow.Operators.Count > 0)
            {
                entity.Flow.Operators.Clear();
            }

            if (entity.Flow.Connections.Count > 0)
            {
                entity.Flow.Connections.Clear();
            }

            await _context.SaveChangesAsync();

            var flowEntry = _context.Entry(entity.Flow);
            entity.Flow.Name = string.IsNullOrWhiteSpace(targetFlow.Name) ? entity.Flow.Name : targetFlow.Name;
            entity.Flow.DecisionConfiguration = targetFlow.DecisionConfiguration;
            flowEntry.Property(f => f.Name).IsModified = true;
            flowEntry.Property(f => f.DecisionConfiguration).IsModified = true;

            foreach (var op in targetFlow.Operators)
            {
                op.AssignProject(entity.Id);
                entity.Flow.Operators.Add(op);
                _context.Operators.Add(op);
            }

            foreach (var conn in targetFlow.Connections)
            {
                entity.Flow.Connections.Add(conn);
                _context.Entry(conn).State = EntityState.Added;
            }

            await _context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            entity.ClearPendingFlowDatabaseSync();
        }
        catch
        {
            if (transaction != null)
            {
                await transaction.RollbackAsync();
            }

            throw;
        }
    }

    /// <summary>
    /// 获取所有未删除的工程
    /// </summary>
    public override async Task<IEnumerable<Project>> GetAllAsync()
    {
        return await _dbSet
            .Where(p => !p.IsDeleted)
            .OrderByDescending(p => p.ModifiedAt)
            .ToListAsync();
    }

    public override async Task<Project?> GetByIdAsync(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Project id cannot be empty.", nameof(id));
        }

        var project = await _dbSet
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
        return project is { IsDeleted: false } ? project : null;
    }

    public override async Task<bool> ExistsAsync(Guid id)
    {
        if (id == Guid.Empty)
        {
            return false;
        }

        return await _dbSet.AnyAsync(p => p.Id == id && !p.IsDeleted);
    }

    public async Task<Project?> GetByIdFreshAsync(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Project id cannot be empty.", nameof(id));
        }

        return await _dbSet
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
    }

    public async Task<Project?> GetByIdForUpdateAsync(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Project id cannot be empty.", nameof(id));
        }

        var trackedEntry = _context.ChangeTracker.Entries<Project>()
            .FirstOrDefault(entry => entry.Entity.Id == id);
        if (trackedEntry != null)
        {
            await trackedEntry.ReloadAsync();
            return trackedEntry.State == EntityState.Detached || trackedEntry.Entity.IsDeleted
                ? null
                : trackedEntry.Entity;
        }

        return await _dbSet.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
    }

    public async Task<Project?> GetByNameAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return await _dbSet
            .FirstOrDefaultAsync(p => p.Name == name && !p.IsDeleted);
    }

    public async Task<IEnumerable<Project>> GetRecentlyOpenedAsync(int count = 10)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(count, 0);

        return await _dbSet
            .Where(p => !p.IsDeleted && p.LastOpenedAt != null)
            .OrderByDescending(p => p.LastOpenedAt)
            .Take(count)
            .ToListAsync();
    }

    public async Task<IEnumerable<Project>> SearchAsync(string keyword)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);

        return await _dbSet
            .Where(p => !p.IsDeleted &&
                (p.Name.Contains(keyword) ||
                 (p.Description != null && p.Description.Contains(keyword))))
            .ToListAsync();
    }

    public async Task<Project?> GetWithFlowAsync(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Project id cannot be empty.", nameof(id));
        }

        return await _dbSet
            .Include(p => p.Flow)
                .ThenInclude(f => f.Operators)
                    .ThenInclude(o => o.InputPorts)
            .Include(p => p.Flow)
                .ThenInclude(f => f.Operators)
                    .ThenInclude(o => o.OutputPorts)
            .Include(p => p.Flow)
                .ThenInclude(f => f.Operators)
                    .ThenInclude(o => o.Parameters)
            .Include(p => p.Flow)
                .ThenInclude(f => f.Connections)
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
    }

    /// <summary>
    /// 更新工程流程 - 显式处理 EF Core 变更追踪
    /// </summary>
    public async Task UpdateFlowAsync(Project project)
    {
        // 【修复】遍历流程中的所有算子，将新添加的算子添加到 Operators DbSet
        // 对于 owned entities (Port, Parameter)，EF Core 会自动处理
        foreach (var op in project.Flow.Operators)
        {
            var entry = _context.Entry(op);
            // 如果实体状态是 Detached，说明是新创建的
            if (entry.State == Microsoft.EntityFrameworkCore.EntityState.Detached)
            {
                // 设置外键以关联到 Project/Flow
                typeof(Operator).GetProperty("ProjectId")?.SetValue(op, project.Id);
                // 添加到 DbSet，EF Core 会自动处理 owned entities
                _context.Set<Operator>().Add(op);
            }
        }



        await _context.SaveChangesAsync();
    }

    public async Task<FlowIdentityConflicts> FindConflictingFlowIdentitiesAsync(
        Guid excludeProjectId,
        IReadOnlyCollection<Guid> operatorIds,
        IReadOnlyCollection<Guid> inputPortIds,
        IReadOnlyCollection<Guid> outputPortIds,
        IReadOnlyCollection<Guid> parameterIds)
    {
        var conflictingOperators = new HashSet<Guid>();
        var conflictingInputPorts = new HashSet<Guid>();
        var conflictingOutputPorts = new HashSet<Guid>();
        var conflictingParameters = new HashSet<Guid>();

        foreach (var chunk in operatorIds.Where(id => id != Guid.Empty).Distinct().Chunk(500))
        {
            var matched = await _context.Operators
                .AsNoTracking()
                .Where(op => op.ProjectId != excludeProjectId && chunk.Contains(op.Id))
                .Select(op => op.Id)
                .ToListAsync();
            conflictingOperators.UnionWith(matched);
        }

        foreach (var chunk in inputPortIds.Where(id => id != Guid.Empty).Distinct().Chunk(500))
        {
            var matched = await _context.Operators
                .AsNoTracking()
                .Where(op => op.ProjectId != excludeProjectId)
                .SelectMany(op => op.InputPorts)
                .Where(port => chunk.Contains(port.Id))
                .Select(port => port.Id)
                .ToListAsync();
            conflictingInputPorts.UnionWith(matched);
        }

        foreach (var chunk in outputPortIds.Where(id => id != Guid.Empty).Distinct().Chunk(500))
        {
            var matched = await _context.Operators
                .AsNoTracking()
                .Where(op => op.ProjectId != excludeProjectId)
                .SelectMany(op => op.OutputPorts)
                .Where(port => chunk.Contains(port.Id))
                .Select(port => port.Id)
                .ToListAsync();
            conflictingOutputPorts.UnionWith(matched);
        }

        foreach (var chunk in parameterIds.Where(id => id != Guid.Empty).Distinct().Chunk(500))
        {
            var matched = await _context.Operators
                .AsNoTracking()
                .Where(op => op.ProjectId != excludeProjectId)
                .SelectMany(op => op.Parameters)
                .Where(param => chunk.Contains(param.Id))
                .Select(param => param.Id)
                .ToListAsync();
            conflictingParameters.UnionWith(matched);
        }

        return new FlowIdentityConflicts(
            conflictingOperators,
            conflictingInputPorts,
            conflictingOutputPorts,
            conflictingParameters);
    }
}
