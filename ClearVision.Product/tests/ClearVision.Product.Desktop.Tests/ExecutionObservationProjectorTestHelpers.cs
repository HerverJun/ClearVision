using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Desktop.Observation;
using ClearVision.Product.Infrastructure.Operators;

namespace ClearVision.Product.Desktop.Tests;

internal static class ExecutionObservationProjectorTestHelpers
{
    public static readonly JsonSerializerOptions CamelCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static ExecutionObservationEnvelopeV1 CreateObservation(
        IReadOnlyDictionary<string, object> outputData,
        IReadOnlyList<ExecutionObservationOutputPortV1>? outputPorts = null,
        Operator? targetOperator = null,
        IReadOnlyDictionary<string, bool>? featureFlags = null)
    {
        return ExecutionObservationProjector.CreatePreviewObservation(new ExecutionObservationPreviewInput
        {
            ProjectId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            TargetNodeId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            DebugSessionId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            ClientRequestSequence = 1,
            FlowRevision = 2,
            Success = true,
            ExecutionTimeMs = 5,
            ExecutedOperatorCount = 1,
            OutputData = outputData,
            OutputPorts = outputPorts ?? [],
            TargetOperator = targetOperator,
            FeatureFlags = featureFlags ?? new Dictionary<string, bool>(),
            ObservedAtUtc = DateTimeOffset.Parse("2026-07-02T01:02:03Z")
        });
    }

    public static Operator CreateOperator(OperatorType type, IEnumerable<Parameter> parameters)
    {
        var @operator = new Operator(Guid.Parse("22222222-2222-2222-2222-222222222222"), type.ToString(), type, 0, 0);
        foreach (var parameter in parameters)
        {
            @operator.AddParameter(parameter);
        }

        return @operator;
    }

    public static Operator CreateCaliperFitV2Operator(int caliperCount = 96) =>
        CreateOperator(OperatorType.CircleMeasurement, [
            new Parameter(Guid.NewGuid(), "Method", "Method", string.Empty, "enum", "CaliperFitV2"),
            new Parameter(Guid.NewGuid(), "SearchCenterMode", "SearchCenterMode", string.Empty, "enum", "Explicit"),
            new Parameter(Guid.NewGuid(), "SearchCenterX", "SearchCenterX", string.Empty, "double", 100.0),
            new Parameter(Guid.NewGuid(), "SearchCenterY", "SearchCenterY", string.Empty, "double", 90.0),
            new Parameter(Guid.NewGuid(), "MinRadius", "MinRadius", string.Empty, "int", 20),
            new Parameter(Guid.NewGuid(), "NominalRadius", "NominalRadius", string.Empty, "double", 30.0),
            new Parameter(Guid.NewGuid(), "MaxRadius", "MaxRadius", string.Empty, "int", 40),
            new Parameter(Guid.NewGuid(), "CaliperCount", "CaliperCount", string.Empty, "int", caliperCount)
        ]);

    public static CircleCaliperFitV2Point CreateCaliperPoint(int index, double centerX, double centerY, double radius)
    {
        var angle = index * 13.0;
        var radians = angle * Math.PI / 180.0;
        return new CircleCaliperFitV2Point(
            centerX + (Math.Cos(radians) * radius),
            centerY + (Math.Sin(radians) * radius),
            index,
            angle,
            radius,
            24.0,
            "LightToDark");
    }

    public static int ParseCircleDataListIndex(string? resultPath)
    {
        if (string.IsNullOrWhiteSpace(resultPath) ||
            !resultPath.StartsWith("$[", StringComparison.Ordinal) ||
            !resultPath.EndsWith(']'))
        {
            return -1;
        }

        return int.TryParse(resultPath[2..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index
            : -1;
    }

    public static ExecutionVisualSceneV1 ReconcileVisualSceneForTest(
        ExecutionVisualSceneV1 visualScene,
        ExecutionObservationDetailNodeV1 detail)
    {
        var method = typeof(ExecutionObservationProjector).GetMethod(
            "ReconcileVisualSceneWithDetail",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        return (ExecutionVisualSceneV1)method.Invoke(null, [visualScene, detail])!;
    }

    public static ExecutionVisualSceneV1 CreateVisualSceneForTest(
        IReadOnlyList<ExecutionVisualScenePrimitiveV1> primitives,
        int existingDiagnosticCount) =>
        new()
        {
            Primitives = primitives.ToList(),
            Diagnostics = Enumerable.Range(0, existingDiagnosticCount)
                .Select(index => new ExecutionVisualSceneDiagnosticV1
                {
                    Code = $"existing-{index.ToString("D2", CultureInfo.InvariantCulture)}",
                    Message = "existing diagnostic"
                })
                .ToList()
        };

    public static ExecutionVisualScenePrimitiveV1 CreateScenePrimitive(
        string primitiveId,
        Guid outputPortId,
        string resultPath) =>
        new()
        {
            PrimitiveId = primitiveId,
            Kind = "circle",
            Layer = "measurement",
            ZOrder = 10,
            Visible = true,
            Selectable = true,
            Geometry = new ExecutionVisualSceneGeometryV1
            {
                CenterX = 10,
                CenterY = 20,
                Radius = 5
            },
            Style = new ExecutionVisualSceneStyleV1(),
            OutputPortId = outputPortId,
            ResultPathVersion = 1,
            ResultPath = resultPath
        };

    public static ExecutionObservationDetailNodeV1? FindNode(ExecutionObservationDetailNodeV1 root, string name)
    {
        if (string.Equals(root.Name, name, StringComparison.Ordinal))
        {
            return root;
        }

        foreach (var child in root.Children)
        {
            var found = FindNode(child, name);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    public static IEnumerable<ExecutionObservationDetailNodeV1> FindNodes(ExecutionObservationDetailNodeV1 root, string name)
    {
        if (string.Equals(root.Name, name, StringComparison.Ordinal))
        {
            yield return root;
        }

        foreach (var child in root.Children)
        {
            foreach (var found in FindNodes(child, name))
            {
                yield return found;
            }
        }
    }

}

internal sealed class ThrowingGetterDto
{
    public int Safe => 1;

    public int Explodes => throw new InvalidOperationException("getter failed");
}

internal sealed class ThrowingToStringValue
{
    public override string ToString() => throw new InvalidOperationException("ToString failed");
}

internal sealed class ThrowingEnumerable : IEnumerable
{
    public int GetEnumeratorCallCount { get; private set; }

    public IEnumerator GetEnumerator()
    {
        GetEnumeratorCallCount++;
        throw new InvalidOperationException("enumeration failed");
    }
}

internal sealed class CountingInfiniteEnumerable : IEnumerable
{
    public int MoveNextCount { get; private set; }

    public IEnumerator GetEnumerator()
    {
        while (true)
        {
            MoveNextCount++;
            yield return MoveNextCount;
        }
    }
}

internal sealed class StableReadOnlyCollection<T> : IReadOnlyCollection<T>
{
    private readonly IReadOnlyList<T> _items;

    public StableReadOnlyCollection(IReadOnlyList<T> items)
    {
        _items = items;
    }

    public int Count => _items.Count;

    public int MoveNextCount { get; private set; }

    public IEnumerator<T> GetEnumerator()
    {
        foreach (var item in _items)
        {
            MoveNextCount++;
            yield return item;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
