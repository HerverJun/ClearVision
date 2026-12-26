using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.PreviewArtifacts;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using static ClearVision.Product.Desktop.Tests.PreviewNodeTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

internal sealed class PreviewNodeTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private PreviewNodeTestHost(WebApplication app, HttpClient client)
    {
        _app = app;
        Client = client;
    }

    public HttpClient Client { get; }
    public IServiceProvider Services => _app.Services;

    public static async Task<PreviewNodeTestHost> CreateAsync(
        Action<IFlowExecutionService> configureFlowExecution,
        Action<IProjectRepository>? configureProjectRepository = null,
        Action<IProjectFlowStorage>? configureFlowStorage = null,
        bool enrichDraftAuthority = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.WebHost.UseTestServer();
        builder.Services.AddLogging(logging => logging.ClearProviders());

        var flowExecution = Substitute.For<IFlowExecutionService>();
        var projectRepository = Substitute.For<IProjectRepository>();
        var flowStorage = Substitute.For<IProjectFlowStorage>();
        var registry = new ProjectVariableSessionRegistry();
        projectRepository.GetByIdFreshAsync(Arg.Any<Guid>()).Returns(new Project("active-preview-project"));
        configureFlowExecution(flowExecution);
        configureProjectRepository?.Invoke(projectRepository);
        configureFlowStorage?.Invoke(flowStorage);

        builder.Services.AddSingleton(flowExecution);
        builder.Services.AddSingleton(projectRepository);
        builder.Services.AddSingleton<IExecutionAdmissionService>(new ExecutionAdmissionService(projectRepository));
        builder.Services.AddSingleton(flowStorage);
        builder.Services.AddSingleton(registry);
        builder.Services.AddPreviewArtifactServices();

        var app = builder.Build();
        UseTestUserIdentity(app, projectRepository, flowStorage, enrichDraftAuthority);
        app.MapPreviewNodeEndpoints();
        app.MapPreviewArtifactEndpoints();
        await app.StartAsync();

        return new PreviewNodeTestHost(app, app.GetTestClient());
    }

    public static async Task<PreviewNodeTestHost> CreateWithRealFlowExecutionAsync(
        Project project,
        ProjectVariableSessionRegistry registry,
        IEnumerable<IOperatorExecutor> executors,
        ProjectVariableExecutionContextAccessor? accessor = null,
        IProjectRepository? projectRepository = null,
        IProjectFlowStorage? flowStorage = null,
        bool enrichDraftAuthority = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.WebHost.UseTestServer();
        builder.Services.AddLogging(logging => logging.ClearProviders());
        accessor ??= new ProjectVariableExecutionContextAccessor();
        projectRepository ??= Substitute.For<IProjectRepository>();
        flowStorage ??= Substitute.For<IProjectFlowStorage>();
        var flowExecution = new FlowExecutionService(
            executors,
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext(),
            accessor);
        projectRepository.GetByIdAsync(project.Id).Returns(project);
        projectRepository.GetByIdFreshAsync(project.Id).Returns(project);
        projectRepository.GetWithFlowAsync(project.Id).Returns(project);

        builder.Services.AddSingleton<IFlowExecutionEngine>(flowExecution);
        builder.Services.AddSingleton<IFlowExecutionService>(new GovernedFlowExecutionService(flowExecution));
        builder.Services.AddSingleton(projectRepository);
        builder.Services.AddSingleton<IExecutionAdmissionService>(new ExecutionAdmissionService(projectRepository));
        builder.Services.AddSingleton(flowStorage);
        builder.Services.AddSingleton(registry);
        builder.Services.AddPreviewArtifactServices();

        var app = builder.Build();
        UseTestUserIdentity(app, projectRepository, flowStorage, enrichDraftAuthority);
        app.MapPreviewNodeEndpoints();
        app.MapPreviewArtifactEndpoints();
        await app.StartAsync();

        return new PreviewNodeTestHost(app, app.GetTestClient());
    }

    private static void UseTestUserIdentity(
        WebApplication app,
        IProjectRepository projectRepository,
        IProjectFlowStorage flowStorage,
        bool enrichDraftAuthority)
    {
        app.Use(async (context, next) =>
        {
            var userId = context.Request.Headers["X-Test-User"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(userId))
            {
                userId = ArtifactOwnerTestUserId;
            }

            var role = context.Request.Headers["X-Test-Role"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(role))
            {
                role = "Engineer";
            }

            context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, role)
            ], "PreviewNodeTest"));
            context.Items["CurrentUser"] = new ClearVision.Product.Desktop.Middleware.UserSession
            {
                UserId = userId,
                Username = "Preview Test Engineer",
                Role = role
            };

            if (enrichDraftAuthority &&
                HttpMethods.IsPost(context.Request.Method) &&
                context.Request.Path == "/api/flows/preview-node")
            {
                var enrichedBody = await CreateEnrichedRequestBodyAsync(
                    context,
                    projectRepository,
                    flowStorage);
                if (enrichedBody != null)
                {
                    await using (enrichedBody)
                    {
                        context.Request.Body = enrichedBody;
                        context.Request.ContentLength = enrichedBody.Length;
                        await next();
                    }

                    return;
                }
            }

            await next();
        });
    }

    private static async Task<MemoryStream?> CreateEnrichedRequestBodyAsync(
        HttpContext context,
        IProjectRepository projectRepository,
        IProjectFlowStorage flowStorage)
    {
        context.Request.EnableBuffering();
        using var reader = new StreamReader(
            context.Request.Body,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            leaveOpen: true);
        var payload = await reader.ReadToEndAsync(context.RequestAborted);
        context.Request.Body.Position = 0;
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        PreviewNodeRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PreviewNodeRequest>(payload, RequestJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (request == null)
        {
            return null;
        }

        var project = await projectRepository.GetByIdFreshAsync(request.ProjectId);
        if (project == null)
        {
            return null;
        }

        request.ExpectedProjectRevision = project.PersistenceRevision;
        request.ConfirmationId = Guid.NewGuid().ToString("D");
        request.AuditId = Guid.NewGuid().ToString("D");

        return new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(request, RequestJsonOptions));
    }

    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed class CountingOperatorExecutor : IOperatorExecutor
{
    private readonly IOperatorExecutor _inner;

    public CountingOperatorExecutor(IOperatorExecutor inner)
    {
        _inner = inner;
    }

    public OperatorType OperatorType => _inner.OperatorType;

    public int ExecuteCount { get; private set; }
    public Operator? LastExecutedOperator { get; private set; }

    public Task<OperatorExecutionOutput> ExecuteAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default)
    {
        ExecuteCount++;
        LastExecutedOperator = @operator;
        return _inner.ExecuteAsync(@operator, inputs, cancellationToken);
    }

    public ValidationResult ValidateParameters(Operator @operator)
    {
        return _inner.ValidateParameters(@operator);
    }
}

internal sealed class FixedOutputOperatorExecutor : IOperatorExecutor
{
    private readonly Dictionary<string, object> _output;

    public FixedOutputOperatorExecutor(OperatorType operatorType, Dictionary<string, object> output)
    {
        OperatorType = operatorType;
        _output = output;
    }

    public OperatorType OperatorType { get; }

    public Task<OperatorExecutionOutput> ExecuteAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>(_output, StringComparer.OrdinalIgnoreCase)));

    public ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
