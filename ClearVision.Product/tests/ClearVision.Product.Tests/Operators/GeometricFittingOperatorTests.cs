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
    public async Task ExecuteAsync_WithThresholdContour4xUpsample_ShouldKeepPixelCenterAlignedWithoutHalfPixelBias()
    {
        var op = new Operator("GeoFitCircleCenterAligned", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "ThresholdContour", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 127.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 500, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));

        using var image = IndustrialMeasurementSceneFactory.CreateFilledEllipseImage(
            width: 320,
            height: 320,
            center: new Point2d(160.35, 159.70),
            size: new Size2d(136.8, 136.8),
            angleDeg: 0.0,
            supersample: 16);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image.AddRef()));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var geometry = ((Dictionary<string, object>)result.OutputData!["FitResult"])["Geometry"]
            .Should()
            .BeOfType<Dictionary<string, object>>()
            .Subject;
        var center = geometry["Center"].Should().BeOfType<Position>().Subject;
        // Without (x + 0.5)/4 - 0.5 pixel-center alignment, ThresholdContour shifts by +0.375 px vs true center & SubpixelEdges.
        center.X.Should().BeApproximately(160.35, 0.10);
        center.Y.Should().BeApproximately(159.70, 0.10);

        var subpixelOp = new Operator("GeoFitCircleSubpixelCrossCheck", OperatorType.GeometricFitting, 0, 0);
        subpixelOp.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        subpixelOp.AddParameter(TestHelpers.CreateParameter("PointSource", "SubpixelEdges", "string"));
        subpixelOp.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));
        var subpixelResult = await _operator.ExecuteAsync(subpixelOp, TestHelpers.CreateImageInputs(image.AddRef()));
        subpixelResult.IsSuccess.Should().BeTrue(subpixelResult.ErrorMessage);
        var subpixelCenter = ((Dictionary<string, object>)((Dictionary<string, object>)subpixelResult.OutputData!["FitResult"])["Geometry"])["Center"]
            .Should()
            .BeOfType<Position>()
            .Subject;
        Math.Abs(center.X - subpixelCenter.X).Should().BeLessThan(0.08);
        Math.Abs(center.Y - subpixelCenter.Y).Should().BeLessThan(0.08);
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

        // 按精确像素中心坐标系 (x, y) 合成带光学边缘扩散与强左右斜射光照梯度的工业圆盘图像
        using var gray = new Mat(height, width, MatType.CV_8UC1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var dist = Math.Sqrt(((x - gtCx) * (x - gtCx)) + ((y - gtCy) * (y - gtCy)));
                var edgeCoverage = 1.0 / (1.0 + Math.Exp((dist - gtR) / 0.75));
                var scale = 0.45 + (0.75 * x / (width - 1.0));
                var v = Math.Clamp((int)Math.Round((38.0 + (165.0 * edgeCoverage)) * scale), 0, 255);
                gray.Set(y, x, (byte)v);
            }
        }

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

    [Theory]
    [InlineData("ThresholdContour", "Circle", "CV_16SC3")]
    [InlineData("ThresholdContour", "Circle", "CV_16SC4")]
    [InlineData("ThresholdContour", "Line", "CV_64FC3")]
    [InlineData("ThresholdContour", "Ellipse", "CV_64FC4")]
    [InlineData("SubpixelEdges", "Circle", "CV_16SC3")]
    [InlineData("SubpixelEdges", "Circle", "CV_64FC3")]
    public async Task ExecuteAsync_WithMultiChannel16SAnd64F_ShouldSucceedAndOutputBgr8Canvas(
        string pointSource,
        string fitType,
        string matSpec)
    {
        var matType = matSpec switch
        {
            "CV_16SC3" => MatType.CV_16SC3,
            "CV_16SC4" => MatType.CV_16SC4,
            "CV_64FC3" => MatType.CV_64FC3,
            "CV_64FC4" => MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matSpec))
        };

        using var base8 = new Mat(220, 260, MatType.CV_8UC1, Scalar.Black);
        switch (fitType)
        {
            case "Line":
                Cv2.Line(base8, new Point(25, 40), new Point(235, 180), Scalar.White, 4);
                break;
            case "Ellipse":
                Cv2.Ellipse(base8, new RotatedRect(new Point2f(130, 110), new Size2f(130, 72), 20), Scalar.White, -1);
                break;
            default:
                Cv2.Circle(base8, new Point(130, 110), 48, Scalar.White, -1);
                break;
        }

        var channels = matType.Channels;
        using var merged = new Mat();
        var plane = new Mat();
        if (matType.Depth == MatType.CV_16S)
        {
            base8.ConvertTo(plane, MatType.CV_16SC1, 100.0, -5000.0);
        }
        else
        {
            base8.ConvertTo(plane, MatType.CV_64FC1, 10.0, -250.0);
        }

        var planes = Enumerable.Range(0, channels).Select(_ => plane).ToArray();
        try
        {
            Cv2.Merge(planes, merged);
        }
        finally
        {
            plane.Dispose();
        }

        using var wrapper = new ImageWrapper(merged.Clone());
        var op = new Operator("GeoFitMultiDepth", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", fitType, "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", pointSource, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 100.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 50, "int"));
        if (pointSource == "SubpixelEdges")
        {
            op.AddParameter(TestHelpers.CreateParameter("EdgeSigma", 1.2, "double"));
            op.AddParameter(TestHelpers.CreateParameter("EdgeLowThreshold", 20.0, "double"));
            op.AddParameter(TestHelpers.CreateParameter("EdgeHighThreshold", 50.0, "double"));
            op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));
        }

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task ExecuteAsync_WithInputPointsOn16SC3_ShouldSucceedAndOutputBgr8Canvas()
    {
        using var mat = new Mat(240, 280, MatType.CV_16SC3, new Scalar(-200, -100, 0));
        using var wrapper = new ImageWrapper(mat.Clone());

        var points = Enumerable.Range(0, 48)
            .Select(i =>
            {
                var a = 2.0 * Math.PI * i / 48.0;
                return new Position(140.0 + (55.0 * Math.Cos(a)), 120.0 + (55.0 * Math.Sin(a)));
            })
            .ToList();

        var inputs = TestHelpers.CreateImageInputs(wrapper);
        inputs["Points"] = points;
        inputs["FitType"] = "Circle";
        inputs["__spatial_context__"] = new Dictionary<string, object> { ["source"] = "test" };

        var op = new Operator("GeoFitInput16S", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", "Circle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "InputPoints", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_WithNonFiniteFloatOrDoubleImage_ShouldRejectWithNonFiniteError(bool useDouble)
    {
        var type = useDouble ? MatType.CV_64FC1 : MatType.CV_32FC1;
        using var mat = new Mat(64, 64, type, Scalar.All(10.0));
        if (useDouble)
        {
            mat.Set(10, 10, double.NaN);
        }
        else
        {
            mat.Set(10, 10, float.PositiveInfinity);
        }

        using var wrapper = new ImageWrapper(mat.Clone());
        var op = new Operator("GeoFitNonFinite", OperatorType.GeometricFitting, 0, 0);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Theory]
    [InlineData("CV_8UC2", "IMAGE_CHANNELS_UNSUPPORTED")]
    [InlineData("CV_8SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_32SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    public async Task ExecuteAsync_WithUnsupportedLayoutOrDepth_ShouldRejectBeforeExecution(string matSpec, string expectedCode)
    {
        var matType = matSpec switch
        {
            "CV_8UC2" => MatType.CV_8UC2,
            "CV_8SC1" => MatType.CV_8SC1,
            "CV_32SC1" => MatType.CV_32SC1,
            _ => throw new ArgumentOutOfRangeException(nameof(matSpec))
        };

        using var wrapper = new ImageWrapper(new Mat(64, 64, matType, Scalar.All(0)));
        var op = new Operator("GeoFitUnsupported", OperatorType.GeometricFitting, 0, 0);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedCode);
    }

    [Theory]
    [InlineData("Line")]
    [InlineData("Circle")]
    [InlineData("Ellipse")]
    public async Task ExecuteAsync_WithWide20000x160Canvas_TargetNearRightEdge_ShouldFitAndDrawSafely(string fitType)
    {
        const int width = 20000;
        const int height = 160;
        const double cx = 19200.0;
        const double cy = 80.0;

        using var canvas = new ImageWrapper(new Mat(height, width, MatType.CV_8UC3, Scalar.Black));
        var points = fitType switch
        {
            "Line" => Enumerable.Range(0, 60).Select(i => new Position(18700.0 + (i * 15.0), 40.0 + (i * 1.2))).ToList(),
            "Ellipse" => Enumerable.Range(0, 60).Select(i =>
            {
                var t = 2.0 * Math.PI * i / 60.0;
                return new Position(cx + (120.0 * Math.Cos(t)), cy + (45.0 * Math.Sin(t)));
            }).ToList(),
            _ => Enumerable.Range(0, 60).Select(i =>
            {
                var t = 2.0 * Math.PI * i / 60.0;
                return new Position(cx + (50.0 * Math.Cos(t)), cy + (50.0 * Math.Sin(t)));
            }).ToList()
        };

        var inputs = TestHelpers.CreateImageInputs(canvas.AddRef());
        inputs["Points"] = points;

        var op = new Operator("GeoFitWideCanvas", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FitType", fitType, "string"));
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "InputPoints", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RobustMethod", "GeoTukey", "string"));

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);

        using var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Width.Should().Be(width);
        outImg.GetMat().Height.Should().Be(height);
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }
}
