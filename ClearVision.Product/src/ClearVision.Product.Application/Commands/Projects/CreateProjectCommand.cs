// CreateProjectCommand.cs
// CreateProject命令

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using MediatR;
using System.Text.Json;

namespace ClearVision.Product.Application.Commands.Projects;

public record CreateProjectCommand(
    string Name,
    string Description,
    OperatorFlowDto? Flow = null,
    ProjectGlobalVariableSchema? GlobalVariables = null,
    ProjectAssetsDto? Assets = null,
    StationUiProfile? StationUiProfile = null) : IRequest<Guid>;

public class CreateProjectCommandHandler : IRequestHandler<CreateProjectCommand, Guid>
{
    private readonly ProjectService? _projectService;
    private readonly ProjectSaveCoordinator _saveCoordinator;
    private readonly IProjectAssetStorage? _projectAssetStorage;

    public CreateProjectCommandHandler(
        ProjectSaveCoordinator saveCoordinator,
        IProjectAssetStorage? projectAssetStorage = null,
        ProjectService? projectService = null)
    {
        _saveCoordinator = saveCoordinator ?? throw new ArgumentNullException(nameof(saveCoordinator));
        _projectAssetStorage = projectAssetStorage;
        _projectService = projectService;
    }

    public async Task<Guid> Handle(CreateProjectCommand request, CancellationToken cancellationToken)
    {
        if (_projectService != null)
        {
            var created = await _projectService.CreateAsync(new CreateProjectRequest
            {
                Name = request.Name,
                Description = request.Description,
                Flow = request.Flow,
                GlobalVariables = request.GlobalVariables,
                Assets = request.Assets,
                StationUiProfile = request.StationUiProfile
            });
            return created.Id;
        }

        var project = new Project(request.Name, request.Description);
        project.SetStationUiProfile(request.StationUiProfile);
        if (request.GlobalVariables != null)
        {
            project.UpdateGlobalVariables(request.GlobalVariables);
        }

        var flow = request.Flow ?? new OperatorFlowDto
        {
            Id = project.Flow.Id,
            Name = project.Flow.Name,
            Operators = [],
            Connections = []
        };
        flow.Id = project.Id;
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
        var initialAssets = _projectAssetStorage == null
            ? null
            : (request.Assets != null ? ProjectAssetJson.WithProjectRevision(request.Assets, 0) : new ProjectAssetsDto());
        var saved = await _saveCoordinator.CreateProjectAsync(
            new ProjectCreateSaveRequest(
                project,
                flow,
                JsonSerializer.Serialize(flow, jsonOptions),
                initialAssets),
            cancellationToken);
        return saved.Project.Id;
    }
}
