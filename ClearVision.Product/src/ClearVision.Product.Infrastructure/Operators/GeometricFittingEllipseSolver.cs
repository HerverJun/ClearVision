// GeometricFittingEllipseSolver.cs
// 纯托管椭圆鲁棒拟合求解器：加权 Halíř & Flusser (1998) 分块正定直接椭圆拟合（严格满足 4AC - B^2 > 0）+ 5 点 RANSAC + Sampson 一阶几何距离 IRLS。

using static ClearVision.Product.Infrastructure.Operators.GeometricFittingMath;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class GeometricFittingEllipseSolver
{
    internal static GeoEllipseFitResult FitEllipse(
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

                var rawAngleDiff = Math.Abs(next.AngleDegrees - model.AngleDegrees) % 180.0;
                var minAngleDiff = Math.Min(rawAngleDiff, 180.0 - rawAngleDiff);
                var axisGap = Math.Abs(next.MajorAxis - next.MinorAxis);
                var angleTerm = axisGap > 1e-3 ? minAngleDiff * (axisGap * 0.5 * Math.PI / 180.0) : 0.0;
                var deltaParam = Math.Abs(next.Cx - model.Cx)
                                 + Math.Abs(next.Cy - model.Cy)
                                 + Math.Abs(next.MajorAxis - model.MajorAxis)
                                 + Math.Abs(next.MinorAxis - model.MinorAxis)
                                 + angleTerm;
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

    private static void ComputeSampsonEllipseResiduals(GeoPoint2D[] points, EllipseSeed model, double[] residuals)
    {
        for (var i = 0; i < points.Length; i++)
        {
            residuals[i] = ComputeSignedSampsonPointResidual(points[i], model);
        }
    }

    internal static double ComputeSampsonEllipseDistance(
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
        var minSemiAxis = Math.Min(a, b);
        if (gradNorm <= 1e-9)
        {
            return -minSemiAxis;
        }

        var sampson = f / gradNorm;
        if (!double.IsFinite(sampson))
        {
            return f < 0.0 ? -minSemiAxis : double.MaxValue;
        }

        return f < 0.0 ? Math.Max(sampson, -minSemiAxis) : sampson;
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

    private readonly record struct EllipseSeed(double Cx, double Cy, double MajorAxis, double MinorAxis, double AngleDegrees);
}
