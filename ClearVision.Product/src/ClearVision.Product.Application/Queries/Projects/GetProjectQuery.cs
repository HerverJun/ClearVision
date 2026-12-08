// GetProjectQuery.cs
// GetProject查询
// 作者：蘅芜君

using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using MediatR;

namespace ClearVision.Product.Application.Queries.Projects;

public record GetProjectQuery(Guid Id) : IRequest<ProjectDto?>;

public class GetProjectQueryHandler : IRequestHandler<GetProjectQuery, ProjectDto?>
{
    private readonly IProjectRepository _repository;

    public GetProjectQueryHandler(IProjectRepository repository)
    {
        _repository = repository;
    }

    public async Task<ProjectDto?> Handle(GetProjectQuery request, CancellationToken cancellationToken)
    {
        var project = await _repository.GetByIdAsync(request.Id);
        return project == null ? null : MapSummary(project);
    }

    internal static ProjectDto MapSummary(Project project) => new()
    {
        Id = project.Id,
        Name = project.Name,
        Description = project.Description,
        Version = project.Version,
        PersistenceRevision = project.PersistenceRevision,
        CreatedAt = project.CreatedAt,
        ModifiedAt = project.ModifiedAt,
        LastOpenedAt = project.LastOpenedAt,
        GlobalSettings = project.GlobalSettings,
        GlobalVariables = project.GlobalVariables
    };
}
