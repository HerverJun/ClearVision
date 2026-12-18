using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class GeometricToleranceOperatorTests
{
    private readonly GeometricToleranceOperator _operator;

    public GeometricToleranceOperatorTests()
    {
        _operator = new GeometricToleranceOperator(Substitute.For<ILogger<GeometricToleranceOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeGeometricTolerance()
    {
        _operator.OperatorType.Should().Be(OperatorType.GeometricTolerance);
    }

    [Fact]
    public async Task ExecuteAsync_Parallelism_ShouldReturnDatumZoneDecision()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 1.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new LineData(10, 30, 180, 30),
            ["DatumA"] = new LineData(20, 80, 170, 80)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["MeasurementModel"].Should().Be("DatumZone2D");
        result.OutputData["Accepted"].Should().Be(true);
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_Position_ShouldUseDatumFrameAndNominalTarget()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "CircularZone", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(10, 5),
            ["DatumA"] = new LineData(0, 0, 20, 0),
            ["DatumB"] = new LineData(0, 0, 0, 20)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Accepted"].Should().Be(true);
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_Position_WithNonOrthogonalDatums_ShouldUseOrthogonalizedFrame()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "CircularZone", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(10, 5),
            ["DatumA"] = new LineData(0, 0, 20, 0),
            ["DatumB"] = new LineData(0, 0, 20, 20)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Accepted"].Should().Be(true);
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_Parallelism_WithSubpixelDeviation_ShouldReturnAnalyticZoneDeviation()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 0.10, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["StartX"] = 10.25,
                ["StartY"] = 30.10,
                ["EndX"] = 180.25,
                ["EndY"] = 30.18,
                ["UncertaintyPx"] = 0.05
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = 20.0,
                ["StartY"] = 80.0,
                ["EndX"] = 170.0,
                ["EndY"] = 80.0,
                ["UncertaintyPx"] = 0.05
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Accepted"].Should().Be(true);
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(0.08, 1e-6);
        Convert.ToDouble(result.OutputData["ToleranceMargin"]).Should().BeApproximately(0.02, 1e-6);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeGreaterThan(0.0).And.BeLessThan(0.2);
    }

    [Fact]
    public async Task ExecuteAsync_Position_WithSubpixelDatumFrame_ShouldReturnAnalyticDeviation()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 0.02, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "CircularZone", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["X"] = 10.003,
                ["Y"] = 5.004,
                ["UncertaintyPx"] = 0.05
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = 0.0,
                ["StartY"] = 0.0,
                ["EndX"] = 20.0,
                ["EndY"] = 0.0,
                ["UncertaintyPx"] = 0.05
            },
            ["DatumB"] = new Dictionary<string, object>
            {
                ["StartX"] = 0.0,
                ["StartY"] = 0.0,
                ["EndX"] = 0.0,
                ["EndY"] = 20.0,
                ["UncertaintyPx"] = 0.05
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Accepted"].Should().Be(true);
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(0.005, 1e-6);
        Convert.ToDouble(result.OutputData["ToleranceMargin"]).Should().BeApproximately(0.005, 1e-6);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeGreaterThan(0.0);
        Convert.ToDouble(result.OutputData["Confidence"]).Should().BeGreaterThan(0.5);
    }

    [Fact]
    public async Task ExecuteAsync_Position_Projected2D_ShouldUseAdditiveProjectedDeviation_NotCircularRadius()
    {
        var circularOp = new Operator("gtol-circ", OperatorType.GeometricTolerance, 0, 0);
        circularOp.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "string"));
        circularOp.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));
        circularOp.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "CircularZone", "string"));
        circularOp.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        circularOp.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        var projectedOp = new Operator("gtol-proj", OperatorType.GeometricTolerance, 0, 0);
        projectedOp.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "string"));
        projectedOp.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));
        projectedOp.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "Projected2D", "string"));
        projectedOp.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        projectedOp.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        var inputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(10.6, 5.6),
            ["DatumA"] = new LineData(0, 0, 20, 0),
            ["DatumB"] = new LineData(0, 0, 0, 20)
        };

        var circularResult = await _operator.ExecuteAsync(circularOp, inputs);
        var projectedResult = await _operator.ExecuteAsync(projectedOp, inputs);

        circularResult.IsSuccess.Should().BeTrue(circularResult.ErrorMessage);
        projectedResult.IsSuccess.Should().BeTrue(projectedResult.ErrorMessage);

        Convert.ToDouble(circularResult.OutputData!["ZoneDeviation"]).Should().BeApproximately(Math.Sqrt(0.72), 1e-6);
        Convert.ToDouble(projectedResult.OutputData!["ZoneDeviation"]).Should().BeApproximately(1.2, 1e-6);
        circularResult.OutputData!["Accepted"].Should().Be(true);
        projectedResult.OutputData!["Accepted"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_Parallelism_WithInvalidUncertaintyPx_ShouldIgnoreInvalidExternalValues()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 0.10, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["StartX"] = 10.25,
                ["StartY"] = 30.10,
                ["EndX"] = 180.25,
                ["EndY"] = 30.18,
                ["UncertaintyPx"] = 0.0
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = 20.0,
                ["StartY"] = 80.0,
                ["EndX"] = 170.0,
                ["EndY"] = 80.0,
                ["UncertaintyPx"] = -0.1
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["UncertaintyPx"]).Should().BeGreaterThan(0.0);
        Convert.ToDouble(result.OutputData["Confidence"]).Should().BeLessThan(1.0);
    }

    [Fact]
    public async Task ExecuteAsync_Parallelism_WithDegenerateLine_ShouldFail()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 1.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new LineData(10, 10, 10, 10),
            ["DatumA"] = new LineData(20, 80, 170, 80)
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("degenerate");
    }

    [Fact]
    public void ValidateParameters_WithInvalidToleranceType_ShouldReturnInvalid()
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Runout", "string"));
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("parallelism", "Parallelism")]
    [InlineData("  pArAlLeLiSm  ", "Parallelism")]
    [InlineData("perpendicularity", "Perpendicularity")]
    [InlineData("  PERPENDICULARITY  ", "Perpendicularity")]
    [InlineData("concentricity", "Concentricity")]
    [InlineData("  cOnCeNtRiCiTy  ", "Concentricity")]
    public async Task ExecuteAsync_WithCaseInsensitiveToleranceType_ShouldMatchValidationAndCanonicalOutput(
        string rawToleranceType,
        string expectedCanonical)
    {
        var op = new Operator("gtol", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", rawToleranceType, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 1.0, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();

        var inputs = expectedCanonical switch
        {
            "Parallelism" => new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new LineData(10, 30, 110, 30.4f),
                ["DatumA"] = new LineData(0, 0, 120, 0)
            },
            "Perpendicularity" => new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new LineData(50, 10, 50.3f, 110),
                ["DatumA"] = new LineData(0, 0, 120, 0)
            },
            _ => new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new CircleData(100.25f, 80.0f, 25f),
                ["DatumA"] = new CircleData(100.0f, 80.0f, 40f)
            }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["ToleranceType"].Should().Be(expectedCanonical);
        result.OutputData["EvaluationMode"].Should().Be("CircularZone");
        result.OutputData["Accepted"].Should().Be(true);
        double.IsFinite(Convert.ToDouble(result.OutputData["UncertaintyPx"])).Should().BeTrue();
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeGreaterThan(0.0);
    }

    [Theory]
    [InlineData("position", "circularzone", "CircularZone", 1.0, 0.0, true)]
    [InlineData("  pOsItIoN  ", "rectangularzone", "RectangularZone", 0.8, 0.2, true)]
    [InlineData("POSITION", "  pRoJeCtEd2d  ", "Projected2D", 1.4, -0.4, false)]
    public async Task ExecuteAsync_Position_WithCaseInsensitiveToleranceAndEvaluationMode_ShouldMatchExactZoneSemantics(
        string rawToleranceType,
        string rawEvaluationMode,
        string expectedCanonicalMode,
        double expectedDeviation,
        double expectedMargin,
        bool expectedAccepted)
    {
        var op = new Operator("gtol-case", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", rawToleranceType, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", rawEvaluationMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(10.6, 5.8),
            ["DatumA"] = new LineData(0, 0, 20, 0),
            ["DatumB"] = new LineData(0, 0, 0, 20)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["ToleranceType"].Should().Be("Position");
        result.OutputData["EvaluationMode"].Should().Be(expectedCanonicalMode);
        result.OutputData["Accepted"].Should().Be(expectedAccepted);
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(expectedDeviation, 1e-6);
        Convert.ToDouble(result.OutputData["ToleranceMargin"]).Should().BeApproximately(expectedMargin, 1e-6);
        double.IsFinite(Convert.ToDouble(result.OutputData["UncertaintyPx"])).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidEvaluationMode_ShouldFailConsistentlyWithValidation()
    {
        var op = new Operator("gtol-invalid-mode", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "position", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "SphericalZone", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(10.0, 5.0),
            ["DatumA"] = new LineData(0, 0, 20, 0),
            ["DatumB"] = new LineData(0, 0, 0, 20)
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Unsupported evaluation mode");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.5)]
    public async Task ExecuteAsync_PureGeometry_WithNonPositiveOrNonFiniteZoneSize_ShouldFailClosed(double invalidZoneSize)
    {
        var op = new Operator("gtol-bad-zone", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", invalidZoneSize, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new LineData(10, 30, 180, 30),
            ["DatumA"] = new LineData(20, 80, 170, 80)
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ZoneSize");

        var nanOp = new Operator("gtol-nan-zone", OperatorType.GeometricTolerance, 0, 0);
        nanOp.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "enum"));
        nanOp.AddParameter(TestHelpers.CreateParameter("ZoneSize", "NaN", "string"));
        _operator.ValidateParameters(nanOp).IsValid.Should().BeFalse();
        var nanRes = await _operator.ExecuteAsync(nanOp, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new LineData(10, 30, 180, 30),
            ["DatumA"] = new LineData(20, 80, 170, 80)
        });
        nanRes.IsSuccess.Should().BeFalse();
        nanRes.ErrorMessage.Should().Contain("ZoneSize");
    }

    [Fact]
    public async Task ExecuteAsync_PureGeometry_NonPositionMode_ShouldIsolateInvalidHiddenPositionParameters()
    {
        var op = new Operator("gtol-isolated", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Perpendicularity", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "InvalidHiddenMode", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("NominalX", "not-a-double", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NominalY", "NaN", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["StartX"] = 1e8 + 50.0,
                ["StartY"] = 1e8 + 10.0,
                ["EndX"] = 1e8 + 50.2,
                ["EndY"] = 1e8 + 110.0
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = 1e8 + 0.0,
                ["StartY"] = 1e8 + 0.0,
                ["EndX"] = 1e8 + 120.0,
                ["EndY"] = 1e8 + 0.0
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Accepted"].Should().Be(true);
        result.OutputData["EvaluationMode"].Should().Be("CircularZone");
        Convert.ToDouble(result.OutputData["ZoneDeviation"]).Should().BeApproximately(0.2, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_PureGeometry_PositionWithNearCollinearDatums_AndConcentricityWithZeroRadius_ShouldFailClosed()
    {
        var posOp = new Operator("gtol-collinear", OperatorType.GeometricTolerance, 0, 0);
        posOp.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "enum"));
        posOp.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));

        var posResult = await _operator.ExecuteAsync(posOp, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(100.0, 50.0),
            ["DatumA"] = new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 1000.0, ["EndY"] = 0.0 },
            ["DatumB"] = new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 5.0, ["EndX"] = 1000.0, ["EndY"] = 5.1 }
        });

        posResult.IsSuccess.Should().BeFalse();
        posResult.ErrorMessage.Should().ContainAny("parallel", "collinear");

        var concOp = new Operator("gtol-zero-radius", OperatorType.GeometricTolerance, 0, 0);
        concOp.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Concentricity", "enum"));
        concOp.AddParameter(TestHelpers.CreateParameter("ZoneSize", 2.0, "double"));

        var concResult = await _operator.ExecuteAsync(concOp, new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new CircleData(100.0f, 80.0f, 0.0f),
            ["DatumA"] = new CircleData(100.0f, 80.0f, 40.0f)
        });

        concResult.IsSuccess.Should().BeFalse();
        concResult.ErrorMessage.Should().ContainEquivalentOf("radius");
    }

    [Fact]
    public async Task ExecuteAsync_WithOptionalImageAcrossSupportedDepthsAndExtremeCoordinates_ShouldOutputBgr8CanvasAndClipSafely()
    {
        var op = new Operator("gtol-vis", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Position", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 0.02, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EvaluationMode", "CircularZone", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("NominalX", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NominalY", 5.0, "double"));

        var supportedTypes = new[]
        {
            MatType.CV_8UC1,
            MatType.CV_8UC3,
            MatType.CV_8UC4,
            MatType.CV_16UC1,
            MatType.CV_16UC3,
            MatType.CV_32FC1,
            MatType.CV_32FC3
        };

        foreach (var matType in supportedTypes)
        {
            using var srcMat = new Mat(128, 160, matType, new Scalar(64, 96, 128, 255));
            using var wrapper = new ImageWrapper(srcMat.Clone());

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = wrapper.AddRef(),
                ["FeaturePrimary"] = new Dictionary<string, object>
                {
                    ["X"] = 1e8 + 10.003,
                    ["Y"] = 1e8 + 5.004,
                    ["UncertaintyPx"] = 0.05
                },
                ["DatumA"] = new Dictionary<string, object>
                {
                    ["StartX"] = 1e8 + 0.0,
                    ["StartY"] = 1e8 + 0.0,
                    ["EndX"] = 1e8 + 200.0,
                    ["EndY"] = 1e8 + 0.0,
                    ["UncertaintyPx"] = 0.05
                },
                ["DatumB"] = new Dictionary<string, object>
                {
                    ["StartX"] = 1e8 + 0.0,
                    ["StartY"] = 1e8 + 0.0,
                    ["EndX"] = 1e8 + 0.0,
                    ["EndY"] = 1e8 + 200.0,
                    ["UncertaintyPx"] = 0.05
                }
            });

            result.IsSuccess.Should().BeTrue($"{matType}: {result.ErrorMessage}");
            Convert.ToDouble(result.OutputData!["ZoneDeviation"]).Should().BeApproximately(0.005, 1e-6);
            result.OutputData["Accepted"].Should().Be(true);

            var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            try
            {
                var outMat = outImg.GetMat();
                outMat.Type().Should().Be(MatType.CV_8UC3);
                outMat.Width.Should().Be(160);
                outMat.Height.Should().Be(128);
            }
            finally
            {
                outImg.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedOptionalImageDepthChannelsOrNonFiniteFloat_ShouldFailClosedWithContractCode()
    {
        var op = new Operator("gtol-img-reject", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 1.0, "double"));

        using var mat64F = new Mat(32, 32, MatType.CV_64FC1, new Scalar(0.5));
        using var wrap64F = new ImageWrapper(mat64F.Clone());
        var res64F = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrap64F.AddRef(),
            ["FeaturePrimary"] = new LineData(2, 10, 28, 10),
            ["DatumA"] = new LineData(2, 20, 28, 20)
        });
        res64F.IsSuccess.Should().BeFalse();
        res64F.ErrorMessage.Should().Contain(GeometricToleranceCore.FailureCodeDepthUnsupported);

        using var mat2Ch = new Mat(32, 32, MatType.CV_8UC2, new Scalar(10, 20));
        using var wrap2Ch = new ImageWrapper(mat2Ch.Clone());
        var res2Ch = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrap2Ch.AddRef(),
            ["FeaturePrimary"] = new LineData(2, 10, 28, 10),
            ["DatumA"] = new LineData(2, 20, 28, 20)
        });
        res2Ch.IsSuccess.Should().BeFalse();
        res2Ch.ErrorMessage.Should().Contain(GeometricToleranceCore.FailureCodeChannelsUnsupported);

        using var matNan = new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.25));
        matNan.Set(4, 4, float.NaN);
        using var wrapNan = new ImageWrapper(matNan.Clone());
        var resNan = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapNan.AddRef(),
            ["FeaturePrimary"] = new LineData(2, 10, 28, 10),
            ["DatumA"] = new LineData(2, 20, 28, 20)
        });
        resNan.IsSuccess.Should().BeFalse();
        resNan.ErrorMessage.Should().Contain(GeometricToleranceCore.FailureCodeNonFiniteInput);
    }
}
