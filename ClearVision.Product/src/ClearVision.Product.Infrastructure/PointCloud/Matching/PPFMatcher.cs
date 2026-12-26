using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Features;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Matching;

public readonly record struct PPFMatchResult(
    bool IsMatched,
    Matrix4x4 TransformModelToScene,
    int InlierCount,
    int CorrespondenceCount,
    double RmsError,
    bool IsAmbiguous = false,
    double AmbiguityScore = 0.0,
    double StabilityScore = 0.0,
    double NormalConsistency = 0.0);

/// <summary>
/// Simplified alpha-less PPF-based surface matching:
/// - Ensures consistent surface normals on model and scene clouds (without redundant orientation after PCA estimation).
/// - Caches the quantized canonicalized 4D PPF model hash table per model cloud.
/// - Delegates voting, RANSAC, coarse-to-fine ICP refinement, and ambiguity/stability/normal-consistency verification
///   to the single shared managed core (<see cref="PPFMatchCore"/>).
/// </summary>
public sealed class PPFMatcher
{
    public const double MinimumRecommendedNormalConsistency = PPFMatchCore.MinimumRecommendedNormalConsistency;
    public const double MinimumRecommendedStabilityScore = PPFMatchCore.MinimumRecommendedStabilityScore;
    private const int MaxCachedVariantsPerModel = 8;
    private static readonly ConditionalWeakTable<PointCloud, ConcurrentDictionary<ModelHashCacheKey, PPFMatchCore.ManagedModelHash>> ModelHashCache = new();

    private readonly MatPool _pool;
    private readonly int? _seed;

    public PPFMatcher(int? seed = null, MatPool? pool = null)
    {
        _pool = pool ?? MatPool.Shared;
        _seed = seed;
    }

    public PPFMatchResult Match(
        PointCloud model,
        PointCloud scene,
        float normalRadius = 0.03f,
        float featureRadius = 0.05f,
        float distanceStep = 0.01f,
        float angleStepRad = 0.05f,
        int numSamples = 100,
        int modelRefStride = 3,
        int maxPairsPerKey = 64,
        int maxCorrespondences = 5000,
        int ransacIterations = 800,
        float inlierThreshold = 0.005f,
        int minInliers = 80,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (model == null)
            throw new ArgumentNullException(nameof(model));
        if (scene == null)
            throw new ArgumentNullException(nameof(scene));
        if (model.IsDisposed)
            throw new ObjectDisposedException(nameof(model), "模型点云已释放，无法执行 PPF 匹配。");
        if (scene.IsDisposed)
            throw new ObjectDisposedException(nameof(scene), "场景点云已释放，无法执行 PPF 匹配。");
        if (model.Count < 3 || scene.Count < 3)
        {
            return new PPFMatchResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity);
        }

        if (normalRadius <= 0 || !float.IsFinite(normalRadius))
            throw new ArgumentOutOfRangeException(nameof(normalRadius));
        if (featureRadius <= 0 || !float.IsFinite(featureRadius))
            throw new ArgumentOutOfRangeException(nameof(featureRadius));
        if (distanceStep <= 0 || !float.IsFinite(distanceStep))
            throw new ArgumentOutOfRangeException(nameof(distanceStep));
        if (angleStepRad <= 0 || !float.IsFinite(angleStepRad))
            throw new ArgumentOutOfRangeException(nameof(angleStepRad));
        if (numSamples <= 0)
            throw new ArgumentOutOfRangeException(nameof(numSamples));
        if (modelRefStride <= 0)
            throw new ArgumentOutOfRangeException(nameof(modelRefStride));
        if (maxPairsPerKey <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxPairsPerKey));
        if (maxCorrespondences <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCorrespondences));
        if (ransacIterations <= 0)
            throw new ArgumentOutOfRangeException(nameof(ransacIterations));
        if (inlierThreshold <= 0 || !float.IsFinite(inlierThreshold))
            throw new ArgumentOutOfRangeException(nameof(inlierThreshold));
        if (minInliers <= 0)
            throw new ArgumentOutOfRangeException(nameof(minInliers));

        // Ensure both clouds have normalized, consistently oriented normals.
        using var modelWithNormals = EnsureNormals(model, normalRadius);
        cancellationToken.ThrowIfCancellationRequested();
        using var sceneWithNormals = EnsureNormals(scene, normalRadius);
        cancellationToken.ThrowIfCancellationRequested();

        var modelPoints = ExtractVectors(modelWithNormals.Points, modelWithNormals.Count);
        var modelNormals = ExtractVectors(modelWithNormals.Normals!, modelWithNormals.Count);
        var scenePoints = ExtractVectors(sceneWithNormals.Points, sceneWithNormals.Count);
        var sceneNormals = ExtractVectors(sceneWithNormals.Normals!, sceneWithNormals.Count);

        var modelHash = GetOrBuildModelHash(
            model,
            modelPoints,
            modelNormals,
            normalRadius,
            featureRadius,
            distanceStep,
            angleStepRad,
            modelRefStride,
            maxPairsPerKey,
            cancellationToken);

        var rng = _seed.HasValue ? new Random(_seed.Value) : new Random(Random.Shared.Next());
        var coreResult = PPFMatchCore.MatchPrepared(
            modelPoints,
            modelNormals,
            scenePoints,
            sceneNormals,
            modelHash,
            featureRadius,
            distanceStep,
            angleStepRad,
            numSamples,
            modelRefStride,
            maxPairsPerKey,
            maxCorrespondences,
            ransacIterations,
            inlierThreshold,
            minInliers,
            rng,
            cancellationToken);

        return new PPFMatchResult(
            coreResult.IsMatched,
            coreResult.TransformModelToScene,
            coreResult.InlierCount,
            coreResult.CorrespondenceCount,
            coreResult.RmsError,
            coreResult.IsAmbiguous,
            coreResult.AmbiguityScore,
            coreResult.StabilityScore,
            coreResult.NormalConsistency);
    }

    private PointCloud EnsureNormals(PointCloud input, float normalRadius)
    {
        if (input.Normals != null)
        {
            // External normals may be unnormalized or inconsistently flipped; orient once on a deep copy.
            Mat? p = null;
            Mat? c = null;
            Mat? n = null;
            try
            {
                p = _pool.Rent(width: 3, height: input.Count, type: MatType.CV_32FC1);
                input.Points.CopyTo(p);

                if (input.Colors != null)
                {
                    c = _pool.Rent(width: 3, height: input.Count, type: MatType.CV_8UC1);
                    input.Colors.CopyTo(c);
                }

                n = _pool.Rent(width: 3, height: input.Count, type: MatType.CV_32FC1);
                input.Normals.CopyTo(n);
                NormalEstimation.NormalizeAndOrientConsistently(p, n, normalRadius);

                return new PointCloud(p, c, n, isOrganized: false, pool: _pool);
            }
            catch
            {
                if (n != null && !n.IsDisposed) _pool.Return(n);
                if (c != null && !c.IsDisposed) _pool.Return(c);
                if (p != null && !p.IsDisposed) _pool.Return(p);
                throw;
            }
        }

        // NormalEstimation.Estimate already performs NormalizeAndOrientConsistently once.
        var estimator = new NormalEstimation(_pool);
        Mat? normals = null;
        Mat? outPoints = null;
        Mat? outColors = null;
        try
        {
            normals = estimator.Estimate(input, normalRadius);

            outPoints = _pool.Rent(width: 3, height: input.Count, type: MatType.CV_32FC1);
            input.Points.CopyTo(outPoints);

            if (input.Colors != null)
            {
                outColors = _pool.Rent(width: 3, height: input.Count, type: MatType.CV_8UC1);
                input.Colors.CopyTo(outColors);
            }

            return new PointCloud(outPoints, outColors, normals, isOrganized: false, pool: _pool);
        }
        catch
        {
            if (outColors != null && !outColors.IsDisposed) _pool.Return(outColors);
            if (outPoints != null && !outPoints.IsDisposed) _pool.Return(outPoints);
            if (normals != null && !normals.IsDisposed) _pool.Return(normals);
            throw;
        }
    }

    private static Vector3[] ExtractVectors(Mat mat, int count)
    {
        var vectors = new Vector3[count];
        var idx = mat.GetGenericIndexer<float>();
        for (int i = 0; i < count; i++)
        {
            vectors[i] = new Vector3(idx[i, 0], idx[i, 1], idx[i, 2]);
        }

        return vectors;
    }

    private static PPFMatchCore.ManagedModelHash GetOrBuildModelHash(
        PointCloud sourceModel,
        Vector3[] modelPoints,
        Vector3[] modelNormals,
        float normalRadius,
        float featureRadius,
        float distanceStep,
        float angleStepRad,
        int refStride,
        int maxPairsPerKey,
        CancellationToken cancellationToken)
    {
        var fingerprint = ComputeCloudFingerprint(modelPoints, modelNormals);
        var key = new ModelHashCacheKey(
            sourceModel.Count,
            fingerprint,
            normalRadius,
            featureRadius,
            distanceStep,
            angleStepRad,
            refStride,
            maxPairsPerKey);

        var perModelCache = ModelHashCache.GetOrCreateValue(sourceModel);
        if (perModelCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var built = PPFMatchCore.BuildModelHash(
            modelPoints,
            modelNormals,
            featureRadius,
            distanceStep,
            angleStepRad,
            refStride,
            maxPairsPerKey,
            cancellationToken);

        var hash = perModelCache.GetOrAdd(key, built);
        if (perModelCache.Count > MaxCachedVariantsPerModel)
        {
            perModelCache.Clear();
            perModelCache.TryAdd(key, hash);
        }

        return hash;
    }

    private static ulong ComputeCloudFingerprint(Vector3[] points, Vector3[] normals)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var h = offsetBasis;
        h ^= (uint)points.Length;
        h *= prime;

        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            var n = normals[i];
            h ^= (uint)BitConverter.SingleToInt32Bits(p.X); h *= prime;
            h ^= (uint)BitConverter.SingleToInt32Bits(p.Y); h *= prime;
            h ^= (uint)BitConverter.SingleToInt32Bits(p.Z); h *= prime;
            h ^= (uint)BitConverter.SingleToInt32Bits(n.X); h *= prime;
            h ^= (uint)BitConverter.SingleToInt32Bits(n.Y); h *= prime;
            h ^= (uint)BitConverter.SingleToInt32Bits(n.Z); h *= prime;
        }

        return h;
    }

    private readonly record struct ModelHashCacheKey(
        int Count,
        ulong ContentFingerprint,
        float NormalRadius,
        float FeatureRadius,
        float DistanceStep,
        float AngleStepRad,
        int RefStride,
        int MaxPairsPerKey);

    // 保留供既定契约测试反射调用的薄类型与静态代理，全部直接委托给统一核心 PPFMatchCore（零重复逻辑）
    private readonly record struct HypothesisLandscape(
        double DominantVoteRatio,
        double CompetitiveSupportRatio,
        double CompetitiveVoteRatio,
        int CompetitiveClusterCount,
        double PoseSpreadScore)
    {
        public PPFMatchCore.HypothesisLandscape ToCore() =>
            new(DominantVoteRatio, CompetitiveSupportRatio, CompetitiveVoteRatio, CompetitiveClusterCount, PoseSpreadScore);
    }

    private readonly record struct SymmetryDescriptor(double SphericalScore, double AxialScore, double ExtentScore)
    {
        public PPFMatchCore.SymmetryDescriptor ToCore() =>
            new(SphericalScore, AxialScore, ExtentScore);
    }

    private static double ComputeIsotropicSymmetryPrior(SymmetryDescriptor symmetry, double dominantEvidenceScore) =>
        PPFMatchCore.ComputeIsotropicSymmetryPrior(symmetry.ToCore(), dominantEvidenceScore);

    private static bool ShouldForceSphericalAmbiguity(
        int bestSupport,
        int secondarySupport,
        double bestNormalConsistency,
        SymmetryDescriptor symmetry,
        HypothesisLandscape landscape) =>
        PPFMatchCore.ShouldForceSphericalAmbiguity(
            bestSupport,
            secondarySupport,
            bestNormalConsistency,
            symmetry.ToCore(),
            landscape.ToCore());

    private static double ComputeAmbiguityScore(
        int bestSupport,
        double bestRms,
        double bestNormalConsistency,
        int secondarySupport,
        double secondaryRms,
        double secondaryNormalConsistency,
        SymmetryDescriptor symmetry,
        HypothesisLandscape landscape) =>
        PPFMatchCore.ComputeAmbiguityScore(
            bestSupport,
            bestRms,
            bestNormalConsistency,
            secondarySupport,
            secondaryRms,
            secondaryNormalConsistency,
            symmetry.ToCore(),
            landscape.ToCore());

    private static bool IsAmbiguousPose(
        int bestSupport,
        int secondarySupport,
        Matrix4x4 bestTransform,
        Matrix4x4 secondaryTransform,
        float inlierThreshold,
        double ambiguityScore,
        SymmetryDescriptor symmetry,
        double bestRms,
        double secondaryRms,
        double bestNormalConsistency,
        double secondaryNormalConsistency,
        HypothesisLandscape landscape) =>
        PPFMatchCore.IsAmbiguousPose(
            bestSupport,
            secondarySupport,
            bestTransform,
            secondaryTransform,
            inlierThreshold,
            ambiguityScore,
            symmetry.ToCore(),
            bestRms,
            secondaryRms,
            bestNormalConsistency,
            secondaryNormalConsistency,
            landscape.ToCore());
}
