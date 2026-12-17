using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Calibration;

internal sealed record NPointResolvedParameters(
    NPointCalibrationMode Mode,
    bool UseRansac,
    NPointCalibrationOptions Options,
    string CalibrationAssetId,
    IReadOnlyList<NPointCalibrationPointPair> PointPairs);

/// <summary>
/// N 点标定纯托管核心逻辑（零 OpenCV 原生依赖，支持 Linux/Windows 跨平台单元测试）：
/// 负责文化无关严格参数解析（含条件参数分支隔离）、点对集合严格解析（Enabled 过滤与畸形样本失败关闭）、
/// 二维仿射非共线与单应四点射影一般位置（General Position）校验、Hartley 归一化单应矩阵条件数/视平线手性校验、
/// 非 RANSAC 闭式中心化双精度仿射最小二乘求解、无溢出 RMS/Mean/Max 误差统计及 OpenCV XY_SHIFT=16 安全绘图裁剪。
/// </summary>
internal static class NPointCalibrationCore
{
    public const string DefaultMode = "Affine", DefaultCalibrationUnit = "mm";
    public const bool DefaultUseRansac = true;
    public const double DefaultRansacReprojectionThreshold = 3.0, MinRansacReprojectionThreshold = 1e-6, MaxRansacReprojectionThreshold = 100000.0;
    public const int DefaultRansacMaxIterations = 3000, MinRansacMaxIterations = 1, MaxRansacMaxIterations = 100000;
    public const double DefaultRansacConfidence = 0.995, MinRansacConfidence = 0.001, MaxRansacConfidence = 0.999999;
    public const double DefaultMaxAcceptedReprojectionError = 3.0, MinMaxAcceptedReprojectionError = 0.0, MaxMaxAcceptedReprojectionError = 100000.0;
    public const int DefaultMinInlierCount = 0, MinMinInlierCount = 0, MaxMinInlierCount = 1000000;
    public const double DefaultMinInlierRatio = 0.5, MinMinInlierRatio = 0.0, MaxMinInlierRatio = 1.0;

    public const double MinPointDistance = 1e-6, MinMatrixDeterminant = 1e-12;
    public const double MaxAffineConditionNumber = 1e6, MaxNormalizedHomographyConditionNumber = 1e6;
    public const double MinNormalizedHomographyDetRatio = 1e-9, MaxIsotropicAnisotropy = 0.02;
    public const int MaxSafeOpenCvDrawCoord = 16384, DefaultDrawViewportMargin = 64;

    private const int SafeDrawHeadroom = 64;
    private const double HorizonWeightEpsilon = 1e-12, RelativeHorizonWeightEpsilon = 1e-9, OutlierNonProjectableFallbackCap = 1e12;

    public static int GetRequiredPointCount(NPointCalibrationMode mode) =>
        mode == NPointCalibrationMode.Perspective ? 4 : 3;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveParameters(@operator, inputs: null, requirePointPairs: false, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        Dictionary<string, object>? inputs,
        bool requirePointPairs,
        out NPointResolvedParameters resolved,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        resolved = null!;
        error = string.Empty;

        if (!TryResolveMode(FindRawParameter(@operator, "CalibrationMode"), out var calibrationMode, out var modeDisplay))
            return Fail("CalibrationMode must be Affine or Perspective.", out error);

        var requiredCount = GetRequiredPointCount(calibrationMode);
        if (!TryReadStrictBoolParam(@operator, "UseRansac", DefaultUseRansac, out var useRansac))
            return Fail("UseRansac must be a valid boolean.", out error);

        if (!TryReadStrictDoubleParam(@operator, "MaxAcceptedReprojectionError", DefaultMaxAcceptedReprojectionError, out var maxAcceptedError) ||
            maxAcceptedError is < MinMaxAcceptedReprojectionError or > MaxMaxAcceptedReprojectionError)
            return Fail("MaxAcceptedReprojectionError must be a finite number between 0 and 100000.", out error);

        if (!TryReadNonEmptyStringParam(@operator, "CalibrationUnit", DefaultCalibrationUnit, out var calibrationUnit))
            return Fail("CalibrationUnit must not be empty.", out error);

        if (!TryReadOptionalStringParam(@operator, "CalibrationAssetId", out var calibrationAssetId))
            return Fail("CalibrationAssetId must be a string.", out error);

        var ransacThreshold = DefaultRansacReprojectionThreshold;
        var ransacMaxIterations = DefaultRansacMaxIterations;
        var ransacConfidence = DefaultRansacConfidence;
        var minInlierCount = requiredCount;
        var minInlierRatio = 1.0;

        if (useRansac)
        {
            if (!TryReadStrictDoubleParam(@operator, "RansacReprojectionThreshold", DefaultRansacReprojectionThreshold, out ransacThreshold) ||
                ransacThreshold is < MinRansacReprojectionThreshold or > MaxRansacReprojectionThreshold)
                return Fail("RansacReprojectionThreshold must be a finite number within [0.000001, 100000].", out error);

            if (!TryReadStrictIntParam(@operator, "RansacMaxIterations", DefaultRansacMaxIterations, out ransacMaxIterations) ||
                ransacMaxIterations is < MinRansacMaxIterations or > MaxRansacMaxIterations)
                return Fail("RansacMaxIterations must be an integer within [1, 100000].", out error);

            if (!TryReadStrictDoubleParam(@operator, "RansacConfidence", DefaultRansacConfidence, out ransacConfidence) ||
                ransacConfidence is < MinRansacConfidence or > MaxRansacConfidence)
                return Fail("RansacConfidence must be a finite number within [0.001, 0.999999].", out error);

            if (!TryReadStrictIntParam(@operator, "MinInlierCount", DefaultMinInlierCount, out var configuredMinInliers) ||
                configuredMinInliers is < MinMinInlierCount or > MaxMinInlierCount)
                return Fail("MinInlierCount must be an integer within [0, 1000000].", out error);

            minInlierCount = configuredMinInliers <= 0 ? requiredCount : configuredMinInliers;

            if (!TryReadStrictDoubleParam(@operator, "MinInlierRatio", DefaultMinInlierRatio, out minInlierRatio) ||
                minInlierRatio is < MinMinInlierRatio or > MaxMinInlierRatio)
                return Fail("MinInlierRatio must be a finite number between 0 and 1.", out error);
        }

        var options = new NPointCalibrationOptions(
            ransacThreshold, ransacMaxIterations, ransacConfidence, maxAcceptedError,
            minInlierCount, minInlierRatio, calibrationUnit, "NPointCalibrationOperator",
            GeneratedAtUtc: null, UseRansac: useRansac);

        var pointPairsRaw = ResolvePointPairsRaw(@operator, inputs);
        if (!requirePointPairs && IsPointPairsRawEmpty(pointPairsRaw))
        {
            resolved = new NPointResolvedParameters(
                calibrationMode, useRansac, options, calibrationAssetId, Array.Empty<NPointCalibrationPointPair>());
            return true;
        }

        if (!TryParsePointPairs(pointPairsRaw, out var pointPairs, out var parseError) || pointPairs.Count == 0)
            return Fail(string.IsNullOrWhiteSpace(parseError) ? "PointPairs is required and must be valid JSON or list data." : parseError, out error);

        if (pointPairs.Count < requiredCount)
            return Fail($"{modeDisplay} mode requires at least {requiredCount} point pairs.", out error);

        if (!TryValidatePointCorrespondences(pointPairs, calibrationMode, out var geometryError))
            return Fail(geometryError ?? "PointPairs geometry is invalid.", out error);

        resolved = new NPointResolvedParameters(calibrationMode, useRansac, options, calibrationAssetId, pointPairs);
        return true;
    }

    public static bool TryValidateSolverOptions(NPointCalibrationOptions? options, out string? error)
    {
        error = null;
        if (options is null) { error = "NPoint calibration options must not be null."; return false; }

        if (options.UseRansac)
        {
            if (options.RansacReprojectionThreshold <= 0 || !double.IsFinite(options.RansacReprojectionThreshold))
            { error = "RansacReprojectionThreshold must be a positive finite number."; return false; }
            if (options.RansacMaxIterations < 1)
            { error = "RansacMaxIterations must be at least 1."; return false; }
            if (options.RansacConfidence <= 0 || options.RansacConfidence >= 1 || !double.IsFinite(options.RansacConfidence))
            { error = "RansacConfidence must be greater than 0 and less than 1."; return false; }
            if (options.MinInlierRatio < 0 || options.MinInlierRatio > 1 || !double.IsFinite(options.MinInlierRatio))
            { error = "MinInlierRatio must be between 0 and 1."; return false; }
            if (options.MinInlierCount < 0)
            { error = "MinInlierCount must be non-negative."; return false; }
        }

        if (options.MaxAcceptedReprojectionError < 0 || !double.IsFinite(options.MaxAcceptedReprojectionError))
        { error = "MaxAcceptedReprojectionError must be a non-negative finite number."; return false; }
        if (string.IsNullOrWhiteSpace(options.CalibrationUnit))
        { error = "CalibrationUnit must not be empty."; return false; }

        return true;
    }

    public static bool TryResolveMode(object? raw, out NPointCalibrationMode mode, out string canonicalName)
    {
        mode = NPointCalibrationMode.Affine;
        canonicalName = DefaultMode;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) return true;

        var text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (trimmed.Equals("Affine", StringComparison.OrdinalIgnoreCase))
        { mode = NPointCalibrationMode.Affine; canonicalName = "Affine"; return true; }
        if (trimmed.Equals("Perspective", StringComparison.OrdinalIgnoreCase))
        { mode = NPointCalibrationMode.Perspective; canonicalName = "Perspective"; return true; }
        return false;
    }

    public static object? ResolvePointPairsRaw(Operator @operator, Dictionary<string, object>? inputs)
    {
        if (inputs != null)
        {
            foreach (var (key, value) in inputs)
                if (key.Equals("PointPairs", StringComparison.OrdinalIgnoreCase) && value != null)
                    return value;
        }

        return FindRawParameter(@operator, "PointPairs");
    }

    public static bool IsPointPairsRawEmpty(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } ||
        (raw is string text && string.IsNullOrWhiteSpace(text));

    public static bool TryParsePointPairs(object? raw, out List<NPointCalibrationPointPair> pointPairs, out string error)
    {
        pointPairs = new List<NPointCalibrationPointPair>();
        error = string.Empty;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
            return Fail("PointPairs is required and must be valid JSON or list data.", out error);

        if (raw is string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Fail("PointPairs is required and must be valid JSON or list data.", out error);
            try
            {
                using var doc = JsonDocument.Parse(text);
                return TryParseJsonPointPairsArray(doc.RootElement, pointPairs, out error);
            }
            catch (JsonException)
            {
                return Fail("PointPairs is not valid JSON/list format.", out error);
            }
        }

        if (raw is JsonElement jsonElement)
            return TryParseJsonPointPairsArray(jsonElement, pointPairs, out error);

        if (raw is IEnumerable enumerable)
        {
            var index = 0;
            foreach (var item in enumerable)
            {
                if (!TryParseSinglePointPairItem(item, index, out var pair, out var skippedDisabled, out error))
                { pointPairs.Clear(); return false; }
                if (!skippedDisabled) pointPairs.Add(pair);
                index++;
            }

            return pointPairs.Count > 0 || Fail("PointPairs contains no enabled valid point pairs.", out error);
        }

        return Fail("PointPairs is not valid JSON/list format.", out error);
    }

    public static bool TryValidatePointCorrespondences(
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        NPointCalibrationMode mode,
        out string? error)
    {
        error = null;
        if (pointPairs is null) { error = "PointPairs is required."; return false; }
        var requiredCount = GetRequiredPointCount(mode);
        if (pointPairs.Count < requiredCount)
        { error = $"{mode} mode requires at least {requiredCount} point pairs."; return false; }

        var srcPoints = new Position[pointPairs.Count];
        var dstPoints = new Position[pointPairs.Count];
        for (var i = 0; i < pointPairs.Count; i++)
        {
            srcPoints[i] = pointPairs[i].ImagePoint;
            dstPoints[i] = pointPairs[i].WorldPoint;
        }

        if (!TryValidatePointSet(srcPoints, requiredCount, "ImagePoint", out error)) return false;
        if (!TryValidatePointSet(dstPoints, requiredCount, "WorldPoint", out error)) return false;
        return mode != NPointCalibrationMode.Perspective || TryValidatePairedProjectiveBasis(srcPoints, dstPoints, out error);
    }

    public static bool TryValidatePointSet(
        IReadOnlyList<Position> points,
        int requiredCount,
        string pointName,
        out string? error)
    {
        error = null;
        if (points is null || points.Count < requiredCount)
        { error = $"{pointName} requires at least {requiredCount} points."; return false; }

        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            { error = $"{pointName} contains non-finite values."; return false; }
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        double spanX = maxX - minX, spanY = maxY - minY;
        if (!double.IsFinite(spanX) || !double.IsFinite(spanY))
        { error = $"{pointName} coordinate span overflows finite bounds."; return false; }

        for (var i = 0; i < points.Count; i++)
        {
            var pi = points[i];
            var magI = Math.Max(Math.Abs(pi.X), Math.Abs(pi.Y));
            for (var j = i + 1; j < points.Count; j++)
            {
                var pj = points[j];
                var pairMagnitude = Math.Max(magI, Math.Max(Math.Abs(pj.X), Math.Abs(pj.Y)));
                var minDuplicateDistance = Math.Max(MinPointDistance, pairMagnitude * 1e-11);
                if (double.Hypot(pi.X - pj.X, pi.Y - pj.Y) <= minDuplicateDistance)
                { error = $"{pointName} contains duplicate or near-duplicate points."; return false; }
            }
        }

        if (!HasNonDegenerateTriangle(points))
        { error = $"{pointName} is geometrically degenerate (nearly collinear)."; return false; }

        if (requiredCount >= 4 && !HasProjectiveFourPointBasis(points))
        { error = $"{pointName} is projectively degenerate (no four points in general position; three or more points are collinear)."; return false; }

        return true;
    }

    public static bool TryValidatePairedProjectiveBasis(
        IReadOnlyList<Position> srcPoints,
        IReadOnlyList<Position> dstPoints,
        out string? error)
    {
        error = null;
        if (srcPoints is null || dstPoints is null || srcPoints.Count != dstPoints.Count || srcPoints.Count < 4)
        { error = "Perspective mode requires at least 4 matched point pairs."; return false; }

        var candidateIndices = SelectCandidateBasisIndices(srcPoints, dstPoints, maxCandidates: 36);

        for (var a = 0; a < candidateIndices.Count - 3; a++)
        {
            var i = candidateIndices[a];
            for (var b = a + 1; b < candidateIndices.Count - 2; b++)
            {
                var j = candidateIndices[b];
                for (var c = b + 1; c < candidateIndices.Count - 1; c++)
                {
                    var k = candidateIndices[c];
                    if (!IsTriangleNonDegenerate(srcPoints[i], srcPoints[j], srcPoints[k]) ||
                        !IsTriangleNonDegenerate(dstPoints[i], dstPoints[j], dstPoints[k]))
                        continue;

                    for (var d = c + 1; d < candidateIndices.Count; d++)
                    {
                        var l = candidateIndices[d];
                        if (IsRemainingQuadTrianglesNonDegenerate(srcPoints, i, j, k, l) &&
                            IsRemainingQuadTrianglesNonDegenerate(dstPoints, i, j, k, l))
                            return true;
                    }
                }
            }
        }

        error = "PointPairs is projectively degenerate (no four corresponding pairs in joint general position).";
        return false;
    }

    public static bool TryValidateInlierGeometry(
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        IReadOnlyList<bool> inlierFlags,
        NPointCalibrationMode mode,
        out string? error)
    {
        error = null;
        var requiredCount = GetRequiredPointCount(mode);
        if (pointPairs is null || inlierFlags is null || pointPairs.Count != inlierFlags.Count)
        { error = "Inlier mask length does not match point pair count."; return false; }

        var inlierPairs = new List<NPointCalibrationPointPair>(pointPairs.Count);
        for (var i = 0; i < pointPairs.Count; i++)
            if (inlierFlags[i]) inlierPairs.Add(pointPairs[i]);

        if (inlierPairs.Count < requiredCount)
        {
            error = mode == NPointCalibrationMode.Perspective
                ? "Homography estimation failed because inliers are insufficient."
                : "Affine estimation failed because inliers are insufficient.";
            return false;
        }

        return TryValidatePointCorrespondences(inlierPairs, mode, out error);
    }

    public static bool TrySolveAffineLeastSquares(
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        out double[][] matrix,
        out string error)
    {
        matrix = Array.Empty<double[]>();
        error = string.Empty;
        if (pointPairs is null || pointPairs.Count < 3)
            return Fail("Affine mode requires at least 3 point pairs.", out error);
        if (!TryValidatePointCorrespondences(pointPairs, NPointCalibrationMode.Affine, out var geoError))
            return Fail(geoError ?? "Affine point correspondences are degenerate.", out error);

        var n = pointPairs.Count;
        double meanSrcX = 0.0, meanSrcY = 0.0, meanDstX = 0.0, meanDstY = 0.0;
        for (var i = 0; i < n; i++)
        {
            meanSrcX += pointPairs[i].ImagePoint.X;
            meanSrcY += pointPairs[i].ImagePoint.Y;
            meanDstX += pointPairs[i].WorldPoint.X;
            meanDstY += pointPairs[i].WorldPoint.Y;
        }
        meanSrcX /= n; meanSrcY /= n; meanDstX /= n; meanDstY /= n;

        var srcScaleSum = 0.0;
        for (var i = 0; i < n; i++)
            srcScaleSum += double.Hypot(pointPairs[i].ImagePoint.X - meanSrcX, pointPairs[i].ImagePoint.Y - meanSrcY);

        var srcScale = srcScaleSum / n;
        if (!double.IsFinite(srcScale) || srcScale <= 1e-12)
            return Fail("ImagePoint is geometrically degenerate (nearly collinear).", out error);

        double sxx = 0.0, sxy = 0.0, syy = 0.0, sxX = 0.0, syX = 0.0, sxY = 0.0, syY = 0.0;
        for (var i = 0; i < n; i++)
        {
            var ux = (pointPairs[i].ImagePoint.X - meanSrcX) / srcScale;
            var uy = (pointPairs[i].ImagePoint.Y - meanSrcY) / srcScale;
            var vx = pointPairs[i].WorldPoint.X - meanDstX;
            var vy = pointPairs[i].WorldPoint.Y - meanDstY;
            sxx += ux * ux; sxy += ux * uy; syy += uy * uy;
            sxX += ux * vx; syX += uy * vx; sxY += ux * vy; syY += uy * vy;
        }

        var detNormal = (sxx * syy) - (sxy * sxy);
        if (!double.IsFinite(detNormal) || detNormal <= 1e-15 * Math.Max(1.0, (sxx + syy) * (sxx + syy)))
            return Fail("ImagePoint normal matrix is singular or nearly collinear.", out error);

        var a00 = ((syy * sxX) - (sxy * syX)) / (detNormal * srcScale);
        var a01 = ((sxx * syX) - (sxy * sxX)) / (detNormal * srcScale);
        var a10 = ((syy * sxY) - (sxy * syY)) / (detNormal * srcScale);
        var a11 = ((sxx * syY) - (sxy * sxY)) / (detNormal * srcScale);
        var tx = meanDstX - (a00 * meanSrcX) - (a01 * meanSrcY);
        var ty = meanDstY - (a10 * meanSrcX) - (a11 * meanSrcY);

        var candidate = new[] { new[] { a00, a01, tx }, new[] { a10, a11, ty } };
        if (!CalibrationBundleV2Helpers.IsFiniteMatrix(candidate))
            return Fail("Estimated affine transform contains invalid values.", out error);

        matrix = candidate;
        return true;
    }

    public static bool TryValidateAffineMatrix(
        IReadOnlyList<double[]>? matrix,
        out double pixelSizeX,
        out double pixelSizeY,
        out double? pixelSize,
        out double conditionNumber,
        out string error)
    {
        pixelSizeX = 0.0; pixelSizeY = 0.0; pixelSize = null;
        conditionNumber = double.PositiveInfinity; error = string.Empty;

        if (matrix is null || matrix.Count != 2 || matrix[0] is null || matrix[1] is null ||
            matrix[0].Length != 3 || matrix[1].Length != 3)
            return Fail("Failed to estimate a valid affine transform.", out error);

        for (var r = 0; r < 2; r++)
            for (var c = 0; c < 3; c++)
                if (!double.IsFinite(matrix[r][c]))
                    return Fail("Estimated affine transform contains invalid values.", out error);

        double a = matrix[0][0], b = matrix[0][1], d = matrix[1][0], e = matrix[1][1];
        var det = (a * e) - (b * d);
        if (!double.IsFinite(det) || Math.Abs(det) <= MinMatrixDeterminant || !double.IsFinite(1.0 / det))
            return Fail("Estimated affine transform is singular or non-invertible.", out error);

        // Kahan 2x2 exact singular values without squaring overflow
        var u = 0.5 * double.Hypot(a + e, b - d);
        var v = 0.5 * double.Hypot(a - e, b + d);
        double sigmaMax = u + v, sigmaMin = Math.Abs(u - v);
        if (!double.IsFinite(sigmaMax) || !double.IsFinite(sigmaMin) || sigmaMin <= 0.0)
            return Fail("Estimated affine transform is singular.", out error);

        conditionNumber = sigmaMax / sigmaMin;
        if (!double.IsFinite(conditionNumber) || conditionNumber > MaxAffineConditionNumber)
            return Fail("Estimated affine transform is ill-conditioned (nearly singular).", out error);

        pixelSizeX = double.Hypot(a, d);
        pixelSizeY = double.Hypot(b, e);
        if (pixelSizeX > 0.0 && pixelSizeY > 0.0)
        {
            var anisotropy = Math.Abs(pixelSizeX - pixelSizeY) / Math.Max(pixelSizeX, pixelSizeY);
            if (anisotropy <= MaxIsotropicAnisotropy) pixelSize = (pixelSizeX + pixelSizeY) * 0.5;
        }
        return true;
    }

    public static bool TryValidateHomographyMatrix(
        IReadOnlyList<double[]>? matrix,
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        IReadOnlyList<bool> inlierFlags,
        out double normalizedConditionNumber,
        out string error)
    {
        normalizedConditionNumber = double.PositiveInfinity;
        error = string.Empty;

        if (matrix is null || matrix.Count != 3 ||
            matrix[0] is null || matrix[1] is null || matrix[2] is null ||
            matrix[0].Length != 3 || matrix[1].Length != 3 || matrix[2].Length != 3)
            return Fail("Failed to estimate a valid homography.", out error);

        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
                if (!double.IsFinite(matrix[r][c]))
                    return Fail("Estimated homography contains invalid values.", out error);

        var det = ComputeDeterminant3x3(matrix);
        if (!double.IsFinite(det) || Math.Abs(det) <= MinMatrixDeterminant || !double.IsFinite(1.0 / det))
            return Fail("Estimated homography is singular.", out error);

        if (!TryValidateInlierGeometry(pointPairs, inlierFlags, NPointCalibrationMode.Perspective, out var inlierError))
            return Fail(inlierError ?? "Homography inlier set is projectively degenerate.", out error);

        var row2Norm = Math.Max(1.0, Math.Sqrt(
            (matrix[2][0] * matrix[2][0]) + (matrix[2][1] * matrix[2][1]) + (matrix[2][2] * matrix[2][2])));
        var minWeightAbs = Math.Max(HorizonWeightEpsilon, RelativeHorizonWeightEpsilon * row2Norm);

        int expectedSign = 0, inlierCount = 0;
        double meanSrcX = 0.0, meanSrcY = 0.0, meanDstX = 0.0, meanDstY = 0.0;
        for (var i = 0; i < pointPairs.Count; i++)
        {
            if (!inlierFlags[i]) continue;
            var src = pointPairs[i].ImagePoint;
            var dst = pointPairs[i].WorldPoint;
            var w = (matrix[2][0] * src.X) + (matrix[2][1] * src.Y) + matrix[2][2];
            if (!double.IsFinite(w) || Math.Abs(w) <= minWeightAbs)
                return Fail("Estimated homography maps inliers onto the perspective horizon (singular projection).", out error);

            var sign = w > 0.0 ? 1 : -1;
            if (expectedSign == 0) expectedSign = sign;
            else if (sign != expectedSign)
                return Fail("Estimated homography flips orientation across the perspective horizon on inliers.", out error);

            inlierCount++;
            meanSrcX += src.X; meanSrcY += src.Y; meanDstX += dst.X; meanDstY += dst.Y;
        }

        if (inlierCount < 4)
            return Fail("Homography estimation failed because inliers are insufficient.", out error);

        meanSrcX /= inlierCount; meanSrcY /= inlierCount; meanDstX /= inlierCount; meanDstY /= inlierCount;
        double srcDistSum = 0.0, dstDistSum = 0.0;
        for (var i = 0; i < pointPairs.Count; i++)
        {
            if (!inlierFlags[i]) continue;
            srcDistSum += double.Hypot(pointPairs[i].ImagePoint.X - meanSrcX, pointPairs[i].ImagePoint.Y - meanSrcY);
            dstDistSum += double.Hypot(pointPairs[i].WorldPoint.X - meanDstX, pointPairs[i].WorldPoint.Y - meanDstY);
        }

        var srcScale = (srcDistSum / inlierCount) / Math.Sqrt(2.0);
        var dstScale = (dstDistSum / inlierCount) / Math.Sqrt(2.0);
        if (!double.IsFinite(srcScale) || !double.IsFinite(dstScale) || srcScale <= 1e-12 || dstScale <= 1e-12)
            return Fail("Homography inlier point distribution scale is degenerate.", out error);

        // Hartley-normalized dimensionless homography: H_tilde = T_dst * H * T_src^{-1}
        var hSrc = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            hSrc[r, 0] = matrix[r][0] * srcScale;
            hSrc[r, 1] = matrix[r][1] * srcScale;
            hSrc[r, 2] = (matrix[r][0] * meanSrcX) + (matrix[r][1] * meanSrcY) + matrix[r][2];
        }

        var hNorm = new double[3, 3];
        var invDstScale = 1.0 / dstScale;
        for (var c = 0; c < 3; c++)
        {
            hNorm[0, c] = (hSrc[0, c] - (meanDstX * hSrc[2, c])) * invDstScale;
            hNorm[1, c] = (hSrc[1, c] - (meanDstY * hSrc[2, c])) * invDstScale;
            hNorm[2, c] = hSrc[2, c];
        }

        var frobSq = 0.0;
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                if (!double.IsFinite(hNorm[r, c]))
                    return Fail("Normalized homography contains non-finite values.", out error);
                frobSq += hNorm[r, c] * hNorm[r, c];
            }
        }

        var frobNorm = Math.Sqrt(frobSq);
        if (!double.IsFinite(frobNorm) || frobNorm <= 0.0)
            return Fail("Estimated homography is singular.", out error);

        var hUnit = new[]
        {
            new[] { hNorm[0, 0] / frobNorm, hNorm[0, 1] / frobNorm, hNorm[0, 2] / frobNorm },
            new[] { hNorm[1, 0] / frobNorm, hNorm[1, 1] / frobNorm, hNorm[1, 2] / frobNorm },
            new[] { hNorm[2, 0] / frobNorm, hNorm[2, 1] / frobNorm, hNorm[2, 2] / frobNorm }
        };

        var unitDetAbs = Math.Abs(ComputeDeterminant3x3(hUnit));
        if (!double.IsFinite(unitDetAbs) || unitDetAbs <= MinNormalizedHomographyDetRatio)
            return Fail("Estimated homography is nearly singular in normalized projective space.", out error);

        ComputeSingularValues3x3(hUnit, out var sigma1, out _, out var sigma3);
        if (!double.IsFinite(sigma1) || !double.IsFinite(sigma3) || sigma3 <= 0.0)
            return Fail("Estimated homography is singular.", out error);

        normalizedConditionNumber = sigma1 / sigma3;
        return double.IsFinite(normalizedConditionNumber) &&
               normalizedConditionNumber <= MaxNormalizedHomographyConditionNumber ||
               Fail("Estimated homography is ill-conditioned.", out error);
    }

    public static bool TryCalculateAffineReprojectionErrors(
        IReadOnlyList<NPointCalibrationPointPair> pairs,
        IReadOnlyList<double[]> matrix,
        IReadOnlyList<bool> inliers,
        out NPointCalibrationErrorStats stats,
        out double[] perSampleErrors,
        out string error)
    {
        stats = default; perSampleErrors = Array.Empty<double>(); error = string.Empty;
        if (pairs is null || pairs.Count == 0 || inliers is null || inliers.Count != pairs.Count)
            return Fail("Point pairs and inlier mask must be non-empty and match in length.", out error);
        if (matrix is null || matrix.Count != 2 || matrix[0].Length != 3 || matrix[1].Length != 3)
            return Fail("Affine matrix must have shape 2x3.", out error);

        perSampleErrors = new double[pairs.Count];
        var inlierErrors = new List<double>(pairs.Count);
        for (var i = 0; i < pairs.Count; i++)
        {
            double x = pairs[i].ImagePoint.X, y = pairs[i].ImagePoint.Y;
            var px = (matrix[0][0] * x) + (matrix[0][1] * y) + matrix[0][2];
            var py = (matrix[1][0] * x) + (matrix[1][1] * y) + matrix[1][2];
            var residual = double.Hypot(px - pairs[i].WorldPoint.X, py - pairs[i].WorldPoint.Y);
            if (!double.IsFinite(residual))
            {
                if (inliers[i]) return Fail("Affine reprojection residual is non-finite on an inlier sample.", out error);
                residual = OutlierNonProjectableFallbackCap;
            }
            perSampleErrors[i] = residual;
            if (inliers[i]) inlierErrors.Add(residual);
        }

        return TryBuildErrorStats(perSampleErrors, inlierErrors, out stats, out error);
    }

    public static bool TryCalculateHomographyReprojectionErrors(
        IReadOnlyList<NPointCalibrationPointPair> pairs,
        IReadOnlyList<double[]> matrix,
        IReadOnlyList<bool> inliers,
        out NPointCalibrationErrorStats stats,
        out double[] perSampleErrors,
        out string error)
    {
        stats = default; perSampleErrors = Array.Empty<double>(); error = string.Empty;
        if (pairs is null || pairs.Count == 0 || inliers is null || inliers.Count != pairs.Count)
            return Fail("Point pairs and inlier mask must be non-empty and match in length.", out error);
        if (matrix is null || matrix.Count != 3 ||
            matrix[0].Length != 3 || matrix[1].Length != 3 || matrix[2].Length != 3)
            return Fail("Homography matrix must have shape 3x3.", out error);

        var worldScale = ComputeWorldScale(pairs);
        var outlierFallback = Math.Clamp(Math.Max(OutlierNonProjectableFallbackCap, worldScale * 1e6), OutlierNonProjectableFallbackCap, 1e100);
        perSampleErrors = new double[pairs.Count];
        var inlierErrors = new List<double>(pairs.Count);

        for (var i = 0; i < pairs.Count; i++)
        {
            double x = pairs[i].ImagePoint.X, y = pairs[i].ImagePoint.Y;
            var w = (matrix[2][0] * x) + (matrix[2][1] * y) + matrix[2][2];
            if (!double.IsFinite(w) || Math.Abs(w) <= HorizonWeightEpsilon)
            {
                if (inliers[i]) return Fail("Homography reprojection denominator vanished on an inlier sample.", out error);
                perSampleErrors[i] = outlierFallback;
                continue;
            }

            var px = ((matrix[0][0] * x) + (matrix[0][1] * y) + matrix[0][2]) / w;
            var py = ((matrix[1][0] * x) + (matrix[1][1] * y) + matrix[1][2]) / w;
            var residual = double.Hypot(px - pairs[i].WorldPoint.X, py - pairs[i].WorldPoint.Y);
            if (!double.IsFinite(residual))
            {
                if (inliers[i]) return Fail("Homography reprojection residual is non-finite on an inlier sample.", out error);
                residual = outlierFallback;
            }
            perSampleErrors[i] = residual;
            if (inliers[i]) inlierErrors.Add(residual);
        }

        return TryBuildErrorStats(perSampleErrors, inlierErrors, out stats, out error);
    }

    public static bool IsAccepted(NPointCalibrationErrorStats errorStats, NPointCalibrationOptions options, int requiredCount)
    {
        if (!double.IsFinite(errorStats.InlierMeanError) || !double.IsFinite(errorStats.InlierRmsError) ||
            !double.IsFinite(errorStats.InlierMaxError) || !double.IsFinite(errorStats.InlierRatio) ||
            errorStats.InlierCount < requiredCount)
            return false;

        if (!options.UseRansac)
            return errorStats.InlierMaxError <= options.MaxAcceptedReprojectionError;

        var effectiveMinInliers = options.MinInlierCount <= 0
            ? requiredCount
            : Math.Max(requiredCount, options.MinInlierCount);
        return errorStats.InlierMaxError <= options.MaxAcceptedReprojectionError &&
               errorStats.InlierCount >= effectiveMinInliers &&
               errorStats.InlierRatio >= options.MinInlierRatio;
    }

    public static bool TryProjectWorldToImage(
        TransformModelV2 model,
        IReadOnlyList<double[]> matrix,
        Position worldPoint,
        out Position imagePoint)
    {
        imagePoint = new Position(0, 0);
        if (!double.IsFinite(worldPoint.X) || !double.IsFinite(worldPoint.Y)) return false;

        if (model == TransformModelV2.Affine)
        {
            if (matrix is null || matrix.Count != 2 || matrix[0].Length != 3 || matrix[1].Length != 3) return false;
            double a = matrix[0][0], b = matrix[0][1], c = matrix[0][2];
            double d = matrix[1][0], e = matrix[1][1], f = matrix[1][2];
            var det = (a * e) - (b * d);
            if (!double.IsFinite(det) || Math.Abs(det) <= MinMatrixDeterminant) return false;

            double dx = worldPoint.X - c, dy = worldPoint.Y - f;
            double ix = ((e * dx) - (b * dy)) / det, iy = ((-d * dx) + (a * dy)) / det;
            if (!double.IsFinite(ix) || !double.IsFinite(iy)) return false;
            imagePoint = new Position(ix, iy);
            return true;
        }

        if (model == TransformModelV2.Homography)
        {
            if (matrix is null || matrix.Count != 3 ||
                matrix[0].Length != 3 || matrix[1].Length != 3 || matrix[2].Length != 3) return false;
            var det = ComputeDeterminant3x3(matrix);
            if (!double.IsFinite(det) || Math.Abs(det) <= MinMatrixDeterminant) return false;

            double a = matrix[0][0], b = matrix[0][1], c = matrix[0][2];
            double d = matrix[1][0], e = matrix[1][1], f = matrix[1][2];
            double g = matrix[2][0], h = matrix[2][1], i = matrix[2][2];

            double inv00 = ((e * i) - (f * h)) / det, inv01 = ((c * h) - (b * i)) / det, inv02 = ((b * f) - (c * e)) / det;
            double inv10 = ((f * g) - (d * i)) / det, inv11 = ((a * i) - (c * g)) / det, inv12 = ((c * d) - (a * f)) / det;
            double inv20 = ((d * h) - (e * g)) / det, inv21 = ((b * g) - (a * h)) / det, inv22 = ((a * e) - (b * d)) / det;

            var w = (inv20 * worldPoint.X) + (inv21 * worldPoint.Y) + inv22;
            if (!double.IsFinite(w) || Math.Abs(w) <= HorizonWeightEpsilon) return false;

            var ix = ((inv00 * worldPoint.X) + (inv01 * worldPoint.Y) + inv02) / w;
            var iy = ((inv10 * worldPoint.X) + (inv11 * worldPoint.Y) + inv12) / w;
            if (!double.IsFinite(ix) || !double.IsFinite(iy)) return false;
            imagePoint = new Position(ix, iy);
            return true;
        }

        return false;
    }

    public static bool TryGetSafeDrawPoint(
        double x, double y, int imageWidth, int imageHeight, int margin, out (int X, int Y) point)
    {
        point = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || imageWidth <= 0 || imageHeight <= 0) return false;

        var safeMargin = Math.Max(0, margin);
        var minX = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        var maxX = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageWidth - 1 + safeMargin);
        var minY = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        var maxY = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageHeight - 1 + safeMargin);
        if (x < minX || x > maxX || y < minY || y > maxY) return false;

        point = ((int)Math.Round(x), (int)Math.Round(y));
        return true;
    }

    public static bool TryClipSegmentToViewport(
        double x0, double y0, double x1, double y1,
        int imageWidth, int imageHeight, int margin,
        out (int X, int Y) p0, out (int X, int Y) p1)
    {
        p0 = default; p1 = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) ||
            !double.IsFinite(x1) || !double.IsFinite(y1) ||
            imageWidth <= 0 || imageHeight <= 0) return false;

        var safeMargin = Math.Max(0, margin);
        double minX = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        double maxX = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageWidth - 1 + safeMargin);
        double minY = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        double maxY = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageHeight - 1 + safeMargin);
        if (minX > maxX || minY > maxY) return false;

        double dx = x1 - x0, dy = y1 - y0;
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;

        double t0 = 0.0, t1 = 1.0;
        if (!ClipEdge(-dx, x0 - minX, ref t0, ref t1) || !ClipEdge(dx, maxX - x0, ref t0, ref t1) ||
            !ClipEdge(-dy, y0 - minY, ref t0, ref t1) || !ClipEdge(dy, maxY - y0, ref t0, ref t1))
            return false;

        p0 = ((int)Math.Round(Math.Clamp(x0 + (t0 * dx), minX, maxX)), (int)Math.Round(Math.Clamp(y0 + (t0 * dy), minY, maxY)));
        p1 = ((int)Math.Round(Math.Clamp(x0 + (t1 * dx), minX, maxX)), (int)Math.Round(Math.Clamp(y0 + (t1 * dy), minY, maxY)));
        return true;
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        { value = defaultValue; return true; }
        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        { value = defaultValue; return true; }
        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        { value = defaultValue; return true; }
        switch (raw)
        {
            case bool b: value = b; return true;
            case JsonElement { ValueKind: JsonValueKind.True }: value = true; return true;
            case JsonElement { ValueKind: JsonValueKind.False }: value = false; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jb): value = jb; return true;
            case string text when bool.TryParse(text.Trim(), out var sb): value = sb; return true;
            default: value = default; return false;
        }
    }

    public static bool TryReadNonEmptyStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        { value = defaultValue; return true; }
        if (raw is string text) { value = text.Trim(); return value.Length > 0; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = (je.GetString() ?? string.Empty).Trim(); return value.Length > 0; }
        value = string.Empty; return false;
    }

    public static bool TryReadOptionalStringParam(Operator @operator, string paramName, out string value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        { value = string.Empty; return true; }
        if (raw is string text) { value = text.Trim(); return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = (je.GetString() ?? string.Empty).Trim(); return true; }
        value = string.Empty; return false;
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        switch (raw)
        {
            case null or bool: return false;
            case double d when double.IsFinite(d): value = d; return true;
            case float f when float.IsFinite(f): value = f; return true;
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case uint ui: value = ui; return true;
            case ulong ul: value = ul; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) && double.IsFinite(jd): value = jd; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je: return TryParseInvariantDoubleString(je.GetString(), out value);
            case string str: return TryParseInvariantDoubleString(str, out value);
            default: return false;
        }
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case null or bool: return false;
            case int i: value = i; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case uint ui when ui <= int.MaxValue: value = (int)ui; return true;
            case ulong ul when ul <= int.MaxValue: value = (int)ul; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d): value = (int)d; return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f): value = (int)f; return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec): value = (int)dec; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value)) return true;
                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                { value = (int)jd; return true; }
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je: return TryParseInvariantIntString(je.GetString(), out value);
            case string str: return TryParseInvariantIntString(str, out value);
            default: return false;
        }
    }

    private static bool TryParseInvariantDoubleString(string? text, out double value)
    {
        value = double.NaN;
        return !string.IsNullOrWhiteSpace(text) &&
               double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private static bool TryParseInvariantIntString(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec) &&
            dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec))
        { value = (int)dec; return true; }
        return false;
    }

    private static bool TryParseJsonPointPairsArray(JsonElement root, List<NPointCalibrationPointPair> pointPairs, out string error)
    {
        error = string.Empty;
        if (root.ValueKind != JsonValueKind.Array) return Fail("PointPairs is not valid JSON/list format.", out error);

        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            if (!TryParseSinglePointPairItem(item, index, out var pair, out var skippedDisabled, out error))
            { pointPairs.Clear(); return false; }
            if (!skippedDisabled) pointPairs.Add(pair);
            index++;
        }

        return pointPairs.Count > 0 || Fail("PointPairs contains no enabled valid point pairs.", out error);
    }

    private static bool TryParseSinglePointPairItem(
        object? raw, int index, out NPointCalibrationPointPair pair, out bool skippedDisabled, out string error)
    {
        pair = default; skippedDisabled = false; error = string.Empty;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
            return Fail($"PointPairs item at index {index} is null.", out error);

        if (raw is NPointCalibrationPointPair typedPair)
        {
            if (!IsFinitePosition(typedPair.ImagePoint) || !IsFinitePosition(typedPair.WorldPoint))
                return Fail($"PointPairs item at index {index} contains non-finite values.", out error);
            pair = typedPair;
            return true;
        }

        if (raw is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return Fail($"PointPairs item at index {index} must be an object.", out error);
            if (!TryEvaluateEnabledFlag(element, out var isEnabled))
                return Fail($"PointPairs item at index {index} has an invalid Enabled flag.", out error);
            if (!isEnabled) { skippedDisabled = true; return true; }
            return TryExtractPairFromJsonObject(element, index, out pair, out error);
        }

        if (TryConvertToCaseInsensitiveDictionary(raw, out var dict))
        {
            if (!TryEvaluateEnabledFlag(dict, out var isEnabled))
                return Fail($"PointPairs item at index {index} has an invalid Enabled flag.", out error);
            if (!isEnabled) { skippedDisabled = true; return true; }
            return TryExtractPairFromDictionary(dict, index, out pair, out error);
        }

        return Fail($"PointPairs item at index {index} is not a supported point pair object.", out error);
    }

    private static bool TryEvaluateEnabledFlag(JsonElement element, out bool isEnabled)
    {
        isEnabled = true;
        foreach (var prop in element.EnumerateObject())
        {
            if (!prop.Name.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) continue;
            switch (prop.Value.ValueKind)
            {
                case JsonValueKind.True or JsonValueKind.Null: isEnabled = true; return true;
                case JsonValueKind.False: isEnabled = false; return true;
                case JsonValueKind.String when bool.TryParse(prop.Value.GetString()?.Trim(), out var b): isEnabled = b; return true;
                case JsonValueKind.Number when prop.Value.TryGetDouble(out var d) && double.IsFinite(d): isEnabled = d != 0.0; return true;
                default: return false;
            }
        }
        return true;
    }

    private static bool TryEvaluateEnabledFlag(IReadOnlyDictionary<string, object?> dict, out bool isEnabled)
    {
        isEnabled = true;
        if (!dict.TryGetValue("Enabled", out var raw) || raw is null) return true;
        switch (raw)
        {
            case bool b: isEnabled = b; return true;
            case string text when bool.TryParse(text.Trim(), out var sb): isEnabled = sb; return true;
            case int i: isEnabled = i != 0; return true;
            case long l: isEnabled = l != 0; return true;
            case double d when double.IsFinite(d): isEnabled = d != 0.0; return true;
            case float f when float.IsFinite(f): isEnabled = f != 0.0f; return true;
            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.True or JsonValueKind.Null => (isEnabled = true) || true,
                    JsonValueKind.False => !(isEnabled = false),
                    JsonValueKind.String when bool.TryParse(je.GetString()?.Trim(), out var jb) => (isEnabled = jb) == jb,
                    JsonValueKind.Number when je.TryGetDouble(out var jd) && double.IsFinite(jd) => (isEnabled = jd != 0.0) == (jd != 0.0),
                    _ => false
                };
            default: return false;
        }
    }

    private static bool TryExtractPairFromJsonObject(JsonElement element, int index, out NPointCalibrationPointPair pair, out string error)
    {
        pair = default; error = string.Empty;
        var sawNonFinite = false;

        if (HasAnyJsonProperty(element, "ImageX", "ImageY") && HasAnyJsonProperty(element, "WorldX", "WorldY"))
        {
            if (TryGetJsonCoordinate(element, "ImageX", ref sawNonFinite, out var ix) &&
                TryGetJsonCoordinate(element, "ImageY", ref sawNonFinite, out var iy) &&
                TryGetJsonCoordinate(element, "WorldX", ref sawNonFinite, out var wx) &&
                TryGetJsonCoordinate(element, "WorldY", ref sawNonFinite, out var wy))
            { pair = new NPointCalibrationPointPair(new Position(ix, iy), new Position(wx, wy)); return true; }
            return FailCoordinate(index, sawNonFinite, out error);
        }

        if (HasAnyJsonProperty(element, "ImagePoint") || HasAnyJsonProperty(element, "WorldPoint"))
        {
            if (TryGetNestedJsonPoint(element, "ImagePoint", ref sawNonFinite, out var imgPt) &&
                TryGetNestedJsonPoint(element, "WorldPoint", ref sawNonFinite, out var wldPt))
            { pair = new NPointCalibrationPointPair(imgPt, wldPt); return true; }
            return FailCoordinate(index, sawNonFinite, out error);
        }

        if (HasAnyJsonProperty(element, "PixelX", "PixelY"))
        {
            var worldXKey = HasAnyJsonProperty(element, "PhysicalX") ? "PhysicalX" : "WorldX";
            var worldYKey = HasAnyJsonProperty(element, "PhysicalY") ? "PhysicalY" : "WorldY";
            if (TryGetJsonCoordinate(element, "PixelX", ref sawNonFinite, out var px) &&
                TryGetJsonCoordinate(element, "PixelY", ref sawNonFinite, out var py) &&
                TryGetJsonCoordinate(element, worldXKey, ref sawNonFinite, out var wx) &&
                TryGetJsonCoordinate(element, worldYKey, ref sawNonFinite, out var wy))
            { pair = new NPointCalibrationPointPair(new Position(px, py), new Position(wx, wy)); return true; }
            return FailCoordinate(index, sawNonFinite, out error);
        }

        return Fail($"PointPairs item at index {index} is missing required coordinate properties.", out error);
    }

    private static bool TryExtractPairFromDictionary(
        IReadOnlyDictionary<string, object?> dict, int index, out NPointCalibrationPointPair pair, out string error)
    {
        pair = default; error = string.Empty;
        var sawNonFinite = false;

        if ((dict.ContainsKey("ImageX") || dict.ContainsKey("ImageY")) &&
            (dict.ContainsKey("WorldX") || dict.ContainsKey("WorldY")))
        {
            if (TryGetDictCoordinate(dict, "ImageX", ref sawNonFinite, out var ix) &&
                TryGetDictCoordinate(dict, "ImageY", ref sawNonFinite, out var iy) &&
                TryGetDictCoordinate(dict, "WorldX", ref sawNonFinite, out var wx) &&
                TryGetDictCoordinate(dict, "WorldY", ref sawNonFinite, out var wy))
            { pair = new NPointCalibrationPointPair(new Position(ix, iy), new Position(wx, wy)); return true; }
            return FailCoordinate(index, sawNonFinite, out error);
        }

        if (dict.ContainsKey("ImagePoint") || dict.ContainsKey("WorldPoint"))
        {
            if (dict.TryGetValue("ImagePoint", out var imgObj) && dict.TryGetValue("WorldPoint", out var wldObj) &&
                TryParseNestedPointObject(imgObj, ref sawNonFinite, out var imgPt) &&
                TryParseNestedPointObject(wldObj, ref sawNonFinite, out var wldPt))
            { pair = new NPointCalibrationPointPair(imgPt, wldPt); return true; }
            return FailCoordinate(index, sawNonFinite, out error);
        }

        if (dict.ContainsKey("PixelX") || dict.ContainsKey("PixelY"))
        {
            var worldXKey = dict.ContainsKey("PhysicalX") ? "PhysicalX" : "WorldX";
            var worldYKey = dict.ContainsKey("PhysicalY") ? "PhysicalY" : "WorldY";
            if (TryGetDictCoordinate(dict, "PixelX", ref sawNonFinite, out var px) &&
                TryGetDictCoordinate(dict, "PixelY", ref sawNonFinite, out var py) &&
                TryGetDictCoordinate(dict, worldXKey, ref sawNonFinite, out var wx) &&
                TryGetDictCoordinate(dict, worldYKey, ref sawNonFinite, out var wy))
            { pair = new NPointCalibrationPointPair(new Position(px, py), new Position(wx, wy)); return true; }
            return FailCoordinate(index, sawNonFinite, out error);
        }

        return Fail($"PointPairs item at index {index} is missing required coordinate keys.", out error);
    }

    private static bool FailCoordinate(int index, bool sawNonFinite, out string error) =>
        Fail(sawNonFinite
            ? $"PointPairs item at index {index} contains non-finite coordinate values."
            : $"PointPairs item at index {index} has invalid or incomplete coordinates.", out error);

    private static bool HasAnyJsonProperty(JsonElement obj, params string[] names)
    {
        foreach (var prop in obj.EnumerateObject())
            for (var i = 0; i < names.Length; i++)
                if (prop.Name.Equals(names[i], StringComparison.OrdinalIgnoreCase))
                    return true;
        return false;
    }

    private static bool TryGetJsonCoordinate(JsonElement obj, string propertyName, ref bool sawNonFinite, out double value)
    {
        value = double.NaN;
        foreach (var prop in obj.EnumerateObject())
        {
            if (!prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var jd))
            {
                if (!double.IsFinite(jd)) { sawNonFinite = true; return false; }
                value = jd; return true;
            }
            if (prop.Value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(prop.Value.GetString()) &&
                double.TryParse(prop.Value.GetString()!.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                if (!double.IsFinite(parsed)) { sawNonFinite = true; return false; }
                value = parsed; return true;
            }
            return false;
        }
        return false;
    }

    private static bool TryGetNestedJsonPoint(JsonElement parent, string propertyName, ref bool sawNonFinite, out Position point)
    {
        point = new Position(0, 0);
        foreach (var prop in parent.EnumerateObject())
        {
            if (!prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Object &&
                TryGetJsonCoordinate(prop.Value, "X", ref sawNonFinite, out var x) &&
                TryGetJsonCoordinate(prop.Value, "Y", ref sawNonFinite, out var y))
            { point = new Position(x, y); return true; }
            return false;
        }
        return false;
    }

    private static bool TryGetDictCoordinate(IReadOnlyDictionary<string, object?> dict, string key, ref bool sawNonFinite, out double value)
    {
        value = double.NaN;
        if (!dict.TryGetValue(key, out var raw) || raw is null) return false;
        if ((raw is double rd && !double.IsFinite(rd)) || (raw is float rf && !float.IsFinite(rf)))
        { sawNonFinite = true; return false; }
        if (raw is string text && !string.IsNullOrWhiteSpace(text) &&
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            !double.IsFinite(parsed))
        { sawNonFinite = true; return false; }
        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryParseNestedPointObject(object? raw, ref bool sawNonFinite, out Position point)
    {
        point = new Position(0, 0);
        if (raw is null) return false;
        if (raw is Position pos)
        {
            if (!IsFinitePosition(pos)) { sawNonFinite = true; return false; }
            point = pos; return true;
        }
        if (raw is JsonElement { ValueKind: JsonValueKind.Object } je &&
            TryGetJsonCoordinate(je, "X", ref sawNonFinite, out var jx) &&
            TryGetJsonCoordinate(je, "Y", ref sawNonFinite, out var jy))
        { point = new Position(jx, jy); return true; }
        if (TryConvertToCaseInsensitiveDictionary(raw, out var dict) &&
            TryGetDictCoordinate(dict, "X", ref sawNonFinite, out var dx) &&
            TryGetDictCoordinate(dict, "Y", ref sawNonFinite, out var dy))
        { point = new Position(dx, dy); return true; }
        return false;
    }

    private static bool TryConvertToCaseInsensitiveDictionary(object raw, out Dictionary<string, object?> normalized)
    {
        if (raw is IDictionary<string, object> genericObjDict)
        {
            normalized = new Dictionary<string, object?>(genericObjDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in genericObjDict) normalized[k] = v;
            return true;
        }
        if (raw is IDictionary<string, object?> nullableObjDict)
        {
            normalized = new Dictionary<string, object?>(nullableObjDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in nullableObjDict) normalized[k] = v;
            return true;
        }
        if (raw is IDictionary legacyDict)
        {
            normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in legacyDict)
                if (entry.Key?.ToString() is { Length: > 0 } key) normalized[key] = entry.Value;
            return true;
        }
        normalized = null!;
        return false;
    }

    private static bool TryBuildErrorStats(
        IReadOnlyList<double> allErrors, IReadOnlyList<double> inlierErrors,
        out NPointCalibrationErrorStats stats, out string error)
    {
        stats = default; error = string.Empty;
        if (allErrors.Count == 0 || inlierErrors.Count == 0)
            return Fail("Cannot compute calibration error statistics with zero inliers.", out error);

        ComputeMeanRmsMax(inlierErrors, out var inlierMean, out var inlierRms, out var inlierMax);
        ComputeMeanRmsMax(allErrors, out var allMean, out var allRms, out var allMax);
        var ratio = inlierErrors.Count / (double)allErrors.Count;
        if (!double.IsFinite(inlierMean) || !double.IsFinite(inlierRms) || !double.IsFinite(inlierMax) ||
            !double.IsFinite(allMean) || !double.IsFinite(allRms) || !double.IsFinite(allMax) || !double.IsFinite(ratio))
            return Fail("Reprojection error statistics produced non-finite values.", out error);

        stats = new NPointCalibrationErrorStats(
            inlierMean, inlierMax, allMean, allMax, inlierErrors.Count, ratio, inlierRms, allRms);
        return true;
    }

    private static void ComputeMeanRmsMax(IReadOnlyList<double> values, out double mean, out double rms, out double max)
    {
        var count = values.Count;
        max = 0.0;
        for (var i = 0; i < count; i++)
            if (values[i] > max) max = values[i];

        if (max == 0.0) { mean = 0.0; rms = 0.0; return; }
        if (max < 1e100)
        {
            double sum = 0.0, sumSq = 0.0;
            for (var i = 0; i < count; i++) { var v = values[i]; sum += v; sumSq += v * v; }
            mean = sum / count;
            rms = Math.Sqrt(sumSq / count);
            return;
        }

        double scaledSum = 0.0, scaledSumSq = 0.0;
        for (var i = 0; i < count; i++) { var r = values[i] / max; scaledSum += r; scaledSumSq += r * r; }
        mean = max * (scaledSum / count);
        rms = max * Math.Sqrt(scaledSumSq / count);
    }

    private static bool HasNonDegenerateTriangle(IReadOnlyList<Position> points)
    {
        var candidates = SelectSingleSetCandidateIndices(points, maxCandidates: 48);
        for (var a = 0; a < candidates.Count - 2; a++)
        {
            var p0 = points[candidates[a]];
            for (var b = a + 1; b < candidates.Count - 1; b++)
            {
                var p1 = points[candidates[b]];
                for (var c = b + 1; c < candidates.Count; c++)
                {
                    if (IsTriangleNonDegenerate(p0, p1, points[candidates[c]]))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasProjectiveFourPointBasis(IReadOnlyList<Position> points)
    {
        var candidates = SelectSingleSetCandidateIndices(points, maxCandidates: 36);
        for (var a = 0; a < candidates.Count - 3; a++)
        {
            var i = candidates[a];
            for (var b = a + 1; b < candidates.Count - 2; b++)
            {
                var j = candidates[b];
                for (var c = b + 1; c < candidates.Count - 1; c++)
                {
                    var k = candidates[c];
                    if (!IsTriangleNonDegenerate(points[i], points[j], points[k])) continue;
                    for (var d = c + 1; d < candidates.Count; d++)
                        if (IsRemainingQuadTrianglesNonDegenerate(points, i, j, k, candidates[d]))
                            return true;
                }
            }
        }
        return false;
    }

    private static bool IsRemainingQuadTrianglesNonDegenerate(
        IReadOnlyList<Position> points, int i, int j, int k, int l) =>
        IsTriangleNonDegenerate(points[i], points[j], points[l]) &&
        IsTriangleNonDegenerate(points[i], points[k], points[l]) &&
        IsTriangleNonDegenerate(points[j], points[k], points[l]);

    private static bool IsTriangleNonDegenerate(Position a, Position b, Position c)
    {
        var ab = double.Hypot(b.X - a.X, b.Y - a.Y);
        var bc = double.Hypot(c.X - b.X, c.Y - b.Y);
        var ca = double.Hypot(a.X - c.X, a.Y - c.Y);
        var maxEdge = Math.Max(ab, Math.Max(bc, ca));
        if (!double.IsFinite(maxEdge) || maxEdge <= MinPointDistance)
            return false;

        var area = ComputeTriangleArea(a, b, c);
        if (!double.IsFinite(area))
            return false;

        var minArea = Math.Max(1e-8, maxEdge * maxEdge * 1e-4);
        return area >= minArea;
    }

    private static IReadOnlyList<int> SelectSingleSetCandidateIndices(
        IReadOnlyList<Position> points, int maxCandidates)
    {
        if (points.Count <= maxCandidates) return Enumerable.Range(0, points.Count).ToArray();
        var selected = new HashSet<int>();
        AddExtremalAndIncidenceWitnesses(points, selected);
        var stride = Math.Max(1, points.Count / Math.Max(1, maxCandidates - selected.Count));
        for (var i = 0; i < points.Count && selected.Count < maxCandidates; i += stride) selected.Add(i);
        return selected.OrderBy(idx => idx).ToArray();
    }

    private static IReadOnlyList<int> SelectCandidateBasisIndices(
        IReadOnlyList<Position> srcPoints, IReadOnlyList<Position> dstPoints, int maxCandidates)
    {
        if (srcPoints.Count <= maxCandidates) return Enumerable.Range(0, srcPoints.Count).ToArray();
        var selected = new HashSet<int>();
        AddExtremalAndIncidenceWitnesses(srcPoints, selected);
        AddExtremalAndIncidenceWitnesses(dstPoints, selected);
        var stride = Math.Max(1, srcPoints.Count / Math.Max(1, maxCandidates - selected.Count));
        for (var i = 0; i < srcPoints.Count && selected.Count < maxCandidates; i += stride) selected.Add(i);
        return selected.OrderBy(idx => idx).ToArray();
    }

    private static void AddExtremalAndIncidenceWitnesses(
        IReadOnlyList<Position> points, HashSet<int> selected)
    {
        if (points.Count == 0) return;

        // Pass 1: full index set (captures witnesses when no extreme outliers hijack global extrema)
        AddExtremalAndIncidenceWitnessesForSubset(points, allowedMask: null, selected);

        // Pass 2: 75th-percentile radial core around coordinate median (immune to single or multiple extreme RANSAC outliers)
        if (points.Count > 8)
        {
            var medianPoint = ComputeCoordinateMedian(points);
            var radii = new double[points.Count];
            for (var i = 0; i < points.Count; i++)
            {
                radii[i] = double.Hypot(points[i].X - medianPoint.X, points[i].Y - medianPoint.Y);
            }

            var sortedRadii = (double[])radii.Clone();
            Array.Sort(sortedRadii);
            var q75 = sortedRadii[(int)((points.Count - 1) * 0.75)];
            var coreRadiusCutoff = Math.Max(MinPointDistance * 100.0, q75 * 16.0);

            var coreMask = new bool[points.Count];
            var coreCount = 0;
            for (var i = 0; i < points.Count; i++)
            {
                if (radii[i] <= coreRadiusCutoff)
                {
                    coreMask[i] = true;
                    coreCount++;
                }
            }

            if (coreCount >= 4 && coreCount < points.Count)
            {
                AddExtremalAndIncidenceWitnessesForSubset(points, coreMask, selected);
            }
        }
    }

    private static void AddExtremalAndIncidenceWitnessesForSubset(
        IReadOnlyList<Position> points,
        bool[]? allowedMask,
        HashSet<int> selected)
    {
        int first = -1;
        for (var i = 0; i < points.Count; i++)
        {
            if (allowedMask is null || allowedMask[i]) { first = i; break; }
        }
        if (first < 0) return;

        int minX = first, maxX = first, minY = first, maxY = first;
        int minSum = first, maxSum = first, minDiff = first, maxDiff = first;
        for (var i = first + 1; i < points.Count; i++)
        {
            if (allowedMask is not null && !allowedMask[i]) continue;
            var p = points[i];
            if (p.X < points[minX].X) minX = i;
            if (p.X > points[maxX].X) maxX = i;
            if (p.Y < points[minY].Y) minY = i;
            if (p.Y > points[maxY].Y) maxY = i;
            if (p.X + p.Y < points[minSum].X + points[minSum].Y) minSum = i;
            if (p.X + p.Y > points[maxSum].X + points[maxSum].Y) maxSum = i;
            if (p.X - p.Y < points[minDiff].X - points[minDiff].Y) minDiff = i;
            if (p.X - p.Y > points[maxDiff].X - points[maxDiff].Y) maxDiff = i;
        }

        selected.UnionWith([minX, maxX, minY, maxY, minSum, maxSum, minDiff, maxDiff]);
        var idxA = (points[maxX].X - points[minX].X) >= (points[maxY].Y - points[minY].Y) ? minX : minY;
        var idxB = idxA == minX ? maxX : maxY;

        int bestC = -1;
        var bestArea = -1.0;
        for (var i = 0; i < points.Count; i++)
        {
            if ((allowedMask is not null && !allowedMask[i]) || i == idxA || i == idxB) continue;
            var area = ComputeTriangleArea(points[idxA], points[idxB], points[i]);
            if (area > bestArea) { bestArea = area; bestC = i; }
        }
        if (bestC < 0 || !IsTriangleNonDegenerate(points[idxA], points[idxB], points[bestC])) return;
        selected.Add(bestC);

        bool foundOffAll = false, foundSideAB = false, foundSideAC = false, foundSideBC = false;
        for (var i = 0; i < points.Count; i++)
        {
            if ((allowedMask is not null && !allowedMask[i]) || i == idxA || i == idxB || i == bestC) continue;
            var nonDegAB = IsTriangleNonDegenerate(points[idxA], points[idxB], points[i]);
            var nonDegAC = IsTriangleNonDegenerate(points[idxA], points[bestC], points[i]);
            var nonDegBC = IsTriangleNonDegenerate(points[idxB], points[bestC], points[i]);

            if (!foundOffAll && nonDegAB && nonDegAC && nonDegBC)
            { selected.Add(i); foundOffAll = true; }
            else if (!foundSideAB && !nonDegAB && nonDegAC && nonDegBC)
            { selected.Add(i); foundSideAB = true; }
            else if (!foundSideAC && !nonDegAC && nonDegAB && nonDegBC)
            { selected.Add(i); foundSideAC = true; }
            else if (!foundSideBC && !nonDegBC && nonDegAB && nonDegAC)
            { selected.Add(i); foundSideBC = true; }

            if (foundOffAll && foundSideAB && foundSideAC && foundSideBC) break;
        }
    }

    private static Position ComputeCoordinateMedian(IReadOnlyList<Position> points)
    {
        var xs = new double[points.Count];
        var ys = new double[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            xs[i] = points[i].X;
            ys[i] = points[i].Y;
        }
        Array.Sort(xs);
        Array.Sort(ys);
        var mid = points.Count / 2;
        return (points.Count & 1) == 1
            ? new Position(xs[mid], ys[mid])
            : new Position((xs[mid - 1] + xs[mid]) * 0.5, (ys[mid - 1] + ys[mid]) * 0.5);
    }

    private static double ComputeWorldScale(IReadOnlyList<NPointCalibrationPointPair> pairs)
    {
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        for (var i = 0; i < pairs.Count; i++)
        {
            var pt = pairs[i].WorldPoint;
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }
        var scale = Math.Max(maxX - minX, maxY - minY);
        return double.IsFinite(scale) && scale > 1.0 ? scale : 1.0;
    }

    public static double ComputeTriangleArea(Position a, Position b, Position c) =>
        Math.Abs(((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X))) * 0.5;

    public static double ComputeDeterminant3x3(IReadOnlyList<double[]> m) =>
        (m[0][0] * ((m[1][1] * m[2][2]) - (m[1][2] * m[2][1]))) -
        (m[0][1] * ((m[1][0] * m[2][2]) - (m[1][2] * m[2][0]))) +
        (m[0][2] * ((m[1][0] * m[2][1]) - (m[1][1] * m[2][0])));

    public static void ComputeSingularValues3x3(
        IReadOnlyList<double[]> matrix, out double sigma1, out double sigma2, out double sigma3)
    {
        var a = new double[3, 3];
        for (var i = 0; i < 3; i++)
        {
            for (var j = i; j < 3; j++)
            {
                var sum = 0.0;
                for (var r = 0; r < 3; r++) sum += matrix[r][i] * matrix[r][j];
                a[i, j] = sum; a[j, i] = sum;
            }
        }

        for (var sweep = 0; sweep < 16; sweep++)
        {
            if (Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]) <= 1e-16) break;
            JacobiRotate3x3(a, 0, 1);
            JacobiRotate3x3(a, 0, 2);
            JacobiRotate3x3(a, 1, 2);
        }

        double s0 = Math.Sqrt(Math.Max(0.0, a[0, 0])), s1 = Math.Sqrt(Math.Max(0.0, a[1, 1])), s2 = Math.Sqrt(Math.Max(0.0, a[2, 2]));
        if (s0 < s1) (s0, s1) = (s1, s0);
        if (s1 < s2) (s1, s2) = (s2, s1);
        if (s0 < s1) (s0, s1) = (s1, s0);
        sigma1 = s0; sigma2 = s1; sigma3 = s2;
    }

    private static void JacobiRotate3x3(double[,] a, int p, int q)
    {
        var apq = a[p, q];
        if (Math.Abs(apq) <= 1e-18) return;

        double app = a[p, p], aqq = a[q, q];
        var tau = (aqq - app) / (2.0 * apq);
        var t = tau >= 0.0 ? 1.0 / (tau + double.Hypot(1.0, tau)) : -1.0 / (-tau + double.Hypot(1.0, tau));
        var c = 1.0 / double.Hypot(1.0, t);
        var s = t * c;

        a[p, p] = app - (t * apq);
        a[q, q] = aqq + (t * apq);
        a[p, q] = 0.0; a[q, p] = 0.0;

        var r = 3 - p - q;
        double arp = a[r, p], arq = a[r, q];
        a[r, p] = (c * arp) - (s * arq); a[p, r] = a[r, p];
        a[r, q] = (s * arp) + (c * arq); a[q, r] = a[r, q];
    }

    private static bool ClipEdge(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-18) return q >= 0.0;
        var r = q / p;
        if (p < 0.0) { if (r > t1) return false; if (r > t0) t0 = r; }
        else { if (r < t0) return false; if (r < t1) t1 = r; }
        return true;
    }

    private static bool IsFinitePosition(Position p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    private static object? FindRawParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error) { error = message; return false; }
}

public sealed class NPointCalibrationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default", depth, channels,
                    "Optional reference image is normalized via EnsureBgr8VisualizationCanvas to CV_8UC3 for safe calibration point and reprojection residual overlay.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && channels == 3
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    "CV_8UC3 clones directly; CV_8UC1/C4 convert to BGR; CV_16U/CV_32F convert to single-channel gray, min-max scale to 8-bit, and expand to CV_8UC3.",
                    "Optional visualization Image output is always CV_8UC3; calibration solver math runs in double-precision point coordinates.",
                    "8-bit BGR visualization canvas domain; point pair coordinates remain unscaled.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(depth, 2,
                "Unsupported 2-channel reference image layout; expected 1, 3, or 4 channels.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var channels in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, channels,
                    "Unsupported reference image bit depth for BGR8 calibration visualization canvas normalization.",
                    "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for optional CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA reference images.",
            "Explicit channel/depth normalization to CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            "Optional visualization Image output is always CV_8UC3.",
            "8-bit BGR visualization canvas domain; solver geometry uses double-precision coordinates.",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string failureCode) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before native execution.",
            "Not applicable.", ImageContractInputValuePolicy.Any, failureCode, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
