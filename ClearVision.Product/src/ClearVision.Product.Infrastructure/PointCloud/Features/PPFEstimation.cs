using System.Numerics;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Features;

public sealed class PPFEstimation
{
    private readonly MatPool _pool;

    public PPFEstimation(MatPool? pool = null)
    {
        _pool = pool ?? MatPool.Shared;
    }

    /// <summary>
    /// Compute an alpha-less canonicalized 4D PPF map keyed by reference point index.
    /// Each entry stores features that are stable under a joint normal sign flip, but this is still not a full
    /// canonical PPF vote contract because alpha_m is not included here.
    /// </summary>
    public Dictionary<int, List<PPFFeature>> ComputeModel(
        PointCloud model,
        float normalRadius = 0.03f,
        float featureRadius = 0.05f,
        bool useExistingNormals = true)
    {
        if (model == null)
            throw new ArgumentNullException(nameof(model));
        if (model.IsDisposed)
            throw new ObjectDisposedException(nameof(model), "点云对象已释放，无法计算 PPF 特征。");
        if (normalRadius <= 0 || !float.IsFinite(normalRadius))
        {
            throw new ArgumentOutOfRangeException(nameof(normalRadius), "normalRadius must be positive and finite.");
        }
        if (featureRadius <= 0 || !float.IsFinite(featureRadius))
        {
            throw new ArgumentOutOfRangeException(nameof(featureRadius), "featureRadius must be positive and finite.");
        }

        int n = model.Count;
        if (n < 2)
        {
            var empty = new Dictionary<int, List<PPFFeature>>(capacity: n);
            for (int i = 0; i < n; i++)
            {
                empty[i] = new List<PPFFeature>(capacity: 0);
            }

            return empty;
        }

        var normals = GetOrEstimateNormals(model, normalRadius, useExistingNormals);
        try
        {
            return ComputeModelCore(model.Points, normals, n, featureRadius, CancellationToken.None);
        }
        finally
        {
            ReturnMat(normals);
        }
    }

    /// <summary>
    /// 基于已完成法线归一化与朝向一致化的点云计算 PPF 特征字典，避免重复执行法线一致化。
    /// </summary>
    internal Dictionary<int, List<PPFFeature>> ComputeModelFromPreparedNormals(
        PointCloud modelWithNormals,
        float featureRadius,
        CancellationToken cancellationToken = default)
    {
        if (modelWithNormals == null)
            throw new ArgumentNullException(nameof(modelWithNormals));
        if (modelWithNormals.IsDisposed)
            throw new ObjectDisposedException(nameof(modelWithNormals), "点云对象已释放，无法计算 PPF 特征。");
        if (modelWithNormals.Normals == null)
            throw new ArgumentException("modelWithNormals must contain prepared normals.", nameof(modelWithNormals));
        if (featureRadius <= 0 || !float.IsFinite(featureRadius))
            throw new ArgumentOutOfRangeException(nameof(featureRadius), "featureRadius must be positive and finite.");

        return ComputeModelCore(modelWithNormals.Points, modelWithNormals.Normals, modelWithNormals.Count, featureRadius, cancellationToken);
    }

    private static Dictionary<int, List<PPFFeature>> ComputeModelCore(
        Mat pointsMat,
        Mat normalsMat,
        int n,
        float featureRadius,
        CancellationToken cancellationToken)
    {
        if (n < 2)
        {
            var empty = new Dictionary<int, List<PPFFeature>>(capacity: n);
            for (int i = 0; i < n; i++)
            {
                empty[i] = new List<PPFFeature>(capacity: 0);
            }

            return empty;
        }

        var nIdx = normalsMat.GetGenericIndexer<float>();
        var points = pointsMat.GetGenericIndexer<float>();

        var grid = SpatialHashGrid.Build(points, n, cellSize: featureRadius);
        var r2 = (double)featureRadius * featureRadius;
        var neighbors = new List<int>(capacity: 64);

        var map = new Dictionary<int, List<PPFFeature>>(capacity: n);

        for (int i = 0; i < n; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var p1 = new Vector3(points[i, 0], points[i, 1], points[i, 2]);
            var n1 = new Vector3(nIdx[i, 0], nIdx[i, 1], nIdx[i, 2]);
            if (!PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.TryNormalize(n1, out n1))
            {
                map[i] = new List<PPFFeature>(capacity: 0);
                continue;
            }

            neighbors.Clear();
            SpatialHashGrid.CollectRadiusNeighbors(points, i, grid, featureRadius, r2, neighbors);

            var features = new List<PPFFeature>(capacity: neighbors.Count);

            for (int t = 0; t < neighbors.Count; t++)
            {
                var j = neighbors[t];
                var p2 = new Vector3(points[j, 0], points[j, 1], points[j, 2]);
                var n2 = new Vector3(nIdx[j, 0], nIdx[j, 1], nIdx[j, 2]);

                if (PPFEstimationCore.TryComputeCanonicalFeature(p1, n1, p2, n2, out var ppf) && ppf.Distance > 0f)
                {
                    features.Add(ppf);
                }
            }

            map[i] = features;
        }

        return map;
    }

    /// <summary>
    /// Return a new point cloud with computed normals (always a deep copy to avoid shared disposal).
    /// </summary>
    public PointCloud ComputePointCloudWithNormals(PointCloud input, float normalRadius = 0.03f, bool useExistingNormals = true)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));
        if (input.IsDisposed)
            throw new ObjectDisposedException(nameof(input), "点云对象已释放，无法估计法线。");
        if (normalRadius <= 0 || !float.IsFinite(normalRadius))
        {
            throw new ArgumentOutOfRangeException(nameof(normalRadius), "normalRadius must be positive and finite.");
        }

        var n = input.Count;
        if (n == 0)
        {
            var emptyPoints = new Mat(0, 3, MatType.CV_32FC1);
            var emptyColors = input.Colors != null ? new Mat(0, 3, MatType.CV_8UC1) : null;
            var emptyNormals = new Mat(0, 3, MatType.CV_32FC1);
            return new PointCloud(emptyPoints, emptyColors, emptyNormals, isOrganized: false, pool: _pool);
        }

        Mat? outPoints = null;
        Mat? outColors = null;
        Mat? normals = null;

        try
        {
            outPoints = _pool.Rent(width: 3, height: n, type: MatType.CV_32FC1);
            input.Points.CopyTo(outPoints);

            if (input.Colors != null)
            {
                outColors = _pool.Rent(width: 3, height: n, type: MatType.CV_8UC1);
                input.Colors.CopyTo(outColors);
            }

            normals = GetOrEstimateNormals(input, normalRadius, useExistingNormals);
            return new PointCloud(outPoints, outColors, normals, isOrganized: false, pool: _pool);
        }
        catch
        {
            if (normals != null) ReturnMat(normals);
            if (outColors != null) ReturnMat(outColors);
            if (outPoints != null) ReturnMat(outPoints);
            throw;
        }
    }

    private Mat GetOrEstimateNormals(PointCloud cloud, float normalRadius, bool useExistingNormals)
    {
        if (useExistingNormals && cloud.Normals != null)
        {
            // Deep copy to keep ownership clear.
            var n = cloud.Count;
            var normals = _pool.Rent(width: 3, height: n, type: MatType.CV_32FC1);
            try
            {
                cloud.Normals.CopyTo(normals);
                NormalEstimation.NormalizeAndOrientConsistently(cloud.Points, normals, normalRadius);
                return normals;
            }
            catch
            {
                ReturnMat(normals);
                throw;
            }
        }

        // NormalEstimation.Estimate 内部已完成一次 NormalizeAndOrientConsistently，无需重复调用。
        var estimator = new NormalEstimation(_pool);
        return estimator.Estimate(cloud, normalRadius);
    }

    private void ReturnMat(Mat mat)
    {
        if (mat.IsDisposed)
        {
            return;
        }

        if (mat.Rows <= 0 || mat.Cols <= 0)
        {
            mat.Dispose();
            return;
        }

        _pool.Return(mat);
    }
}
