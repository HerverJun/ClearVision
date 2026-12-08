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
public class PreviewNodeEndpointsTests
{
    [Fact]
    public async Task PreviewNode_UsesBreakAtOperatorAndReturnsTargetOutput()
    {
        var projectId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var outputBytes = new byte[] { 1, 2, 3, 4 };
        DebugOptions? capturedOptions = null;
        OperatorFlow? capturedFlow = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
        {
            flowExecution.ExecuteDebugWithSnapshotAsync(
                    Arg.Any<ExecutionSnapshot>(),
                    Arg.Any<DebugOptions>(),
                    Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<ClearVision.Product.Core.ProjectVariables.ProjectVariableExecutionContext?>(),
                    Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    capturedFlow = callInfo.ArgAt<ExecutionSnapshot>(0).CreateExecutionFlow();
                    capturedOptions = callInfo.ArgAt<DebugOptions>(1);

                    return Task.FromResult(new FlowDebugExecutionResult
                    {
                        IsSuccess = true,
                        DebugSessionId = debugSessionId,
                        ExecutionTimeMs = 12,
                        IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                        {
                            [targetNodeId] = new()
                            {
                                ["Image"] = outputBytes,
                                ["Score"] = 0.95
                            }
                        },
                        DebugOperatorResults = new List<OperatorDebugResult>
                        {
                            new()
                            {
                                OperatorId = targetNodeId,
                                OperatorName = "Threshold",
                                IsSuccess = true,
                                ExecutionOrder = 0,
                                ExecutionTimeMs = 12
                            }
                        }
                    });
                });
        });

        var request = new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId,
            DebugSessionId = debugSessionId,
            ImageFormat = ".bmp",
            Parameters = new Dictionary<string, object>
            {
                ["Threshold"] = 180
            },
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(
                    targetNodeId,
                    "Threshold",
                    OperatorType.Thresholding,
                    parameters: new Dictionary<string, object> { ["Threshold"] = 128 }))
        };

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", request);

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        var payload = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("targetNodeId").GetGuid().Should().Be(targetNodeId);
        document.RootElement.GetProperty("debugSessionId").GetGuid().Should().Be(debugSessionId);
        document.RootElement.GetProperty("outputImageBase64").GetString().Should().Be(Convert.ToBase64String(outputBytes));
        document.RootElement.GetProperty("executedOperators").GetArrayLength().Should().Be(1);
        var oldClientObservationIdentity = document.RootElement.GetProperty("observation").GetProperty("identity");
        oldClientObservationIdentity.GetProperty("clientRequestSequence").ValueKind.Should().Be(JsonValueKind.Null);
        oldClientObservationIdentity.GetProperty("flowRevision").ValueKind.Should().Be(JsonValueKind.Null);

        capturedOptions.Should().NotBeNull();
        capturedOptions!.BreakAtOperatorId.Should().Be(targetNodeId);
        capturedOptions.DebugSessionId.Should().Be(debugSessionId);
        capturedOptions.ImageFormat.Should().Be(".bmp");
        capturedOptions.EnableIntermediateCache.Should().BeTrue();

        capturedFlow.Should().NotBeNull();
        var thresholdParameter = capturedFlow!.Operators
            .Single(op => op.Id == targetNodeId)
            .Parameters
            .Single(param => param.Name == "Threshold")
            .GetValue();

        ReadIntValue(thresholdParameter).Should().Be(180);
    }

    [Fact]
    public async Task PreviewNode_ArtifactModeReferences_ReturnsArtifactRefsAndSafeBlobEndpoint()
    {
        var projectId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var imageBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };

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
                    ExecutionTimeMs = 12,
                    IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
                    {
                        [targetNodeId] = new()
                        {
                            ["Image"] = imageBytes,
                            ["Score"] = 0.95
                        }
                    },
                    DebugOperatorResults = new List<OperatorDebugResult>
                    {
                        new()
                        {
                            OperatorId = targetNodeId,
                            OperatorName = "Threshold",
                            IsSuccess = true,
                            ExecutionOrder = 0,
                            ExecutionTimeMs = 12
                        }
                    }
                }));
        });

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId,
            DebugSessionId = debugSessionId,
            ClientRequestSequence = 10,
            FlowRevision = 20,
            ArtifactMode = "references",
            InputImageBase64 = Convert.ToBase64String(imageBytes),
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("inputImageBase64").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("outputImageBase64").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("outputData").GetProperty("Score").GetDouble().Should().Be(0.95);

        var artifacts = document.RootElement.GetProperty("artifacts").EnumerateArray().ToList();
        artifacts.Should().HaveCountGreaterThanOrEqualTo(2);
        artifacts.Should().OnlyContain(artifact =>
            artifact.GetProperty("artifactId").GetString()!.Length == 43 &&
            artifact.GetProperty("contentType").GetString() == "image/png" &&
            artifact.GetProperty("length").GetInt64() == imageBytes.Length);
        artifacts.Should().Contain(artifact => artifact.GetProperty("role").GetString() == "inputImage");
        artifacts.Should().Contain(artifact => artifact.GetProperty("role").GetString() == "outputImage");

        var artifactId = artifacts.First().GetProperty("artifactId").GetString()!;
        using var artifactResponse = await host.Client.GetAsync($"/api/preview-artifacts/{artifactId}");
        artifactResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        artifactResponse.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        artifactResponse.Content.Headers.ContentLength.Should().Be(imageBytes.Length);
        artifactResponse.Headers.CacheControl!.NoStore.Should().BeTrue();
        artifactResponse.Headers.ETag!.Tag.Should().StartWith("\"sha256-");
        artifactResponse.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        (await artifactResponse.Content.ReadAsByteArrayAsync()).Should().Equal(imageBytes);

        using var otherUserReadRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/preview-artifacts/{artifactId}");
        otherUserReadRequest.Headers.Add("X-Test-User", OtherArtifactTestUserId);
        using var otherUserReadResponse = await host.Client.SendAsync(otherUserReadRequest);
        otherUserReadResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        using var otherUserDeleteRequest = new HttpRequestMessage(HttpMethod.Delete, $"/api/preview-artifacts/{artifactId}");
        otherUserDeleteRequest.Headers.Add("X-Test-User", OtherArtifactTestUserId);
        using var otherUserDeleteResponse = await host.Client.SendAsync(otherUserDeleteRequest);
        otherUserDeleteResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        using var ownerReadAfterDeniedDelete = await host.Client.GetAsync($"/api/preview-artifacts/{artifactId}");
        ownerReadAfterDeniedDelete.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);

        using var pathInjection = await host.Client.GetAsync("/api/preview-artifacts/..%2Fsecret");
        pathInjection.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        using var doubleEncodedPath = await host.Client.GetAsync("/api/preview-artifacts/..%252Fsecret");
        doubleEncodedPath.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        using var overlongToken = await host.Client.GetAsync($"/api/preview-artifacts/{new string('a', 44)}");
        overlongToken.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        var variantArtifactId = MutateArtifactId(artifactId);
        using var variantResponse = await host.Client.GetAsync($"/api/preview-artifacts/{variantArtifactId}");
        variantResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        using var deleteResponse = await host.Client.DeleteAsync($"/api/preview-artifacts/{artifactId}");
        deleteResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);
        using var afterDelete = await host.Client.GetAsync($"/api/preview-artifacts/{artifactId}");
        afterDelete.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        var remainingArtifactId = artifacts
            .Select(item => item.GetProperty("artifactId").GetString()!)
            .First(item => item != artifactId);
        var store = host.Services.GetRequiredService<PreviewArtifactStore>();
        store.RevokeOwner(new PreviewArtifactOwnerScope(
                projectId,
                targetNodeId,
                debugSessionId,
                10,
                20,
                ArtifactOwnerTestUserId))
            .Should()
            .BeGreaterThan(0);
        using var afterRevoke = await host.Client.GetAsync($"/api/preview-artifacts/{remainingArtifactId}");
        afterRevoke.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PreviewNode_WithChineseFileImageAcquisitionFlowData_ShouldRejectBeforeFileDispatch()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ClearVision-预览链路-{Guid.NewGuid():N}");
        var filePath = Path.Combine(directory, "中文文件名-样张.png");
        Directory.CreateDirectory(directory);

        try
        {
            using var sourceImage = new Mat(12, 16, MatType.CV_8UC3, new Scalar(32, 128, 240));
            File.WriteAllBytes(filePath, sourceImage.ToBytes(".png"));

            var project = new Project("preview-image-acquisition");
            var acquisitionId = Guid.NewGuid();
            var acquisitionOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
            var thresholdId = Guid.NewGuid();
            var thresholdInputPort = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
            var thresholdOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
            var debugSessionId = Guid.NewGuid();

            var acquisition = CreateOperatorDto(
                acquisitionId,
                "ImageAcquisition",
                OperatorType.ImageAcquisition,
                outputPorts: [acquisitionOutputPort],
                parameters: new Dictionary<string, object>
                {
                    ["SourceType"] = "文件",
                    ["FilePath"] = filePath
                });
            var threshold = CreateOperatorDto(
                thresholdId,
                "Threshold",
                OperatorType.Thresholding,
                inputPorts: [thresholdInputPort],
                outputPorts: [thresholdOutputPort],
                parameters: new Dictionary<string, object>
                {
                    ["Threshold"] = 127.0,
                    ["Type"] = "0",
                    ["MaxValue"] = 255.0
                });

            var acquisitionExecutor = new CountingOperatorExecutor(
                new ImageAcquisitionOperator(
                    NullLogger<ImageAcquisitionOperator>.Instance,
                    Substitute.For<ICameraManager>()));
            await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
                project,
                new ProjectVariableSessionRegistry(),
                [
                    acquisitionExecutor,
                    new ThresholdOperator(NullLogger<ThresholdOperator>.Instance)
                ]);

            using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
            {
                ProjectId = project.Id,
                TargetNodeId = thresholdId,
                DebugSessionId = debugSessionId,
                ClientRequestSequence = 11,
                FlowRevision = 22,
                ArtifactMode = "references",
                FlowData = CreateUpdateFlowRequest(
                    acquisition,
                    threshold,
                    CreateConnection(acquisitionId, acquisitionOutputPort.Id, thresholdId, thresholdInputPort.Id))
            });

            var payload = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest, payload);
            payload.Should().Contain("ADMISSION_DRAFT_PREVIEW_SIDE_EFFECT_BLOCKED");
            acquisitionExecutor.ExecuteCount.Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PreviewNode_WithFileImageAcquisitionTargetAndRuntimeImage_ShouldUseProvidedImage()
    {
        var project = new Project("preview-runtime-image-acquisition");
        var acquisitionId = Guid.NewGuid();
        var acquisitionOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var inputImage = CreateBinaryPreviewImageBytes();

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new ImageAcquisitionOperator(
                    NullLogger<ImageAcquisitionOperator>.Instance,
                    Substitute.For<ICameraManager>())
            ]);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = acquisitionId,
            InputImageBase64 = Convert.ToBase64String(inputImage),
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(
                    acquisitionId,
                    "ImageAcquisition",
                    OperatorType.ImageAcquisition,
                    outputPorts: [acquisitionOutputPort],
                    parameters: new Dictionary<string, object>
                    {
                        ["SourceType"] = "File",
                        ["FilePath"] = string.Empty
                    }))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
        document.RootElement.GetProperty("outputImageBase64").GetString().Should().NotBeNullOrWhiteSpace();
        document.RootElement.GetProperty("outputData").GetProperty("Source").GetString().Should().Be("provided-image");
    }

    [Fact]
    public async Task PreviewNode_WithDownstreamTargetAndRuntimeImageAcquisitionUpstream_ShouldUseProvidedImage()
    {
        var project = new Project("preview-runtime-image-downstream");
        var acquisitionId = Guid.NewGuid();
        var acquisitionOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var thresholdId = Guid.NewGuid();
        var thresholdInputPort = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var thresholdOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var inputImage = CreateBinaryPreviewImageBytes();

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new ImageAcquisitionOperator(
                    NullLogger<ImageAcquisitionOperator>.Instance,
                    Substitute.For<ICameraManager>()),
                new ThresholdOperator(NullLogger<ThresholdOperator>.Instance)
            ]);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = thresholdId,
            InputImageBase64 = Convert.ToBase64String(inputImage),
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(
                    acquisitionId,
                    "ImageAcquisition",
                    OperatorType.ImageAcquisition,
                    outputPorts: [acquisitionOutputPort],
                    parameters: new Dictionary<string, object>
                    {
                        ["SourceType"] = "File",
                        ["FilePath"] = string.Empty
                    }),
                CreateOperatorDto(
                    thresholdId,
                    "Threshold",
                    OperatorType.Thresholding,
                    inputPorts: [thresholdInputPort],
                    outputPorts: [thresholdOutputPort],
                    parameters: new Dictionary<string, object>
                    {
                        ["Threshold"] = 127.0,
                        ["Type"] = "0",
                        ["MaxValue"] = 255.0
                    }),
                CreateConnection(acquisitionId, acquisitionOutputPort.Id, thresholdId, thresholdInputPort.Id))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
        document.RootElement.GetProperty("outputImageBase64").GetString().Should().NotBeNullOrWhiteSpace();
        payload.Should().NotContain("FilePath is required");
    }


    [Fact]
    public async Task PreviewNode_WithExplicitMissingFilePathAndRuntimeImage_ShouldRejectBeforeFileDispatch()
    {
        var project = new Project("preview-explicit-missing-file");
        var acquisitionId = Guid.NewGuid();
        var acquisitionOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-preview-{Guid.NewGuid():N}.png");

        var acquisitionExecutor = new CountingOperatorExecutor(
            new ImageAcquisitionOperator(
                NullLogger<ImageAcquisitionOperator>.Instance,
                Substitute.For<ICameraManager>()));
        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                acquisitionExecutor
            ]);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = acquisitionId,
            InputImageBase64 = Convert.ToBase64String(CreateBinaryPreviewImageBytes()),
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(
                    acquisitionId,
                    "ImageAcquisition",
                    OperatorType.ImageAcquisition,
                    outputPorts: [acquisitionOutputPort],
                    parameters: new Dictionary<string, object>
                    {
                        ["SourceType"] = "File",
                        ["FilePath"] = missingPath
                    }))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest, payload);
        payload.Should().Contain("ADMISSION_DRAFT_PREVIEW_SIDE_EFFECT_BLOCKED");
        acquisitionExecutor.ExecuteCount.Should().Be(0);
    }

    [Fact]
    public async Task PreviewNode_WithFileImageAcquisitionTargetWithoutRuntimeImage_ShouldKeepClearMissingInputFailure()
    {
        var project = new Project("preview-missing-runtime-image");
        var acquisitionId = Guid.NewGuid();
        var acquisitionOutputPort = CreatePort("Image", PortDataType.Image, PortDirection.Output);

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new ImageAcquisitionOperator(
                    NullLogger<ImageAcquisitionOperator>.Instance,
                    Substitute.For<ICameraManager>())
            ]);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = acquisitionId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(
                    acquisitionId,
                    "ImageAcquisition",
                    OperatorType.ImageAcquisition,
                    outputPorts: [acquisitionOutputPort],
                    parameters: new Dictionary<string, object>
                    {
                        ["SourceType"] = "File",
                        ["FilePath"] = string.Empty
                    }))
        });

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(payload);
        document.RootElement.GetProperty("errorMessage").GetString()
            .Should().Contain("FilePath is required when SourceType is File and no runtime Image input was provided.");
    }

}
