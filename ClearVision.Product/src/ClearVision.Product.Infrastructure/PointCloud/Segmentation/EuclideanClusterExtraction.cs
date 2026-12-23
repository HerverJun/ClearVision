using System.Numerics;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Segmentation;

public sealed class EuclideanClusterExtraction
{
    private readonly MatPool _pool;
    private int _coreInvocationCount;

    public int CoreInvocationCount => Volatile.Read(ref _coreInvocationCount);

    public EuclideanClusterExtraction(MatPool? pool = null)
    {
        _pool = pool ?? MatPool.Shared;
    }

    /// <summary>
    /// Extract clusters using Euclidean distance connectivity (3D BFS).
    /// </summary>
    public List<int[]> Extract(
        PointCloud cloud,
        float clusterTolerance = 0.02f,
        int minClusterSize = 100,
        int maxClusterSize = 1_000_000) =>
        Extract(cloud, clusterTolerance, minClusterSize, maxClusterSize, CancellationToken.None);

    public List<int[]> Extract(
        PointCloud cloud,
        float clusterTolerance,
        int minClusterSize,
        int maxClusterSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        ObjectDisposedException.ThrowIf(cloud.IsDisposed, cloud);

        if (clusterTolerance <= 0f || !float.IsFinite(clusterTolerance))
        {
            throw new ArgumentOutOfRangeException(nameof(clusterTolerance), "clusterTolerance must be positive and finite.");
        }

        if (minClusterSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minClusterSize), "minClusterSize must be > 0.");
        }

        if (maxClusterSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxClusterSize), "maxClusterSize must be > 0.");
        }

        if (minClusterSize > maxClusterSize)
        {
            throw new ArgumentOutOfRangeException(nameof(minClusterSize), "minClusterSize must be <= maxClusterSize.");
        }

        Interlocked.Increment(ref _coreInvocationCount);
        cancellationToken.ThrowIfCancellationRequested();

        int n = cloud.Count;
        if (n == 0)
        {
            return new List<int[]>(capacity: 0);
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

        return EuclideanClusterExtractionCore.Extract(
            buffer,
            clusterTolerance,
            minClusterSize,
            maxClusterSize,
            cancellationToken);
    }

    /// <summary>
    /// Convenience: materialize each cluster as a new point cloud.
    /// </summary>
    public List<PointCloud> ExtractPointClouds(
        PointCloud input,
        float clusterTolerance = 0.02f,
        int minClusterSize = 100,
        int maxClusterSize = 1_000_000)
    {
        var clusters = Extract(input, clusterTolerance, minClusterSize, maxClusterSize);
        return MaterializePointClouds(input, clusters, CancellationToken.None);
    }

    public List<PointCloud> MaterializePointClouds(
        PointCloud input,
        IReadOnlyList<int[]> clusters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ObjectDisposedException.ThrowIf(input.IsDisposed, input);
        ArgumentNullException.ThrowIfNull(clusters);

        var clouds = new List<PointCloud>(clusters.Count);

        bool hasColors = input.Colors != null;
        bool hasNormals = input.Normals != null;

        var srcP = input.Points.GetGenericIndexer<float>();
        var srcC = input.Colors?.GetGenericIndexer<byte>();
        var srcN = input.Normals?.GetGenericIndexer<float>();

        try
        {
            for (int ci = 0; ci < clusters.Count; ci++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var indices = clusters[ci] ?? throw new ArgumentException($"Cluster {ci} indices cannot be null.", nameof(clusters));
                Mat? outPoints = null;
                Mat? outColors = null;
                Mat? outNormals = null;
                bool added = false;
                try
                {
                    outPoints = _pool.Rent(width: 3, height: indices.Length, type: MatType.CV_32FC1);
                    outColors = hasColors ? _pool.Rent(width: 3, height: indices.Length, type: MatType.CV_8UC1) : null;
                    outNormals = hasNormals ? _pool.Rent(width: 3, height: indices.Length, type: MatType.CV_32FC1) : null;

                    var dstP = outPoints.GetGenericIndexer<float>();
                    var dstC = outColors?.GetGenericIndexer<byte>();
                    var dstN = outNormals?.GetGenericIndexer<float>();

                    for (int r = 0; r < indices.Length; r++)
                    {
                        if ((r & 255) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        int i = indices[r];
                        if ((uint)i >= (uint)input.Count)
                        {
                            throw new ArgumentOutOfRangeException(nameof(clusters), $"Cluster {ci} contains out-of-range point index {i}.");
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

                    clouds.Add(new PointCloud(outPoints, outColors, outNormals, isOrganized: false, pool: _pool));
                    added = true;
                }
                finally
                {
                    if (!added)
                    {
                        if (outPoints != null) _pool.Return(outPoints);
                        if (outColors != null) _pool.Return(outColors);
                        if (outNormals != null) _pool.Return(outNormals);
                    }
                }
            }

            return clouds;
        }
        catch
        {
            foreach (var cloud in clouds)
            {
                cloud.Dispose();
            }

            throw;
        }
    }
}
