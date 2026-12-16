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
public class AngleMeasurementOperatorTests
{
    private readonly AngleMeasurementOperator _operator;

    public AngleMeasurementOperatorTests()
    {
        _operator = new AngleMeasurementOperator(Substitute.For<ILogger<AngleMeasurementOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeAngleMeasurement()
    {
        _operator.OperatorType.Should().Be(OperatorType.AngleMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("StatusCode");
        result.OutputData!["StatusCode"].Should().Be("OK");
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithDegenerateArm_ShouldReturnFailure()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Point1X", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Point1Y", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Point2X", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Point2Y", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Point3X", 120, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Point3Y", 50, "int"));

        using var image = TestHelpers.CreateTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("DegenerateGeometry");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithSubpixelPointInputs_ShouldReachIndustrialPrecision()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Unit", "Degree", "string"));
        using var image = TestHelpers.CreateTestImage(width: 160, height: 120);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Point1"] = new Position(0.25, 0.25);
        inputs["Point2"] = new Position(10.25, 10.25);
        inputs["Point3"] = new Position(20.25, 10.25);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(135.0, 1e-6);
        result.OutputData["InputMode"].Should().Be("ThreePointsInput");
        Convert.ToDouble(result.OutputData["UncertaintyDeg"]).Should().BeLessThan(0.6);
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithIntegerPositionInputs_ShouldPreserveLegacyPositionUncertainty()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Unit", "Degree", "string"));
        using var image = TestHelpers.CreateTestImage(width: 160, height: 120);
        var inputs = TestHelpers.CreateImageInputs(image);
        var point1 = new Position(0, 0);
        var vertex = new Position(10, 0);
        var point3 = new Position(20, 10);
        inputs["Point1"] = point1;
        inputs["Point2"] = vertex;
        inputs["Point3"] = point3;
        const double positionSigmaPx = 0.05;
        var firstArmLength = 10.0;
        var secondArmLength = Math.Sqrt(200.0);
        var armSigma = Math.Sqrt(2.0 * positionSigmaPx * positionSigmaPx);
        var expectedUncertaintyDeg = Math.Sqrt(
            Math.Pow(armSigma / firstArmLength, 2) +
            Math.Pow(armSigma / secondArmLength, 2)) * 180.0 / Math.PI;

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(135.0, 1e-6);
        Convert.ToDouble(result.OutputData["UncertaintyDeg"])
            .Should().BeApproximately(expectedUncertaintyDeg, 1e-9);
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithLineInputs_ShouldPreserveSubpixelLineAngle()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Unit", "Degree", "string"));
        using var image = TestHelpers.CreateTestImage(width: 160, height: 120);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(20.25f, 50.0f, 80.25f, 50.0f);
        inputs["Line2"] = new LineData(50.5f, 50.0f, 80.5f, 80.0f);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(45.0, 1e-6);
        result.OutputData["InputMode"].Should().Be("TwoLines");
        result.OutputData["Vertex"].Should().BeOfType<Position>();
        Convert.ToDouble(result.OutputData["UncertaintyDeg"]).Should().BeLessThan(0.25);
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithSingleSidedLineOrPartialPoints_ShouldFailClosed()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);

        using var img1 = TestHelpers.CreateTestImage(width: 128, height: 96);
        var singleLineInputs = TestHelpers.CreateImageInputs(img1);
        singleLineInputs["Line1"] = new LineData(10, 20, 80, 20);
        var singleLineResult = await _operator.ExecuteAsync(op, singleLineInputs);
        singleLineResult.IsSuccess.Should().BeFalse();

        using var img2 = TestHelpers.CreateTestImage(width: 128, height: 96);
        var partialPointsInputs = TestHelpers.CreateImageInputs(img2);
        partialPointsInputs["Point1"] = new Position(10, 10);
        partialPointsInputs["Point2"] = new Position(40, 40);
        var partialPointsResult = await _operator.ExecuteAsync(op, partialPointsInputs);
        partialPointsResult.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithParallelLines_AndFarOffscreenIntersection_ShouldRenderSafelyWithoutOverflow()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Unit", "Radian", "enum"));

        // 1. Parallel lines -> HasIntersection = false, Angle = 0 rad, finite midpoint Vertex
        using var parallelImg = TestHelpers.CreateTestImage(width: 200, height: 150);
        var parallelInputs = TestHelpers.CreateImageInputs(parallelImg);
        parallelInputs["Line1"] = new LineData(20, 40, 160, 40);
        parallelInputs["Line2"] = new LineData(20, 100, 160, 100);

        var parallelResult = await _operator.ExecuteAsync(op, parallelInputs);
        parallelResult.IsSuccess.Should().BeTrue(parallelResult.ErrorMessage);
        parallelResult.OutputData!["HasIntersection"].Should().Be(false);
        parallelResult.OutputData["InputMode"].Should().Be("TwoLinesNoIntersection");
        Convert.ToDouble(parallelResult.OutputData["Angle"]).Should().Be(0.0);
        Convert.ToDouble(parallelResult.OutputData["AngleDegrees"]).Should().Be(0.0);
        var parallelVertex = (Position)parallelResult.OutputData["Vertex"];
        double.IsFinite(parallelVertex.X).Should().BeTrue();
        double.IsFinite(parallelVertex.Y).Should().BeTrue();
        (parallelResult.OutputData["Image"] as IDisposable)?.Dispose();

        // 2. Near-parallel lines intersecting at X ~ 1e7 -> clipped dashed overlay without XY_SHIFT=16 overflow
        using var farImg = TestHelpers.CreateTestImage(width: 240, height: 180);
        var farInputs = TestHelpers.CreateImageInputs(farImg);
        farInputs["Line1"] = new Dictionary<string, object>
        {
            ["StartX"] = 20.0,
            ["StartY"] = 70.0,
            ["EndX"] = 200.0,
            ["EndY"] = 70.0
        };
        farInputs["Line2"] = new Dictionary<string, object>
        {
            ["StartX"] = 20.0,
            ["StartY"] = 80.0 - (20.0 * 1e-6),
            ["EndX"] = 200.0,
            ["EndY"] = 80.0 - (200.0 * 1e-6)
        };

        var farResult = await _operator.ExecuteAsync(op, farInputs);
        farResult.IsSuccess.Should().BeTrue(farResult.ErrorMessage);
        farResult.OutputData!["HasIntersection"].Should().Be(true);
        var farOutImg = (ImageWrapper)farResult.OutputData["Image"];
        try
        {
            farOutImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
            farOutImg.Width.Should().Be(240);
            farOutImg.Height.Should().Be(180);
        }
        finally
        {
            farOutImg.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16U_32F_AndBgraImages_ShouldOutputBgr8VisualizationAndRejectNonFiniteFloat()
    {
        var op = new Operator("angle", OperatorType.AngleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Unit", "Degree", "enum"));

        var testMatTypes = new[]
        {
            (MatType.CV_8UC1, new Scalar(120)),
            (MatType.CV_8UC4, new Scalar(40, 80, 120, 255)),
            (MatType.CV_16UC1, new Scalar(24000)),
            (MatType.CV_16UC3, new Scalar(12000, 24000, 36000)),
            (MatType.CV_32FC1, new Scalar(0.35)),
            (MatType.CV_32FC4, new Scalar(0.2, 0.4, 0.6, 1.0))
        };

        foreach (var (matType, fill) in testMatTypes)
        {
            using var rawMat = new Mat(120, 160, matType, fill);
            using var wrapper = new ImageWrapper(rawMat.Clone());
            var inputs = new Dictionary<string, object>
            {
                ["Image"] = wrapper.AddRef(),
                ["Line1"] = new LineData(20, 60, 140, 60),
                ["Line2"] = new LineData(80, 20, 80, 100)
            };

            var res = await _operator.ExecuteAsync(op, inputs);
            res.IsSuccess.Should().BeTrue($"MatType {matType} should be supported ({res.ErrorMessage})");
            Convert.ToDouble(res.OutputData!["Angle"]).Should().BeApproximately(90.0, 1e-6);
            Convert.ToDouble(res.OutputData["AngleRadians"]).Should().BeApproximately(Math.PI / 2.0, 1e-6);

            var outWrapper = (ImageWrapper)res.OutputData["Image"];
            try
            {
                outWrapper.GetMat().Type().Should().Be(MatType.CV_8UC3);
            }
            finally
            {
                outWrapper.Dispose();
            }
        }

        // Non-finite CV_32F image must fail closed via image contract / range check
        using var nanMat = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0.5));
        nanMat.Set(10, 10, float.NaN);
        using var nanWrapper = new ImageWrapper(nanMat.Clone());
        var nanResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = nanWrapper.AddRef()
        });
        nanResult.IsSuccess.Should().BeFalse();
    }
}
