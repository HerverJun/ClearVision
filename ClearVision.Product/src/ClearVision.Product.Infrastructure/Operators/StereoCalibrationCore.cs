// StereoCalibrationCore.cs
// 双目标定与立体校正算子纯托管核心逻辑（零 OpenCV 原生依赖）：
// 1. 文化无关严格参数解析与校验（拒绝 NaN/Infinity、千分位、空白布尔、非法枚举与越界值）
// 2. LeftImage / RightImage 双声明输入端口原位大小写归一化与重复键冲突拦截
// 3. 标定板 3D 物方坐标生成、左右文件稳定配对、Alpha 策略校验与健康度门禁评估
// 4. 超宽立体拼接画布线段递归二分（防 OpenCV XY_SHIFT=16 截断）
// 5. LeftImage / RightImage 双端口 28 变体精确图像契约提供器（共 56 变体，0 Unknown）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct StereoPoint3F(float X, float Y, float Z);

internal readonly record struct StereoImagePair(string StableKey, string LeftFile, string RightFile);

internal readonly record struct StereoLineSegment(int X1, int Y1, int X2, int Y2);

internal sealed record StereoCalibrationParameters(
    string PatternType,
    int BoardWidth,
    int BoardHeight,
    double SquareSize,
    string Mode,
    string LeftImageFolder,
    string RightImageFolder,
    string CalibrationAssetId,
    int MinValidPairs,
    bool ZeroDisparity,
    double Alpha);

internal static class StereoCalibrationCore
{
    public const string LeftImagePortName = "LeftImage";
    public const string RightImagePortName = "RightImage";

    public const string DefaultPatternType = "Chessboard";
    public const int DefaultBoardWidth = 9;
    public const int MinBoardDimension = 2;
    public const int MaxBoardDimension = 30;
    public const int DefaultBoardHeight = 6;
    public const double DefaultSquareSize = 25.0;
    public const double MinSquareSize = 0.1;
    public const double MaxSquareSize = 1000.0;
    public const string DefaultMode = "SinglePair";
    public const int DefaultMinValidPairs = 12;
    public const int MinValidPairsLowerBound = 3;
    public const int MaxValidPairsUpperBound = 100;
    public const bool DefaultZeroDisparity = false;
    public const double DefaultAlpha = 0.0;
    public const double MinAlpha = -1.0;
    public const double MaxAlpha = 1.0;

    public const double StereoMeanErrorAcceptanceThreshold = 0.35;
    public const double CameraMeanErrorAcceptanceThreshold = 0.35;
    public const double PerViewErrorAcceptanceThreshold = 0.60;
    public const double EpipolarErrorAcceptanceThreshold = 0.75;

    public const int LargeCanvasBisectSpan = 8192;

    public const string FolderParamsRuleReasonCode = "STEREO_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE";

    private static readonly HashSet<string> ValidPatternTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chessboard",
        "CircleGrid"
    };

    private static readonly HashSet<string> ValidModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SinglePair",
        "FolderCalibration"
    };

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out StereoCalibrationParameters parameters,
        out string error)
    {
        parameters = default!;
        error = string.Empty;

        if (@operator == null)
        {
            return Fail("Operator instance is required.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "PatternType", out var patternParam, out error))
            return false;
        if (!TryReadStringValue(patternParam, DefaultPatternType, out var patternType) ||
            !ValidPatternTypes.Contains(patternType))
        {
            return Fail("PatternType must be Chessboard or CircleGrid.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "BoardWidth", out var widthParam, out error))
            return false;
        if (!TryReadStrictIntValue(widthParam, DefaultBoardWidth, out var boardWidth) ||
            boardWidth < MinBoardDimension || boardWidth > MaxBoardDimension)
        {
            return Fail($"BoardWidth must be between {MinBoardDimension} and {MaxBoardDimension}.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "BoardHeight", out var heightParam, out error))
            return false;
        if (!TryReadStrictIntValue(heightParam, DefaultBoardHeight, out var boardHeight) ||
            boardHeight < MinBoardDimension || boardHeight > MaxBoardDimension)
        {
            return Fail($"BoardHeight must be between {MinBoardDimension} and {MaxBoardDimension}.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "SquareSize", out var squareSizeParam, out error))
            return false;
        if (!TryReadStrictDoubleValue(squareSizeParam, DefaultSquareSize, out var squareSize) ||
            squareSize < MinSquareSize || squareSize > MaxSquareSize)
        {
            return Fail($"SquareSize must be finite and between {MinSquareSize} and {MaxSquareSize} mm.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "Mode", out var modeParam, out error))
            return false;
        if (!TryReadStringValue(modeParam, DefaultMode, out var mode) ||
            !ValidModes.Contains(mode))
        {
            return Fail("Mode must be SinglePair or FolderCalibration.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "LeftImageFolder", out var leftFolderParam, out error))
            return false;
        if (!TryReadStringValue(leftFolderParam, string.Empty, out var leftFolder))
        {
            return Fail("LeftImageFolder must be a valid string.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "RightImageFolder", out var rightFolderParam, out error))
            return false;
        if (!TryReadStringValue(rightFolderParam, string.Empty, out var rightFolder))
        {
            return Fail("RightImageFolder must be a valid string.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "CalibrationAssetId", out var assetIdParam, out error))
            return false;
        if (!TryReadStringValue(assetIdParam, string.Empty, out var calibrationAssetId))
        {
            return Fail("CalibrationAssetId must be a valid string.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "MinValidPairs", out var minPairsParam, out error))
            return false;
        if (!TryReadStrictIntValue(minPairsParam, DefaultMinValidPairs, out var minValidPairs) ||
            minValidPairs < MinValidPairsLowerBound || minValidPairs > MaxValidPairsUpperBound)
        {
            return Fail($"MinValidPairs must be between {MinValidPairsLowerBound} and {MaxValidPairsUpperBound}.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "ZeroDisparity", out var zeroDispParam, out error))
            return false;
        if (!TryReadStrictBoolValue(zeroDispParam, DefaultZeroDisparity, out var zeroDisparity))
        {
            return Fail("ZeroDisparity must be a valid boolean.", out error);
        }

        if (!TryGetUniqueParameter(@operator, "Alpha", out var alphaParam, out error))
            return false;
        if (!TryReadStrictDoubleValue(alphaParam, DefaultAlpha, out var alpha) ||
            !TryValidateAlphaPolicy(alpha, out error))
        {
            return Fail(string.IsNullOrEmpty(error) ? "Alpha must be finite and between -1.0 and 1.0." : error, out error);
        }

        var canonicalPattern = patternType.Equals("CircleGrid", StringComparison.OrdinalIgnoreCase)
            ? "CircleGrid"
            : "Chessboard";
        var canonicalMode = mode.Equals("FolderCalibration", StringComparison.OrdinalIgnoreCase)
            ? "FolderCalibration"
            : "SinglePair";

        parameters = new StereoCalibrationParameters(
            canonicalPattern,
            boardWidth,
            boardHeight,
            squareSize,
            canonicalMode,
            leftFolder,
            rightFolder,
            calibrationAssetId,
            minValidPairs,
            zeroDisparity,
            alpha);

        return true;
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSingleDeclaredPort(inputs, LeftImagePortName, out error)
            && TryNormalizeSingleDeclaredPort(inputs, RightImagePortName, out error);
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

    public static bool TryValidateAlphaPolicy(double alpha, out string error)
    {
        if (!double.IsFinite(alpha) || alpha < MinAlpha || alpha > MaxAlpha)
        {
            error = $"Alpha must be finite and between {MinAlpha:F1} and {MaxAlpha:F1}.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static string DescribeAlphaPolicy(double alpha)
    {
        if (alpha < 0.0)
            return "DefaultScaling";
        if (alpha == 0.0)
            return "CropToValidPixels";
        if (alpha >= 1.0)
            return "PreserveAllPixels";
        return "BalancedCropAndPreserve";
    }

    public static StereoPoint3F[] CreateObjectPoints(int boardWidth, int boardHeight, double squareSize)
    {
        var points = new StereoPoint3F[boardWidth * boardHeight];
        var index = 0;
        for (var y = 0; y < boardHeight; y++)
        {
            for (var x = 0; x < boardWidth; x++)
            {
                points[index++] = new StereoPoint3F((float)(x * squareSize), (float)(y * squareSize), 0f);
            }
        }

        return points;
    }

    public static bool TryCreateStereoFilePairs(
        IReadOnlyList<string> leftFiles,
        IReadOnlyList<string> rightFiles,
        out StereoImagePair[] pairs,
        out string error)
    {
        pairs = Array.Empty<StereoImagePair>();
        error = string.Empty;

        if (!TryIndexStereoFiles(leftFiles, "Left", out var leftIndex, out error) ||
            !TryIndexStereoFiles(rightFiles, "Right", out var rightIndex, out error))
        {
            return false;
        }

        var missingOnRight = leftIndex.Keys.Except(rightIndex.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var missingOnLeft = rightIndex.Keys.Except(leftIndex.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (missingOnRight.Length > 0 || missingOnLeft.Length > 0)
        {
            error = $"Stereo pair mismatch detected. Missing on right: {JoinKeys(missingOnRight)}. Missing on left: {JoinKeys(missingOnLeft)}.";
            return false;
        }

        pairs = leftIndex.Keys
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .Select(key => new StereoImagePair(key, leftIndex[key], rightIndex[key]))
            .ToArray();

        return true;
    }

    private static bool TryIndexStereoFiles(
        IReadOnlyList<string> files,
        string side,
        out Dictionary<string, string> index,
        out string error)
    {
        index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        foreach (var file in files)
        {
            var stableKey = CreateStablePairKey(Path.GetFileNameWithoutExtension(file));
            if (index.TryGetValue(stableKey, out var existing))
            {
                error = $"{side} folder contains duplicate stereo key '{stableKey}' from '{Path.GetFileName(existing)}' and '{Path.GetFileName(file)}'.";
                return false;
            }

            index[stableKey] = file;
        }

        return true;
    }

    public static string CreateStablePairKey(string? baseName)
    {
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return string.Empty;
        }

        var tokens = baseName
            .Split(new[] { '_', '-', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => !IsStereoSideToken(token))
            .Select(token => token.ToLowerInvariant())
            .ToArray();

        return tokens.Length == 0
            ? baseName.Trim().ToLowerInvariant()
            : string.Join("_", tokens);
    }

    public static bool IsStereoSideToken(string token)
    {
        return token.Equals("left", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("right", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("l", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("r", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("cam0", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("cam1", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("camera0", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("camera1", StringComparison.OrdinalIgnoreCase);
    }

    public static string JoinKeys(IReadOnlyList<string> keys)
    {
        return keys.Count == 0 ? "none" : string.Join(", ", keys.Take(10));
    }

    public static CalibrationQualityV2 EvaluateStereoCalibrationQuality(
        string patternType,
        int boardWidth,
        int boardHeight,
        double squareSize,
        int validPairs,
        int totalPairs,
        int minValidPairs,
        double stereoMeanError,
        double leftMeanError,
        double rightMeanError,
        double epipolarError,
        IReadOnlyList<double> leftPerViewErrors,
        IReadOnlyList<double> rightPerViewErrors,
        IReadOnlyList<string> pairKeys,
        IReadOnlyList<string>? failedPairKeys)
    {
        var diagnostics = new List<string>
        {
            $"PatternType={patternType}",
            $"Board={boardWidth}x{boardHeight}",
            $"SquareSize={squareSize.ToString("G17", CultureInfo.InvariantCulture)}",
            $"ValidPairs={validPairs}",
            $"TotalPairs={totalPairs}",
            $"FailedPairs={failedPairKeys?.Count ?? 0}",
            $"StereoRms={stereoMeanError:F4}",
            $"LeftMeanError={leftMeanError:F4}",
            $"RightMeanError={rightMeanError:F4}",
            $"EpipolarError={epipolarError:F4}"
        };

        if (failedPairKeys is { Count: > 0 })
        {
            diagnostics.Add($"Rejected samples: {JoinKeys(failedPairKeys)}");
        }

        var maxPerViewErrorLeft = ComputeMaxErrorPreservingNonFinite(leftPerViewErrors);
        var maxPerViewErrorRight = ComputeMaxErrorPreservingNonFinite(rightPerViewErrors);
        var maxPerViewError = (!double.IsFinite(maxPerViewErrorLeft) || !double.IsFinite(maxPerViewErrorRight))
            ? double.PositiveInfinity
            : Math.Max(maxPerViewErrorLeft, maxPerViewErrorRight);
        diagnostics.Add($"MaxPerViewError={maxPerViewError:F4}");

        var perViewOutliers = pairKeys
            .Select((key, index) =>
            {
                var leftErr = index < leftPerViewErrors.Count ? leftPerViewErrors[index] : double.PositiveInfinity;
                var rightErr = index < rightPerViewErrors.Count ? rightPerViewErrors[index] : double.PositiveInfinity;
                var combinedErr = (!double.IsFinite(leftErr) || leftErr < 0.0 ||
                                   !double.IsFinite(rightErr) || rightErr < 0.0)
                    ? double.PositiveInfinity
                    : Math.Max(leftErr, rightErr);
                return new
                {
                    Key = key,
                    Error = combinedErr
                };
            })
            .Where(item => !double.IsFinite(item.Error) || item.Error > PerViewErrorAcceptanceThreshold)
            .OrderByDescending(item => double.IsFinite(item.Error) ? item.Error : double.PositiveInfinity)
            .Take(10)
            .Select(item => $"{item.Key}={item.Error:F4}px")
            .ToArray();

        if (perViewOutliers.Length > 0)
        {
            diagnostics.Add($"Per-view outliers: {string.Join(", ", perViewOutliers)}");
        }

        var metricsAreValid =
            double.IsFinite(stereoMeanError) && stereoMeanError >= 0 &&
            double.IsFinite(leftMeanError) && leftMeanError >= 0 &&
            double.IsFinite(rightMeanError) && rightMeanError >= 0 &&
            double.IsFinite(maxPerViewError) && maxPerViewError >= 0 &&
            double.IsFinite(epipolarError) && epipolarError >= 0;

        var accepted =
            validPairs >= minValidPairs &&
            metricsAreValid &&
            stereoMeanError <= StereoMeanErrorAcceptanceThreshold &&
            Math.Max(leftMeanError, rightMeanError) <= CameraMeanErrorAcceptanceThreshold &&
            maxPerViewError <= PerViewErrorAcceptanceThreshold &&
            epipolarError <= EpipolarErrorAcceptanceThreshold;

        diagnostics.Add(accepted
            ? "Quality gate passed."
            : $"Quality gate failed. Thresholds: stereoMean<={StereoMeanErrorAcceptanceThreshold:F2}, cameraMean<={CameraMeanErrorAcceptanceThreshold:F2}, perView<={PerViewErrorAcceptanceThreshold:F2}, epipolar<={EpipolarErrorAcceptanceThreshold:F2}, minPairs>={minValidPairs}.");

        return new CalibrationQualityV2
        {
            Accepted = accepted,
            MeanError = stereoMeanError,
            MaxError = maxPerViewError,
            InlierCount = validPairs,
            TotalSampleCount = totalPairs,
            Diagnostics = diagnostics
        };
    }

    private static double ComputeMaxErrorPreservingNonFinite(IReadOnlyList<double> errors)
    {
        if (errors.Count == 0)
        {
            return 0.0;
        }

        var max = 0.0;
        for (var i = 0; i < errors.Count; i++)
        {
            var err = errors[i];
            if (!double.IsFinite(err) || err < 0.0)
            {
                return double.PositiveInfinity;
            }

            if (err > max)
            {
                max = err;
            }
        }

        return max;
    }

    public static IReadOnlyList<StereoLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = LargeCanvasBisectSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<StereoLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<StereoLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new StereoLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectRecursive(x1, y1, mx, my, maxSpan, output);
        BisectRecursive(mx, my, x2, y2, maxSpan, output);
    }

    private static bool TryGetUniqueParameter(
        Operator @operator,
        string paramName,
        out Parameter? parameter,
        out string error)
    {
        parameter = null;
        error = string.Empty;

        foreach (var candidate in @operator.Parameters)
        {
            if (!candidate.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (parameter is not null)
            {
                error = $"Duplicate parameter '{paramName}' detected.";
                return false;
            }

            parameter = candidate;
        }

        return true;
    }

    private static bool TryReadStringValue(Parameter? parameter, string defaultValue, out string value)
    {
        value = defaultValue;
        var raw = parameter?.Value;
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

    private static bool TryReadStrictBoolValue(Parameter? parameter, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = parameter?.Value;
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

        var text = raw is string s
            ? s
            : raw is JsonElement { ValueKind: JsonValueKind.String } js
                ? js.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return bool.TryParse(text.Trim(), out value);
    }

    private static bool TryReadStrictIntValue(Parameter? parameter, int defaultValue, out int value)
    {
        value = defaultValue;
        var raw = parameter?.Value;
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

        var text = raw is string s
            ? s
            : raw is JsonElement { ValueKind: JsonValueKind.String } js
                ? js.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryReadStrictDoubleValue(Parameter? parameter, double defaultValue, out double value)
    {
        value = defaultValue;
        var raw = parameter?.Value;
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
                js.GetString() is { } jText &&
                !string.IsNullOrWhiteSpace(jText) &&
                double.TryParse(jText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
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

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class StereoCalibrationImageContractProvider : IOperatorImageContractProvider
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
            : [StereoCalibrationCore.LeftImagePortName, StereoCalibrationCore.RightImagePortName];

        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Depth-safe conversion (Cv2.Split + BT.601 for 16S/64F) normalizes 1/3/4-channel stereo inputs to CV_8UC1 for corner detection.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution.",
            "Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for stereo calibration.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Stereo calibration does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F depths for 1, 3, and 4 channels on both LeftImage and RightImage.",
            "None",
            "Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution.",
            "Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
