using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.ImageProcessing;

public class SubpixelEdgePoint
{
    public double X { get; set; }

    public double Y { get; set; }

    public double NormalX { get; set; }

    public double NormalY { get; set; }

    public double Strength { get; set; }

    public override string ToString() =>
        $"({X:F4}, {Y:F4}) N=({NormalX:F4}, {NormalY:F4}) S={Strength:F4}";
}

public sealed class StegerDetectionDiagnostics
{
    public static StegerDetectionDiagnostics Empty { get; } = new();

    public int ImageWidth { get; set; }

    public int ImageHeight { get; set; }

    public int KernelRadius { get; set; }

    public int CandidateEdgePixels { get; set; }

    public int AcceptedEdgePoints { get; set; }

    public int DerivativePlaneCount { get; set; }

    public long DerivativeRegionPixels { get; set; }

    public long ApproxDerivativeBufferBytes { get; set; }

    public bool UsedFullImageDerivatives { get; set; }

    public bool ShouldConsiderRoiCropping { get; set; }

    public double CandidateEdgeDensity =>
        ImageWidth <= 0 || ImageHeight <= 0
            ? 0.0
            : CandidateEdgePixels / (double)(ImageWidth * ImageHeight);

    public double ApproxDerivativeBufferMegabytes => ApproxDerivativeBufferBytes / (1024.0 * 1024.0);
}

public class StegerSubpixelEdgeDetector : IDisposable
{
    private const double NumericalEpsilon = 1e-10;
    private const int DerivativePlaneCount = 5;
    private const long RoiCroppingHintBytesThreshold = 128L * 1024 * 1024;
    private const double RoiCroppingHintDensityThreshold = 0.02;

    public double EdgeThreshold { get; set; } = 10.0;

    public double MaxOffset { get; set; } = 0.5;

    public double Sigma { get; set; } = 1.0;

    public string ProfileMode { get; set; } = "Auto";

    public StegerDetectionDiagnostics LastDiagnostics { get; private set; } = StegerDetectionDiagnostics.Empty;

    public List<SubpixelEdgePoint> DetectRidges(Mat image, double curvatureThreshold = 0.0, bool brightLine = true)
    {
        var edgePoints = new List<SubpixelEdgePoint>();
        LastDiagnostics = StegerDetectionDiagnostics.Empty;

        using var gray = ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper.EnsureSingleChannelGray(image);

        var width = gray.Cols;
        var height = gray.Rows;
        var margin = GetKernelRadius();
        if (width <= margin * 2 || height <= margin * 2)
        {
            return edgePoints;
        }

        Cv2.MinMaxLoc(gray, out double minVal, out double maxVal);
        if (Math.Abs(maxVal - minVal) < NumericalEpsilon)
        {
            LastDiagnostics = CreateDiagnostics(width, height, margin, 0, 0, usedFullImageDerivatives: false);
            return edgePoints;
        }

        using var dx = new Mat();
        using var dy = new Mat();
        using var dxx = new Mat();
        using var dyy = new Mat();
        using var dxy = new Mat();
        ComputeDerivatives(gray, dx, dy, dxx, dyy, dxy);

        var minCurvature = curvatureThreshold > 0.0 ? curvatureThreshold : Math.Max(0.5, EdgeThreshold * 0.25);
        var candidatePixels = 0;

        unsafe
        {
            var dxPtr = (double*)dx.DataPointer;
            var dyPtr = (double*)dy.DataPointer;
            var dxxPtr = (double*)dxx.DataPointer;
            var dyyPtr = (double*)dyy.DataPointer;
            var dxyPtr = (double*)dxy.DataPointer;
            var derivStep = (int)dx.Step() / sizeof(double);

            for (var y = margin; y < height - margin; y++)
            {
                for (var x = margin; x < width - margin; x++)
                {
                    var idx = (y * derivStep) + x;
                    var gxx = dxxPtr[idx];
                    var gyy = dyyPtr[idx];
                    var gxy = dxyPtr[idx];

                    var trace = gxx + gyy;
                    var det = (gxx * gyy) - (gxy * gxy);
                    var disc = Math.Max(0.0, (trace * trace) - (4.0 * det));
                    var sqrtDisc = Math.Sqrt(disc);
                    var l1 = 0.5 * (trace + sqrtDisc);
                    var l2 = 0.5 * (trace - sqrtDisc);
                    var lambda = Math.Abs(l1) >= Math.Abs(l2) ? l1 : l2;

                    if (brightLine ? lambda > -minCurvature : lambda < minCurvature)
                    {
                        continue;
                    }

                    candidatePixels++;
                    if (!TryComputeNormal(gxx, gyy, gxy, lambda, out var nx, out var ny))
                    {
                        continue;
                    }

                    var t = -((dxPtr[idx] * nx) + (dyPtr[idx] * ny)) / lambda;
                    if (!double.IsFinite(t) || Math.Abs(t) > MaxOffset)
                    {
                        continue;
                    }

                    edgePoints.Add(new SubpixelEdgePoint
                    {
                        X = x + (t * nx),
                        Y = y + (t * ny),
                        NormalX = nx,
                        NormalY = ny,
                        Strength = Math.Abs(lambda)
                    });
                }
            }
        }

        LastDiagnostics = CreateDiagnostics(width, height, margin, candidatePixels, edgePoints.Count, usedFullImageDerivatives: true);
        return edgePoints;
    }

    public List<SubpixelEdgePoint> DetectEdges(Mat image, double cannyLow = 50, double cannyHigh = 150)
    {
        if (string.Equals(ProfileMode, "Ridge", StringComparison.OrdinalIgnoreCase))
        {
            return DetectRidges(image);
        }

        var allowStepFallback = string.Equals(ProfileMode, "Auto", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(ProfileMode, "StepEdge", StringComparison.OrdinalIgnoreCase);
        var edgePoints = new List<SubpixelEdgePoint>();
        LastDiagnostics = StegerDetectionDiagnostics.Empty;

        using var gray = ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper.EnsureSingleChannelGray(image);

        using var cannySource = new Mat();
        PrepareCannySource(gray, cannySource);

        using var edges = new Mat();
        Cv2.Canny(cannySource, edges, cannyLow, cannyHigh);

        var width = edges.Cols;
        var height = edges.Rows;
        var margin = GetKernelRadius();
        var candidateEdgePixels = Cv2.CountNonZero(edges);
        if (candidateEdgePixels == 0)
        {
            LastDiagnostics = CreateDiagnostics(
                width,
                height,
                margin,
                candidateEdgePixels,
                acceptedEdgePoints: 0,
                usedFullImageDerivatives: false);
            return edgePoints;
        }

        using var dx = new Mat();
        using var dy = new Mat();
        using var dxx = new Mat();
        using var dyy = new Mat();
        using var dxy = new Mat();
        ComputeDerivatives(gray, dx, dy, dxx, dyy, dxy);

        unsafe
        {
            var edgePtr = (byte*)edges.DataPointer;
            var dxPtr = (double*)dx.DataPointer;
            var dyPtr = (double*)dy.DataPointer;
            var dxxPtr = (double*)dxx.DataPointer;
            var dyyPtr = (double*)dyy.DataPointer;
            var dxyPtr = (double*)dxy.DataPointer;

            var edgeStep = (int)edges.Step();
            var derivStep = (int)dx.Step() / sizeof(double);

            for (var y = margin; y < height - margin; y++)
            {
                for (var x = margin; x < width - margin; x++)
                {
                    if (edgePtr[(y * edgeStep) + x] == 0)
                    {
                        continue;
                    }

                    var idx = (y * derivStep) + x;
                    SubpixelEdgePoint? point = null;
                    if (allowStepFallback && x > 0 && x < width - 1 && y > 0 && y < height - 1)
                    {
                        point = TryComputeDirectionalStepSubpixel(x, y, width, height, dxPtr, dyPtr, derivStep);
                    }

                    point ??= ComputeSubpixelPoint(
                        x,
                        y,
                        dxPtr[idx],
                        dyPtr[idx],
                        dxxPtr[idx],
                        dyyPtr[idx],
                        dxyPtr[idx]);

                    if (point != null)
                    {
                        edgePoints.Add(point);
                    }
                }
            }
        }

        LastDiagnostics = CreateDiagnostics(
            width,
            height,
            margin,
            candidateEdgePixels,
            edgePoints.Count,
            usedFullImageDerivatives: true);

        return edgePoints;
    }

    private unsafe SubpixelEdgePoint? TryComputeDirectionalStepSubpixel(
        int x,
        int y,
        int width,
        int height,
        double* dxPtr,
        double* dyPtr,
        int derivStep)
    {
        var idx = (y * derivStep) + x;
        var gx = dxPtr[idx];
        var gy = dyPtr[idx];
        var mag0 = Math.Sqrt((gx * gx) + (gy * gy));
        if (!double.IsFinite(mag0) || mag0 < EdgeThreshold || mag0 < NumericalEpsilon)
        {
            return null;
        }

        var nx = gx / mag0;
        var ny = gy / mag0;
        var magMinus = SampleGradientMagnitudeBilinear(dxPtr, dyPtr, derivStep, width, height, x - nx, y - ny);
        var magPlus = SampleGradientMagnitudeBilinear(dxPtr, dyPtr, derivStep, width, height, x + nx, y + ny);

        if (mag0 < magMinus || mag0 < magPlus)
        {
            return null;
        }

        var denom = magMinus - (2.0 * mag0) + magPlus;
        var t = Math.Abs(denom) > NumericalEpsilon ? 0.5 * (magMinus - magPlus) / denom : 0.0;
        if (!double.IsFinite(t) || Math.Abs(t) > MaxOffset)
        {
            return null;
        }

        return new SubpixelEdgePoint
        {
            X = x + (t * nx),
            Y = y + (t * ny),
            NormalX = nx,
            NormalY = ny,
            Strength = mag0
        };
    }

    private static unsafe double SampleGradientMagnitudeBilinear(
        double* dxPtr,
        double* dyPtr,
        int derivStep,
        int width,
        int height,
        double sx,
        double sy)
    {
        var clampedX = Math.Clamp(sx, 0.0, width - 1.0);
        var clampedY = Math.Clamp(sy, 0.0, height - 1.0);
        var x0 = (int)Math.Floor(clampedX);
        var y0 = (int)Math.Floor(clampedY);
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = clampedX - x0;
        var fy = clampedY - y0;

        static double MagAt(double* dxP, double* dyP, int i)
        {
            var vx = dxP[i];
            var vy = dyP[i];
            return Math.Sqrt((vx * vx) + (vy * vy));
        }

        var row0 = y0 * derivStep;
        var row1 = y1 * derivStep;
        var m00 = MagAt(dxPtr, dyPtr, row0 + x0);
        var m10 = MagAt(dxPtr, dyPtr, row0 + x1);
        var m01 = MagAt(dxPtr, dyPtr, row1 + x0);
        var m11 = MagAt(dxPtr, dyPtr, row1 + x1);

        var top = m00 + (fx * (m10 - m00));
        var bottom = m01 + (fx * (m11 - m01));
        return top + (fy * (bottom - top));
    }

    private void PrepareCannySource(Mat gray, Mat cannySource)
    {
        var kernelSize = Math.Max(3, ((int)Math.Ceiling(EffectiveSigma * 6.0)) | 1);
        Cv2.GaussianBlur(gray, cannySource, new Size(kernelSize, kernelSize), EffectiveSigma, EffectiveSigma);
    }

    private void ComputeDerivatives(Mat gray, Mat dx, Mat dy, Mat dxx, Mat dyy, Mat dxy)
    {
        using var gray64F = new Mat();
        gray.ConvertTo(gray64F, MatType.CV_64F);

        using var smoothingKernel = Mat.FromArray(CreateGaussianKernel());
        using var firstDerivativeKernel = Mat.FromArray(CreateFirstDerivativeKernel());
        using var secondDerivativeKernel = Mat.FromArray(CreateSecondDerivativeKernel());

        Cv2.SepFilter2D(gray64F, dx, MatType.CV_64F, firstDerivativeKernel, smoothingKernel);
        Cv2.SepFilter2D(gray64F, dy, MatType.CV_64F, smoothingKernel, firstDerivativeKernel);
        Cv2.SepFilter2D(gray64F, dxx, MatType.CV_64F, secondDerivativeKernel, smoothingKernel);
        Cv2.SepFilter2D(gray64F, dyy, MatType.CV_64F, smoothingKernel, secondDerivativeKernel);
        Cv2.SepFilter2D(gray64F, dxy, MatType.CV_64F, firstDerivativeKernel, firstDerivativeKernel);
    }

    private SubpixelEdgePoint? ComputeSubpixelPoint(
        int x,
        int y,
        double gx,
        double gy,
        double gxx,
        double gyy,
        double gxy)
    {
        var trace = gxx + gyy;
        var discriminant = ((gxx - gyy) * (gxx - gyy)) + (4.0 * gxy * gxy);
        if (discriminant < 0)
        {
            return null;
        }

        var sqrtDiscriminant = Math.Sqrt(discriminant);
        var lambda1 = (trace + sqrtDiscriminant) / 2.0;
        var lambda2 = (trace - sqrtDiscriminant) / 2.0;
        var lambda = Math.Abs(lambda1) >= Math.Abs(lambda2) ? lambda1 : lambda2;
        if (Math.Abs(lambda) < NumericalEpsilon)
        {
            return null;
        }

        if (!TryComputeNormal(gxx, gyy, gxy, lambda, out var nx, out var ny))
        {
            return null;
        }

        var projectedGradient = (gx * nx) + (gy * ny);
        if (projectedGradient < 0)
        {
            nx = -nx;
            ny = -ny;
            projectedGradient = -projectedGradient;
        }

        var t = -projectedGradient / lambda;
        if (Math.Abs(t) > MaxOffset)
        {
            return null;
        }

        if (projectedGradient < EdgeThreshold)
        {
            return null;
        }

        return new SubpixelEdgePoint
        {
            X = x + (t * nx),
            Y = y + (t * ny),
            NormalX = nx,
            NormalY = ny,
            Strength = projectedGradient
        };
    }

    private static bool TryComputeNormal(
        double gxx,
        double gyy,
        double gxy,
        double lambda,
        out double nx,
        out double ny)
    {
        if (Math.Abs(gxy) > NumericalEpsilon)
        {
            nx = lambda - gyy;
            ny = gxy;

            if ((Math.Abs(nx) + Math.Abs(ny)) < NumericalEpsilon)
            {
                nx = gxy;
                ny = lambda - gxx;
            }
        }
        else if (Math.Abs(lambda - gxx) <= Math.Abs(lambda - gyy))
        {
            nx = 1.0;
            ny = 0.0;
        }
        else
        {
            nx = 0.0;
            ny = 1.0;
        }

        var norm = Math.Sqrt((nx * nx) + (ny * ny));
        if (norm < NumericalEpsilon)
        {
            return false;
        }

        nx /= norm;
        ny /= norm;
        return true;
    }

    private double[] CreateGaussianKernel()
    {
        var radius = GetKernelRadius();
        var sigma = EffectiveSigma;
        var sigma2 = sigma * sigma;
        var kernel = new double[(radius * 2) + 1];
        double sum = 0;

        for (var i = -radius; i <= radius; i++)
        {
            var value = Math.Exp(-(i * i) / (2.0 * sigma2));
            kernel[i + radius] = value;
            sum += value;
        }

        for (var i = 0; i < kernel.Length; i++)
        {
            kernel[i] /= sum;
        }

        return kernel;
    }

    private double[] CreateFirstDerivativeKernel()
    {
        var radius = GetKernelRadius();
        var sigma = EffectiveSigma;
        var sigma2 = sigma * sigma;
        var gaussian = CreateGaussianKernel();
        var kernel = new double[gaussian.Length];
        double firstMoment = 0.0;

        for (var i = -radius; i <= radius; i++)
        {
            // Cv2.SepFilter2D 执行互相关 sum_i K[i+r]*I(x+i)，故一阶高斯导数相关核符号为 +(i / sigma^2) * G(i)
            var value = (i / sigma2) * gaussian[i + radius];
            kernel[i + radius] = value;
            firstMoment += i * value;
        }

        if (Math.Abs(firstMoment) > 1e-12)
        {
            for (var i = 0; i < kernel.Length; i++)
            {
                kernel[i] /= firstMoment;
            }
        }
        else if (kernel.Length >= 3)
        {
            kernel[radius - 1] = -0.5;
            kernel[radius] = 0.0;
            kernel[radius + 1] = 0.5;
        }

        return kernel;
    }

    private double[] CreateSecondDerivativeKernel()
    {
        var radius = GetKernelRadius();
        var sigma = EffectiveSigma;
        var sigma2 = sigma * sigma;
        var sigma4 = sigma2 * sigma2;
        var gaussian = CreateGaussianKernel();
        var kernel = new double[gaussian.Length];

        for (var i = -radius; i <= radius; i++)
        {
            var ii = i * i;
            kernel[i + radius] = ((ii - sigma2) / sigma4) * gaussian[i + radius];
        }

        var mean = kernel.Average();
        double secondMoment = 0.0;
        for (var i = 0; i < kernel.Length; i++)
        {
            kernel[i] -= mean;
            var d = i - radius;
            secondMoment += 0.5 * d * d * kernel[i];
        }

        if (Math.Abs(secondMoment) > 1e-12)
        {
            for (var i = 0; i < kernel.Length; i++)
            {
                kernel[i] /= secondMoment;
            }
        }
        else if (kernel.Length >= 3)
        {
            kernel[radius - 1] = 1.0;
            kernel[radius] = -2.0;
            kernel[radius + 1] = 1.0;
        }

        return kernel;
    }

    private int GetKernelRadius() => Math.Max(1, (int)Math.Ceiling(EffectiveSigma * 3.0));

    private double EffectiveSigma => Math.Max(0.1, Sigma);

    private static StegerDetectionDiagnostics CreateDiagnostics(
        int width,
        int height,
        int kernelRadius,
        int candidateEdgePixels,
        int acceptedEdgePoints,
        bool usedFullImageDerivatives)
    {
        var derivativeRegionPixels = usedFullImageDerivatives ? (long)width * height : 0L;
        var approxDerivativeBufferBytes = derivativeRegionPixels * DerivativePlaneCount * sizeof(double);
        var candidateEdgeDensity = width <= 0 || height <= 0
            ? 0.0
            : candidateEdgePixels / (double)(width * height);

        return new StegerDetectionDiagnostics
        {
            ImageWidth = width,
            ImageHeight = height,
            KernelRadius = kernelRadius,
            CandidateEdgePixels = candidateEdgePixels,
            AcceptedEdgePoints = acceptedEdgePoints,
            DerivativePlaneCount = usedFullImageDerivatives ? DerivativePlaneCount : 0,
            DerivativeRegionPixels = derivativeRegionPixels,
            ApproxDerivativeBufferBytes = approxDerivativeBufferBytes,
            UsedFullImageDerivatives = usedFullImageDerivatives,
            ShouldConsiderRoiCropping = usedFullImageDerivatives &&
                approxDerivativeBufferBytes >= RoiCroppingHintBytesThreshold &&
                candidateEdgeDensity <= RoiCroppingHintDensityThreshold
        };
    }

    public (double cx, double cy, double radius, double rmse) FitCircle(List<SubpixelEdgePoint> points)
    {
        if (points.Count < 3)
        {
            throw new ArgumentException("At least 3 points are required to fit a circle.", nameof(points));
        }

        double sumX = 0;
        double sumY = 0;
        double sumX2 = 0;
        double sumY2 = 0;
        double sumXY = 0;
        double sumX3 = 0;
        double sumY3 = 0;
        double sumXY2 = 0;
        double sumX2Y = 0;

        foreach (var p in points)
        {
            var x = p.X;
            var y = p.Y;
            var x2 = x * x;
            var y2 = y * y;

            sumX += x;
            sumY += y;
            sumX2 += x2;
            sumY2 += y2;
            sumXY += x * y;
            sumX3 += x2 * x;
            sumY3 += y2 * y;
            sumXY2 += x * y2;
            sumX2Y += x2 * y;
        }

        var n = points.Count;
        var a1 = 2 * sumX;
        var b1 = 2 * sumY;
        var c1 = n;
        var d1 = -(sumX2 + sumY2);

        var a2 = 2 * sumX2;
        var b2 = 2 * sumXY;
        var c2 = sumX;
        var d2 = -(sumX3 + sumXY2);

        var a3 = 2 * sumXY;
        var b3 = 2 * sumY2;
        var c3 = sumY;
        var d3 = -(sumX2Y + sumY3);

        var det = (a1 * ((b2 * c3) - (b3 * c2))) - (b1 * ((a2 * c3) - (a3 * c2))) + (c1 * ((a2 * b3) - (a3 * b2)));
        if (Math.Abs(det) < NumericalEpsilon)
        {
            return (0, 0, 0, double.MaxValue);
        }

        var detA = (d1 * ((b2 * c3) - (b3 * c2))) - (b1 * ((d2 * c3) - (d3 * c2))) + (c1 * ((d2 * b3) - (d3 * b2)));
        var detB = (a1 * ((d2 * c3) - (d3 * c2))) - (d1 * ((a2 * c3) - (a3 * c2))) + (c1 * ((a2 * d3) - (a3 * d2)));
        var detC = (a1 * ((b2 * d3) - (b3 * d2))) - (b1 * ((a2 * d3) - (a3 * d2))) + (d1 * ((a2 * b3) - (a3 * b2)));

        var cx = -detA / det;
        var cy = -detB / det;
        var c = detC / det;
        var radius = Math.Sqrt((cx * cx) + (cy * cy) - c);

        double rmse = 0;
        foreach (var p in points)
        {
            var dx = p.X - cx;
            var dy = p.Y - cy;
            var dist = Math.Abs(Math.Sqrt((dx * dx) + (dy * dy)) - radius);
            rmse += dist * dist;
        }

        rmse = Math.Sqrt(rmse / n);
        return (cx, cy, radius, rmse);
    }

    public (double a, double b, double c, double rmse) FitLine(List<SubpixelEdgePoint> points)
    {
        if (points.Count < 2)
        {
            throw new ArgumentException("At least 2 points are required to fit a line.", nameof(points));
        }

        double meanX = 0;
        double meanY = 0;
        foreach (var p in points)
        {
            meanX += p.X;
            meanY += p.Y;
        }

        meanX /= points.Count;
        meanY /= points.Count;

        double sxx = 0;
        double syy = 0;
        double sxy = 0;
        foreach (var p in points)
        {
            var dx = p.X - meanX;
            var dy = p.Y - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        var trace = sxx + syy;
        var det = (sxx * syy) - (sxy * sxy);
        var discriminant = (trace * trace) - (4 * det);
        if (discriminant < 0)
        {
            return (0, 0, 0, double.MaxValue);
        }

        var sqrtDiscriminant = Math.Sqrt(discriminant);
        var lambda = (trace - sqrtDiscriminant) / 2.0;

        double nx;
        double ny;
        if (Math.Abs(sxy) > NumericalEpsilon)
        {
            // (C - lambda * I) * n = 0 => (sxx - lambda) * nx + sxy * ny = 0 => n = (lambda - syy, sxy)
            nx = lambda - syy;
            ny = sxy;
        }
        else if (sxx <= syy)
        {
            // 垂直或近垂直点集（X 方差最小），法向量沿 X 轴
            nx = 1;
            ny = 0;
        }
        else
        {
            nx = 0;
            ny = 1;
        }

        var norm = Math.Sqrt((nx * nx) + (ny * ny));
        if (norm > NumericalEpsilon)
        {
            nx /= norm;
            ny /= norm;
        }

        var a = nx;
        var b = ny;
        var c = -((a * meanX) + (b * meanY));

        double rmse = 0;
        foreach (var p in points)
        {
            var dist = Math.Abs((a * p.X) + (b * p.Y) + c);
            rmse += dist * dist;
        }

        rmse = Math.Sqrt(rmse / points.Count);
        return (a, b, c, rmse);
    }

    public void Dispose()
    {
    }
}
