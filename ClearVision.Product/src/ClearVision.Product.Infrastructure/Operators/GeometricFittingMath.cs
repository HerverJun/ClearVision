// GeometricFittingMath.cs
// 几何拟合公共数学工具（纯托管，零 OpenCV 依赖）：
// 点集有限性过滤、包围盒跨度、MAD_0 共识尺度估计、Huber/Tukey M 估计权重与目标函数、残差统计汇总与 3x3 线性代数。

namespace ClearVision.Product.Infrastructure.Operators;

internal static class GeometricFittingMath
{
    internal const double HuberTuningConstant = 1.345;
    internal const double TukeyTuningConstant = 4.685;
    internal const double MadToGaussianSigma = 1.4826;
    internal const double InlierWeightCutoff = 0.10;
    internal const double SubpixelUncertaintyFloorPx = 0.02;
    internal const double MaxRadiusToSpanRatio = 1e5;
    internal const double MaxEllipseAspectRatio = 1e4;

    internal static GeoPoint2D[] FilterFinitePoints(ReadOnlySpan<GeoPoint2D> rawPoints)
    {
        var list = new List<GeoPoint2D>(rawPoints.Length);
        for (var i = 0; i < rawPoints.Length; i++)
        {
            if (double.IsFinite(rawPoints[i].X) && double.IsFinite(rawPoints[i].Y))
            {
                list.Add(rawPoints[i]);
            }
        }

        return list.ToArray();
    }

    internal static double ComputeBoundingSpan(GeoPoint2D[] points)
    {
        double minX = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity;
        double maxY = double.NegativeInfinity;

        for (var i = 0; i < points.Length; i++)
        {
            if (points[i].X < minX) minX = points[i].X;
            if (points[i].X > maxX) maxX = points[i].X;
            if (points[i].Y < minY) minY = points[i].Y;
            if (points[i].Y > maxY) maxY = points[i].Y;
        }

        var dx = maxX - minX;
        var dy = maxY - minY;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    internal static double EstimateConsensusScale(double[] residuals, double? maxAbsBand, double floor, int minConsensusCount)
    {
        double[] subset;
        if (maxAbsBand.HasValue)
        {
            var band = maxAbsBand.Value;
            var filtered = new List<double>(residuals.Length);
            for (var i = 0; i < residuals.Length; i++)
            {
                if (Math.Abs(residuals[i]) <= band)
                {
                    filtered.Add(residuals[i]);
                }
            }

            if (filtered.Count < minConsensusCount)
            {
                // 保持在 RANSAC 一致集邻域尺度内，绝不回退至会被 >50% 离群点炸毁的全量无界 MAD
                return Math.Max(floor, band / TukeyTuningConstant);
            }

            subset = filtered.ToArray();
        }
        else
        {
            subset = (double[])residuals.Clone();
        }

        if (subset.Length == 0)
        {
            return floor;
        }

        // M 估计权重围绕当前模型零残差 (r = 0) 截断，必须采用关于 0 的绝对残差中位数 MAD_0 = 1.4826 * median(|r_i|)，
        // 避免初值存在平移/倾斜偏置时中心化 MAD 塌缩为 0 而导致全体内点被红降权重误杀
        for (var i = 0; i < subset.Length; i++)
        {
            subset[i] = Math.Abs(subset[i]);
        }

        var mad = ComputeMedianInPlace(subset) * MadToGaussianSigma;
        return maxAbsBand.HasValue
            ? Math.Clamp(mad, floor, Math.Max(floor, maxAbsBand.Value))
            : Math.Max(floor, mad);
    }

    internal static double ComputeMedianCopy(double[] values)
    {
        if (values.Length == 0)
        {
            return 0.0;
        }

        var copy = (double[])values.Clone();
        return ComputeMedianInPlace(copy);
    }

    private static double ComputeMedianInPlace(double[] values)
    {
        Array.Sort(values);
        var mid = values.Length / 2;
        return (values.Length & 1) == 1
            ? values[mid]
            : 0.5 * (values[mid - 1] + values[mid]);
    }

    internal static void UpdateMWeights(double[] residuals, double scale, bool useTukey, double[] weights)
    {
        var safeScale = Math.Max(scale, 1e-9);
        if (useTukey)
        {
            var cutoff = TukeyTuningConstant * safeScale;
            for (var i = 0; i < residuals.Length; i++)
            {
                var u = Math.Abs(residuals[i]) / cutoff;
                if (u >= 1.0)
                {
                    weights[i] = 0.0;
                }
                else
                {
                    var oneMinusU2 = 1.0 - (u * u);
                    weights[i] = oneMinusU2 * oneMinusU2;
                }
            }
        }
        else
        {
            var cutoff = HuberTuningConstant * safeScale;
            for (var i = 0; i < residuals.Length; i++)
            {
                var absR = Math.Abs(residuals[i]);
                weights[i] = absR <= cutoff ? 1.0 : cutoff / absR;
            }
        }
    }

    internal static double EvaluateRobustObjective(double[] residuals, double scale, bool useTukey)
    {
        var safeScale = Math.Max(scale, 1e-9);
        double loss = 0.0;

        if (useTukey)
        {
            var c = TukeyTuningConstant * safeScale;
            var maxRho = (c * c) / 6.0;
            for (var i = 0; i < residuals.Length; i++)
            {
                var u = Math.Abs(residuals[i]) / c;
                if (u >= 1.0)
                {
                    loss += maxRho;
                }
                else
                {
                    var t = 1.0 - (u * u);
                    loss += maxRho * (1.0 - (t * t * t));
                }
            }
        }
        else
        {
            var k = HuberTuningConstant * safeScale;
            for (var i = 0; i < residuals.Length; i++)
            {
                var absR = Math.Abs(residuals[i]);
                loss += absR <= k
                    ? 0.5 * absR * absR
                    : k * (absR - (0.5 * k));
            }
        }

        return loss;
    }

    internal static double ComputeSumOfSquares(double[] residuals)
    {
        double sum = 0.0;
        for (var i = 0; i < residuals.Length; i++)
        {
            sum += residuals[i] * residuals[i];
        }

        return sum;
    }

    internal static int CountPositiveWeights(double[] weights, double minWeight)
    {
        var count = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            if (weights[i] >= minWeight)
            {
                count++;
            }
        }

        return count;
    }

    internal static (int InlierCount, double InlierRatio, double InlierMean, double InlierRmse, double InlierMax, double AllMean, double AllMax, double UncertaintyPx) ComputeResidualSummary(
        double[] residuals,
        double[] weights,
        int dof)
    {
        var inlierCount = 0;
        double inlierSum = 0.0;
        double inlierSqSum = 0.0;
        double inlierMax = 0.0;
        double allSum = 0.0;
        double allMax = 0.0;

        for (var i = 0; i < residuals.Length; i++)
        {
            var absR = Math.Abs(residuals[i]);
            allSum += absR;
            if (absR > allMax)
            {
                allMax = absR;
            }

            if (weights[i] >= InlierWeightCutoff)
            {
                inlierCount++;
                inlierSum += absR;
                inlierSqSum += absR * absR;
                if (absR > inlierMax)
                {
                    inlierMax = absR;
                }
            }
        }

        var allMean = residuals.Length > 0 ? allSum / residuals.Length : double.NaN;
        if (inlierCount == 0)
        {
            return (0, 0.0, double.NaN, double.NaN, double.NaN, allMean, allMax, double.NaN);
        }

        var inlierMean = inlierSum / inlierCount;
        var inlierRmse = Math.Sqrt(inlierSqSum / inlierCount);
        var effDof = Math.Max(1, inlierCount - dof);
        var uncertainty = Math.Max(SubpixelUncertaintyFloorPx, inlierRmse / Math.Sqrt(effDof));
        return (
            inlierCount,
            inlierCount / (double)residuals.Length,
            inlierMean,
            inlierRmse,
            inlierMax,
            allMean,
            allMax,
            uncertainty);
    }

    internal static bool TrySolveLinear3x3(double[,] matrix, double[] rhs, out double[] solution)
    {
        solution = new double[3];
        var a = new double[3, 4];
        for (var r = 0; r < 3; r++)
        {
            a[r, 0] = matrix[r, 0];
            a[r, 1] = matrix[r, 1];
            a[r, 2] = matrix[r, 2];
            a[r, 3] = rhs[r];
        }

        for (var col = 0; col < 3; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(a[col, col]);
            for (var row = col + 1; row < 3; row++)
            {
                var candidateAbs = Math.Abs(a[row, col]);
                if (candidateAbs > maxAbs)
                {
                    maxAbs = candidateAbs;
                    pivotRow = row;
                }
            }

            if (maxAbs <= 1e-13 || !double.IsFinite(maxAbs))
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var k = col; k < 4; k++)
                {
                    (a[col, k], a[pivotRow, k]) = (a[pivotRow, k], a[col, k]);
                }
            }

            var pivot = a[col, col];
            for (var row = col + 1; row < 3; row++)
            {
                var factor = a[row, col] / pivot;
                for (var k = col; k < 4; k++)
                {
                    a[row, k] -= factor * a[col, k];
                }
            }
        }

        for (var row = 2; row >= 0; row--)
        {
            var sum = a[row, 3];
            for (var col = row + 1; col < 3; col++)
            {
                sum -= a[row, col] * solution[col];
            }

            var diag = a[row, row];
            if (Math.Abs(diag) <= 1e-13)
            {
                return false;
            }

            solution[row] = sum / diag;
            if (!double.IsFinite(solution[row]))
            {
                return false;
            }
        }

        return true;
    }

    internal static double Determinant3x3(double[,] m)
    {
        return (m[0, 0] * ((m[1, 1] * m[2, 2]) - (m[1, 2] * m[2, 1])))
               - (m[0, 1] * ((m[1, 0] * m[2, 2]) - (m[1, 2] * m[2, 0])))
               + (m[0, 2] * ((m[1, 0] * m[2, 1]) - (m[1, 1] * m[2, 0])));
    }

    internal static double ComputeFrobeniusNorm3x3(double[,] m)
    {
        double sum = 0.0;
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                sum += m[r, c] * m[r, c];
            }
        }

        return Math.Sqrt(sum);
    }

    internal static double QuadraticForm3x3(double[,] m, double[] v)
    {
        var y0 = (m[0, 0] * v[0]) + (m[0, 1] * v[1]) + (m[0, 2] * v[2]);
        var y1 = (m[1, 0] * v[0]) + (m[1, 1] * v[1]) + (m[1, 2] * v[2]);
        var y2 = (m[2, 0] * v[0]) + (m[2, 1] * v[1]) + (m[2, 2] * v[2]);
        return (v[0] * y0) + (v[1] * y1) + (v[2] * y2);
    }

    internal static double EigenResidualNorm(double[,] b, double[] v)
    {
        var r0 = (b[0, 0] * v[0]) + (b[0, 1] * v[1]) + (b[0, 2] * v[2]);
        var r1 = (b[1, 0] * v[0]) + (b[1, 1] * v[1]) + (b[1, 2] * v[2]);
        var r2 = (b[2, 0] * v[0]) + (b[2, 1] * v[1]) + (b[2, 2] * v[2]);
        return Math.Sqrt((r0 * r0) + (r1 * r1) + (r2 * r2));
    }

    internal static double[] Cross3(double[] a, double[] b) =>
        new[]
        {
            (a[1] * b[2]) - (a[2] * b[1]),
            (a[2] * b[0]) - (a[0] * b[2]),
            (a[0] * b[1]) - (a[1] * b[0])
        };
}
