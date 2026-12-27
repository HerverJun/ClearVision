using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum RegionDilationKernelShape
{
    Rectangle = 0,
    Ellipse = 1,
    Cross = 2
}

public readonly record struct RegionDilationParameters(
    RegionDilationKernelShape KernelShape,
    int KernelWidth,
    int KernelHeight,
    int Iterations)
{
    public string KernelShapeName => KernelShape.ToString();
}

public readonly record struct RegionDilationRowSpan(int Dy, int DxMin, int DxMax);

public readonly record struct RegionDilationCanvasPlan(
    int Width,
    int Height,
    long OffsetX,
    long OffsetY,
    bool IsClamped);

public static class RegionDilationCore
{
    public const string RegionInputPort = "Region";
    public const string ImageInputPort = "Image";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string DefaultKernelShape = "Rectangle";
    public const int DefaultKernelWidth = 3;
    public const int DefaultKernelHeight = 3;
    public const int DefaultIterations = 1;

    public const int MinKernelSize = 1;
    public const int MaxKernelSize = 99;
    public const int MinIterations = 1;
    public const int MaxIterations = 100;

    public const long MinSafeCoordinate = -1_000_000_000L;
    public const long MaxSafeCoordinate = 1_000_000_000L;
    public const long MaxCandidateSpansPerIteration = 20_000_000L;
    public const long MaxOutputArea = 200_000_000L;

    public const int MinPreviewWidth = 400;
    public const int MinPreviewHeight = 300;
    public const int PreviewPadding = 20;
    public const int MaxPreviewDimension = 4096;

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out RegionDilationParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadKernelShape(@operator, out var kernelShape, out error))
        {
            return false;
        }

        if (!TryReadStrictBoundedIntParam(@operator, "KernelWidth", DefaultKernelWidth, MinKernelSize, MaxKernelSize, out var kernelWidth, out error) ||
            !TryReadStrictBoundedIntParam(@operator, "KernelHeight", DefaultKernelHeight, MinKernelSize, MaxKernelSize, out var kernelHeight, out error) ||
            !TryReadStrictBoundedIntParam(@operator, "Iterations", DefaultIterations, MinIterations, MaxIterations, out var iterations, out error))
        {
            return false;
        }

        parameters = new RegionDilationParameters(kernelShape, kernelWidth, kernelHeight, iterations);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        if (!TryNormalizePortKey(inputs, RegionInputPort, out error) ||
            !TryNormalizePortKey(inputs, ImageInputPort, out error))
        {
            return false;
        }

        return true;
    }

    public static bool IsSupportedImageLayout(string depthName, int channels, out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv16S or DepthCv32F or DepthCv64F))
        {
            error = $"IMAGE_DEPTH_UNSUPPORTED: Depth '{depthName}' is not supported. Supported depths: {string.Join(", ", AdmittedDepths)}.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: Channel count {channels} is not supported. Supported channels: 1, 3, 4.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static IReadOnlyList<RegionDilationRowSpan> BuildKernelRowSpans(
        RegionDilationKernelShape shape,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            return [];
        }

        int anchorX = width / 2;
        int anchorY = height / 2;
        int r = height / 2;
        int c = width / 2;
        double invR2 = r > 0 ? 1.0 / ((double)r * r) : 0.0;

        var spans = new List<RegionDilationRowSpan>(height);

        for (int i = 0; i < height; i++)
        {
            int j1;
            int j2;

            if (shape == RegionDilationKernelShape.Rectangle ||
                (shape == RegionDilationKernelShape.Cross && i == r))
            {
                j1 = 0;
                j2 = width;
            }
            else if (shape == RegionDilationKernelShape.Cross)
            {
                j1 = c;
                j2 = c + 1;
            }
            else
            {
                int absDy = Math.Abs(i - r);
                if (absDy <= r)
                {
                    double radicand = Math.Max(0.0, ((double)r * r - (double)absDy * absDy) * invR2);
                    int dx = (int)Math.Round(c * Math.Sqrt(radicand), MidpointRounding.ToEven);
                    j1 = Math.Max(c - dx, 0);
                    j2 = Math.Min(c + dx + 1, width);
                }
                else
                {
                    j1 = 0;
                    j2 = 0;
                }
            }

            if (j2 > j1)
            {
                // Reflected OpenCV dilation offsets (anchor - elem): preserves exact OpenCV 4x4 anchor [-1,2]
                // while guaranteeing origin (0,0) membership for even Cross/Ellipse kernels (e.g. 2x2).
                spans.Add(new RegionDilationRowSpan(anchorY - i, anchorX - (j2 - 1), anchorX - j1));
            }
        }

        return spans;
    }

    public static bool TryDilateRegion(
        Region region,
        RegionDilationParameters parameters,
        out Region dilated,
        out string error)
    {
        dilated = new Region();
        if (region is null)
        {
            error = "Input region is required.";
            return false;
        }

        if (parameters.KernelWidth < MinKernelSize || parameters.KernelWidth > MaxKernelSize)
        {
            error = $"KernelWidth must be between {MinKernelSize} and {MaxKernelSize}.";
            return false;
        }

        if (parameters.KernelHeight < MinKernelSize || parameters.KernelHeight > MaxKernelSize)
        {
            error = $"KernelHeight must be between {MinKernelSize} and {MaxKernelSize}.";
            return false;
        }

        if (parameters.Iterations < MinIterations || parameters.Iterations > MaxIterations)
        {
            error = $"Iterations must be between {MinIterations} and {MaxIterations}.";
            return false;
        }

        if (region.IsEmpty)
        {
            dilated = new Region();
            error = string.Empty;
            return true;
        }

        var kernelSpans = BuildKernelRowSpans(parameters.KernelShape, parameters.KernelWidth, parameters.KernelHeight);
        if (kernelSpans.Count == 0)
        {
            dilated = new Region(region.RunLengths);
            error = string.Empty;
            return true;
        }

        var currentRuns = new List<RunLength>(region.RunLengths.Count);
        foreach (var run in region.RunLengths)
        {
            if (run.EndX < run.StartX)
            {
                error = $"Invalid input run length: EndX ({run.EndX}) is less than StartX ({run.StartX}) at row Y={run.Y}.";
                return false;
            }

            if (run.Y < MinSafeCoordinate || run.Y > MaxSafeCoordinate ||
                run.StartX < MinSafeCoordinate || run.EndX > MaxSafeCoordinate)
            {
                error = $"Input run coordinates exceed safe integer bounds [{MinSafeCoordinate}, {MaxSafeCoordinate}] (row Y={run.Y}, X=[{run.StartX},{run.EndX}]).";
                return false;
            }

            currentRuns.Add(run);
        }

        for (int iteration = 0; iteration < parameters.Iterations; iteration++)
        {
            long candidateCount = (long)currentRuns.Count * kernelSpans.Count;
            if (candidateCount > MaxCandidateSpansPerIteration)
            {
                error = $"Dilation candidate span count ({candidateCount}) exceeds safety budget ({MaxCandidateSpansPerIteration}) at iteration {iteration + 1}.";
                return false;
            }

            var expanded = new List<RunLength>((int)candidateCount);
            for (int rIdx = 0; rIdx < currentRuns.Count; rIdx++)
            {
                var run = currentRuns[rIdx];
                for (int sIdx = 0; sIdx < kernelSpans.Count; sIdx++)
                {
                    var span = kernelSpans[sIdx];
                    long targetY = (long)run.Y + span.Dy;
                    long newStartX = (long)run.StartX + span.DxMin;
                    long newEndX = (long)run.EndX + span.DxMax;

                    if (targetY < MinSafeCoordinate || targetY > MaxSafeCoordinate ||
                        newStartX < MinSafeCoordinate || newEndX > MaxSafeCoordinate)
                    {
                        error = $"Dilated run coordinates exceed safe integer bounds [{MinSafeCoordinate}, {MaxSafeCoordinate}] at iteration {iteration + 1}.";
                        return false;
                    }

                    expanded.Add(new RunLength((int)targetY, (int)newStartX, (int)newEndX));
                }
            }

            expanded.Sort(static (a, b) =>
            {
                int cmpY = a.Y.CompareTo(b.Y);
                if (cmpY != 0)
                {
                    return cmpY;
                }

                int cmpStart = a.StartX.CompareTo(b.StartX);
                return cmpStart != 0 ? cmpStart : a.EndX.CompareTo(b.EndX);
            });

            var merged = new List<RunLength>(Math.Min(expanded.Count, currentRuns.Count * 2 + 16));
            long totalArea = 0;

            int curY = expanded[0].Y;
            int curStartX = expanded[0].StartX;
            int curEndX = expanded[0].EndX;

            for (int i = 1; i < expanded.Count; i++)
            {
                var next = expanded[i];
                if (next.Y == curY && next.StartX <= (long)curEndX + 1L)
                {
                    if (next.EndX > curEndX)
                    {
                        curEndX = next.EndX;
                    }
                }
                else
                {
                    totalArea += (long)curEndX - curStartX + 1L;
                    if (totalArea > MaxOutputArea)
                    {
                        error = $"Dilated region area ({totalArea}) exceeds safety limit ({MaxOutputArea}) at iteration {iteration + 1}.";
                        return false;
                    }

                    merged.Add(new RunLength(curY, curStartX, curEndX));
                    curY = next.Y;
                    curStartX = next.StartX;
                    curEndX = next.EndX;
                }
            }

            totalArea += (long)curEndX - curStartX + 1L;
            if (totalArea > MaxOutputArea)
            {
                error = $"Dilated region area ({totalArea}) exceeds safety limit ({MaxOutputArea}) at iteration {iteration + 1}.";
                return false;
            }

            merged.Add(new RunLength(curY, curStartX, curEndX));
            currentRuns = merged;
        }

        dilated = new Region(currentRuns);
        error = string.Empty;
        return true;
    }

    public static RegionDilationCanvasPlan BuildPreviewCanvasPlan(RegionRect boundingBox)
    {
        long desiredWidth = Math.Max(0L, boundingBox.Width) + PreviewPadding * 2L;
        long desiredHeight = Math.Max(0L, boundingBox.Height) + PreviewPadding * 2L;

        bool isClamped = desiredWidth > MaxPreviewDimension || desiredHeight > MaxPreviewDimension;
        int width = (int)Math.Clamp(Math.Max(MinPreviewWidth, desiredWidth), MinPreviewWidth, MaxPreviewDimension);
        int height = (int)Math.Clamp(Math.Max(MinPreviewHeight, desiredHeight), MinPreviewHeight, MaxPreviewDimension);

        long offsetX = (long)PreviewPadding - boundingBox.X;
        long offsetY = (long)PreviewPadding - boundingBox.Y;

        return new RegionDilationCanvasPlan(width, height, offsetX, offsetY, isClamped);
    }

    public static bool TryClipRunToViewport(
        RunLength run,
        long offsetX,
        long offsetY,
        int viewportWidth,
        int viewportHeight,
        out int y,
        out int startX,
        out int endX)
    {
        y = 0;
        startX = 0;
        endX = 0;

        if (viewportWidth <= 0 || viewportHeight <= 0 || run.EndX < run.StartX)
        {
            return false;
        }

        long mappedY = (long)run.Y + offsetY;
        if (mappedY < 0 || mappedY >= viewportHeight)
        {
            return false;
        }

        long mappedStart = Math.Max(0L, (long)run.StartX + offsetX);
        long mappedEnd = Math.Min((long)viewportWidth - 1L, (long)run.EndX + offsetX);
        if (mappedStart > mappedEnd)
        {
            return false;
        }

        y = (int)mappedY;
        startX = (int)mappedStart;
        endX = (int)mappedEnd;
        return true;
    }

    private static bool TryNormalizePortKey(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;

        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous input port keys detected: '{matchedKey}' and '{key}'. Provide only a single '{canonicalPortName}' key.";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is not null && !matchedKey.Equals(canonicalPortName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = value;
        }

        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadKernelShape(
        Operator @operator,
        out RegionDilationKernelShape shape,
        out string error)
    {
        shape = RegionDilationKernelShape.Rectangle;
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("KernelShape", StringComparison.OrdinalIgnoreCase));

        if (parameter is null)
        {
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            error = string.Empty;
            return true;
        }

        string? text;
        if (raw is string s)
        {
            text = s;
        }
        else if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            text = je.GetString();
        }
        else
        {
            error = $"KernelShape must be a string value (got {raw.GetType().Name}: '{raw}').";
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            shape = RegionDilationKernelShape.Rectangle;
            error = string.Empty;
            return true;
        }

        var token = text.Trim();
        var pipeIdx = token.IndexOf('|');
        if (pipeIdx >= 0)
        {
            token = token[..pipeIdx].Trim();
        }

        switch (token.ToLowerInvariant())
        {
            case "rectangle":
                shape = RegionDilationKernelShape.Rectangle;
                error = string.Empty;
                return true;
            case "ellipse":
                shape = RegionDilationKernelShape.Ellipse;
                error = string.Empty;
                return true;
            case "cross":
                shape = RegionDilationKernelShape.Cross;
                error = string.Empty;
                return true;
            default:
                error = $"KernelShape must be one of: Rectangle, Ellipse, Cross (got '{text}').";
                return false;
        }
    }

    private static bool TryReadStrictBoundedIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        int minValue,
        int maxValue,
        out int value,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

        if (parameter is null)
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        bool parsedOk = false;
        int parsed = defaultValue;

        switch (raw)
        {
            case int i:
                parsed = i;
                parsedOk = true;
                break;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                parsed = (int)l;
                parsedOk = true;
                break;
            case short s:
                parsed = s;
                parsedOk = true;
                break;
            case byte b:
                parsed = b;
                parsedOk = true;
                break;
            case string str:
                parsedOk = int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed);
                break;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                parsed = ji;
                parsedOk = true;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                var jsonText = je.GetString();
                if (jsonText is not null)
                {
                    parsedOk = int.TryParse(jsonText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed);
                }
                break;
            default:
                parsedOk = false;
                break;
        }

        if (!parsedOk)
        {
            value = default;
            error = $"{paramName} must be a strict integer (got {raw.GetType().Name}: '{raw}').";
            return false;
        }

        if (parsed < minValue || parsed > maxValue)
        {
            value = default;
            error = $"{paramName} must be between {minValue} and {maxValue} (got {parsed}).";
            return false;
        }

        value = parsed;
        error = string.Empty;
        return true;
    }
}

public sealed class RegionDilationImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            RegionDilationCore.AdmittedDepths,
            RegionDilationCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as optional reference background images and rendered onto a CV_8UC3 visualization canvas.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Optional reference image is only converted to CV_8UC3 for visualization overlay; region dilation itself runs purely on RLE coordinates.",
            "Output visualization image is CV_8UC3; Region output is unaffected by the reference image.",
            "Native depth domain accepted for visualization; floating-point 32F/64F reference images reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: RegionDilationCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth is RegionDilationCore.DepthCv32F or RegionDilationCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            [
                RegionDilationCore.DepthCv8U,
                RegionDilationCore.DepthCv8S,
                RegionDilationCore.DepthCv16U,
                RegionDilationCore.DepthCv16S,
                RegionDilationCore.DepthCv32S,
                RegionDilationCore.DepthCv32F,
                RegionDilationCore.DepthCv64F
            ],
            RegionDilationCore.RejectedChannels,
            "Two-channel images are outside the supported RegionDilation optional Image contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionDilationCore.RejectedDepths,
            RegionDilationCore.AdmittedChannels,
            "CV_8S and CV_32S depths are not supported for RegionDilation optional reference image visualization.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            RegionDilationCore.AdmittedDepths,
            RegionDilationCore.AdmittedChannels,
            [RegionDilationCore.DepthCv8U],
            "Exact support for optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F reference images with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Optional reference image is converted only to CV_8UC3 for overlay rendering; it does not participate in RLE region dilation.",
            "Visualization output image is CV_8UC3; Region output contains exact dilated RLE runs.",
            "Floating-point 32F/64F reference images reject NaN and Infinity fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
