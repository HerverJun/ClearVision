// MorphologyCore.cs
// 旧版形态学算子纯托管参数解析、输入归一化与锚点边界校验核心（零 OpenCV 依赖）
// 作者：蘅芜君

using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct MorphologyParameters(
    string Operation,
    string KernelShape,
    int KernelSize,
    int Iterations,
    int AnchorX,
    int AnchorY);

internal static class MorphologyCore
{
    public const string DefaultOperation = "Erode";
    public const string DefaultKernelShape = "Rect";
    public const int DefaultKernelSize = 3;
    public const int MinKernelSize = 1;
    public const int MaxKernelSize = 51;
    public const int DefaultIterations = 1;
    public const int MinIterations = 1;
    public const int MaxIterations = 10;
    public const int DefaultAnchor = -1;

    private static readonly string[] DeclaredInputPorts = ["Image"];

    private static readonly HashSet<string> ValidOperations = new(StringComparer.OrdinalIgnoreCase)
    {
        "erode",
        "dilate",
        "open",
        "opening",
        "close",
        "closing",
        "gradient",
        "tophat",
        "top_hat",
        "blackhat",
        "black_hat"
    };

    private static readonly HashSet<string> ValidShapes = new(StringComparer.OrdinalIgnoreCase)
    {
        "rect",
        "rectangle",
        "cross",
        "crossshape",
        "ellipse"
    };

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error) =>
        OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputPorts, out error);

    public static ValidationResult ValidateParameters(Operator? @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out MorphologyParameters parameters,
        out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryBuildParameterMap(@operator, out var paramMap, out error))
        {
            return false;
        }

        if (!TryReadStringParam(paramMap, "Operation", DefaultOperation, out var operation, out error))
        {
            return false;
        }

        operation = operation.Trim();
        if (!ValidOperations.Contains(operation))
        {
            error = $"Unsupported operation: {operation}";
            return false;
        }

        if (!TryReadStringParam(paramMap, "KernelShape", DefaultKernelShape, out var kernelShape, out error))
        {
            return false;
        }

        kernelShape = kernelShape.Trim();
        if (!ValidShapes.Contains(kernelShape))
        {
            error = $"Unsupported kernel shape: {kernelShape}";
            return false;
        }

        if (!TryReadStrictIntParam(paramMap, "KernelSize", DefaultKernelSize, out var kernelSize, out error) ||
            kernelSize < MinKernelSize ||
            kernelSize > MaxKernelSize)
        {
            error = string.IsNullOrEmpty(error)
                ? $"KernelSize must be an integer between {MinKernelSize} and {MaxKernelSize}."
                : error;
            return false;
        }

        if (!TryReadStrictIntParam(paramMap, "Iterations", DefaultIterations, out var iterations, out error) ||
            iterations < MinIterations ||
            iterations > MaxIterations)
        {
            error = string.IsNullOrEmpty(error)
                ? $"Iterations must be an integer between {MinIterations} and {MaxIterations}."
                : error;
            return false;
        }

        if (!TryReadStrictIntParam(paramMap, "AnchorX", DefaultAnchor, out var anchorX, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(paramMap, "AnchorY", DefaultAnchor, out var anchorY, out error))
        {
            return false;
        }

        if (!IsValidAnchor(anchorX, kernelSize))
        {
            error = $"AnchorX must be -1 or in range [0, {kernelSize - 1}].";
            return false;
        }

        if (!IsValidAnchor(anchorY, kernelSize))
        {
            error = $"AnchorY must be -1 or in range [0, {kernelSize - 1}].";
            return false;
        }

        parameters = new MorphologyParameters(operation, kernelShape, kernelSize, iterations, anchorX, anchorY);
        return true;
    }

    private static bool IsValidAnchor(int anchor, int kernelSize) =>
        anchor == -1 || (anchor >= 0 && anchor < kernelSize);

    private static bool TryBuildParameterMap(
        Operator @operator,
        out Dictionary<string, Parameter> map,
        out string error)
    {
        map = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!map.TryAdd(parameter.Name, parameter))
            {
                error = $"Duplicate parameter name '{parameter.Name}' (case-insensitive collision).";
                return false;
            }
        }

        return true;
    }

    private static bool TryReadStringParam(
        Dictionary<string, Parameter> map,
        string name,
        string defaultValue,
        out string value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        if (!map.TryGetValue(name, out var parameter))
        {
            return true;
        }

        var raw = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.Value);
        if (raw is null)
        {
            return true;
        }

        if (raw is string text)
        {
            value = text;
            return true;
        }

        error = $"Parameter '{name}' must be a string.";
        return false;
    }

    private static bool TryReadStrictIntParam(
        Dictionary<string, Parameter> map,
        string name,
        int defaultValue,
        out int value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        if (!map.TryGetValue(name, out var parameter))
        {
            return true;
        }

        var raw = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.Value);
        if (raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case string str:
                if (int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    return true;
                }

                break;
        }

        error = $"Parameter '{name}' must be an exact integer.";
        return false;
    }
}
