using System.Runtime.InteropServices;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.PointCloud.Features;

internal sealed class SpatialHashGridIndex
{
    public float CellSize { get; }
    public float InvCellSize { get; }
    public double InvCellSizeDouble { get; }
    public Dictionary<SpatialCellKey, List<int>> Cells { get; }

    public SpatialHashGridIndex(float cellSize, Dictionary<SpatialCellKey, List<int>> cells)
    {
        CellSize = cellSize;
        InvCellSize = 1f / cellSize;
        InvCellSizeDouble = 1.0 / (double)cellSize;
        Cells = cells;
    }
}

internal static class SpatialHashGrid
{
    public static bool TryQuantizeCell(
        float x,
        float y,
        float z,
        double invCellSize,
        out SpatialCellKey key)
    {
        if (!PPFEstimationCore.TryToCellCoord(x, invCellSize, out var cx) ||
            !PPFEstimationCore.TryToCellCoord(y, invCellSize, out var cy) ||
            !PPFEstimationCore.TryToCellCoord(z, invCellSize, out var cz))
        {
            key = default;
            return false;
        }

        key = new SpatialCellKey(cx, cy, cz);
        return true;
    }

    public static SpatialHashGridIndex Build(MatIndexer<float> points, int n, float cellSize)
    {
        var inv = 1.0 / (double)cellSize;
        var cells = new Dictionary<SpatialCellKey, List<int>>(capacity: Math.Min(n, 1_000_000));

        for (int i = 0; i < n; i++)
        {
            var x = points[i, 0];
            var y = points[i, 1];
            var z = points[i, 2];

            if (!TryQuantizeCell(x, y, z, inv, out var key))
            {
                continue;
            }

            ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(cells, key, out var exists);
            if (!exists || list == null)
            {
                list = new List<int>(capacity: 8);
            }

            list.Add(i);
        }

        return new SpatialHashGridIndex(cellSize, cells);
    }

    public static void CollectRadiusNeighbors(
        MatIndexer<float> points,
        int index,
        SpatialHashGridIndex grid,
        float radius,
        double radiusSquared,
        List<int> output)
    {
        var x = points[index, 0];
        var y = points[index, 1];
        var z = points[index, 2];

        if (!TryQuantizeCell(x, y, z, grid.InvCellSizeDouble, out var centerKey))
        {
            return;
        }

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    var key = new SpatialCellKey(centerKey.X + dx, centerKey.Y + dy, centerKey.Z + dz);
                    if (!grid.Cells.TryGetValue(key, out var candidates))
                    {
                        continue;
                    }

                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var j = candidates[c];
                        if (j == index)
                        {
                            continue;
                        }

                        var ddx = (double)points[j, 0] - x;
                        var ddy = (double)points[j, 1] - y;
                        var ddz = (double)points[j, 2] - z;
                        var d2 = (ddx * ddx) + (ddy * ddy) + (ddz * ddz);
                        if (d2 <= radiusSquared)
                        {
                            output.Add(j);
                        }
                    }
                }
            }
        }
    }
}

internal readonly record struct SpatialCellKey(int X, int Y, int Z)
{
    public override int GetHashCode()
    {
        unchecked
        {
            int h = 17;
            h = (h * 31) + X;
            h = (h * 31) + Y;
            h = (h * 31) + Z;
            return h;
        }
    }
}
