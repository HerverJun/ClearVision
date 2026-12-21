// MinEnclosingGeometryCore.cs
// 最小外接几何体与鲁棒圆/圆弧拟合纯托管核心（零 OpenCV 依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct GeometryPoint2D(double X, double Y);
internal readonly record struct CircleModel2D(double CenterX, double CenterY, double Radius);
internal readonly record struct MinEnclosingGeometryLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct ArcFitResult2D(
    bool Success, CircleModel2D Circle, GeometryPoint2D[] Inliers,
    double StartAngle, double EndAngle, double ArcAngle, string? Error = null);

internal readonly record struct RobustCircleFitResult2D(
    bool Success, CircleModel2D Circle, GeometryPoint2D[] Inliers, bool[] InlierMask,
    double MeanResidual, double MaxResidual, string? Error = null);

internal readonly record struct MinEnclosingParameters(
    string Operation, double Threshold, int MinArea, string ContourSelection,
    int RansacIterations, double RansacInlierThreshold, double MinArcAngle, double MaxArcAngle,
    double OutlierRatio, bool CheckConditionNumber);

internal static class MinEnclosingGeometryCore
{
    public const string ImageInputPort = "Image";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public const int MaxSupportedCanvasDimension = 32768;
    public const int LineBisectMaxSpan = 8192;

    public const string DefaultOperation = "SmallestCircle";
    public const double DefaultThreshold = 127.0;
    public const int DefaultMinArea = 100;
    public const string DefaultContourSelection = "LargestContour";
    public const int DefaultRansacIterations = 500;
    public const double DefaultRansacInlierThreshold = 2.0;
    public const double DefaultMinArcAngle = 30.0;
    public const double DefaultMaxArcAngle = 330.0;
    public const double DefaultOutlierRatio = 0.3;
    public const bool DefaultCheckConditionNumber = true;

    private const double MaxReasonableCircleRadius = 1e6;
    private const uint ArcSeedSalt = 0x9E3779B9u;
    private const uint CircleSeedSalt = 0x85EBCA6Bu;
    private static readonly string[] DeclaredInputPorts = [ImageInputPort];

    public static string? ResolveOperation(string? raw) => raw is null
        ? DefaultOperation
        : raw.Trim().ToLowerInvariant() switch
        {
            "smallestcircle" => "SmallestCircle",
            "minarearect" => "MinAreaRect",
            "minareatriangle" => "MinAreaTriangle",
            "convexhull" => "ConvexHull",
            "fitarc" => "FitArc",
            "fitcirclerobust" => "FitCircleRobust",
            "fitellipsedirect" or "fitellipse" => "FitEllipseDirect",
            _ => null
        };

    public static string? ResolveContourSelection(string? raw) => raw is null
        ? DefaultContourSelection
        : raw.Trim().ToLowerInvariant() switch
        {
            "largestcontour" => "LargestContour",
            "allcontours" => "AllContours",
            "firstcontour" => "FirstContour",
            _ => null
        };

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        _ = TryResolveAndValidateParameters(@operator, out _, out var validation);
        return validation;
    }

    public static bool TryResolveAndValidateParameters(
        Operator @operator,
        out MinEnclosingParameters parameters,
        out ValidationResult validation)
    {
        parameters = default;

        string? operation = DefaultOperation;
        if (HasExplicitParameterValue(@operator, "Operation", out var rawOperation))
        {
            operation = ResolveOperation(rawOperation as string ?? Convert.ToString(rawOperation, CultureInfo.InvariantCulture));
            if (operation is null)
                return Fail("Unsupported Operation for MinEnclosingGeometry.", out validation);
        }

        if (!TryReadStrictDoubleParam(@operator, "Threshold", DefaultThreshold, out var threshold) || threshold < 0.0 || threshold > 255.0)
            return Fail("Threshold must be a finite number between 0 and 255.", out validation);

        if (!TryReadStrictIntParam(@operator, "MinArea", DefaultMinArea, out var minArea) || minArea < 0)
            return Fail("MinArea must be a non-negative integer.", out validation);

        string? contourSelection = DefaultContourSelection;
        if (HasExplicitParameterValue(@operator, "ContourSelection", out var rawSelection))
        {
            contourSelection = ResolveContourSelection(rawSelection as string ?? Convert.ToString(rawSelection, CultureInfo.InvariantCulture));
            if (contourSelection is null)
                return Fail("ContourSelection must be LargestContour, AllContours, or FirstContour.", out validation);
        }

        if (!TryReadStrictBoolParam(@operator, "CheckConditionNumber", DefaultCheckConditionNumber, out var checkCondition))
            return Fail("CheckConditionNumber must be a valid boolean.", out validation);

        var ransacIterations = DefaultRansacIterations;
        var ransacThreshold = DefaultRansacInlierThreshold;
        var outlierRatio = DefaultOutlierRatio;
        if (operation is "FitArc" or "FitCircleRobust")
        {
            if (!TryReadStrictIntParam(@operator, "RansacIterations", DefaultRansacIterations, out ransacIterations) ||
                ransacIterations < 10 || ransacIterations > 5000)
                return Fail("RANSAC iterations must be an integer between 10 and 5000.", out validation);

            if (!TryReadStrictDoubleParam(@operator, "RansacInlierThreshold", DefaultRansacInlierThreshold, out ransacThreshold) ||
                ransacThreshold < 0.1 || ransacThreshold > 50.0)
                return Fail("RANSAC threshold must be a finite number between 0.1 and 50.", out validation);

            if (!TryReadStrictDoubleParam(@operator, "OutlierRatio", DefaultOutlierRatio, out outlierRatio) ||
                outlierRatio < 0.0 || outlierRatio > 0.9)
                return Fail("OutlierRatio must be a finite number between 0.0 and 0.9.", out validation);
        }

        var minArcAngle = DefaultMinArcAngle;
        var maxArcAngle = DefaultMaxArcAngle;
        if (operation == "FitArc")
        {
            if (!TryReadStrictDoubleParam(@operator, "MinArcAngle", DefaultMinArcAngle, out minArcAngle) ||
                minArcAngle < 5.0 || minArcAngle > 350.0)
                return Fail("MinArcAngle must be a finite number between 5 and 350 degrees.", out validation);

            if (!TryReadStrictDoubleParam(@operator, "MaxArcAngle", DefaultMaxArcAngle, out maxArcAngle) ||
                maxArcAngle < 10.0 || maxArcAngle > 360.0)
                return Fail("MaxArcAngle must be a finite number between 10 and 360 degrees.", out validation);

            if (minArcAngle > maxArcAngle)
                return Fail("MinArcAngle cannot be greater than MaxArcAngle.", out validation);
        }

        parameters = new MinEnclosingParameters(
            operation, threshold, minArea, contourSelection,
            ransacIterations, ransacThreshold, minArcAngle, maxArcAngle, outlierRatio, checkCondition);
        validation = ValidationResult.Valid();
        return true;
    }

    public static double NormalizeAngleDegrees(double angleDegrees)
    {
        if (!double.IsFinite(angleDegrees))
            return 0.0;
        var normalized = angleDegrees % 360.0;
        if (normalized < 0.0)
            normalized += 360.0;
        return normalized >= 360.0 || normalized == 0.0 ? 0.0 : normalized;
    }

    public static (double StartAngle, double EndAngle, double ArcAngle) CalculateArcSpanDegrees(IReadOnlyList<double> anglesDegrees)
    {
        if (anglesDegrees is null || anglesDegrees.Count == 0)
            return (0.0, 0.0, 0.0);

        var sorted = new double[anglesDegrees.Count];
        for (var i = 0; i < anglesDegrees.Count; i++)
        {
            if (!double.IsFinite(anglesDegrees[i]))
                return (0.0, 0.0, 0.0);
            sorted[i] = NormalizeAngleDegrees(anglesDegrees[i]);
        }

        if (sorted.Length == 1)
            return (sorted[0], sorted[0], 0.0);

        Array.Sort(sorted);
        var maxGap = -1.0;
        var maxGapIndex = 0;
        for (var i = 0; i < sorted.Length; i++)
        {
            var next = (i + 1) % sorted.Length;
            var gap = next == 0 ? (sorted[0] + 360.0 - sorted[i]) : (sorted[next] - sorted[i]);
            if (gap > maxGap)
            {
                maxGap = gap;
                maxGapIndex = i;
            }
        }

        var startIdx = (maxGapIndex + 1) % sorted.Length;
        return (sorted[startIdx], sorted[maxGapIndex], Math.Clamp(360.0 - maxGap, 0.0, 360.0));
    }

    public static int ComputeDeterministicSeed(IReadOnlyList<GeometryPoint2D> points, uint salt = ArcSeedSalt)
    {
        unchecked
        {
            var hash = 2166136261u ^ salt ^ (uint)points.Count;
            var step = Math.Max(1, points.Count / 64);
            for (var i = 0; i < points.Count; i += step)
            {
                var fx = points[i].X == 0.0 ? 0.0f : (float)points[i].X;
                var fy = points[i].Y == 0.0 ? 0.0f : (float)points[i].Y;
                hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(fx)) * 16777619u;
                hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(fy)) * 16777619u;
            }

            return (int)(hash & 0x7FFFFFFFu);
        }
    }

    public static GeometryPoint2D[] DeduplicatePoints(IReadOnlyList<GeometryPoint2D> points, double gridScale = 10000.0)
    {
        if (points is null || points.Count == 0)
            return [];

        var seen = new HashSet<(long, long)>(points.Count);
        var distinct = new List<GeometryPoint2D>(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                continue;
            if (seen.Add(((long)Math.Round(pt.X * gridScale), (long)Math.Round(pt.Y * gridScale))))
                distinct.Add(pt);
        }

        return distinct.ToArray();
    }

    public static bool TryValidateEllipsePoints(
        IReadOnlyList<GeometryPoint2D> points,
        out GeometryPoint2D[] distinctPoints,
        out string error)
    {
        distinctPoints = DeduplicatePoints(points);
        if (distinctPoints.Length < 5)
        {
            error = "Need at least 5 distinct points for ellipse fitting";
            return false;
        }

        var (eMax, eMin) = ComputeScatterEigenvalues(distinctPoints);
        if (eMax <= 1e-6 || eMin <= 1e-4 || (eMin / eMax) <= 1e-8)
        {
            error = "Points are collinear or degenerate for ellipse fitting";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static ArcFitResult2D FitArcRansac(
        IReadOnlyList<GeometryPoint2D> points,
        int iterations,
        double threshold,
        double minArcAngle,
        double maxArcAngle,
        CancellationToken cancellationToken = default)
    {
        if (points is null || points.Count < 5 || DeduplicatePoints(points).Length < 5)
            return new ArcFitResult2D(false, default, [], 0, 0, 0, "Need at least 5 distinct points for arc fitting");

        var random = new Random(ComputeDeterministicSeed(points, ArcSeedSalt));
        CircleModel2D bestCircle = default;
        var bestInliers = Array.Empty<GeometryPoint2D>();
        double bestStart = 0, bestEnd = 0, bestArc = 0, bestScore = double.MaxValue;

        if (TryRefineCircleLeastSquares(points, out var fullArcSeed) &&
            TryEvaluateArcCandidate(points, fullArcSeed, threshold, minArcAngle, maxArcAngle,
                out var seedInliers, out var seedStart, out var seedEnd, out var seedArc, out var seedScore))
        {
            (bestScore, bestCircle, bestInliers, bestStart, bestEnd, bestArc) =
                (seedScore, fullArcSeed, seedInliers, seedStart, seedEnd, seedArc);
        }

        for (var iter = 0; iter < iterations; iter++)
        {
            if ((iter & 31) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            PickThreeDistinctIndices(random, points.Count, out var i1, out var i2, out var i3);
            if (!TryCreateCircleModel(points[i1], points[i2], points[i3], out var candidate) ||
                !TryEvaluateArcCandidate(points, candidate, threshold, minArcAngle, maxArcAngle,
                    out var inliers, out var start, out var end, out var arc, out var score))
                continue;

            if (score < bestScore || (Math.Abs(score - bestScore) <= 1e-9 && inliers.Length > bestInliers.Length))
                (bestScore, bestCircle, bestInliers, bestStart, bestEnd, bestArc) = (score, candidate, inliers, start, end, arc);
        }

        if (bestCircle.Radius <= 0 || bestInliers.Length < 5)
            return new ArcFitResult2D(false, default, [], 0, 0, 0, "Failed to fit arc - insufficient inliers");

        for (var pass = 0; pass < 4; pass++)
        {
            if (!TryRefineCircleLeastSquares(bestInliers, out var refined) ||
                !TryEvaluateArcCandidate(points, refined, threshold, minArcAngle, maxArcAngle,
                    out var refInliers, out var refStart, out var refEnd, out var refArc, out var refScore))
                break;

            var improvesMsac = refScore < bestScore - 1e-12 ||
                               (Math.Abs(refScore - bestScore) <= 1e-12 && refInliers.Length > bestInliers.Length);
            if (!improvesMsac)
                break;

            (bestScore, bestCircle, bestInliers, bestStart, bestEnd, bestArc) = (refScore, refined, refInliers, refStart, refEnd, refArc);
        }

        return new ArcFitResult2D(true, bestCircle, bestInliers, bestStart, bestEnd, bestArc);
    }

    public static RobustCircleFitResult2D FitCircleRobustMsac(
        IReadOnlyList<GeometryPoint2D> points,
        int iterations,
        double threshold,
        CancellationToken cancellationToken = default)
    {
        if (points is null || points.Count < 5 || DeduplicatePoints(points).Length < 5)
            return new RobustCircleFitResult2D(false, default, [], [], 0, 0, "Need at least 5 distinct points for robust fitting");

        var random = new Random(ComputeDeterministicSeed(points, CircleSeedSalt));
        CircleModel2D bestCircle = default;
        var bestInliers = Array.Empty<GeometryPoint2D>();
        var bestMask = Array.Empty<bool>();
        double bestScore = double.MaxValue, bestMean = 0, bestMax = 0;

        if (TryRefineCircleLeastSquares(points, out var fullCircleSeed) &&
            TryEvaluateCircleCandidate(points, fullCircleSeed, threshold, out var seedInliers, out var seedMask, out var seedMean, out var seedMax, out var seedScore))
        {
            (bestScore, bestCircle, bestInliers, bestMask, bestMean, bestMax) = (seedScore, fullCircleSeed, seedInliers, seedMask, seedMean, seedMax);
        }

        for (var iter = 0; iter < iterations; iter++)
        {
            if ((iter & 31) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            PickThreeDistinctIndices(random, points.Count, out var i1, out var i2, out var i3);
            if (!TryCreateCircleModel(points[i1], points[i2], points[i3], out var candidate) ||
                !TryEvaluateCircleCandidate(points, candidate, threshold, out var inliers, out var mask, out var mean, out var max, out var score))
                continue;

            if (score < bestScore || (Math.Abs(score - bestScore) <= 1e-9 && inliers.Length > bestInliers.Length))
                (bestScore, bestCircle, bestInliers, bestMask, bestMean, bestMax) = (score, candidate, inliers, mask, mean, max);
        }

        if (bestCircle.Radius <= 0 || bestInliers.Length < 5)
            return new RobustCircleFitResult2D(false, default, [], [], 0, 0, "Failed to fit circle - insufficient inliers");

        for (var pass = 0; pass < 4; pass++)
        {
            if (!TryRefineCircleLeastSquares(bestInliers, out var refined) ||
                !TryEvaluateCircleCandidate(points, refined, threshold, out var refInliers, out var refMask, out var refMean, out var refMax, out var refScore))
                break;

            var improvesMsac = refScore < bestScore - 1e-12 ||
                               (Math.Abs(refScore - bestScore) <= 1e-12 && refInliers.Length > bestInliers.Length);
            if (!improvesMsac)
                break;

            (bestScore, bestCircle, bestInliers, bestMask, bestMean, bestMax) = (refScore, refined, refInliers, refMask, refMean, refMax);
        }

        return new RobustCircleFitResult2D(true, bestCircle, bestInliers, bestMask, bestMean, bestMax);
    }

    public static bool TryRefineCircleLeastSquares(IReadOnlyList<GeometryPoint2D> points, out CircleModel2D circle)
    {
        circle = default;
        if (points is null || points.Count < 3)
            return false;

        var n = points.Count;
        double meanX = 0, meanY = 0;
        for (var i = 0; i < n; i++)
        {
            meanX += points[i].X;
            meanY += points[i].Y;
        }
        meanX /= n;
        meanY /= n;

        double scaleSq = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = points[i].X - meanX;
            var dy = points[i].Y - meanY;
            scaleSq += (dx * dx) + (dy * dy);
        }

        var scale = Math.Sqrt(scaleSq / n);
        if (!double.IsFinite(scale) || scale < 1e-9)
            return false;

        double mxx = 0, myy = 0, mxy = 0, mxz = 0, myz = 0, mzz = 0;
        for (var i = 0; i < n; i++)
        {
            var u = (points[i].X - meanX) / scale;
            var v = (points[i].Y - meanY) / scale;
            var z = (u * u) + (v * v);
            mxx += u * u;
            myy += v * v;
            mxy += u * v;
            mxz += u * z;
            myz += v * z;
            mzz += z * z;
        }

        mxx /= n; myy /= n; mxy /= n; mxz /= n; myz /= n; mzz /= n;
        var mz = mxx + myy;
        var covXy = (mxx * myy) - (mxy * mxy);
        var varZ = mzz - (mz * mz);
        var a3 = 4.0 * mz;
        var a2 = (-3.0 * mz * mz) - mzz;
        var a1 = (varZ * mz) + (4.0 * covXy * mz) - (mxz * mxz) - (myz * myz);
        var a0 = (mxz * ((mxz * myy) - (myz * mxy))) + (myz * ((myz * mxx) - (mxz * mxy))) - (varZ * covXy);

        var eta = 0.0;
        for (var iter = 0; iter < 20; iter++)
        {
            var f = a0 + (eta * (a1 + (eta * (a2 + (eta * a3)))));
            var df = a1 + (eta * ((2.0 * a2) + (eta * 3.0 * a3)));
            if (!double.IsFinite(f) || !double.IsFinite(df) || Math.Abs(df) < 1e-18)
                break;
            var nextEta = Math.Max(0.0, eta - (f / df));
            if (Math.Abs(nextEta - eta) < 1e-12)
            {
                eta = nextEta;
                break;
            }
            eta = nextEta;
        }

        var det = ((mxx - eta) * (myy - eta)) - (mxy * mxy);
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-12)
            return false;

        var uc = ((mxz * (myy - eta)) - (myz * mxy)) / (2.0 * det);
        var vc = ((myz * (mxx - eta)) - (mxz * mxy)) / (2.0 * det);
        var rNormSq = (uc * uc) + (vc * vc) + mz;
        if (!double.IsFinite(rNormSq) || rNormSq <= 0.0)
            return false;

        var cx = meanX + (uc * scale);
        var cy = meanY + (vc * scale);
        var radius = Math.Sqrt(rNormSq) * scale;
        RefineCircleGeometricLm(points, ref cx, ref cy, ref radius);
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius <= 0.0 || radius > MaxReasonableCircleRadius)
            return false;

        circle = new CircleModel2D(cx, cy, radius);
        return true;
    }

    private static void RefineCircleGeometricLm(IReadOnlyList<GeometryPoint2D> points, ref double cx, ref double cy, ref double r)
    {
        var lambda = 1e-3;
        var currentCost = ComputeOrthogonalCircleCost(points, cx, cy, r);
        if (!double.IsFinite(currentCost))
            return;

        for (var iter = 0; iter < 20; iter++)
        {
            double h00 = lambda, h01 = 0, h02 = 0, h11 = lambda, h12 = 0, h22 = lambda;
            double g0 = 0, g1 = 0, g2 = 0;
            for (var i = 0; i < points.Count; i++)
            {
                var dx = points[i].X - cx;
                var dy = points[i].Y - cy;
                var dist = Math.Sqrt((dx * dx) + (dy * dy));
                if (dist <= 1e-9 || !double.IsFinite(dist))
                    continue;
                var j0 = -dx / dist;
                var j1 = -dy / dist;
                var res = dist - r;
                h00 += j0 * j0; h01 += j0 * j1; h02 -= j0;
                h11 += j1 * j1; h12 -= j1; h22 += 1.0;
                g0 += j0 * res; g1 += j1 * res; g2 -= res;
            }

            if (!TrySolveSymmetric3x3(h00, h01, h02, h11, h12, h22, -g0, -g1, -g2, out var dCx, out var dCy, out var dR))
                break;

            var nextCx = cx + dCx;
            var nextCy = cy + dCy;
            var nextR = r + dR;
            if (nextR > 0.0 && nextR <= MaxReasonableCircleRadius)
            {
                var nextCost = ComputeOrthogonalCircleCost(points, nextCx, nextCy, nextR);
                if (nextCost < currentCost)
                {
                    (cx, cy, r, currentCost) = (nextCx, nextCy, nextR, nextCost);
                    lambda = Math.Max(1e-9, lambda * 0.3);
                    if (((dCx * dCx) + (dCy * dCy) + (dR * dR)) < 1e-16)
                        break;
                    continue;
                }
            }
            lambda = Math.Min(1e6, lambda * 3.0);
        }
    }

    private static double ComputeOrthogonalCircleCost(IReadOnlyList<GeometryPoint2D> points, double cx, double cy, double r)
    {
        double cost = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var dx = points[i].X - cx;
            var dy = points[i].Y - cy;
            var res = Math.Sqrt((dx * dx) + (dy * dy)) - r;
            cost += res * res;
        }
        return cost;
    }

    private static bool TrySolveSymmetric3x3(
        double a00, double a01, double a02, double a11, double a12, double a22,
        double b0, double b1, double b2, out double x0, out double x1, out double x2)
    {
        (x0, x1, x2) = (0, 0, 0);
        var c00 = (a11 * a22) - (a12 * a12);
        var c01 = (a02 * a12) - (a01 * a22);
        var c02 = (a01 * a12) - (a02 * a11);
        var det = (a00 * c00) + (a01 * c01) + (a02 * c02);
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-15)
            return false;
        var c11 = (a00 * a22) - (a02 * a02);
        var c12 = (a01 * a02) - (a00 * a12);
        var c22 = (a00 * a11) - (a01 * a01);
        x0 = ((c00 * b0) + (c01 * b1) + (c02 * b2)) / det;
        x1 = ((c01 * b0) + (c11 * b1) + (c12 * b2)) / det;
        x2 = ((c02 * b0) + (c12 * b1) + (c22 * b2)) / det;
        return double.IsFinite(x0) && double.IsFinite(x1) && double.IsFinite(x2);
    }

    public static double CalculatePointDistributionCondition(IReadOnlyList<GeometryPoint2D> points)
    {
        if (points is null || points.Count < 3)
            return double.MaxValue;
        var (eMax, eMin) = ComputeScatterEigenvalues(points);
        return eMin < 1e-10 || !double.IsFinite(eMax) || !double.IsFinite(eMin) ? double.MaxValue : eMax / eMin;
    }

    public static double CalculateCircleFitCondition(IReadOnlyList<GeometryPoint2D> points, CircleModel2D circle)
    {
        if (points is null || points.Count < 3)
            return double.MaxValue;

        double a00 = 0, a01 = 0, a02 = 0, a11 = 0, a12 = 0, a22 = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var dx = points[i].X - circle.CenterX;
            var dy = points[i].Y - circle.CenterY;
            var r = Math.Sqrt((dx * dx) + (dy * dy));
            if (r < 1e-6 || !double.IsFinite(r))
                continue;

            var dfdx = -dx / r;
            var dfdy = -dy / r;
            a00 += dfdx * dfdx;
            a01 += dfdx * dfdy;
            a02 -= dfdx;
            a11 += dfdy * dfdy;
            a12 -= dfdy;
            a22 += 1.0;
        }

        var (lambdaMax, lambdaMin) = ComputeSymmetric3x3EigenExtrema(a00, a01, a02, a11, a12, a22);
        return lambdaMin < 1e-10 || lambdaMax < 1e-10 || !double.IsFinite(lambdaMax) || !double.IsFinite(lambdaMin)
            ? double.MaxValue
            : lambdaMax / lambdaMin;
    }

    public static double CalculateEllipseCondition(double axisA, double axisB)
    {
        var ratio = Math.Max(axisA, axisB) / Math.Max(Math.Min(axisA, axisB), 1.0);
        return ratio * ratio;
    }

    public static bool TryCreateCircleModel(GeometryPoint2D p1, GeometryPoint2D p2, GeometryPoint2D p3, out CircleModel2D circle)
    {
        circle = default;
        double dx2 = p2.X - p1.X, dy2 = p2.Y - p1.Y;
        double dx3 = p3.X - p1.X, dy3 = p3.Y - p1.Y;
        var d12Sq = (dx2 * dx2) + (dy2 * dy2);
        var d13Sq = (dx3 * dx3) + (dy3 * dy3);
        var d23Sq = ((p2.X - p3.X) * (p2.X - p3.X)) + ((p2.Y - p3.Y) * (p2.Y - p3.Y));
        var maxSideSq = Math.Max(d12Sq, Math.Max(d13Sq, d23Sq));
        var cross = (dx2 * dy3) - (dy2 * dx3);
        if (maxSideSq < 1e-8 || Math.Abs(cross) <= Math.Max(1e-6, 1e-6 * maxSideSq))
            return false;

        var denom = 2.0 * cross;
        var ux = ((d12Sq * dy3) - (d13Sq * dy2)) / denom;
        var uy = ((dx2 * d13Sq) - (dx3 * d12Sq)) / denom;
        double cx = p1.X + ux, cy = p1.Y + uy, r = Math.Sqrt((ux * ux) + (uy * uy));
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(r) || r <= 0.0 || r > MaxReasonableCircleRadius)
            return false;

        circle = new CircleModel2D(cx, cy, r);
        return true;
    }

    public static double DistancePointToCircle(GeometryPoint2D point, CircleModel2D circle)
    {
        double dx = point.X - circle.CenterX, dy = point.Y - circle.CenterY;
        return Math.Sqrt((dx * dx) + (dy * dy)) - circle.Radius;
    }

    private static bool TryEvaluateArcCandidate(
        IReadOnlyList<GeometryPoint2D> points, CircleModel2D candidate, double threshold, double minArcAngle, double maxArcAngle,
        out GeometryPoint2D[] inliers, out double startAngle, out double endAngle, out double arcAngle, out double msacScore)
    {
        if (!TryEvaluateCircleCandidate(points, candidate, threshold, out inliers, out _, out _, out _, out msacScore))
        {
            startAngle = endAngle = arcAngle = 0.0;
            return false;
        }

        var angles = new double[inliers.Length];
        for (var i = 0; i < inliers.Length; i++)
            angles[i] = Math.Atan2(inliers[i].Y - candidate.CenterY, inliers[i].X - candidate.CenterX) * (180.0 / Math.PI);

        (startAngle, endAngle, arcAngle) = CalculateArcSpanDegrees(angles);
        if (arcAngle >= minArcAngle && arcAngle <= maxArcAngle)
            return true;

        inliers = [];
        return false;
    }

    private static bool TryEvaluateCircleCandidate(
        IReadOnlyList<GeometryPoint2D> points, CircleModel2D candidate, double threshold,
        out GeometryPoint2D[] inliers, out bool[] inlierMask, out double meanResidual, out double maxResidual, out double msacScore)
    {
        var inlierPoints = new List<GeometryPoint2D>(points.Count);
        inlierMask = new bool[points.Count];
        double inlierSum = 0.0;
        var thresholdSq = threshold * threshold;
        msacScore = 0.0;
        maxResidual = 0.0;

        for (var i = 0; i < points.Count; i++)
        {
            var residual = Math.Abs(DistancePointToCircle(points[i], candidate));
            if (residual <= threshold)
            {
                inlierMask[i] = true;
                inlierPoints.Add(points[i]);
                inlierSum += residual;
                msacScore += residual * residual;
                if (residual > maxResidual)
                    maxResidual = residual;
            }
            else
            {
                msacScore += thresholdSq;
            }
        }

        if (inlierPoints.Count < 5)
        {
            inliers = [];
            meanResidual = 0.0;
            return false;
        }

        inliers = inlierPoints.ToArray();
        meanResidual = inlierSum / inliers.Length;
        return true;
    }

    private static void PickThreeDistinctIndices(Random random, int count, out int i1, out int i2, out int i3)
    {
        i1 = random.Next(count);
        i2 = random.Next(count - 1);
        if (i2 >= i1)
            i2++;
        i3 = random.Next(count - 2);
        int low = Math.Min(i1, i2), high = Math.Max(i1, i2);
        if (i3 >= low)
            i3++;
        if (i3 >= high)
            i3++;
    }

    private static (double EMax, double EMin) ComputeScatterEigenvalues(IReadOnlyList<GeometryPoint2D> points)
    {
        double meanX = 0, meanY = 0;
        for (var i = 0; i < points.Count; i++)
        {
            meanX += points[i].X;
            meanY += points[i].Y;
        }
        meanX /= points.Count;
        meanY /= points.Count;

        double sxx = 0, syy = 0, sxy = 0;
        for (var i = 0; i < points.Count; i++)
        {
            double dx = points[i].X - meanX, dy = points[i].Y - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        double trace = sxx + syy, diff = sxx - syy;
        var disc = Math.Sqrt((diff * diff) + (4.0 * sxy * sxy));
        return (0.5 * (trace + disc), Math.Max(0.0, 0.5 * (trace - disc)));
    }

    private static (double MaxEigenvalue, double MinEigenvalue) ComputeSymmetric3x3EigenExtrema(
        double a00, double a01, double a02, double a11, double a12, double a22)
    {
        var m = new double[3, 3] { { a00, a01, a02 }, { a01, a11, a12 }, { a02, a12, a22 } };
        for (var iter = 0; iter < 24; iter++)
        {
            int p = 0, q = 1;
            var maxOff = Math.Abs(m[0, 1]);
            if (Math.Abs(m[0, 2]) > maxOff) { p = 0; q = 2; maxOff = Math.Abs(m[0, 2]); }
            if (Math.Abs(m[1, 2]) > maxOff) { p = 1; q = 2; maxOff = Math.Abs(m[1, 2]); }

            var diagScale = Math.Abs(m[0, 0]) + Math.Abs(m[1, 1]) + Math.Abs(m[2, 2]);
            if (maxOff <= 1e-14 * Math.Max(1.0, diagScale))
                break;

            var apq = m[p, q];
            var tau = (m[q, q] - m[p, p]) / (2.0 * apq);
            var t = tau >= 0.0 ? 1.0 / (tau + Math.Sqrt(1.0 + (tau * tau))) : -1.0 / (-tau + Math.Sqrt(1.0 + (tau * tau)));
            var c = 1.0 / Math.Sqrt(1.0 + (t * t));
            var s = t * c;

            m[p, p] -= t * apq;
            m[q, q] += t * apq;
            m[p, q] = m[q, p] = 0.0;

            var r = 3 - p - q;
            double mrp = m[r, p], mrq = m[r, q];
            m[r, p] = m[p, r] = (c * mrp) - (s * mrq);
            m[r, q] = m[q, r] = (s * mrp) + (c * mrq);
        }

        return (Math.Max(m[0, 0], Math.Max(m[1, 1], m[2, 2])), Math.Min(m[0, 0], Math.Min(m[1, 1], m[2, 2])));
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
            return true;

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            List<string>? matches = null;
            foreach (var key in inputs.Keys)
            {
                if (string.Equals(key, canonicalPort, StringComparison.OrdinalIgnoreCase))
                {
                    matches ??= new List<string>(2);
                    matches.Add(key);
                }
            }

            if (matches is null || matches.Count == 0)
                continue;

            if (matches.Count > 1)
            {
                error = $"Conflicting case-insensitive keys for input port '{canonicalPort}': {string.Join(", ", matches)}.";
                return false;
            }

            var existingKey = matches[0];
            if (!string.Equals(existingKey, canonicalPort, StringComparison.Ordinal))
            {
                var value = inputs[existingKey];
                inputs.Remove(existingKey);
                inputs[canonicalPort] = value;
            }
        }

        return true;
    }

    public static IReadOnlyList<MinEnclosingGeometryLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = LineBisectMaxSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<MinEnclosingGeometryLineSegment>();
        BisectLineSegmentRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectLineSegmentRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<MinEnclosingGeometryLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new MinEnclosingGeometryLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectLineSegmentRecursive(x1, y1, mx, my, maxSpan, output);
        BisectLineSegmentRecursive(mx, my, x2, y2, maxSpan, output);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        value = double.NaN;
        const NumberStyles styles = NumberStyles.Float;
        switch (raw)
        {
            case bool: return false;
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s: value = s; return true;
            case byte b: value = b; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s: return double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd): value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return double.TryParse(je.GetString()?.Trim(), styles, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            default:
                return false;
        }
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        value = 0;
        switch (raw)
        {
            case bool: return false;
            case int i: value = i; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case short s: value = s; return true;
            case byte b: value = b; return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d); return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f); return true;
            case string s: return int.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji): value = ji; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return int.TryParse(je.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        value = false;
        switch (raw)
        {
            case bool b: value = b; return true;
            case string s: return bool.TryParse(s.Trim(), out value);
            case JsonElement je when je.ValueKind is JsonValueKind.True or JsonValueKind.False: value = je.GetBoolean(); return true;
            case JsonElement { ValueKind: JsonValueKind.String } je: return bool.TryParse(je.GetString()?.Trim(), out value);
            default: return false;
        }
    }

    private static bool Fail(string message, out ValidationResult validation)
    {
        validation = ValidationResult.Invalid(message);
        return false;
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value is null || parameter.Value is JsonElement { ValueKind: JsonValueKind.Null })
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }
}

public sealed class MinEnclosingGeometryImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var targetPorts = imageInputPorts is { Count: > 0 } ? imageInputPorts : [MinEnclosingGeometryCore.ImageInputPort];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            MinEnclosingGeometryCore.AdmittedDepths,
            MinEnclosingGeometryCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for minimum enclosing geometry and robust arc/circle/ellipse fitting; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow.",
            static (depth, channels) =>
                depth == MinEnclosingGeometryCore.DepthCv8U && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
            "Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling before binary thresholding and contour extraction.",
            "Output Image is a CV_8UC3 visualization canvas with contours, enclosing geometry/fitted curves, and measurement labels overlaid using safe local SubMat drawing.",
            "Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT.",
            evidence,
            failureCode: MinEnclosingGeometryCore.FailureCodeNonFiniteInput,
            inputValuePolicy: static depth =>
                depth is MinEnclosingGeometryCore.DepthCv32F or MinEnclosingGeometryCore.DepthCv64F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            MinEnclosingGeometryCore.AdmittedDepths,
            MinEnclosingGeometryCore.RejectedChannels,
            "Two-channel images are outside the supported MinEnclosingGeometry input contract (supported channels: 1, 3, 4).",
            MinEnclosingGeometryCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            MinEnclosingGeometryCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not supported for MinEnclosingGeometry input images.",
            MinEnclosingGeometryCore.FailureCodeDepthUnsupported,
            evidence));

        return targetPorts.Select(port => new ImageInputContract(
            port,
            MinEnclosingGeometryCore.AdmittedDepths,
            MinEnclosingGeometryCore.AdmittedChannels,
            [MinEnclosingGeometryCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling.",
            "Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px.",
            "Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F",
            MinEnclosingGeometryCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
