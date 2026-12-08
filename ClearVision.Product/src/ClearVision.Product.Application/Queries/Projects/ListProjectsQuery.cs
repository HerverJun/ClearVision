// ListProjectsQuery.cs
// ListProjects查询
// 作者：蘅芜君

using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Interfaces;
using MediatR;

namespace ClearVision.Product.Application.Queries.Projects;

public record ListProjectsQuery(string? SearchTerm = null) : IRequest<List<ProjectDto>>;

public class ListProjectsQueryHandler : IRequestHandler<ListProjectsQuery, List<ProjectDto>>
{
    private readonly IProjectRepository _repository;

    public ListProjectsQueryHandler(IProjectRepository repository)
    {
        _repository = repository;
    }

    public async Task<List<ProjectDto>> Handle(ListProjectsQuery request, CancellationToken cancellationToken)
    {
        var projects = await _repository.SearchAsync(request.SearchTerm ?? string.Empty);
        return projects.Select(GetProjectQueryHandler.MapSummary).ToList();
    }
}
