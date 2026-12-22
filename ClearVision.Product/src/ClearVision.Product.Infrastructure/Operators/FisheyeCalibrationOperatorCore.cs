using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

[Flags]
internal enum FisheyeCalibrationFlagMask
{
    None = 0,
    UseIntrinsicGuess = 1 << 0,
    RecomputeExtrinsic = 1 << 1,
    CheckCond = 1 << 2,
    FixSkew = 1 << 3
}

internal readonly record struct FisheyeCalibrationLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct FisheyeCalibrationParameters(
    string PatternType,
    int BoardWidth,
    int BoardHeight,
    double SquareSize,
    string Mode,
    string DetectorMode,
    string OutlierRejectionMode,
    bool EnableHealthGate,
    string ImageFolder,
    string CalibrationAssetId,
    bool RecomputeExtrinsic,
    bool CheckConditions);

/// <summary>
/// 鱼眼标定算子层纯托管核心类（零 OpenCvSharp 依赖，支持跨平台纯托管单元测试）。
/// 与共享标定数学类 Calibration/FisheyeCalibrationCore 职责分离且严格避免重名。
/// 负责 InvariantCulture 严格参数解析、输入端口规范化、Kannala-Brandt 标定标志计算、
/// 3D 物方点生成委托、单轮重投影误差筛选及超大图绘制线段二分防护。
/// </summary>
internal static class FisheyeCalibrationOperatorCore
{
    internal const string ImagePortName = "Image";

    internal const string DefaultPatternType = "Chessboard";
    internal const int DefaultBoardWidth = 9;
    internal const int DefaultBoardHeight = 6;
    internal const int MinBoardSize = 2;
    internal const int MaxBoardSize = 30;
    internal const double DefaultSquareSize = 25.0;
    internal const double MaxSquareSize = 1000.0;
    internal const string DefaultMode = "SingleImage";
    internal const string DefaultDetectorMode = "Auto";
    internal const string DefaultOutlierRejectionMode = "IterativeMad";
    internal const bool DefaultEnableHealthGate = false;
    internal const string DefaultImageFolder = "";
    internal const string DefaultCalibrationAssetId = "";
    internal const bool DefaultRecomputeExtrinsic = true;
    internal const bool DefaultCheckConditions = true;

    internal const int MaxSafeDrawDimension = 32767;
    internal const int MaxSafeDrawSpan = 32760;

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

    private static readonly HashSet<string> ValidOutlierRejectionModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IterativeMad",
        "SinglePassLegacy"
    };

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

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
            {
                continue;
            }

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

    internal static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    internal static bool TryParseParameters(
        Operator @operator,
        out FisheyeCalibrationParameters parameters,
        out string error)
    {
        parameters = default;

        if (!TryReadStrictStringParam(@operator, "PatternType", DefaultPatternType, out var patternType) ||
            string.IsNullOrWhiteSpace(patternType) ||
            !ValidPatternTypes.Contains(patternType.Trim()))
        {
            return Fail("PatternType must be Chessboard, CircleGrid, or AsymmetricCircleGrid.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "BoardWidth", DefaultBoardWidth, out var boardWidth) ||
            boardWidth < MinBoardSize ||
            boardWidth > MaxBoardSize)
        {
            return Fail($"BoardWidth must be between {MinBoardSize} and {MaxBoardSize}.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "BoardHeight", DefaultBoardHeight, out var boardHeight) ||
            boardHeight < MinBoardSize ||
            boardHeight > MaxBoardSize)
        {
            return Fail($"BoardHeight must be between {MinBoardSize} and {MaxBoardSize}.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "SquareSize", DefaultSquareSize, out var squareSize) ||
            squareSize <= 0.0 ||
            squareSize > MaxSquareSize)
        {
            return Fail($"SquareSize must be between 0 and {MaxSquareSize} mm.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "Mode", DefaultMode, out var mode) ||
            string.IsNullOrWhiteSpace(mode) ||
            !ValidModes.Contains(mode.Trim()))
        {
            return Fail("Mode must be SingleImage or FolderCalibration.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "DetectorMode", DefaultDetectorMode, out var detectorMode) ||
            string.IsNullOrWhiteSpace(detectorMode) ||
            !ValidDetectorModes.Contains(detectorMode.Trim()))
        {
            return Fail("DetectorMode must be Auto, SectorBasedSB, or Classic.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "OutlierRejectionMode", DefaultOutlierRejectionMode, out var outlierRejectionMode) ||
            string.IsNullOrWhiteSpace(outlierRejectionMode) ||
            !ValidOutlierRejectionModes.Contains(outlierRejectionMode.Trim()))
        {
            return Fail("OutlierRejectionMode must be IterativeMad or SinglePassLegacy.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "EnableHealthGate", DefaultEnableHealthGate, out var enableHealthGate))
        {
            return Fail("EnableHealthGate must be a valid boolean.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "ImageFolder", DefaultImageFolder, out var imageFolder))
        {
            return Fail("ImageFolder must be a valid string.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "CalibrationAssetId", DefaultCalibrationAssetId, out var calibrationAssetId))
        {
            return Fail("CalibrationAssetId must be a valid string.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "RecomputeExtrinsic", DefaultRecomputeExtrinsic, out var recomputeExtrinsic))
        {
            return Fail("RecomputeExtrinsic must be a valid boolean.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "CheckConditions", DefaultCheckConditions, out var checkConditions))
        {
            return Fail("CheckConditions must be a valid boolean.", out error);
        }

        parameters = new FisheyeCalibrationParameters(
            PatternType: patternType.Trim(),
            BoardWidth: boardWidth,
            BoardHeight: boardHeight,
            SquareSize: squareSize,
            Mode: mode.Trim(),
            DetectorMode: detectorMode.Trim(),
            OutlierRejectionMode: outlierRejectionMode.Trim(),
            EnableHealthGate: enableHealthGate,
            ImageFolder: imageFolder,
            CalibrationAssetId: calibrationAssetId,
            RecomputeExtrinsic: recomputeExtrinsic,
            CheckConditions: checkConditions);
        error = string.Empty;
        return true;
    }

    internal static (float X, float Y, float Z)[] CreateObjectPointCoordinates(
        string patternType,
        int boardWidth,
        int boardHeight,
        double squareSize)
    {
        return FisheyeCalibrationCore.CreateObjectPointCoordinates(
            patternType,
            boardWidth,
            boardHeight,
            squareSize);
    }

    internal static FisheyeCalibrationFlagMask ComputeCalibrationFlags(
        bool useIntrinsicGuess,
        bool recomputeExtrinsic,
        bool checkConditions,
        bool fixSkew = true)
    {
        var flags = FisheyeCalibrationFlagMask.None;
        if (fixSkew)
        {
            flags |= FisheyeCalibrationFlagMask.FixSkew;
        }

        if (useIntrinsicGuess)
        {
            flags |= FisheyeCalibrationFlagMask.UseIntrinsicGuess;
        }

        if (recomputeExtrinsic)
        {
            flags |= FisheyeCalibrationFlagMask.RecomputeExtrinsic;
        }

        if (checkConditions)
        {
            flags |= FisheyeCalibrationFlagMask.CheckCond;
        }

        return flags;
    }

    internal static (int[] InlierIndices, int[] OutlierIndices, double Threshold) FilterByReprojectionError(
        IReadOnlyList<double> viewErrors,
        double meanError,
        double maxErrorThreshold = FisheyeCalibrationCore.MaxErrorAcceptanceThreshold,
        double thresholdScale = FisheyeCalibrationCore.LegacyOutlierThresholdScale)
    {
        if (viewErrors is null || viewErrors.Count == 0)
        {
            return (Array.Empty<int>(), Array.Empty<int>(), maxErrorThreshold);
        }

        var safeMean = double.IsFinite(meanError) && meanError > 0.0 ? meanError : 0.0;
        var safeScale = double.IsFinite(thresholdScale) && thresholdScale > 0.0 ? thresholdScale : FisheyeCalibrationCore.LegacyOutlierThresholdScale;
        var safeFloor = double.IsFinite(maxErrorThreshold) && maxErrorThreshold > 0.0 ? maxErrorThreshold : FisheyeCalibrationCore.MaxErrorAcceptanceThreshold;
        var threshold = Math.Max(safeFloor, safeMean * safeScale);

        var inliers = new List<int>(viewErrors.Count);
        var outliers = new List<int>();
        for (var i = 0; i < viewErrors.Count; i++)
        {
            var err = viewErrors[i];
            if (double.IsFinite(err) && err >= 0.0 && err <= threshold)
            {
                inliers.Add(i);
            }
            else
            {
                outliers.Add(i);
            }
        }

        return (inliers.ToArray(), outliers.ToArray(), threshold);
    }

    internal static IReadOnlyList<FisheyeCalibrationLineSegment> BisectLineSegment(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan = MaxSafeDrawSpan)
    {
        var safeSpan = maxSpan > 0 ? maxSpan : MaxSafeDrawSpan;
        var result = new List<FisheyeCalibrationLineSegment>(4);
        BisectLineSegmentRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectLineSegmentRecursive(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan,
        List<FisheyeCalibrationLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new FisheyeCalibrationLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2L);
        var my = (int)(((long)y1 + y2) / 2L);
        if ((mx == x1 && my == y1) || (mx == x2 && my == y2))
        {
            output.Add(new FisheyeCalibrationLineSegment(x1, y1, x2, y2));
            return;
        }

        BisectLineSegmentRecursive(x1, y1, mx, my, maxSpan, output);
        BisectLineSegmentRecursive(mx, my, x2, y2, maxSpan, output);
    }

    internal static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value)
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
                value = js.GetString() ?? defaultValue;
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }

    internal static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value)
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

        var text = raw is string s
            ? s
            : raw is JsonElement { ValueKind: JsonValueKind.String } js
                ? js.GetString()
                : null;
        return text is not null && !string.IsNullOrWhiteSpace(text) && bool.TryParse(text.Trim(), out value);
    }

    internal static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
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

        var text = raw is string s
            ? s
            : raw is JsonElement { ValueKind: JsonValueKind.String } js
                ? js.GetString()
                : null;
        return text is not null &&
               !string.IsNullOrWhiteSpace(text) &&
               int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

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
                js.GetString() is { } jsText &&
                !string.IsNullOrWhiteSpace(jsText) &&
                double.TryParse(jsText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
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

public sealed class FisheyeCalibrationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 }
            ? imageInputPorts
            : [FisheyeCalibrationOperatorCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Admits 1/3/4-channel images across CV_8U/CV_16U/CV_16S/CV_32F/CV_64F; multi-channel CV_16S and CV_64F use overflow-safe BT.601 split conversion to CV_8UC1 for corner detection.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "ConvertToGray8AndBgr8Visualization",
            "Always output CV_8UC3 visualization image with detected corners and diagnostics.",
            "Normalize non-8-bit depths to CV_8UC1 using overflow-safe scaling prior to chessboard/circle-grid detection; reject non-finite floating inputs.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for fisheye calibration corner detection.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Fisheye calibration does not admit CV_8S or CV_32S image depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            ["CV_8U"],
            "Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F depths for 1, 3, and 4 channels with overflow-safe conversion to CV_8UC1 detection gray and CV_8UC3 preview output.",
            "ConvertToGray8AndBgr8Visualization",
            "Always output CV_8UC3 visualization image.",
            "Normalize admitted non-8-bit images with overflow-safe min-max scaling; reject NaN/Infinity for floating inputs.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
