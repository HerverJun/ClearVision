// GeometricFittingLineSolver.cs
// 纯托管直线鲁棒拟合求解器：加权正交总体最小二乘（2x2 协方差主特征向量 TLS）+ 2 点 RANSAC 初值 + Huber/Tukey Biweight IRLS + 内点真实投影线段跨度。

using static ClearVision.Product.Infrastructure.Operators.GeometricFittingMath;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class GeometricFittingLineSolver
{
    internal static GeoLineFitResult FitLine(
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
        if (stats.InlierCount < 2)
        {
            return GeoLineFitResult.Failure("Insufficient line inliers remained after robust filtering.");
        }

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

    private static void ComputeSignedLineResiduals(GeoPoint2D[] points, LineSeed model, double[] residuals)
    {
        for (var i = 0; i < points.Length; i++)
        {
            residuals[i] = (-model.Vy * (points[i].X - model.X0)) + (model.Vx * (points[i].Y - model.Y0));
        }
    }

    private readonly record struct LineSeed(double Vx, double Vy, double X0, double Y0);
}
