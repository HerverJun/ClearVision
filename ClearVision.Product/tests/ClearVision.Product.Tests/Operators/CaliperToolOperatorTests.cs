using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CaliperToolOperatorTests
{
    private readonly CaliperToolOperator _operator;

    public CaliperToolOperatorTests()
    {
        _operator = new CaliperToolOperator(Substitute.For<ILogger<CaliperToolOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeCaliperTool()
    {
        Assert.Equal(OperatorType.CaliperTool, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithSimpleEdgeImage_ShouldReturnSuccess()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", false }
        });

        using var image = CreateCaliperImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Width"));
        Assert.True(result.OutputData.ContainsKey("PairCount"));
        Assert.True(result.OutputData.ContainsKey("StatusCode"));
    }

    [Fact]
    public async Task ExecuteAsync_WithSubpixelEnabled_ShouldReturnSuccess()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true }
        });

        using var image = CreateCaliperImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Width"));
        Assert.True(result.OutputData.ContainsKey("PairCount"));
    }

    [Fact]
    public async Task ExecuteAsync_WithSubpixelGradientMoment_ShouldReturnSuccess()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gradient_moment" }
        });

        using var image = CreateCaliperImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Width"));
        Assert.Equal("gradient_moment", result.OutputData["RequestedSubPixelMode"]);
        Assert.Equal("gradient_moment", result.OutputData["SubPixelMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithSubpixelZernike_ShouldReturnSuccess()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "zernike" }
        });

        using var image = CreateCaliperImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Width"));
        Assert.True(result.OutputData.ContainsKey("PairCount"));
        Assert.Equal("zernike", result.OutputData["RequestedSubPixelMode"]);
        Assert.Equal("gradient_moment", result.OutputData["SubPixelMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithEdgePairsMode_ShouldEmitPairStatistics()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "MeasureMode", "edge_pairs" },
            { "PairDirection", "any" },
            { "SubpixelAccuracy", false }
        });

        using var image = CreateCaliperImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("PairDistances"));
        Assert.True(result.OutputData.ContainsKey("AverageDistance"));
        Assert.True(result.OutputData.ContainsKey("DistanceStdDev"));

        var distances = Assert.IsType<List<double>>(result.OutputData["PairDistances"]);
        Assert.Single(distances);
        Assert.InRange(distances[0], 35.0, 45.0);

        var avg = Convert.ToDouble(result.OutputData["AverageDistance"]);
        Assert.InRange(avg, 35.0, 45.0);

        var stdDev = Convert.ToDouble(result.OutputData["DistanceStdDev"]);
        Assert.InRange(stdDev, 0.0, 1e-6);
    }

    [Fact]
    public void ValidateParameters_WithInvalidDirection_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Direction", "Diagonal" } });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WithInvalidIndustrialOptions_ShouldReturnInvalid()
    {
        var invalidWidthRange = CreateOperator(new Dictionary<string, object>
        {
            { "MinWidth", 80.0 },
            { "MaxWidth", 40.0 }
        });
        _operator.ValidateParameters(invalidWidthRange).IsValid.Should().BeFalse();

        var invalidPairSelect = CreateOperator(new Dictionary<string, object>
        {
            { "PairSelect", "UnknownMode" }
        });
        _operator.ValidateParameters(invalidPairSelect).IsValid.Should().BeFalse();

        var invalidEdgeSelect = CreateOperator(new Dictionary<string, object>
        {
            { "MeasureMode", "single_edge" },
            { "EdgeSelect", "UnknownMode" }
        });
        _operator.ValidateParameters(invalidEdgeSelect).IsValid.Should().BeFalse();

        var invalidSigma = CreateOperator(new Dictionary<string, object>
        {
            { "SubPixelMode", "gaussian_derivative" },
            { "SigmaPx", 0.1 }
        });
        _operator.ValidateParameters(invalidSigma).IsValid.Should().BeFalse();

        var invalidTrim = CreateOperator(new Dictionary<string, object>
        {
            { "ProjectionTrimRatio", 0.5 }
        });
        _operator.ValidateParameters(invalidTrim).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithIndustrialSubpixelStripe_ShouldMeetIndustrialTolerance()
    {
        const double expectedWidth = 40.0;
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "PairDirection", "positive_to_negative" },
            { "EdgeThreshold", 6.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true }
        });

        using var image = IndustrialMeasurementSceneFactory.CreateFilledVerticalStripeImage(
            width: 240,
            height: 120,
            leftX: 90.0,
            rightX: 130.0,
            topY: 12,
            bottomY: 108);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(60, 8, 120, 104);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var width = Convert.ToDouble(result.OutputData!["Width"]);
        var uncertainty = Convert.ToDouble(result.OutputData["UncertaintyPx"]);
        var distances = Assert.IsType<List<double>>(result.OutputData["PairDistances"]);
        var pairUncertainties = Assert.IsType<List<double>>(result.OutputData["PairUncertainties"]);

        width.Should().BeApproximately(expectedWidth, 0.15);
        distances.Should().ContainSingle();
        distances[0].Should().BeApproximately(expectedWidth, 0.15);
        pairUncertainties.Should().ContainSingle();
        pairUncertainties[0].Should().BeLessThan(0.15);
        uncertainty.Should().BeLessThan(0.15);
        Convert.ToDouble(result.OutputData["SamplePitchPx"]).Should().BeLessThan(0.2);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowContrastNoisyStripe_ShouldMeasureWidthWithinRelaxedTolerance()
    {
        const double expectedWidth = 40.0;
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "PairDirection", "positive_to_negative" },
            { "EdgeThreshold", 3.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true }
        });

        using var image = CreateLowContrastNoisyStripeImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(52, 16, 120, 88);

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["PairCount"]).Should().Be(1);
        Convert.ToDouble(result.OutputData["Width"]).Should().BeApproximately(expectedWidth, 0.75);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(1.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithGaussianDerivativeAtDefaultThreshold18_ShouldRecoverSubpixelWidth()
    {
        const double expectedWidth = 60.0;
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "PairDirection", "positive_to_negative" },
            { "EdgeThreshold", 18.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gaussian_derivative" },
            { "SigmaPx", 1.5 },
            { "PairSelect", "BestScore" }
        });

        using var image = IndustrialMeasurementSceneFactory.CreateFilledVerticalStripeImage(
            width: 240,
            height: 120,
            leftX: 88.25,
            rightX: 148.25,
            topY: 10,
            bottomY: 110,
            supersample: 16);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(40, 16, 160, 88);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["EdgeModel"].Should().Be("GaussianDerivative");
        Convert.ToDouble(result.OutputData["Width"]).Should().BeApproximately(expectedWidth, 0.15);
        double.IsFinite(Convert.ToDouble(result.OutputData["FitResidual"])).Should().BeTrue();
        var evidence = result.OutputData["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.Provenance.Should().Be(MeasurementEvidenceProvenance.StatisticalModel);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithGlareAndInternalScratch_UsingTrimmedProjectionAndBestScore_ShouldRecoverTrueWidth()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "PairDirection", "positive_to_negative" },
            { "EdgeThreshold", 18.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gaussian_derivative" },
            { "SigmaPx", 1.5 },
            { "ProjectionTrimRatio", 0.2 },
            { "PairSelect", "BestScore" },
            { "ExpectedWidth", 60.0 },
            { "MinWidth", 30.0 },
            { "MaxWidth", 90.0 }
        });

        using var image = CreateGlareAndScratchStripeImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(40, 16, 160, 88);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["PairCount"]).Should().Be(1);
        Convert.ToDouble(result.OutputData["Width"]).Should().BeApproximately(60.0, 0.6);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithSingleEdgeMode_ShouldReturnPrimaryEdgePosition()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "DarkToLight" },
            { "MeasureMode", "single_edge" },
            { "EdgeSelect", "First" },
            { "EdgeThreshold", 18.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gaussian_derivative" },
            { "SigmaPx", 1.2 }
        });

        using var image = CreateCaliperImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(40, 20, 140, 80);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["PairCount"]).Should().Be(0);
        Convert.ToInt32(result.OutputData["DetectedEdgeCount"]).Should().Be(1);
        // Stripe starts at x=90, ROI starts at x=40 => physical position along scan is ~50 px
        Convert.ToDouble(result.OutputData["EdgePosition"]).Should().BeApproximately(50.0, 1.0);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.0, 0.2)]
    [InlineData(10.0, 0.0)]
    public async Task ExecuteAsync_HorizontalFullWidthProjection_ShouldNotSampleOutsideRoiBottom(
        double projectionWidth,
        double trimRatio)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 18.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gaussian_derivative" },
            { "ProjectionWidth", projectionWidth },
            { "ProjectionTrimRatio", trimRatio }
        });

        // Uniform gray 40 inside ROI (10, 10, 100, 10), bright stripe 240 immediately outside at y = 20 (roi.Bottom)
        using var mat = new Mat(40, 140, MatType.CV_8UC1, Scalar.All(40));
        Cv2.Rectangle(mat, new Rect(40, 20, 30, 1), Scalar.All(240), -1);
        using var image = new ImageWrapper(mat.Clone());
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(10, 10, 100, 10);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["StatusCode"].Should().Be("NoFeature");
        Convert.ToInt32(result.OutputData["DetectedEdgeCount"]).Should().Be(0);
        Convert.ToInt32(result.OutputData["PairCount"]).Should().Be(0);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.0, 0.2)]
    [InlineData(10.0, 0.0)]
    public async Task ExecuteAsync_VerticalFullWidthProjection_ShouldNotSampleOutsideRoiRight(
        double projectionWidth,
        double trimRatio)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Vertical" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 18.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gaussian_derivative" },
            { "ProjectionWidth", projectionWidth },
            { "ProjectionTrimRatio", trimRatio }
        });

        // Uniform gray 40 inside ROI (10, 10, 10, 100), bright stripe 240 immediately outside at x = 20 (roi.Right)
        using var mat = new Mat(140, 40, MatType.CV_8UC1, Scalar.All(40));
        Cv2.Rectangle(mat, new Rect(20, 40, 1, 30), Scalar.All(240), -1);
        using var image = new ImageWrapper(mat.Clone());
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SearchRegion"] = new Rect(10, 10, 10, 100);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["StatusCode"].Should().Be("NoFeature");
        Convert.ToInt32(result.OutputData["DetectedEdgeCount"]).Should().Be(0);
        Convert.ToInt32(result.OutputData["PairCount"]).Should().Be(0);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("Caliper", OperatorType.CaliperTool, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateCaliperImage()
    {
        var mat = new Mat(120, 220, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(90, 10, 40, 100), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateGlareAndScratchStripeImage()
    {
        var mat = new Mat(120, 240, MatType.CV_8UC1, Scalar.All(55));
        // True stripe from x=88 to x=148 (width = 60)
        Cv2.Rectangle(mat, new Rect(88, 10, 60, 100), Scalar.All(165), -1);
        // Full-height internal dark scratch at x=112..115
        Cv2.Rectangle(mat, new Rect(112, 10, 3, 100), Scalar.All(85), -1);
        // Localized intense specular glare patch spanning ~25% of ROI height
        Cv2.Rectangle(mat, new Rect(60, 46, 42, 22), Scalar.All(252), -1);
        Cv2.GaussianBlur(mat, mat, new Size(3, 3), 0.7);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateLowContrastNoisyStripeImage()
    {
        var mat = new Mat(120, 220, MatType.CV_8UC1, Scalar.All(92));
        Cv2.Rectangle(mat, new Rect(90, 18, 40, 84), Scalar.All(112), -1);

        var rng = new Random(407);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var noise = rng.Next(-2, 3);
                var value = Math.Clamp(mat.At<byte>(y, x) + noise, 0, 255);
                mat.Set(y, x, (byte)value);
            }
        }

        using var color = new Mat();
        Cv2.CvtColor(mat, color, ColorConversionCodes.GRAY2BGR);
        return new ImageWrapper(color.Clone());
    }
}
