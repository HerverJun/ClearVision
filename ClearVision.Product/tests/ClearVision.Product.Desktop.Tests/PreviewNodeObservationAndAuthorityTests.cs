using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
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
public class PreviewNodeObservationAndAuthorityTests
{
    [Fact]
    public async Task PreviewNode_ShouldReturnObservationEnvelopeForSuccessfulPreview()
    {
        var projectId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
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
                    DebugSessionId = debugSessionId,
                    ExecutionTimeMs = 21,
                    IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                    {
                        [targetNodeId] = new()
                        {
                            ["Score"] = 0.98d,
                            ["Seen"] = 3L
                        }
                    },
                    DebugOperatorResults =
                    [
                        new OperatorDebugResult
                        {
                            OperatorId = targetNodeId,
                            OperatorName = "Threshold",
                            IsSuccess = true,
                            ExecutionOrder = 0,
                            ExecutionTimeMs = 21
                        }
                    ]
                }));
        });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId,
            DebugSessionId = debugSessionId,
            ClientRequestSequence = 42,
            FlowRevision = 9,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeTrue();
        root.GetProperty("outputData").GetProperty("Score").GetDouble().Should().BeApproximately(0.98d, 0.001d);

        var observation = root.GetProperty("observation");
        observation.GetProperty("schemaVersion").GetString().Should().Be("execution-observation.v1");
        var identity = observation.GetProperty("identity");
        identity.GetProperty("projectId").GetGuid().Should().Be(projectId);
        identity.GetProperty("targetNodeId").GetGuid().Should().Be(targetNodeId);
        identity.GetProperty("debugSessionId").GetGuid().Should().Be(debugSessionId);
        identity.GetProperty("clientRequestSequence").GetInt64().Should().Be(42);
        identity.GetProperty("flowRevision").GetInt64().Should().Be(9);
        identity.GetProperty("runId").ValueKind.Should().Be(JsonValueKind.Null);

        var outcome = observation.GetProperty("outcome");
        outcome.GetProperty("success").GetBoolean().Should().BeTrue();
        outcome.GetProperty("executionTimeMs").GetInt64().Should().Be(21);
        outcome.GetProperty("executedOperatorCount").GetInt32().Should().Be(1);
        observation.GetProperty("summary").EnumerateArray()
            .Should().Contain(item => item.GetProperty("key").GetString() == "Score");
    }

    [Fact]
    public async Task PreviewNode_ShouldReturnObservationEnvelopeForExecutionFailure()
    {
        var projectId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
        {
            flowExecution.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(new FlowDebugExecutionResult
                {
                    IsSuccess = false,
                    DebugSessionId = debugSessionId,
                    ExecutionTimeMs = 17,
                    ErrorMessage = "Target failed",
                    DebugOperatorResults =
                    [
                        new OperatorDebugResult
                        {
                            OperatorId = targetNodeId,
                            OperatorName = "Threshold",
                            IsSuccess = false,
                            ExecutionOrder = 0,
                            ExecutionTimeMs = 17,
                            ErrorMessage = "Target failed",
                            OutputSnapshot = new Dictionary<string, object>
                            {
                                ["Score"] = 0.42d
                            }
                        }
                    ]
                }));
        });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId,
            DebugSessionId = debugSessionId,
            ClientRequestSequence = 43,
            FlowRevision = 10,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("outputData").GetProperty("Score").GetDouble().Should().BeApproximately(0.42d, 0.001d);

        var observation = root.GetProperty("observation");
        observation.GetProperty("identity").GetProperty("clientRequestSequence").GetInt64().Should().Be(43);
        observation.GetProperty("identity").GetProperty("flowRevision").GetInt64().Should().Be(10);
        var outcome = observation.GetProperty("outcome");
        outcome.GetProperty("success").GetBoolean().Should().BeFalse();
        outcome.GetProperty("errorMessage").GetString().Should().Contain("Target failed");
        outcome.GetProperty("failedOperatorId").GetGuid().Should().Be(targetNodeId);
        outcome.GetProperty("failedOperatorName").GetString().Should().Be("Threshold");
    }

    [Fact]
    public async Task PreviewNode_ShouldRejectUnsafeClientObservationIdentityValues()
    {
        await using var host = await PreviewNodeTestHost.CreateAsync(_ => { });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = Guid.NewGuid(),
            ClientRequestSequence = -1,
            FlowRevision = 0
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        var payload = await response.Content.ReadAsStringAsync();
        payload.Should().Contain("clientRequestSequence");
    }

    [Fact]
    public async Task PreviewNode_ShouldRejectEmptyProjectIdWithAdmissionMessage()
    {
        var targetNodeId = Guid.NewGuid();
        await using var host = await PreviewNodeTestHost.CreateAsync(_ => { });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.Empty,
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        var payload = await response.Content.ReadAsStringAsync();
        payload.Should().Contain("ADMISSION_PROJECT_REQUIRED");
        payload.Should().Contain("active projectId is required");
    }

    [Fact]
    public async Task PreviewNode_MissingDraftAuthority_ShouldFailClosedWhenTestEnrichmentIsDisabled()
    {
        var targetNodeId = Guid.NewGuid();
        await using var host = await PreviewNodeTestHost.CreateAsync(
            _ => { },
            enrichDraftAuthority: false);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ADMISSION_DRAFT_REVISION_REQUIRED");
    }

    [Fact]
    public async Task PreviewNode_StaleDraftRevision_ShouldFailClosedWhenTestEnrichmentIsDisabled()
    {
        var project = new Project("stale-preview-authority");
        var targetNodeId = Guid.NewGuid();
        await using var host = await PreviewNodeTestHost.CreateAsync(
            _ => { },
            configureProjectRepository: repository =>
                repository.GetByIdFreshAsync(project.Id).Returns(project),
            enrichDraftAuthority: false);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = targetNodeId,
            ExpectedProjectRevision = project.PersistenceRevision + 1,
            ConfirmationId = Guid.NewGuid().ToString("D"),
            AuditId = Guid.NewGuid().ToString("D"),
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ADMISSION_DRAFT_REVISION_REQUIRED");
    }

    [Fact]
    public async Task PreviewNode_StaleClientCapabilityManifest_ShouldUseServerDerivedCapabilities()
    {
        var project = new Project("server-derived-preview-authority");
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
                    .Returns(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        OperatorResults =
                        [
                            new OperatorExecutionResult
                            {
                                OperatorId = targetNodeId,
                                OperatorName = "Threshold",
                                IsSuccess = true,
                                OutputData = new Dictionary<string, object>()
                            }
                        ]
                    });
            },
            configureProjectRepository: repository =>
                repository.GetByIdFreshAsync(project.Id).Returns(project),
            enrichDraftAuthority: false);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new
        {
            ProjectId = project.Id,
            TargetNodeId = targetNodeId,
            ExpectedProjectRevision = project.PersistenceRevision,
            CapabilityManifest = new[] { ExecutionSideEffect.NetworkWrite.ToString() },
            ConfirmationId = Guid.NewGuid().ToString("D"),
            AuditId = Guid.NewGuid().ToString("D"),
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        payload.Should().NotContain("ADMISSION_CAPABILITY_MANIFEST_MISMATCH");
    }

    [Fact]
    public async Task PreviewNode_ShouldDowngradeSingleUnsafeValueWithoutEndpointFailure()
    {
        var targetNodeId = Guid.NewGuid();
        var circular = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        circular["Self"] = circular;

        using var mat = new Mat(1, 1, MatType.CV_8UC1, Scalar.All(255));
        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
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
                    ExecutionTimeMs = 5,
                    IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                    {
                        [targetNodeId] = new()
                        {
                            ["Score"] = 0.95d,
                            ["Unsafe"] = new UnsafePreviewValue(),
                            ["Loop"] = circular,
                            ["Matrix"] = mat,
                            ["BadNumber"] = double.NaN
                        }
                    },
                    DebugOperatorResults =
                    [
                        new OperatorDebugResult
                        {
                            OperatorId = targetNodeId,
                            OperatorName = "Unsafe",
                            IsSuccess = true,
                            ExecutionOrder = 0
                        }
                    ]
                }));
        });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Unsafe", OperatorType.Thresholding))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        var outputData = document.RootElement.GetProperty("outputData");
        outputData.GetProperty("Score").GetDouble().Should().BeApproximately(0.95d, 0.001d);
        outputData.GetProperty("Unsafe").GetProperty("kind").GetString().Should().Be("object");
        outputData.GetProperty("Loop").GetProperty("Self").GetProperty("kind").GetString().Should().Be("circular");
        outputData.GetProperty("Matrix").GetProperty("kind").GetString().Should().Be("matrix");
        outputData.GetProperty("BadNumber").GetProperty("kind").GetString().Should().Be("nonFiniteNumber");
        document.RootElement.GetProperty("observation").GetProperty("diagnostics").EnumerateArray()
            .Should().NotContain(item => item.GetProperty("code").GetString() == "getter-error");
    }

    [Fact]
    public async Task PreviewNode_ShouldFailSoftForAdversarialObservationValues()
    {
        var targetNodeId = Guid.NewGuid();
        var nodeOutput = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Score"] = 0.95d,
            ["Seen"] = 7L,
            ["ThrowingToString"] = new ThrowingToStringPreviewValue(),
            ["ThrowingGetter"] = new UnsafePreviewValue(),
            ["ThrowingEnumerable"] = new ThrowingEnumerable(),
            ["Objects"] = new CountingInfiniteEnumerable(),
            [new string('K', 3_000)] = new string('x', 20_000),
            ["Nan"] = double.NaN,
            ["Infinity"] = float.PositiveInfinity,
            ["Bytes"] = new byte[] { 1, 2, 3, 4 }
        };
        using var mat = new Mat(1, 1, MatType.CV_8UC1, Scalar.All(255));
        using var wrapper = new ImageWrapper(new Mat(1, 1, MatType.CV_8UC1, Scalar.All(128)));
        nodeOutput["Matrix"] = mat;
        nodeOutput["Wrapper"] = wrapper;
        for (var index = 0; index < 10_000; index++)
        {
            nodeOutput[$"ZField{index:D05}"] = new string('z', 8_000);
        }

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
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
                    ExecutionTimeMs = 5,
                    IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                    {
                        [targetNodeId] = nodeOutput
                    },
                    DebugOperatorResults =
                    [
                        new OperatorDebugResult
                        {
                            OperatorId = targetNodeId,
                            OperatorName = "Adversarial",
                            IsSuccess = true,
                            ExecutionOrder = 0
                        }
                    ]
                }));
        });

        var stopwatch = Stopwatch.StartNew();
        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Adversarial", OperatorType.Thresholding))
        });
        stopwatch.Stop();

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        ((CountingInfiniteEnumerable)nodeOutput["Objects"]).MoveNextCount.Should().Be(0);
        ((ThrowingEnumerable)nodeOutput["ThrowingEnumerable"]).GetEnumeratorCallCount.Should().Be(0);

        using var document = JsonDocument.Parse(payload);
        var outputData = document.RootElement.GetProperty("outputData");
        outputData.GetProperty("Score").GetDouble().Should().BeApproximately(0.95d, 0.001d);
        outputData.GetProperty("Seen").GetInt64().Should().Be(7L);
        outputData.GetProperty("ThrowingToString").GetProperty("kind").GetString().Should().Be("object");
        outputData.GetProperty("ThrowingGetter").GetProperty("kind").GetString().Should().Be("object");
        outputData.GetProperty("ThrowingEnumerable").GetProperty("kind").GetString().Should().Be("unsupportedEnumerable");
        outputData.GetProperty("Objects").GetProperty("kind").GetString().Should().Be("unsupportedEnumerable");
        outputData.GetProperty("Matrix").GetProperty("kind").GetString().Should().Be("matrix");
        outputData.GetProperty("Wrapper").GetProperty("kind").GetString().Should().Be("image");
        outputData.GetProperty("Bytes").GetProperty("kind").GetString().Should().Be("binary");
        outputData.GetProperty("Nan").GetProperty("kind").GetString().Should().Be("nonFiniteNumber");
        outputData.GetProperty("Infinity").GetProperty("kind").GetString().Should().Be("nonFiniteNumber");

        document.RootElement.GetProperty("metrics").GetProperty("diagnostics").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain("PreviewMetricsUnsupportedEnumerable");
        var observation = document.RootElement.GetProperty("observation");
        Encoding.UTF8.GetByteCount(observation.GetProperty("detail").GetRawText())
            .Should().BeLessThanOrEqualTo(ExecutionObservationProjector.MaxDetailBytes);
        observation.GetProperty("diagnostics").EnumerateArray()
            .Select(item => item.GetProperty("code").GetString())
            .Should().NotContain("getter-error");
    }

    [Fact]
    public async Task PreviewNode_ShouldBoundLargeObservationResponseJson()
    {
        var targetNodeId = Guid.NewGuid();
        var rows = Enumerable.Range(0, 64)
            .Select(row => Enumerable.Range(0, 64).ToDictionary(
                col => $"C{col:D2}",
                _ => (object)new string('x', 8_000),
                StringComparer.OrdinalIgnoreCase))
            .Cast<object>()
            .ToList();

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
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
                    ExecutionTimeMs = 5,
                    IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                    {
                        [targetNodeId] = new()
                        {
                            ["Rows"] = rows
                        }
                    },
                    DebugOperatorResults =
                    [
                        new OperatorDebugResult
                        {
                            OperatorId = targetNodeId,
                            OperatorName = "Large",
                            IsSuccess = true,
                            ExecutionOrder = 0
                        }
                    ]
                }));
        });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Large", OperatorType.Thresholding))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        payload.Length.Should().BeLessThan(900_000);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("observation").GetProperty("truncated").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("observation").GetProperty("diagnostics").EnumerateArray()
            .Should().Contain(item =>
                item.GetProperty("code").GetString() == "byte-budget" ||
                item.GetProperty("code").GetString() == "node-limit");
    }

    [Fact]
    public async Task PreviewNode_ShouldRejectOperatorRoleWithForbidden_EvenForImageSaveWithoutInput()
    {
        var targetNodeId = Guid.NewGuid();
        await using var host = await PreviewNodeTestHost.CreateAsync(_ => { });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/flows/preview-node")
        {
            Content = JsonContent.Create(new PreviewNodeRequest
            {
                ProjectId = Guid.NewGuid(),
                TargetNodeId = targetNodeId,
                FlowData = CreateUpdateFlowRequest(
                    CreateOperatorDto(targetNodeId, "Save", OperatorType.ImageSave))
            })
        };
        request.Headers.Add("X-Test-Role", "Operator");

        using var response = await host.Client.SendAsync(request);
        var payload = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden, payload);
        payload.Should().Contain("ProjectEditPermissionRequired");
    }

}
