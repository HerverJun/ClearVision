using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Calibration;

/// <summary>
/// 鱼眼标定纯托管核心辅助类（零 OpenCV 依赖，支持跨平台单元测试）。
/// 负责不依赖区域设置的参数校验、标定板三维点坐标生成、平面角点几何良态预检、
/// Kannala-Brandt 内参/畸变契约核验、病态视图索引解析、迭代 MAD / 单轮传统离群样本剔除编排以及质量门禁判定。
/// </summary>
internal static class FisheyeCalibrationCore
{
    internal const int MinValidFolderSamples = 12;
    internal const int MaxMadOutlierRounds = 4;
    internal const double MeanErrorAcceptanceThreshold = 0.35;
    internal const double MaxErrorAcceptanceThreshold = 0.60;
    internal const double LegacyOutlierThresholdScale = 1.8;
    internal const int KannalaBrandtCoefficientCount = 4;

    private static readonly Regex IllConditionedViewRegex = new(
        @"Ill-conditioned matrix for input array\s+(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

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

    internal static ValidationResult ValidateParameters(Operator @operator)
    {
        var patternType = ReadStringParam(@operator, "PatternType", "Chessboard");
        var mode = ReadStringParam(@operator, "Mode", "SingleImage");
        var detectorMode = ReadStringParam(@operator, "DetectorMode", "Auto");
        var outlierRejectionMode = ReadStringParam(@operator, "OutlierRejectionMode", "IterativeMad");

        if (!ValidPatternTypes.Contains(patternType))
        {
            return ValidationResult.Invalid("PatternType must be Chessboard, CircleGrid, or AsymmetricCircleGrid.");
        }

        if (!TryReadIntParam(@operator, "BoardWidth", 9, out var boardWidth) || boardWidth < 2 || boardWidth > 30)
        {
            return ValidationResult.Invalid("BoardWidth must be between 2 and 30.");
        }

        if (!TryReadIntParam(@operator, "BoardHeight", 6, out var boardHeight) || boardHeight < 2 || boardHeight > 30)
        {
            return ValidationResult.Invalid("BoardHeight must be between 2 and 30.");
        }

        if (!TryReadFiniteDoubleParam(@operator, "SquareSize", 25.0, out var squareSize) || squareSize <= 0 || squareSize > 1000)
        {
            return ValidationResult.Invalid("SquareSize must be between 0 and 1000 mm.");
        }

        if (!ValidModes.Contains(mode))
        {
            return ValidationResult.Invalid("Mode must be SingleImage or FolderCalibration.");
        }

        if (!ValidDetectorModes.Contains(detectorMode))
        {
            return ValidationResult.Invalid("DetectorMode must be Auto, SectorBasedSB, or Classic.");
        }

        if (!ValidOutlierRejectionModes.Contains(outlierRejectionMode))
        {
            return ValidationResult.Invalid("OutlierRejectionMode must be IterativeMad or SinglePassLegacy.");
        }

        return ValidationResult.Valid();
    }

    internal static bool TryReadIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var ji):
                value = ji;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    internal static bool TryReadFiniteDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return float.IsFinite(f);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case decimal dec:
                value = (double)dec;
                return true;
            case string s:
                if (double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return double.IsFinite(parsed);
                }

                value = default;
                return false;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     double.TryParse(je.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                try
                {
                    value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    return double.IsFinite(value);
                }
                catch
                {
                    value = default;
                    return false;
                }
        }
    }

    internal static (float X, float Y, float Z)[] CreateObjectPointCoordinates(
        string patternType,
        int boardWidth,
        int boardHeight,
        double squareSize)
    {
        if (boardWidth <= 0 || boardHeight <= 0 || !double.IsFinite(squareSize) || squareSize <= 0)
        {
            return Array.Empty<(float X, float Y, float Z)>();
        }

        var points = new (float X, float Y, float Z)[boardWidth * boardHeight];
        var isAsymmetricCircle = patternType.Equals("AsymmetricCircleGrid", StringComparison.OrdinalIgnoreCase);
        var index = 0;
        for (var y = 0; y < boardHeight; y++)
        {
            for (var x = 0; x < boardWidth; x++)
            {
                var px = isAsymmetricCircle
                    ? (2 * x + (y & 1)) * squareSize
                    : x * squareSize;
                points[index++] = ((float)px, (float)(y * squareSize), 0f);
            }
        }

        return points;
    }

    /// <summary>
    /// 预检单视图角点阵是否具备非退化二维展布（防止折叠/重复行角点导致 OpenCV InitExtrinsics 单应分解断言崩溃）。
    /// </summary>
    internal static bool IsWellConditionedPlanarView(
        IReadOnlyList<(float X, float Y)> imagePoints,
        int boardWidth,
        int boardHeight)
    {
        if (boardWidth < 2 || boardHeight < 2 || imagePoints == null || imagePoints.Count != boardWidth * boardHeight)
        {
            return false;
        }

        var minX = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var minY = float.PositiveInfinity;
        var maxY = float.NegativeInfinity;

        for (var i = 0; i < imagePoints.Count; i++)
        {
            var pt = imagePoints[i];
            if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y))
            {
                return false;
            }

            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        if ((maxX - minX) < 4.0f || (maxY - minY) < 4.0f)
        {
            return false;
        }

        var p00 = imagePoints[0];
        var p10 = imagePoints[boardWidth - 1];
        var p11 = imagePoints[(boardHeight * boardWidth) - 1];
        var p01 = imagePoints[(boardHeight - 1) * boardWidth];

        var doubleArea =
            ((double)p00.X * p10.Y - (double)p10.X * p00.Y) +
            ((double)p10.X * p11.Y - (double)p11.X * p10.Y) +
            ((double)p11.X * p01.Y - (double)p01.X * p11.Y) +
            ((double)p01.X * p00.Y - (double)p00.X * p01.Y);

        return double.IsFinite(doubleArea) && Math.Abs(doubleArea) >= 16.0;
    }

    /// <summary>
    /// 从 OpenCV cv::fisheye::calibrate (CALIB_CHECK_COND) 异常文本中提取触发病态雅可比矩阵的 0-based 视图索引。
    /// </summary>
    internal static bool TryExtractIllConditionedViewIndex(
        string? errorMessage,
        int sampleCount,
        out int viewIndex)
    {
        viewIndex = -1;
        if (string.IsNullOrWhiteSpace(errorMessage) || sampleCount <= 0)
        {
            return false;
        }

        var match = IllConditionedViewRegex.Match(errorMessage);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < 0 ||
            parsed >= sampleCount)
        {
            return false;
        }

        viewIndex = parsed;
        return true;
    }

    internal static bool ValidateSolvedIntrinsics(
        double[][]? cameraMatrix,
        double[]? distCoeffs,
        double meanError,
        double maxError,
        out string error)
    {
        if (cameraMatrix == null || cameraMatrix.Length != 3 ||
            cameraMatrix.Any(row => row == null || row.Length != 3))
        {
            error = "Fisheye calibration produced an invalid camera matrix shape.";
            return false;
        }

        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                if (!double.IsFinite(cameraMatrix[r][c]))
                {
                    error = "Fisheye calibration produced non-finite camera matrix parameters.";
                    return false;
                }
            }
        }

        if (cameraMatrix[0][0] <= 0 || cameraMatrix[1][1] <= 0)
        {
            error = "Fisheye calibration produced non-positive focal lengths.";
            return false;
        }

        if (distCoeffs == null || distCoeffs.Length != KannalaBrandtCoefficientCount)
        {
            error = $"Kannala-Brandt fisheye distortion requires exactly {KannalaBrandtCoefficientCount} coefficients.";
            return false;
        }

        for (var i = 0; i < distCoeffs.Length; i++)
        {
            if (!double.IsFinite(distCoeffs[i]))
            {
                error = "Fisheye calibration produced non-finite distortion coefficients.";
                return false;
            }
        }

        if (!double.IsFinite(meanError) || meanError < 0 || !double.IsFinite(maxError) || maxError < 0)
        {
            error = "Fisheye calibration produced non-finite reprojection error.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static FisheyeOutlierRejectionOutcome<TSample, TResult> RunOutlierRejection<TSample, TResult>(
        IReadOnlyList<TSample> initialSamples,
        TResult initialResult,
        IReadOnlyList<double> initialViewErrors,
        double initialMeanError,
        string outlierRejectionMode,
        Func<TSample, string> getSource,
        Func<IReadOnlyList<TSample>, FisheyeSolveAttempt<TResult>> trySolve,
        Action<int, string>? onRefinementFailed = null,
        int minKeepCount = MinValidFolderSamples,
        int maxMadRounds = MaxMadOutlierRounds)
    {
        var currentSamples = new List<TSample>(initialSamples);
        var currentResult = initialResult;
        var currentViewErrors = initialViewErrors;
        var currentMeanError = initialMeanError;
        var rejectedSources = new List<string>();

        if (outlierRejectionMode.Equals("SinglePassLegacy", StringComparison.OrdinalIgnoreCase))
        {
            var outlierThreshold = Math.Max(MaxErrorAcceptanceThreshold, currentMeanError * LegacyOutlierThresholdScale);
            var inlierSamples = new List<TSample>(currentSamples.Count);
            var roundOutliers = new List<string>();
            for (var i = 0; i < currentSamples.Count; i++)
            {
                var err = i < currentViewErrors.Count ? currentViewErrors[i] : double.PositiveInfinity;
                if (double.IsFinite(err) && err <= outlierThreshold)
                {
                    inlierSamples.Add(currentSamples[i]);
                }
                else
                {
                    roundOutliers.Add(getSource(currentSamples[i]));
                }
            }

            if (roundOutliers.Count > 0 && inlierSamples.Count >= minKeepCount)
            {
                var attempt = trySolve(inlierSamples);
                if (attempt.Success)
                {
                    currentSamples = inlierSamples;
                    currentResult = attempt.Result;
                    rejectedSources.AddRange(roundOutliers);
                }
                else
                {
                    onRefinementFailed?.Invoke(1, attempt.Error);
                }
            }

            return new FisheyeOutlierRejectionOutcome<TSample, TResult>(currentSamples, currentResult, rejectedSources);
        }

        for (var round = 0; round < maxMadRounds; round++)
        {
            var dropIndices = CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(
                currentViewErrors,
                minKeepCount);
            if (dropIndices.Count == 0)
            {
                break;
            }

            var dropSet = new HashSet<int>(dropIndices);
            var nextSamples = new List<TSample>(currentSamples.Count - dropSet.Count);
            var roundOutliers = new List<string>(dropSet.Count);
            for (var i = 0; i < currentSamples.Count; i++)
            {
                if (dropSet.Contains(i))
                {
                    roundOutliers.Add(getSource(currentSamples[i]));
                }
                else
                {
                    nextSamples.Add(currentSamples[i]);
                }
            }

            if (nextSamples.Count < minKeepCount)
            {
                break;
            }

            var attempt = trySolve(nextSamples);
            if (!attempt.Success)
            {
                onRefinementFailed?.Invoke(round + 1, attempt.Error);
                break;
            }

            currentSamples = nextSamples;
            currentResult = attempt.Result;
            currentViewErrors = attempt.ViewErrors;
            currentMeanError = attempt.MeanError;
            rejectedSources.AddRange(roundOutliers);
        }

        return new FisheyeOutlierRejectionOutcome<TSample, TResult>(currentSamples, currentResult, rejectedSources);
    }

    internal static (bool ReprojectionPassed, bool Accepted) EvaluateAcceptance(
        int validSampleCount,
        double meanError,
        double maxError,
        bool enableHealthGate,
        CameraCalibrationHealthReport health)
    {
        var reprojectionPassed =
            validSampleCount >= MinValidFolderSamples &&
            double.IsFinite(meanError) &&
            double.IsFinite(maxError) &&
            meanError <= MeanErrorAcceptanceThreshold &&
            maxError <= MaxErrorAcceptanceThreshold;
        var accepted = reprojectionPassed && (!enableHealthGate || health.HealthPassed);
        return (reprojectionPassed, accepted);
    }

    private static string ReadStringParam(Operator @operator, string paramName, string defaultValue)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        if (param?.Value == null)
        {
            return defaultValue;
        }

        if (param.Value is JsonElement je)
        {
            return je.ValueKind == JsonValueKind.String
                ? je.GetString() ?? defaultValue
                : je.ToString();
        }

        return param.Value.ToString() ?? defaultValue;
    }
}

internal readonly record struct FisheyeSolveAttempt<TResult>(
    bool Success,
    TResult Result,
    IReadOnlyList<double> ViewErrors,
    double MeanError,
    string Error);

internal sealed record FisheyeOutlierRejectionOutcome<TSample, TResult>(
    List<TSample> Samples,
    TResult Result,
    List<string> RejectedSources);
