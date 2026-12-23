using System.Numerics;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Filters;

/// <summary>
/// Voxel grid downsampling for point clouds. Keeps one representative point per voxel (centroid).
/// </summary>
public sealed class VoxelGridFilter
{
    private readonly MatPool _pool;

    public VoxelGridFilter(MatPool? pool = null)
    {
        _pool = pool ?? MatPool.Shared;
    }

    public PointCloud Downsample(PointCloud input, float leafSize)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));
        ObjectDisposedException.ThrowIf(input.IsDisposed, input);

        if (!float.IsFinite(leafSize) || leafSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(leafSize), $"体素边长 leafSize 必须为正有限数值（当前值：{leafSize}）。");
        }

        var hasColor = input.Colors != null;
        var hasNormals = input.Normals != null;
        var count = input.Count;

        if (count == 0)
        {
            return CreateEmpty(hasColor, hasNormals);
        }

        var points = new Vector3[count];
        var pIdx = input.Points.GetGenericIndexer<float>();
        for (int i = 0; i < count; i++)
        {
            points[i] = new Vector3(pIdx[i, 0], pIdx[i, 1], pIdx[i, 2]);
        }

        (byte R, byte G, byte B)[]? colors = null;
        if (hasColor && input.Colors != null)
        {
            colors = new (byte R, byte G, byte B)[count];
            var cIdx = input.Colors.GetGenericIndexer<byte>();
            for (int i = 0; i < count; i++)
            {
                colors[i] = (cIdx[i, 0], cIdx[i, 1], cIdx[i, 2]);
            }
        }

        Vector3[]? normals = null;
        if (hasNormals && input.Normals != null)
        {
            normals = new Vector3[count];
            var nIdx = input.Normals.GetGenericIndexer<float>();
            for (int i = 0; i < count; i++)
            {
                normals[i] = new Vector3(nIdx[i, 0], nIdx[i, 1], nIdx[i, 2]);
            }
        }

        var result = VoxelDownsampleCore.Downsample(
            points,
            leafSize,
            colors is not null ? colors : ReadOnlySpan<(byte R, byte G, byte B)>.Empty,
            normals is not null ? normals : ReadOnlySpan<Vector3>.Empty);

        var outCount = result.Points.Length;
        if (outCount == 0)
        {
            return CreateEmpty(hasColor, hasNormals);
        }

        Mat? outPoints = null;
        Mat? outColors = null;
        Mat? outNormals = null;

        try
        {
            outPoints = _pool.Rent(width: 3, height: outCount, type: MatType.CV_32FC1);
            outColors = result.Colors is not null ? _pool.Rent(width: 3, height: outCount, type: MatType.CV_8UC1) : null;
            outNormals = result.Normals is not null ? _pool.Rent(width: 3, height: outCount, type: MatType.CV_32FC1) : null;

            var outP = outPoints.GetGenericIndexer<float>();
            var outC = outColors?.GetGenericIndexer<byte>();
            var outN = outNormals?.GetGenericIndexer<float>();

            for (int row = 0; row < outCount; row++)
            {
                var p = result.Points[row];
                outP[row, 0] = p.X;
                outP[row, 1] = p.Y;
                outP[row, 2] = p.Z;

                if (outC != null && result.Colors != null)
                {
                    var c = result.Colors[row];
                    outC[row, 0] = c.R;
                    outC[row, 1] = c.G;
                    outC[row, 2] = c.B;
                }

                if (outN != null && result.Normals != null)
                {
                    var n = result.Normals[row];
                    outN[row, 0] = n.X;
                    outN[row, 1] = n.Y;
                    outN[row, 2] = n.Z;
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

    private PointCloud CreateEmpty(bool hasColor, bool hasNormals)
    {
        Mat? emptyPoints = null;
        Mat? emptyColors = null;
        Mat? emptyNormals = null;
        try
        {
            emptyPoints = new Mat(0, 3, MatType.CV_32FC1);
            emptyColors = hasColor ? new Mat(0, 3, MatType.CV_8UC1) : null;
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
