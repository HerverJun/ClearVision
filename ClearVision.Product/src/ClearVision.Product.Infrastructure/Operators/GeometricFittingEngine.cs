// GeometricFittingEngine.cs
// 纯托管工业级几何图元鲁棒拟合引擎（零 OpenCV 依赖）：
// 1. 直线拟合：加权正交总体最小二乘（2x2 协方差主特征向量 TLS）+ Huber / Tukey Biweight IRLS + 内点真实投影线段跨度；
// 2. 圆拟合：Taubin (1991) 归一化代数种子（消除短圆弧 Kåsa 曲率坍缩偏置）+ 阻尼 Gauss-Newton 几何正交距离单调 IRLS；
// 3. 椭圆拟合：Halíř & Flusser (1998) 分块正定直接椭圆拟合（严格满足 4AC - B^2 > 0）+ Sampson 几何距离 IRLS 与可选 RANSAC 最小子集初值。

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 纯托管二维亚像素点坐标（零 OpenCV 依赖）。
/// </summary>
public readonly record struct GeoPoint2D(double X, double Y);

/// <summary>
/// 几何拟合鲁棒估计器模式。
/// </summary>
public enum GeoRobustEstimator
{
    L2 = 0,
    Huber = 1,
    Tukey = 2,
    Ransac = 3,
    RansacHuber = 4,
    RansacTukey = 5
}

/// <summary>
/// 纯托管直线鲁棒拟合结果。
/// </summary>
public sealed record GeoLineFitResult(
    bool Success,
    double Vx,
    double Vy,
    double X0,
    double Y0,
    double AngleDegrees,
    double SegmentStartX,
    double SegmentStartY,
    double SegmentEndX,
    double SegmentEndY,
    double SegmentLength,
    int InlierCount,
    double InlierRatio,
    double InlierResidualMean,
    double InlierResidualRmse,
    double InlierResidualMax,
    double AllResidualMean,
    double AllResidualMax,
    double RobustScale,
    double UncertaintyPx,
    int Iterations,
    bool Converged,
    IReadOnlyList<double> Weights,
    string FailureReason)
{
    public static GeoLineFitResult Failure(string reason) =>
        new(
            false,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            0.0,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            false,
            Array.Empty<double>(),
            reason);
}

/// <summary>
/// 纯托管圆/圆弧鲁棒拟合结果。
/// </summary>
public sealed record GeoCircleFitResult(
    bool Success,
    double CenterX,
    double CenterY,
    double Radius,
    double AngularSpanDegrees,
    int InlierCount,
    double InlierRatio,
    double InlierResidualMean,
    double InlierResidualRmse,
    double InlierResidualMax,
    double AllResidualMean,
    double AllResidualMax,
    double RobustScale,
    double UncertaintyPx,
    int Iterations,
    bool Converged,
    IReadOnlyList<double> Weights,
    string FailureReason)
{
    public static GeoCircleFitResult Failure(string reason) =>
        new(
            false,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            0.0,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            false,
            Array.Empty<double>(),
            reason);
}

/// <summary>
/// 纯托管椭圆鲁棒拟合结果（MajorAxis >= MinorAxis，AngleDegrees 为长轴方向角 [0, 180)）。
/// </summary>
public sealed record GeoEllipseFitResult(
    bool Success,
    double CenterX,
    double CenterY,
    double MajorAxis,
    double MinorAxis,
    double AngleDegrees,
    int InlierCount,
    double InlierRatio,
    double InlierResidualMean,
    double InlierResidualRmse,
    double InlierResidualMax,
    double AllResidualMean,
    double AllResidualMax,
    double RobustScale,
    double UncertaintyPx,
    int Iterations,
    bool Converged,
    IReadOnlyList<double> Weights,
    string FailureReason)
{
    public static GeoEllipseFitResult Failure(string reason) =>
        new(
            false,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            0.0,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            false,
            Array.Empty<double>(),
            reason);
}

/// <summary>
/// 纯托管工业几何拟合引擎（对标 HALCON fit_line_contour_xld / fit_circle_contour_xld / fit_ellipse_contour_xld 的 geohuber/geotukey 模式）。
/// </summary>
public static class GeometricFittingEngine
{
    private const double HuberTuningConstant = 1.345;
    private const double TukeyTuningConstant = 4.685;
    private const double MadToGaussianSigma = 1.4826;
    private const double InlierWeightCutoff = 0.10;
    private const double SubpixelUncertaintyFloorPx = 0.02;
    private const double MaxRadiusToSpanRatio = 1e5;
    private const double MaxEllipseAspectRatio = 1e4;

    // =========================================================================
    // 1. Line Fitting: Weighted Orthogonal TLS + Huber/Tukey IRLS + True Span
    // =========================================================================

    public static GeoLineFitResult FitLine(
        ReadOnlySpan<GeoPoint2D> rawPoints,
        GeoRobustEstimator estimator = GeoRobustEstimator.Tukey,
        int ransacIterations = 200,
        double ransacInlierThreshold = 2.0,
        int maxIrlsIterations = 25,
        CancellationToken cancellationToken = default)
    {
        var points = FilterFinitePoints(rawPoints);
        if (points.Length < 2)
        {
            return GeoLineFitResult.Failure("Line fit requires at least 2 finite points.");
        }

        var span = ComputeBoundingSpan(points);
        if (span < 1e-7)
        {
            return GeoLineFitResult.Failure("Degenerate line: input points are coincident.");
        }

        var effectiveThreshold = double.IsFinite(ransacInlierThreshold) && ransacInlierThreshold > 1e-4
            ? ransacInlierThreshold
            : 2.0;
        var scaleFloor = Math.Max(0.04, span * 1e-5);
        var weights = new double[points.Length];
        Array.Fill(weights, 1.0);

        var usesRansac = estimator is GeoRobustEstimator.Ransac or GeoRobustEstimator.RansacHuber or GeoRobustEstimator.RansacTukey;
        var usesIrls = estimator is GeoRobustEstimator.Huber or GeoRobustEstimator.Tukey or GeoRobustEstimator.RansacHuber or GeoRobustEstimator.RansacTukey;
        var isTukey = estimator is GeoRobustEstimator.Tukey or GeoRobustEstimator.RansacTukey;

        LineSeed model;
        if (usesRansac)
        {
            if (!TrySeedLineRansac(points, Math.Clamp(ransacIterations, 10, 10000), effectiveThreshold, cancellationToken, out model, out var ransacMask))
            {
                return GeoLineFitResult.Failure("RANSAC failed to find a non-degenerate 2-point line hypothesis.");
            }

            for (var i = 0; i < points.Length; i++)
            {
                weights[i] = ransacMask[i] ? 1.0 : 0.0;
            }

            if (TryFitWeightedLineTls(points, weights, out var refinedRansac))
            {
                model = refinedRansac;
            }
        }
        else
        {
            if (!TryFitWeightedLineTls(points, weights, out model))
            {
                return GeoLineFitResult.Failure("Weighted orthogonal line fit is degenerate.");
            }
        }

        var consensusBand = usesRansac ? effectiveThreshold * 1.5 : (double?)null;
        var converged = !usesIrls;
        var iterations = 0;
        var residuals = new double[points.Length];
        ComputeSignedLineResiduals(points, model, residuals);

        if (usesIrls && !usesRansac)
        {
            // 非 RANSAC 初值来自全体 L2 TLS，可能被离群点平移拉偏截距；先按有符号残差中位数重对齐法向截距
            var medianShift = ComputeMedianCopy(residuals);
            if (double.IsFinite(medianShift) && Math.Abs(medianShift) > 0.0)
            {
                model = new LineSeed(model.Vx, model.Vy, model.X0 - (medianShift * model.Vy), model.Y0 + (medianShift * model.Vx));
                ComputeSignedLineResiduals(points, model, residuals);
            }
        }

        var robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 2);

        if (usesIrls)
        {
            var maxIters = Math.Clamp(maxIrlsIterations, 1, 100);
            var warmStartIters = (!usesRansac && isTukey && maxIters > 1) ? Math.Min(2, maxIters - 1) : 0;
            for (var iter = 0; iter < maxIters; iter++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                iterations = iter + 1;

                ComputeSignedLineResiduals(points, model, residuals);
                robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 2);
                var useTukeyNow = isTukey && iter >= warmStartIters;
                UpdateMWeights(residuals, robustScale, useTukeyNow, weights);

                if (CountPositiveWeights(weights, InlierWeightCutoff) < 2 || !TryFitWeightedLineTls(points, weights, out var next))
                {
                    break;
                }

                if ((next.Vx * model.Vx) + (next.Vy * model.Vy) < 0.0)
                {
                    next = new LineSeed(-next.Vx, -next.Vy, next.X0, next.Y0);
                }

                var cosSim = Math.Clamp(Math.Abs((next.Vx * model.Vx) + (next.Vy * model.Vy)), 0.0, 1.0);
                var angleStep = Math.Acos(cosSim);
                var offsetStep = Math.Abs((-next.Vy * (next.X0 - model.X0)) + (next.Vx * (next.Y0 - model.Y0)));
                model = next;

                if (iter >= warmStartIters && angleStep < 1e-7 && offsetStep < 1e-7)
                {
                    converged = true;
                    break;
                }
            }

            ComputeSignedLineResiduals(points, model, residuals);
            robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 2);
            UpdateMWeights(residuals, robustScale, isTukey, weights);
        }
        else if (estimator == GeoRobustEstimator.Ransac)
        {
            ComputeSignedLineResiduals(points, model, residuals);
            for (var i = 0; i < points.Length; i++)
            {
                weights[i] = Math.Abs(residuals[i]) <= effectiveThreshold ? 1.0 : 0.0;
            }
        }

        var tMin = double.PositiveInfinity;
        var tMax = double.NegativeInfinity;
        var firstProj = 0.0;
        var lastProj = 0.0;
        var foundFirst = false;

        for (var i = 0; i < points.Length; i++)
        {
            if (weights[i] < InlierWeightCutoff)
            {
                continue;
            }

            var t = ((points[i].X - model.X0) * model.Vx) + ((points[i].Y - model.Y0) * model.Vy);
            if (t < tMin)
            {
                tMin = t;
            }

            if (t > tMax)
            {
                tMax = t;
            }

            if (!foundFirst)
            {
                firstProj = t;
                foundFirst = true;
            }

            lastProj = t;
        }

        if (!double.IsFinite(tMin) || !double.IsFinite(tMax))
        {
            return GeoLineFitResult.Failure("No valid line inliers remained after robust filtering.");
        }

        double startT = tMin;
        double endT = tMax;
        var vx = model.Vx;
        var vy = model.Vy;
        if (foundFirst && lastProj < firstProj)
        {
            startT = tMax;
            endT = tMin;
            vx = -vx;
            vy = -vy;
        }

        var segStartX = model.X0 + (startT * model.Vx);
        var segStartY = model.Y0 + (startT * model.Vy);
        var segEndX = model.X0 + (endT * model.Vx);
        var segEndY = model.Y0 + (endT * model.Vy);
        var segLen = Math.Abs(tMax - tMin);
        var angleDeg = Math.Atan2(vy, vx) * 180.0 / Math.PI;

        var stats = ComputeResidualSummary(residuals, weights, dof: 2);
        return new GeoLineFitResult(
            true,
            vx,
            vy,
            model.X0,
            model.Y0,
            angleDeg,
            segStartX,
            segStartY,
            segEndX,
            segEndY,
            segLen,
            stats.InlierCount,
            stats.InlierRatio,
            stats.InlierMean,
            stats.InlierRmse,
            stats.InlierMax,
            stats.AllMean,
            stats.AllMax,
            robustScale,
            stats.UncertaintyPx,
            iterations,
            converged,
            weights,
            string.Empty);
    }

    // =========================================================================
    // 2. Circle Fitting: Taubin (1991) Seed + Damped Gauss-Newton Geometric IRLS
    // =========================================================================

    public static GeoCircleFitResult FitCircle(
        ReadOnlySpan<GeoPoint2D> rawPoints,
        GeoRobustEstimator estimator = GeoRobustEstimator.Tukey,
        int ransacIterations = 200,
        double ransacInlierThreshold = 2.0,
        int maxIrlsIterations = 30,
        CancellationToken cancellationToken = default)
    {
        var points = FilterFinitePoints(rawPoints);
        if (points.Length < 3)
        {
            return GeoCircleFitResult.Failure("Circle fit requires at least 3 finite points.");
        }

        var span = ComputeBoundingSpan(points);
        if (span < 1e-7)
        {
            return GeoCircleFitResult.Failure("Degenerate circle: input points are coincident.");
        }

        var maxAllowedRadius = span * MaxRadiusToSpanRatio;
        var effectiveThreshold = double.IsFinite(ransacInlierThreshold) && ransacInlierThreshold > 1e-4
            ? ransacInlierThreshold
            : 2.0;
        var scaleFloor = Math.Max(0.04, span * 1e-5);
        var weights = new double[points.Length];
        Array.Fill(weights, 1.0);

        var usesRansac = estimator is GeoRobustEstimator.Ransac or GeoRobustEstimator.RansacHuber or GeoRobustEstimator.RansacTukey;
        var usesIrls = estimator is GeoRobustEstimator.Huber or GeoRobustEstimator.Tukey or GeoRobustEstimator.RansacHuber or GeoRobustEstimator.RansacTukey;
        var isTukey = estimator is GeoRobustEstimator.Tukey or GeoRobustEstimator.RansacTukey;

        CircleSeed model;
        if (usesRansac)
        {
            if (!TrySeedCircleRansac(points, Math.Clamp(ransacIterations, 10, 10000), effectiveThreshold, maxAllowedRadius, cancellationToken, out model, out var ransacMask))
            {
                return GeoCircleFitResult.Failure("RANSAC failed to find a non-collinear 3-point circle hypothesis.");
            }

            for (var i = 0; i < points.Length; i++)
            {
                weights[i] = ransacMask[i] ? 1.0 : 0.0;
            }

            if (TryFitWeightedCircleTaubin(points, weights, maxAllowedRadius, out var taubinRefined))
            {
                model = taubinRefined;
            }
        }
        else
        {
            if (!TryFitWeightedCircleTaubin(points, weights, maxAllowedRadius, out model))
            {
                return GeoCircleFitResult.Failure("Taubin algebraic circle fit failed (points are collinear or degenerate).");
            }
        }

        var consensusBand = usesRansac ? effectiveThreshold * 1.5 : (double?)null;
        var residuals = new double[points.Length];
        var trialResiduals = new double[points.Length];
        ComputeSignedCircleResiduals(points, model, residuals);

        if (usesIrls && !usesRansac)
        {
            var medianRadialShift = ComputeMedianCopy(residuals);
            var recenteredRadius = model.Radius + medianRadialShift;
            if (double.IsFinite(recenteredRadius) && recenteredRadius > 1e-7 && recenteredRadius <= maxAllowedRadius)
            {
                model = new CircleSeed(model.Cx, model.Cy, recenteredRadius);
                ComputeSignedCircleResiduals(points, model, residuals);
            }
        }

        var robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 3);
        var converged = !usesIrls;
        var iterations = 0;

        if (usesIrls)
        {
            var lambda = 1e-3;
            var maxIters = Math.Clamp(maxIrlsIterations, 1, 100);
            var warmStartIters = (!usesRansac && isTukey && maxIters > 1) ? Math.Min(2, maxIters - 1) : 0;

            for (var iter = 0; iter < maxIters; iter++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                iterations = iter + 1;

                ComputeSignedCircleResiduals(points, model, residuals);
                robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 3);
                var useTukeyNow = isTukey && iter >= warmStartIters;
                UpdateMWeights(residuals, robustScale, useTukeyNow, weights);

                if (CountPositiveWeights(weights, InlierWeightCutoff) < 3)
                {
                    break;
                }

                var currentLoss = EvaluateRobustObjective(residuals, robustScale, useTukeyNow);
                var normal = new double[3, 3];
                var rhs = new double[3];
                var validJacobians = 0;

                for (var i = 0; i < points.Length; i++)
                {
                    var w = weights[i];
                    if (w <= 1e-12)
                    {
                        continue;
                    }

                    var dx = points[i].X - model.Cx;
                    var dy = points[i].Y - model.Cy;
                    var dist = Math.Sqrt((dx * dx) + (dy * dy));
                    if (dist <= 1e-12)
                    {
                        continue;
                    }

                    var j0 = -dx / dist;
                    var j1 = -dy / dist;
                    const double j2 = -1.0;
                    var r = dist - model.Radius;

                    normal[0, 0] += w * j0 * j0;
                    normal[0, 1] += w * j0 * j1;
                    normal[0, 2] += w * j0 * j2;
                    normal[1, 0] += w * j1 * j0;
                    normal[1, 1] += w * j1 * j1;
                    normal[1, 2] += w * j1 * j2;
                    normal[2, 0] += w * j2 * j0;
                    normal[2, 1] += w * j2 * j1;
                    normal[2, 2] += w * j2 * j2;

                    rhs[0] -= w * j0 * r;
                    rhs[1] -= w * j1 * r;
                    rhs[2] -= w * j2 * r;
                    validJacobians++;
                }

                if (validJacobians < 3)
                {
                    break;
                }

                var accepted = false;
                var stepNorm = 0.0;
                for (var lmAttempt = 0; lmAttempt < 6; lmAttempt++)
                {
                    var damped = (double[,])normal.Clone();
                    damped[0, 0] += lambda * Math.Max(1.0, normal[0, 0]);
                    damped[1, 1] += lambda * Math.Max(1.0, normal[1, 1]);
                    damped[2, 2] += lambda * Math.Max(1.0, normal[2, 2]);

                    if (!TrySolveLinear3x3(damped, rhs, out var delta))
                    {
                        lambda = Math.Min(1e6, lambda * 10.0);
                        continue;
                    }

                    var candidate = new CircleSeed(
                        model.Cx + delta[0],
                        model.Cy + delta[1],
                        model.Radius + delta[2]);

                    if (!double.IsFinite(candidate.Cx) ||
                        !double.IsFinite(candidate.Cy) ||
                        !double.IsFinite(candidate.Radius) ||
                        candidate.Radius <= 1e-7 ||
                        candidate.Radius > maxAllowedRadius)
                    {
                        lambda = Math.Min(1e6, lambda * 10.0);
                        continue;
                    }

                    ComputeSignedCircleResiduals(points, candidate, trialResiduals);
                    var trialLoss = EvaluateRobustObjective(trialResiduals, robustScale, useTukeyNow);
                    if (trialLoss <= currentLoss + 1e-10)
                    {
                        model = candidate;
                        stepNorm = Math.Max(Math.Abs(delta[0]), Math.Max(Math.Abs(delta[1]), Math.Abs(delta[2])));
                        lambda = Math.Max(1e-6, lambda * 0.3);
                        accepted = true;
                        break;
                    }

                    lambda = Math.Min(1e6, lambda * 10.0);
                }

                if (iter >= warmStartIters && (!accepted || stepNorm < 1e-6))
                {
                    converged = accepted && stepNorm < 1e-6;
                    break;
                }
            }

            ComputeSignedCircleResiduals(points, model, residuals);
            robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 3);
            UpdateMWeights(residuals, robustScale, isTukey, weights);
        }
        else if (estimator == GeoRobustEstimator.Ransac)
        {
            ComputeSignedCircleResiduals(points, model, residuals);
            for (var i = 0; i < points.Length; i++)
            {
                weights[i] = Math.Abs(residuals[i]) <= effectiveThreshold ? 1.0 : 0.0;
            }
        }
        else
        {
            var lambda = 1e-3;
            for (var iter = 0; iter < 15; iter++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                iterations = iter + 1;
                ComputeSignedCircleResiduals(points, model, residuals);
                var currentSse = ComputeSumOfSquares(residuals);

                var normal = new double[3, 3];
                var rhs = new double[3];
                for (var i = 0; i < points.Length; i++)
                {
                    var dx = points[i].X - model.Cx;
                    var dy = points[i].Y - model.Cy;
                    var dist = Math.Sqrt((dx * dx) + (dy * dy));
                    if (dist <= 1e-12)
                    {
                        continue;
                    }

                    var j0 = -dx / dist;
                    var j1 = -dy / dist;
                    var r = dist - model.Radius;
                    normal[0, 0] += j0 * j0;
                    normal[0, 1] += j0 * j1;
                    normal[0, 2] -= j0;
                    normal[1, 0] += j1 * j0;
                    normal[1, 1] += j1 * j1;
                    normal[1, 2] -= j1;
                    normal[2, 0] -= j0;
                    normal[2, 1] -= j1;
                    normal[2, 2] += 1.0;

                    rhs[0] -= j0 * r;
                    rhs[1] -= j1 * r;
                    rhs[2] += r;
                }

                normal[0, 0] += lambda;
                normal[1, 1] += lambda;
                normal[2, 2] += lambda;
                if (!TrySolveLinear3x3(normal, rhs, out var delta))
                {
                    break;
                }

                var cand = new CircleSeed(model.Cx + delta[0], model.Cy + delta[1], model.Radius + delta[2]);
                if (cand.Radius <= 1e-7 || cand.Radius > maxAllowedRadius)
                {
                    lambda *= 10.0;
                    continue;
                }

                ComputeSignedCircleResiduals(points, cand, trialResiduals);
                if (ComputeSumOfSquares(trialResiduals) <= currentSse + 1e-10)
                {
                    model = cand;
                    lambda = Math.Max(1e-6, lambda * 0.3);
                    if (Math.Max(Math.Abs(delta[0]), Math.Max(Math.Abs(delta[1]), Math.Abs(delta[2]))) < 1e-7)
                    {
                        converged = true;
                        break;
                    }
                }
                else
                {
                    lambda *= 10.0;
                }
            }

            ComputeSignedCircleResiduals(points, model, residuals);
        }

        var stats = ComputeResidualSummary(residuals, weights, dof: 3);
        if (stats.InlierCount < 3)
        {
            return GeoCircleFitResult.Failure("Insufficient circle inliers after robust refinement.");
        }

        var angularSpan = ComputeInlierAngularSpanDegrees(points, weights, model.Cx, model.Cy);
        return new GeoCircleFitResult(
            true,
            model.Cx,
            model.Cy,
            model.Radius,
            angularSpan,
            stats.InlierCount,
            stats.InlierRatio,
            stats.InlierMean,
            stats.InlierRmse,
            stats.InlierMax,
            stats.AllMean,
            stats.AllMax,
            robustScale,
            stats.UncertaintyPx,
            iterations,
            converged,
            weights,
            string.Empty);
    }

    // =========================================================================
    // 3. Ellipse Fitting: Halíř & Flusser (1998) + Sampson Geometric IRLS
    // =========================================================================

    public static GeoEllipseFitResult FitEllipse(
        ReadOnlySpan<GeoPoint2D> rawPoints,
        GeoRobustEstimator estimator = GeoRobustEstimator.Tukey,
        int ransacIterations = 250,
        double ransacInlierThreshold = 2.5,
        int maxIrlsIterations = 20,
        CancellationToken cancellationToken = default)
    {
        var points = FilterFinitePoints(rawPoints);
        if (points.Length < 5)
        {
            return GeoEllipseFitResult.Failure("Ellipse fit requires at least 5 finite points.");
        }

        var span = ComputeBoundingSpan(points);
        if (span < 1e-7)
        {
            return GeoEllipseFitResult.Failure("Degenerate ellipse: input points are coincident.");
        }

        var effectiveThreshold = double.IsFinite(ransacInlierThreshold) && ransacInlierThreshold > 1e-4
            ? ransacInlierThreshold
            : 2.5;
        var scaleFloor = Math.Max(0.06, span * 1e-5);
        var weights = new double[points.Length];
        Array.Fill(weights, 1.0);

        var usesRansac = estimator is GeoRobustEstimator.Ransac or GeoRobustEstimator.RansacHuber or GeoRobustEstimator.RansacTukey;
        var usesIrls = estimator is GeoRobustEstimator.Huber or GeoRobustEstimator.Tukey or GeoRobustEstimator.RansacHuber or GeoRobustEstimator.RansacTukey;
        var isTukey = estimator is GeoRobustEstimator.Tukey or GeoRobustEstimator.RansacTukey;

        EllipseSeed model;
        if (usesRansac)
        {
            if (!TrySeedEllipseRansac(points, Math.Clamp(ransacIterations, 10, 10000), effectiveThreshold, span, cancellationToken, out model, out var ransacMask))
            {
                return GeoEllipseFitResult.Failure("RANSAC failed to find a valid 5-point ellipse hypothesis.");
            }

            for (var i = 0; i < points.Length; i++)
            {
                weights[i] = ransacMask[i] ? 1.0 : 0.0;
            }

            if (TryFitWeightedEllipseHalirFlusser(points, weights, span, out var refinedRansac))
            {
                model = refinedRansac;
            }
        }
        else
        {
            if (!TryFitWeightedEllipseHalirFlusser(points, weights, span, out model))
            {
                return GeoEllipseFitResult.Failure("Halir-Flusser direct ellipse fit failed (collinear or degenerate point set).");
            }
        }

        var consensusBand = usesRansac ? effectiveThreshold * 1.5 : (double?)null;
        var residuals = new double[points.Length];
        ComputeSampsonEllipseResiduals(points, model, residuals);
        var robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 5);
        var converged = !usesIrls;
        var iterations = 0;

        if (usesIrls)
        {
            var maxIters = Math.Clamp(maxIrlsIterations, 1, 80);
            var warmStartIters = (!usesRansac && isTukey && maxIters > 1) ? Math.Min(2, maxIters - 1) : 0;
            for (var iter = 0; iter < maxIters; iter++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                iterations = iter + 1;

                ComputeSampsonEllipseResiduals(points, model, residuals);
                robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 5);
                var useTukeyNow = isTukey && iter >= warmStartIters;
                UpdateMWeights(residuals, robustScale, useTukeyNow, weights);

                if (CountPositiveWeights(weights, InlierWeightCutoff) < 5)
                {
                    break;
                }

                if (!TryFitWeightedEllipseHalirFlusser(points, weights, span, out var next))
                {
                    break;
                }

                var deltaParam = Math.Abs(next.Cx - model.Cx)
                                 + Math.Abs(next.Cy - model.Cy)
                                 + Math.Abs(next.MajorAxis - model.MajorAxis)
                                 + Math.Abs(next.MinorAxis - model.MinorAxis);
                model = next;
                if (iter >= warmStartIters && deltaParam < 1e-4)
                {
                    converged = true;
                    break;
                }
            }

            ComputeSampsonEllipseResiduals(points, model, residuals);
            robustScale = EstimateConsensusScale(residuals, consensusBand, scaleFloor, minConsensusCount: 5);
            UpdateMWeights(residuals, robustScale, isTukey, weights);
        }
        else if (estimator == GeoRobustEstimator.Ransac)
        {
            ComputeSampsonEllipseResiduals(points, model, residuals);
            for (var i = 0; i < points.Length; i++)
            {
                weights[i] = Math.Abs(residuals[i]) <= effectiveThreshold ? 1.0 : 0.0;
            }
        }

        var stats = ComputeResidualSummary(residuals, weights, dof: 5);
        if (stats.InlierCount < 5)
        {
            return GeoEllipseFitResult.Failure("Insufficient ellipse inliers after robust refinement.");
        }

        return new GeoEllipseFitResult(
            true,
            model.Cx,
            model.Cy,
            model.MajorAxis,
            model.MinorAxis,
            model.AngleDegrees,
            stats.InlierCount,
            stats.InlierRatio,
            stats.InlierMean,
            stats.InlierRmse,
            stats.InlierMax,
            stats.AllMean,
            stats.AllMax,
            robustScale,
            stats.UncertaintyPx,
            iterations,
            converged,
            weights,
            string.Empty);
    }

    // =========================================================================
    // Core Algebraic & Geometric Solvers
    // =========================================================================

    private static bool TryFitWeightedLineTls(
        GeoPoint2D[] points,
        double[] weights,
        out LineSeed seed)
    {
        seed = default;
        double wSum = 0.0;
        double sumX = 0.0;
        double sumY = 0.0;

        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 0.0)
            {
                continue;
            }

            wSum += w;
            sumX += w * points[i].X;
            sumY += w * points[i].Y;
        }

        if (wSum <= 1e-12)
        {
            return false;
        }

        var x0 = sumX / wSum;
        var y0 = sumY / wSum;

        double cxx = 0.0;
        double cyy = 0.0;
        double cxy = 0.0;
        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 0.0)
            {
                continue;
            }

            var dx = points[i].X - x0;
            var dy = points[i].Y - y0;
            cxx += w * dx * dx;
            cyy += w * dy * dy;
            cxy += w * dx * dy;
        }

        if ((cxx + cyy) <= 1e-14 * wSum)
        {
            return false;
        }

        var theta = 0.5 * Math.Atan2(2.0 * cxy, cxx - cyy);
        seed = new LineSeed(Math.Cos(theta), Math.Sin(theta), x0, y0);
        return true;
    }

    private static bool TrySeedLineRansac(
        GeoPoint2D[] points,
        int iterations,
        double threshold,
        CancellationToken cancellationToken,
        out LineSeed bestModel,
        out bool[] bestMask)
    {
        bestModel = default;
        bestMask = new bool[points.Length];
        var rng = new Random((points.Length * 397) + iterations);
        var bestCount = 0;
        var bestMean = double.PositiveInfinity;
        const double minPairSpanSq = 1e-8;

        for (var iter = 0; iter < iterations; iter++)
        {
            if ((iter & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var i1 = rng.Next(points.Length);
            var i2 = rng.Next(points.Length);
            if (i1 == i2)
            {
                continue;
            }

            var dx = points[i2].X - points[i1].X;
            var dy = points[i2].Y - points[i1].Y;
            var lenSq = (dx * dx) + (dy * dy);
            if (lenSq < minPairSpanSq)
            {
                continue;
            }

            var len = Math.Sqrt(lenSq);
            var vx = dx / len;
            var vy = dy / len;
            var x0 = points[i1].X;
            var y0 = points[i1].Y;

            var count = 0;
            double sumRes = 0.0;
            for (var p = 0; p < points.Length; p++)
            {
                var res = Math.Abs((-vy * (points[p].X - x0)) + (vx * (points[p].Y - y0)));
                if (res <= threshold)
                {
                    count++;
                    sumRes += res;
                }
            }

            if (count < 2)
            {
                continue;
            }

            var mean = sumRes / count;
            if (count > bestCount || (count == bestCount && mean < bestMean))
            {
                bestCount = count;
                bestMean = mean;
                bestModel = new LineSeed(vx, vy, x0, y0);
            }
        }

        if (bestCount < 2)
        {
            return false;
        }

        for (var p = 0; p < points.Length; p++)
        {
            var res = Math.Abs((-bestModel.Vy * (points[p].X - bestModel.X0)) + (bestModel.Vx * (points[p].Y - bestModel.Y0)));
            bestMask[p] = res <= threshold;
        }

        return true;
    }

    /// <summary>
    /// 加权 Taubin (1991) 归一化代数圆拟合：消除 Kåsa 代数拟合在短圆弧（&lt;120°）上的严重向心曲率坍缩偏置。
    /// </summary>
    public static bool TryFitWeightedCircleTaubin(
        ReadOnlySpan<GeoPoint2D> points,
        ReadOnlySpan<double> weights,
        double maxAllowedRadius,
        out (double CenterX, double CenterY, double Radius) circle)
    {
        circle = default;
        if (!TryFitWeightedCircleTaubin(points.ToArray(), weights.ToArray(), maxAllowedRadius, out var seed))
        {
            return false;
        }

        circle = (seed.Cx, seed.Cy, seed.Radius);
        return true;
    }

    private static bool TryFitWeightedCircleTaubin(
        GeoPoint2D[] points,
        double[] weights,
        double maxAllowedRadius,
        out CircleSeed seed)
    {
        seed = default;
        if (points.Length < 3)
        {
            return false;
        }

        double wSum = 0.0;
        double sumX = 0.0;
        double sumY = 0.0;
        var positiveCount = 0;

        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 1e-12)
            {
                continue;
            }

            wSum += w;
            sumX += w * points[i].X;
            sumY += w * points[i].Y;
            positiveCount++;
        }

        if (positiveCount < 3 || wSum <= 1e-12)
        {
            return false;
        }

        var mx = sumX / wSum;
        var my = sumY / wSum;

        double varSum = 0.0;
        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 1e-12)
            {
                continue;
            }

            var dx = points[i].X - mx;
            var dy = points[i].Y - my;
            varSum += (w / wSum) * ((dx * dx) + (dy * dy));
        }

        var scale = Math.Sqrt(varSum);
        if (scale < 1e-8)
        {
            return false;
        }

        double mxx = 0.0;
        double myy = 0.0;
        double mxy = 0.0;
        double mxz = 0.0;
        double myz = 0.0;
        double mzzRaw = 0.0;

        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 1e-12)
            {
                continue;
            }

            var wn = w / wSum;
            var u = (points[i].X - mx) / scale;
            var v = (points[i].Y - my) / scale;
            var z = (u * u) + (v * v);

            mxx += wn * u * u;
            myy += wn * v * v;
            mxy += wn * u * v;
            mxz += wn * u * z;
            myz += wn * v * z;
            mzzRaw += wn * z * z;
        }

        var mz = mxx + myy;
        var covXy = (mxx * myy) - (mxy * mxy);
        var varZ = Math.Max(0.0, mzzRaw - (mz * mz));

        var a3 = 4.0 * mz;
        var a2 = (-4.0 * mz * mz) - varZ;
        var a1 = (varZ * mz) + (4.0 * covXy * mz) - (mxz * mxz) - (myz * myz);
        var a0 = (mxz * ((mxz * myy) - (myz * mxy))) + (myz * ((myz * mxx) - (mxz * mxy))) - (varZ * covXy);

        var eta = 0.0;
        for (var iter = 0; iter < 25; iter++)
        {
            var poly = a0 + (eta * (a1 + (eta * (a2 + (eta * a3)))));
            var deriv = a1 + (eta * ((2.0 * a2) + (eta * 3.0 * a3)));
            if (Math.Abs(deriv) <= 1e-15)
            {
                break;
            }

            var next = Math.Max(0.0, eta - (poly / deriv));
            if (Math.Abs(next - eta) <= 1e-12)
            {
                eta = next;
                break;
            }

            eta = next;
        }

        var denom = ((mxx - eta) * (myy - eta)) - (mxy * mxy);
        if (Math.Abs(denom) <= 1e-11)
        {
            return false;
        }

        var cu = ((mxz * (myy - eta)) - (myz * mxy)) / (2.0 * denom);
        var cv = ((myz * (mxx - eta)) - (mxz * mxy)) / (2.0 * denom);
        var rNormSq = (cu * cu) + (cv * cv) + mz + (2.0 * eta);
        if (!double.IsFinite(rNormSq) || rNormSq <= 1e-14)
        {
            return false;
        }

        var cx = mx + (cu * scale);
        var cy = my + (cv * scale);
        var radius = Math.Sqrt(rNormSq) * scale;
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius <= 1e-7 || radius > maxAllowedRadius)
        {
            return false;
        }

        seed = new CircleSeed(cx, cy, radius);
        return true;
    }

    private static bool TrySeedCircleRansac(
        GeoPoint2D[] points,
        int iterations,
        double threshold,
        double maxAllowedRadius,
        CancellationToken cancellationToken,
        out CircleSeed bestModel,
        out bool[] bestMask)
    {
        bestModel = default;
        bestMask = new bool[points.Length];
        var rng = new Random((points.Length * 733) + iterations);
        var bestCount = 0;
        var bestMean = double.PositiveInfinity;

        for (var iter = 0; iter < iterations; iter++)
        {
            if ((iter & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var i1 = rng.Next(points.Length);
            var i2 = rng.Next(points.Length);
            var i3 = rng.Next(points.Length);
            if (i1 == i2 || i1 == i3 || i2 == i3)
            {
                continue;
            }

            if (!TryCircumcircle(points[i1], points[i2], points[i3], maxAllowedRadius, out var cand))
            {
                continue;
            }

            var count = 0;
            double sumRes = 0.0;
            for (var p = 0; p < points.Length; p++)
            {
                var dx = points[p].X - cand.Cx;
                var dy = points[p].Y - cand.Cy;
                var res = Math.Abs(Math.Sqrt((dx * dx) + (dy * dy)) - cand.Radius);
                if (res <= threshold)
                {
                    count++;
                    sumRes += res;
                }
            }

            if (count < 3)
            {
                continue;
            }

            var mean = sumRes / count;
            if (count > bestCount || (count == bestCount && mean < bestMean))
            {
                bestCount = count;
                bestMean = mean;
                bestModel = cand;
            }
        }

        if (bestCount < 3)
        {
            return false;
        }

        for (var p = 0; p < points.Length; p++)
        {
            var dx = points[p].X - bestModel.Cx;
            var dy = points[p].Y - bestModel.Cy;
            bestMask[p] = Math.Abs(Math.Sqrt((dx * dx) + (dy * dy)) - bestModel.Radius) <= threshold;
        }

        return true;
    }

    private static bool TryCircumcircle(
        GeoPoint2D p1,
        GeoPoint2D p2,
        GeoPoint2D p3,
        double maxAllowedRadius,
        out CircleSeed circle)
    {
        circle = default;
        var u2 = p2.X - p1.X;
        var v2 = p2.Y - p1.Y;
        var u3 = p3.X - p1.X;
        var v3 = p3.Y - p1.Y;
        var denom = 2.0 * ((u2 * v3) - (v2 * u3));
        if (Math.Abs(denom) <= 1e-7)
        {
            return false;
        }

        var s2 = (u2 * u2) + (v2 * v2);
        var s3 = (u3 * u3) + (v3 * v3);
        var dx = ((s2 * v3) - (s3 * v2)) / denom;
        var dy = ((u2 * s3) - (u3 * s2)) / denom;
        var cx = p1.X + dx;
        var cy = p1.Y + dy;
        var r = Math.Sqrt((dx * dx) + (dy * dy));

        if (!double.IsFinite(r) || r <= 1e-7 || r > maxAllowedRadius)
        {
            return false;
        }

        circle = new CircleSeed(cx, cy, r);
        return true;
    }

    /// <summary>
    /// 加权 Halíř &amp; Flusser (1998) 分块数值稳定直接椭圆拟合，严格满足二次型正定约束 4AC - B^2 &gt; 0。
    /// </summary>
    private static bool TryFitWeightedEllipseHalirFlusser(
        GeoPoint2D[] points,
        double[] weights,
        double pointSetSpan,
        out EllipseSeed ellipse)
    {
        ellipse = default;
        if (points.Length < 5)
        {
            return false;
        }

        double wSum = 0.0;
        double sumX = 0.0;
        double sumY = 0.0;
        var positiveCount = 0;

        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 1e-12)
            {
                continue;
            }

            wSum += w;
            sumX += w * points[i].X;
            sumY += w * points[i].Y;
            positiveCount++;
        }

        if (positiveCount < 5 || wSum <= 1e-12)
        {
            return false;
        }

        var mx = sumX / wSum;
        var my = sumY / wSum;

        double varSum = 0.0;
        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 1e-12)
            {
                continue;
            }

            var dx = points[i].X - mx;
            var dy = points[i].Y - my;
            varSum += (w / wSum) * ((dx * dx) + (dy * dy));
        }

        var scale = Math.Sqrt(varSum);
        if (scale < 1e-8)
        {
            return false;
        }

        var s1 = new double[3, 3];
        var s2 = new double[3, 3];
        var s3 = new double[3, 3];
        Span<double> d1 = stackalloc double[3];
        Span<double> d2 = stackalloc double[3];

        for (var i = 0; i < points.Length; i++)
        {
            var w = weights[i];
            if (w <= 1e-12)
            {
                continue;
            }

            var wn = w / wSum;
            var u = (points[i].X - mx) / scale;
            var v = (points[i].Y - my) / scale;

            d1[0] = u * u;
            d1[1] = u * v;
            d1[2] = v * v;

            d2[0] = u;
            d2[1] = v;
            d2[2] = 1.0;

            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    s1[r, c] += wn * d1[r] * d1[c];
                    s2[r, c] += wn * d1[r] * d2[c];
                    s3[r, c] += wn * d2[r] * d2[c];
                }
            }
        }

        var tMat = new double[3, 3];
        for (var col = 0; col < 3; col++)
        {
            var rhs = new[] { -s2[col, 0], -s2[col, 1], -s2[col, 2] };
            if (!TrySolveLinear3x3(s3, rhs, out var sol))
            {
                return false;
            }

            tMat[0, col] = sol[0];
            tMat[1, col] = sol[1];
            tMat[2, col] = sol[2];
        }

        var mRaw = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                var val = s1[r, c] + (s2[r, 0] * tMat[0, c]) + (s2[r, 1] * tMat[1, c]) + (s2[r, 2] * tMat[2, c]);
                mRaw[r, c] = val;
            }
        }

        for (var r = 0; r < 3; r++)
        {
            for (var c = r + 1; c < 3; c++)
            {
                var avg = 0.5 * (mRaw[r, c] + mRaw[c, r]);
                mRaw[r, c] = avg;
                mRaw[c, r] = avg;
            }
        }

        var m = new double[3, 3];
        for (var c = 0; c < 3; c++)
        {
            m[0, c] = 0.5 * mRaw[2, c];
            m[1, c] = -mRaw[1, c];
            m[2, c] = 0.5 * mRaw[0, c];
        }

        if (!TrySolveHalirFlusserConicVector(m, mRaw, out var a1))
        {
            return false;
        }

        var dCoeff = (tMat[0, 0] * a1[0]) + (tMat[0, 1] * a1[1]) + (tMat[0, 2] * a1[2]);
        var eCoeff = (tMat[1, 0] * a1[0]) + (tMat[1, 1] * a1[1]) + (tMat[1, 2] * a1[2]);
        var fCoeff = (tMat[2, 0] * a1[0]) + (tMat[2, 1] * a1[1]) + (tMat[2, 2] * a1[2]);

        var aCoeff = a1[0];
        var bCoeff = a1[1];
        var cCoeff = a1[2];

        if ((aCoeff + cCoeff) < 0.0)
        {
            aCoeff = -aCoeff;
            bCoeff = -bCoeff;
            cCoeff = -cCoeff;
            dCoeff = -dCoeff;
            eCoeff = -eCoeff;
            fCoeff = -fCoeff;
        }

        var det = (4.0 * aCoeff * cCoeff) - (bCoeff * bCoeff);
        if (det <= 1e-10)
        {
            return false;
        }

        var uc = ((bCoeff * eCoeff) - (2.0 * cCoeff * dCoeff)) / det;
        var vc = ((bCoeff * dCoeff) - (2.0 * aCoeff * eCoeff)) / det;
        var fc = (0.5 * ((dCoeff * uc) + (eCoeff * vc))) + fCoeff;
        if (fc >= -1e-11)
        {
            return false;
        }

        var radTerm = Math.Sqrt(((aCoeff - cCoeff) * (aCoeff - cCoeff)) + (bCoeff * bCoeff));
        var lam1 = 0.5 * (aCoeff + cCoeff - radTerm);
        var lam2 = 0.5 * (aCoeff + cCoeff + radTerm);
        if (lam1 <= 1e-12 || lam2 <= 1e-12)
        {
            return false;
        }

        var semiMajor = Math.Sqrt(-fc / lam1) * scale;
        var semiMinor = Math.Sqrt(-fc / lam2) * scale;
        var majorAxis = 2.0 * semiMajor;
        var minorAxis = 2.0 * semiMinor;

        if (!double.IsFinite(majorAxis) ||
            !double.IsFinite(minorAxis) ||
            minorAxis <= 1e-5 ||
            majorAxis > pointSetSpan * MaxRadiusToSpanRatio ||
            (majorAxis / minorAxis) > MaxEllipseAspectRatio)
        {
            return false;
        }

        var angleDeg = (0.5 * Math.Atan2(-bCoeff, cCoeff - aCoeff) * 180.0 / Math.PI) % 180.0;
        if (angleDeg < 0.0)
        {
            angleDeg += 180.0;
        }

        var cx = mx + (uc * scale);
        var cy = my + (vc * scale);
        if (!double.IsFinite(cx) || !double.IsFinite(cy))
        {
            return false;
        }

        ellipse = new EllipseSeed(cx, cy, majorAxis, minorAxis, angleDeg);
        return true;
    }

    private static bool TrySolveHalirFlusserConicVector(
        double[,] m,
        double[,] mRaw,
        out double[] bestA1)
    {
        bestA1 = Array.Empty<double>();
        var frob = ComputeFrobeniusNorm3x3(m);
        if (frob <= 1e-15)
        {
            return false;
        }

        var c2 = m[0, 0] + m[1, 1] + m[2, 2];
        var c1 = ((m[0, 0] * m[1, 1]) - (m[0, 1] * m[1, 0]))
                 + ((m[0, 0] * m[2, 2]) - (m[0, 2] * m[2, 0]))
                 + ((m[1, 1] * m[2, 2]) - (m[1, 2] * m[2, 1]));
        var c0 = Determinant3x3(m);

        var roots = SolveRealCubicRoots(-c2, c1, -c0);
        if (Math.Abs(c0) <= 1e-8 * frob * frob * frob)
        {
            roots.Add(0.0);
        }

        var bestCost = double.PositiveInfinity;
        foreach (var root in roots)
        {
            if (!TryExtractEigenvector3x3(m, root, frob, out var vec))
            {
                continue;
            }

            var cond = (4.0 * vec[0] * vec[2]) - (vec[1] * vec[1]);
            if (cond <= 1e-10)
            {
                continue;
            }

            var invSqrt = 1.0 / Math.Sqrt(cond);
            var scaled = new[] { vec[0] * invSqrt, vec[1] * invSqrt, vec[2] * invSqrt };
            var cost = QuadraticForm3x3(mRaw, scaled);
            if (cost < -1e-6 * frob)
            {
                continue;
            }

            if (cost < bestCost)
            {
                bestCost = cost;
                bestA1 = scaled;
            }
        }

        return bestA1.Length == 3;
    }

    private static List<double> SolveRealCubicRoots(double a, double b, double c)
    {
        var roots = new List<double>(4);
        var aOver3 = a / 3.0;
        var p = b - (a * aOver3);
        var q = (2.0 * aOver3 * aOver3 * aOver3) - (aOver3 * b) + c;

        var halfQ = 0.5 * q;
        var thirdP = p / 3.0;
        var disc = (halfQ * halfQ) + (thirdP * thirdP * thirdP);

        if (disc > 1e-14)
        {
            var sqrtDisc = Math.Sqrt(disc);
            var u = Math.Cbrt(-halfQ + sqrtDisc);
            var v = Math.Cbrt(-halfQ - sqrtDisc);
            roots.Add(PolishCubicRoot(u + v - aOver3, a, b, c));
        }
        else
        {
            var r = Math.Sqrt(Math.Max(0.0, -thirdP));
            if (r <= 1e-15)
            {
                roots.Add(PolishCubicRoot(-aOver3, a, b, c));
            }
            else
            {
                var cosArg = Math.Clamp(-halfQ / (r * r * r), -1.0, 1.0);
                var phi = Math.Acos(cosArg) / 3.0;
                var twoR = 2.0 * r;
                roots.Add(PolishCubicRoot((twoR * Math.Cos(phi)) - aOver3, a, b, c));
                roots.Add(PolishCubicRoot((twoR * Math.Cos(phi + (2.0 * Math.PI / 3.0))) - aOver3, a, b, c));
                roots.Add(PolishCubicRoot((twoR * Math.Cos(phi + (4.0 * Math.PI / 3.0))) - aOver3, a, b, c));
            }
        }

        return roots;
    }

    private static double PolishCubicRoot(double x, double a, double b, double c)
    {
        for (var i = 0; i < 8; i++)
        {
            var f = c + (x * (b + (x * (a + x))));
            var df = b + (x * ((2.0 * a) + (3.0 * x)));
            if (Math.Abs(df) <= 1e-15)
            {
                break;
            }

            var step = f / df;
            x -= step;
            if (Math.Abs(step) <= 1e-13 * Math.Max(1.0, Math.Abs(x)))
            {
                break;
            }
        }

        return x;
    }

    private static bool TryExtractEigenvector3x3(
        double[,] m,
        double lambda,
        double frob,
        out double[] eigenvector)
    {
        eigenvector = Array.Empty<double>();
        var b = new[,]
        {
            { m[0, 0] - lambda, m[0, 1], m[0, 2] },
            { m[1, 0], m[1, 1] - lambda, m[1, 2] },
            { m[2, 0], m[2, 1], m[2, 2] - lambda }
        };

        double[] best = Array.Empty<double>();
        var bestNormSq = 0.0;
        int[,] pairs = { { 0, 1 }, { 0, 2 }, { 1, 2 } };
        for (var p = 0; p < 3; p++)
        {
            var r1 = pairs[p, 0];
            var r2 = pairs[p, 1];
            var cx = (b[r1, 1] * b[r2, 2]) - (b[r1, 2] * b[r2, 1]);
            var cy = (b[r1, 2] * b[r2, 0]) - (b[r1, 0] * b[r2, 2]);
            var cz = (b[r1, 0] * b[r2, 1]) - (b[r1, 1] * b[r2, 0]);
            var normSq = (cx * cx) + (cy * cy) + (cz * cz);
            if (normSq > bestNormSq)
            {
                bestNormSq = normSq;
                best = new[] { cx, cy, cz };
            }
        }

        if (bestNormSq <= 1e-24 * frob * frob)
        {
            // 退化秩 1 情形：在二维零空间 n*v = 0 上极大化椭圆约束二次型 v^T * C1 * v = 4*x*z - y^2
            var maxRow = 0;
            var maxRowNormSq = 0.0;
            for (var r = 0; r < 3; r++)
            {
                var rn = (b[r, 0] * b[r, 0]) + (b[r, 1] * b[r, 1]) + (b[r, 2] * b[r, 2]);
                if (rn > maxRowNormSq)
                {
                    maxRowNormSq = rn;
                    maxRow = r;
                }
            }

            if (maxRowNormSq <= 1e-24)
            {
                return false;
            }

            var invRowNorm = 1.0 / Math.Sqrt(maxRowNormSq);
            var nVec = new[] { b[maxRow, 0] * invRowNorm, b[maxRow, 1] * invRowNorm, b[maxRow, 2] * invRowNorm };
            var refAxis = Math.Abs(nVec[0]) < 0.9 ? new[] { 1.0, 0.0, 0.0 } : new[] { 0.0, 1.0, 0.0 };
            var e1 = Cross3(nVec, refAxis);
            var e1Norm = Math.Sqrt((e1[0] * e1[0]) + (e1[1] * e1[1]) + (e1[2] * e1[2]));
            if (e1Norm <= 1e-12)
            {
                return false;
            }

            e1[0] /= e1Norm;
            e1[1] /= e1Norm;
            e1[2] /= e1Norm;
            var e2 = Cross3(nVec, e1);

            var q11 = (4.0 * e1[0] * e1[2]) - (e1[1] * e1[1]);
            var q22 = (4.0 * e2[0] * e2[2]) - (e2[1] * e2[1]);
            var q12 = (2.0 * ((e1[0] * e2[2]) + (e1[2] * e2[0]))) - (e1[1] * e2[1]);
            var phi = 0.5 * Math.Atan2(2.0 * q12, q11 - q22);
            var cPhi = Math.Cos(phi);
            var sPhi = Math.Sin(phi);
            best = new[]
            {
                (cPhi * e1[0]) + (sPhi * e2[0]),
                (cPhi * e1[1]) + (sPhi * e2[1]),
                (cPhi * e1[2]) + (sPhi * e2[2])
            };
        }
        else
        {
            var norm = Math.Sqrt(bestNormSq);
            best[0] /= norm;
            best[1] /= norm;
            best[2] /= norm;
        }

        var scaleRef = Math.Max(frob, Math.Abs(lambda));
        if (EigenResidualNorm(b, best) > 1e-6 * scaleRef)
        {
            var shift = 1e-9 * Math.Max(1.0, scaleRef);
            var shifted = new[,]
            {
                { b[0, 0] + shift, b[0, 1], b[0, 2] },
                { b[1, 0], b[1, 1] + shift, b[1, 2] },
                { b[2, 0], b[2, 1], b[2, 2] + shift }
            };

            var v = best;
            for (var step = 0; step < 2; step++)
            {
                if (!TrySolveLinear3x3(shifted, v, out var next))
                {
                    break;
                }

                var n = Math.Sqrt((next[0] * next[0]) + (next[1] * next[1]) + (next[2] * next[2]));
                if (n <= 1e-15)
                {
                    break;
                }

                v = new[] { next[0] / n, next[1] / n, next[2] / n };
            }

            if (EigenResidualNorm(b, v) < EigenResidualNorm(b, best))
            {
                best = v;
            }
        }

        if (EigenResidualNorm(b, best) > 1e-3 * Math.Max(1.0, scaleRef))
        {
            return false;
        }

        eigenvector = best;
        return true;
    }

    private static double[] Cross3(double[] a, double[] b) =>
        new[]
        {
            (a[1] * b[2]) - (a[2] * b[1]),
            (a[2] * b[0]) - (a[0] * b[2]),
            (a[0] * b[1]) - (a[1] * b[0])
        };

    private static bool TrySeedEllipseRansac(
        GeoPoint2D[] points,
        int iterations,
        double threshold,
        double span,
        CancellationToken cancellationToken,
        out EllipseSeed bestModel,
        out bool[] bestMask)
    {
        bestModel = default;
        bestMask = new bool[points.Length];
        var rng = new Random((points.Length * 991) + iterations);
        var bestCount = 0;
        var bestMean = double.PositiveInfinity;
        var samplePts = new GeoPoint2D[5];
        var unitWeights = new[] { 1.0, 1.0, 1.0, 1.0, 1.0 };
        Span<int> idx = stackalloc int[5];

        for (var iter = 0; iter < iterations; iter++)
        {
            if ((iter & 0x1F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!TryPick5Distinct(rng, points.Length, idx))
            {
                continue;
            }

            for (var k = 0; k < 5; k++)
            {
                samplePts[k] = points[idx[k]];
            }

            if (!TryFitWeightedEllipseHalirFlusser(samplePts, unitWeights, span, out var cand))
            {
                continue;
            }

            var count = 0;
            double sumRes = 0.0;
            for (var p = 0; p < points.Length; p++)
            {
                var res = ComputeSampsonPointDistance(points[p], cand);
                if (res <= threshold)
                {
                    count++;
                    sumRes += res;
                }
            }

            if (count < 5)
            {
                continue;
            }

            var mean = sumRes / count;
            if (count > bestCount || (count == bestCount && mean < bestMean))
            {
                bestCount = count;
                bestMean = mean;
                bestModel = cand;
            }
        }

        if (bestCount < 5)
        {
            return false;
        }

        for (var p = 0; p < points.Length; p++)
        {
            bestMask[p] = ComputeSampsonPointDistance(points[p], bestModel) <= threshold;
        }

        return true;
    }

    // =========================================================================
    // Residual, Scale, M-Estimator & Linear Algebra Helpers
    // =========================================================================

    private static GeoPoint2D[] FilterFinitePoints(ReadOnlySpan<GeoPoint2D> rawPoints)
    {
        var list = new List<GeoPoint2D>(rawPoints.Length);
        for (var i = 0; i < rawPoints.Length; i++)
        {
            if (double.IsFinite(rawPoints[i].X) && double.IsFinite(rawPoints[i].Y))
            {
                list.Add(rawPoints[i]);
            }
        }

        return list.ToArray();
    }

    private static double ComputeBoundingSpan(GeoPoint2D[] points)
    {
        double minX = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity;
        double maxY = double.NegativeInfinity;

        for (var i = 0; i < points.Length; i++)
        {
            if (points[i].X < minX) minX = points[i].X;
            if (points[i].X > maxX) maxX = points[i].X;
            if (points[i].Y < minY) minY = points[i].Y;
            if (points[i].Y > maxY) maxY = points[i].Y;
        }

        var dx = maxX - minX;
        var dy = maxY - minY;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static void ComputeSignedLineResiduals(GeoPoint2D[] points, LineSeed model, double[] residuals)
    {
        for (var i = 0; i < points.Length; i++)
        {
            residuals[i] = (-model.Vy * (points[i].X - model.X0)) + (model.Vx * (points[i].Y - model.Y0));
        }
    }

    private static void ComputeSignedCircleResiduals(GeoPoint2D[] points, CircleSeed model, double[] residuals)
    {
        for (var i = 0; i < points.Length; i++)
        {
            var dx = points[i].X - model.Cx;
            var dy = points[i].Y - model.Cy;
            residuals[i] = Math.Sqrt((dx * dx) + (dy * dy)) - model.Radius;
        }
    }

    private static void ComputeSampsonEllipseResiduals(GeoPoint2D[] points, EllipseSeed model, double[] residuals)
    {
        for (var i = 0; i < points.Length; i++)
        {
            residuals[i] = ComputeSignedSampsonPointResidual(points[i], model);
        }
    }

    public static double ComputeSampsonEllipseDistance(
        GeoPoint2D point,
        double centerX,
        double centerY,
        double majorAxis,
        double minorAxis,
        double angleDegrees)
    {
        return ComputeSampsonPointDistance(point, new EllipseSeed(centerX, centerY, majorAxis, minorAxis, angleDegrees));
    }

    private static double ComputeSampsonPointDistance(GeoPoint2D point, EllipseSeed ellipse)
    {
        return Math.Abs(ComputeSignedSampsonPointResidual(point, ellipse));
    }

    private static double ComputeSignedSampsonPointResidual(GeoPoint2D point, EllipseSeed ellipse)
    {
        var a = ellipse.MajorAxis * 0.5;
        var b = ellipse.MinorAxis * 0.5;
        if (a <= 1e-7 || b <= 1e-7)
        {
            return double.MaxValue;
        }

        var rad = ellipse.AngleDegrees * Math.PI / 180.0;
        var cosA = Math.Cos(rad);
        var sinA = Math.Sin(rad);

        var dx = point.X - ellipse.Cx;
        var dy = point.Y - ellipse.Cy;
        var localX = (dx * cosA) + (dy * sinA);
        var localY = (-dx * sinA) + (dy * cosA);

        var nx = localX / a;
        var ny = localY / b;
        var f = (nx * nx) + (ny * ny) - 1.0;

        var gx = (2.0 * localX) / (a * a);
        var gy = (2.0 * localY) / (b * b);
        var gradNorm = Math.Sqrt((gx * gx) + (gy * gy));
        return gradNorm > 1e-9 ? f / gradNorm : -Math.Min(a, b);
    }

    private static double EstimateConsensusScale(double[] residuals, double? maxAbsBand, double floor, int minConsensusCount)
    {
        double[] subset;
        if (maxAbsBand.HasValue)
        {
            var band = maxAbsBand.Value;
            var filtered = new List<double>(residuals.Length);
            for (var i = 0; i < residuals.Length; i++)
            {
                if (Math.Abs(residuals[i]) <= band)
                {
                    filtered.Add(residuals[i]);
                }
            }

            if (filtered.Count < minConsensusCount)
            {
                // 保持在 RANSAC 一致集邻域尺度内，绝不回退至会被 >50% 离群点炸毁的全量无界 MAD
                return Math.Max(floor, band / TukeyTuningConstant);
            }

            subset = filtered.ToArray();
        }
        else
        {
            subset = (double[])residuals.Clone();
        }

        if (subset.Length == 0)
        {
            return floor;
        }

        // M 估计权重围绕当前模型零残差 (r = 0) 截断，必须采用关于 0 的绝对残差中位数 MAD_0 = 1.4826 * median(|r_i|)，
        // 避免初值存在平移/倾斜偏置时中心化 MAD 塌缩为 0 而导致全体内点被红降权重误杀
        for (var i = 0; i < subset.Length; i++)
        {
            subset[i] = Math.Abs(subset[i]);
        }

        var mad = ComputeMedianInPlace(subset) * MadToGaussianSigma;
        return maxAbsBand.HasValue
            ? Math.Clamp(mad, floor, Math.Max(floor, maxAbsBand.Value))
            : Math.Max(floor, mad);
    }

    private static double ComputeMedianCopy(double[] values)
    {
        if (values.Length == 0)
        {
            return 0.0;
        }

        var copy = (double[])values.Clone();
        return ComputeMedianInPlace(copy);
    }

    private static double ComputeMedianInPlace(double[] values)
    {
        Array.Sort(values);
        var mid = values.Length / 2;
        return (values.Length & 1) == 1
            ? values[mid]
            : 0.5 * (values[mid - 1] + values[mid]);
    }

    private static void UpdateMWeights(double[] residuals, double scale, bool useTukey, double[] weights)
    {
        var safeScale = Math.Max(scale, 1e-9);
        if (useTukey)
        {
            var cutoff = TukeyTuningConstant * safeScale;
            for (var i = 0; i < residuals.Length; i++)
            {
                var u = Math.Abs(residuals[i]) / cutoff;
                if (u >= 1.0)
                {
                    weights[i] = 0.0;
                }
                else
                {
                    var oneMinusU2 = 1.0 - (u * u);
                    weights[i] = oneMinusU2 * oneMinusU2;
                }
            }
        }
        else
        {
            var cutoff = HuberTuningConstant * safeScale;
            for (var i = 0; i < residuals.Length; i++)
            {
                var absR = Math.Abs(residuals[i]);
                weights[i] = absR <= cutoff ? 1.0 : cutoff / absR;
            }
        }
    }

    private static double EvaluateRobustObjective(double[] residuals, double scale, bool useTukey)
    {
        var safeScale = Math.Max(scale, 1e-9);
        double loss = 0.0;

        if (useTukey)
        {
            var c = TukeyTuningConstant * safeScale;
            var maxRho = (c * c) / 6.0;
            for (var i = 0; i < residuals.Length; i++)
            {
                var u = Math.Abs(residuals[i]) / c;
                if (u >= 1.0)
                {
                    loss += maxRho;
                }
                else
                {
                    var t = 1.0 - (u * u);
                    loss += maxRho * (1.0 - (t * t * t));
                }
            }
        }
        else
        {
            var k = HuberTuningConstant * safeScale;
            for (var i = 0; i < residuals.Length; i++)
            {
                var absR = Math.Abs(residuals[i]);
                loss += absR <= k
                    ? 0.5 * absR * absR
                    : k * (absR - (0.5 * k));
            }
        }

        return loss;
    }

    private static double ComputeSumOfSquares(double[] residuals)
    {
        double sum = 0.0;
        for (var i = 0; i < residuals.Length; i++)
        {
            sum += residuals[i] * residuals[i];
        }

        return sum;
    }

    private static int CountPositiveWeights(double[] weights, double minWeight)
    {
        var count = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            if (weights[i] >= minWeight)
            {
                count++;
            }
        }

        return count;
    }

    private static (int InlierCount, double InlierRatio, double InlierMean, double InlierRmse, double InlierMax, double AllMean, double AllMax, double UncertaintyPx) ComputeResidualSummary(
        double[] residuals,
        double[] weights,
        int dof)
    {
        var inlierCount = 0;
        double inlierSum = 0.0;
        double inlierSqSum = 0.0;
        double inlierMax = 0.0;
        double allSum = 0.0;
        double allMax = 0.0;

        for (var i = 0; i < residuals.Length; i++)
        {
            var absR = Math.Abs(residuals[i]);
            allSum += absR;
            if (absR > allMax)
            {
                allMax = absR;
            }

            if (weights[i] >= InlierWeightCutoff)
            {
                inlierCount++;
                inlierSum += absR;
                inlierSqSum += absR * absR;
                if (absR > inlierMax)
                {
                    inlierMax = absR;
                }
            }
        }

        var allMean = residuals.Length > 0 ? allSum / residuals.Length : double.NaN;
        if (inlierCount == 0)
        {
            return (0, 0.0, double.NaN, double.NaN, double.NaN, allMean, allMax, double.NaN);
        }

        var inlierMean = inlierSum / inlierCount;
        var inlierRmse = Math.Sqrt(inlierSqSum / inlierCount);
        var effDof = Math.Max(1, inlierCount - dof);
        var uncertainty = Math.Max(SubpixelUncertaintyFloorPx, inlierRmse / Math.Sqrt(effDof));
        return (
            inlierCount,
            inlierCount / (double)residuals.Length,
            inlierMean,
            inlierRmse,
            inlierMax,
            allMean,
            allMax,
            uncertainty);
    }

    private static double ComputeInlierAngularSpanDegrees(
        GeoPoint2D[] points,
        double[] weights,
        double cx,
        double cy)
    {
        var angles = new List<double>(points.Length);
        for (var i = 0; i < points.Length; i++)
        {
            if (weights[i] < InlierWeightCutoff)
            {
                continue;
            }

            var ang = Math.Atan2(points[i].Y - cy, points[i].X - cx) * 180.0 / Math.PI;
            if (ang < 0.0)
            {
                ang += 360.0;
            }

            angles.Add(ang);
        }

        if (angles.Count < 2)
        {
            return 0.0;
        }

        angles.Sort();
        var maxGap = 0.0;
        for (var i = 1; i < angles.Count; i++)
        {
            var gap = angles[i] - angles[i - 1];
            if (gap > maxGap)
            {
                maxGap = gap;
            }
        }

        var wrapGap = (360.0 - angles[^1]) + angles[0];
        if (wrapGap > maxGap)
        {
            maxGap = wrapGap;
        }

        return Math.Clamp(360.0 - maxGap, 0.0, 360.0);
    }

    private static bool TryPick5Distinct(Random rng, int count, Span<int> indices)
    {
        for (var i = 0; i < 5; i++)
        {
            var candidate = rng.Next(count);
            for (var j = 0; j < i; j++)
            {
                if (indices[j] == candidate)
                {
                    return false;
                }
            }

            indices[i] = candidate;
        }

        return true;
    }

    private static bool TrySolveLinear3x3(double[,] matrix, double[] rhs, out double[] solution)
    {
        solution = new double[3];
        var a = new double[3, 4];
        for (var r = 0; r < 3; r++)
        {
            a[r, 0] = matrix[r, 0];
            a[r, 1] = matrix[r, 1];
            a[r, 2] = matrix[r, 2];
            a[r, 3] = rhs[r];
        }

        for (var col = 0; col < 3; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(a[col, col]);
            for (var row = col + 1; row < 3; row++)
            {
                var candidateAbs = Math.Abs(a[row, col]);
                if (candidateAbs > maxAbs)
                {
                    maxAbs = candidateAbs;
                    pivotRow = row;
                }
            }

            if (maxAbs <= 1e-13 || !double.IsFinite(maxAbs))
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var k = col; k < 4; k++)
                {
                    (a[col, k], a[pivotRow, k]) = (a[pivotRow, k], a[col, k]);
                }
            }

            var pivot = a[col, col];
            for (var row = col + 1; row < 3; row++)
            {
                var factor = a[row, col] / pivot;
                for (var k = col; k < 4; k++)
                {
                    a[row, k] -= factor * a[col, k];
                }
            }
        }

        for (var row = 2; row >= 0; row--)
        {
            var sum = a[row, 3];
            for (var col = row + 1; col < 3; col++)
            {
                sum -= a[row, col] * solution[col];
            }

            var diag = a[row, row];
            if (Math.Abs(diag) <= 1e-13)
            {
                return false;
            }

            solution[row] = sum / diag;
            if (!double.IsFinite(solution[row]))
            {
                return false;
            }
        }

        return true;
    }

    private static double Determinant3x3(double[,] m)
    {
        return (m[0, 0] * ((m[1, 1] * m[2, 2]) - (m[1, 2] * m[2, 1])))
               - (m[0, 1] * ((m[1, 0] * m[2, 2]) - (m[1, 2] * m[2, 0])))
               + (m[0, 2] * ((m[1, 0] * m[2, 1]) - (m[1, 1] * m[2, 0])));
    }

    private static double ComputeFrobeniusNorm3x3(double[,] m)
    {
        double sum = 0.0;
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                sum += m[r, c] * m[r, c];
            }
        }

        return Math.Sqrt(sum);
    }

    private static double QuadraticForm3x3(double[,] m, double[] v)
    {
        var y0 = (m[0, 0] * v[0]) + (m[0, 1] * v[1]) + (m[0, 2] * v[2]);
        var y1 = (m[1, 0] * v[0]) + (m[1, 1] * v[1]) + (m[1, 2] * v[2]);
        var y2 = (m[2, 0] * v[0]) + (m[2, 1] * v[1]) + (m[2, 2] * v[2]);
        return (v[0] * y0) + (v[1] * y1) + (v[2] * y2);
    }

    private static double EigenResidualNorm(double[,] b, double[] v)
    {
        var r0 = (b[0, 0] * v[0]) + (b[0, 1] * v[1]) + (b[0, 2] * v[2]);
        var r1 = (b[1, 0] * v[0]) + (b[1, 1] * v[1]) + (b[1, 2] * v[2]);
        var r2 = (b[2, 0] * v[0]) + (b[2, 1] * v[1]) + (b[2, 2] * v[2]);
        return Math.Sqrt((r0 * r0) + (r1 * r1) + (r2 * r2));
    }

    private readonly record struct LineSeed(double Vx, double Vy, double X0, double Y0);

    private readonly record struct CircleSeed(double Cx, double Cy, double Radius);

    private readonly record struct EllipseSeed(double Cx, double Cy, double MajorAxis, double MinorAxis, double AngleDegrees);
}
