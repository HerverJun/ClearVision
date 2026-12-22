using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct CameraCalibrationParameters(
    string PatternType,
    int BoardWidth,
    int BoardHeight,
    double SquareSize,
    string Mode,
    string DetectorMode,
    string DistortionProfile,
    string OutlierRejectionMode,
    bool EnableHealthGate,
    string ImageFolder,
    string CalibrationAssetId,
    int MinValidImages);

internal readonly record struct CalibrationPoint3D(float X, float Y, float Z);

internal readonly record struct CalibrationLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct ReprojectionErrorStats(
    double MeanError,
    double MaxError,
    double RmsError,
    int FiniteCount,
    int TotalCount);

/// <summary>
/// 相机标定纯托管核心逻辑（零 OpenCV 原生依赖）：
/// 负责文化无关严格参数解析、输入端口归一化、3D 标定板世界坐标生成、
/// 重投影误差统计、离群样本索引筛选以及大画布线段二分。
/// </summary>
internal static class CameraCalibrationCore
{
    internal const string ImagePortName = "Image";

    internal const string DefaultPatternType = "Chessboard";
    internal const int DefaultBoardWidth = 9;
    internal const int DefaultBoardHeight = 6;
    internal const int MinBoardDimension = 2;
    internal const int MaxBoardDimension = 30;
    internal const double DefaultSquareSize = 25.0;
    internal const double MaxSquareSize = 1000.0;
    internal const string DefaultMode = "SingleImage";
    internal const string DefaultDetectorMode = "Auto";
    internal const string DefaultDistortionProfile = "Auto";
    internal const string DefaultOutlierRejectionMode = "IterativeMad";
    internal const bool DefaultEnableHealthGate = false;

    internal const int MinValidFolderSamples = 12;
    internal const int MinAllowedValidImages = 3;
    internal const int MaxAllowedValidImages = 1000;
    internal const int MaxMadOutlierRounds = 4;
    internal const double MeanErrorAcceptanceThreshold = 0.35;
    internal const double MaxErrorAcceptanceThreshold = 0.60;
    internal const double LegacyOutlierThresholdScale = 1.8;

    internal const int LargeCanvasDimensionLimit = 32767;
    internal const int LargeCanvasBisectSpan = 16384;

    private static readonly HashSet<string> ValidPatternTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chessboard",
        "CircleGrid",
        "AsymmetricCircleGrid"
    };

    private static readonly HashSet<string> ValidModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SingleImage",
        "FolderCalibration"
    };

    private static readonly HashSet<string> ValidDetectorModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Auto",
        "SectorBasedSB",
        "Classic"
    };

    private static readonly HashSet<string> ValidDistortionProfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Auto",
        "Standard4_FixK3",
        "Standard5",
        "Rational8"
    };

    private static readonly HashSet<string> ValidOutlierRejectionModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IterativeMad",
        "SinglePassLegacy"
    };

    internal static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    /// <summary>
    /// 仅对声明的输入端口（Image）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未知扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
            return true;

        return TryNormalizeSingleDeclaredPort(inputs, ImagePortName, out error);
    }

    private static bool TryNormalizeSingleDeclaredPort(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = matchedValue!;
        }

        return true;
    }

    internal static bool TryParseParameters(
        Operator @operator,
        out CameraCalibrationParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictStringParam(@operator, "PatternType", DefaultPatternType, out var patternType) ||
            !ValidPatternTypes.Contains(patternType))
        {
            return Fail("PatternType must be Chessboard, CircleGrid, or AsymmetricCircleGrid.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "BoardWidth", DefaultBoardWidth, out var boardWidth) ||
            boardWidth < MinBoardDimension || boardWidth > MaxBoardDimension)
        {
            return Fail("BoardWidth must be between 2 and 30.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "BoardHeight", DefaultBoardHeight, out var boardHeight) ||
            boardHeight < MinBoardDimension || boardHeight > MaxBoardDimension)
        {
            return Fail("BoardHeight must be between 2 and 30.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "SquareSize", DefaultSquareSize, out var squareSize) ||
            squareSize <= 0.0 || squareSize > MaxSquareSize)
        {
            return Fail("SquareSize must be between 0 and 1000 mm.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "Mode", DefaultMode, out var mode) ||
            !ValidModes.Contains(mode))
        {
            return Fail("Mode must be SingleImage or FolderCalibration.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "DetectorMode", DefaultDetectorMode, out var detectorMode) ||
            !ValidDetectorModes.Contains(detectorMode))
        {
            return Fail("DetectorMode must be Auto, SectorBasedSB, or Classic.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "DistortionProfile", DefaultDistortionProfile, out var distortionProfile) ||
            !ValidDistortionProfiles.Contains(distortionProfile))
        {
            return Fail("DistortionProfile must be Auto, Standard4_FixK3, Standard5, or Rational8.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "OutlierRejectionMode", DefaultOutlierRejectionMode, out var outlierRejectionMode) ||
            !ValidOutlierRejectionModes.Contains(outlierRejectionMode))
        {
            return Fail("OutlierRejectionMode must be IterativeMad or SinglePassLegacy.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "EnableHealthGate", DefaultEnableHealthGate, out var enableHealthGate))
        {
            return Fail("EnableHealthGate must be a valid boolean.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ImageFolder", string.Empty, out var imageFolder))
        {
            return Fail("ImageFolder must be a valid string.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "CalibrationAssetId", string.Empty, out var calibrationAssetId))
        {
            return Fail("CalibrationAssetId must be a valid string.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "MinValidImages", MinValidFolderSamples, out var minValidImages) ||
            minValidImages < MinAllowedValidImages || minValidImages > MaxAllowedValidImages)
        {
            return Fail($"MinValidImages must be between {MinAllowedValidImages} and {MaxAllowedValidImages}.", out error);
        }

        parameters = new CameraCalibrationParameters(
            patternType.Trim(),
            boardWidth,
            boardHeight,
            squareSize,
            mode.Trim(),
            detectorMode.Trim(),
            distortionProfile.Trim(),
            outlierRejectionMode.Trim(),
            enableHealthGate,
            imageFolder,
            calibrationAssetId,
            minValidImages);
        error = string.Empty;
        return true;
    }

    internal static CalibrationPoint3D[] CreateObjectPoints(
        string patternType,
        int boardWidth,
        int boardHeight,
        double squareSize)
    {
        if (string.IsNullOrWhiteSpace(patternType) || !ValidPatternTypes.Contains(patternType.Trim()))
            throw new ArgumentException("PatternType must be Chessboard, CircleGrid, or AsymmetricCircleGrid.", nameof(patternType));
        if (boardWidth < MinBoardDimension || boardWidth > MaxBoardDimension)
            throw new ArgumentOutOfRangeException(nameof(boardWidth), $"BoardWidth must be between {MinBoardDimension} and {MaxBoardDimension}.");
        if (boardHeight < MinBoardDimension || boardHeight > MaxBoardDimension)
            throw new ArgumentOutOfRangeException(nameof(boardHeight), $"BoardHeight must be between {MinBoardDimension} and {MaxBoardDimension}.");
        if (!double.IsFinite(squareSize) || squareSize <= 0.0 || squareSize > MaxSquareSize)
            throw new ArgumentOutOfRangeException(nameof(squareSize), $"SquareSize must be finite and within (0, {MaxSquareSize}].");

        var points = new CalibrationPoint3D[boardWidth * boardHeight];
        var isAsymmetricCircle = patternType.Trim().Equals("AsymmetricCircleGrid", StringComparison.OrdinalIgnoreCase);
        var index = 0;
        for (var y = 0; y < boardHeight; y++)
        {
            for (var x = 0; x < boardWidth; x++)
            {
                var px = isAsymmetricCircle
                    ? (2 * x + (y & 1)) * squareSize
                    : x * squareSize;
                points[index++] = new CalibrationPoint3D((float)px, (float)(y * squareSize), 0f);
            }
        }

        return points;
    }

    internal static ReprojectionErrorStats ComputeReprojectionErrorStats(IReadOnlyList<double>? viewErrors)
    {
        if (viewErrors == null || viewErrors.Count == 0)
            return new ReprojectionErrorStats(0.0, 0.0, 0.0, 0, 0);

        double sum = 0.0;
        double sumSq = 0.0;
        double max = 0.0;
        var finiteCount = 0;
        var hasNonFinite = false;

        for (var i = 0; i < viewErrors.Count; i++)
        {
            var err = viewErrors[i];
            if (!double.IsFinite(err) || err < 0.0)
            {
                hasNonFinite = true;
                continue;
            }

            sum += err;
            sumSq += err * err;
            if (err > max)
                max = err;
            finiteCount++;
        }

        if (hasNonFinite || finiteCount == 0)
            return new ReprojectionErrorStats(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, finiteCount, viewErrors.Count);

        return new ReprojectionErrorStats(
            sum / finiteCount,
            max,
            Math.Sqrt(sumSq / finiteCount),
            finiteCount,
            viewErrors.Count);
    }

    internal static IReadOnlyList<int> SelectLegacyOutlierIndices(
        IReadOnlyList<double>? viewErrors,
        int minKeepCount,
        double maxErrorThreshold = MaxErrorAcceptanceThreshold,
        double meanScale = LegacyOutlierThresholdScale)
    {
        if (viewErrors == null || viewErrors.Count == 0)
            return Array.Empty<int>();

        var maxCanDrop = Math.Max(0, viewErrors.Count - Math.Max(0, minKeepCount));
        if (maxCanDrop == 0)
            return Array.Empty<int>();

        var stats = ComputeReprojectionErrorStats(viewErrors);
        var threshold = double.IsFinite(stats.MeanError)
            ? Math.Max(maxErrorThreshold, stats.MeanError * meanScale)
            : maxErrorThreshold;

        var candidates = new List<int>();
        for (var i = 0; i < viewErrors.Count; i++)
        {
            var err = viewErrors[i];
            if (!double.IsFinite(err) || err > threshold)
                candidates.Add(i);
        }

        if (candidates.Count == 0 || candidates.Count > maxCanDrop)
            return Array.Empty<int>();

        return candidates;
    }

    internal static IReadOnlyList<int> SelectMadOutlierIndices(
        IReadOnlyList<double>? viewErrors,
        int minKeepCount,
        double madScale = CameraCalibrationHealthEvaluator.DefaultMadScale,
        double minThresholdPx = CameraCalibrationHealthEvaluator.DefaultMinMadThresholdPx)
    {
        if (viewErrors == null || viewErrors.Count == 0)
            return Array.Empty<int>();

        return CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(
            viewErrors,
            minKeepCount,
            madScale,
            minThresholdPx);
    }

    public static IReadOnlyList<CalibrationLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = LargeCanvasBisectSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<CalibrationLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<CalibrationLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new CalibrationLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectRecursive(x1, y1, mx, my, maxSpan, output);
        BisectRecursive(mx, my, x2, y2, maxSpan, output);
    }

    internal static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
            return true;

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
            return true;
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
            return true;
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
            return true;

        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        return !string.IsNullOrWhiteSpace(text) &&
               int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
            return true;

        double candidate;
        switch (raw)
        {
            case double d:
                candidate = d;
                break;
            case float f:
                candidate = f;
                break;
            case int i:
                candidate = i;
                break;
            case long l:
                candidate = l;
                break;
            case decimal dec:
                candidate = (double)dec;
                break;
            case JsonElement { ValueKind: JsonValueKind.Number } jn when jn.TryGetDouble(out var jd):
                candidate = jd;
                break;
            case string s when !string.IsNullOrWhiteSpace(s) &&
                               double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sd):
                candidate = sd;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } js when
                !string.IsNullOrWhiteSpace(js.GetString()) &&
                double.TryParse(js.GetString()!.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                candidate = jsd;
                break;
            default:
                value = default;
                return false;
        }

        if (!double.IsFinite(candidate))
        {
            value = default;
            return false;
        }

        value = candidate == 0.0 ? 0.0 : candidate;
        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class CameraCalibrationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [CameraCalibrationCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Calibration pattern detection converts 1/3/4-channel inputs to overflow-safe BT.601 8-bit grayscale (avoiding Cv2.CvtColor on CV_16SC3/C4 and CV_64FC3/C4).",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "ConvertToGray8BT601",
            "Emit CV_8UC3 annotated visualization preview image.",
            "Normalize admitted non-8U source numeric domains safely to CV_8UC1 with half-range overflow protection for extreme CV_64F values.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for camera calibration detection.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Camera calibration does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels via overflow-safe BT.601 grayscale conversion.",
            "ConvertToGray8BT601",
            "Emit CV_8UC3 annotated visualization preview image.",
            "Normalize admitted non-8U source numeric domains safely to CV_8UC1 with half-range overflow protection for extreme CV_64F values.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
