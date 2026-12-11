// GeometricFittingCircleSolver.cs
// 纯托管圆/圆弧鲁棒拟合求解器：加权 Taubin (1991) 归一化代数圆初值 + 3 点外接圆 RANSAC + 阻尼 Gauss-Newton 几何正交距离单调 IRLS + 内点圆心角跨度。

using static ClearVision.Product.Infrastructure.Operators.GeometricFittingMath;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class GeometricFittingCircleSolver
{
    internal static GeoCircleFitResult FitCircle(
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

    /// <summary>
    /// 加权 Taubin (1991) 归一化代数圆拟合：消除 Kåsa 代数拟合在短圆弧（&lt;120°）上的严重向心曲率坍缩偏置。
    /// </summary>
    internal static bool TryFitWeightedCircleTaubin(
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
        var rNormSq = (cu * cu) + (cv * cv) + mz;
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

    private static void ComputeSignedCircleResiduals(GeoPoint2D[] points, CircleSeed model, double[] residuals)
    {
        for (var i = 0; i < points.Length; i++)
        {
            var dx = points[i].X - model.Cx;
            var dy = points[i].Y - model.Cy;
            residuals[i] = Math.Sqrt((dx * dx) + (dy * dy)) - model.Radius;
        }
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

    private readonly record struct CircleSeed(double Cx, double Cy, double Radius);
}
