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
public class LineMeasurementOperatorTests
{
    private readonly LineMeasurementOperator _operator;

    public LineMeasurementOperatorTests()
    {
        _operator = new LineMeasurementOperator(Substitute.For<ILogger<LineMeasurementOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeLineMeasurement()
    {
        _operator.OperatorType.Should().Be(OperatorType.LineMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_WithHoughLines_ShouldReportLineDirectionInsteadOfNormalAngle()
    {
        var op = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "HoughLines", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 80, "int"));

        using var image = CreateHorizontalLineImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var angle = Convert.ToDouble(result.OutputData!["Angle"]);
        angle.Should().BeApproximately(0.0, 5.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithFitLine_ShouldEmitResidualDiagnostics()
    {
        var op = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "FitLine", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 50.0, "double"));

        using var image = CreateDiagonalLineImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("ResidualMean");
        result.OutputData.Should().ContainKey("ResidualMax");
        result.OutputData!["Line"].Should().BeOfType<LineData>();
        Convert.ToDouble(result.OutputData["ResidualMax"]).Should().BeLessThan(5.0);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldBeInvalid()
    {
        var op = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "Ransac", "enum"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static ImageWrapper CreateHorizontalLineImage()
    {
        var mat = new Mat(200, 240, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(20, 100), new Point(220, 100), Scalar.White, 3);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateDiagonalLineImage()
    {
        var mat = new Mat(220, 240, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(20, 180), new Point(220, 40), Scalar.White, 3);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateStepEdgeImage(int width, int height, double yIntercept, double slope)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var edgeY = yIntercept + (slope * x);
                var signedDist = y - edgeY;
                var intensity = Math.Clamp(128.0 + (signedDist * 110.0), 20.0, 235.0);
                mat.Set(y, x, (byte)Math.Round(intensity));
            }
        }

        return new ImageWrapper(mat);
    }

    [Fact]
    public async Task ExecuteAsync_WithIndustrialLineScene_ShouldMeetIndustrialTolerance()
    {
        var op = new Operator("line", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 160.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 70, "int"));

        var expectedStart = new Point2d(20.0, 100.0);
        var expectedEnd = new Point2d(220.0, 100.0);
        using var image = IndustrialMeasurementSceneFactory.CreateLineImage(
            width: 240,
            height: 220,
            start: expectedStart,
            end: expectedEnd,
            thicknessPx: 2.0);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var line = result.OutputData!["Line"].Should().BeOfType<LineData>().Subject;
        var expectedAngle = Math.Atan2(expectedEnd.Y - expectedStart.Y, expectedEnd.X - expectedStart.X) * 180.0 / Math.PI;
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(expectedAngle, 0.05);
        Convert.ToDouble(result.OutputData["ResidualMean"]).Should().BeLessThan(0.20);
        Convert.ToDouble(result.OutputData["ResidualMax"]).Should().BeLessThan(0.20);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.20);
        line.Length.Should().BeGreaterOrEqualTo(200.0f);
    }

    [Fact]
    public async Task ExecuteAsync_WithDefaultEdgeModel_ShouldPreserveLegacyContract()
    {
        var op = new Operator("line-legacy-default", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 120.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 60, "int"));

        using var image = CreateHorizontalLineImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["EdgeModel"].Should().Be("Legacy");
        var evidence = result.OutputData["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.SourceAlgorithm.Should().Be("ProbabilisticHough/L2");
        evidence.QualityFlags.Should().Contain("LegacyCompatibility");
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithGaussianDerivativeOnStripe_ShouldAchieveSubpixelAccuracyAndEmitDiagnostics()
    {
        var op = new Operator("line-gauss-stripe", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 160.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 70, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FitLoss", "Huber", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SigmaPx", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 18.0, "double"));

        var expectedStart = new Point2d(20.0, 92.5);
        var expectedEnd = new Point2d(220.0, 118.5);
        using var image = IndustrialMeasurementSceneFactory.CreateLineImage(
            width: 240,
            height: 220,
            start: expectedStart,
            end: expectedEnd,
            thicknessPx: 3.0);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var expectedAngle = Math.Atan2(expectedEnd.Y - expectedStart.Y, expectedEnd.X - expectedStart.X) * 180.0 / Math.PI;
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(expectedAngle, 0.15);
        Convert.ToDouble(result.OutputData["ResidualMean"]).Should().BeLessThan(0.25);
        result.OutputData["EdgeModel"].Should().Be("GaussianDerivative");
        Convert.ToInt32(result.OutputData["StripeSectionCount"]).Should().BeGreaterThan(0);
        Convert.ToDouble(result.OutputData["MeanEdgeLocalizationSigmaPx"]).Should().BeGreaterThan(0.0);
        var evidence = result.OutputData["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.SourceAlgorithm.Should().Be("ProbabilisticHough/Huber/GaussianDerivative");
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithGaussianDerivativeOnSingleStepEdge_ShouldRefineWithWelsch()
    {
        var op = new Operator("line-gauss-step", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 120.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FitLoss", "Welsch", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SigmaPx", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 20.0, "double"));

        const double slope = 0.12;
        using var image = CreateStepEdgeImage(width: 240, height: 200, yIntercept: 80.0, slope: slope);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var expectedAngle = Math.Atan2(slope, 1.0) * 180.0 / Math.PI;
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(expectedAngle, 0.25);
        Convert.ToDouble(result.OutputData["ResidualMean"]).Should().BeLessThan(0.25);
        Convert.ToInt32(result.OutputData["SingleEdgeSectionCount"]).Should().BeGreaterThan(0);
        result.OutputData["RefineAlgorithm"].ToString().Should().Contain("Welsch");
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Channels().Should().Be(3);
        outImg.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraFourChannelInput_ShouldConvertCleanlyAndOutputThreeChannelOverlay()
    {
        var op = new Operator("line-bgra", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 120.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 60, "int"));

        using var mat = new Mat(200, 240, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Line(mat, new Point(20, 100), new Point(220, 100), new Scalar(255, 255, 255, 255), 3);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(0.0, 2.0);
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Channels().Should().Be(3);
        outImg.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithOutOfRangeGaussianSigma_ShouldFailValidationInsteadOfClamping()
    {
        var op = new Operator("line-bad-sigma", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SigmaPx", 0.1, "double"));

        using var image = CreateHorizontalLineImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("SigmaPx");
    }

    [Fact]
    public async Task ExecuteAsync_WithBlankImage_ShouldFailCleanlyWithNoFeatureDiagnostics()
    {
        var op = new Operator("line-blank", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));

        using var blank = new ImageWrapper(new Mat(120, 120, MatType.CV_8UC1, Scalar.Black));
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(blank));

        result.IsSuccess.Should().BeFalse();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["StatusCode"].Should().Be("NoFeature");
        result.OutputData["EdgeModel"].Should().Be("GaussianDerivative");
        result.OutputData["DiagnosticsAvailable"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidEdgeModel_ShouldReturnFailure()
    {
        var op = new Operator("line-bad-model", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "InvalidModel", "enum"));

        using var image = CreateHorizontalLineImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("EdgeModel");
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_ShouldThrowOperationCanceledException()
    {
        var op = new Operator("line-cancel", OperatorType.LineMeasurement, 0, 0);
        using var image = CreateHorizontalLineImage();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(3, "Huber")]
    [InlineData(4, "L2")]
    public async Task ExecuteAsync_WithCv16SMultiChannel_ShouldMeasureLineAndEmitEvidence(int channels, string fitLoss)
    {
        var op = new Operator($"line-16s-c{channels}-{fitLoss}", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 120.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FitLoss", fitLoss, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SigmaPx", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 18.0, "double"));

        var matType = channels == 3 ? MatType.CV_16SC3 : MatType.CV_16SC4;
        using var mat = new Mat(200, 240, matType, new Scalar(-4000, -4000, -4000, 1000));
        Cv2.Line(mat, new Point(20, 100), new Point(220, 100), new Scalar(12000, 12000, 12000, 1000), 3);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(0.0, 2.0);
        var evidence = result.OutputData["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.SourceAlgorithm.Should().Be($"ProbabilisticHough/{fitLoss}/GaussianDerivative");
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        outImg.Dispose();
    }

    [Theory]
    [InlineData(3, "Huber")]
    [InlineData(4, "L2")]
    public async Task ExecuteAsync_WithCv64FMultiChannel_ShouldMeasureLineAndEmitEvidence(int channels, string fitLoss)
    {
        var op = new Operator($"line-64f-c{channels}-{fitLoss}", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 120.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FitLoss", fitLoss, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeModel", "GaussianDerivative", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SigmaPx", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 18.0, "double"));

        var matType = channels == 3 ? MatType.CV_64FC3 : MatType.CV_64FC4;
        using var mat = new Mat(200, 240, matType, new Scalar(-100.0, -100.0, -100.0, 1.0));
        Cv2.Line(mat, new Point(20, 100), new Point(220, 100), new Scalar(500.0, 500.0, 500.0, 1.0), 3);
        using var image = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(0.0, 2.0);
        var evidence = result.OutputData["MeasurementEvidence"].Should().BeOfType<MeasurementEvidence>().Subject;
        evidence.SourceAlgorithm.Should().Be($"ProbabilisticHough/{fitLoss}/GaussianDerivative");
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        outImg.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrDoubleInputs_ShouldRejectWithNonFiniteErrorCode()
    {
        var op = new Operator("line-nonfinite", OperatorType.LineMeasurement, 0, 0);

        using (var f32Nan = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0.0)))
        {
            f32Nan.Set(10, 10, float.NaN);
            using var img = new ImageWrapper(f32Nan);
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        using (var f64Inf = new Mat(64, 64, MatType.CV_64FC1, Scalar.All(0.0)))
        {
            f64Inf.Set(10, 10, double.PositiveInfinity);
            using var img = new ImageWrapper(f64Inf);
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedChannelsOrDepths_ShouldRejectByContract()
    {
        var op = new Operator("line-unsupported", OperatorType.LineMeasurement, 0, 0);

        using (var c2 = new ImageWrapper(new Mat(64, 64, MatType.CV_8UC2, Scalar.All(0))))
        {
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(c2));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }

        using (var s8 = new ImageWrapper(new Mat(64, 64, MatType.CV_8SC1, Scalar.All(0))))
        {
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(s8));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }

        using (var s32 = new ImageWrapper(new Mat(64, 64, MatType.CV_32SC1, Scalar.All(0))))
        {
            var res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(s32));
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPreparedParameterAndSpatialContextExtensionKeys_ShouldSucceed()
    {
        var op = new Operator("line-ext-keys", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "ProbabilisticHough", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinLength", 120.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 60, "int"));

        using var image = CreateHorizontalLineImage();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = image,
            ["Method"] = "ProbabilisticHough",
            ["FitLoss"] = "L2",
            ["__spatial_context__"] = new Dictionary<string, object> { ["FrameId"] = "cam0" }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(0.0, 2.0);
        inputs.Should().ContainKey("Image");
        inputs.Should().ContainKey("__spatial_context__");
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithWide20000PxCanvas_ShouldDetectAndDrawWithoutOverflow()
    {
        var op = new Operator("line-wide-20000", OperatorType.LineMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "HoughLines", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 500, "int"));

        using var mat = new Mat(80, 20000, MatType.CV_8UC1, Scalar.Black);
        using (var seg1 = mat.SubMat(new Rect(0, 0, 8000, 80)))
        {
            Cv2.Line(seg1, new Point(0, 40), new Point(7999, 40), Scalar.White, 3);
        }

        using (var seg2 = mat.SubMat(new Rect(8000, 0, 8000, 80)))
        {
            Cv2.Line(seg2, new Point(0, 40), new Point(7999, 40), Scalar.White, 3);
        }

        using (var seg3 = mat.SubMat(new Rect(16000, 0, 4000, 80)))
        {
            Cv2.Line(seg3, new Point(0, 40), new Point(3999, 40), Scalar.White, 3);
        }

        using var image = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Angle"]).Should().BeApproximately(0.0, 1.0);
        Convert.ToDouble(result.OutputData["Length"]).Should().BeGreaterThan(19000.0);
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.Width.Should().Be(20000);
        outImg.Height.Should().Be(80);
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        outImg.Dispose();
    }
}
