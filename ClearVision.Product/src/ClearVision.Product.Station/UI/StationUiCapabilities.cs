using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station.UI;

public enum StationInputMode
{
    None = 0,
    File = 1,
    Camera = 2
}

public sealed record StationUiCapabilityPlan
{
    public bool HasPackage { get; init; }

    public StationInputMode InputMode { get; init; } = StationInputMode.None;

    public bool ShowCameraStatus { get; init; }

    public bool ShowPlcStatus { get; init; }

    public int PlcOperatorCount { get; init; }

    public IReadOnlyList<string> PlcProtocols { get; init; } = [];

    public bool ShowRuntimeParameters { get; init; }

    public int TunableParameterCount { get; init; }

    public bool ShowGlobalVariables { get; init; }

    public int GlobalVariableCount { get; init; }

    public bool CanEditGlobalVariables { get; init; }

    public bool ShowPrimaryOutputs { get; init; }

    public bool ShowYieldMetrics { get; init; }

    public bool ShowOfflineInputButtons { get; init; }

    public bool HasProjectAssets { get; init; }

    public int CalibrationAssetCount { get; init; }

    public int SpatialAssetCount { get; init; }

    public bool HasDeepLearningOperators { get; init; }

    public bool ShowLeftToolsSection => ShowRuntimeParameters || ShowGlobalVariables;

    public static StationUiCapabilityPlan Empty { get; } = new()
    {
        HasPackage = false,
        InputMode = StationInputMode.None,
        ShowOfflineInputButtons = true
    };
}

/// <summary>
/// Pure-logic package capability resolver that determines which Station UI cards
/// and toolbar controls should be shown for the currently loaded RuntimePackage.
/// </summary>
public static class StationUiCapabilityResolver
{
    private const int MaxSubGraphDepth = 16;

    private static readonly JsonSerializerOptions SubGraphJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    private static readonly HashSet<OperatorType> PlcOperatorTypes =
    [
        OperatorType.ModbusCommunication,
        OperatorType.SiemensS7Communication,
        OperatorType.MitsubishiMcCommunication,
        OperatorType.OmronFinsCommunication
    ];

    private static readonly HashSet<OperatorType> DeepLearningOperatorTypes =
    [
        OperatorType.DeepLearning,
        OperatorType.AnomalyDetection,
        OperatorType.OcrRecognition
    ];

    private static readonly HashSet<OperatorType> PrimaryOutputLikelyOperatorTypes =
    [
        OperatorType.OcrRecognition,
        OperatorType.CodeRecognition,
        OperatorType.DeepLearning,
        OperatorType.AnomalyDetection,
        OperatorType.Measurement,
        OperatorType.CircleMeasurement,
        OperatorType.LineMeasurement,
        OperatorType.AngleMeasurement,
        OperatorType.GapMeasurement,
        OperatorType.ContourMeasurement,
        OperatorType.CaliperTool,
        OperatorType.ArcCaliper,
        OperatorType.WidthMeasurement,
        OperatorType.GeoMeasurement,
        OperatorType.ColorMeasurement,
        OperatorType.BlobAnalysis,
        OperatorType.BlobLabeling,
        OperatorType.ColorDetection,
        OperatorType.TemplateMatching,
        OperatorType.ShapeMatching,
        OperatorType.GradientShapeMatch,
        OperatorType.PyramidShapeMatch,
        OperatorType.PlanarMatching,
        OperatorType.LocalDeformableMatching,
        OperatorType.SharpnessEvaluation
    ];

    public static StationUiCapabilityPlan Resolve(RuntimePackage? package, bool hasObservedPrimaryOutputs = false)
    {
        if (package?.Flow == null)
        {
            return StationUiCapabilityPlan.Empty;
        }

        var enabledOperators = EnumerateEnabledOperators(package.Flow);
        var imageOp = enabledOperators.FirstOrDefault(op =>
            OperatorTypeAliasResolver.Resolve(op.Type) == OperatorType.ImageAcquisition);

        var inputMode = StationInputMode.None;
        if (imageOp != null)
        {
            var sourceType = GetImageAcquisitionSourceType(imageOp);
            inputMode = sourceType.Equals("File", StringComparison.OrdinalIgnoreCase)
                ? StationInputMode.File
                : StationInputMode.Camera;
        }

        var plcOperators = EnumerateEnabledPlcOperators(package.Flow);
        var plcProtocols = plcOperators
            .Select(op => FormatPlcProtocolLabel(OperatorTypeAliasResolver.Resolve(op.Type)))
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var tunableParameters = (package.ParameterSchema?.Parameters ?? [])
            .Count(definition =>
                definition.SiteTunable &&
                definition.ValueType == RuntimeParameterValueType.Number &&
                definition.UiKind == RuntimeParameterUiKind.NumericInput);

        var globalVariables = package.GlobalVariables?.Variables ?? [];
        var canEditGlobalVariables = globalVariables.Any(variable => variable.ManualWriteAllowed);

        var hasDeepLearning = enabledOperators.Any(op =>
            DeepLearningOperatorTypes.Contains(OperatorTypeAliasResolver.Resolve(op.Type)));

        var hasLikelyPrimaryOutputs = hasObservedPrimaryOutputs ||
            enabledOperators.Any(op =>
                PrimaryOutputLikelyOperatorTypes.Contains(OperatorTypeAliasResolver.Resolve(op.Type)));

        var calibrationCount = package.Manifest.Assets?.CalibrationAssets?.Count ?? 0;
        var spatialCount = package.Manifest.Assets?.SpatialAssets?.Count ?? 0;

        return new StationUiCapabilityPlan
        {
            HasPackage = true,
            InputMode = inputMode,
            ShowCameraStatus = inputMode == StationInputMode.Camera,
            ShowPlcStatus = plcOperators.Count > 0,
            PlcOperatorCount = plcOperators.Count,
            PlcProtocols = plcProtocols,
            ShowRuntimeParameters = tunableParameters > 0,
            TunableParameterCount = tunableParameters,
            ShowGlobalVariables = globalVariables.Count > 0,
            GlobalVariableCount = globalVariables.Count,
            CanEditGlobalVariables = canEditGlobalVariables,
            ShowPrimaryOutputs = hasLikelyPrimaryOutputs,
            ShowYieldMetrics = true,
            ShowOfflineInputButtons = inputMode != StationInputMode.Camera,
            HasProjectAssets = calibrationCount > 0 || spatialCount > 0 || hasDeepLearning,
            CalibrationAssetCount = calibrationCount,
            SpatialAssetCount = spatialCount,
            HasDeepLearningOperators = hasDeepLearning
        };
    }

    public static List<OperatorDto> EnumerateEnabledPlcOperators(OperatorFlowDto flow, int depth = 0)
    {
        return EnumerateEnabledOperators(flow, depth)
            .Where(op => PlcOperatorTypes.Contains(OperatorTypeAliasResolver.Resolve(op.Type)))
            .ToList();
    }

    public static List<OperatorDto> EnumerateEnabledOperators(OperatorFlowDto flow, int depth = 0)
    {
        var result = new List<OperatorDto>();
        if (depth > MaxSubGraphDepth || flow.Operators == null)
        {
            return result;
        }

        foreach (var op in flow.Operators)
        {
            if (op == null || !op.IsEnabled)
            {
                continue;
            }

            result.Add(op);
            var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);
            if (resolvedType == OperatorType.ForEach &&
                TryExtractForEachSubGraph(op, out var subGraph) &&
                subGraph != null)
            {
                result.AddRange(EnumerateEnabledOperators(subGraph, depth + 1));
            }
        }

        return result;
    }

    public static string GetImageAcquisitionSourceType(OperatorDto op)
    {
        return NormalizeOptionValue(GetParameterString(op, "SourceType", "File"), "File");
    }

    public static string GetParameterString(OperatorDto op, string parameterName, string fallback)
    {
        var parameter = op.Parameters?.FirstOrDefault(item =>
            string.Equals(item.Name, parameterName, StringComparison.OrdinalIgnoreCase));
        var value = parameter?.Value ?? parameter?.DefaultValue;
        var text = value?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    public static string NormalizeOptionValue(string? value, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        var separatorIndex = normalized.IndexOf('|', StringComparison.Ordinal);
        return separatorIndex >= 0
            ? normalized[..separatorIndex].Trim()
            : normalized;
    }

    private static string FormatPlcProtocolLabel(OperatorType type)
    {
        return type switch
        {
            OperatorType.SiemensS7Communication => "S7",
            OperatorType.MitsubishiMcCommunication => "MC",
            OperatorType.OmronFinsCommunication => "FINS",
            OperatorType.ModbusCommunication => "Modbus",
            _ => string.Empty
        };
    }

    private static bool TryExtractForEachSubGraph(OperatorDto forEachOperator, out OperatorFlowDto? subGraph)
    {
        subGraph = null;
        var parameter = forEachOperator.Parameters?.FirstOrDefault(item =>
            string.Equals(item.Name, "SubGraph", StringComparison.OrdinalIgnoreCase));
        var raw = parameter?.Value ?? parameter?.DefaultValue;
        if (raw == null)
        {
            return false;
        }

        try
        {
            if (raw is OperatorFlowDto directFlow)
            {
                subGraph = directFlow;
                return true;
            }

            if (raw is string text && !string.IsNullOrWhiteSpace(text))
            {
                subGraph = JsonSerializer.Deserialize<OperatorFlowDto>(text, SubGraphJsonOptions);
                return subGraph != null;
            }

            if (raw is JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.String)
                {
                    var nestedJson = element.GetString();
                    if (!string.IsNullOrWhiteSpace(nestedJson))
                    {
                        subGraph = JsonSerializer.Deserialize<OperatorFlowDto>(nestedJson, SubGraphJsonOptions);
                        return subGraph != null;
                    }
                }
                else if (element.ValueKind == JsonValueKind.Object)
                {
                    subGraph = element.Deserialize<OperatorFlowDto>(SubGraphJsonOptions);
                    return subGraph != null;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}
