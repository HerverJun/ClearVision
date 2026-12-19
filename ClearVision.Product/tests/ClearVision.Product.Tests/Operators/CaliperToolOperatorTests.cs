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

    [Theory]
    [InlineData(16, 1, "gaussian_derivative")]
    [InlineData(16, 3, "gaussian_derivative")]
    [InlineData(16, 4, "gradient_centroid")]
    [InlineData(32, 1, "gaussian_derivative")]
    [InlineData(32, 3, "gradient_centroid")]
    [InlineData(32, 4, "gaussian_derivative")]
    public async Task ExecuteAsync_With16UAnd32FGrayscaleBgrAndBgra_ShouldPreserveSubpixelPrecisionAndOutputBgr8Canvas(
        int bitDepth,
        int channels,
        string subPixelMode)
    {
        const double leftEdgeX = 72.25;
        const double rightEdgeX = 126.75;
        const double expectedWidth = rightEdgeX - leftEdgeX; // 54.5 px

        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "PairDirection", "positive_to_negative" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", subPixelMode },
            { "SigmaPx", 1.3 }
        });

        using var highDepthMat = CreateContinuousSubpixelStripeMat(
            width: 220,
            height: 96,
            leftX: leftEdgeX,
            rightX: rightEdgeX,
            bitDepth: bitDepth,
            channels: channels);
        using var wrapper = new ImageWrapper(highDepthMat.Clone());
        var inputs = TestHelpers.CreateImageInputs(wrapper);
        inputs["SearchRegion"] = new Rect(30, 12, 160, 72);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        Convert.ToInt32(result.OutputData!["PairCount"]).Should().Be(1);
        var widthTolerance = subPixelMode == "gaussian_derivative" ? 0.15 : 0.55;
        Convert.ToDouble(result.OutputData["Width"]).Should().BeApproximately(expectedWidth, widthTolerance);
        double.IsFinite(Convert.ToDouble(result.OutputData["EdgePosition"])).Should().BeTrue();
        using var vis = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32OrUnsupportedLayouts_IncludingLowercaseImageKey_ShouldFailClosedWithContractCode()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "EdgeThreshold", 12.0 }
        });

        // 1. CV_32FC1 NaN / Infinity 拦截
        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            using var floatMat = new Mat(40, 80, MatType.CV_32FC1, new Scalar(0.4));
            floatMat.Set(20, 40, nonFinite);
            using var wrap = new ImageWrapper(floatMat.Clone());
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        // 2. 小写 "image" 端口键输入 2 通道 / CV_64F / 非有限 CV_32F 必须触发权威契约拦截，绝不绕过
        using (var c2Mat = new Mat(40, 80, MatType.CV_8UC2, new Scalar(20, 200)))
        using (var c2Wrap = new ImageWrapper(c2Mat.Clone()))
        {
            var c2Res = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = c2Wrap });
            c2Res.IsSuccess.Should().BeFalse();
            c2Res.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }

        using (var f64Mat = new Mat(40, 80, MatType.CV_64FC1, new Scalar(0.5)))
        using (var f64Wrap = new ImageWrapper(f64Mat.Clone()))
        {
            var f64Res = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = f64Wrap });
            f64Res.IsSuccess.Should().BeFalse();
            f64Res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }

        using (var lowerNanMat = new Mat(40, 80, MatType.CV_32FC3, new Scalar(0.2, 0.2, 0.2)))
        {
            lowerNanMat.Set(10, 10, new Vec3f(float.NaN, 0.2f, 0.2f));
            using var lowerNanWrap = new ImageWrapper(lowerNanMat.Clone());
            var lowerNanRes = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = lowerNanWrap });
            lowerNanRes.IsSuccess.Should().BeFalse();
            lowerNanRes.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        // 3. 小写 "image" 端口键输入合法 CV_16UC3 应正常规范化并测量成功
        using (var valid16C3 = CreateContinuousSubpixelStripeMat(180, 80, 60.0, 110.0, bitDepth: 16, channels: 3))
        using (var validWrap = new ImageWrapper(valid16C3.Clone()))
        {
            var okRes = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = validWrap });
            okRes.IsSuccess.Should().BeTrue(okRes.ErrorMessage);
            Convert.ToDouble(okRes.OutputData!["Width"]).Should().BeApproximately(50.0, 0.5);
            (okRes.OutputData["Image"] as ImageWrapper)?.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidOrOutOfBoundsSearchRegion_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "EdgeThreshold", 10.0 }
        });

        object[] invalidRegions =
        [
            new Rect(300, 10, 50, 40), // 完全越界（图宽 220）
            new Rect(10, 10, 0, 40),   // 零宽
            new Rect(219, 10, 30, 40), // 裁剪后仅剩 1 列像素，水平扫描跨度退化为 0 px
            new Dictionary<string, object> { ["X"] = 10, ["Y"] = 10, ["Width"] = -20, ["Height"] = 40 },
            new Dictionary<string, object> { ["X"] = true, ["Y"] = 10, ["Width"] = 50, ["Height"] = 40 },
            new Dictionary<string, object> { ["X"] = "1,00", ["Y"] = 10, ["Width"] = 50, ["Height"] = 40 },
            new Dictionary<string, object> { ["X"] = double.NaN, ["Y"] = 10, ["Width"] = 50, ["Height"] = 40 }
        ];

        foreach (var badRegion in invalidRegions)
        {
            using var image = CreateCaliperImage();
            var inputs = TestHelpers.CreateImageInputs(image);
            inputs["SearchRegion"] = badRegion;

            var result = await _operator.ExecuteAsync(op, inputs);
            result.IsSuccess.Should().BeFalse();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithDirtyHiddenConditionalParameters_ShouldPhysicallyIsolateAndSucceed()
    {
        // 1. Horizontal + edge_pairs + gradient_centroid：忽略脏 Angle、脏 EdgeSelect 与脏 SigmaPx
        var pairOpWithDirtyHidden = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Angle", "NaN" },
            { "MeasureMode", "edge_pairs" },
            { "EdgeSelect", "CORRUPTED_HIDDEN_EDGE_SELECT" },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gradient_centroid" },
            { "SigmaPx", -999.0 },
            { "EdgeThreshold", 10.0 }
        });

        using (var img1 = CreateCaliperImage())
        {
            var res1 = await _operator.ExecuteAsync(pairOpWithDirtyHidden, TestHelpers.CreateImageInputs(img1));
            res1.IsSuccess.Should().BeTrue(res1.ErrorMessage);
            Convert.ToDouble(res1.OutputData!["Width"]).Should().BeApproximately(40.0, 1.0);
            (res1.OutputData["Image"] as ImageWrapper)?.Dispose();
        }

        // 2. single_edge：忽略脏 MinWidth > MaxWidth、脏 PairSelect 与脏 PairDirection
        var singleOpWithDirtyHidden = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "DarkToLight" },
            { "MeasureMode", "single_edge" },
            { "EdgeSelect", "First" },
            { "PairDirection", "CORRUPTED_HIDDEN_PAIR_DIR" },
            { "PairSelect", "CORRUPTED_HIDDEN_PAIR_SELECT" },
            { "MinWidth", 900.0 },
            { "MaxWidth", 10.0 },
            { "ExpectedWidth", "Infinity" },
            { "EdgeThreshold", 10.0 }
        });

        using (var img2 = CreateCaliperImage())
        {
            var res2 = await _operator.ExecuteAsync(singleOpWithDirtyHidden, TestHelpers.CreateImageInputs(img2));
            res2.IsSuccess.Should().BeTrue(res2.ErrorMessage);
            Convert.ToInt32(res2.OutputData!["PairCount"]).Should().Be(0);
            Convert.ToDouble(res2.OutputData["EdgePosition"]).Should().BeApproximately(90.0, 1.5);
            (res2.OutputData["Image"] as ImageWrapper)?.Dispose();
        }
    }

    private static Mat CreateContinuousSubpixelStripeMat(
        int width,
        int height,
        double leftX,
        double rightX,
        int bitDepth,
        int channels)
    {
        var matType = (bitDepth, channels) switch
        {
            (16, 1) => MatType.CV_16UC1,
            (16, 3) => MatType.CV_16UC3,
            (16, 4) => MatType.CV_16UC4,
            (32, 1) => MatType.CV_32FC1,
            (32, 3) => MatType.CV_32FC3,
            (32, 4) => MatType.CV_32FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(bitDepth))
        };

        var mat = new Mat(height, width, matType);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var leftStep = 0.5 * (1.0 + Math.Tanh((x - leftX) / 0.95));
                var rightStep = 0.5 * (1.0 - Math.Tanh((x - rightX) / 0.95));
                var unitIntensity = 0.12 + (0.76 * Math.Min(leftStep, rightStep));

                if (bitDepth == 16)
                {
                    var v16 = (ushort)Math.Clamp(Math.Round(unitIntensity * ushort.MaxValue), 0.0, ushort.MaxValue);
                    if (channels == 1)
                    {
                        mat.Set(y, x, v16);
                    }
                    else if (channels == 3)
                    {
                        mat.Set(y, x, new Vec3w(v16, v16, v16));
                    }
                    else
                    {
                        mat.Set(y, x, new Vec4w(v16, v16, v16, ushort.MaxValue));
                    }
                }
                else
                {
                    var v32 = (float)unitIntensity;
                    if (channels == 1)
                    {
                        mat.Set(y, x, v32);
                    }
                    else if (channels == 3)
                    {
                        mat.Set(y, x, new Vec3f(v32, v32, v32));
                    }
                    else
                    {
                        mat.Set(y, x, new Vec4f(v32, v32, v32, 1.0f));
                    }
                }
            }
        }

        return mat;
    }
}
