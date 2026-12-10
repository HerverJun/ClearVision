namespace ClearVision.Product.Infrastructure.Calibration;

/// <summary>
/// 相机标定健康度判定阈值（覆盖率、四角覆盖与姿态倾角）。
/// </summary>
public sealed record CameraCalibrationHealthThresholds(
    double MinCoverageRatio = 0.75,
    int MinCornersCovered = 3,
    double MinMaxTiltDeg = 15.0);

/// <summary>
/// 相机标定几何覆盖与姿态多样性诊断结果。
/// </summary>
public sealed record CameraCalibrationHealthReport(
    double CoverageRatio,
    int CornersCovered,
    double MaxTiltDeg,
    double MeanTiltDeg,
    bool HasSufficientCornerCoverage,
    bool HasSufficientTiltDiversity,
    bool HealthPassed,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 纯托管相机标定鲁棒统计与健康度评估器（零 OpenCV 依赖，支持跨平台单元测试）。
/// </summary>
public static class CameraCalibrationHealthEvaluator
{
    public const int CoverageGridDimension = 4;
    public const double MadToSigmaFactor = 1.4826;
    public const double DefaultMadScale = 3.0;
    public const double DefaultMinMadThresholdPx = 0.20;
    public const int DefaultSubPixWindowRadius = 11;
    public const int MinSubPixWindowRadius = 3;
    public const int MaxSubPixWindowRadius = 15;

    public static readonly CameraCalibrationHealthThresholds DefaultThresholds = new();

    /// <summary>
    /// 基于中位数绝对偏差（MAD）从单轮视图误差中筛选本轮应剔除的离群视图索引。
    /// 当超阈值样本数超过可剔除配额时，优先剔除误差最大的视图，确保保留样本数不低于 <paramref name="minKeepCount"/>。
    /// </summary>
    public static IReadOnlyList<int> SelectOutlierIndicesByMad(
        IReadOnlyList<double> viewErrors,
        int minKeepCount,
        double madScale = DefaultMadScale,
        double minThresholdPx = DefaultMinMadThresholdPx)
    {
        if (viewErrors == null || viewErrors.Count == 0)
        {
            return Array.Empty<int>();
        }

        var maxCanDrop = Math.Max(0, viewErrors.Count - Math.Max(0, minKeepCount));
        if (maxCanDrop == 0)
        {
            return Array.Empty<int>();
        }

        var finiteValues = new List<double>(viewErrors.Count);
        for (var i = 0; i < viewErrors.Count; i++)
        {
            if (double.IsFinite(viewErrors[i]))
            {
                finiteValues.Add(viewErrors[i]);
            }
        }

        double threshold;
        if (finiteValues.Count == 0)
        {
            threshold = minThresholdPx;
        }
        else
        {
            var median = ComputeMedian(finiteValues);
            var absDeviations = new double[finiteValues.Count];
            for (var i = 0; i < finiteValues.Count; i++)
            {
                absDeviations[i] = Math.Abs(finiteValues[i] - median);
            }

            var mad = ComputeMedian(absDeviations);
            var robustSigma = MadToSigmaFactor * mad;
            threshold = Math.Max(minThresholdPx, median + madScale * robustSigma);
        }

        var candidates = new List<(double Score, int Index)>();
        for (var i = 0; i < viewErrors.Count; i++)
        {
            var err = viewErrors[i];
            if (!double.IsFinite(err))
            {
                candidates.Add((double.PositiveInfinity, i));
            }
            else if (err > threshold)
            {
                candidates.Add((err, i));
            }
        }

        if (candidates.Count == 0)
        {
            return Array.Empty<int>();
        }

        candidates.Sort((a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        var dropCount = Math.Min(candidates.Count, maxCanDrop);
        var result = new int[dropCount];
        for (var i = 0; i < dropCount; i++)
        {
            result[i] = candidates[i].Index;
        }

        Array.Sort(result);
        return result;
    }

    /// <summary>
    /// 按网格相邻角点像素间距的中位数自适应计算 CornerSubPix 半窗半径，防止小格距跨格拉偏或大格距受噪。
    /// </summary>
    public static int ComputeAdaptiveSubPixWindowRadius(
        IReadOnlyList<(float X, float Y)> corners,
        int boardWidth,
        int boardHeight)
    {
        if (corners == null || boardWidth < 2 || boardHeight < 2 || corners.Count != boardWidth * boardHeight)
        {
            return DefaultSubPixWindowRadius;
        }

        var spacings = new List<double>((boardWidth - 1) * boardHeight + boardWidth * (boardHeight - 1));
        for (var row = 0; row < boardHeight; row++)
        {
            for (var col = 0; col < boardWidth; col++)
            {
                var idx = row * boardWidth + col;
                var current = corners[idx];

                if (col + 1 < boardWidth)
                {
                    var right = corners[idx + 1];
                    var d = double.Hypot(right.X - current.X, right.Y - current.Y);
                    if (double.IsFinite(d) && d > 1e-3)
                    {
                        spacings.Add(d);
                    }
                }

                if (row + 1 < boardHeight)
                {
                    var down = corners[idx + boardWidth];
                    var d = double.Hypot(down.X - current.X, down.Y - current.Y);
                    if (double.IsFinite(d) && d > 1e-3)
                    {
                        spacings.Add(d);
                    }
                }
            }
        }

        if (spacings.Count == 0)
        {
            return DefaultSubPixWindowRadius;
        }

        var medianSpacing = ComputeMedian(spacings);
        var radius = (int)Math.Round(medianSpacing * 0.22, MidpointRounding.AwayFromZero);
        return Math.Clamp(radius, MinSubPixWindowRadius, MaxSubPixWindowRadius);
    }

    /// <summary>
    /// 由 Rodrigues 旋转向量 (rx, ry, rz) 直接计算标定板平面法向量相对相机光轴的倾角（度）。
    /// </summary>
    public static double ComputeTiltAngleDegreesFromRodrigues(double rx, double ry, double rz)
    {
        if (!double.IsFinite(rx) || !double.IsFinite(ry) || !double.IsFinite(rz))
        {
            return 0.0;
        }

        var theta = Math.Sqrt(rx * rx + ry * ry + rz * rz);
        if (theta < 1e-12)
        {
            return 0.0;
        }

        var kz = rz / theta;
        var r22 = Math.Cos(theta) + (1.0 - Math.Cos(theta)) * kz * kz;
        var clamped = Math.Clamp(Math.Abs(r22), 0.0, 1.0);
        return Math.Acos(clamped) * (180.0 / Math.PI);
    }

    /// <summary>
    /// 评估多视角标定样本的空间覆盖率（4x4 分区与四角覆盖）与姿态倾角多样性。
    /// </summary>
    public static CameraCalibrationHealthReport EvaluateHealth(
        IReadOnlyList<IReadOnlyList<(float X, float Y)>> viewCorners,
        IReadOnlyList<(double Rx, double Ry, double Rz)> rodriguesVectors,
        int imageWidth,
        int imageHeight,
        CameraCalibrationHealthThresholds? thresholds = null)
    {
        var gate = thresholds ?? DefaultThresholds;
        var warnings = new List<string>();

        var gridHits = new int[CoverageGridDimension, CoverageGridDimension];
        if (imageWidth > 0 && imageHeight > 0 && viewCorners != null)
        {
            for (var v = 0; v < viewCorners.Count; v++)
            {
                var pts = viewCorners[v];
                if (pts == null)
                {
                    continue;
                }

                for (var p = 0; p < pts.Count; p++)
                {
                    var (x, y) = pts[p];
                    if (!float.IsFinite(x) || !float.IsFinite(y))
                    {
                        continue;
                    }

                    var gx = Math.Clamp(
                        (int)Math.Floor((double)x / imageWidth * CoverageGridDimension),
                        0,
                        CoverageGridDimension - 1);
                    var gy = Math.Clamp(
                        (int)Math.Floor((double)y / imageHeight * CoverageGridDimension),
                        0,
                        CoverageGridDimension - 1);
                    gridHits[gy, gx]++;
                }
            }
        }

        var coveredCells = 0;
        for (var r = 0; r < CoverageGridDimension; r++)
        {
            for (var c = 0; c < CoverageGridDimension; c++)
            {
                if (gridHits[r, c] > 0)
                {
                    coveredCells++;
                }
            }
        }

        var totalCells = CoverageGridDimension * CoverageGridDimension;
        var coverageRatio = (double)coveredCells / totalCells;
        var last = CoverageGridDimension - 1;
        var cornersCovered =
            (gridHits[0, 0] > 0 ? 1 : 0) +
            (gridHits[0, last] > 0 ? 1 : 0) +
            (gridHits[last, 0] > 0 ? 1 : 0) +
            (gridHits[last, last] > 0 ? 1 : 0);

        double maxTilt = 0.0;
        double sumTilt = 0.0;
        var validPoseCount = 0;
        if (rodriguesVectors != null)
        {
            for (var i = 0; i < rodriguesVectors.Count; i++)
            {
                var (rx, ry, rz) = rodriguesVectors[i];
                if (!double.IsFinite(rx) || !double.IsFinite(ry) || !double.IsFinite(rz))
                {
                    continue;
                }

                var tilt = ComputeTiltAngleDegreesFromRodrigues(rx, ry, rz);
                if (tilt > maxTilt)
                {
                    maxTilt = tilt;
                }

                sumTilt += tilt;
                validPoseCount++;
            }
        }

        var meanTilt = validPoseCount > 0 ? sumTilt / validPoseCount : 0.0;
        var hasSufficientCoverage = coverageRatio >= gate.MinCoverageRatio && cornersCovered >= gate.MinCornersCovered;
        var hasSufficientTilt = maxTilt >= gate.MinMaxTiltDeg;

        if (coverageRatio < gate.MinCoverageRatio)
        {
            warnings.Add($"FOV coverage {coverageRatio * 100.0:F0}% is below recommended {gate.MinCoverageRatio * 100.0:F0}%; capture views closer to image edges.");
        }

        if (cornersCovered < gate.MinCornersCovered)
        {
            warnings.Add($"Only {cornersCovered}/4 image corners are covered (recommended >= {gate.MinCornersCovered}/4); radial distortion at borders may extrapolate poorly.");
        }

        if (!hasSufficientTilt)
        {
            warnings.Add($"Max board tilt angle {maxTilt:F1} deg is below recommended {gate.MinMaxTiltDeg:F1} deg; tilt the board 15-35 deg to decouple focal length and working distance.");
        }

        return new CameraCalibrationHealthReport(
            CoverageRatio: coverageRatio,
            CornersCovered: cornersCovered,
            MaxTiltDeg: maxTilt,
            MeanTiltDeg: meanTilt,
            HasSufficientCornerCoverage: hasSufficientCoverage,
            HasSufficientTiltDiversity: hasSufficientTilt,
            HealthPassed: hasSufficientCoverage && hasSufficientTilt,
            Warnings: warnings);
    }

    /// <summary>
    /// 在 Auto 模式下根据视场覆盖度自动决定是否锁定高阶径向项 k3，避免边缘覆盖不足导致畸变多项式翘尾。
    /// </summary>
    public static string ResolveEffectiveDistortionProfile(
        string requestedProfile,
        CameraCalibrationHealthReport? health)
    {
        if (string.IsNullOrWhiteSpace(requestedProfile) ||
            requestedProfile.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (health != null && !health.HasSufficientCornerCoverage)
            {
                return "Standard4_FixK3";
            }

            return "Standard5";
        }

        if (requestedProfile.Equals("Standard4_FixK3", StringComparison.OrdinalIgnoreCase))
        {
            return "Standard4_FixK3";
        }

        if (requestedProfile.Equals("Rational8", StringComparison.OrdinalIgnoreCase))
        {
            return "Rational8";
        }

        return "Standard5";
    }

    /// <summary>
    /// 将 OpenCV CalibrateCamera 输出的畸变向量按生效畸变配置归一化为契约长度：
    /// OpenCV 启用 CALIB_RATIONAL_MODEL 时默认分配 14 维（末尾 6 维为未启用的薄棱镜/倾斜传感器零填充），
    /// 此处统一裁剪为对应模型的规范长度（Rational8 -> 8 维，Standard4_FixK3 / Standard5 -> 5 维）。
    /// </summary>
    public static double[] NormalizeDistortionCoefficients(
        double[]? rawCoefficients,
        string effectiveProfile)
    {
        if (rawCoefficients == null || rawCoefficients.Length == 0)
        {
            return Array.Empty<double>();
        }

        if (string.Equals(effectiveProfile, "Rational8", StringComparison.OrdinalIgnoreCase))
        {
            var targetLen = Math.Min(8, rawCoefficients.Length);
            var copy = new double[targetLen];
            Array.Copy(rawCoefficients, copy, targetLen);
            return copy;
        }

        var stdLen = Math.Min(5, rawCoefficients.Length);
        var stdCopy = new double[stdLen];
        Array.Copy(rawCoefficients, stdCopy, stdLen);
        if (string.Equals(effectiveProfile, "Standard4_FixK3", StringComparison.OrdinalIgnoreCase) && stdLen >= 5)
        {
            stdCopy[4] = 0.0;
        }

        return stdCopy;
    }

    internal static double ComputeMedian(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return 0.0;
        }

        var copy = new double[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            copy[i] = values[i];
        }

        Array.Sort(copy);
        var mid = copy.Length / 2;
        return (copy.Length & 1) == 1
            ? copy[mid]
            : (copy[mid - 1] + copy[mid]) * 0.5;
    }
}
