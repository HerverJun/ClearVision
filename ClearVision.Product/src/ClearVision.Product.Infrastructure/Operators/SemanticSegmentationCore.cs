using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum SegmentationChannelOrder
{
    RGB = 0,
    BGR = 1
}

internal readonly record struct SegmentationRgbColor(byte B, byte G, byte R);

internal readonly record struct SegmentationClassStat(
    int ClassId,
    string ClassName,
    long PixelCount,
    double AreaRatio);

internal sealed record SemanticSegmentationParameters(
    string ModelPath,
    string ModelId,
    string ModelCatalogPath,
    string RawInputSize,
    int NumClasses,
    string RawClassNames,
    int MaxClassMasks,
    string ExecutionProvider,
    bool ScaleToUnitRange,
    SegmentationChannelOrder ChannelOrder,
    float[] Mean,
    float[] Std);

internal sealed record DecodedSegmentationResult(
    int Width,
    int Height,
    int[] ClassIds,
    SegmentationClassStat[] PresentClasses,
    int[] SelectedMaskClassIds,
    int OmittedClassMaskCount);

/// <summary>
/// 语义分割纯托管核心逻辑（零 OpenCvSharp / 零 Microsoft.ML.OnnxRuntime 原生依赖）：
/// 负责文化无关严格参数解析、输入端口归一化、张量 ArgMax 解码、面积占比汇总及确定性调色板生成。
/// </summary>
internal static class SemanticSegmentationCore
{
    internal const string ImagePortName = "Image";

    internal const string DefaultInputSize = "512,512";
    internal const int DefaultNumClasses = 21;
    internal const int MinNumClasses = 2;
    internal const int MaxNumClasses = 4096;
    internal const int DefaultMaxClassMasks = 32;
    internal const int MinMaxClassMasks = 0;
    internal const int MaxMaxClassMasks = 4096;
    internal const string DefaultExecutionProvider = "cpu";
    internal const bool DefaultScaleToUnitRange = true;
    internal const string DefaultChannelOrder = "RGB";
    internal const string DefaultMean = "0,0,0";
    internal const string DefaultStd = "1,1,1";

    internal const int MaxInputDimension = 32768;
    internal const int MaxOverlayDimension = 32767;

    private static readonly char[] SizeSeparators = [',', 'x', 'X', '×'];

    /// <summary>
    /// 仅对声明的输入端口（Image）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, ImagePortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{ImagePortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, ImagePortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[ImagePortName] = matchedValue!;
        }

        return true;
    }

    internal static bool ValidateInputDimensions(int width, int height, out string error)
    {
        if (width <= 0 || height <= 0)
        {
            return Fail("Input image dimensions must be positive.", out error);
        }

        if (width > MaxInputDimension || height > MaxInputDimension)
        {
            return Fail($"Input image dimensions ({width}x{height}) exceed maximum supported limit ({MaxInputDimension}px).", out error);
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryParseParameters(
        Operator @operator,
        out SemanticSegmentationParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default!;

        if (!TryReadStrictStringParam(@operator, "ModelPath", string.Empty, out var modelPath))
        {
            return Fail("ModelPath must be a valid string.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ModelId", string.Empty, out var modelId))
        {
            return Fail("ModelId must be a valid string.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ModelCatalogPath", string.Empty, out var modelCatalogPath))
        {
            return Fail("ModelCatalogPath must be a valid string.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "InputSize", DefaultInputSize, out var rawInputSize))
        {
            return Fail("InputSize must be a valid string.", out error);
        }

        if (!TryParseSize(rawInputSize, out _, out _))
        {
            return Fail("InputSize must be in 'width,height', 'widthxheight', or single positive integer format.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "NumClasses", DefaultNumClasses, out var numClasses) ||
            numClasses < MinNumClasses || numClasses > MaxNumClasses)
        {
            return Fail($"NumClasses must be an integer between {MinNumClasses} and {MaxNumClasses}.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ClassNames", string.Empty, out var rawClassNames))
        {
            return Fail("ClassNames must be a valid string.", out error);
        }

        if (!TryParseClassNames(rawClassNames, numClasses, out _, out var classNamesError))
        {
            return Fail(classNamesError, out error);
        }

        if (!TryReadStrictIntParam(@operator, "MaxClassMasks", DefaultMaxClassMasks, out var maxClassMasks) ||
            maxClassMasks < MinMaxClassMasks || maxClassMasks > MaxMaxClassMasks)
        {
            return Fail($"MaxClassMasks must be an integer between {MinMaxClassMasks} and {MaxMaxClassMasks}.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ExecutionProvider", DefaultExecutionProvider, out var rawProvider) ||
            !TryNormalizeExecutionProvider(rawProvider, out var executionProvider))
        {
            return Fail("ExecutionProvider must be 'cpu' or 'cuda'.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "ScaleToUnitRange", DefaultScaleToUnitRange, out var scaleToUnitRange))
        {
            return Fail("ScaleToUnitRange must be a valid boolean.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ChannelOrder", DefaultChannelOrder, out var rawChannelOrder) ||
            !TryParseChannelOrder(rawChannelOrder, out var channelOrder))
        {
            return Fail("ChannelOrder must be RGB or BGR.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "Mean", DefaultMean, out var rawMean) ||
            !TryParseFloatTriplet(rawMean, out var mean))
        {
            return Fail("Mean must contain 3 finite numeric values.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "Std", DefaultStd, out var rawStd) ||
            !TryParseFloatTriplet(rawStd, out var std) ||
            std.Any(x => x <= 0f))
        {
            return Fail("Std must contain 3 finite numeric values strictly greater than 0.", out error);
        }

        parameters = new SemanticSegmentationParameters(
            modelPath,
            modelId,
            modelCatalogPath,
            rawInputSize,
            numClasses,
            rawClassNames,
            maxClassMasks,
            executionProvider,
            scaleToUnitRange,
            channelOrder,
            mean,
            std);
        error = string.Empty;
        return true;
    }

    internal static bool ShouldUseCatalogInputSize(string rawInputSize, int[]? catalogInputSize)
    {
        return catalogInputSize?.Length == 2 &&
               string.Equals(rawInputSize.Trim(), DefaultInputSize, StringComparison.OrdinalIgnoreCase);
    }

    internal static int ResolveEffectiveNumClasses(int configuredNumClasses, int? catalogNumClasses)
    {
        if (configuredNumClasses == DefaultNumClasses && catalogNumClasses is > 0)
        {
            return Math.Clamp(catalogNumClasses.Value, MinNumClasses, MaxNumClasses);
        }

        return configuredNumClasses;
    }

    internal static bool TryNormalizeExecutionProvider(string? raw, out string provider)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            provider = string.Empty;
            return false;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        if (normalized is "cpu" or "cuda")
        {
            provider = normalized;
            return true;
        }

        provider = string.Empty;
        return false;
    }

    internal static bool TryParseChannelOrder(string? raw, out SegmentationChannelOrder order)
    {
        order = SegmentationChannelOrder.RGB;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().ToUpperInvariant())
        {
            case "RGB":
                order = SegmentationChannelOrder.RGB;
                return true;
            case "BGR":
                order = SegmentationChannelOrder.BGR;
                return true;
            default:
                return false;
        }
    }

    internal static bool TryParseSize(string? raw, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var single))
        {
            if (single > 0 && single <= MaxInputDimension)
            {
                width = single;
                height = single;
                return true;
            }

            return false;
        }

        var parts = trimmed.Split(SizeSeparators, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out width) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out height))
        {
            width = 0;
            height = 0;
            return false;
        }

        if (width <= 0 || height <= 0 || width > MaxInputDimension || height > MaxInputDimension)
        {
            width = 0;
            height = 0;
            return false;
        }

        return true;
    }

    internal static bool TryParseFloatTriplet(string? raw, out float[] values)
    {
        values = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
        {
            return false;
        }

        var parsed = new float[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 ||
                !float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]) ||
                !float.IsFinite(parsed[i]))
            {
                return false;
            }

            if (parsed[i] == 0f)
            {
                parsed[i] = 0f;
            }
        }

        values = parsed;
        return true;
    }

    internal static bool TryParseClassNames(
        string? raw,
        int numClasses,
        out string[] classNames,
        out string error)
    {
        classNames = [];
        error = string.Empty;

        if (numClasses <= 0)
        {
            return Fail("NumClasses must be positive.", out error);
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            classNames = Enumerable.Range(0, numClasses).Select(i => $"class_{i}").ToArray();
            return true;
        }

        string[]? names;
        try
        {
            names = raw.TrimStart().StartsWith("[", StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<string[]>(raw)
                : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (JsonException ex)
        {
            return Fail($"ClassNames must be a JSON array or comma-separated list: {ex.Message}", out error);
        }

        if (names == null || names.Length == 0)
        {
            classNames = Enumerable.Range(0, numClasses).Select(i => $"class_{i}").ToArray();
            return true;
        }

        classNames = Enumerable.Range(0, numClasses)
            .Select(i => i < names.Length && !string.IsNullOrWhiteSpace(names[i]) ? names[i].Trim() : $"class_{i}")
            .ToArray();
        return true;
    }

    internal static string[] ParseClassNames(string? raw, int numClasses)
    {
        if (!TryParseClassNames(raw, numClasses, out var classNames, out var error))
        {
            throw new InvalidOperationException(error);
        }

        return classNames;
    }

    internal static bool TryDecodeArgMax(
        ReadOnlySpan<float> data,
        ReadOnlySpan<int> dims,
        int numClasses,
        IReadOnlyList<string> classNames,
        int maxClassMasks,
        out DecodedSegmentationResult result,
        out string error)
    {
        result = default!;
        error = string.Empty;

        if (numClasses <= 0)
        {
            return Fail("NumClasses must be positive.", out error);
        }

        if (classNames.Count < numClasses)
        {
            return Fail($"ClassNames length ({classNames.Count}) must be at least NumClasses ({numClasses}).", out error);
        }

        int outputHeight;
        int outputWidth;
        bool isSingleChannelClassMap = false;
        bool isChannelsFirst = false;

        if (dims.Length == 4)
        {
            if (dims[0] != 1)
            {
                return Fail($"Segmentation output batch size must be 1. Actual batch: {dims[0]}.", out error);
            }

            isChannelsFirst = dims[1] == numClasses;
            var isChannelsLast = dims[3] == numClasses;
            if (!isChannelsFirst && !isChannelsLast)
            {
                return Fail(
                    $"Unable to infer class dimension from output shape [{string.Join(", ", dims.ToArray())}] with NumClasses={numClasses}.",
                    out error);
            }

            outputHeight = isChannelsFirst ? dims[2] : dims[1];
            outputWidth = isChannelsFirst ? dims[3] : dims[2];
        }
        else if (dims.Length == 3)
        {
            if (dims[0] != 1)
            {
                return Fail($"Segmentation output batch size must be 1. Actual batch: {dims[0]}.", out error);
            }

            isSingleChannelClassMap = true;
            outputHeight = dims[1];
            outputWidth = dims[2];
        }
        else
        {
            return Fail($"Segmentation output must be 3D or 4D. Actual rank: {dims.Length}.", out error);
        }

        if (outputHeight <= 0 || outputWidth <= 0)
        {
            return Fail($"Segmentation output spatial dimensions must be positive. Actual: {outputWidth}x{outputHeight}.", out error);
        }

        var expectedLength = isSingleChannelClassMap
            ? (long)outputHeight * outputWidth
            : (long)numClasses * outputHeight * outputWidth;

        if (data.Length < expectedLength)
        {
            return Fail($"Segmentation output data length ({data.Length}) is smaller than expected ({expectedLength}).", out error);
        }

        var totalPixelsLong = (long)outputHeight * outputWidth;
        if (totalPixelsLong > int.MaxValue || expectedLength > int.MaxValue)
        {
            return Fail($"Segmentation output tensor size ({expectedLength}) exceeds supported buffer limits.", out error);
        }

        var totalPixels = (int)totalPixelsLong;
        var classIds = new int[totalPixels];
        var pixelCounts = new long[numClasses];

        if (isSingleChannelClassMap)
        {
            for (var i = 0; i < totalPixels; i++)
            {
                var rawVal = data[i];
                if (!float.IsFinite(rawVal))
                {
                    return Fail($"Segmentation output contains non-finite class value at pixel index {i}.", out error);
                }

                var classId = Math.Clamp((int)Math.Round(rawVal), 0, numClasses - 1);
                classIds[i] = classId;
                pixelCounts[classId]++;
            }
        }
        else if (isChannelsFirst)
        {
            var planeSize = (long)totalPixels;
            for (var i = 0; i < totalPixels; i++)
            {
                var bestClass = 0;
                var bestScore = float.NegativeInfinity;
                for (var c = 0; c < numClasses; c++)
                {
                    var score = data[(int)((c * planeSize) + i)];
                    if (!float.IsFinite(score))
                    {
                        return Fail($"Segmentation output logits contain NaN or Infinity at class {c}, pixel index {i}.", out error);
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestClass = c;
                    }
                }

                classIds[i] = bestClass;
                pixelCounts[bestClass]++;
            }
        }
        else
        {
            for (var i = 0; i < totalPixels; i++)
            {
                var offset = (long)i * numClasses;
                var bestClass = 0;
                var bestScore = float.NegativeInfinity;
                for (var c = 0; c < numClasses; c++)
                {
                    var score = data[(int)(offset + c)];
                    if (!float.IsFinite(score))
                    {
                        return Fail($"Segmentation output logits contain NaN or Infinity at pixel index {i}, class {c}.", out error);
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestClass = c;
                    }
                }

                classIds[i] = bestClass;
                pixelCounts[bestClass]++;
            }
        }

        var presentStats = new List<SegmentationClassStat>();
        for (var c = 0; c < numClasses; c++)
        {
            if (pixelCounts[c] > 0)
            {
                presentStats.Add(new SegmentationClassStat(
                    c,
                    classNames[c],
                    pixelCounts[c],
                    totalPixels > 0 ? (double)pixelCounts[c] / totalPixels : 0.0));
            }
        }

        var orderedForMasks = presentStats
            .OrderByDescending(static s => s.PixelCount)
            .ThenBy(static s => s.ClassId)
            .ToArray();

        var maskLimit = Math.Max(0, maxClassMasks);
        var emittedCount = Math.Min(maskLimit, orderedForMasks.Length);
        var selectedMaskClassIds = orderedForMasks
            .Take(emittedCount)
            .Select(static s => s.ClassId)
            .ToArray();

        result = new DecodedSegmentationResult(
            outputWidth,
            outputHeight,
            classIds,
            presentStats.ToArray(),
            selectedMaskClassIds,
            orderedForMasks.Length - emittedCount);
        return true;
    }

    /// <summary>
    /// 确定性 HSV(h=(classId*53)%180, s=220, v=255) -> BGR 调色板颜色计算（纯托管，匹配 OpenCV HSV2BGR）。
    /// </summary>
    internal static SegmentationRgbColor GetPaletteColor(int classId, int numClasses)
    {
        if (numClasses <= 0)
        {
            return new SegmentationRgbColor(0, 0, 0);
        }

        var hue = ((classId % 180) + 180) % 180;
        hue = (hue * 53) % 180;
        var hDeg = hue * 2.0; // OpenCV hue range [0, 180) -> [0, 360)
        const double s = 220.0 / 255.0;
        const double v = 1.0;
        const double c = v * s;
        var x = c * (1.0 - Math.Abs(((hDeg / 60.0) % 2.0) - 1.0));
        var m = v - c;

        double r1, g1, b1;
        if (hDeg < 60.0)
        {
            (r1, g1, b1) = (c, x, 0.0);
        }
        else if (hDeg < 120.0)
        {
            (r1, g1, b1) = (x, c, 0.0);
        }
        else if (hDeg < 180.0)
        {
            (r1, g1, b1) = (0.0, c, x);
        }
        else if (hDeg < 240.0)
        {
            (r1, g1, b1) = (0.0, x, c);
        }
        else if (hDeg < 300.0)
        {
            (r1, g1, b1) = (x, 0.0, c);
        }
        else
        {
            (r1, g1, b1) = (c, 0.0, x);
        }

        static byte ToByte(double channel) => (byte)Math.Clamp((int)Math.Round(channel * 255.0), 0, 255);
        return new SegmentationRgbColor(ToByte(b1 + m), ToByte(g1 + m), ToByte(r1 + m));
    }

    internal static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        switch (raw)
        {
            case string s:
                value = s;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } js:
                value = js.GetString() ?? string.Empty;
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        if (raw is bool b)
        {
            value = b;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } jb)
        {
            value = jb.GetBoolean();
            return true;
        }

        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        return !string.IsNullOrWhiteSpace(text) && bool.TryParse(text.Trim(), out value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        if (raw is int i)
        {
            value = i;
            return true;
        }

        if (raw is long l and >= int.MinValue and <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Number } jn && jn.TryGetInt32(out value))
        {
            return true;
        }

        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        return !string.IsNullOrWhiteSpace(text) &&
               int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }


    internal readonly record struct FloatNormalizationPlan(
        bool UseConstantFill,
        float ConstantFillValue,
        double Scale,
        double Shift);

    internal static FloatNormalizationPlan ComputeFloatNormalizationPlan(
        double globalMin,
        double globalMax,
        bool scaleToUnitRange)
    {
        if (!double.IsFinite(globalMin) || !double.IsFinite(globalMax) || globalMin > globalMax)
        {
            throw new InvalidOperationException("Input image contains non-finite values.");
        }

        if (!scaleToUnitRange)
        {
            if (globalMin < -float.MaxValue || globalMax > float.MaxValue)
            {
                throw new InvalidOperationException(
                    "Finite CV_64F input exceeds float32 representable range when ScaleToUnitRange is false.");
            }

            return new FloatNormalizationPlan(false, 0f, 1.0, 0.0);
        }

        if (globalMin >= 0.0 && globalMax <= 1.0)
        {
            return new FloatNormalizationPlan(false, 0f, 1.0, 0.0);
        }

        if (globalMin >= 0.0 && globalMax <= 255.0)
        {
            return new FloatNormalizationPlan(false, 0f, 1.0 / 255.0, 0.0);
        }

        if (globalMin >= 0.0 && globalMax <= ushort.MaxValue)
        {
            return new FloatNormalizationPlan(false, 0f, 1.0 / ushort.MaxValue, 0.0);
        }

        var halfMin = globalMin * 0.5;
        var halfMax = globalMax * 0.5;
        var halfSpan = halfMax - halfMin;
        if (double.IsFinite(halfSpan) && halfSpan > 0.0)
        {
            var scale = 0.5 / halfSpan;
            var shift = -halfMin / halfSpan;
            if (double.IsFinite(scale) && double.IsFinite(shift))
            {
                return new FloatNormalizationPlan(false, 0f, scale, shift);
            }
        }

        var clampedConstant = globalMin < 0.0 ? 0.0f : 1.0f;
        return new FloatNormalizationPlan(true, clampedConstant, 0.0, 0.0);
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class SemanticSegmentationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [SemanticSegmentationCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Preprocessing safely converts 1/3/4-channel inputs via Cv2.Split/Merge (avoiding Cv2.CvtColor on CV_16SC3/C4 and CV_64FC3/C4) before resizing and NCHW normalization.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "EnsureThreeChannelFloat32",
            "Emit CV_8UC1/CV_16UC1 SegmentationMap, CV_8UC3 ColoredMap, and CV_8UC1 per-class binary ClassMasks.",
            "Keep CV_8U scaling exact; normalize non-8U depths safely to float32 without overflow prior to Mean/Std normalization.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for semantic segmentation preprocessing.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Semantic segmentation does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels via overflow-safe split/merge preprocessing.",
            "EnsureThreeChannelFloat32",
            "Emit CV_8UC1/CV_16UC1 SegmentationMap, CV_8UC3 ColoredMap, and CV_8UC1 per-class binary ClassMasks.",
            "Keep CV_8U scaling exact; normalize non-8U depths safely to float32 without overflow prior to Mean/Std normalization.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
