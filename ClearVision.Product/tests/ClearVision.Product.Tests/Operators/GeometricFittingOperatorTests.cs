using System.Reflection;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class GeometricFittingOperatorTests
{
    private readonly GeometricFittingOperator _operator;

    public GeometricFittingOperatorTests()
    {
        _operator = new GeometricFittingOperator(Substitute.For<ILogger<GeometricFittingOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeGeometricFitting()
    {
        _operator.OperatorType.Should().Be(OperatorType.GeometricFitting);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("GeoFit", OperatorType.GeometricFitting, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyInputs_ShouldReturnFailure()
    {
        var op = new Operator("GeoFit", OperatorType.GeometricFitting, 0, 0);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithNoValidContour_ShouldReturnTopLevelFailure()
    {
        var op = new Operator("GeoFit", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 100.0, "double"));

        using var blank = new ImageWrapper(new Mat(160, 160, MatType.CV_8UC3, Scalar.Black));
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(blank));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("NoFeature");
    }

    [Fact]
    public async Task ExecuteAsync_WithRansacLineFit_ShouldReturnRobustResult()
    {
        var op = new Operator("GeoFit", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Line", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "Ransac", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RansacIterations", "RansacIterations", "int", 200, 10, 5000, true));
        op.AddParameter(TestHelpers.CreateParameter("RansacInlierThreshold", "RansacInlierThreshold", "double", 2.0, 0.1, 100.0, true));

        using var image = CreateLineImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("FitResult");

        var fitResult = result.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        fitResult.Should().ContainKey("RobustMethod");
        fitResult["RobustMethod"].Should().Be("Ransac");
        fitResult.Should().ContainKeys("InlierCount", "InlierRatio", "RansacMeanResidual", "RansacMaxResidual", "RansacModel", "ResidualMean", "ResidualMax");
    }

    [Fact]
    public async Task ExecuteAsync_WithRansacLineFit_ShouldRejectContourOutliers()
    {
        var leastSquaresOp = new Operator("GeoFitLineLs", OperatorType.GeometricFitting, 0, 0);
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("FitType", "Line", "string"));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("MinPoints", 3, "int"));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "LeastSquares", "string"));

        var ransacOp = new Operator("GeoFitLineRansac", OperatorType.GeometricFitting, 0, 0);
        ransacOp.AddParameter(TestHelpers.CreateParameter("FitType", "Line", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        ransacOp.AddParameter(TestHelpers.CreateParameter("MinPoints", 3, "int"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "Ransac", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RansacIterations", "RansacIterations", "int", 300, 10, 5000, true));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RansacInlierThreshold", "RansacInlierThreshold", "double", 2.0, 0.1, 100.0, true));

        using var image = CreateLineWithOutlierBlockImage();
        var leastSquaresResult = await _operator.ExecuteAsync(leastSquaresOp, TestHelpers.CreateImageInputs(image.AddRef()));
        var ransacResult = await _operator.ExecuteAsync(ransacOp, TestHelpers.CreateImageInputs(image.AddRef()));

        leastSquaresResult.IsSuccess.Should().BeTrue();
        ransacResult.IsSuccess.Should().BeTrue();

        var leastSquaresFit = leastSquaresResult.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var ransacFit = ransacResult.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var leastSquaresGeometry = leastSquaresFit["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var ransacGeometry = ransacFit["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var ransacLine = ransacGeometry["Line"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var ransacAngleError = NormalizeAngleDifference(Convert.ToDouble(ransacLine["Angle"]));

        ransacFit["RobustMethod"].Should().Be("Ransac");
        ransacFit.Should().ContainKey("RansacModel");
        ransacFit.Should().ContainKeys("RansacMeanResidual", "RansacMaxResidual", "ResidualMean", "ResidualMax");
        ransacAngleError.Should().BeLessThan(0.15);
    }

    [Fact]
    public async Task ExecuteAsync_WithRansacCircleFit_ShouldRejectContourOutliers()
    {
        var leastSquaresOp = new Operator("GeoFitCircleLs", OperatorType.GeometricFitting, 0, 0);
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "LeastSquares", "string"));

        var ransacOp = new Operator("GeoFitCircleRansac", OperatorType.GeometricFitting, 0, 0);
        ransacOp.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        ransacOp.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "Ransac", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RansacIterations", "RansacIterations", "int", 300, 10, 5000, true));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RansacInlierThreshold", "RansacInlierThreshold", "double", 2.5, 0.1, 100.0, true));

        using var image = CreateCircleWithOutlierTailImage();
        var leastSquaresResult = await _operator.ExecuteAsync(leastSquaresOp, TestHelpers.CreateImageInputs(image.AddRef()));
        var ransacResult = await _operator.ExecuteAsync(ransacOp, TestHelpers.CreateImageInputs(image.AddRef()));

        leastSquaresResult.IsSuccess.Should().BeTrue();
        ransacResult.IsSuccess.Should().BeTrue();

        var leastSquaresFit = leastSquaresResult.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var ransacFit = ransacResult.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var leastSquaresGeometry = leastSquaresFit["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var ransacGeometry = ransacFit["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var ransacCenter = ransacGeometry["Center"].Should().BeOfType<Position>().Subject;
        var ransacRadius = Convert.ToDouble(ransacGeometry["Radius"]);

        ransacFit["RobustMethod"].Should().Be("Ransac");
        ransacFit.Should().ContainKey("InlierCount");
        ransacFit.Should().ContainKey("RansacModel");
        ransacRadius.Should().BeApproximately(50.0, 0.40);
        ransacCenter.X.Should().BeApproximately(120.0, 0.40);
        ransacCenter.Y.Should().BeApproximately(120.0, 0.40);
    }

    [Fact]
    public async Task ExecuteAsync_WithPrecisionLineFit_ShouldRecoverIndustrialGeometry()
    {
        var op = new Operator("GeoFitLinePrecision", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Line", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 80.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));

        var start = new Point2d(20.5, 190.25);
        var end = new Point2d(290.75, 52.5);
        var expectedAngle = Math.Atan2(end.Y - start.Y, end.X - start.X) * 180.0 / Math.PI;

        using var image = IndustrialMeasurementSceneFactory.CreateLineImage(320, 240, start, end, 4.0, supersample: 16);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var fitResult = result.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var geometry = fitResult["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var line = geometry["Line"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var actualAngle = Convert.ToDouble(line["Angle"]);

        NormalizeAngleDifference(actualAngle - expectedAngle).Should().BeLessThan(0.10);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.20);
        Convert.ToDouble(fitResult["ResidualMean"]).Should().BeLessThan(2.5);
    }

    [Fact]
    public async Task ExecuteAsync_WithPrecisionCircleFit_ShouldRecoverIndustrialGeometry()
    {
        var op = new Operator("GeoFitCirclePrecision", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 96.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 2000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));

        using var image = IndustrialMeasurementSceneFactory.CreateFilledCircleImage(
            width: 320,
            height: 240,
            center: new Point2d(120.4, 99.6),
            radius: 52.3,
            supersample: 16);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var geometry = ((Dictionary<string, object>)result.OutputData!["FitResult"])["Geometry"]
            .Should()
            .BeOfType<Dictionary<string, object>>()
            .Subject;
        var center = geometry["Center"].Should().BeOfType<Position>().Subject;
        var radius = Convert.ToDouble(geometry["Radius"]);

        center.X.Should().BeApproximately(120.4, 0.20);
        center.Y.Should().BeApproximately(99.6, 0.20);
        radius.Should().BeApproximately(52.3, 0.20);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.20);
    }

    private static ImageWrapper CreateLineImage()
    {
        var mat = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(20, 30), new Point(300, 210), Scalar.White, 3);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateCircleWithOutlierTailImage()
    {
        var mat = new Mat(280, 320, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(120, 120), 50, Scalar.White, -1);
        Cv2.Rectangle(mat, new Rect(190, 104, 70, 32), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateLineWithOutlierBlockImage()
    {
        var mat = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(20, 120), new Point(220, 120), Scalar.White, 3);
        Cv2.Rectangle(mat, new Rect(230, 40, 50, 120), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateEllipseWithOutlierTailImage()
    {
        var mat = new Mat(320, 320, MatType.CV_8UC3, Scalar.Black);
        Cv2.Ellipse(mat, new RotatedRect(new Point2f(160, 160), new Size2f(160, 80), 30), Scalar.White, -1);
        Cv2.Rectangle(mat, new Rect(220, 180, 80, 50), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    [Fact]
    public async Task ExecuteAsync_WithRansacEllipseFit_ShouldRejectContourOutliers()
    {
        var leastSquaresOp = new Operator("GeoFitEllipseLs", OperatorType.GeometricFitting, 0, 0);
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("FitType", "Ellipse", "string"));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        leastSquaresOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "LeastSquares", "string"));

        var ransacOp = new Operator("GeoFitEllipseRansac", OperatorType.GeometricFitting, 0, 0);
        ransacOp.AddParameter(TestHelpers.CreateParameter("FitType", "Ellipse", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("Threshold", "Threshold", "double", 100.0, 0.0, 255.0, true));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "Ransac", "string"));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RansacIterations", "RansacIterations", "int", 500, 10, 5000, true));
        ransacOp.AddParameter(TestHelpers.CreateParameter("RansacInlierThreshold", "RansacInlierThreshold", "double", 3.0, 0.1, 100.0, true));

        using var image = CreateEllipseWithOutlierTailImage();
        var leastSquaresResult = await _operator.ExecuteAsync(leastSquaresOp, TestHelpers.CreateImageInputs(image.AddRef()));
        var ransacResult = await _operator.ExecuteAsync(ransacOp, TestHelpers.CreateImageInputs(image.AddRef()));

        leastSquaresResult.IsSuccess.Should().BeTrue();
        ransacResult.IsSuccess.Should().BeTrue();

        var leastSquaresFit = leastSquaresResult.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var ransacFit = ransacResult.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var leastSquaresGeometry = leastSquaresFit["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var ransacGeometry = ransacFit["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;

        var leastSquaresCenter = leastSquaresGeometry["Center"].Should().BeOfType<Position>().Subject;
        var ransacCenter = ransacGeometry["Center"].Should().BeOfType<Position>().Subject;

        var leastSquaresError = Math.Abs(leastSquaresCenter.X - 160.0) + Math.Abs(leastSquaresCenter.Y - 160.0);
        var ransacError = Math.Abs(ransacCenter.X - 160.0) + Math.Abs(ransacCenter.Y - 160.0);

        ransacFit["RobustMethod"].Should().Be("Ransac");
        ransacFit.Should().ContainKey("InlierCount");
        ransacFit.Should().ContainKey("RansacModel");

        ransacError.Should().BeLessThan(leastSquaresError);
        ransacCenter.X.Should().BeApproximately(160.0, 8.0);
        ransacCenter.Y.Should().BeApproximately(160.0, 8.0);

        var ransacMajorAxis = Convert.ToDouble(ransacGeometry["MajorAxis"]);
        var ransacMinorAxis = Convert.ToDouble(ransacGeometry["MinorAxis"]);

        Math.Max(ransacMajorAxis, ransacMinorAxis).Should().BeApproximately(160.0, 10.0);
        Math.Min(ransacMajorAxis, ransacMinorAxis).Should().BeApproximately(80.0, 10.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithPrecisionEllipseFit_ShouldRecoverIndustrialGeometry()
    {
        var op = new Operator("GeoFitEllipsePrecision", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Ellipse", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 96.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 3000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ContourSelection", "BestResidual", "string"));

        using var image = IndustrialMeasurementSceneFactory.CreateFilledEllipseImage(
            width: 360,
            height: 280,
            center: new Point2d(180.25, 140.75),
            size: new Size2d(150.0, 90.0),
            angleDeg: 27.5,
            supersample: 16);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var geometry = ((Dictionary<string, object>)result.OutputData!["FitResult"])["Geometry"]
            .Should()
            .BeOfType<Dictionary<string, object>>()
            .Subject;
        var center = geometry["Center"].Should().BeOfType<Position>().Subject;
        var majorAxis = Convert.ToDouble(geometry["MajorAxis"]);
        var minorAxis = Convert.ToDouble(geometry["MinorAxis"]);
        var angle = Convert.ToDouble(geometry["Angle"]);

        center.X.Should().BeApproximately(180.25, 0.30);
        center.Y.Should().BeApproximately(140.75, 0.30);
        Math.Max(majorAxis, minorAxis).Should().BeApproximately(150.0, 0.40);
        Math.Min(majorAxis, minorAxis).Should().BeApproximately(90.0, 0.40);
        NormalizeEllipseAngleDifference(angle, 27.5).Should().BeLessThan(0.55);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.20);
    }

    [Fact]
    public void EllipseResidual_WithHighEccentricityAndRotation_ShouldBeStableForNormalOffsets()
    {
        var residualMethod = typeof(GeometricFittingOperator).GetMethod(
            "ApproximateGeometricDistancePointToEllipse",
            BindingFlags.Static | BindingFlags.NonPublic);
        residualMethod.Should().NotBeNull();

        var ellipse = new RotatedRect(
            center: new Point2f(160f, 120f),
            size: new Size2f(240f, 40f),
            angle: 33f);

        const double expectedOffset = 1.5;
        var sampleAngles = new[] { 15.0, 40.0, 70.0, 110.0, 150.0, 200.0, 250.0, 320.0 };
        foreach (var angle in sampleAngles)
        {
            var offsetPoint = CreatePointOffsetAlongEllipseNormal(ellipse, angle, expectedOffset);
            var residual = Convert.ToDouble(residualMethod!.Invoke(null, new object[] { offsetPoint, ellipse }));

            residual.Should().BeGreaterThan(0.0);
            residual.Should().BeApproximately(expectedOffset, 0.40);
        }
    }

    [Fact]
    public void ValidateParameters_WithNewPointSourceAndRobustMethods_ShouldEnforceBounds()
    {
        var validSubpixel = new Operator("GeoFitSubpixel", OperatorType.GeometricFitting, 0, 0);
        validSubpixel.AddParameter(TestHelpers.CreateParameter("PointSource", "SubpixelEdges", "enum"));
        validSubpixel.AddParameter(TestHelpers.CreateParameter("EdgeSigma", 1.4, "double"));
        validSubpixel.AddParameter(TestHelpers.CreateParameter("EdgeLowThreshold", 25.0, "double"));
        validSubpixel.AddParameter(TestHelpers.CreateParameter("EdgeHighThreshold", 60.0, "double"));
        validSubpixel.AddParameter(TestHelpers.CreateParameter("RobustMethod", "RansacGeoTukey", "enum"));
        validSubpixel.AddParameter(TestHelpers.CreateParameter("ContourSelection", "AllContours", "enum"));
        _operator.ValidateParameters(validSubpixel).IsValid.Should().BeTrue();

        var invertedThresholds = new Operator("GeoFitInvalidThresholds", OperatorType.GeometricFitting, 0, 0);
        invertedThresholds.AddParameter(TestHelpers.CreateParameter("PointSource", "SubpixelEdges", "enum"));
        invertedThresholds.AddParameter(TestHelpers.CreateParameter("EdgeLowThreshold", 80.0, "double"));
        invertedThresholds.AddParameter(TestHelpers.CreateParameter("EdgeHighThreshold", 40.0, "double"));
        _operator.ValidateParameters(invertedThresholds).IsValid.Should().BeFalse();

        var invalidRobust = new Operator("GeoFitInvalidRobust", OperatorType.GeometricFitting, 0, 0);
        invalidRobust.AddParameter(TestHelpers.CreateParameter("RobustMethod", "UnknownEstimator", "enum"));
        _operator.ValidateParameters(invalidRobust).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithSubpixelEdgesAndGeoTukeyOnUnevenLightingDisk_ShouldRecoverSubpixelCircle()
    {
        const int width = 320;
        const int height = 240;
        const double gtCx = 162.35;
        const double gtCy = 118.65;
        const double gtR = 56.40;

        using var baseImg = IndustrialMeasurementSceneFactory.CreateFilledCircleImage(
            width,
            height,
            new Point2d(gtCx, gtCy),
            gtR,
            supersample: 16);
        using var mat = baseImg.GetMat().Clone();
        using var gray = new Mat();
        Cv2.CvtColor(mat, gray, ColorConversionCodes.BGR2GRAY);

        // 施加明显左右斜射光照渐变与光学高斯模糊（模拟真实产线渐晕与离焦）
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var scale = 0.45 + (0.75 * x / (width - 1.0));
                var v = Math.Clamp((int)Math.Round((35.0 + (gray.At<byte>(y, x) * 0.65)) * scale), 0, 255);
                gray.Set(y, x, (byte)v);
            }
        }

        Cv2.GaussianBlur(gray, gray, new Size(0, 0), 1.3);
        using var unevenWrapper = new ImageWrapper(gray.Clone());

        var op = new Operator("GeoFitUnevenSubpixel", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "SubpixelEdges", "string"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeSigma", 1.3, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeLowThreshold", 22.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeHighThreshold", 50.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(unevenWrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var fitResult = result.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        fitResult["PointSource"].Should().Be("SubpixelEdges");
        fitResult["RobustMethod"].Should().Be("GeoTukey");

        var geometry = fitResult["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var center = geometry["Center"].Should().BeOfType<Position>().Subject;
        var radius = Convert.ToDouble(geometry["Radius"]);

        center.X.Should().BeApproximately(gtCx, 0.20);
        center.Y.Should().BeApproximately(gtCy, 0.20);
        radius.Should().BeApproximately(gtR, 0.20);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.10);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithInputPointsPartialArcAndBurrs_ShouldEliminateKasaBiasAndEmitDiagnostics()
    {
        const double gtCx = 150.0;
        const double gtCy = 135.0;
        const double gtR = 78.0;

        var points = new List<Position>(75);
        for (var i = 0; i < 75; i++)
        {
            var deg = 15.0 + (75.0 * i / 74.0);
            var rad = deg * Math.PI / 180.0;
            var r = gtR + (i % 14 == 3 ? 9.0 : Math.Sin(i) * 0.08);
            points.Add(new Position(gtCx + (r * Math.Cos(rad)), gtCy + (r * Math.Sin(rad))));
        }

        using var canvas = new ImageWrapper(new Mat(280, 320, MatType.CV_8UC3, Scalar.Black));
        var inputs = TestHelpers.CreateImageInputs(canvas);
        inputs["Points"] = points;

        var op = new Operator("GeoFitInputArc", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "InputPoints", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var fitResult = result.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var geometry = fitResult["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var center = geometry["Center"].Should().BeOfType<Position>().Subject;
        var radius = Convert.ToDouble(geometry["Radius"]);
        var angularSpan = Convert.ToDouble(geometry["AngularSpanDegrees"]);

        center.X.Should().BeApproximately(gtCx, 0.60);
        center.Y.Should().BeApproximately(gtCy, 0.60);
        radius.Should().BeApproximately(gtR, 0.60);
        angularSpan.Should().BeApproximately(75.0, 3.0);
        Convert.ToInt32(fitResult["InlierCount"]).Should().BeLessThan(points.Count);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithInputPointsLineAndSpatter_ShouldEmitSegmentSpanAndRejectOutliers()
    {
        var points = new List<Point2d>(100);
        for (var i = 0; i < 100; i++)
        {
            var x = 30.0 + (2.0 * i);
            var y = 60.0 + (0.5 * x) + (i is >= 55 and < 68 ? 18.0 : 0.0);
            points.Add(new Point2d(x, y));
        }

        using var canvas = new ImageWrapper(new Mat(260, 300, MatType.CV_8UC3, Scalar.Black));
        var inputs = TestHelpers.CreateImageInputs(canvas);
        inputs["Points"] = points;

        var op = new Operator("GeoFitInputLine", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Line", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "InputPoints", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var fitResult = result.OutputData!["FitResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var geometry = fitResult["Geometry"].Should().BeOfType<Dictionary<string, object>>().Subject;
        var line = geometry["Line"].Should().BeOfType<Dictionary<string, object>>().Subject;
        geometry["Segment"].Should().BeOfType<LineData>();

        var expectedAngle = Math.Atan2(0.5, 1.0) * 180.0 / Math.PI;
        NormalizeAngleDifference(Convert.ToDouble(line["Angle"]) - expectedAngle).Should().BeLessThan(0.05);
        Convert.ToDouble(line["Length"]).Should().BeGreaterThan(220.0);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.05);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithInputPointsMissing_ShouldReturnNoFeatureFailure()
    {
        using var canvas = new ImageWrapper(new Mat(120, 160, MatType.CV_8UC3, Scalar.Black));
        var op = new Operator("GeoFitMissingPts", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "InputPoints", "string"));

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(canvas));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("NoFeature");
    }

    private static double NormalizeAngleDifference(double deltaDegrees)
    {
        var normalized = deltaDegrees % 180.0;
        if (normalized > 90.0)
        {
            normalized -= 180.0;
        }
        else if (normalized < -90.0)
        {
            normalized += 180.0;
        }

        return Math.Abs(normalized);
    }

    private static double NormalizeEllipseAngleDifference(double actualAngle, double expectedAngle)
    {
        return new[]
        {
            NormalizeAngleDifference(actualAngle - expectedAngle),
            NormalizeAngleDifference((actualAngle + 90.0) - expectedAngle),
            NormalizeAngleDifference((actualAngle - 90.0) - expectedAngle)
        }.Min();
    }

    private static Point2f CreatePointOffsetAlongEllipseNormal(RotatedRect ellipse, double angleDegrees, double offsetPixels)
    {
        var a = ellipse.Size.Width / 2.0;
        var b = ellipse.Size.Height / 2.0;
        var t = angleDegrees * Math.PI / 180.0;

        var x = a * Math.Cos(t);
        var y = b * Math.Sin(t);

        var gx = x / (a * a);
        var gy = y / (b * b);
        var gNorm = Math.Sqrt((gx * gx) + (gy * gy));
        gx /= gNorm;
        gy /= gNorm;

        var localOffsetX = x + (offsetPixels * gx);
        var localOffsetY = y + (offsetPixels * gy);

        var angleRad = ellipse.Angle * Math.PI / 180.0;
        var cosA = Math.Cos(angleRad);
        var sinA = Math.Sin(angleRad);

        var worldX = (localOffsetX * cosA) - (localOffsetY * sinA) + ellipse.Center.X;
        var worldY = (localOffsetX * sinA) + (localOffsetY * cosA) + ellipse.Center.Y;
        return new Point2f((float)worldX, (float)worldY);
    }
}
