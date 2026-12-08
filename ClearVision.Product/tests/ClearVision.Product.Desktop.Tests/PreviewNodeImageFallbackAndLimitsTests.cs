using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using OpenCvSharp;
using DetectionResultValue = ClearVision.Product.Core.ValueObjects.DetectionResult;
using static ClearVision.Product.Desktop.Tests.PreviewNodeTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public class PreviewNodeImageFallbackAndLimitsTests
{
    [Fact]
    public async Task PreviewNode_ReturnsMinimalFeedbackMetrics()
    {
        var targetNodeId = Guid.NewGuid();
        var previewImage = CreateBinaryPreviewImageBytes();

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, SingleNodeDebugResult(targetNodeId, "Threshold", new()
            {
                ["Image"] = previewImage,
                ["Defects"] = new List<Dictionary<string, object>> { new() { ["Area"] = 4.0 }, new() { ["Area"] = 6.0 } }
            })));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });
        using (doc)
        {
            var metrics = doc.RootElement.GetProperty("metrics");
            metrics.GetProperty("blobCount").GetInt32().Should().Be(2);
            metrics.GetProperty("binaryRatio").GetDouble().Should().BeApproximately(0.5d, 0.001d);
            metrics.GetProperty("areaStats").GetProperty("min").GetDouble().Should().Be(4d);
            metrics.GetProperty("areaStats").GetProperty("max").GetDouble().Should().Be(6d);
            metrics.GetProperty("areaStats").GetProperty("mean").GetDouble().Should().Be(5d);
        }
    }

    [Fact]
    public async Task PreviewNode_ReturnsDetectionFeedbackMetrics()
    {
        var targetNodeId = Guid.NewGuid();
        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, SingleNodeDebugResult(targetNodeId, "Judge", new()
            {
                ["DetectionList"] = new DetectionList(
                [
                    new DetectionResultValue("Wire_Brown", 0.98f, 10f, 10f, 8f, 8f),
                    new DetectionResultValue("Wire_Black", 0.66f, 30f, 10f, 8f, 8f)
                ]),
                ["ObjectCount"] = 2,
                ["ExpectedLabels"] = new[] { "Wire_Brown", "Wire_Black", "Wire_Blue" },
                ["RequiredMinConfidence"] = 0.8
            })));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Judge", OperatorType.DetectionSequenceJudge))
        });
        using (doc)
        {
            var metrics = doc.RootElement.GetProperty("metrics");
            metrics.GetProperty("detectionCount").GetInt32().Should().Be(2);
            metrics.GetProperty("objectCount").GetInt32().Should().Be(2);
            metrics.GetProperty("sortedLabels")[0].GetString().Should().Be("Wire_Brown");
            metrics.GetProperty("sortedLabels")[1].GetString().Should().Be("Wire_Black");
            metrics.GetProperty("missingLabels")[0].GetString().Should().Be("Wire_Blue");
            metrics.GetProperty("diagnostics").EnumerateArray().Select(item => item.GetString()).Should().Contain(
            [
                PreviewDiagnosticTags.MissingExpectedClass,
                PreviewDiagnosticTags.DetectionCountMismatch,
                PreviewDiagnosticTags.LowDetectionConfidence,
                PreviewDiagnosticTags.OrderMismatch
            ]);
            var perClassCount = metrics.GetProperty("perClassCount");
            perClassCount.GetProperty("Wire_Brown").GetInt32().Should().Be(1);
            perClassCount.GetProperty("Wire_Black").GetInt32().Should().Be(1);
        }
    }

    [Theory]
    [InlineData("upstream-file-acquisition")]
    [InlineData("target-is-file-acquisition")]
    [InlineData("no-acquisition-upstream")]
    public async Task PreviewNode_ShouldInjectExternalImage_AcrossAcquisitionTopologies(string topology)
    {
        var acquisitionId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var acqOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var targetIn = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var targetOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var externalBytes = new byte[] { 7, 8, 9 };
        Dictionary<string, object>? capturedInput = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugExecution(flowExecution, (_, _, inputData, _) =>
            {
                capturedInput = inputData;
                return Task.FromResult(SingleNodeDebugResult(targetNodeId, "Node", new() { ["Image"] = new byte[] { 1, 2, 3 } }));
            }));

        var flowData = topology switch
        {
            "upstream-file-acquisition" => CreateUpdateFlowRequest(
                CreateOperatorDto(acquisitionId, "图像采集", OperatorType.ImageAcquisition, outputPorts: [acqOut]),
                CreateOperatorDto(targetNodeId, "图像缩放", OperatorType.ImageResize, inputPorts: [targetIn], outputPorts: [targetOut]),
                CreateConnection(acquisitionId, acqOut.Id, targetNodeId, targetIn.Id)),
            "target-is-file-acquisition" => CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "图像采集", OperatorType.ImageAcquisition, outputPorts: [targetOut])),
            _ => CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "图像缩放", OperatorType.ImageResize, inputPorts: [targetIn], outputPorts: [targetOut]))
        };

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            InputImageBase64 = Convert.ToBase64String(externalBytes),
            FlowData = flowData
        });
        doc.Dispose();

        capturedInput.Should().NotBeNull();
        capturedInput!.Should().ContainKey("Image");
        ((byte[])capturedInput!["Image"]).Should().Equal(externalBytes);
    }

    [Fact]
    public async Task PreviewNode_ShouldFallbackInputImageToUpstreamImageAcquisitionOutput()
    {
        var acquisitionId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var acqOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var targetIn = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var targetOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var acquisitionImage = CreateBinaryPreviewImageBytes();
        var targetImage = new byte[] { 4, 5, 6 };

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, new FlowDebugExecutionResult
            {
                IsSuccess = true,
                DebugSessionId = Guid.NewGuid(),
                ExecutionTimeMs = 22,
                IntermediateResults = new() { [targetNodeId] = new() { ["Image"] = targetImage } },
                DebugOperatorResults =
                [
                    new() { OperatorId = acquisitionId, OperatorName = "Acquire", IsSuccess = true, ExecutionOrder = 0, OutputSnapshot = new() { ["Image"] = acquisitionImage } },
                    new() { OperatorId = targetNodeId, OperatorName = "Resize", IsSuccess = true, ExecutionOrder = 1, InputSnapshot = new(), OutputSnapshot = new() { ["Image"] = targetImage } }
                ]
            }));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(acquisitionId, "Acquire", OperatorType.ImageAcquisition, outputPorts: [acqOut], parameters: new() { ["SourceType"] = "ProvidedFrame" }),
                CreateOperatorDto(targetNodeId, "Resize", OperatorType.ImageResize, inputPorts: [targetIn], outputPorts: [targetOut]),
                CreateConnection(acquisitionId, acqOut.Id, targetNodeId, targetIn.Id))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("inputImageBase64").GetString().Should().Be(Convert.ToBase64String(acquisitionImage));
            doc.RootElement.GetProperty("outputImageBase64").GetString().Should().Be(Convert.ToBase64String(targetImage));
        }
    }

    [Fact]
    public async Task PreviewNode_ShouldExtractImageFromImageWrapperIntermediateOutput()
    {
        var targetNodeId = Guid.NewGuid();
        using var previewMat = new Mat(2, 2, MatType.CV_8UC1, Scalar.All(0));
        previewMat.Set(0, 0, 255);
        var expectedBytes = previewMat.ToBytes(".png");

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, SingleNodeDebugResult(targetNodeId, "Threshold", new() { ["Image"] = new ImageWrapper(previewMat.Clone()) })));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("outputImageBase64").GetString().Should().Be(Convert.ToBase64String(expectedBytes));
        }
    }

    [Fact]
    public async Task PreviewNode_ShouldHideOriginalImageFromOutputData_AndKeepPreviewBoundToImage()
    {
        var targetNodeId = Guid.NewGuid();
        var previewImage = new byte[] { 1, 2, 3, 4 };

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, SingleNodeDebugResult(targetNodeId, "Resize", new()
            {
                ["Image"] = previewImage,
                ["OriginalImage"] = new byte[] { 9, 8, 7, 6 },
                ["Count"] = 1
            })));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Resize", OperatorType.ImageResize))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("outputImageBase64").GetString().Should().Be(Convert.ToBase64String(previewImage));
            var outputData = doc.RootElement.GetProperty("outputData");
            outputData.TryGetProperty("OriginalImage", out _).Should().BeFalse();
            outputData.TryGetProperty("Image", out _).Should().BeFalse();
            outputData.GetProperty("Count").GetInt32().Should().Be(1);
        }
    }

    [Fact]
    public async Task PreviewNode_ShouldIgnoreInvalidDownstreamConnectionsOutsideTargetSubgraph()
    {
        var acquisitionId = Guid.NewGuid();
        var integerNodeId = Guid.NewGuid();
        var invalidTargetNodeId = Guid.NewGuid();
        var acqOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var intOut = CreatePort("Count", PortDataType.Integer, PortDirection.Output);
        var detIn = CreatePort("Detections", PortDataType.DetectionList, PortDirection.Input, isRequired: true);
        var previewImage = new byte[] { 4, 3, 2, 1 };

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, SingleNodeDebugResult(acquisitionId, "Acquire", new() { ["Image"] = previewImage })));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = acquisitionId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(acquisitionId, "Acquire", OperatorType.ImageAcquisition, outputPorts: [acqOut], parameters: new() { ["SourceType"] = "ProvidedFrame" }),
                CreateOperatorDto(integerNodeId, "Counter", OperatorType.VariableIncrement, outputPorts: [intOut]),
                CreateOperatorDto(invalidTargetNodeId, "BoxFilter", OperatorType.BoxFilter, inputPorts: [detIn]),
                CreateConnection(integerNodeId, intOut.Id, invalidTargetNodeId, detIn.Id))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("outputImageBase64").GetString().Should().Be(Convert.ToBase64String(previewImage));
        }
    }

    [Fact]
    public async Task PreviewNode_ShouldRepairIncompatiblePreferredPortIdsWithinTargetSubgraph()
    {
        var sourceId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var sourceImageOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var sourceCountOut = CreatePort("Count", PortDataType.Integer, PortDirection.Output);
        var targetImageIn = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var targetImageOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        OperatorFlow? capturedFlow = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugExecution(flowExecution, (flow, _, _, _) =>
            {
                capturedFlow = flow;
                return Task.FromResult(SingleNodeDebugResult(targetNodeId, "Target", new() { ["Image"] = new byte[] { 1, 2, 3 }, ["Count"] = 1 }));
            }));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(sourceId, "Source", OperatorType.ImageResize, outputPorts: [sourceImageOut, sourceCountOut]),
                CreateOperatorDto(targetNodeId, "Target", OperatorType.ImageResize, inputPorts: [targetImageIn], outputPorts: [targetImageOut]),
                CreateConnection(sourceId, sourceCountOut.Id, targetNodeId, targetImageIn.Id))
        });
        doc.Dispose();

        var source = capturedFlow!.Operators.Single(op => op.Id == sourceId);
        var repairedConnection = capturedFlow.Connections.Single(conn => conn.SourceOperatorId == sourceId && conn.TargetOperatorId == targetNodeId);
        var repairedSourcePort = source.OutputPorts.Single(port => port.Id == repairedConnection.SourcePortId);
        repairedSourcePort.Name.Should().Be("Image");
        repairedSourcePort.DataType.Should().Be(PortDataType.Image);
    }

    [Fact]
    public async Task PreviewNode_ShouldPreferFailedOperatorInputSnapshotOverAcquisitionFallback()
    {
        var acquisitionId = Guid.NewGuid();
        var resizeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var acqOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var resizeIn = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var resizeOut = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var targetIn = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var transformedImage = new byte[] { 9, 8, 7, 6 };

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, new FlowDebugExecutionResult
            {
                IsSuccess = false,
                DebugSessionId = Guid.NewGuid(),
                ExecutionTimeMs = 11,
                ErrorMessage = "Resize failed",
                DebugOperatorResults =
                [
                    new() { OperatorId = acquisitionId, OperatorName = "Acquire", IsSuccess = true, ExecutionOrder = 0, OutputSnapshot = new() { ["Image"] = new byte[] { 1, 2, 3, 4 } } },
                    new() { OperatorId = resizeId, OperatorName = "Resize", IsSuccess = false, ErrorMessage = "Resize failed", ExecutionOrder = 1, InputSnapshot = new() { ["Image"] = transformedImage } }
                ]
            }));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(acquisitionId, "Acquire", OperatorType.ImageAcquisition, outputPorts: [acqOut], parameters: new() { ["SourceType"] = "ProvidedFrame" }),
                CreateOperatorDto(resizeId, "Resize", OperatorType.ImageResize, inputPorts: [resizeIn], outputPorts: [resizeOut]),
                CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding, inputPorts: [targetIn]),
                CreateConnection(acquisitionId, acqOut.Id, resizeId, resizeIn.Id),
                CreateConnection(resizeId, resizeOut.Id, targetNodeId, targetIn.Id))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
            doc.RootElement.GetProperty("inputImageBase64").GetString().Should().Be(Convert.ToBase64String(transformedImage));
        }
    }

    [Fact]
    public async Task PreviewNode_ShouldReturnGatewayTimeout_WhenPreviewExecutionExceedsTimeout()
    {
        var targetNodeId = Guid.NewGuid();
        var cancellationObserved = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugExecution(flowExecution, async (_, _, _, token) =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10), token); }
                catch (OperationCanceledException)
                {
                    cancellationObserved.TrySetResult(null);
                    throw;
                }
                return new FlowDebugExecutionResult { IsSuccess = true };
            }));

        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            TimeoutMs = 1,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });

        response.StatusCode.Should().Be(HttpStatusCode.GatewayTimeout);
        await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewNode_ShouldOmitLargeImagePayload_AndKeepStructuredSummary(bool isSuccessOutput)
    {
        var targetNodeId = Guid.NewGuid();
        var largeImage = new byte[(8 * 1024 * 1024) + 1];
        largeImage[0] = 1;

        var debugResult = isSuccessOutput
            ? SingleNodeDebugResult(targetNodeId, "Threshold", new() { ["Image"] = largeImage, ["Score"] = 0.98 })
            : SingleNodeDebugResult(targetNodeId, "Threshold", new() { ["Score"] = 0.42 }, isSuccess: false, errorMessage: "Target failed", inputSnapshot: new() { ["Image"] = largeImage });

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution => StubDebugResult(flowExecution, debugResult));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("success").GetBoolean().Should().Be(isSuccessOutput);
            doc.RootElement.GetProperty(isSuccessOutput ? "outputImageBase64" : "inputImageBase64").ValueKind.Should().Be(JsonValueKind.Null);
            var outputData = doc.RootElement.GetProperty("outputData");
            outputData.GetProperty("Score").GetDouble().Should().BeApproximately(isSuccessOutput ? 0.98d : 0.42d, 0.001d);
            outputData.GetProperty("_previewWarning").GetString().Should().NotBeNullOrWhiteSpace();
        }
    }
}
