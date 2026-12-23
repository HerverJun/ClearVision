using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Pure managed (zero OpenCvSharp dependency) result for RANSAC plane segmentation.
/// Represents normalized plane equation ax + by + cz + d = 0 and original inlier indices.
/// </summary>
public readonly record struct PlaneSegmentationResult(Vector3 Normal, float D, int[] Inliers)
{
    public int InlierCount => Inliers.Length;
}

/// <summary>
/// Pure managed (zero OpenCvSharp dependency) core for RANSAC plane segmentation:
/// input-port normalization, parameter validation, finite-point filtering,
/// double-precision plane fitting, and Jacobi PCA refinement.
/// </summary>
public static class RansacPlaneSegmentationCore
{
    public const string PointCloudPortName = "PointCloud";

    public const double DefaultDistanceThreshold = 0.01;
    public const double MinDistanceThreshold = 1e-6;
    public const double MaxDistanceThreshold = 1000.0;

    public const int DefaultMaxIterations = 1000;
    public const int MinMaxIterations = 1;
    public const int MaxMaxIterations = 200_000;

    public const int DefaultMinInliers = 100;
    public const int MinMinInliers = 1;
    public const int MaxMinInliers = 10_000_000;

    public const int DefaultRandomSeed = 0;

    private const int CoarseEvaluationThreshold = 200_000;
    private const int MaxCoarseSamples = 32_768;
    private const int MaxCandidatePlanes = 8;
    private const int MaxSeedHashSamples = 1_024;
    private const uint FnvOffset = 2166136261u;
    private const uint FnvPrime = 16777619u;
    private const int SeedFallback = 20260419;

    /// <summary>
    /// Normalizes the declared <c>PointCloud</c> input port key in place using case-insensitive matching.
    /// Rejects ambiguous duplicate keys that differ only by case, and preserves all unrelated extension keys.
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs == null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!string.Equals(key, PointCloudPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey != null)
            {
                error = $"输入端口冲突：检测到多个大小写不同的 {PointCloudPortName} 键（'{matchedKey}' 与 '{key}'）。";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey != null && !string.Equals(matchedKey, PointCloudPortName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[PointCloudPortName] = value;
        }

        return true;
    }

    /// <summary>
    /// Validates RANSAC plane segmentation parameters.
    /// </summary>
    public static bool TryValidateParameters(
        double distanceThreshold,
        int maxIterations,
        int minInliers,
        int randomSeed,
        out string error)
    {
        if (!double.IsFinite(distanceThreshold) || distanceThreshold <= 0.0 ||
            distanceThreshold < MinDistanceThreshold || distanceThreshold > MaxDistanceThreshold)
        {
            error = $"DistanceThreshold 必须为有限数值且位于 [{MinDistanceThreshold}, {MaxDistanceThreshold}] 范围内，当前值={distanceThreshold}。";
            return false;
        }

        if (maxIterations < MinMaxIterations || maxIterations > MaxMaxIterations)
        {
            error = $"MaxIterations 必须位于 [{MinMaxIterations}, {MaxMaxIterations}] 范围内，当前值={maxIterations}。";
            return false;
        }

        if (minInliers < MinMinInliers || minInliers > MaxMinInliers)
        {
            error = $"MinInliers 必须位于 [{MinMinInliers}, {MaxMinInliers}] 范围内，当前值={minInliers}。";
            return false;
        }

        if (randomSeed < 0)
        {
            error = $"RandomSeed 必须大于或等于 0，当前值={randomSeed}。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 无静默钳制地从算子实例解析并校验 RANSAC 平面分割参数。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out double distanceThreshold,
        out int maxIterations,
        out int minInliers,
        out int randomSeed,
        out string error)
    {
        distanceThreshold = DefaultDistanceThreshold;
        maxIterations = DefaultMaxIterations;
        minInliers = DefaultMinInliers;
        randomSeed = DefaultRandomSeed;

        if (@operator == null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        if (!SpatialFilterCore.TryReadStrictDoubleParam(@operator, "DistanceThreshold", DefaultDistanceThreshold, out distanceThreshold, out error) ||
            !SpatialFilterCore.TryReadStrictIntParam(@operator, "MaxIterations", DefaultMaxIterations, out maxIterations, out error) ||
            !SpatialFilterCore.TryReadStrictIntParam(@operator, "MinInliers", DefaultMinInliers, out minInliers, out error) ||
            !SpatialFilterCore.TryReadStrictIntParam(@operator, "RandomSeed", DefaultRandomSeed, out randomSeed, out error))
        {
            return false;
        }

        return TryValidateParameters(distanceThreshold, maxIterations, minInliers, randomSeed, out error);
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// Segments the dominant plane from a span of 3D points using RANSAC and double-precision PCA refinement.
    /// Non-finite points (NaN/Infinity) are ignored while preserving original input indices in the result.
    /// Degenerate (empty, &lt; 3 valid points, or collinear) inputs safely return an empty result without NaNs.
    /// </summary>
    public static PlaneSegmentationResult Segment(
        ReadOnlySpan<Vector3> points,
        float distanceThreshold = 0.01f,
        int maxIterations = 1000,
        int minInliers = 100,
        int? seed = null,
        CancellationToken cancellationToken = default)
    {
        if (distanceThreshold <= 0f || !float.IsFinite(distanceThreshold))
        {
            throw new ArgumentOutOfRangeException(nameof(distanceThreshold), "distanceThreshold must be positive and finite.");
        }

        if (maxIterations <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxIterations), "maxIterations must be > 0.");
        }

        if (minInliers <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minInliers), "minInliers must be > 0.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        int totalCount = points.Length;
        if (totalCount < 3 || minInliers > totalCount)
        {
            return EmptyResult();
        }

        // Collect valid finite point indices if any non-finite points are present.
        int[]? validIndices = BuildValidIndicesIfNeeded(points, out int validCount);
        if (validCount < 3 || minInliers > validCount)
        {
            return EmptyResult();
        }

        var rng = new Random(ResolveSeed(points, validIndices, validCount, distanceThreshold, maxIterations, minInliers, seed));
        double threshold = distanceThreshold;

        var scratch = new int[validCount];
        bool hasBest = false;
        int bestCount = 0;
        var bestInliers = Array.Empty<int>();
        var bestNormal = new Vector3d(0.0, 0.0, 1.0);
        double bestD = 0.0;

        int earlyStop = Math.Max(minInliers, (int)(validCount * 0.95));
        bool useCoarseEvaluation = validCount >= CoarseEvaluationThreshold && maxIterations > 16;
        int[] coarseSamplePositions = useCoarseEvaluation ? BuildCoarseSamplePositions(validCount) : Array.Empty<int>();
        var candidatePlanes = useCoarseEvaluation ? new List<CandidatePlane>(MaxCandidatePlanes) : null;
        double coarseEarlyStopRatio = Math.Max(0.94, ((double)minInliers / validCount) + 0.02);

        for (int iter = 0; iter < maxIterations; iter++)
        {
            if ((iter & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!TrySample3Distinct(rng, validCount, out int s1, out int s2, out int s3))
            {
                continue;
            }

            var p1 = points[MapIndex(validIndices, s1)];
            var p2 = points[MapIndex(validIndices, s2)];
            var p3 = points[MapIndex(validIndices, s3)];

            if (!TryFitPlaneFrom3Points(p1, p2, p3, out var normal, out var d))
            {
                continue;
            }

            if (useCoarseEvaluation)
            {
                int coarseCount = CountInliers(points, validIndices, coarseSamplePositions, normal, d, threshold);
                AddCandidate(candidatePlanes!, new CandidatePlane(normal, d, coarseCount));

                if (coarseEarlyStopRatio <= 1.0 && coarseCount >= coarseSamplePositions.Length * coarseEarlyStopRatio)
                {
                    break;
                }

                continue;
            }

            int count = CollectInliers(points, validIndices, validCount, normal, d, threshold, scratch);
            if (!hasBest || count > bestCount ||
                (count == bestCount && IsPreferredPlane(normal, d, bestNormal, bestD)))
            {
                hasBest = true;
                bestCount = count;
                bestNormal = normal;
                bestD = d;
                bestInliers = scratch.AsSpan(0, count).ToArray();

                if (bestCount >= earlyStop)
                {
                    break;
                }
            }
        }

        if (useCoarseEvaluation)
        {
            foreach (var candidate in candidatePlanes!
                         .OrderByDescending(x => x.InlierCount)
                         .ThenBy(x => PlaneStableScore(x.Normal, x.D))
                         .Take(MaxCandidatePlanes))
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = CollectInliers(points, validIndices, validCount, candidate.Normal, candidate.D, threshold, scratch);
                if (!hasBest || count > bestCount ||
                    (count == bestCount && IsPreferredPlane(candidate.Normal, candidate.D, bestNormal, bestD)))
                {
                    hasBest = true;
                    bestCount = count;
                    bestNormal = candidate.Normal;
                    bestD = candidate.D;
                    bestInliers = scratch.AsSpan(0, count).ToArray();

                    if (bestCount >= earlyStop)
                    {
                        break;
                    }
                }
            }
        }

        if (!hasBest || bestCount < minInliers)
        {
            return EmptyResult();
        }

        // Refine using double-precision centered covariance + 3x3 symmetric Jacobi eigendecomposition.
        var unrefinedNormal = bestNormal;
        var unrefinedD = bestD;
        var (refinedNormal, refinedD) = RefinePlanePca(points, bestInliers, bestNormal, bestD);
        if (!TryCanonicalizePlane(refinedNormal, refinedD, out refinedNormal, out refinedD))
        {
            refinedNormal = unrefinedNormal;
            refinedD = unrefinedD;
        }

        int refinedCount = CollectInliers(points, validIndices, validCount, refinedNormal, refinedD, threshold, scratch);
        var refinedInliers = scratch.AsSpan(0, refinedCount).ToArray();

        if (refinedInliers.Length < minInliers)
        {
            // Keep plane coefficients consistent with the fallback inlier set.
            return BuildResult(unrefinedNormal, unrefinedD, bestInliers);
        }

        return BuildResult(refinedNormal, refinedD, refinedInliers);
    }

    private static PlaneSegmentationResult EmptyResult() =>
        new(Vector3.Zero, 0f, Array.Empty<int>());

    private static PlaneSegmentationResult BuildResult(Vector3d normal, double d, int[] inliers)
    {
        var nf = new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z);
        var df = (float)d;
        if (!IsFinite(nf) || !float.IsFinite(df) || nf.LengthSquared() < 1e-12f)
        {
            return EmptyResult();
        }

        return new PlaneSegmentationResult(nf, df, inliers);
    }

    private static bool IsFinite(Vector3 p) =>
        float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    private static int[]? BuildValidIndicesIfNeeded(ReadOnlySpan<Vector3> points, out int validCount)
    {
        int n = points.Length;
        for (int i = 0; i < n; i++)
        {
            if (IsFinite(points[i]))
            {
                continue;
            }

            // Found at least one non-finite point; allocate compact index map.
            var indices = new int[n - 1];
            int write = 0;
            for (int j = 0; j < i; j++)
            {
                indices[write++] = j;
            }

            for (int j = i + 1; j < n; j++)
            {
                if (IsFinite(points[j]))
                {
                    indices[write++] = j;
                }
            }

            validCount = write;
            return indices;
        }

        validCount = n;
        return null;
    }

    private static int MapIndex(int[]? validIndices, int position) =>
        validIndices != null ? validIndices[position] : position;

    private static bool TryFitPlaneFrom3Points(
        Vector3 p1,
        Vector3 p2,
        Vector3 p3,
        out Vector3d normal,
        out double d)
    {
        double v1x = (double)p2.X - p1.X;
        double v1y = (double)p2.Y - p1.Y;
        double v1z = (double)p2.Z - p1.Z;

        double v2x = (double)p3.X - p1.X;
        double v2y = (double)p3.Y - p1.Y;
        double v2z = (double)p3.Z - p1.Z;

        double v1Len2 = v1x * v1x + v1y * v1y + v1z * v1z;
        double v2Len2 = v2x * v2x + v2y * v2y + v2z * v2z;
        if (v1Len2 <= 1e-24 || v2Len2 <= 1e-24)
        {
            normal = default;
            d = 0.0;
            return false;
        }

        double nx = v1y * v2z - v1z * v2y;
        double ny = v1z * v2x - v1x * v2z;
        double nz = v1x * v2y - v1y * v2x;

        double len2 = nx * nx + ny * ny + nz * nz;
        // Reject both tiny absolute cross products and nearly collinear triples (float32 quantization can produce sin(theta) ~ 1e-6).
        if (!double.IsFinite(len2) || len2 <= 1e-18 || len2 <= 1e-8 * v1Len2 * v2Len2)
        {
            normal = default;
            d = 0.0;
            return false;
        }

        double invLen = 1.0 / Math.Sqrt(len2);
        var unit = new Vector3d(nx * invLen, ny * invLen, nz * invLen);
        double offset = -(unit.X * p1.X + unit.Y * p1.Y + unit.Z * p1.Z);
        return TryCanonicalizePlane(unit, offset, out normal, out d);
    }

    private static int[] BuildCoarseSamplePositions(int validCount)
    {
        if (validCount <= MaxCoarseSamples)
        {
            var all = new int[validCount];
            for (int i = 0; i < validCount; i++)
            {
                all[i] = i;
            }

            return all;
        }

        var indices = new int[MaxCoarseSamples];
        double step = validCount / (double)MaxCoarseSamples;
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = Math.Min(validCount - 1, (int)Math.Round(i * step));
        }

        return indices;
    }

    private static int CountInliers(
        ReadOnlySpan<Vector3> points,
        int[]? validIndices,
        int[] samplePositions,
        Vector3d normal,
        double d,
        double distanceThreshold)
    {
        int count = 0;
        for (int t = 0; t < samplePositions.Length; t++)
        {
            int idx = MapIndex(validIndices, samplePositions[t]);
            var p = points[idx];
            double signedDistance = normal.X * p.X + normal.Y * p.Y + normal.Z * p.Z + d;
            if (signedDistance <= distanceThreshold && signedDistance >= -distanceThreshold)
            {
                count++;
            }
        }

        return count;
    }

    private static int CollectInliers(
        ReadOnlySpan<Vector3> points,
        int[]? validIndices,
        int validCount,
        Vector3d normal,
        double d,
        double distanceThreshold,
        int[] scratch)
    {
        int count = 0;
        for (int pos = 0; pos < validCount; pos++)
        {
            int idx = MapIndex(validIndices, pos);
            var p = points[idx];
            double signedDistance = normal.X * p.X + normal.Y * p.Y + normal.Z * p.Z + d;
            if (signedDistance <= distanceThreshold && signedDistance >= -distanceThreshold)
            {
                scratch[count++] = idx;
            }
        }

        return count;
    }

    private static void AddCandidate(List<CandidatePlane> candidates, CandidatePlane candidate)
    {
        if (candidates.Count < MaxCandidatePlanes)
        {
            candidates.Add(candidate);
            return;
        }

        int minIndex = 0;
        for (int i = 1; i < candidates.Count; i++)
        {
            if (candidates[i].InlierCount < candidates[minIndex].InlierCount)
            {
                minIndex = i;
            }
        }

        if (candidate.InlierCount > candidates[minIndex].InlierCount ||
            (candidate.InlierCount == candidates[minIndex].InlierCount &&
             IsPreferredPlane(candidate.Normal, candidate.D, candidates[minIndex].Normal, candidates[minIndex].D)))
        {
            candidates[minIndex] = candidate;
        }
    }

    private static bool TrySample3Distinct(Random rng, int n, out int i1, out int i2, out int i3)
    {
        if (n < 3)
        {
            i1 = i2 = i3 = 0;
            return false;
        }

        i1 = rng.Next(n);
        i2 = rng.Next(n - 1);
        if (i2 >= i1)
        {
            i2++;
        }

        i3 = rng.Next(n - 2);
        int lo = Math.Min(i1, i2);
        int hi = Math.Max(i1, i2);
        if (i3 >= lo)
        {
            i3++;
        }

        if (i3 >= hi)
        {
            i3++;
        }

        return true;
    }

    private static (Vector3d Normal, double D) RefinePlanePca(
        ReadOnlySpan<Vector3> points,
        int[] inliers,
        Vector3d fallbackNormal,
        double fallbackD)
    {
        if (inliers.Length < 3)
        {
            return (fallbackNormal, fallbackD);
        }

        // Centered centroid in double precision to avoid catastrophic cancellation at large coordinates.
        double cx = 0.0, cy = 0.0, cz = 0.0;
        for (int t = 0; t < inliers.Length; t++)
        {
            var p = points[inliers[t]];
            cx += p.X;
            cy += p.Y;
            cz += p.Z;
        }

        double inv = 1.0 / inliers.Length;
        cx *= inv;
        cy *= inv;
        cz *= inv;

        // Centered covariance matrix in double precision.
        double xx = 0.0, xy = 0.0, xz = 0.0, yy = 0.0, yz = 0.0, zz = 0.0;
        for (int t = 0; t < inliers.Length; t++)
        {
            var p = points[inliers[t]];
            double x = p.X - cx;
            double y = p.Y - cy;
            double z = p.Z - cz;
            xx += x * x;
            xy += x * y;
            xz += x * z;
            yy += y * y;
            yz += y * z;
            zz += z * z;
        }

        xx *= inv;
        xy *= inv;
        xz *= inv;
        yy *= inv;
        yz *= inv;
        zz *= inv;

        if (!TrySolveSmallestEigenvector3x3(xx, xy, xz, yy, yz, zz, out var normal, out double eig0, out double eig1, out double eig2))
        {
            return (fallbackNormal, fallbackD);
        }

        // Guard against collinear / coincident inlier sets where the plane normal is under-determined.
        if (eig2 <= 1e-24 || eig1 <= 1e-12 * Math.Max(1.0, eig2) || eig0 < -1e-6 * Math.Max(1.0, eig2))
        {
            return (fallbackNormal, fallbackD);
        }

        double dot = normal.X * fallbackNormal.X + normal.Y * fallbackNormal.Y + normal.Z * fallbackNormal.Z;
        if (dot < 0.0)
        {
            normal = new Vector3d(-normal.X, -normal.Y, -normal.Z);
        }

        double d = -(normal.X * cx + normal.Y * cy + normal.Z * cz);
        if (!double.IsFinite(d))
        {
            return (fallbackNormal, fallbackD);
        }

        return (normal, d);
    }

    /// <summary>
    /// Computes the eigenvector corresponding to the smallest eigenvalue of a symmetric 3x3 matrix
    /// using cyclic Jacobi rotations in double precision.
    /// </summary>
    private static bool TrySolveSmallestEigenvector3x3(
        double xx,
        double xy,
        double xz,
        double yy,
        double yz,
        double zz,
        out Vector3d smallestVector,
        out double eig0,
        out double eig1,
        out double eig2)
    {
        double a00 = xx, a01 = xy, a02 = xz;
        double a11 = yy, a12 = yz, a22 = zz;

        if (!double.IsFinite(a00) || !double.IsFinite(a01) || !double.IsFinite(a02) ||
            !double.IsFinite(a11) || !double.IsFinite(a12) || !double.IsFinite(a22))
        {
            smallestVector = default;
            eig0 = eig1 = eig2 = 0.0;
            return false;
        }

        // Columns of V hold eigenvectors.
        double v00 = 1.0, v01 = 0.0, v02 = 0.0;
        double v10 = 0.0, v11 = 1.0, v12 = 0.0;
        double v20 = 0.0, v21 = 0.0, v22 = 1.0;

        for (int sweep = 0; sweep < 50; sweep++)
        {
            double maxOff = Math.Max(Math.Abs(a01), Math.Max(Math.Abs(a02), Math.Abs(a12)));
            double scale = Math.Max(1.0, Math.Max(Math.Abs(a00), Math.Max(Math.Abs(a11), Math.Abs(a22))));
            if (maxOff <= 1e-15 * scale)
            {
                break;
            }

            if (Math.Abs(a01) >= Math.Abs(a02) && Math.Abs(a01) >= Math.Abs(a12))
            {
                JacobiRotate(ref a00, ref a11, ref a01, ref a02, ref a12,
                    ref v00, ref v01, ref v10, ref v11, ref v20, ref v21);
            }
            else if (Math.Abs(a02) >= Math.Abs(a12))
            {
                JacobiRotate(ref a00, ref a22, ref a02, ref a01, ref a12,
                    ref v00, ref v02, ref v10, ref v12, ref v20, ref v22);
            }
            else
            {
                JacobiRotate(ref a11, ref a22, ref a12, ref a01, ref a02,
                    ref v01, ref v02, ref v11, ref v12, ref v21, ref v22);
            }
        }

        double[] vals = { a00, a11, a22 };
        Vector3d[] vecs =
        {
            new(v00, v10, v20),
            new(v01, v11, v21),
            new(v02, v12, v22)
        };

        // Sort eigenvalues ascending so index 0 is smallest, 2 is largest.
        for (int i = 0; i < 2; i++)
        {
            for (int j = i + 1; j < 3; j++)
            {
                if (vals[j] < vals[i])
                {
                    (vals[i], vals[j]) = (vals[j], vals[i]);
                    (vecs[i], vecs[j]) = (vecs[j], vecs[i]);
                }
            }
        }

        eig0 = vals[0];
        eig1 = vals[1];
        eig2 = vals[2];

        var minVec = vecs[0];
        double len2 = minVec.X * minVec.X + minVec.Y * minVec.Y + minVec.Z * minVec.Z;
        if (!double.IsFinite(len2) || len2 <= 1e-24)
        {
            smallestVector = default;
            return false;
        }

        double invLen = 1.0 / Math.Sqrt(len2);
        smallestVector = new Vector3d(minVec.X * invLen, minVec.Y * invLen, minVec.Z * invLen);
        return true;
    }

    private static void JacobiRotate(
        ref double app,
        ref double aqq,
        ref double apq,
        ref double apr,
        ref double aqr,
        ref double v0p,
        ref double v0q,
        ref double v1p,
        ref double v1q,
        ref double v2p,
        ref double v2q)
    {
        if (Math.Abs(apq) <= 1e-30)
        {
            return;
        }

        double tau = (aqq - app) / (2.0 * apq);
        double t = tau >= 0.0
            ? 1.0 / (tau + Math.Sqrt(1.0 + tau * tau))
            : -1.0 / (-tau + Math.Sqrt(1.0 + tau * tau));
        double c = 1.0 / Math.Sqrt(1.0 + t * t);
        double s = t * c;

        double appNew = app - t * apq;
        double aqqNew = aqq + t * apq;
        app = appNew;
        aqq = aqqNew;
        apq = 0.0;

        double aprNew = c * apr - s * aqr;
        double aqrNew = s * apr + c * aqr;
        apr = aprNew;
        aqr = aqrNew;

        double n0p = c * v0p - s * v0q;
        double n0q = s * v0p + c * v0q;
        v0p = n0p;
        v0q = n0q;

        double n1p = c * v1p - s * v1q;
        double n1q = s * v1p + c * v1q;
        v1p = n1p;
        v1q = n1q;

        double n2p = c * v2p - s * v2q;
        double n2q = s * v2p + c * v2q;
        v2p = n2p;
        v2q = n2q;
    }

    private static int ResolveSeed(
        ReadOnlySpan<Vector3> points,
        int[]? validIndices,
        int validCount,
        float distanceThreshold,
        int maxIterations,
        int minInliers,
        int? seed)
    {
        if (seed.HasValue)
        {
            return seed.Value;
        }

        unchecked
        {
            uint hash = FnvOffset;
            Mix(ref hash, (uint)validCount);
            Mix(ref hash, (uint)maxIterations);
            Mix(ref hash, (uint)minInliers);
            Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(distanceThreshold));

            int sampleCount = Math.Min(validCount, MaxSeedHashSamples);
            int step = Math.Max(1, validCount / Math.Max(1, sampleCount));

            for (int pos = 0; pos < validCount; pos += step)
            {
                var p = points[MapIndex(validIndices, pos)];
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(p.X));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(p.Y));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(p.Z));
            }

            int last = validCount - 1;
            if (last >= 0 && last % step != 0)
            {
                var p = points[MapIndex(validIndices, last)];
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(p.X));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(p.Y));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(p.Z));
            }

            int resolved = (int)(hash & 0x7fffffff);
            return resolved == 0 ? SeedFallback : resolved;
        }
    }

    private static void Mix(ref uint hash, uint value)
    {
        hash ^= value;
        hash *= FnvPrime;
    }

    private static bool IsPreferredPlane(Vector3d candidateNormal, double candidateD, Vector3d currentNormal, double currentD) =>
        PlaneStableScore(candidateNormal, candidateD) < PlaneStableScore(currentNormal, currentD);

    private static double PlaneStableScore(Vector3d normal, double d)
    {
        if (!TryCanonicalizePlane(normal, d, out var cn, out var cd))
        {
            return double.PositiveInfinity;
        }

        return
            Math.Round(Math.Abs(cd), 9) * 1_000_000_000_000.0 +
            Math.Round(cn.Z, 9) * 1_000_000.0 +
            Math.Round(cn.Y, 9) * 1_000.0 +
            Math.Round(cn.X, 9);
    }

    private static bool TryCanonicalizePlane(Vector3d normal, double d, out Vector3d canonicalNormal, out double canonicalD)
    {
        double len2 = normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z;
        if (!double.IsFinite(len2) || !double.IsFinite(d) || len2 < 1e-24)
        {
            canonicalNormal = default;
            canonicalD = 0.0;
            return false;
        }

        double invLen = 1.0 / Math.Sqrt(len2);
        double nx = normal.X * invLen;
        double ny = normal.Y * invLen;
        double nz = normal.Z * invLen;

        double ax = Math.Abs(nx);
        double ay = Math.Abs(ny);
        double az = Math.Abs(nz);

        bool flip = (az >= ay && az >= ax && nz < 0.0) ||
                    (ay > az && ay >= ax && ny < 0.0) ||
                    (ax > az && ax > ay && nx < 0.0);

        if (flip)
        {
            nx = -nx;
            ny = -ny;
            nz = -nz;
            d = -d;
        }

        canonicalNormal = new Vector3d(nx, ny, nz);
        canonicalD = d;
        return true;
    }

    private readonly record struct Vector3d(double X, double Y, double Z);

    private readonly record struct CandidatePlane(Vector3d Normal, double D, int InlierCount);
}
