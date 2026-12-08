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
public class PreviewNodeOperatorSemanticsTests
{
    [Fact]
    public async Task PreviewNode_BlobAnalysis_ShouldPersistMaxAreaAndReturnOnlyFilteredBlobsInArtifactPreview()
    {
        var project = new Project("preview-blob-analysis");
        var acquisitionId = Guid.NewGuid();
        var acquisitionOutput = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var blobId = Guid.NewGuid();
        var blobInput = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var blobImageOutput = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var blobListOutput = CreatePort("Blobs", PortDataType.BlobList, PortDirection.Output);
        var blobCountOutput = CreatePort("BlobCount", PortDataType.Integer, PortDirection.Output);
        var blobExecutor = new CountingOperatorExecutor(
            new BlobDetectionOperator(NullLogger<BlobDetectionOperator>.Instance));
        var acquisition = CreateOperatorDto(
            acquisitionId,
            "ImageAcquisition",
            OperatorType.ImageAcquisition,
            outputPorts: [acquisitionOutput],
            parameters: new Dictionary<string, object>
            {
                ["SourceType"] = "File",
                ["FilePath"] = string.Empty
            });
        var blob = CreateOperatorDto(
            blobId,
            "BlobAnalysis",
            OperatorType.BlobAnalysis,
            inputPorts: [blobInput],
            outputPorts: [blobImageOutput, blobListOutput, blobCountOutput],
            parameters: new Dictionary<string, object>
            {
                ["MinArea"] = 0,
                ["MaxArea"] = 200,
                ["FeatureFilter"] = string.Empty
            });
        var flowData = CreateUpdateFlowRequest(
            acquisition,
            blob,
            CreateConnection(acquisitionId, acquisitionOutput.Id, blobId, blobInput.Id));

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new ImageAcquisitionOperator(
                    NullLogger<ImageAcquisitionOperator>.Instance,
                    Substitute.For<ICameraManager>()),
                blobExecutor
            ]);

        var request = new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = blobId,
            DebugSessionId = Guid.NewGuid(),
            ClientRequestSequence = 1,
            FlowRevision = 1,
            ArtifactMode = "references",
            InputImageBase64 = Convert.ToBase64String(CreateTwoAreaBlobPreviewImageBytes()),
            FlowData = flowData
        };

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", request);
        var payload = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
        var outputData = document.RootElement.GetProperty("outputData");
        outputData.GetProperty("BlobCount").GetInt32().Should().Be(1);
        outputData.TryGetProperty("Blobs", out var blobs).Should().BeTrue();
        (blobs.ValueKind is JsonValueKind.Array or JsonValueKind.Object).Should().BeTrue(
            "the filtered Blob result remains available to the bounded preview transport");
        document.RootElement.GetProperty("observation").GetProperty("summary").EnumerateArray()
            .Should().Contain(item =>
                item.GetProperty("key").GetString() == "BlobCount" &&
                item.GetProperty("displayValue").GetString() == "1");

        blobExecutor.LastExecutedOperator.Should().NotBeNull();
        ReadIntValue(blobExecutor.LastExecutedOperator!.Parameters.Single(parameter => parameter.Name == "MaxArea").GetValue())
            .Should().Be(200);

        var outputArtifactId = document.RootElement.GetProperty("artifacts").EnumerateArray()
            .Single(artifact => artifact.GetProperty("role").GetString() == "outputImage")
            .GetProperty("artifactId").GetString()!;
        using var artifactResponse = await host.Client.GetAsync($"/api/preview-artifacts/{outputArtifactId}");
        artifactResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        using var previewImage = Cv2.ImDecode(await artifactResponse.Content.ReadAsByteArrayAsync(), ImreadModes.Color);
        CountGreenPixels(previewImage, new OpenCvSharp.Rect(6, 6, 20, 20)).Should().BeGreaterThan(0,
            "the retained Blob is marked in the preview image");
        CountGreenPixels(previewImage, new OpenCvSharp.Rect(55, 5, 40, 30)).Should().Be(0,
            "the filtered-out large Blob remains in the source background without a pass marker");

        blob.Parameters.Single(parameter => parameter.Name == "MaxArea").Value = 1000;
        request.DebugSessionId = Guid.NewGuid();
        request.ClientRequestSequence = 2;
        request.FlowRevision = 2;
        using var secondResponse = await host.Client.PostAsJsonAsync("/api/flows/preview-node", request);
        var secondPayload = await secondResponse.Content.ReadAsStringAsync();

        secondResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, secondPayload);
        using var secondDocument = JsonDocument.Parse(secondPayload);
        secondDocument.RootElement.GetProperty("outputData").GetProperty("BlobCount").GetInt32().Should().Be(2);
        secondDocument.RootElement.GetProperty("outputData").TryGetProperty("Blobs", out _).Should().BeTrue();
        ReadIntValue(blobExecutor.LastExecutedOperator!.Parameters.Single(parameter => parameter.Name == "MaxArea").GetValue())
            .Should().Be(1000);
    }

    [Fact]
    public async Task PreviewNode_BlobAnalysis_ShouldPreserveFiveItemListSemanticsAndDetailedFeatureSwitch()
    {
        var project = new Project("preview-blob-list-semantics");
        var acquisitionId = Guid.NewGuid();
        var blobId = Guid.NewGuid();
        var acquisitionOutput = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var blobInput = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var outputPorts = new List<PortDto>
        {
            CreatePort("Image", PortDataType.Image, PortDirection.Output),
            CreatePort("Blobs", PortDataType.BlobList, PortDirection.Output),
            CreatePort("BlobFeatures", PortDataType.BlobFeatureList, PortDirection.Output),
            CreatePort("BlobCount", PortDataType.Integer, PortDirection.Output)
        };
        var acquisition = CreateOperatorDto(
            acquisitionId,
            "ImageAcquisition",
            OperatorType.ImageAcquisition,
            outputPorts: [acquisitionOutput],
            parameters: new Dictionary<string, object> { ["SourceType"] = "File", ["FilePath"] = string.Empty });
        var blob = CreateOperatorDto(
            blobId,
            "BlobAnalysis",
            OperatorType.BlobAnalysis,
            inputPorts: [blobInput],
            outputPorts: outputPorts,
            parameters: new Dictionary<string, object>
            {
                ["MinArea"] = 1,
                ["MaxArea"] = 1000,
                ["Color"] = "White",
                ["OutputDetailedFeatures"] = false
            });

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new ImageAcquisitionOperator(NullLogger<ImageAcquisitionOperator>.Instance, Substitute.For<ICameraManager>()),
                new BlobDetectionOperator(NullLogger<BlobDetectionOperator>.Instance)
            ]);
        var request = new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = blobId,
            DebugSessionId = Guid.NewGuid(),
            ClientRequestSequence = 1,
            FlowRevision = 1,
            ArtifactMode = "references",
            InputImageBase64 = Convert.ToBase64String(CreateFiveBlobPreviewImageBytes()),
            FlowData = CreateUpdateFlowRequest(
                acquisition,
                blob,
                CreateConnection(acquisitionId, acquisitionOutput.Id, blobId, blobInput.Id))
        };

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", request);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        var outputData = document.RootElement.GetProperty("outputData");
        outputData.GetProperty("BlobCount").GetInt32().Should().Be(5);
        outputData.GetProperty("Blobs").GetArrayLength().Should().Be(5);
        outputData.GetProperty("BlobFeatures").GetArrayLength().Should().Be(0);
        var blobsNode = GetObservationOutputNode(document.RootElement, "Blobs");
        blobsNode.GetProperty("semanticKind").GetString().Should().Be("blob-list");
        blobsNode.GetProperty("declaredPortDataType").GetString().Should().Be("BlobList");
        blobsNode.GetProperty("visibleItemCount").GetInt32().Should().Be(5);
        blobsNode.GetProperty("totalItemCount").GetInt32().Should().Be(5);
        var firstBlob = blobsNode.GetProperty("children")[0];
        firstBlob.GetProperty("children").EnumerateArray().Select(item => item.GetProperty("name").GetString())
            .Should().Contain(["Id", "Area", "X", "Y", "Width", "Height", "CenterX", "CenterY", "Circularity"]);

        blob.Parameters.Single(parameter => parameter.Name == "OutputDetailedFeatures").Value = true;
        request.DebugSessionId = Guid.NewGuid();
        request.ClientRequestSequence = 2;
        request.FlowRevision = 2;
        using var detailedResponse = await host.Client.PostAsJsonAsync("/api/flows/preview-node", request);
        var detailedPayload = await detailedResponse.Content.ReadAsStringAsync();
        detailedResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, detailedPayload);
        using var detailedDocument = JsonDocument.Parse(detailedPayload);
        detailedDocument.RootElement.GetProperty("outputData").GetProperty("BlobFeatures").GetArrayLength().Should().Be(5);
        var featuresNode = GetObservationOutputNode(detailedDocument.RootElement, "BlobFeatures");
        featuresNode.GetProperty("semanticKind").GetString().Should().Be("blob-feature-list");
        featuresNode.GetProperty("totalItemCount").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task PreviewNode_BoxNms_ShouldExposeRealDetectionCountsInsteadOfWrapperFieldCounts()
    {
        var project = new Project("preview-box-nms-semantics");
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var sourceOutput = CreatePort("Detections", PortDataType.DetectionList, PortDirection.Output);
        var targetInput = CreatePort("Detections", PortDataType.DetectionList, PortDirection.Input, isRequired: true);
        var targetOutputs = new List<PortDto>
        {
            CreatePort("Detections", PortDataType.DetectionList, PortDirection.Output),
            CreatePort("Count", PortDataType.Integer, PortDirection.Output),
            CreatePort("InputCount", PortDataType.Integer, PortDirection.Output),
            CreatePort("SuppressedCount", PortDataType.Integer, PortDirection.Output),
            CreatePort("SuppressedDetections", PortDataType.DetectionList, PortDirection.Output),
            CreatePort("Diagnostics", PortDataType.Any, PortDirection.Output)
        };
        var detections = new DetectionList([
            new DetectionResultValue("a", 0.99f, 0, 0, 10, 10),
            new DetectionResultValue("b", 0.98f, 20, 0, 10, 10),
            new DetectionResultValue("c", 0.97f, 40, 0, 10, 10),
            new DetectionResultValue("d", 0.96f, 60, 0, 10, 10),
            new DetectionResultValue("e", 0.95f, 80, 0, 10, 10)
        ]);
        var source = CreateOperatorDto(sourceId, "DetectionSource", OperatorType.ConditionalBranch, outputPorts: [sourceOutput]);
        var target = CreateOperatorDto(
            targetId,
            "BoxNms",
            OperatorType.BoxNms,
            inputPorts: [targetInput],
            outputPorts: targetOutputs,
            parameters: new Dictionary<string, object> { ["ScoreThreshold"] = 0.1, ["IouThreshold"] = 0.5 });

        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new FixedOutputOperatorExecutor(OperatorType.ConditionalBranch, new Dictionary<string, object> { ["Detections"] = detections }),
                new BoxNmsOperator(NullLogger<BoxNmsOperator>.Instance)
            ]);
        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = targetId,
            DebugSessionId = Guid.NewGuid(),
            ClientRequestSequence = 1,
            FlowRevision = 1,
            ArtifactMode = "references",
            FlowData = CreateUpdateFlowRequest(source, target, CreateConnection(sourceId, sourceOutput.Id, targetId, targetInput.Id))
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("outputData").GetProperty("Detections").GetProperty("Count").GetInt32().Should().Be(5);
        var node = GetObservationOutputNode(document.RootElement, "Detections");
        node.GetProperty("children").EnumerateArray().Select(item => item.GetProperty("name").GetString())
            .Should().Contain(["Count", "Detections", "AverageConfidence"]);
        node.GetProperty("totalItemCount").GetInt32().Should().Be(5);
        node.GetProperty("semanticKind").GetString().Should().Be("detection-list");
        GetObservationOutputNode(document.RootElement, "SuppressedDetections").GetProperty("totalItemCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task PreviewNode_PointSetTool_ShouldExposePointListAndGeometrySemantics()
    {
        var project = new Project("preview-point-set-semantics");
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var sourceOutput = CreatePort("Points", PortDataType.PointList, PortDirection.Output);
        var targetInput = CreatePort("Points1", PortDataType.PointList, PortDirection.Input, isRequired: true);
        var targetOutputs = new List<PortDto>
        {
            CreatePort("Points", PortDataType.PointList, PortDirection.Output),
            CreatePort("Count", PortDataType.Integer, PortDirection.Output),
            CreatePort("Center", PortDataType.Point, PortDirection.Output),
            CreatePort("BoundingBox", PortDataType.Rectangle, PortDirection.Output)
        };
        var points = Enumerable.Range(0, 5).Select(index => new Position(index * 10, index * 2)).ToList();
        var source = CreateOperatorDto(sourceId, "PointSource", OperatorType.ConditionalBranch, outputPorts: [sourceOutput]);
        var target = CreateOperatorDto(targetId, "PointSetTool", OperatorType.PointSetTool, inputPorts: [targetInput], outputPorts: targetOutputs);
        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new FixedOutputOperatorExecutor(OperatorType.ConditionalBranch, new Dictionary<string, object> { ["Points"] = points }),
                new PointSetToolOperator(NullLogger<PointSetToolOperator>.Instance)
            ]);
        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = targetId,
            DebugSessionId = Guid.NewGuid(),
            ClientRequestSequence = 1,
            FlowRevision = 1,
            ArtifactMode = "references",
            FlowData = CreateUpdateFlowRequest(source, target, CreateConnection(sourceId, sourceOutput.Id, targetId, targetInput.Id))
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        GetObservationOutputNode(document.RootElement, "Points").GetProperty("totalItemCount").GetInt32().Should().Be(5);
        GetObservationOutputNode(document.RootElement, "Center").GetProperty("displayValue").GetString().Should().Be("(20, 4)");
        GetObservationOutputNode(document.RootElement, "BoundingBox").GetProperty("displayValue").GetString().Should().Be("0, 0, 40 x 8");
    }

    [Fact]
    public async Task PreviewNode_BinaryImageToRegion_ShouldExposeRegionSemanticInsteadOfObjectFieldCount()
    {
        var project = new Project("preview-region-semantics");
        var acquisitionId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var acquisitionOutput = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var targetInput = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var targetOutputs = new List<PortDto>
        {
            CreatePort("Region", PortDataType.Region, PortDirection.Output),
            CreatePort("Image", PortDataType.Image, PortDirection.Output),
            CreatePort("Area", PortDataType.Integer, PortDirection.Output)
        };
        var acquisition = CreateOperatorDto(
            acquisitionId,
            "ImageAcquisition",
            OperatorType.ImageAcquisition,
            outputPorts: [acquisitionOutput],
            parameters: new Dictionary<string, object> { ["SourceType"] = "File", ["FilePath"] = string.Empty });
        var target = CreateOperatorDto(
            targetId,
            "BinaryImageToRegion",
            OperatorType.BinaryImageToRegion,
            inputPorts: [targetInput],
            outputPorts: targetOutputs);
        await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
            project,
            new ProjectVariableSessionRegistry(),
            [
                new ImageAcquisitionOperator(NullLogger<ImageAcquisitionOperator>.Instance, Substitute.For<ICameraManager>()),
                new BinaryImageToRegionOperator(NullLogger<BinaryImageToRegionOperator>.Instance)
            ]);

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = project.Id,
            TargetNodeId = targetId,
            DebugSessionId = Guid.NewGuid(),
            ClientRequestSequence = 1,
            FlowRevision = 1,
            ArtifactMode = "references",
            InputImageBase64 = Convert.ToBase64String(CreateBinaryPreviewImageBytes()),
            FlowData = CreateUpdateFlowRequest(
                acquisition,
                target,
                CreateConnection(acquisitionId, acquisitionOutput.Id, targetId, targetInput.Id))
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("outputData").GetProperty("Area").GetInt32().Should().Be(2);
        var region = GetObservationOutputNode(document.RootElement, "Region");
        region.GetProperty("declaredPortDataType").GetString().Should().Be("Region");
        region.GetProperty("semanticKind").GetString().Should().Be("geometry");
    }

    [Fact]
    public async Task PreviewNode_StoredProjectFlowRoundTrip_ShouldPreserveBlobParametersAndFilterResult()
    {
        var repository = Substitute.For<IProjectRepository>();
        Project? persistedProject = null;
        repository.AddAsync(Arg.Any<Project>())
            .Returns(callInfo =>
            {
                persistedProject = callInfo.Arg<Project>();
                return Task.FromResult(persistedProject);
            });
        repository.GetByIdAsync(Arg.Any<Guid>())
            .Returns(_ => Task.FromResult(persistedProject));
        repository.GetByIdFreshAsync(Arg.Any<Guid>())
            .Returns(_ => Task.FromResult(persistedProject));
        repository.GetByIdForUpdateAsync(Arg.Any<Guid>())
            .Returns(_ => Task.FromResult(persistedProject));

        var flowRoot = Path.Combine(Path.GetTempPath(), $"ClearVision.BlobRoundTrip.{Guid.NewGuid():N}");
        var flowStorage = new JsonFileProjectFlowStorage(flowRoot);
        try
        {
            var acquisitionId = Guid.NewGuid();
            var blobId = Guid.NewGuid();
            var acquisitionOutput = CreatePort("Image", PortDataType.Image, PortDirection.Output);
            var blobInput = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
            var blobImageOutput = CreatePort("Image", PortDataType.Image, PortDirection.Output);
            var blobListOutput = CreatePort("Blobs", PortDataType.BlobList, PortDirection.Output);
            var blobCountOutput = CreatePort("BlobCount", PortDataType.Integer, PortDirection.Output);
            var acquisition = CreateOperatorDto(
                acquisitionId,
                "ImageAcquisition",
                OperatorType.ImageAcquisition,
                outputPorts: [acquisitionOutput],
                parameters: new Dictionary<string, object>
                {
                    ["SourceType"] = "File",
                    ["FilePath"] = string.Empty
                });
            var blob = CreateOperatorDto(
                blobId,
                "BlobAnalysis",
                OperatorType.BlobAnalysis,
                inputPorts: [blobInput],
                outputPorts: [blobImageOutput, blobListOutput, blobCountOutput],
                parameters: new Dictionary<string, object>
                {
                    ["MinArea"] = 0,
                    ["MaxArea"] = 200,
                    ["FeatureFilter"] = string.Empty
                });
            var flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "BlobRoundTripFlow",
                Operators = [acquisition, blob],
                Connections =
                [
                    CreateConnection(acquisitionId, acquisitionOutput.Id, blobId, blobInput.Id)
                ]
            };

            var projectService = new ProjectService(repository, flowStorage, new OperatorFactory());
            var created = await projectService.CreateAsync(new CreateProjectRequest
            {
                Name = "Blob Round Trip Project",
                Flow = flow
            });
            var loaded = await projectService.GetByIdAsync(created.Id);

            loaded.Should().NotBeNull();
            var loadedBlob = loaded!.Flow!.Operators.Single(op => op.Id == blobId);
            loadedBlob.Parameters.Single(parameter => parameter.Name == "MaxArea").Value
                .Should().BeOfType<JsonElement>().Which.GetInt32().Should().Be(200);
            loadedBlob.Parameters.Single(parameter => parameter.Name == "FeatureFilter").Value
                .Should().BeOfType<JsonElement>().Which.GetString().Should().BeEmpty();

            var blobExecutor = new CountingOperatorExecutor(
                new BlobDetectionOperator(NullLogger<BlobDetectionOperator>.Instance));
            await using var host = await PreviewNodeTestHost.CreateWithRealFlowExecutionAsync(
                persistedProject!,
                new ProjectVariableSessionRegistry(),
                [
                    new ImageAcquisitionOperator(
                        NullLogger<ImageAcquisitionOperator>.Instance,
                        Substitute.For<ICameraManager>()),
                    blobExecutor
                ],
                projectRepository: repository,
                flowStorage: flowStorage);

            using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
            {
                ProjectId = created.Id,
                TargetNodeId = blobId,
                DebugSessionId = Guid.NewGuid(),
                ClientRequestSequence = 1,
                FlowRevision = 1,
                ArtifactMode = "references",
                InputImageBase64 = Convert.ToBase64String(CreateTwoAreaBlobPreviewImageBytes())
            });
            var payload = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
            using var document = JsonDocument.Parse(payload);
            document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
            document.RootElement.GetProperty("outputData").GetProperty("BlobCount").GetInt32().Should().Be(1);
            blobExecutor.LastExecutedOperator.Should().NotBeNull();
            ReadIntValue(blobExecutor.LastExecutedOperator!.Parameters.Single(parameter => parameter.Name == "MaxArea").GetValue())
                .Should().Be(200);
            blobExecutor.LastExecutedOperator.Parameters.Single(parameter => parameter.Name == "FeatureFilter").GetValue()
                .Should().NotBeNull();
            ReadStringValue(blobExecutor.LastExecutedOperator.Parameters.Single(parameter => parameter.Name == "FeatureFilter").GetValue())
                .Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(flowRoot))
            {
                Directory.Delete(flowRoot, recursive: true);
            }
        }
    }

}
