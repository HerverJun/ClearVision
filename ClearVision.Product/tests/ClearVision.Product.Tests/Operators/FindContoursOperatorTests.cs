using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class FindContoursOperatorTests
{
    private readonly FindContoursOperator _operator;

    public FindContoursOperatorTests()
    {
        _operator = new FindContoursOperator(Substitute.For<ILogger<FindContoursOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeContourDetection()
    {
        _operator.OperatorType.Should().Be(OperatorType.ContourDetection);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithGrayImage_ShouldReturnContourPointsAndHierarchy()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        using var mat = new Mat(120, 160, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 80, 60), Scalar.White, -1);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var contours = result.OutputData!["Contours"].Should().BeAssignableTo<IEnumerable<List<Position>>>().Subject.ToList();
        contours.Should().NotBeEmpty();
        contours[0].Count.Should().BeGreaterThan(3);
        result.OutputData.Should().ContainKey("Hierarchy");
        result.OutputData.Should().ContainKey("ContourSummaries");
    }

    [Fact]
    public async Task ExecuteAsync_WithOtsuThresholdMode_ShouldExposeForegroundDiagnostics()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdMode", "Otsu", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));

        using var mat = new Mat(120, 160, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Rectangle(mat, new Rect(20, 20, 80, 60), new Scalar(255, 255, 255, 255), -1);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["ThresholdMode"].Should().Be("Otsu");
        Convert.ToDouble(result.OutputData["ForegroundRatio"]).Should().BeGreaterThan(0.0);
        var outputImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.MatReadOnly.Channels().Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithInputBinaryInverse_ShouldPreserveMaxValueRange()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdMode", "InputBinary", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ThresholdType", "BinaryInv", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MaxValue", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 1, "int"));

        using var mat = new Mat(20, 20, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(5, 5, 10, 10), new Scalar(1), -1);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["ForegroundPixelCount"]).Should().Be(300);
    }

    [Fact]
    public async Task ExecuteAsync_WithFilteredContours_ShouldRemapHierarchyIndices()
    {
        var op = new Operator("test", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "Tree", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 50, "int"));

        using var mat = new Mat(160, 160, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 100, 100), Scalar.White, -1);
        Cv2.Rectangle(mat, new Rect(50, 50, 40, 40), Scalar.Black, -1);
        Cv2.Rectangle(mat, new Rect(130, 20, 8, 8), Scalar.White, -1);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var contours = result.OutputData!["Contours"].Should().BeAssignableTo<IEnumerable<List<Position>>>().Subject.ToList();
        contours.Should().HaveCount(2);

        var hierarchy = result.OutputData["Hierarchy"]
            .Should().BeAssignableTo<IEnumerable<Dictionary<string, object>>>()
            .Subject
            .ToList();
        hierarchy.Should().HaveCount(2);

        foreach (var item in hierarchy)
        {
            foreach (var key in new[] { "Next", "Previous", "Child", "Parent" })
            {
                var index = Convert.ToInt32(item[key]);
                (index == -1 || (index >= 0 && index < contours.Count)).Should().BeTrue();
            }
        }

        hierarchy.Should().Contain(item => Convert.ToInt32(item["Child"]) == 1);
        hierarchy.Should().Contain(item => Convert.ToInt32(item["Parent"]) == 0);
    }

    [Theory]
    [InlineData("AdaptiveMean")]
    [InlineData("AdaptiveGaussian")]
    public async Task ExecuteAsync_WithAdaptiveModesAndIgnoredInvalidThreshold_ShouldExtractContoursAndSerializeCleanly(string adaptiveMode)
    {
        var op = new Operator("contours-adaptive", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdMode", adaptiveMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("AdaptiveBlockSize", 21, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AdaptiveC", -10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", "NaN", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));

        using var mat = new Mat(140, 180, MatType.CV_8UC4, new Scalar(20, 20, 20, 255));
        Cv2.Rectangle(mat, new Rect(50, 40, 40, 40), new Scalar(230, 230, 230, 255), -1);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImage.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
        Convert.ToInt32(result.OutputData["ContourCount"]).Should().BeGreaterThanOrEqualTo(1);
        double.IsFinite(Convert.ToDouble(result.OutputData["AppliedThreshold"])).Should().BeTrue();

        var jsonSafePayload = result.OutputData
            .Where(kvp => kvp.Key != "Image")
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var act = () => JsonSerializer.Serialize(jsonSafePayload);
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ExecuteAsync_WithSinglePixelLineDegenerateContour_ShouldComputeNonOriginCentroid()
    {
        var op = new Operator("contours-degenerate-line", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 5000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("DrawContours", true, "bool"));

        using var mat = new Mat(140, 180, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(mat, new Point(30, 70), new Point(110, 70), Scalar.White, 1);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        Convert.ToInt32(result.OutputData["ContourCount"]).Should().Be(1);

        var summaries = result.OutputData["ContourSummaries"]
            .Should().BeAssignableTo<IEnumerable<Dictionary<string, object>>>().Subject.ToList();
        summaries.Should().ContainSingle();
        Convert.ToDouble(summaries[0]["Area"]).Should().Be(0.0);
        Convert.ToDouble(summaries[0]["CenterX"]).Should().BeApproximately(70.0, 0.5);
        Convert.ToDouble(summaries[0]["CenterY"]).Should().BeApproximately(70.0, 0.5);
        outImage.MatReadOnly.At<Vec3b>(70, 70).Item2.Should().Be(255);
    }

    [Fact]
    public async Task ExecuteAsync_With16BitUnsignedImage_ShouldQuantizeAndReturn8BitBgrVisualization()
    {
        var op = new Operator("contours-16u", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdMode", "Otsu", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("AdaptiveBlockSize", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 200, "int"));

        using var mat16 = new Mat(120, 160, MatType.CV_16UC1, new Scalar(1000));
        Cv2.Rectangle(mat16, new Rect(30, 25, 60, 50), new Scalar(52000), -1);
        using var image = new ImageWrapper(mat16.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImage.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
        Convert.ToInt32(result.OutputData["ContourCount"]).Should().Be(1);
    }

    [Theory]
    [InlineData("AdaptiveMean", "AdaptiveBlockSize", 4)]
    [InlineData("AdaptiveGaussian", "AdaptiveC", "Infinity")]
    [InlineData("Manual", "Threshold", "NaN")]
    [InlineData("Manual", "MaxValue", "NaN")]
    [InlineData("Manual", "Mode", "flooded")]
    [InlineData("Manual", "MinArea", 500000)]
    public async Task ExecuteAsync_WithInvalidParameters_ShouldReturnInvalidParameterFailure(
        string thresholdMode,
        string paramName,
        object invalidValue)
    {
        var op = new Operator("contours-invalid-exec", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdMode", thresholdMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        using var mat = new Mat(64, 64, MatType.CV_8UC1, Scalar.Black);
        using var image = new ImageWrapper(mat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("[InvalidParameter]");
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledException()
    {
        var op = new Operator("contours-cancel", OperatorType.ContourDetection, 0, 0);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await _operator.ExecuteAsync(op, null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("Binary")]
    [InlineData("BinaryInv")]
    public async Task ExecuteAsync_OtsuOnConstantNonZeroFlatImage_ShouldReturnZeroContours(string thresholdType)
    {
        var op = new Operator($"contours-otsu-flat-{thresholdType}", OperatorType.ContourDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ThresholdMode", "Otsu", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ThresholdType", thresholdType, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "double"));

        using var flat = new Mat(80, 80, MatType.CV_8UC1, Scalar.All(128));
        using var wrapper = new ImageWrapper(flat.Clone());
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["ContourCount"]).Should().Be(0);
    }
}
