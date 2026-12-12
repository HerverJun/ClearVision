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
}
