using System.Collections;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using FluentAssertions;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Desktop.Tests;

internal static class PreviewNodeTestHelpers
{
    public const string ArtifactOwnerTestUserId = "preview-owner-user";
    public const string OtherArtifactTestUserId = "preview-other-user";

    public static void StubDebugExecution(
        IFlowExecutionService flowExecution,
        Func<OperatorFlow, DebugOptions, Dictionary<string, object>?, CancellationToken, Task<FlowDebugExecutionResult>> handler)
    {
        flowExecution.ExecuteDebugWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<DebugOptions>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<ProjectVariableExecutionContext?>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => handler(
                callInfo.ArgAt<ExecutionSnapshot>(0).CreateExecutionFlow(),
                callInfo.ArgAt<DebugOptions>(1),
                callInfo.ArgAt<Dictionary<string, object>?>(2),
                callInfo.ArgAt<CancellationToken>(4)));
    }

    public static void StubDebugResult(
        IFlowExecutionService flowExecution,
        FlowDebugExecutionResult result) =>
        StubDebugExecution(flowExecution, (_, _, _, _) => Task.FromResult(result));

    public static Task AssertDidNotExecuteDebugAsync(IFlowExecutionService flowExecution) =>
        flowExecution.DidNotReceiveWithAnyArgs().ExecuteDebugWithSnapshotAsync(
            Arg.Any<ExecutionSnapshot>(),
            Arg.Any<DebugOptions>(),
            Arg.Any<Dictionary<string, object>?>(),
            Arg.Any<ProjectVariableExecutionContext?>(),
            Arg.Any<CancellationToken>());

    public static FlowDebugExecutionResult SingleNodeDebugResult(
        Guid nodeId,
        string operatorName,
        Dictionary<string, object> outputs,
        Guid? debugSessionId = null,
        bool isSuccess = true,
        string? errorMessage = null,
        long executionTimeMs = 8,
        Dictionary<string, object>? inputSnapshot = null) =>
        new()
        {
            IsSuccess = isSuccess,
            ErrorMessage = errorMessage,
            DebugSessionId = debugSessionId ?? Guid.NewGuid(),
            ExecutionTimeMs = executionTimeMs,
            IntermediateResults = isSuccess
                ? new Dictionary<Guid, Dictionary<string, object>> { [nodeId] = outputs }
                : new Dictionary<Guid, Dictionary<string, object>>(),
            DebugOperatorResults =
            [
                new OperatorDebugResult
                {
                    OperatorId = nodeId,
                    OperatorName = operatorName,
                    IsSuccess = isSuccess,
                    ErrorMessage = errorMessage,
                    ExecutionOrder = 0,
                    ExecutionTimeMs = executionTimeMs,
                    InputSnapshot = inputSnapshot,
                    OutputSnapshot = outputs
                }
            ]
        };

    public static async Task<(JsonDocument Doc, string Payload)> PostPreviewAsync(
        HttpClient client,
        PreviewNodeRequest request,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
    {
        using var response = await client.PostAsJsonAsync("/api/flows/preview-node", request);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expectedStatus, payload);
        return (JsonDocument.Parse(payload), payload);
    }

    public static int ReadIntValue(object? value)
    {
        return value switch
        {
            int intValue => intValue,
            long longValue => (int)longValue,
            double doubleValue => (int)doubleValue,
            JsonElement jsonElement when jsonElement.ValueKind == JsonValueKind.Number => jsonElement.GetInt32(),
            _ => throw new InvalidOperationException($"Unsupported parameter value: {value?.GetType().FullName ?? "<null>"}")
        };
    }

    public static string ReadStringValue(object? value)
    {
        return value switch
        {
            string stringValue => stringValue,
            JsonElement jsonElement when jsonElement.ValueKind == JsonValueKind.String => jsonElement.GetString() ?? string.Empty,
            _ => Convert.ToString(value) ?? string.Empty
        };
    }

    public static byte[] CreateBinaryPreviewImageBytes()
    {
        using var image = new Mat(2, 2, MatType.CV_8UC1, Scalar.All(0));
        image.Set(0, 0, 255);
        image.Set(1, 1, 255);
        return image.ToBytes(".png");
    }

    public static byte[] CreateTwoAreaBlobPreviewImageBytes()
    {
        using var image = new Mat(100, 120, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(image, new OpenCvSharp.Rect(10, 10, 10, 10), Scalar.White, -1);
        Cv2.Rectangle(image, new OpenCvSharp.Rect(60, 10, 30, 20), Scalar.White, -1);
        return image.ToBytes(".png");
    }

    public static byte[] CreateFiveBlobPreviewImageBytes()
    {
        using var image = new Mat(100, 140, MatType.CV_8UC1, Scalar.Black);
        for (var index = 0; index < 5; index++)
        {
            Cv2.Rectangle(image, new OpenCvSharp.Rect(8 + (index * 25), 20, 10, 10), Scalar.White, -1);
        }

        return image.ToBytes(".png");
    }

    public static JsonElement GetObservationOutputNode(JsonElement responseRoot, string outputName)
    {
        return responseRoot
            .GetProperty("observation")
            .GetProperty("detail")
            .GetProperty("children")
            .EnumerateArray()
            .Single(item => string.Equals(item.GetProperty("name").GetString(), outputName, StringComparison.Ordinal));
    }

    public static int CountGreenPixels(Mat image, OpenCvSharp.Rect region)
    {
        using var roi = new Mat(image, region);
        using var greenMask = new Mat();
        Cv2.InRange(roi, new Scalar(0, 180, 0), new Scalar(80, 255, 80), greenMask);
        return Cv2.CountNonZero(greenMask);
    }

    public static async Task<FlowDebugExecutionResult> CompleteWhenCanceledAsync(
        Guid targetNodeId,
        CancellationToken cancellationToken,
        TaskCompletionSource<object?> cancellationObserved)
    {
        using var registration = cancellationToken.Register(() => cancellationObserved.TrySetResult(null));
        await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        return new FlowDebugExecutionResult
        {
            IsSuccess = false,
            ErrorMessage = "Canceled",
            IntermediateResults = new Dictionary<Guid, Dictionary<string, object>>
            {
                [targetNodeId] = new()
            }
        };
    }

    public static UpdateFlowRequest CreateUpdateFlowRequest(params object[] items)
    {
        var flow = new UpdateFlowRequest();
        foreach (var item in items)
        {
            switch (item)
            {
                case OperatorDto operatorDto:
                    flow.Operators.Add(operatorDto);
                    break;
                case OperatorConnectionDto connectionDto:
                    flow.Connections.Add(connectionDto);
                    break;
            }
        }

        return flow;
    }

    public static ProjectGlobalVariableSchema CreatePreviewVariableSchema(Guid variableId, long initialValue)
    {
        return new ProjectGlobalVariableSchema
        {
            Variables =
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = variableId,
                    Name = "stats.count",
                    DisplayName = "Count",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = JsonSerializer.SerializeToElement(initialValue),
                    ManualWriteAllowed = true
                }
            ]
        };
    }

    public static async Task<JsonElement> PostPreviewReadAsync(
        PreviewNodeTestHost host,
        Guid projectId,
        OperatorDto read,
        Guid debugSessionId)
    {
        using var response = await host.Client.PostAsJsonAsync("/api/flows/preview-node", new PreviewNodeRequest
        {
            ProjectId = projectId,
            TargetNodeId = read.Id,
            DebugSessionId = debugSessionId,
            FlowData = CreateUpdateFlowRequest(read)
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, payload);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    public static OperatorDto CreateOperatorDto(
        Guid id,
        string name,
        OperatorType type,
        List<PortDto>? inputPorts = null,
        List<PortDto>? outputPorts = null,
        Dictionary<string, object>? parameters = null)
    {
        return new OperatorDto
        {
            Id = id,
            Name = name,
            Type = type,
            X = 0,
            Y = 0,
            IsEnabled = true,
            InputPorts = inputPorts ?? new List<PortDto>(),
            OutputPorts = outputPorts ?? new List<PortDto>(),
            Parameters = parameters?.Select(kvp => new ParameterDto
            {
                Id = Guid.NewGuid(),
                Name = kvp.Key,
                DisplayName = kvp.Key,
                DataType = kvp.Value switch
                {
                    int => "int",
                    long => "int",
                    float => "double",
                    double => "double",
                    bool => "bool",
                    _ => "string"
                },
                Value = kvp.Value,
                DefaultValue = kvp.Value,
                IsRequired = false
            }).ToList() ?? new List<ParameterDto>()
        };
    }

    public static PortDto CreatePort(
        string name,
        PortDataType dataType,
        PortDirection direction,
        bool isRequired = false)
    {
        return new PortDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            DataType = dataType,
            Direction = direction,
            IsRequired = isRequired
        };
    }

    public static OperatorConnectionDto CreateConnection(
        Guid sourceOperatorId,
        Guid sourcePortId,
        Guid targetOperatorId,
        Guid targetPortId)
    {
        return new OperatorConnectionDto
        {
            Id = Guid.NewGuid(),
            SourceOperatorId = sourceOperatorId,
            SourcePortId = sourcePortId,
            TargetOperatorId = targetOperatorId,
            TargetPortId = targetPortId
        };
    }

    public static string CreateStoredFlowJson(params OperatorDto[] operators)
    {
        var flowDto = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "StoredPreviewFlow",
            Operators = operators.ToList(),
            Connections = new List<OperatorConnectionDto>()
        };

        return JsonSerializer.Serialize(flowDto, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        });
    }

    public static string CreateStoredFlowJsonWithConnections(
        IEnumerable<OperatorDto> operators,
        IEnumerable<OperatorConnectionDto> connections)
    {
        var flowDto = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "StoredPreviewFlow",
            Operators = operators.ToList(),
            Connections = connections.ToList()
        };

        return JsonSerializer.Serialize(flowDto, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        });
    }

    public static string MutateArtifactId(string artifactId)
    {
        var chars = artifactId.ToCharArray();
        chars[0] = chars[0] switch
        {
            >= 'a' and <= 'z' => char.ToUpperInvariant(chars[0]),
            >= 'A' and <= 'Z' => char.ToLowerInvariant(chars[0]),
            '0' => '1',
            '1' => '2',
            '-' => '_',
            '_' => '-',
            _ => '0'
        };

        return new string(chars);
    }

}

internal sealed class UnsafePreviewValue
{
    public int Safe => 1;

    public int Explodes => throw new InvalidOperationException("getter failed");
}

internal sealed class ThrowingToStringPreviewValue
{
    public override string ToString() => throw new InvalidOperationException("ToString failed");
}
