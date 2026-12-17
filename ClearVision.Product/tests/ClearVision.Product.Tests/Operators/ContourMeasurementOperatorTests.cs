using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ContourMeasurementOperatorTests
{
    private readonly ContourMeasurementOperator _operator;

    public ContourMeasurementOperatorTests()
    {
        _operator = new ContourMeasurementOperator(Substitute.For<ILogger<ContourMeasurementOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeContourMeasurement()
    {
        _operator.OperatorType.Should().Be(OperatorType.ContourMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("contour", OperatorType.ContourMeasurement, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("contour", OperatorType.ContourMeasurement, 0, 0);
        using var image = TestHelpers.CreateShapeTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_WithGrayImage_ShouldReturnSuccess()
    {
        var op = new Operator("contour", OperatorType.ContourMeasurement, 0, 0);
        using var image = TestHelpers.CreateGrayShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("ContourCount");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("contour", OperatorType.ContourMeasurement, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithIndustrialRotatedRectangle_ShouldMeetIndustrialTolerance()
    {
        const double expectedArea = 88.0 * 46.0;
        var op = new Operator("contour", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 96.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 2000, "int"));

        using var image = IndustrialMeasurementSceneFactory.CreateFilledRotatedRectangleImage(
            width: 320,
            height: 240,
            center: new Point2d(160.0, 120.0),
            size: new Size2d(88.0, 46.0),
            angleDeg: 27.0,
            supersample: 16);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var measuredArea = Convert.ToDouble(result.OutputData!["Area"]);
        var areaRelativeError = Math.Abs(measuredArea - expectedArea) / expectedArea;
        areaRelativeError.Should().BeLessThan(0.015);
        Convert.ToDouble(result.OutputData["CenterX"]).Should().BeApproximately(160.0, 0.60);
        Convert.ToDouble(result.OutputData["CenterY"]).Should().BeApproximately(120.0, 0.60);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(0.20);
        Convert.ToInt32(result.OutputData["ContourPointCount"]).Should().BeGreaterThan(200);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithMinAreaGreaterThanMaxAreaOrInvalidEnum_ShouldFailClosed()
    {
        var badBoundsOp = new Operator("contour-bad-bounds", OperatorType.ContourMeasurement, 0, 0);
        badBoundsOp.AddParameter(TestHelpers.CreateParameter("MinArea", 5000, "int"));
        badBoundsOp.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));

        using var image1 = TestHelpers.CreateGrayShapeTestImage();
        var boundsResult = await _operator.ExecuteAsync(badBoundsOp, TestHelpers.CreateImageInputs(image1));
        boundsResult.IsSuccess.Should().BeFalse();
        boundsResult.ErrorMessage.Should().Contain("[InvalidParameter]");

        var badSortOp = new Operator("contour-bad-sort", OperatorType.ContourMeasurement, 0, 0);
        badSortOp.AddParameter(TestHelpers.CreateParameter("SortBy", "InvalidMetric", "enum"));

        using var image2 = TestHelpers.CreateGrayShapeTestImage();
        var sortResult = await _operator.ExecuteAsync(badSortOp, TestHelpers.CreateImageInputs(image2));
        sortResult.IsSuccess.Should().BeFalse();
        sortResult.ErrorMessage.Should().Contain("[InvalidParameter]");
    }

    [Theory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_8UC4")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16UC4")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_32FC3")]
    public async Task ExecuteAsync_Across8U16U32FAndBgra_ShouldMaintainConsistentPx2AreaAndBgr8Visualization(string targetFormat)
    {
        const double expectedArea = Math.PI * 42.0 * 42.0;
        var op = new Operator($"contour-{targetFormat}", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 80.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 500, "int"));

        using var base8U = new Mat(180, 200, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(base8U, new Point(100, 90), 42, new Scalar(130), -1);
        base8U.Set(90, 100, (byte)255);
        base8U.Set(85, 95, (byte)255);

        using var variantMat = ConvertFromGray8(base8U, targetFormat);
        using var wrapper = new ImageWrapper(variantMat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImage.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);

        var area = Convert.ToDouble(result.OutputData["Area"]);
        area.Should().BeApproximately(expectedArea, 180.0);
        Convert.ToDouble(result.OutputData["CenterX"]).Should().BeApproximately(100.0, 0.5);
        Convert.ToDouble(result.OutputData["CenterY"]).Should().BeApproximately(90.0, 0.5);
    }

    [Fact]
    public async Task ExecuteAsync_WithFlatConstantFullWhite16UAnd32F_ShouldMatch8UWithoutExplosionOrNaN()
    {
        var op = new Operator("contour-flat", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 100.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 100000, "int"));

        using var img8 = new ImageWrapper(new Mat(120, 150, MatType.CV_8UC1, new Scalar(255)));
        using var img16 = new ImageWrapper(new Mat(120, 150, MatType.CV_16UC1, new Scalar(65535)));
        using var img32 = new ImageWrapper(new Mat(120, 150, MatType.CV_32FC1, new Scalar(1.0)));

        var res8 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img8));
        var res16 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img16));
        var res32 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img32));

        res8.IsSuccess.Should().BeTrue(res8.ErrorMessage);
        res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
        res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);

        var area8 = Convert.ToDouble(res8.OutputData!["Area"]);
        var area16 = Convert.ToDouble(res16.OutputData!["Area"]);
        var area32 = Convert.ToDouble(res32.OutputData!["Area"]);

        double.IsFinite(area16).Should().BeTrue();
        double.IsFinite(area32).Should().BeTrue();
        area16.Should().BeApproximately(area8, 1e-6);
        area32.Should().BeApproximately(area8, 1e-6);

        (res8.OutputData["Image"] as ImageWrapper)?.Dispose();
        (res16.OutputData["Image"] as ImageWrapper)?.Dispose();
        (res32.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatPixels_ShouldFailClosed()
    {
        var op = new Operator("contour-nan", OperatorType.ContourMeasurement, 0, 0);
        using var nanMat = new Mat(80, 80, MatType.CV_32FC1, new Scalar(0.2));
        nanMat.Set(20, 30, float.NaN);
        using var wrapper = new ImageWrapper(nanMat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WhenNoValidContoursExist_ShouldOutputAlignedKeysAndBgr8Canvas()
    {
        var op = new Operator("contour-empty", OperatorType.ContourMeasurement, 0, 0);
        using var validShape = TestHelpers.CreateGrayShapeTestImage();
        var populatedResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(validShape));

        using var blankImage = new ImageWrapper(new Mat(120, 160, MatType.CV_16UC1, Scalar.Black));
        var emptyResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(blankImage));

        populatedResult.IsSuccess.Should().BeTrue(populatedResult.ErrorMessage);
        emptyResult.IsSuccess.Should().BeTrue(emptyResult.ErrorMessage);

        emptyResult.OutputData!.Keys.Should().BeEquivalentTo(populatedResult.OutputData!.Keys);
        emptyResult.OutputData["ContourCount"].Should().Be(0);
        emptyResult.OutputData["Area"].Should().Be(0.0);
        emptyResult.OutputData["TotalArea"].Should().Be(0.0);
        emptyResult.OutputData["Perimeter"].Should().Be(0.0);
        emptyResult.OutputData["CenterX"].Should().Be(0.0);
        emptyResult.OutputData["CenterY"].Should().Be(0.0);
        emptyResult.OutputData["StatusCode"].Should().Be("NoFeature");

        using var outImage = emptyResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImage.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
        (populatedResult.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitiveSortByPerimeter_ShouldSelectLongestPerimeterFirst()
    {
        using var mat = new Mat(220, 260, MatType.CV_8UC1, Scalar.Black);
        // Compact square: area ~ 40*40 = 1600, perimeter ~ 160
        Cv2.Rectangle(mat, new Rect(20, 20, 40, 40), Scalar.White, -1);
        // Long thin bar: area ~ 120*8 = 960 (< 1600), perimeter ~ 256 (> 160)
        Cv2.Rectangle(mat, new Rect(80, 120, 120, 8), Scalar.White, -1);

        var op = new Operator("contour-sort-perim", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SortBy", "perimeter", "enum"));

        using var wrapper = new ImageWrapper(mat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["ContourCount"]).Should().Be(2);
        Convert.ToDouble(result.OutputData["Perimeter"]).Should().BeGreaterThan(230.0);
        (result.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    private static Mat ConvertFromGray8(Mat gray8, string targetFormat)
    {
        switch (targetFormat)
        {
            case "CV_8UC1":
                return gray8.Clone();
            case "CV_8UC4":
            {
                var bgra8 = new Mat();
                Cv2.CvtColor(gray8, bgra8, ColorConversionCodes.GRAY2BGRA);
                return bgra8;
            }
            case "CV_16UC1":
            {
                var gray16 = new Mat();
                gray8.ConvertTo(gray16, MatType.CV_16UC1, 257.0);
                return gray16;
            }
            case "CV_16UC4":
            {
                using var gray16 = new Mat();
                gray8.ConvertTo(gray16, MatType.CV_16UC1, 257.0);
                var bgra16 = new Mat();
                Cv2.CvtColor(gray16, bgra16, ColorConversionCodes.GRAY2BGRA);
                return bgra16;
            }
            case "CV_32FC1":
            {
                var gray32 = new Mat();
                gray8.ConvertTo(gray32, MatType.CV_32FC1, 1.0 / 255.0);
                return gray32;
            }
            case "CV_32FC3":
            {
                using var gray32 = new Mat();
                gray8.ConvertTo(gray32, MatType.CV_32FC1, 1.0 / 255.0);
                var bgr32 = new Mat();
                Cv2.CvtColor(gray32, bgr32, ColorConversionCodes.GRAY2BGR);
                return bgr32;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(targetFormat), targetFormat, null);
        }
    }
}
