using System.Numerics;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Segmentation;

public readonly record struct RansacPlaneResult(Vector3 Normal, float D, int[] Inliers)
{
    public int InlierCount => Inliers.Length;
}

/// <summary>
/// RANSAC plane segmentation for point clouds.
/// Returns a plane model (normal, d) for ax+by+cz+d=0 and the inlier indices.
/// </summary>
public sealed class RansacPlaneSegmentation
{
    private readonly int? _seed;
    private readonly MatPool _pool;

    public RansacPlaneSegmentation(int? seed = null, MatPool? pool = null)
    {
        _seed = seed;
        _pool = pool ?? MatPool.Shared;
    }

    public RansacPlaneResult Segment(
        PointCloud cloud,
        float distanceThreshold = 0.01f,
        int maxIterations = 1000,
        int minInliers = 100) =>
        Segment(cloud, distanceThreshold, maxIterations, minInliers, CancellationToken.None);

    public RansacPlaneResult Segment(
        PointCloud cloud,
        float distanceThreshold,
        int maxIterations,
        int minInliers,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        ObjectDisposedException.ThrowIf(cloud.IsDisposed, cloud);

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

        int n = cloud.Count;
        if (n < 3 || minInliers > n)
        {
            return new RansacPlaneResult(Vector3.Zero, 0f, Array.Empty<int>());
        }

        var buffer = new Vector3[n];
        unsafe
        {
            var points = (float*)cloud.Points.DataPointer;
            int pointStep = (int)cloud.Points.Step() / sizeof(float);
            for (int i = 0; i < n; i++)
            {
                if ((i & 1023) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var row = points + i * pointStep;
                buffer[i] = new Vector3(row[0], row[1], row[2]);
            }
        }

        var coreResult = RansacPlaneSegmentationCore.Segment(
            buffer,
            distanceThreshold,
            maxIterations,
            minInliers,
            _seed,
            cancellationToken);

        return new RansacPlaneResult(coreResult.Normal, coreResult.D, coreResult.Inliers);
    }

    public PointCloud ExtractInlierCloud(PointCloud input, ReadOnlySpan<int> inliers)
    {
        ArgumentNullException.ThrowIfNull(input);
        ObjectDisposedException.ThrowIf(input.IsDisposed, input);

        int n = inliers.Length;
        bool hasColors = input.Colors != null;
        bool hasNormals = input.Normals != null;

        if (n == 0)
        {
            Mat? emptyPoints = null;
            Mat? emptyColors = null;
            Mat? emptyNormals = null;
            try
            {
                emptyPoints = new Mat(0, 3, MatType.CV_32FC1);
                emptyColors = hasColors ? new Mat(0, 3, MatType.CV_8UC1) : null;
                emptyNormals = hasNormals ? new Mat(0, 3, MatType.CV_32FC1) : null;
                return new PointCloud(emptyPoints, emptyColors, emptyNormals, isOrganized: false, pool: _pool);
            }
            catch
            {
                emptyPoints?.Dispose();
                emptyColors?.Dispose();
                emptyNormals?.Dispose();
                throw;
            }
        }

        Mat? outPoints = null;
        Mat? outColors = null;
        Mat? outNormals = null;
        bool transferred = false;
        try
        {
            outPoints = _pool.Rent(width: 3, height: n, type: MatType.CV_32FC1);
            outColors = hasColors ? _pool.Rent(width: 3, height: n, type: MatType.CV_8UC1) : null;
            outNormals = hasNormals ? _pool.Rent(width: 3, height: n, type: MatType.CV_32FC1) : null;

            var srcP = input.Points.GetGenericIndexer<float>();
            var dstP = outPoints.GetGenericIndexer<float>();
            var srcC = input.Colors?.GetGenericIndexer<byte>();
            var dstC = outColors?.GetGenericIndexer<byte>();
            var srcN = input.Normals?.GetGenericIndexer<float>();
            var dstN = outNormals?.GetGenericIndexer<float>();

            for (int r = 0; r < n; r++)
            {
                int i = inliers[r];
                if ((uint)i >= (uint)input.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(inliers), $"Inlier index {i} is out of range [0, {input.Count}).");
                }

                dstP[r, 0] = srcP[i, 0];
                dstP[r, 1] = srcP[i, 1];
                dstP[r, 2] = srcP[i, 2];

                if (dstC != null && srcC != null)
                {
                    dstC[r, 0] = srcC[i, 0];
                    dstC[r, 1] = srcC[i, 1];
                    dstC[r, 2] = srcC[i, 2];
                }

                if (dstN != null && srcN != null)
                {
                    dstN[r, 0] = srcN[i, 0];
                    dstN[r, 1] = srcN[i, 1];
                    dstN[r, 2] = srcN[i, 2];
                }
            }

            var cloud = new PointCloud(outPoints, outColors, outNormals, isOrganized: false, pool: _pool);
            transferred = true;
            return cloud;
        }
        finally
        {
            if (!transferred)
            {
                if (outPoints != null) _pool.Return(outPoints);
                if (outColors != null) _pool.Return(outColors);
                if (outNormals != null) _pool.Return(outNormals);
            }
        }
    }
}
