using System.Numerics;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Filters;

/// <summary>
/// Statistical Outlier Removal (SOR) for point clouds.
/// </summary>
public sealed class StatisticalOutlierRemoval
{
    private readonly MatPool _pool;

    public StatisticalOutlierRemoval(MatPool? pool = null)
    {
        _pool = pool ?? MatPool.Shared;
    }

    public PointCloud Filter(PointCloud input, int meanK = 50, double stddevMul = 1.0, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input == null)
            throw new ArgumentNullException(nameof(input));
        ObjectDisposedException.ThrowIf(input.IsDisposed, input);

        if (meanK <= 0)
            throw new ArgumentOutOfRangeException(nameof(meanK), $"参数 meanK 必须为正整数（当前值：{meanK}）。");
        if (!double.IsFinite(stddevMul) || stddevMul < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stddevMul), $"参数 stddevMul 必须为非负有限数值（当前值：{stddevMul}）。");
        }

        var n = input.Count;
        var hasColors = input.Colors != null;
        var hasNormals = input.Normals != null;

        if (n == 0)
        {
            return CreateEmpty(hasColors, hasNormals);
        }

        var pIdx = input.Points.GetGenericIndexer<float>();
        var points = new Vector3[n];
        for (var i = 0; i < n; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            points[i] = new Vector3(pIdx[i, 0], pIdx[i, 1], pIdx[i, 2]);
        }

        var result = StatisticalOutlierRemovalCore.Filter(points, meanK, stddevMul, cancellationToken);
        var keep = result.KeepIndices;

        if (keep.Length == 0)
        {
            return CreateEmpty(hasColors, hasNormals);
        }

        if (keep.Length == n)
        {
            return CopyAll(input);
        }

        Mat? outPoints = null;
        Mat? outColors = null;
        Mat? outNormals = null;

        try
        {
            outPoints = _pool.Rent(width: 3, height: keep.Length, type: MatType.CV_32FC1);
            outColors = hasColors ? _pool.Rent(width: 3, height: keep.Length, type: MatType.CV_8UC1) : null;
            outNormals = hasNormals ? _pool.Rent(width: 3, height: keep.Length, type: MatType.CV_32FC1) : null;

            var outP = outPoints.GetGenericIndexer<float>();
            var outC = outColors?.GetGenericIndexer<byte>();
            var outN = outNormals?.GetGenericIndexer<float>();

            var cIdx = input.Colors?.GetGenericIndexer<byte>();
            var nIdx = input.Normals?.GetGenericIndexer<float>();

            for (int r = 0; r < keep.Length; r++)
            {
                var src = keep[r];

                outP[r, 0] = pIdx[src, 0];
                outP[r, 1] = pIdx[src, 1];
                outP[r, 2] = pIdx[src, 2];

                if (outC != null && cIdx != null)
                {
                    outC[r, 0] = cIdx[src, 0];
                    outC[r, 1] = cIdx[src, 1];
                    outC[r, 2] = cIdx[src, 2];
                }

                if (outN != null && nIdx != null)
                {
                    outN[r, 0] = nIdx[src, 0];
                    outN[r, 1] = nIdx[src, 1];
                    outN[r, 2] = nIdx[src, 2];
                }
            }

            return new PointCloud(outPoints, outColors, outNormals, isOrganized: false, pool: _pool);
        }
        catch
        {
            ReturnMatToPool(outPoints);
            ReturnMatToPool(outColors);
            ReturnMatToPool(outNormals);
            throw;
        }
    }

    private PointCloud CopyAll(PointCloud input)
    {
        var n = input.Count;
        var hasColors = input.Colors != null;
        var hasNormals = input.Normals != null;

        Mat? points = null;
        Mat? colors = null;
        Mat? normals = null;

        try
        {
            points = _pool.Rent(width: 3, height: n, type: MatType.CV_32FC1);
            input.Points.CopyTo(points);

            if (hasColors && input.Colors != null)
            {
                colors = _pool.Rent(width: 3, height: n, type: MatType.CV_8UC1);
                input.Colors.CopyTo(colors);
            }

            if (hasNormals && input.Normals != null)
            {
                normals = _pool.Rent(width: 3, height: n, type: MatType.CV_32FC1);
                input.Normals.CopyTo(normals);
            }

            return new PointCloud(points, colors, normals, isOrganized: false, pool: _pool);
        }
        catch
        {
            ReturnMatToPool(points);
            ReturnMatToPool(colors);
            ReturnMatToPool(normals);
            throw;
        }
    }

    private PointCloud CreateEmpty(bool hasColors, bool hasNormals)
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

    private void ReturnMatToPool(Mat? mat)
    {
        if (mat is null || mat.IsDisposed)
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
