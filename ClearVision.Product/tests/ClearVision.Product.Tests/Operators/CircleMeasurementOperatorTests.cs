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
public class CircleMeasurementOperatorTests
{
    private readonly CircleMeasurementOperator _operator;

    public CircleMeasurementOperatorTests()
    {
        _operator = new CircleMeasurementOperator(Substitute.For<ILogger<CircleMeasurementOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeCircleMeasurement()
    {
        _operator.OperatorType.Should().Be(OperatorType.CircleMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("circle", OperatorType.CircleMeasurement, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("circle", OperatorType.CircleMeasurement, 0, 0);
        using var image = TestHelpers.CreateShapeTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("StatusCode");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("circle", OperatorType.CircleMeasurement, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithGrayShapeImage_ShouldReturnSuccess()
    {
        var op = new Operator("circle", OperatorType.CircleMeasurement, 0, 0);
        using var image = TestHelpers.CreateGrayShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_WithFitEllipseAndNoFeature_ShouldReturnFailure()
    {
        var op = new Operator("circle", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "FitEllipse", "enum"));

        using var image = TestHelpers.CreateGrayTestImage(200, 200, 0);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("[NoFeature]");
    }

    [Fact]
    public async Task ExecuteAsync_WithIndustrialCircleScene_ShouldMeetIndustrialTolerance()
    {
        var op = new Operator("circle", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "FitEllipse", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 84, "int"));

        using var image = IndustrialMeasurementSceneFactory.CreateFilledCircleImage(
            width: 420,
            height: 320,
            center: new Point2d(210.0, 154.0),
            radius: 72.0,
            supersample: 16);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var center = result.OutputData!["Center"].Should().BeOfType<Position>().Subject;
        var radius = Convert.ToDouble(result.OutputData["Radius"]);
        var expectedArea = Math.PI * 72.0 * 72.0;
        var measuredArea = Math.PI * radius * radius;
        var areaRelativeError = Math.Abs(measuredArea - expectedArea) / expectedArea;
        areaRelativeError.Should().BeLessThan(0.015);
        center.X.Should().BeApproximately(210.0, 0.50);
        center.Y.Should().BeApproximately(154.0, 0.50);
        Convert.ToDouble(result.OutputData["Circularity"]).Should().BeGreaterThan(0.89);
    }

    [Fact]
    public async Task ExecuteAsync_WithDarkCircleOnBrightBackground_ShouldUseInvertedFitEllipseFallback()
    {
        var op = new Operator("circle-dark", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "FitEllipse", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", 36, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 200, "int"));

        using var mat = new Mat(160, 180, MatType.CV_8UC3, Scalar.White);
        Cv2.Circle(mat, new Point(86, 78), 42, Scalar.Black, -1, LineTypes.AntiAlias);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var center = result.OutputData!["Center"].Should().BeOfType<Position>().Subject;
        var radius = Convert.ToDouble(result.OutputData["Radius"]);
        center.X.Should().BeApproximately(86.0, 0.75);
        center.Y.Should().BeApproximately(78.0, 0.75);
        radius.Should().BeApproximately(42.0, 0.75);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidMethod_ShouldReturnInvalidParameterFailure()
    {
        var op = new Operator("circle-invalid-method", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "UnknownMethod", "enum"));

        using var image = TestHelpers.CreateGrayTestImage(120, 120, 0);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("[InvalidParameter]");
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraFourChannelImage_ShouldConvertAndMeasure()
    {
        var op = new Operator("circle-bgra", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "FitEllipse", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", 30, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 60, "int"));

        using var mat = new Mat(200, 200, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Circle(mat, new Point(100, 96), 44, new Scalar(255, 255, 255, 255), -1, LineTypes.AntiAlias);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var center = result.OutputData!["Center"].Should().BeOfType<Position>().Subject;
        center.X.Should().BeApproximately(100.0, 0.75);
        center.Y.Should().BeApproximately(96.0, 0.75);
        Convert.ToDouble(result.OutputData["Radius"]).Should().BeApproximately(44.0, 0.75);
        var evidence = result.OutputData["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.QualityFlags.Should().NotContain("LegacyCompatibility");
        evidence.Sigma.Should().Be(0.5);
    }

    [Fact]
    public async Task ExecuteAsync_WithHoughCircle_ShouldNotEmitLegacyCompatibilityQualityFlag()
    {
        var op = new Operator("circle-hough-evidence", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "HoughCircle", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", 52, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 68, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Param2", 20.0, "double"));

        using var image = TestHelpers.CreateGrayShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var evidence = result.OutputData!["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.QualityFlags.Should().NotContain("LegacyCompatibility");
        evidence.QualityFlags.Should().NotContain("InvalidSigma");
        evidence.Sigma.Should().NotBeNull();
        double.IsFinite(Convert.ToDouble(result.OutputData["UncertaintyPx"])).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithFitEllipseAndCollinearThinLine_ShouldSkipDegenerateContourAndMeasureCircle()
    {
        var op = new Operator("circle-ellipse-thin-line", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "FitEllipse", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", 28, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 52, "int"));

        using var mat = new Mat(220, 220, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(mat, new Point(10, 12), new Point(90, 12), Scalar.White, 1);
        Cv2.Circle(mat, new Point(120, 115), 40, Scalar.White, -1, LineTypes.AntiAlias);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var center = result.OutputData!["Center"].Should().BeOfType<Position>().Subject;
        center.X.Should().BeApproximately(120.0, 0.75);
        center.Y.Should().BeApproximately(115.0, 0.75);
        Convert.ToDouble(result.OutputData["Radius"]).Should().BeApproximately(40.0, 0.75);
    }

    [Theory]
    [InlineData("Dp", "NaN")]
    [InlineData("Param2", "Infinity")]
    [InlineData("MinRadius", -5)]
    public async Task ExecuteAsync_WithHoughCircleInvalidParameters_ShouldReturnInvalidParameterInsteadOfClamping(
        string paramName,
        object invalidValue)
    {
        var op = new Operator("circle-hough-invalid", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "HoughCircle", "enum"));
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        using var image = TestHelpers.CreateGrayShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("[InvalidParameter]");
    }

    [Fact]
    public async Task ExecuteAsync_WithCaliperFitV2OutOfRangeCaliperCount_ShouldReturnInvalidInputInsteadOfClamping()
    {
        var op = new Operator("circle-v2-unclamped", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CaliperFitV2", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", 20, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 80, "int"));
        op.AddParameter(TestHelpers.CreateParameter("NominalRadius", 50.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("CaliperCount", 1, "int"));

        using var image = TestHelpers.CreateGrayTestImage(200, 200, 0);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("[InvalidInput] CaliperFitV2:");
        result.OutputData!["StatusCode"].Should().Be("InvalidInput");
    }
}
