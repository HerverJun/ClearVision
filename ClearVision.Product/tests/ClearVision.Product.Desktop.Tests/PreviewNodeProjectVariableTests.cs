using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Observation;
using ClearVision.Product.Desktop.PreviewArtifacts;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;
using DetectionResultValue = ClearVision.Product.Core.ValueObjects.DetectionResult;
using static ClearVision.Product.Desktop.Tests.PreviewNodeTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public class PreviewNodeProjectVariableTests
{
    [Fact]
    public async Task PreviewNode_WithProjectVariables_ShouldPropagateSourceToTargetInPreviewClone()
    {
        var variableId = Guid.NewGuid();
        var unrelatedVariableId = Guid.NewGuid();
        var sourcePortId = Guid.NewGuid();
        var unrelatedPortId = Guid.NewGuid();
        var targetInputPortId = Guid.NewGuid();
        var targetParameterId = Guid.NewGuid();
        var source = CreateOperatorDto(
            Guid.NewGuid(),
            "Source",
            OperatorType.Thresholding,
            outputPorts:
            [
                new PortDto
                {
                    Id = sourcePortId,
                    Name = "Count",
                    DataType = PortDataType.Integer,
                    Direction = PortDirection.Output
                }
            ]);
        var unrelated = CreateOperatorDto(
            Guid.NewGuid(),
            "Unrelated",
            OperatorType.Thresholding,
            outputPorts:
            [
                new PortDto
                {
                    Id = unrelatedPortId,
                    Name = "Count",
                    DataType = PortDataType.Integer,
                    Direction = PortDirection.Output
                }
            ]);
        var target = CreateOperatorDto(
            Guid.NewGuid(),
            "Target",
            OperatorType.ResultJudgment,
            inputPorts:
            [
                new PortDto
                {
                    Id = targetInputPortId,
                    Name = "Image",
                    DataType = PortDataType.Image,
                    Direction = PortDirection.Input
                }
            ],
            parameters: new Dictionary<string, object> { ["ExpectedCount"] = 0 });
        target.Parameters.Single().Id = targetParameterId;

        var schema = CreatePreviewVariableSchema(variableId, 0L);
        schema.Variables.Add(new ProjectGlobalVariableDefinition
        {
            Id = unrelatedVariableId,
            Name = "stats.unrelated",
            DisplayName = "Unrelated",
            ValueType = ProjectGlobalVariableValueType.Int64,
            InitialValue = JsonSerializer.SerializeToElement(0L),
            ManualWriteAllowed = true
        });
        schema.SourceBindings.Add(new ProjectGlobalVariableSourceBinding
        {
            Id = Guid.NewGuid(),
            VariableId = variableId,
            OperatorId = source.Id,
            OutputPortId = sourcePortId,
            OperatorName = source.Name,
            OutputPortName = "Count"
        });
        schema.SourceBindings.Add(new ProjectGlobalVariableSourceBinding
        {
            Id = Guid.NewGuid(),
            VariableId = unrelatedVariableId,
            OperatorId = unrelated.Id,
            OutputPortId = unrelatedPortId,
            OperatorName = unrelated.Name,
            OutputPortName = "Count"
        });
        schema.TargetBindings.Add(new ProjectGlobalVariableTargetBinding
        {
            Id = Guid.NewGuid(),
            VariableId = variableId,
            OperatorId = target.Id,
            ParameterId = targetParameterId,
            OperatorName = target.Name,
            ParameterName = "ExpectedCount"
        });
        var project = new Project("preview-project");
        project.UpdateGlobalVariables(schema);
        var registry = new ProjectVariableSessionRegistry();
        var formalSession = registry.GetOrCreate(project.Id, schema);
        formalSession.SetValue(variableId, 2L, ProjectVariableUpdatedBy.StudioManual);

        var sourceExecutor = Substitute.For<IOperatorExecutor>();
        sourceExecutor.OperatorType.Returns(OperatorType.Thresholding);
        sourceExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Count"] = 7L
            })));
        sourceExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());

        var targetExecutor = Substitute.For<IOperatorExecutor>();
        targetExecutor.OperatorType.Returns(OperatorType.ResultJudgment);
        targetExecutor.ExecuteAsync(
                Arg.Any<Operator>(),
                Arg.Is<Dictionary<string, object>>(inputs => Convert.ToInt64(inputs["ExpectedCount"]) == 7L),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Seen"] = 7L
            })));
        targetExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            registry,
            [sourceExecutor, targetExecutor]);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = target.Id,
            FlowData = CreateUpdateFlowRequest(
                source,
                unrelated,
                target,
                CreateConnection(source.Id, sourcePortId, target.Id, targetInputPortId))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
        document.RootElement.GetProperty("outputData").GetProperty("Seen").GetInt64().Should().Be(7L);
        formalSession.TryGetSnapshot(variableId, out var formal).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(formal.Value).Should().Be(2L);
        formal.Version.Should().Be(1);
        formal.UpdatedBy.Should().Be(ProjectVariableUpdatedBy.StudioManual);
    }

    [Fact]
    public async Task PreviewNode_WithVariableIncrement_ShouldUseCurrentFormalSnapshotAndNotCommit()
    {
        var variableId = Guid.NewGuid();
        var increment = CreateOperatorDto(
            Guid.NewGuid(),
            "Increment",
            OperatorType.VariableIncrement,
            parameters: new Dictionary<string, object>
            {
                ["Scope"] = "Project",
                ["VariableId"] = variableId.ToString(),
                ["VariableName"] = "stats.count",
                ["Delta"] = 5
            });

        var schema = CreatePreviewVariableSchema(variableId, 1L);
        var project = new Project("preview-increment");
        project.UpdateGlobalVariables(schema);
        var registry = new ProjectVariableSessionRegistry();
        var formalSession = registry.GetOrCreate(project.Id, schema);
        formalSession.SetValue(variableId, 4L, ProjectVariableUpdatedBy.StudioManual);
        var accessor = new ProjectVariableExecutionContextAccessor();

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            registry,
            [
                new VariableIncrementOperator(
                    NullLogger<VariableIncrementOperator>.Instance,
                    new VariableContext(),
                    accessor)
            ],
            accessor);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = increment.Id,
            FlowData = CreateUpdateFlowRequest(increment)
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("outputData").GetProperty("NewValue").GetInt64().Should().Be(9L);
        formalSession.TryGetSnapshot(variableId, out var formal).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(formal.Value).Should().Be(4L);
        formal.Version.Should().Be(1);
        formal.UpdatedBy.Should().Be(ProjectVariableUpdatedBy.StudioManual);
    }

    [Fact]
    public async Task PreviewNode_WithVariableReadAndSameDebugSession_ShouldReturnFreshProjectVariableValue()
    {
        var variableId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var read = CreateOperatorDto(
            Guid.NewGuid(),
            "Read",
            OperatorType.VariableRead,
            parameters: new Dictionary<string, object>
            {
                ["Scope"] = "Project",
                ["VariableId"] = variableId.ToString(),
                ["VariableName"] = "stats.count",
                ["DefaultValue"] = "0",
                ["DataType"] = "Int"
            });

        var schema = CreatePreviewVariableSchema(variableId, 1L);
        var project = new Project("preview-read-cache");
        project.UpdateGlobalVariables(schema);
        var registry = new ProjectVariableSessionRegistry();
        var formalSession = registry.GetOrCreate(project.Id, schema);
        formalSession.SetValue(variableId, 4L, ProjectVariableUpdatedBy.StudioManual);
        var accessor = new ProjectVariableExecutionContextAccessor();
        var readExecutor = new CountingOperatorExecutor(new VariableReadOperator(
            NullLogger<VariableReadOperator>.Instance,
            new VariableContext(),
            accessor));

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            registry,
            [readExecutor],
            accessor);

        var first = await PostPreviewReadAsync(host, project.Id, read, debugSessionId);
        formalSession.SetValue(variableId, 10L, ProjectVariableUpdatedBy.StudioManual);
        var second = await PostPreviewReadAsync(host, project.Id, read, debugSessionId);

        first.GetProperty("success").GetBoolean().Should().BeTrue(first.ToString());
        second.GetProperty("success").GetBoolean().Should().BeTrue(second.ToString());
        first.GetProperty("outputData").GetProperty("Value").GetInt64().Should().Be(4L);
        second.GetProperty("outputData").GetProperty("Value").GetInt64().Should().Be(10L);
        readExecutor.ExecuteCount.Should().Be(2, "Project-scope VariableRead must not reuse PreviewNode debug cache");
        formalSession.TryGetSnapshot(variableId, out var formal).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(formal.Value).Should().Be(10L);
        formal.UpdatedBy.Should().Be(ProjectVariableUpdatedBy.StudioManual);
    }

    [Fact]
    public async Task PreviewNode_WhenProjectHasNoGlobalVariables_ShouldUseExistingExecutionPath()
    {
        var project = new Project("no-global-variables");
        var targetNodeId = Guid.NewGuid();

        await using var host = await PreviewNodeTestHost.CreateAsync(
            flowExecution =>
            {
                flowExecution.ExecuteDebugWithSnapshotAsync(
                        Arg.Any<ExecutionSnapshot>(),
                        Arg.Any<DebugOptions>(),
                        Arg.Any<Dictionary<string, object>?>(),
                        Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                        Arg.Any<CancellationToken>())
                    .Returns(Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                        {
                            [targetNodeId] = new() { ["Value"] = 3L }
                        }
                    }));
            },
            projectRepository => projectRepository.GetByIdFreshAsync(project.Id).Returns(project));

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Target", OperatorType.ResultJudgment))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PreviewNode_WithDeletedProjectAndInlineFlow_ShouldRejectBeforeExecution()
    {
        var projectId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        IFlowExecutionService? flowExecution = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(
            configuredFlowExecution =>
            {
                flowExecution = configuredFlowExecution;
                configuredFlowExecution.ExecuteDebugWithSnapshotAsync(
                        Arg.Any<ExecutionSnapshot>(),
                        Arg.Any<DebugOptions>(),
                        Arg.Any<Dictionary<string, object>?>(),
                        Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                        Arg.Any<CancellationToken>())
                    .Returns(Task.FromResult(new FlowDebugExecutionResult { IsSuccess = true }));
            },
            projectRepository => projectRepository.GetByIdFreshAsync(projectId).Returns((Project?)null));

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Target", OperatorType.ResultJudgment))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        var payload = await response.Content.ReadAsStringAsync();
        payload.Should().Contain("ADMISSION_PROJECT_NOT_ACTIVE");
        await flowExecution!.DidNotReceiveWithAnyArgs().ExecuteDebugWithSnapshotAsync(
            Arg.Any<ExecutionSnapshot>(),
            Arg.Any<DebugOptions>(),
            Arg.Any<Dictionary<string, object>?>(),
            Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreviewNode_WithInlineSideEffectOperator_ShouldRejectBeforeDebugExecution()
    {
        var projectId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        IFlowExecutionService? flowExecution = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(configuredFlowExecution =>
        {
            flowExecution = configuredFlowExecution;
            configuredFlowExecution.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(new FlowDebugExecutionResult { IsSuccess = true }));
        });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "HttpRequest", OperatorType.HttpRequest))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        var payload = await response.Content.ReadAsStringAsync();
        payload.Should().Contain("ADMISSION_DRAFT_PREVIEW_SIDE_EFFECT_BLOCKED");
        await flowExecution!.DidNotReceiveWithAnyArgs().ExecuteDebugWithSnapshotAsync(
            Arg.Any<ExecutionSnapshot>(),
            Arg.Any<DebugOptions>(),
            Arg.Any<Dictionary<string, object>?>(),
            Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
            Arg.Any<CancellationToken>());
    }

}
