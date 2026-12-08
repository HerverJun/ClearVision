using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using FluentAssertions;
using NSubstitute;
using static ClearVision.Product.Desktop.Tests.PreviewNodeTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public class PreviewNodeDryRunAndCancellationTests
{
    [Fact]
    public async Task PreviewNode_WithImageSaveTarget_ShouldDryRunWithoutWritingFile()
    {
        var sourceNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var outputDir = Path.Combine(Path.GetTempPath(), $"ClearVision-ImageSavePreview-{Guid.NewGuid():N}");
        var sourcePort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var targetPort = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        var imageBytes = CreateBinaryPreviewImageBytes();
        DebugOptions? capturedOptions = null;
        OperatorFlow? capturedFlow = null;

        try
        {
            await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
                StubDebugExecution(flowExecution, (flow, options, _, _) =>
                {
                    capturedFlow = flow;
                    capturedOptions = options;
                    return Task.FromResult(SingleNodeDebugResult(
                        sourceNodeId, "EdgePreparation", new() { ["Image"] = imageBytes }, debugSessionId));
                }));

            var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
            {
                ProjectId = Guid.NewGuid(),
                TargetNodeId = targetNodeId,
                DebugSessionId = debugSessionId,
                FlowData = CreateUpdateFlowRequest(
                    CreateOperatorDto(sourceNodeId, "EdgePreparation", OperatorType.Thresholding, outputPorts: [sourcePort]),
                    CreateOperatorDto(targetNodeId, "ImageSave", OperatorType.ImageSave, inputPorts: [targetPort], parameters: new()
                    {
                        ["Directory"] = outputDir,
                        ["FileNameTemplate"] = "edge_{timestamp}_{Guid}.jpg",
                        ["Quality"] = 88
                    }),
                    CreateConnection(sourceNodeId, sourcePort.Id, targetNodeId, targetPort.Id))
            });
            using (doc)
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
                doc.RootElement.GetProperty("inputImageBase64").GetString().Should().Be(Convert.ToBase64String(imageBytes));
                doc.RootElement.GetProperty("outputImageBase64").GetString().Should().Be(Convert.ToBase64String(imageBytes));

                var outputData = doc.RootElement.GetProperty("outputData");
                outputData.GetProperty("PreviewMode").GetString().Should().Be("ImageSaveDryRun");
                outputData.GetProperty("PreviewBlocked").GetBoolean().Should().BeFalse();
                outputData.GetProperty("WillWriteToDisk").GetBoolean().Should().BeFalse();
                outputData.GetProperty("Message").GetString().Should().NotBeNullOrWhiteSpace();
                outputData.GetProperty("Directory").GetString().Should().Be(outputDir);
                outputData.GetProperty("FileNameTemplate").GetString().Should().Be("edge_{timestamp}_{Guid}.jpg");
                outputData.GetProperty("Format").GetString().Should().Be("jpg");
                outputData.GetProperty("Quality").GetInt32().Should().Be(88);
                outputData.GetProperty("EstimatedFileName").GetString().Should().EndWith(".jpg");
            }

            Directory.Exists(outputDir).Should().BeFalse("节点预览不能创建 ImageSave 目录或写盘");
            capturedOptions!.BreakAtOperatorId.Should().Be(sourceNodeId);
            capturedFlow!.Operators.Select(op => op.Type).Should().NotContain(OperatorType.ImageSave);
        }
        finally
        {
            if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewNode_WithImageSaveTargetAndNoInputImage_ShouldReturnMissingInputPreviewMessage()
    {
        var targetNodeId = Guid.NewGuid();
        var outputDir = Path.Combine(Path.GetTempPath(), $"ClearVision-ImageSavePreviewMissing-{Guid.NewGuid():N}");
        var targetPort = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);
        IFlowExecutionService? flowExecution = null;

        try
        {
            await using var host = await PreviewNodeTestHost.CreateAsync(configured => flowExecution = configured);

            var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
            {
                ProjectId = Guid.NewGuid(),
                TargetNodeId = targetNodeId,
                FlowData = CreateUpdateFlowRequest(
                    CreateOperatorDto(targetNodeId, "ImageSave", OperatorType.ImageSave, inputPorts: [targetPort], parameters: new()
                    {
                        ["Directory"] = outputDir,
                        ["FileNameTemplate"] = "missing_{timestamp}.png",
                        ["Quality"] = 90
                    }))
            });
            using (doc)
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
                doc.RootElement.GetProperty("errorMessage").ValueKind.Should().Be(JsonValueKind.Null);
                doc.RootElement.GetProperty("inputImageBase64").ValueKind.Should().Be(JsonValueKind.Null);
                doc.RootElement.GetProperty("outputImageBase64").ValueKind.Should().Be(JsonValueKind.Null);

                var outputData = doc.RootElement.GetProperty("outputData");
                outputData.GetProperty("Message").GetString().Should().NotBeNullOrWhiteSpace();
                outputData.GetProperty("_previewWarning").GetString().Should().Be(outputData.GetProperty("Message").GetString());
                outputData.GetProperty("PreviewBlocked").GetBoolean().Should().BeFalse();
                payload.Should().NotContain("ADMISSION_NODE_PREVIEW_SIDE_EFFECT_BLOCKED");
            }

            Directory.Exists(outputDir).Should().BeFalse("缺输入图像的 ImageSave 预览也不能创建目录");
            await AssertDidNotExecuteDebugAsync(flowExecution!);
        }
        finally
        {
            if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewNode_WithImageSaveTargetAndUpstreamFailure_ShouldReturnUpstreamMissingImagePreviewMessage()
    {
        var sourceNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var outputDir = Path.Combine(Path.GetTempPath(), $"ClearVision-ImageSavePreviewUpstreamFail-{Guid.NewGuid():N}");
        var sourcePort = CreatePort("Image", PortDataType.Image, PortDirection.Output);
        var targetPort = CreatePort("Image", PortDataType.Image, PortDirection.Input, isRequired: true);

        try
        {
            await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
                StubDebugResult(flowExecution, SingleNodeDebugResult(
                    sourceNodeId, "EdgePreparation", new(), debugSessionId, isSuccess: false, errorMessage: "上游阈值算子执行失败")));

            var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
            {
                ProjectId = Guid.NewGuid(),
                TargetNodeId = targetNodeId,
                DebugSessionId = debugSessionId,
                FlowData = CreateUpdateFlowRequest(
                    CreateOperatorDto(sourceNodeId, "EdgePreparation", OperatorType.Thresholding, outputPorts: [sourcePort]),
                    CreateOperatorDto(targetNodeId, "ImageSave", OperatorType.ImageSave, inputPorts: [targetPort], parameters: new()
                    {
                        ["Directory"] = outputDir,
                        ["FileNameTemplate"] = "edge_{timestamp}.png",
                        ["Quality"] = 90
                    }),
                    CreateConnection(sourceNodeId, sourcePort.Id, targetNodeId, targetPort.Id))
            });
            using (doc)
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
                var outputData = doc.RootElement.GetProperty("outputData");
                outputData.GetProperty("PreviewMode").GetString().Should().Be("ImageSaveDryRun");
                outputData.GetProperty("PreviewSafe").GetBoolean().Should().BeTrue();
                outputData.GetProperty("WillWriteToDisk").GetBoolean().Should().BeFalse();
                outputData.GetProperty("UpstreamPreviewMessage").GetString().Should().Be("上游阈值算子执行失败");
                outputData.GetProperty("_previewWarning").GetString().Should().Be(outputData.GetProperty("Message").GetString());
            }

            Directory.Exists(outputDir).Should().BeFalse("上游失败的 ImageSave 预览不能创建目录或写盘");
        }
        finally
        {
            if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewNode_WithTextSaveTarget_ShouldDryRunWithoutWritingFile()
    {
        var sourceNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var outputDir = Path.Combine(Path.GetTempPath(), $"ClearVision-TextSavePreview-{Guid.NewGuid():N}");
        var outputPath = Path.Combine(outputDir, "preview.txt");
        var sourcePort = CreatePort("Text", PortDataType.String, PortDirection.Output);
        var targetPort = CreatePort("Text", PortDataType.String, PortDirection.Input);
        DebugOptions? capturedOptions = null;
        OperatorFlow? capturedFlow = null;

        try
        {
            await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
                StubDebugExecution(flowExecution, (flow, options, _, _) =>
                {
                    capturedFlow = flow;
                    capturedOptions = options;
                    return Task.FromResult(SingleNodeDebugResult(
                        sourceNodeId, "StringFormat", new() { ["Text"] = "dry-run text payload" }, debugSessionId));
                }));

            var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
            {
                ProjectId = Guid.NewGuid(),
                TargetNodeId = targetNodeId,
                DebugSessionId = debugSessionId,
                FlowData = CreateUpdateFlowRequest(
                    CreateOperatorDto(sourceNodeId, "StringFormat", OperatorType.StringFormat, outputPorts: [sourcePort]),
                    CreateOperatorDto(targetNodeId, "TextSave", OperatorType.TextSave, inputPorts: [targetPort], parameters: new()
                    {
                        ["FilePath"] = outputPath,
                        ["Format"] = "Text",
                        ["AppendMode"] = false,
                        ["Encoding"] = "UTF8"
                    }),
                    CreateConnection(sourceNodeId, sourcePort.Id, targetNodeId, targetPort.Id))
            });
            using (doc)
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
                doc.RootElement.GetProperty("outputImageBase64").ValueKind.Should().Be(JsonValueKind.Null);
                var outputData = doc.RootElement.GetProperty("outputData");
                outputData.GetProperty("PreviewMode").GetString().Should().Be("TextSaveDryRun");
                outputData.GetProperty("DryRun").GetBoolean().Should().BeTrue();
                outputData.GetProperty("WillWriteToDisk").GetBoolean().Should().BeFalse();
                outputData.GetProperty("Message").GetString().Should().NotBeNullOrWhiteSpace();
                outputData.GetProperty("FilePathTemplate").GetString().Should().Be(outputPath);
                outputData.GetProperty("AppendMode").GetBoolean().Should().BeFalse();
                outputData.GetProperty("ContentSummary").GetString().Should().Contain("dry-run text payload");
            }

            Directory.Exists(outputDir).Should().BeFalse("节点预览不能创建 TextSave 目录或写盘");
            File.Exists(outputPath).Should().BeFalse("节点预览不能写入 TextSave 文件");
            capturedOptions!.BreakAtOperatorId.Should().BeNull();
            capturedFlow!.Operators.Select(op => op.Type).Should().NotContain(OperatorType.TextSave);
        }
        finally
        {
            if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewNode_WithTextSaveTargetAndNoInputText_ShouldReturnMissingTextPreviewMessage()
    {
        var sourceNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var outputDir = Path.Combine(Path.GetTempPath(), $"ClearVision-TextSavePreviewNoText-{Guid.NewGuid():N}");
        var outputPath = Path.Combine(outputDir, "preview.txt");
        var sourcePort = CreatePort("Text", PortDataType.String, PortDirection.Output);
        var targetPort = CreatePort("Text", PortDataType.String, PortDirection.Input);

        try
        {
            await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
                StubDebugResult(flowExecution, SingleNodeDebugResult(sourceNodeId, "StringFormat", new(), debugSessionId)));

            var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
            {
                ProjectId = Guid.NewGuid(),
                TargetNodeId = targetNodeId,
                DebugSessionId = debugSessionId,
                FlowData = CreateUpdateFlowRequest(
                    CreateOperatorDto(sourceNodeId, "StringFormat", OperatorType.StringFormat, outputPorts: [sourcePort]),
                    CreateOperatorDto(targetNodeId, "TextSave", OperatorType.TextSave, inputPorts: [targetPort], parameters: new()
                    {
                        ["FilePath"] = outputPath,
                        ["Format"] = "Text",
                        ["AppendMode"] = false,
                        ["Encoding"] = "UTF8"
                    }),
                    CreateConnection(sourceNodeId, sourcePort.Id, targetNodeId, targetPort.Id))
            });
            using (doc)
            {
                doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
                var outputData = doc.RootElement.GetProperty("outputData");
                outputData.GetProperty("PreviewMode").GetString().Should().Be("TextSaveDryRun");
                outputData.GetProperty("WillWriteToDisk").GetBoolean().Should().BeFalse();
                outputData.GetProperty("PreviewSafe").GetBoolean().Should().BeTrue();
                outputData.GetProperty("Message").GetString().Should().NotBeNullOrWhiteSpace();
                outputData.GetProperty("_previewWarning").GetString().Should().Be(outputData.GetProperty("Message").GetString());
                outputData.GetProperty("ContentSummary").GetString().Should().NotBeNullOrWhiteSpace();
            }

            Directory.Exists(outputDir).Should().BeFalse("缺输入文本的 TextSave 预览不能创建目录");
            File.Exists(outputPath).Should().BeFalse("缺输入文本的 TextSave 预览不能写入文件");
        }
        finally
        {
            if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewNode_WithResultOutputSaveToFileTrue_ShouldDryRunWithoutWritingFile()
    {
        var sourceNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var debugSessionId = Guid.NewGuid();
        var sourcePort = CreatePort("Result", PortDataType.Any, PortDirection.Output);
        var targetPort = CreatePort("Result", PortDataType.Any, PortDirection.Input);
        DebugOptions? capturedOptions = null;
        OperatorFlow? capturedFlow = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugExecution(flowExecution, (flow, options, _, _) =>
            {
                capturedFlow = flow;
                capturedOptions = options;
                var resultPayload = new Dictionary<string, object> { ["Score"] = 0.93, ["Status"] = "OK" };
                return Task.FromResult(SingleNodeDebugResult(
                    sourceNodeId, "ResultJudgment", new() { ["Result"] = resultPayload }, debugSessionId));
            }));

        var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            DebugSessionId = debugSessionId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(sourceNodeId, "ResultJudgment", OperatorType.ResultJudgment, outputPorts: [sourcePort]),
                CreateOperatorDto(targetNodeId, "ResultOutput", OperatorType.ResultOutput, inputPorts: [targetPort], parameters: new()
                {
                    ["SaveToFile"] = true,
                    ["Format"] = "JSON"
                }),
                CreateConnection(sourceNodeId, sourcePort.Id, targetNodeId, targetPort.Id))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
            var outputData = doc.RootElement.GetProperty("outputData");
            outputData.GetProperty("PreviewMode").GetString().Should().Be("ResultOutputDryRun");
            outputData.GetProperty("DryRun").GetBoolean().Should().BeTrue();
            outputData.GetProperty("SaveToFile").GetBoolean().Should().BeTrue();
            outputData.GetProperty("WillWriteToDisk").GetBoolean().Should().BeFalse();
            outputData.GetProperty("Message").GetString().Should().NotBeNullOrWhiteSpace();
            var estimatedPath = outputData.GetProperty("EstimatedFilePath").GetString();
            estimatedPath.Should().NotBeNullOrWhiteSpace();
            File.Exists(estimatedPath!).Should().BeFalse("ResultOutput 预览不能写入结果文件");
        }

        capturedOptions!.BreakAtOperatorId.Should().BeNull();
        capturedFlow!.Operators.Select(op => op.Type).Should().NotContain(OperatorType.ResultOutput);
    }

    [Fact]
    public async Task PreviewNode_WithResultOutputSaveToFileFalse_ShouldReturnStructuredPreview()
    {
        var targetNodeId = Guid.NewGuid();
        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugResult(flowExecution, SingleNodeDebugResult(targetNodeId, "ResultOutput", new()
            {
                ["Output"] = "OK",
                ["Result"] = new Dictionary<string, object> { ["Score"] = 0.91 }
            })));

        var (doc, payload) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(
                CreateOperatorDto(targetNodeId, "ResultOutput", OperatorType.ResultOutput, parameters: new()
                {
                    ["SaveToFile"] = false,
                    ["Format"] = "JSON"
                }))
        });
        using (doc)
        {
            doc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(payload);
            var outputData = doc.RootElement.GetProperty("outputData");
            outputData.GetProperty("Output").GetString().Should().Be("OK");
            outputData.TryGetProperty("DryRun", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task PreviewNode_ShouldPropagateRequestCancellationToFlowExecution()
    {
        var targetNodeId = Guid.NewGuid();
        var enteredExecution = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedToken = CancellationToken.None;

        await using var host = await PreviewNodeTestHost.CreateAsync(flowExecution =>
            StubDebugExecution(flowExecution, (_, _, _, ct) =>
            {
                capturedToken = ct;
                enteredExecution.TrySetResult(null);
                return CompleteWhenCanceledAsync(targetNodeId, capturedToken, cancellationObserved);
            }));

        using var cts = new CancellationTokenSource();
        var requestTask = host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = Guid.NewGuid(),
            TargetNodeId = targetNodeId,
            FlowData = CreateUpdateFlowRequest(CreateOperatorDto(targetNodeId, "Threshold", OperatorType.Thresholding))
        }, cts.Token);

        await enteredExecution.Task.WaitAsync(TimeSpan.FromSeconds(5));
        capturedToken.CanBeCanceled.Should().BeTrue();
        cts.Cancel();
        await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try { using var _ = await requestTask; }
        catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task PreviewNode_ShouldPreferStoredFlow_WhenRequestOmitsInlineFlowData()
    {
        var projectId = Guid.NewGuid();
        var storedNodeId = Guid.NewGuid();
        var databaseNodeId = Guid.NewGuid();
        OperatorFlow? capturedFlow = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(
            configureFlowExecution: flowExecution =>
                StubDebugExecution(flowExecution, (flow, _, _, _) =>
                {
                    capturedFlow = flow;
                    return Task.FromResult(SingleNodeDebugResult(storedNodeId, "stored-node", new() { ["Image"] = new byte[] { 1, 2, 3 } }));
                }),
            configureProjectRepository: projectRepository =>
            {
                var project = new Project("preview-stored-flow");
                var databaseFlow = new OperatorFlow("DatabaseFlow");
                databaseFlow.AddOperator(new Operator(databaseNodeId, "db-node", OperatorType.ResultOutput, 0, 0));
                project.UpdateFlow(databaseFlow);
                projectRepository.GetWithFlowAsync(projectId).Returns(project);
            },
            configureFlowStorage: flowStorage =>
                flowStorage.LoadFlowJsonAsync(projectId).Returns(CreateStoredFlowJson(
                    CreateOperatorDto(storedNodeId, "stored-node", OperatorType.ResultOutput))));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = storedNodeId
        });
        doc.Dispose();

        capturedFlow!.Operators.Should().ContainSingle(op => op.Id == storedNodeId);
        capturedFlow.Operators.Should().NotContain(op => op.Id == databaseNodeId);
    }

    [Fact]
    public async Task PreviewNode_WithStoredFlow_ShouldPruneUnrelatedSideEffectBranchBeforeAdmissionAndExecution()
    {
        var projectId = Guid.NewGuid();
        var sourceNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var httpNodeId = Guid.NewGuid();
        var textSaveNodeId = Guid.NewGuid();
        var sourcePort = CreatePort("Result", PortDataType.Any, PortDirection.Output);
        var targetPort = CreatePort("Result", PortDataType.Any, PortDirection.Input);
        var httpPort = CreatePort("Response", PortDataType.String, PortDirection.Output);
        var textSavePort = CreatePort("Text", PortDataType.String, PortDirection.Input);
        OperatorFlow? capturedFlow = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(
            configureFlowExecution: flowExecution =>
                StubDebugExecution(flowExecution, (flow, _, _, _) =>
                {
                    capturedFlow = flow;
                    return Task.FromResult(SingleNodeDebugResult(targetNodeId, "ResultJudgment", new() { ["Output"] = "OK" }));
                }),
            configureProjectRepository: projectRepository =>
                projectRepository.GetWithFlowAsync(projectId).Returns(new Project("preview-stored-flow")),
            configureFlowStorage: flowStorage =>
                flowStorage.LoadFlowJsonAsync(projectId).Returns(CreateStoredFlowJsonWithConnections(
                    [
                        CreateOperatorDto(sourceNodeId, "StringFormat", OperatorType.StringFormat, outputPorts: [sourcePort]),
                        CreateOperatorDto(targetNodeId, "ResultJudgment", OperatorType.ResultJudgment, inputPorts: [targetPort]),
                        CreateOperatorDto(httpNodeId, "HttpRequest", OperatorType.HttpRequest, outputPorts: [httpPort]),
                        CreateOperatorDto(textSaveNodeId, "TextSave", OperatorType.TextSave, inputPorts: [textSavePort], parameters: new() { ["FilePath"] = "unrelated-branch.txt" })
                    ],
                    [
                        CreateConnection(sourceNodeId, sourcePort.Id, targetNodeId, targetPort.Id),
                        CreateConnection(httpNodeId, httpPort.Id, textSaveNodeId, textSavePort.Id)
                    ])));

        var (doc, _) = await PostPreviewAsync(host.Client, new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = targetNodeId
        });
        doc.Dispose();

        capturedFlow!.Operators.Select(item => item.Id).Should().BeEquivalentTo([sourceNodeId, targetNodeId]);
        capturedFlow.Operators.Select(item => item.Type).Should().NotContain([OperatorType.HttpRequest, OperatorType.TextSave]);
        capturedFlow.Connections.Should().ContainSingle(c => c.SourceOperatorId == sourceNodeId && c.TargetOperatorId == targetNodeId);
    }

    [Fact]
    public async Task PreviewNode_WithStoredFlowUpstreamSideEffect_ShouldRejectBeforeDebugExecution()
    {
        var projectId = Guid.NewGuid();
        var httpNodeId = Guid.NewGuid();
        var targetNodeId = Guid.NewGuid();
        var httpPort = CreatePort("Response", PortDataType.String, PortDirection.Output);
        var targetPort = CreatePort("Result", PortDataType.Any, PortDirection.Input);
        IFlowExecutionService? flowExecution = null;

        await using var host = await PreviewNodeTestHost.CreateAsync(
            configureFlowExecution: configured =>
            {
                flowExecution = configured;
                StubDebugResult(configured, new FlowDebugExecutionResult { IsSuccess = true });
            },
            configureProjectRepository: projectRepository =>
                projectRepository.GetWithFlowAsync(projectId).Returns(new Project("preview-stored-side-effect-flow")),
            configureFlowStorage: flowStorage =>
                flowStorage.LoadFlowJsonAsync(projectId).Returns(CreateStoredFlowJsonWithConnections(
                    [
                        CreateOperatorDto(httpNodeId, "HttpRequest", OperatorType.HttpRequest, outputPorts: [httpPort]),
                        CreateOperatorDto(targetNodeId, "ResultJudgment", OperatorType.ResultJudgment, inputPorts: [targetPort])
                    ],
                    [CreateConnection(httpNodeId, httpPort.Id, targetNodeId, targetPort.Id)])));

        var (doc, payload) = await PostPreviewAsync(
            host.Client,
            new PreviewNodeRequest { ProjectId = projectId, TargetNodeId = targetNodeId },
            HttpStatusCode.BadRequest);
        doc.Dispose();

        payload.Should().Contain("ADMISSION_DRAFT_PREVIEW_SIDE_EFFECT_BLOCKED");
        payload.Should().Contain("file, network, database, or device side effects");
        await AssertDidNotExecuteDebugAsync(flowExecution!);
    }
}
