using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Calibration;

public enum NPointCalibrationMode
{
    Affine,
    Perspective
}

public sealed record NPointCalibrationOptions(
    double RansacReprojectionThreshold,
    int RansacMaxIterations,
    double RansacConfidence,
    double MaxAcceptedReprojectionError,
    int MinInlierCount,
    double MinInlierRatio,
    string CalibrationUnit,
    string ProducerOperator,
    DateTime? GeneratedAtUtc = null,
    bool UseRansac = true);

public sealed record NPointCalibrationRequest(
    NPointCalibrationMode Mode,
    IReadOnlyList<NPointCalibrationPointPair> PointPairs,
    NPointCalibrationOptions Options);

public readonly record struct NPointCalibrationPointPair(Position ImagePoint, Position WorldPoint);

public readonly record struct NPointCalibrationErrorStats(
    double InlierMeanError,
    double InlierMaxError,
    double AllSampleMeanError,
    double AllSampleMaxError,
    int InlierCount,
    double InlierRatio,
    double InlierRmsError = 0.0,
    double AllSampleRmsError = 0.0)
{
    public double MeanError => InlierMeanError;

    public double MaxError => InlierMaxError;

    public double RmsError => InlierRmsError;
}

public sealed class NPointCalibrationResult
{
    private NPointCalibrationResult()
    {
    }

    public bool Success { get; private init; }

    public string ErrorMessage { get; private init; } = string.Empty;

    public TransformModelV2 TransformModel { get; private init; } = TransformModelV2.None;

    public double[][] TransformMatrix { get; private init; } = Array.Empty<double[]>();

    public double? PixelSize { get; private init; }

    public double? PixelSizeX { get; private init; }

    public double? PixelSizeY { get; private init; }

    public NPointCalibrationErrorStats ErrorStats { get; private init; }

    public IReadOnlyList<bool> InlierFlags { get; private init; } = Array.Empty<bool>();

    public CalibrationBundleV2 Bundle { get; private init; } = new();

    public static NPointCalibrationResult Fail(string message) => new()
    {
        Success = false,
        ErrorMessage = message
    };

    public static NPointCalibrationResult Ok(
        TransformModelV2 transformModel,
        double[][] transformMatrix,
        double? pixelSize,
        double? pixelSizeX,
        double? pixelSizeY,
        NPointCalibrationErrorStats errorStats,
        IReadOnlyList<bool> inlierFlags,
        CalibrationBundleV2 bundle) => new()
    {
        Success = true,
        TransformModel = transformModel,
        TransformMatrix = transformMatrix,
        PixelSize = pixelSize,
        PixelSizeX = pixelSizeX,
        PixelSizeY = pixelSizeY,
        ErrorStats = errorStats,
        InlierFlags = inlierFlags.ToArray(),
        Bundle = bundle
    };
}

public sealed class NPointCalibrationSolver
{
    public const double MinPointDistance = NPointCalibrationCore.MinPointDistance;

    public NPointCalibrationResult Solve(NPointCalibrationRequest request)
    {
        if (request is null)
        {
            return NPointCalibrationResult.Fail("NPoint calibration request must not be null.");
        }

        if (!Enum.IsDefined(request.Mode))
        {
            return NPointCalibrationResult.Fail("CalibrationMode must be Affine or Perspective.");
        }

        var pointPairs = request.PointPairs;
        if (pointPairs is null)
        {
            return NPointCalibrationResult.Fail("PointPairs is required.");
        }

        var requiredCount = NPointCalibrationCore.GetRequiredPointCount(request.Mode);
        if (pointPairs.Count < requiredCount)
        {
            return NPointCalibrationResult.Fail($"{request.Mode} mode requires at least {requiredCount} point pairs.");
        }

        if (!NPointCalibrationCore.TryValidateSolverOptions(request.Options, out var optionError))
        {
            return NPointCalibrationResult.Fail(optionError ?? "NPoint calibration options are invalid.");
        }

        if (!NPointCalibrationCore.TryValidatePointCorrespondences(pointPairs, request.Mode, out var correspondenceError))
        {
            return NPointCalibrationResult.Fail(correspondenceError ?? "PointPairs geometry is invalid.");
        }

        var normalizedOptions = request.Options with
        {
            CalibrationUnit = request.Options.CalibrationUnit.Trim()
        };

        return request.Mode == NPointCalibrationMode.Perspective
            ? ExecutePerspective(pointPairs, normalizedOptions)
            : ExecuteAffine(pointPairs, normalizedOptions);
    }

    public static bool TryValidatePointSet(
        IReadOnlyList<Point2d> points,
        int requiredCount,
        string pointName,
        out string? error)
    {
        if (points is null)
        {
            error = $"{pointName} requires at least {requiredCount} points.";
            return false;
        }

        var positions = new Position[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            positions[i] = new Position(points[i].X, points[i].Y);
        }

        return NPointCalibrationCore.TryValidatePointSet(positions, requiredCount, pointName, out error);
    }

    private static NPointCalibrationResult ExecuteAffine(
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        NPointCalibrationOptions options)
    {
        double[][] transform;
        bool[] inlierFlags;

        if (!options.UseRansac)
        {
            if (!NPointCalibrationCore.TrySolveAffineLeastSquares(pointPairs, out transform, out var lsError))
            {
                return NPointCalibrationResult.Fail(lsError);
            }

            inlierFlags = Enumerable.Repeat(true, pointPairs.Count).ToArray();
        }
        else
        {
            var srcPoints = pointPairs.Select(pair => new Point2d(pair.ImagePoint.X, pair.ImagePoint.Y)).ToArray();
            var dstPoints = pointPairs.Select(pair => new Point2d(pair.WorldPoint.X, pair.WorldPoint.Y)).ToArray();

            using var srcMat = InputArray.Create(srcPoints);
            using var dstMat = InputArray.Create(dstPoints);
            using var inlierMask = new Mat();
            using var affineMatrix = Cv2.EstimateAffine2D(
                srcMat,
                dstMat,
                inlierMask,
                RobustEstimationAlgorithms.RANSAC,
                options.RansacReprojectionThreshold,
                (ulong)options.RansacMaxIterations,
                options.RansacConfidence,
                20);

            if (affineMatrix is null || affineMatrix.Empty() || affineMatrix.Rows != 2 || affineMatrix.Cols != 3)
            {
                return NPointCalibrationResult.Fail("Failed to estimate a valid affine transform.");
            }

            transform = ToMatrixArray(affineMatrix, 2, 3);
            if (!CalibrationBundleV2Helpers.IsFiniteMatrix(transform))
            {
                return NPointCalibrationResult.Fail("Estimated affine transform contains invalid values.");
            }

            if (!TryGetRansacInlierFlags(
                    inlierMask,
                    pointPairs,
                    transform,
                    isHomography: false,
                    requiredCount: 3,
                    options.RansacReprojectionThreshold,
                    out inlierFlags))
            {
                return NPointCalibrationResult.Fail("Failed to parse affine inlier mask.");
            }
        }

        if (!NPointCalibrationCore.TryValidateInlierGeometry(
                pointPairs,
                inlierFlags,
                NPointCalibrationMode.Affine,
                out var inlierGeometryError))
        {
            return NPointCalibrationResult.Fail(
                inlierGeometryError ?? "Affine estimation failed because inliers are insufficient or degenerate.");
        }

        if (!NPointCalibrationCore.TryValidateAffineMatrix(
                transform,
                out var pixelSizeX,
                out var pixelSizeY,
                out var pixelSize,
                out _,
                out var matrixError))
        {
            return NPointCalibrationResult.Fail(matrixError);
        }

        if (!NPointCalibrationCore.TryCalculateAffineReprojectionErrors(
                pointPairs,
                transform,
                inlierFlags,
                out var errorStats,
                out _,
                out var statsError))
        {
            return NPointCalibrationResult.Fail(statsError);
        }

        var accepted = NPointCalibrationCore.IsAccepted(errorStats, options, requiredCount: 3);
        var diagnostics = CreateCommonDiagnostics(
            options.UseRansac
                ? "Affine transform estimated with all points via RANSAC."
                : "Affine transform estimated with all points via direct least-squares.",
            errorStats,
            options,
            requiredCount: 3,
            pointPairs.Count,
            accepted);
        var bundle = CreateBundle(
            TransformModelV2.Affine,
            transform,
            pixelSizeX,
            pixelSizeY,
            accepted,
            diagnostics,
            errorStats,
            pointPairs.Count,
            options);

        return NPointCalibrationResult.Ok(
            TransformModelV2.Affine,
            transform,
            pixelSize,
            pixelSizeX,
            pixelSizeY,
            errorStats,
            inlierFlags,
            bundle);
    }

    private static NPointCalibrationResult ExecutePerspective(
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        NPointCalibrationOptions options)
    {
        var srcPoints = pointPairs.Select(pair => new Point2d(pair.ImagePoint.X, pair.ImagePoint.Y)).ToArray();
        var dstPoints = pointPairs.Select(pair => new Point2d(pair.WorldPoint.X, pair.WorldPoint.Y)).ToArray();

        using var srcMat = InputArray.Create(srcPoints);
        using var dstMat = InputArray.Create(dstPoints);
        using var inlierMask = new Mat();
        using var homography = options.UseRansac
            ? Cv2.FindHomography(
                srcMat,
                dstMat,
                HomographyMethods.Ransac,
                options.RansacReprojectionThreshold,
                inlierMask,
                options.RansacMaxIterations,
                options.RansacConfidence)
            : Cv2.FindHomography(
                srcMat,
                dstMat,
                HomographyMethods.None);

        if (homography is null || homography.Empty() || homography.Rows != 3 || homography.Cols != 3)
        {
            return NPointCalibrationResult.Fail("Failed to estimate a valid homography.");
        }

        var transform = ToMatrixArray(homography, 3, 3);
        if (!CalibrationBundleV2Helpers.IsFiniteMatrix(transform))
        {
            return NPointCalibrationResult.Fail("Estimated homography contains invalid values.");
        }

        bool[] inlierFlags;
        if (!options.UseRansac)
        {
            inlierFlags = Enumerable.Repeat(true, pointPairs.Count).ToArray();
        }
        else if (!TryGetRansacInlierFlags(
                     inlierMask,
                     pointPairs,
                     transform,
                     isHomography: true,
                     requiredCount: 4,
                     options.RansacReprojectionThreshold,
                     out inlierFlags))
        {
            return NPointCalibrationResult.Fail("Failed to parse homography inlier mask.");
        }

        if (!NPointCalibrationCore.TryValidateHomographyMatrix(
                transform,
                pointPairs,
                inlierFlags,
                out _,
                out var homographyValidationError))
        {
            return NPointCalibrationResult.Fail(homographyValidationError);
        }

        if (!NPointCalibrationCore.TryCalculateHomographyReprojectionErrors(
                pointPairs,
                transform,
                inlierFlags,
                out var errorStats,
                out _,
                out var statsError))
        {
            return NPointCalibrationResult.Fail(statsError);
        }

        var accepted = NPointCalibrationCore.IsAccepted(errorStats, options, requiredCount: 4);
        var diagnostics = CreateCommonDiagnostics(
            options.UseRansac
                ? "Perspective transform estimated with all points via FindHomography(RANSAC)."
                : "Perspective transform estimated with all points via FindHomography(Direct).",
            errorStats,
            options,
            requiredCount: 4,
            pointPairs.Count,
            accepted);
        diagnostics.Add("PixelSize is intentionally not reported for homography model.");

        var bundle = CreateBundle(
            TransformModelV2.Homography,
            transform,
            pixelSizeX: null,
            pixelSizeY: null,
            accepted,
            diagnostics,
            errorStats,
            pointPairs.Count,
            options);

        return NPointCalibrationResult.Ok(
            TransformModelV2.Homography,
            transform,
            pixelSize: null,
            pixelSizeX: null,
            pixelSizeY: null,
            errorStats,
            inlierFlags,
            bundle);
    }

    private static List<string> CreateCommonDiagnostics(
        string firstLine,
        NPointCalibrationErrorStats errorStats,
        NPointCalibrationOptions options,
        int requiredCount,
        int sampleCount,
        bool accepted)
    {
        var unit = options.CalibrationUnit;
        var diagnostics = new List<string>
        {
            firstLine,
            FormattableString.Invariant($"UseRansac={options.UseRansac}")
        };

        if (options.UseRansac)
        {
            var effectiveMinInliers = options.MinInlierCount <= 0
                ? requiredCount
                : Math.Max(requiredCount, options.MinInlierCount);
            diagnostics.Add(FormattableString.Invariant($"RansacReprojectionThreshold={options.RansacReprojectionThreshold:F6} {unit}"));
            diagnostics.Add(FormattableString.Invariant($"RansacMaxIterations={options.RansacMaxIterations}"));
            diagnostics.Add(FormattableString.Invariant($"RansacConfidence={options.RansacConfidence:F6}"));
            diagnostics.Add(FormattableString.Invariant($"MaxAcceptedReprojectionError={options.MaxAcceptedReprojectionError:F6} {unit}"));
            diagnostics.Add(FormattableString.Invariant($"MinInlierCount={effectiveMinInliers}"));
            diagnostics.Add(FormattableString.Invariant($"MinInlierRatio={options.MinInlierRatio:F3}"));
        }
        else
        {
            diagnostics.Add(FormattableString.Invariant($"MaxAcceptedReprojectionError={options.MaxAcceptedReprojectionError:F6} {unit}"));
        }

        diagnostics.Add(FormattableString.Invariant($"InlierMeanReprojectionError={errorStats.InlierMeanError:F6} {unit}"));
        diagnostics.Add(FormattableString.Invariant($"InlierRmsReprojectionError={errorStats.InlierRmsError:F6} {unit}"));
        diagnostics.Add(FormattableString.Invariant($"InlierMaxReprojectionError={errorStats.InlierMaxError:F6} {unit}"));
        diagnostics.Add(FormattableString.Invariant($"AllSampleMeanReprojectionError={errorStats.AllSampleMeanError:F6} {unit}"));
        diagnostics.Add(FormattableString.Invariant($"AllSampleRmsReprojectionError={errorStats.AllSampleRmsError:F6} {unit}"));
        diagnostics.Add(FormattableString.Invariant($"AllSampleMaxReprojectionError={errorStats.AllSampleMaxError:F6} {unit}"));
        diagnostics.Add(FormattableString.Invariant($"InlierRatio={errorStats.InlierRatio:F3}"));
        diagnostics.Add(FormattableString.Invariant($"InlierCount={errorStats.InlierCount}/{sampleCount}"));

        if (!accepted)
        {
            diagnostics.Add(FormattableString.Invariant(
                $"Acceptance failed: inlier max error {errorStats.InlierMaxError:F4} {unit}, inliers {errorStats.InlierCount}, ratio {errorStats.InlierRatio:F3}."));
        }

        return diagnostics;
    }

    private static CalibrationBundleV2 CreateBundle(
        TransformModelV2 model,
        double[][] transformMatrix,
        double? pixelSizeX,
        double? pixelSizeY,
        bool accepted,
        IReadOnlyList<string> diagnostics,
        NPointCalibrationErrorStats errorStats,
        int sampleCount,
        NPointCalibrationOptions options)
    {
        return new CalibrationBundleV2
        {
            SchemaVersion = 2,
            CalibrationKind = CalibrationKindV2.PlanarTransform2D,
            TransformModel = model,
            SourceFrame = "image",
            TargetFrame = "world",
            Unit = options.CalibrationUnit,
            Transform2D = new CalibrationTransform2DV2
            {
                Model = model,
                Matrix = transformMatrix,
                PixelSizeX = pixelSizeX,
                PixelSizeY = pixelSizeY
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = errorStats.MeanError,
                MaxError = errorStats.MaxError,
                InlierCount = errorStats.InlierCount,
                TotalSampleCount = sampleCount,
                Diagnostics = diagnostics.ToList()
            },
            GeneratedAtUtc = options.GeneratedAtUtc ?? DateTime.UtcNow,
            ProducerOperator = string.IsNullOrWhiteSpace(options.ProducerOperator)
                ? nameof(NPointCalibrationSolver)
                : options.ProducerOperator.Trim()
        };
    }

    private static bool TryGetRansacInlierFlags(
        Mat inlierMask,
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        IReadOnlyList<double[]> transform,
        bool isHomography,
        int requiredCount,
        double ransacThreshold,
        out bool[] inlierFlags)
    {
        var pointCount = pointPairs.Count;
        inlierFlags = new bool[pointCount];

        if (inlierMask.Empty())
        {
            if (pointCount != requiredCount)
            {
                return false;
            }

            var allTrue = Enumerable.Repeat(true, pointCount).ToArray();
            var ok = isHomography
                ? NPointCalibrationCore.TryCalculateHomographyReprojectionErrors(pointPairs, transform, allTrue, out _, out var perSampleErrors, out _)
                : NPointCalibrationCore.TryCalculateAffineReprojectionErrors(pointPairs, transform, allTrue, out _, out perSampleErrors, out _);
            if (!ok)
            {
                return false;
            }

            for (var i = 0; i < pointCount; i++)
            {
                inlierFlags[i] = double.IsFinite(perSampleErrors[i]) && perSampleErrors[i] <= ransacThreshold;
            }

            return true;
        }

        if (inlierMask.Depth() != MatType.CV_8U || inlierMask.Channels() != 1)
        {
            return false;
        }

        try
        {
            if (inlierMask.Rows == pointCount && inlierMask.Cols == 1)
            {
                for (var i = 0; i < pointCount; i++)
                {
                    inlierFlags[i] = inlierMask.At<byte>(i, 0) != 0;
                }

                return true;
            }

            if (inlierMask.Rows == 1 && inlierMask.Cols == pointCount)
            {
                for (var i = 0; i < pointCount; i++)
                {
                    inlierFlags[i] = inlierMask.At<byte>(0, i) != 0;
                }

                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static double[][] ToMatrixArray(Mat matrix, int rows, int cols)
    {
        var result = new double[rows][];
        for (var row = 0; row < rows; row++)
        {
            result[row] = new double[cols];
            for (var col = 0; col < cols; col++)
            {
                result[row][col] = matrix.At<double>(row, col);
            }
        }

        return result;
    }
}
