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
public class WidthMeasurementOperatorTests
{
    private readonly WidthMeasurementOperator _operator;

    public WidthMeasurementOperatorTests()
    {
        _operator = new WidthMeasurementOperator(Substitute.For<ILogger<WidthMeasurementOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeWidthMeasurement()
    {
        _operator.OperatorType.Should().Be(OperatorType.WidthMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_WithManualLinesAndRealEdges_ShouldReturnExpectedWidth()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 20,
            ["MultiScanCount"] = 24,
            ["RobustMode"] = true,
            ["OutlierSigmaK"] = 3.0,
            ["MinValidSamples"] = 8
        });

        using var image = CreateEdgeWidthImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(48, 25, 48, 135);
        inputs["Line2"] = new LineData(102, 25, 102, 135);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 4.0);
        result.OutputData["SampleCount"].Should().Be(20);
        result.OutputData["MultiScanCount"].Should().Be(24);
    }

    [Fact]
    public async Task ExecuteAsync_WithCustomDirectionAndReversedLineOrder_ShouldMeasureWidthBidirectionally()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["Direction"] = "Custom",
            ["CustomAngle"] = 0.0,
            ["SampleCount"] = 20,
            ["MultiScanCount"] = 20,
            ["RobustMode"] = true
        });

        using var image = CreateEdgeWidthImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        // Line1 placed on the right (x=102), Line2 on the left (x=48) while CustomAngle=0 deg (+X)
        inputs["Line1"] = new LineData(102, 25, 102, 135);
        inputs["Line2"] = new LineData(48, 25, 48, 135);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 2.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutEdgeEvidence_ShouldReturnFailure()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 20,
            ["MultiScanCount"] = 20
        });

        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(20, 20, 20, 120);
        inputs["Line2"] = new LineData(40, 20, 40, 120);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("NoFeature");
    }

    [Fact]
    public void ValidateParameters_WithMultiScanLessThanSampleCount_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["SampleCount"] = 20,
            ["MultiScanCount"] = 12
        });

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithMultiScanLessThanSampleCount_ShouldReturnFailure()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 24,
            ["MultiScanCount"] = 16
        });

        using var image = CreateEdgeWidthImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(48, 25, 48, 135);
        inputs["Line2"] = new LineData(102, 25, 102, 135);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("MultiScanCount");
    }

    [Fact]
    public async Task ExecuteAsync_WithOnlySampleCount_ShouldInheritMultiScanCount()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 30
        });

        using var image = CreateEdgeWidthImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(48, 25, 48, 135);
        inputs["Line2"] = new LineData(102, 25, 102, 135);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["SampleCount"].Should().Be(30);
        result.OutputData["MultiScanCount"].Should().Be(30);
        Convert.ToInt32(result.OutputData["ExecutedScanCount"]).Should().Be(30);
    }

    [Fact]
    public async Task ExecuteAsync_WithAutoEdgeMode_ShouldDetectEdgesLyingOnDetectedLines()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "AutoEdge",
            ["SampleCount"] = 24,
            ["MultiScanCount"] = 24,
            ["RobustMode"] = true
        });

        using var image = CreateEdgeWidthImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 2.0);
        Convert.ToDouble(result.OutputData["ValidSampleRate"]).Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task ExecuteAsync_WithInternalScratchStripe_ShouldMeasureOuterWidthNotScratchGap()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 20,
            ["MultiScanCount"] = 24,
            ["RobustMode"] = true
        });

        using var mat = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(50, 20, 50, 130), Scalar.White, -1);
        Cv2.Rectangle(mat, new Rect(73, 20, 4, 130), new Scalar(80, 80, 80), -1);

        using var image = new ImageWrapper(mat.Clone());
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(50, 25, 50, 135);
        inputs["Line2"] = new LineData(100, 25, 100, 135);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 2.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLocalizedProtrusionOutlier_ShouldRejectOutlierAndReflectValidSampleRate()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 24,
            ["MultiScanCount"] = 24,
            ["RobustMode"] = true,
            ["OutlierSigmaK"] = 3.0
        });

        using var mat = new Mat(180, 200, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(50, 20, 50, 130), Scalar.White, -1);
        // Protrusion covering ~35% of scanlines (42 px out of 120 px) so MAD == 0 and MeanAD previously failed
        Cv2.Rectangle(mat, new Rect(100, 60, 18, 42), Scalar.White, -1);

        using var image = new ImageWrapper(mat.Clone());
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(46, 25, 46, 145);
        inputs["Line2"] = new LineData(122, 25, 122, 145);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 1.5);
        Convert.ToDouble(result.OutputData["ValidSampleRate"]).Should().BeLessThan(0.80);
        Convert.ToInt32(result.OutputData["ValidSampleCount"]).Should().BeLessThan(20);
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraFourChannelImage_ShouldSucceed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 20,
            ["MultiScanCount"] = 20
        });

        using var mat = new Mat(180, 180, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Rectangle(mat, new Rect(50, 20, 50, 130), new Scalar(255, 255, 255, 255), -1);

        using var image = new ImageWrapper(mat.Clone());
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(48, 25, 48, 135);
        inputs["Line2"] = new LineData(102, 25, 102, 135);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 2.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithIndustrialManualLines_ShouldMeetIndustrialTolerance()
    {
        const double expectedWidth = 50.0;
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasureMode"] = "ManualLines",
            ["SampleCount"] = 32,
            ["MultiScanCount"] = 48,
            ["RobustMode"] = true,
            ["OutlierSigmaK"] = 3.0,
            ["MinValidSamples"] = 24
        });

        using var image = IndustrialMeasurementSceneFactory.CreateFilledVerticalStripeImage(
            width: 220,
            height: 180,
            leftX: 70.0,
            rightX: 120.0,
            topY: 18,
            bottomY: 162);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Line1"] = new LineData(68f, 20f, 68f, 160f);
        inputs["Line2"] = new LineData(122f, 20f, 122f, 160f);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(expectedWidth, 0.15);
        Convert.ToDouble(result.OutputData["MeanWidth"]).Should().BeApproximately(expectedWidth, 0.15);
        Convert.ToDouble(result.OutputData["P95Width"]).Should().BeLessThan(expectedWidth + 0.30);
        Convert.ToDouble(result.OutputData["StdDev"]).Should().BeLessThan(0.15);
        Convert.ToDouble(result.OutputData["ValidSampleRate"]).Should().BeGreaterThan(0.95);
        Convert.ToInt32(result.OutputData["ValidSampleCount"]).Should().BeGreaterOrEqualTo(24);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("Width", OperatorType.WidthMeasurement, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateEdgeWidthImage()
    {
        var mat = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(50, 20, 50, 130), Scalar.White, -1);
        return new ImageWrapper(mat);
    }
}
