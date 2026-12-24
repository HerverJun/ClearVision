using System.Collections;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Benchmarks;

[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 5)]
public class CaliperToolBenchmark
{
    private CaliperToolOperator _executor = null!;
    private Operator _operator = null!;
    private ImageWrapper? _sceneImage;
    private Rect _searchRegion;

    [GlobalSetup]
    public void Setup()
    {
        _executor = new CaliperToolOperator(NullLogger<CaliperToolOperator>.Instance);
        _operator = VisionHotpathBenchmarkHelper.CreateOperator(
            "CaliperTool",
            OperatorType.CaliperTool,
            ("Direction", "Horizontal", "string"),
            ("Polarity", "Both", "string"),
            ("EdgeThreshold", 10.0, "double"),
            ("ExpectedCount", 1, "int"),
            ("MeasureMode", "edge_pairs", "string"),
            ("PairDirection", "any", "string"),
            ("SubpixelAccuracy", true, "bool"),
            ("SubPixelMode", "gaussian_derivative", "string"),
            ("SigmaPx", 1.2, "double"));

        var scene = new Mat(240, 640, MatType.CV_8UC1, Scalar.All(35));
        Cv2.Rectangle(scene, new Rect(210, 30, 120, 180), Scalar.All(220), -1);
        Cv2.GaussianBlur(scene, scene, new Size(3, 3), 0.6);

        _sceneImage = new ImageWrapper(scene);
        _searchRegion = new Rect(80, 60, 480, 120);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _sceneImage?.Dispose();
        _sceneImage = null;
    }

    [Benchmark]
    public double MeasureHorizontalEdgePair()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = _sceneImage!.AddRef(),
            ["SearchRegion"] = _searchRegion
        };

        var result = _executor.ExecuteAsync(_operator, inputs).GetAwaiter().GetResult();
        try
        {
            if (!result.IsSuccess || result.OutputData is null)
            {
                throw new InvalidOperationException($"CaliperTool benchmark failed: {result.ErrorMessage}");
            }

            return Convert.ToDouble(result.OutputData["Width"], CultureInfo.InvariantCulture);
        }
        finally
        {
            VisionHotpathBenchmarkHelper.DisposeOutput(result.OutputData);
        }
    }
}

[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 5)]
public class ShapeMatchingBenchmark
{
    private ShapeMatchingOperator _executor = null!;
    private Operator _grayTemplateOperator = null!;
    private Operator _sparseGradientOperator = null!;
    private ImageWrapper? _templateImage;
    private ImageWrapper? _sceneImage;

    [GlobalSetup]
    public void Setup()
    {
        _executor = new ShapeMatchingOperator(NullLogger<ShapeMatchingOperator>.Instance);
        _grayTemplateOperator = VisionHotpathBenchmarkHelper.CreateOperator(
            "ShapeMatchingGrayTemplate",
            OperatorType.ShapeMatching,
            ("MatchMode", "GrayTemplate", "enum"),
            ("MinScore", 0.45, "double"),
            ("MaxMatches", 1, "int"),
            ("AngleStart", -45.0, "double"),
            ("AngleExtent", 90.0, "double"),
            ("AngleStep", 1.0, "double"),
            ("ScaleMin", 0.9, "double"),
            ("ScaleMax", 1.3, "double"),
            ("ScaleStep", 0.1, "double"),
            ("NumLevels", 3, "int"));

        _sparseGradientOperator = VisionHotpathBenchmarkHelper.CreateOperator(
            "ShapeMatchingSparseGradient",
            OperatorType.ShapeMatching,
            ("MatchMode", "SparseGradient", "enum"),
            ("MinScore", 0.45, "double"),
            ("MaxMatches", 1, "int"),
            ("AngleStart", -45.0, "double"),
            ("AngleExtent", 90.0, "double"),
            ("AngleStep", 1.0, "double"),
            ("ScaleMin", 0.9, "double"),
            ("ScaleMax", 1.3, "double"),
            ("ScaleStep", 0.1, "double"),
            ("NumLevels", 3, "int"),
            ("IgnorePolarity", false, "bool"),
            ("MaxModelPoints", 260, "int"));

        var templateMat = new Mat(48, 48, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(templateMat, new Rect(2, 2, 44, 44), Scalar.White, -1);
        Cv2.Line(templateMat, new Point(4, 24), new Point(44, 24), Scalar.Black, 2);
        Cv2.Line(templateMat, new Point(24, 4), new Point(24, 44), Scalar.Black, 2);
        Cv2.Circle(templateMat, new Point(15, 15), 5, Scalar.Black, -1);

        using var scaled = new Mat();
        Cv2.Resize(templateMat, scaled, new Size(0, 0), 1.15, 1.15, InterpolationFlags.Linear);
        using var rotatedScaled = RotateExpanded(scaled, 25.0);

        var sceneMat = new Mat(260, 260, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(sceneMat, new Rect(70, 75, rotatedScaled.Width, rotatedScaled.Height)))
        {
            rotatedScaled.CopyTo(roi);
        }

        _templateImage = new ImageWrapper(templateMat);
        _sceneImage = new ImageWrapper(sceneMat);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _sceneImage?.Dispose();
        _sceneImage = null;
        _templateImage?.Dispose();
        _templateImage = null;
        _executor?.Dispose();
    }

    [Benchmark(Baseline = true)]
    public double MatchRotatedScaled_GrayTemplate() => ExecuteMatch(_grayTemplateOperator);

    [Benchmark]
    public double MatchRotatedScaled_SparseGradient() => ExecuteMatch(_sparseGradientOperator);

    private double ExecuteMatch(Operator op)
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = _sceneImage!.AddRef(),
            ["Template"] = _templateImage!.AddRef()
        };

        var result = _executor.ExecuteAsync(op, inputs).GetAwaiter().GetResult();
        try
        {
            if (!result.IsSuccess || result.OutputData is null)
            {
                throw new InvalidOperationException($"ShapeMatching benchmark failed: {result.ErrorMessage}");
            }

            return Convert.ToDouble(result.OutputData["Score"], CultureInfo.InvariantCulture);
        }
        finally
        {
            VisionHotpathBenchmarkHelper.DisposeOutput(result.OutputData);
        }
    }

    private static Mat RotateExpanded(Mat src, double angle)
    {
        var center = new Point2f(src.Width / 2f, src.Height / 2f);
        using var rotMatrix = Cv2.GetRotationMatrix2D(center, angle, 1.0);
        var cos = Math.Abs(rotMatrix.Get<double>(0, 0));
        var sin = Math.Abs(rotMatrix.Get<double>(0, 1));
        var boundWidth = Math.Max(1, (int)Math.Ceiling((src.Height * sin) + (src.Width * cos)));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((src.Height * cos) + (src.Width * sin)));
        rotMatrix.Set(0, 2, rotMatrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        rotMatrix.Set(1, 2, rotMatrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        var rotated = new Mat();
        Cv2.WarpAffine(
            src,
            rotated,
            rotMatrix,
            new Size(boundWidth, boundHeight),
            InterpolationFlags.Linear,
            BorderTypes.Constant,
            Scalar.Black);
        return rotated;
    }
}

[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 5)]
public class EuclideanClusterBenchmark
{
    private EuclideanClusterExtractionOperator _executor = null!;
    private Operator _indicesOnlyOperator = null!;
    private Operator _materializedOperator = null!;
    private PointCloudModel? _pointCloud;

    [GlobalSetup]
    public void Setup()
    {
        _executor = new EuclideanClusterExtractionOperator(NullLogger<EuclideanClusterExtractionOperator>.Instance);
        _indicesOnlyOperator = VisionHotpathBenchmarkHelper.CreateOperator(
            "EuclideanClusterIndicesOnly",
            OperatorType.EuclideanClusterExtraction,
            ("ClusterTolerance", 0.007, "double"),
            ("MinClusterSize", 100, "int"),
            ("MaxClusterSize", 10_000, "int"),
            ("MaterializePointClouds", false, "bool"));

        _materializedOperator = VisionHotpathBenchmarkHelper.CreateOperator(
            "EuclideanClusterMaterialized",
            OperatorType.EuclideanClusterExtraction,
            ("ClusterTolerance", 0.007, "double"),
            ("MinClusterSize", 100, "int"),
            ("MaxClusterSize", 10_000, "int"),
            ("MaterializePointClouds", true, "bool"));

        _pointCloud = CreateSyntheticPointCloud();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _pointCloud?.Dispose();
        _pointCloud = null;
    }

    [Benchmark(Baseline = true)]
    public int ExtractClusters_IndicesOnly() => ExecuteClustering(_indicesOnlyOperator);

    [Benchmark]
    public int ExtractClusters_MaterializedPointClouds() => ExecuteClustering(_materializedOperator);

    private int ExecuteClustering(Operator op)
    {
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = _pointCloud!
        };

        var result = _executor.ExecuteAsync(op, inputs).GetAwaiter().GetResult();
        try
        {
            if (!result.IsSuccess || result.OutputData is null)
            {
                throw new InvalidOperationException($"EuclideanCluster benchmark failed: {result.ErrorMessage}");
            }

            return Convert.ToInt32(result.OutputData["ClusterCount"], CultureInfo.InvariantCulture);
        }
        finally
        {
            VisionHotpathBenchmarkHelper.DisposeOutput(result.OutputData);
        }
    }

    private static PointCloudModel CreateSyntheticPointCloud()
    {
        const int clusterCount = 3;
        const int pointsPerCluster = 2000;
        const int total = clusterCount * pointsPerCluster;
        var pool = MatPool.Shared;
        Mat? points = pool.Rent(width: 3, height: total, type: MatType.CV_32FC1);
        Mat? colors = null;
        try
        {
            colors = pool.Rent(width: 3, height: total, type: MatType.CV_8UC1);
            var p = points.GetGenericIndexer<float>();
            var c = colors.GetGenericIndexer<byte>();

            for (var cluster = 0; cluster < clusterCount; cluster++)
            {
                var centerX = (cluster - 1) * 0.30f;
                for (var local = 0; local < pointsPerCluster; local++)
                {
                    var row = (cluster * pointsPerCluster) + local;
                    var x = local % 20;
                    var y = (local / 20) % 10;
                    var z = local / 200;
                    p[row, 0] = centerX + ((x - 9.5f) * 0.004f);
                    p[row, 1] = (y - 4.5f) * 0.004f;
                    p[row, 2] = (z - 4.5f) * 0.004f;
                    c[row, 0] = (byte)(50 + (cluster * 70));
                    c[row, 1] = (byte)(120 + cluster);
                    c[row, 2] = (byte)(200 - (cluster * 40));
                }
            }

            var cloud = new PointCloudModel(points, colors, normals: null, isOrganized: false, pool: pool);
            points = null;
            colors = null;
            return cloud;
        }
        finally
        {
            if (colors is not null)
            {
                pool.Return(colors);
            }

            if (points is not null)
            {
                pool.Return(points);
            }
        }
    }
}

internal static class VisionHotpathBenchmarkHelper
{
    public static Operator CreateOperator(
        string name,
        OperatorType type,
        params (string Name, object Value, string DataType)[] parameters)
    {
        var op = new Operator(name, type, 0, 0);
        foreach (var (paramName, value, dataType) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, dataType, value));
        }

        return op;
    }

    public static void DisposeOutput(Dictionary<string, object>? output)
    {
        if (output is null)
        {
            return;
        }

        var disposed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var value in output.Values)
        {
            DisposeValue(value, disposed);
        }
    }

    private static void DisposeValue(object? value, HashSet<object> disposed)
    {
        if (value is null || value is string || !disposed.Add(value))
        {
            return;
        }

        if (value is IDisposable disposable)
        {
            disposable.Dispose();
            return;
        }

        if (value is IEnumerable sequence)
        {
            foreach (var item in sequence)
            {
                DisposeValue(item, disposed);
            }
        }
    }
}
