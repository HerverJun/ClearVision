// MorphologicalOperationCore.cs
// 形态学操作算子纯托管参数严格解析、锚点边界门禁、二维结构元素构建、纯托管多通道极值形态学核心与精确图像契约（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum MorphologicalOperationKind
{
    Erode = 0,
    Dilate = 1,
    Open = 2,
    Close = 3,
    Gradient = 4,
    TopHat = 5,
    BlackHat = 6
}

internal enum MorphologicalOperationKernelShape
{
    Rect = 0,
    Cross = 1,
    Ellipse = 2
}

internal enum MorphologicalOperationImageDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2
}

internal readonly record struct MorphologicalOperationParameters(
    MorphologicalOperationKind Operation,
    string CanonicalOperation,
    MorphologicalOperationKernelShape KernelShape,
    string CanonicalKernelShape,
    int KernelWidth,
    int KernelHeight,
    int Iterations,
    int AnchorX,
    int AnchorY,
    int EffectiveAnchorX,
    int EffectiveAnchorY)
{
    public bool UsesDefaultCenterAnchor => AnchorX == -1 && AnchorY == -1;

    public string KernelSizeLabel =>
        string.Create(CultureInfo.InvariantCulture, $"{KernelWidth}x{KernelHeight}");
}

internal readonly record struct MorphologicalOperationKernelOffset(int Dx, int Dy);

internal static class MorphologicalOperationCore
{
    public const string DefaultOperation = "Close";
    public const string DefaultKernelShape = "Rect";

    public const int DefaultKernelWidth = 3;
    public const int DefaultKernelHeight = 3;
    public const int MinKernelDimension = 1;
    public const int MaxKernelDimension = 51;

    public const int DefaultIterations = 1;
    public const int MinIterations = 1;
    public const int MaxIterations = 10;

    public const int DefaultAnchor = -1;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const string OperationRuleReasonCode = "MORPHOLOGICAL_OPERATION_TYPE";
    public const string KernelShapeRuleReasonCode = "MORPHOLOGICAL_OPERATION_KERNEL_SHAPE";
    public const string KernelWidthRuleReasonCode = "MORPHOLOGICAL_OPERATION_KERNEL_WIDTH";
    public const string KernelHeightRuleReasonCode = "MORPHOLOGICAL_OPERATION_KERNEL_HEIGHT";
    public const string IterationsRuleReasonCode = "MORPHOLOGICAL_OPERATION_ITERATIONS";
    public const string AnchorXRuleReasonCode = "MORPHOLOGICAL_OPERATION_ANCHOR_X";
    public const string AnchorYRuleReasonCode = "MORPHOLOGICAL_OPERATION_ANCHOR_Y";
    public const string OutputImageRuleReasonCode = "MORPHOLOGICAL_OPERATION_OUTPUT";

    private const NumberStyles StrictFloatStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowExponent;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out MorphologicalOperationParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryBuildCaseInsensitiveParameterMap(@operator, out var paramMap, out error))
        {
            return false;
        }

        if (!TryResolveOperationParam(paramMap, out var operation, out var canonicalOperation, out error))
        {
            return false;
        }

        if (!TryResolveKernelShapeParam(paramMap, out var kernelShape, out var canonicalKernelShape, out error))
        {
            return false;
        }

        if (!TryReadStrictIntFromMap(paramMap, "KernelWidth", DefaultKernelWidth, out var kernelWidth) ||
            kernelWidth < MinKernelDimension ||
            kernelWidth > MaxKernelDimension)
        {
            error = $"KernelWidth must be an exact integer between {MinKernelDimension} and {MaxKernelDimension}.";
            return false;
        }

        if (!TryReadStrictIntFromMap(paramMap, "KernelHeight", DefaultKernelHeight, out var kernelHeight) ||
            kernelHeight < MinKernelDimension ||
            kernelHeight > MaxKernelDimension)
        {
            error = $"KernelHeight must be an exact integer between {MinKernelDimension} and {MaxKernelDimension}.";
            return false;
        }

        if (!TryReadStrictIntFromMap(paramMap, "Iterations", DefaultIterations, out var iterations) ||
            iterations < MinIterations ||
            iterations > MaxIterations)
        {
            error = $"Iterations must be an exact integer between {MinIterations} and {MaxIterations}.";
            return false;
        }

        if (!TryReadStrictIntFromMap(paramMap, "AnchorX", DefaultAnchor, out var anchorX))
        {
            error = "AnchorX must be an exact integer (-1 for center, or 0..KernelWidth-1).";
            return false;
        }

        if (!TryReadStrictIntFromMap(paramMap, "AnchorY", DefaultAnchor, out var anchorY))
        {
            error = "AnchorY must be an exact integer (-1 for center, or 0..KernelHeight-1).";
            return false;
        }

        if (!TryResolveAnchor(
                anchorX,
                anchorY,
                kernelWidth,
                kernelHeight,
                out var effectiveAnchorX,
                out var effectiveAnchorY,
                out error))
        {
            return false;
        }

        parameters = new MorphologicalOperationParameters(
            operation,
            canonicalOperation,
            kernelShape,
            canonicalKernelShape,
            kernelWidth,
            kernelHeight,
            iterations,
            anchorX,
            anchorY,
            effectiveAnchorX,
            effectiveAnchorY);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeOperation(
        object? raw,
        out MorphologicalOperationKind operation,
        out string canonicalOperation)
    {
        operation = MorphologicalOperationKind.Close;
        canonicalOperation = string.Empty;

        if (!TryExtractStringPayload(raw, out var rawString) ||
            !TryExtractEnumToken(rawString, out var token))
        {
            return false;
        }

        if (token.Equals("Erode", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.Erode;
            canonicalOperation = "Erode";
            return true;
        }

        if (token.Equals("Dilate", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.Dilate;
            canonicalOperation = "Dilate";
            return true;
        }

        if (token.Equals("Open", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.Open;
            canonicalOperation = "Open";
            return true;
        }

        if (token.Equals("Close", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.Close;
            canonicalOperation = "Close";
            return true;
        }

        if (token.Equals("Gradient", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.Gradient;
            canonicalOperation = "Gradient";
            return true;
        }

        if (token.Equals("TopHat", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.TopHat;
            canonicalOperation = "TopHat";
            return true;
        }

        if (token.Equals("BlackHat", StringComparison.OrdinalIgnoreCase))
        {
            operation = MorphologicalOperationKind.BlackHat;
            canonicalOperation = "BlackHat";
            return true;
        }

        return false;
    }

    public static bool TryNormalizeKernelShape(
        object? raw,
        out MorphologicalOperationKernelShape kernelShape,
        out string canonicalKernelShape)
    {
        kernelShape = MorphologicalOperationKernelShape.Rect;
        canonicalKernelShape = string.Empty;

        if (!TryExtractStringPayload(raw, out var rawString) ||
            !TryExtractEnumToken(rawString, out var token))
        {
            return false;
        }

        if (token.Equals("Rect", StringComparison.OrdinalIgnoreCase))
        {
            kernelShape = MorphologicalOperationKernelShape.Rect;
            canonicalKernelShape = "Rect";
            return true;
        }

        if (token.Equals("Cross", StringComparison.OrdinalIgnoreCase))
        {
            kernelShape = MorphologicalOperationKernelShape.Cross;
            canonicalKernelShape = "Cross";
            return true;
        }

        if (token.Equals("Ellipse", StringComparison.OrdinalIgnoreCase))
        {
            kernelShape = MorphologicalOperationKernelShape.Ellipse;
            canonicalKernelShape = "Ellipse";
            return true;
        }

        return false;
    }

    public static bool TryResolveAnchor(
        int anchorX,
        int anchorY,
        int kernelWidth,
        int kernelHeight,
        out int effectiveAnchorX,
        out int effectiveAnchorY,
        out string error)
    {
        effectiveAnchorX = 0;
        effectiveAnchorY = 0;

        if (kernelWidth < MinKernelDimension || kernelWidth > MaxKernelDimension ||
            kernelHeight < MinKernelDimension || kernelHeight > MaxKernelDimension)
        {
            error = $"Kernel dimensions ({kernelWidth}x{kernelHeight}) must be within [{MinKernelDimension}, {MaxKernelDimension}].";
            return false;
        }

        if (anchorX == -1 && anchorY == -1)
        {
            effectiveAnchorX = kernelWidth / 2;
            effectiveAnchorY = kernelHeight / 2;
            error = string.Empty;
            return true;
        }

        if ((anchorX == -1) != (anchorY == -1))
        {
            error = $"Anchor ({anchorX}, {anchorY}) cannot set -1 on a single axis; AnchorX and AnchorY must either both be -1 (geometric center) or both lie within [0, {kernelWidth - 1}] x [0, {kernelHeight - 1}].";
            return false;
        }

        if (anchorX < 0 || anchorY < 0 || anchorX >= kernelWidth || anchorY >= kernelHeight)
        {
            error = $"Anchor ({anchorX}, {anchorY}) is out of bounds for kernel size {kernelWidth}x{kernelHeight}; valid coordinates are (-1, -1) or X in [0, {kernelWidth - 1}] and Y in [0, {kernelHeight - 1}].";
            return false;
        }

        effectiveAnchorX = anchorX;
        effectiveAnchorY = anchorY;
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeImageInputKey(
        Dictionary<string, object>? inputs,
        out bool hasImageEntry,
        out string error)
    {
        hasImageEntry = false;
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;
        foreach (var entry in inputs)
        {
            if (string.Equals(entry.Key, "Image", StringComparison.OrdinalIgnoreCase))
            {
                if (matchedKey is not null)
                {
                    error = "Ambiguous duplicate input keys matching 'Image'.";
                    return false;
                }

                matchedKey = entry.Key;
                matchedValue = entry.Value;
            }
        }

        if (matchedKey is null)
        {
            return true;
        }

        if (!string.Equals(matchedKey, "Image", StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs["Image"] = matchedValue!;
        }

        hasImageEntry = matchedValue is not null;
        return true;
    }

    public static bool TryValidateImageLayout(
        string depthName,
        int channels,
        out MorphologicalOperationImageDepth imageDepth,
        out string failureCode,
        out string error)
    {
        imageDepth = MorphologicalOperationImageDepth.Cv8U;

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: MorphologicalOperation supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        switch (depthName)
        {
            case DepthCv8U:
                imageDepth = MorphologicalOperationImageDepth.Cv8U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv16U:
                imageDepth = MorphologicalOperationImageDepth.Cv16U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv32F:
                imageDepth = MorphologicalOperationImageDepth.Cv32F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: MorphologicalOperation supports CV_8U, CV_16U, and CV_32F depths, but received '{depthName}'.";
                return false;
        }
    }

    public static bool TryParseStrictInt(object? raw, int defaultValue, out int value)
    {
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = default;
                return false;
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                value = (int)u32;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                value = (int)u64;
                return true;
            case double d when TryConvertExactIntegralDouble(d, out var di):
                value = di;
                return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi):
                value = fi;
                return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string str when !string.IsNullOrWhiteSpace(str) && TryParseStrictIntegralString(str, out var si):
                value = si;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi))
                {
                    value = jdi;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    /// <summary>
    /// 构建与 OpenCV Cv2.GetStructuringElement 严格一致的二维二值结构元素（元素值为 0 或 1）。
    /// </summary>
    public static byte[,] BuildStructuringElement(
        MorphologicalOperationKernelShape shape,
        int kernelWidth,
        int kernelHeight,
        int anchorX = DefaultAnchor,
        int anchorY = DefaultAnchor)
    {
        if (!TryResolveAnchor(
                anchorX,
                anchorY,
                kernelWidth,
                kernelHeight,
                out var effectiveAnchorX,
                out var effectiveAnchorY,
                out var error))
        {
            throw new ArgumentOutOfRangeException(nameof(anchorX), error);
        }

        var effectiveShape = (kernelWidth == 1 && kernelHeight == 1)
            ? MorphologicalOperationKernelShape.Rect
            : shape;

        var element = new byte[kernelHeight, kernelWidth];

        switch (effectiveShape)
        {
            case MorphologicalOperationKernelShape.Rect:
                for (var r = 0; r < kernelHeight; r++)
                {
                    for (var c = 0; c < kernelWidth; c++)
                    {
                        element[r, c] = 1;
                    }
                }

                return element;

            case MorphologicalOperationKernelShape.Cross:
                for (var r = 0; r < kernelHeight; r++)
                {
                    for (var c = 0; c < kernelWidth; c++)
                    {
                        if (r == effectiveAnchorY || c == effectiveAnchorX)
                        {
                            element[r, c] = 1;
                        }
                    }
                }

                return element;

            case MorphologicalOperationKernelShape.Ellipse:
                var radiusY = kernelHeight / 2;
                var radiusX = kernelWidth / 2;
                var invR2 = radiusY != 0 ? 1.0 / ((double)radiusY * radiusY) : 0.0;

                for (var r = 0; r < kernelHeight; r++)
                {
                    var dy = r - radiusY;
                    if (Math.Abs(dy) <= radiusY)
                    {
                        var dx = (int)Math.Round(
                            radiusX * Math.Sqrt((((double)radiusY * radiusY) - ((double)dy * dy)) * invR2),
                            MidpointRounding.ToEven);
                        var j1 = Math.Max(radiusX - dx, 0);
                        var j2 = Math.Min(radiusX + dx + 1, kernelWidth);
                        for (var c = j1; c < j2; c++)
                        {
                            element[r, c] = 1;
                        }
                    }
                }

                return element;

            default:
                throw new ArgumentOutOfRangeException(nameof(shape), $"Unsupported kernel shape '{shape}'.");
        }
    }

    public static bool TryApplyByte(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        out byte[] output,
        out string error)
    {
        output = [];
        if (!TryValidateBufferAndParameters(src.Length, width, height, channels, in parameters, out var offsets, out error))
        {
            return false;
        }

        var sourceArray = src.ToArray();
        output = ExecuteByteMorphology(sourceArray, width, height, channels, in parameters, offsets);
        return true;
    }

    public static bool TryApplyUInt16(
        ReadOnlySpan<ushort> src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        out ushort[] output,
        out string error)
    {
        output = [];
        if (!TryValidateBufferAndParameters(src.Length, width, height, channels, in parameters, out var offsets, out error))
        {
            return false;
        }

        var sourceArray = src.ToArray();
        output = ExecuteUInt16Morphology(sourceArray, width, height, channels, in parameters, offsets);
        return true;
    }

    public static bool TryApplyFloat32(
        ReadOnlySpan<float> src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        out float[] output,
        out string error)
    {
        output = [];
        if (!TryValidateBufferAndParameters(src.Length, width, height, channels, in parameters, out var offsets, out error))
        {
            return false;
        }

        for (var i = 0; i < src.Length; i++)
        {
            if (!float.IsFinite(src[i]))
            {
                error = $"{FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity at element index {i}.";
                return false;
            }
        }

        var sourceArray = src.ToArray();
        var candidate = ExecuteFloat32Morphology(sourceArray, width, height, channels, in parameters, offsets);

        for (var i = 0; i < candidate.Length; i++)
        {
            if (!float.IsFinite(candidate[i]))
            {
                error = $"{FailureCodeNonFiniteOutput}: Morphological operation '{parameters.CanonicalOperation}' produced non-finite CV_32F output at element index {i}.";
                return false;
            }
        }

        output = candidate;
        return true;
    }

    private static bool TryValidateBufferAndParameters(
        int bufferLength,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        out MorphologicalOperationKernelOffset[] offsets,
        out string error)
    {
        offsets = [];
        if (width <= 0 || height <= 0)
        {
            error = "Image width and height must be positive.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            error = $"{FailureCodeChannelsUnsupported}: MorphologicalOperation supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        var expectedLength = (long)width * height * channels;
        if (expectedLength > int.MaxValue || bufferLength != (int)expectedLength)
        {
            error = $"Image buffer length ({bufferLength}) does not match width * height * channels ({width} * {height} * {channels}).";
            return false;
        }

        if (!Enum.IsDefined(parameters.Operation) || !Enum.IsDefined(parameters.KernelShape))
        {
            error = "Operation or KernelShape enum value is undefined.";
            return false;
        }

        if (parameters.KernelWidth < MinKernelDimension || parameters.KernelWidth > MaxKernelDimension ||
            parameters.KernelHeight < MinKernelDimension || parameters.KernelHeight > MaxKernelDimension)
        {
            error = $"Kernel dimensions ({parameters.KernelWidth}x{parameters.KernelHeight}) must be within [{MinKernelDimension}, {MaxKernelDimension}].";
            return false;
        }

        if (parameters.Iterations < MinIterations || parameters.Iterations > MaxIterations)
        {
            error = $"Iterations ({parameters.Iterations}) must be within [{MinIterations}, {MaxIterations}].";
            return false;
        }

        if (!TryResolveAnchor(
                parameters.AnchorX,
                parameters.AnchorY,
                parameters.KernelWidth,
                parameters.KernelHeight,
                out var expectedEffectiveX,
                out var expectedEffectiveY,
                out error))
        {
            return false;
        }

        if (parameters.EffectiveAnchorX != expectedEffectiveX ||
            parameters.EffectiveAnchorY != expectedEffectiveY)
        {
            error = $"EffectiveAnchor ({parameters.EffectiveAnchorX}, {parameters.EffectiveAnchorY}) is inconsistent with resolved anchor ({expectedEffectiveX}, {expectedEffectiveY}).";
            return false;
        }

        var kernel = BuildStructuringElement(
            parameters.KernelShape,
            parameters.KernelWidth,
            parameters.KernelHeight,
            parameters.AnchorX,
            parameters.AnchorY);

        var offsetList = new List<MorphologicalOperationKernelOffset>(parameters.KernelWidth * parameters.KernelHeight);
        for (var r = 0; r < parameters.KernelHeight; r++)
        {
            for (var c = 0; c < parameters.KernelWidth; c++)
            {
                if (kernel[r, c] != 0)
                {
                    offsetList.Add(new MorphologicalOperationKernelOffset(
                        c - expectedEffectiveX,
                        r - expectedEffectiveY));
                }
            }
        }

        offsets = offsetList.ToArray();
        error = string.Empty;
        return true;
    }

    private static MorphologicalOperationKernelOffset[] ReflectOffsets(MorphologicalOperationKernelOffset[] offsets)
    {
        var reflected = new MorphologicalOperationKernelOffset[offsets.Length];
        for (var i = 0; i < offsets.Length; i++)
        {
            reflected[i] = new MorphologicalOperationKernelOffset(-offsets[i].Dx, -offsets[i].Dy);
        }

        return reflected;
    }

    private static (int PadLeft, int PadRight, int PadTop, int PadBottom) ComputeClosePadding(
        in MorphologicalOperationParameters parameters)
    {
        int padLeft = (parameters.KernelWidth - 1 - parameters.EffectiveAnchorX) * parameters.Iterations;
        int padRight = parameters.EffectiveAnchorX * parameters.Iterations;
        int padTop = (parameters.KernelHeight - 1 - parameters.EffectiveAnchorY) * parameters.Iterations;
        int padBottom = parameters.EffectiveAnchorY * parameters.Iterations;
        return (padLeft, padRight, padTop, padBottom);
    }

    private static T[] PadBuffer<T>(
        T[] src,
        int width,
        int height,
        int channels,
        int padLeft,
        int padRight,
        int padTop,
        int padBottom,
        T fillValue,
        out int paddedWidth,
        out int paddedHeight)
    {
        paddedWidth = width + padLeft + padRight;
        paddedHeight = height + padTop + padBottom;
        var dst = new T[paddedWidth * paddedHeight * channels];
        if (!EqualityComparer<T>.Default.Equals(fillValue, default!))
        {
            Array.Fill(dst, fillValue);
        }

        int srcStride = width * channels;
        int dstStride = paddedWidth * channels;
        int leftOffset = padLeft * channels;
        for (var y = 0; y < height; y++)
        {
            Array.Copy(src, y * srcStride, dst, ((y + padTop) * dstStride) + leftOffset, srcStride);
        }

        return dst;
    }

    private static T[] CropBuffer<T>(
        T[] padded,
        int paddedWidth,
        int width,
        int height,
        int channels,
        int padLeft,
        int padTop)
    {
        var dst = new T[width * height * channels];
        int srcStride = paddedWidth * channels;
        int dstStride = width * channels;
        int leftOffset = padLeft * channels;
        for (var y = 0; y < height; y++)
        {
            Array.Copy(padded, ((y + padTop) * srcStride) + leftOffset, dst, y * dstStride, dstStride);
        }

        return dst;
    }

    private static byte[] ExecuteByteMorphology(
        byte[] src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        MorphologicalOperationKernelOffset[] offsets)
    {
        var operation = parameters.Operation;
        var iterations = parameters.Iterations;
        switch (operation)
        {
            case MorphologicalOperationKind.Erode:
                return IterateByteFilter(src, width, height, channels, iterations, offsets, isDilate: false);

            case MorphologicalOperationKind.Dilate:
                return IterateByteFilter(src, width, height, channels, iterations, offsets, isDilate: true);

            case MorphologicalOperationKind.Open:
            {
                var eroded = IterateByteFilter(src, width, height, channels, iterations, offsets, isDilate: false);
                return IterateByteFilter(eroded, width, height, channels, iterations, ReflectOffsets(offsets), isDilate: true);
            }

            case MorphologicalOperationKind.Close:
                return ExecutePaddedByteClose(src, width, height, channels, in parameters, offsets);

            case MorphologicalOperationKind.Gradient:
            {
                var dilated = IterateByteFilter(src, width, height, channels, iterations, offsets, isDilate: true);
                var eroded = IterateByteFilter(src, width, height, channels, iterations, offsets, isDilate: false);
                return SubtractSaturatedByte(dilated, eroded);
            }

            case MorphologicalOperationKind.TopHat:
            {
                var eroded = IterateByteFilter(src, width, height, channels, iterations, offsets, isDilate: false);
                var opened = IterateByteFilter(eroded, width, height, channels, iterations, ReflectOffsets(offsets), isDilate: true);
                return SubtractSaturatedByte(src, opened);
            }

            case MorphologicalOperationKind.BlackHat:
            {
                var closed = ExecutePaddedByteClose(src, width, height, channels, in parameters, offsets);
                return SubtractSaturatedByte(closed, src);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private static byte[] ExecutePaddedByteClose(
        byte[] src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        MorphologicalOperationKernelOffset[] offsets)
    {
        var (padLeft, padRight, padTop, padBottom) = ComputeClosePadding(in parameters);
        var reflected = ReflectOffsets(offsets);
        if (padLeft == 0 && padRight == 0 && padTop == 0 && padBottom == 0)
        {
            var d = IterateByteFilter(src, width, height, channels, parameters.Iterations, offsets, isDilate: true, borderValOverride: byte.MinValue);
            return IterateByteFilter(d, width, height, channels, parameters.Iterations, reflected, isDilate: false, borderValOverride: byte.MinValue);
        }

        var padded = PadBuffer(src, width, height, channels, padLeft, padRight, padTop, padBottom, byte.MinValue, out var pw, out var ph);
        var dilated = IterateByteFilter(padded, pw, ph, channels, parameters.Iterations, offsets, isDilate: true, borderValOverride: byte.MinValue);
        var eroded = IterateByteFilter(dilated, pw, ph, channels, parameters.Iterations, reflected, isDilate: false, borderValOverride: byte.MinValue);
        return CropBuffer(eroded, pw, width, height, channels, padLeft, padTop);
    }

    private static ushort[] ExecuteUInt16Morphology(
        ushort[] src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        MorphologicalOperationKernelOffset[] offsets)
    {
        var operation = parameters.Operation;
        var iterations = parameters.Iterations;
        switch (operation)
        {
            case MorphologicalOperationKind.Erode:
                return IterateUInt16Filter(src, width, height, channels, iterations, offsets, isDilate: false);

            case MorphologicalOperationKind.Dilate:
                return IterateUInt16Filter(src, width, height, channels, iterations, offsets, isDilate: true);

            case MorphologicalOperationKind.Open:
            {
                var eroded = IterateUInt16Filter(src, width, height, channels, iterations, offsets, isDilate: false);
                return IterateUInt16Filter(eroded, width, height, channels, iterations, ReflectOffsets(offsets), isDilate: true);
            }

            case MorphologicalOperationKind.Close:
                return ExecutePaddedUInt16Close(src, width, height, channels, in parameters, offsets);

            case MorphologicalOperationKind.Gradient:
            {
                var dilated = IterateUInt16Filter(src, width, height, channels, iterations, offsets, isDilate: true);
                var eroded = IterateUInt16Filter(src, width, height, channels, iterations, offsets, isDilate: false);
                return SubtractSaturatedUInt16(dilated, eroded);
            }

            case MorphologicalOperationKind.TopHat:
            {
                var eroded = IterateUInt16Filter(src, width, height, channels, iterations, offsets, isDilate: false);
                var opened = IterateUInt16Filter(eroded, width, height, channels, iterations, ReflectOffsets(offsets), isDilate: true);
                return SubtractSaturatedUInt16(src, opened);
            }

            case MorphologicalOperationKind.BlackHat:
            {
                var closed = ExecutePaddedUInt16Close(src, width, height, channels, in parameters, offsets);
                return SubtractSaturatedUInt16(closed, src);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private static ushort[] ExecutePaddedUInt16Close(
        ushort[] src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        MorphologicalOperationKernelOffset[] offsets)
    {
        var (padLeft, padRight, padTop, padBottom) = ComputeClosePadding(in parameters);
        var reflected = ReflectOffsets(offsets);
        if (padLeft == 0 && padRight == 0 && padTop == 0 && padBottom == 0)
        {
            var d = IterateUInt16Filter(src, width, height, channels, parameters.Iterations, offsets, isDilate: true, borderValOverride: ushort.MinValue);
            return IterateUInt16Filter(d, width, height, channels, parameters.Iterations, reflected, isDilate: false, borderValOverride: ushort.MinValue);
        }

        var padded = PadBuffer(src, width, height, channels, padLeft, padRight, padTop, padBottom, ushort.MinValue, out var pw, out var ph);
        var dilated = IterateUInt16Filter(padded, pw, ph, channels, parameters.Iterations, offsets, isDilate: true, borderValOverride: ushort.MinValue);
        var eroded = IterateUInt16Filter(dilated, pw, ph, channels, parameters.Iterations, reflected, isDilate: false, borderValOverride: ushort.MinValue);
        return CropBuffer(eroded, pw, width, height, channels, padLeft, padTop);
    }

    private static float[] ExecuteFloat32Morphology(
        float[] src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        MorphologicalOperationKernelOffset[] offsets)
    {
        var operation = parameters.Operation;
        var iterations = parameters.Iterations;
        switch (operation)
        {
            case MorphologicalOperationKind.Erode:
                return IterateFloat32Filter(src, width, height, channels, iterations, offsets, isDilate: false);

            case MorphologicalOperationKind.Dilate:
                return IterateFloat32Filter(src, width, height, channels, iterations, offsets, isDilate: true);

            case MorphologicalOperationKind.Open:
            {
                var eroded = IterateFloat32Filter(src, width, height, channels, iterations, offsets, isDilate: false);
                return IterateFloat32Filter(eroded, width, height, channels, iterations, ReflectOffsets(offsets), isDilate: true);
            }

            case MorphologicalOperationKind.Close:
                return ExecutePaddedFloat32Close(src, width, height, channels, in parameters, offsets);

            case MorphologicalOperationKind.Gradient:
            {
                var dilated = IterateFloat32Filter(src, width, height, channels, iterations, offsets, isDilate: true);
                var eroded = IterateFloat32Filter(src, width, height, channels, iterations, offsets, isDilate: false);
                return SubtractFloat32(dilated, eroded);
            }

            case MorphologicalOperationKind.TopHat:
            {
                var eroded = IterateFloat32Filter(src, width, height, channels, iterations, offsets, isDilate: false);
                var opened = IterateFloat32Filter(eroded, width, height, channels, iterations, ReflectOffsets(offsets), isDilate: true);
                return SubtractFloat32(src, opened);
            }

            case MorphologicalOperationKind.BlackHat:
            {
                var closed = ExecutePaddedFloat32Close(src, width, height, channels, in parameters, offsets);
                return SubtractFloat32(closed, src);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private static float[] ExecutePaddedFloat32Close(
        float[] src,
        int width,
        int height,
        int channels,
        in MorphologicalOperationParameters parameters,
        MorphologicalOperationKernelOffset[] offsets)
    {
        var (padLeft, padRight, padTop, padBottom) = ComputeClosePadding(in parameters);
        var reflected = ReflectOffsets(offsets);
        if (padLeft == 0 && padRight == 0 && padTop == 0 && padBottom == 0)
        {
            var d = IterateFloat32Filter(src, width, height, channels, parameters.Iterations, offsets, isDilate: true, borderValOverride: float.MinValue);
            return IterateFloat32Filter(d, width, height, channels, parameters.Iterations, reflected, isDilate: false, borderValOverride: float.MinValue);
        }

        var padded = PadBuffer(src, width, height, channels, padLeft, padRight, padTop, padBottom, float.MinValue, out var pw, out var ph);
        var dilated = IterateFloat32Filter(padded, pw, ph, channels, parameters.Iterations, offsets, isDilate: true, borderValOverride: float.MinValue);
        var eroded = IterateFloat32Filter(dilated, pw, ph, channels, parameters.Iterations, reflected, isDilate: false, borderValOverride: float.MinValue);
        return CropBuffer(eroded, pw, width, height, channels, padLeft, padTop);
    }

    private static byte[] IterateByteFilter(
        byte[] initial,
        int width,
        int height,
        int channels,
        int iterations,
        MorphologicalOperationKernelOffset[] offsets,
        bool isDilate,
        byte? borderValOverride = null)
    {
        var current = initial;
        for (var iter = 0; iter < iterations; iter++)
        {
            var next = new byte[current.Length];
            var initAcc = isDilate ? byte.MinValue : byte.MaxValue;
            var borderVal = borderValOverride ?? initAcc;
            var stride = width * channels;

            for (var y = 0; y < height; y++)
            {
                var dstRowOffset = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var dstPixelOffset = dstRowOffset + (x * channels);
                    for (var ch = 0; ch < channels; ch++)
                    {
                        var acc = initAcc;
                        for (var k = 0; k < offsets.Length; k++)
                        {
                            var sy = y + offsets[k].Dy;
                            var sx = x + offsets[k].Dx;
                            var sample = (sy >= 0 && sy < height && sx >= 0 && sx < width)
                                ? current[(sy * stride) + (sx * channels) + ch]
                                : borderVal;
                            if (isDilate)
                            {
                                if (sample > acc) acc = sample;
                            }
                            else
                            {
                                if (sample < acc) acc = sample;
                            }
                        }

                        next[dstPixelOffset + ch] = acc;
                    }
                }
            }

            current = next;
        }

        return current;
    }

    private static ushort[] IterateUInt16Filter(
        ushort[] initial,
        int width,
        int height,
        int channels,
        int iterations,
        MorphologicalOperationKernelOffset[] offsets,
        bool isDilate,
        ushort? borderValOverride = null)
    {
        var current = initial;
        for (var iter = 0; iter < iterations; iter++)
        {
            var next = new ushort[current.Length];
            var initAcc = isDilate ? ushort.MinValue : ushort.MaxValue;
            var borderVal = borderValOverride ?? initAcc;
            var stride = width * channels;

            for (var y = 0; y < height; y++)
            {
                var dstRowOffset = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var dstPixelOffset = dstRowOffset + (x * channels);
                    for (var ch = 0; ch < channels; ch++)
                    {
                        var acc = initAcc;
                        for (var k = 0; k < offsets.Length; k++)
                        {
                            var sy = y + offsets[k].Dy;
                            var sx = x + offsets[k].Dx;
                            var sample = (sy >= 0 && sy < height && sx >= 0 && sx < width)
                                ? current[(sy * stride) + (sx * channels) + ch]
                                : borderVal;
                            if (isDilate)
                            {
                                if (sample > acc) acc = sample;
                            }
                            else
                            {
                                if (sample < acc) acc = sample;
                            }
                        }

                        next[dstPixelOffset + ch] = acc;
                    }
                }
            }

            current = next;
        }

        return current;
    }

    private static float[] IterateFloat32Filter(
        float[] initial,
        int width,
        int height,
        int channels,
        int iterations,
        MorphologicalOperationKernelOffset[] offsets,
        bool isDilate,
        float? borderValOverride = null)
    {
        var current = initial;
        for (var iter = 0; iter < iterations; iter++)
        {
            var next = new float[current.Length];
            var initAcc = isDilate ? float.MinValue : float.MaxValue;
            var borderVal = borderValOverride ?? initAcc;
            var stride = width * channels;

            for (var y = 0; y < height; y++)
            {
                var dstRowOffset = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var dstPixelOffset = dstRowOffset + (x * channels);
                    for (var ch = 0; ch < channels; ch++)
                    {
                        var acc = initAcc;
                        for (var k = 0; k < offsets.Length; k++)
                        {
                            var sy = y + offsets[k].Dy;
                            var sx = x + offsets[k].Dx;
                            var sample = (sy >= 0 && sy < height && sx >= 0 && sx < width)
                                ? current[(sy * stride) + (sx * channels) + ch]
                                : borderVal;
                            if (isDilate)
                            {
                                if (sample > acc) acc = sample;
                            }
                            else
                            {
                                if (sample < acc) acc = sample;
                            }
                        }

                        next[dstPixelOffset + ch] = acc;
                    }
                }
            }

            current = next;
        }

        return current;
    }

    private static byte[] SubtractSaturatedByte(byte[] minuend, byte[] subtrahend)
    {
        var dst = new byte[minuend.Length];
        for (var i = 0; i < dst.Length; i++)
        {
            var diff = minuend[i] - subtrahend[i];
            dst[i] = diff <= 0 ? (byte)0 : (byte)diff;
        }

        return dst;
    }

    private static ushort[] SubtractSaturatedUInt16(ushort[] minuend, ushort[] subtrahend)
    {
        var dst = new ushort[minuend.Length];
        for (var i = 0; i < dst.Length; i++)
        {
            var diff = minuend[i] - subtrahend[i];
            dst[i] = diff <= 0 ? (ushort)0 : (ushort)diff;
        }

        return dst;
    }

    private static float[] SubtractFloat32(float[] minuend, float[] subtrahend)
    {
        var dst = new float[minuend.Length];
        for (var i = 0; i < dst.Length; i++)
        {
            dst[i] = minuend[i] - subtrahend[i];
        }

        return dst;
    }

    private static bool TryBuildCaseInsensitiveParameterMap(
        Operator @operator,
        out Dictionary<string, object?> paramMap,
        out string error)
    {
        var parameters = @operator.Parameters;
        if (parameters is null || parameters.Count == 0)
        {
            paramMap = new Dictionary<string, object?>(0, StringComparer.OrdinalIgnoreCase);
            error = string.Empty;
            return true;
        }

        paramMap = new Dictionary<string, object?>(parameters.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var param in parameters)
        {
            if (param is null || string.IsNullOrWhiteSpace(param.Name))
            {
                error = "Operator contains a null or unnamed parameter entry.";
                return false;
            }

            var trimmedName = param.Name.Trim();
            if (!paramMap.TryAdd(trimmedName, param.Value))
            {
                error = $"Operator contains duplicate parameter '{trimmedName}'.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryResolveOperationParam(
        Dictionary<string, object?> paramMap,
        out MorphologicalOperationKind operation,
        out string canonicalOperation,
        out string error)
    {
        if (!paramMap.TryGetValue("Operation", out var raw) || IsNullPayload(raw))
        {
            operation = MorphologicalOperationKind.Close;
            canonicalOperation = DefaultOperation;
            error = string.Empty;
            return true;
        }

        if (!TryNormalizeOperation(raw, out operation, out canonicalOperation))
        {
            error = "Unsupported morphology operation. Supported values are Erode, Dilate, Open, Close, Gradient, TopHat, and BlackHat.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryResolveKernelShapeParam(
        Dictionary<string, object?> paramMap,
        out MorphologicalOperationKernelShape kernelShape,
        out string canonicalKernelShape,
        out string error)
    {
        if (!paramMap.TryGetValue("KernelShape", out var raw) || IsNullPayload(raw))
        {
            kernelShape = MorphologicalOperationKernelShape.Rect;
            canonicalKernelShape = DefaultKernelShape;
            error = string.Empty;
            return true;
        }

        if (!TryNormalizeKernelShape(raw, out kernelShape, out canonicalKernelShape))
        {
            error = "Unsupported kernel shape. Supported values are Rect, Cross, and Ellipse.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictIntFromMap(
        Dictionary<string, object?> paramMap,
        string paramName,
        int defaultValue,
        out int value)
    {
        if (!paramMap.TryGetValue(paramName, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, defaultValue, out value);
    }

    private static bool TryExtractStringPayload(object? raw, out string value)
    {
        switch (raw)
        {
            case string str:
                value = str;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when je.GetString() is { } js:
                value = js;
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return true;
        }

        if (pipeIdx == 0 || trimmed.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var label = trimmed[(pipeIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(label))
        {
            return false;
        }

        var candidate = trimmed[..pipeIdx].Trim();
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (double.TryParse(trimmed, StrictFloatStyles, CultureInfo.InvariantCulture, out var asDouble) &&
            TryConvertExactIntegralDouble(asDouble, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class MorphologicalOperationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [MorphologicalOperationCore.DepthCv8U, MorphologicalOperationCore.DepthCv16U, MorphologicalOperationCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    private static readonly int[] AllowedChannels = [1, 3, 4];

    private static readonly string[] FallbackPorts = ["Image"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : FallbackPorts;
        var variants = BuildExactVariants();

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            AllowedChannels,
            AllowedDepths,
            "Exact per-channel native morphological filtering support is declared for CV_8U, CV_16U, and CV_32F across 1, 3, and 4 channels.",
            "None; per-channel neighborhood extrema filtering runs directly in the native input bit depth without implicit depth rescaling.",
            "Preserve admitted input depth and channel count.",
            "Unsigned integer depths retain native intensity scale with saturating difference arithmetic; CV_32F retains IEEE-754 single-precision values with pre- and post-execution finite checks.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            MorphologicalOperationCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static IReadOnlyList<ImageContractVariant> BuildExactVariants()
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in AllowedChannels)
            {
                var isFloat32 = depth == MorphologicalOperationCore.DepthCv32F;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "OpenCV MorphologyEx natively executes per-channel morphological operations while preserving bit depth and channel layout.",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "None",
                    "Preserve admitted input depth and channel count.",
                    isFloat32
                        ? "Preserve IEEE-754 single-precision floating-point values; pre-check rejects NaN/Infinity inputs and post-check rejects overflowed compound outputs."
                        : "Preserve native unsigned integer intensity domain with saturating difference arithmetic on Gradient, TopHat, and BlackHat.",
                    isFloat32
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloat32
                        ? MorphologicalOperationCore.FailureCodeNonFiniteInput
                        : MorphologicalOperationCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejectedVariant(
                depth,
                2,
                "2-channel image layouts are not supported; MorphologicalOperation requires 1, 3, or 4 channels.",
                MorphologicalOperationCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                var isUnsupportedTwoChannel = channels == 2;
                variants.Add(CreateRejectedVariant(
                    depth,
                    channels,
                    isUnsupportedTwoChannel
                        ? "2-channel image layouts are not supported; MorphologicalOperation requires 1, 3, or 4 channels."
                        : "Signed integer (CV_8S/CV_16S/CV_32S) and 64-bit floating-point (CV_64F) depths are not supported by OpenCV MorphologyEx.",
                    isUnsupportedTwoChannel
                        ? MorphologicalOperationCore.FailureCodeChannelsUnsupported
                        : MorphologicalOperationCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static ImageContractVariant CreateRejectedVariant(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before morphological execution.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
