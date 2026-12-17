using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class HistogramEqualizationOperatorTests
{
    private readonly HistogramEqualizationOperator _operator;

    public HistogramEqualizationOperatorTests()
    {
        _operator = new HistogramEqualizationOperator(Substitute.For<ILogger<HistogramEqualizationOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeHistogramEqualization()
    {
        _operator.OperatorType.Should().Be(OperatorType.HistogramEqualization);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);

        var result = await _operator.ExecuteAsync(op, null);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        using var image = TestHelpers.CreateTestImage();

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Metadata_ShouldExpose_ReconciledHistogramParameters()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.HistogramEqualization)!;

        metadata.Parameters.Select(p => p.Name).Should().Contain(new[] { "TileGridSize", "ApplyToEachChannel" });
    }

    [Fact]
    public async Task ExecuteAsync_WithTileGridSizeAndApplyToEachChannel_ShouldMatchManualClaheReference()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CLAHE", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ClipLimit", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("TileGridSize", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ApplyToEachChannel", true, "bool"));

        using var image = CreateColorGradientImage();
        using var source = image.MatReadOnly.Clone();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["TileGridSize"].Should().Be(4);
        result.OutputData["ApplyToEachChannel"].Should().Be(true);

        using var output = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var actual = output.GetMat();
        using var expected = CreateManualPerChannelClaheReference(source, 2.0, 4);
        using var diff = new Mat();
        Cv2.Absdiff(actual, expected, diff);
        using var grayDiff = new Mat();
        Cv2.CvtColor(diff, grayDiff, ColorConversionCodes.BGR2GRAY);
        Cv2.CountNonZero(grayDiff).Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLegacyTileSizeAndSeededTileGridSize_ShouldPreferLegacyValue()
    {
        var op = new OperatorFactory().CreateOperator(OperatorType.HistogramEqualization, "hist", 0, 0);
        op.UpdateParameter("Method", "CLAHE");
        op.UpdateParameter("ClipLimit", 2.0);
        op.AddParameter(TestHelpers.CreateParameter("TileSize", 4, "int"));

        using var image = CreateColorGradientImage();
        using var source = image.MatReadOnly.Clone();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["TileGridSize"].Should().Be(4);

        using var output = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var actual = output.GetMat();
        using var expected = CreateManualLabClaheReference(source, 2.0, 4);
        using var diff = new Mat();
        Cv2.Absdiff(actual, expected, diff);
        using var grayDiff = new Mat();
        Cv2.CvtColor(diff, grayDiff, ColorConversionCodes.BGR2GRAY);
        Cv2.CountNonZero(grayDiff).Should().Be(0);
    }

    [Fact]
    public void ValidateParameters_WithOutOfRangeTileGridSize_ShouldReturnInvalid()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("TileGridSize", 0, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithLegacyTileSizeOnly_ShouldRemainValid()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("TileSize", 6, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Global", 4096)]
    [InlineData("CLAHE", 512)]
    public async Task ExecuteAsync_With16UNarrowBand1024Levels_ShouldPreserveFull16BitPrecisionAbove256Steps(
        string method,
        int minExpectedDistinctLevels)
    {
        var op = new Operator("hist16", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ClipLimit", 4.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("TileGridSize", 4, "int"));

        var mat = new Mat(64, 64, MatType.CV_16UC1);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                mat.Set(y, x, (ushort)(15000 + (y * mat.Cols) + x));
            }
        }

        using var input = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var actual = output.GetMat();
        actual.Type().Should().Be(MatType.CV_16UC1);

        var distinctValues = new HashSet<ushort>();
        for (var y = 0; y < actual.Rows; y++)
        {
            for (var x = 0; x < actual.Cols; x++)
            {
                distinctValues.Add(actual.At<ushort>(y, x));
            }
        }

        distinctValues.Count.Should().BeGreaterThanOrEqualTo(minExpectedDistinctLevels);
    }

    [Theory]
    [InlineData("Global")]
    [InlineData("CLAHE")]
    public async Task ExecuteAsync_WithFlatConstant8U16UAnd32FImages_ShouldRemainIdentityWithoutCollapsingToZero(string method)
    {
        var op = new Operator("hist_flat", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));

        // 1. CV_8UC1 flat 128
        using (var input8 = new ImageWrapper(new Mat(16, 16, MatType.CV_8UC1, Scalar.All(128))))
        {
            var res8 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input8));
            res8.IsSuccess.Should().BeTrue(res8.ErrorMessage);
            using var out8 = res8.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out8.GetMat().At<byte>(8, 8).Should().Be(128);
        }

        // 2. CV_16UC1 flat 42000
        using (var input16 = new ImageWrapper(new Mat(16, 16, MatType.CV_16UC1, Scalar.All(42000))))
        {
            var res16 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input16));
            res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
            using var out16 = res16.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out16.GetMat().At<ushort>(8, 8).Should().Be(42000);
        }

        // 3. CV_32FC1 flat 0.6f
        using (var input32 = new ImageWrapper(new Mat(16, 16, MatType.CV_32FC1, Scalar.All(0.6))))
        {
            var res32 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(input32));
            res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
            using var out32 = res32.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out32.GetMat().At<float>(8, 8).Should().BeApproximately(0.6f, 1e-6f);
        }
    }

    [Theory]
    [InlineData("Global", false)]
    [InlineData("CLAHE", false)]
    [InlineData("Global", true)]
    [InlineData("CLAHE", true)]
    public async Task ExecuteAsync_With16UC4And32FC4Images_ShouldPreserveFourChannelsBitDepthAndExactAlpha(
        string method,
        bool applyToEachChannel)
    {
        var op = new Operator("hist_4ch", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ClipLimit", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("TileGridSize", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ApplyToEachChannel", applyToEachChannel, "bool"));

        // 1. CV_16UC4
        var mat16 = new Mat(24, 32, MatType.CV_16UC4);
        for (var y = 0; y < mat16.Rows; y++)
        {
            for (var x = 0; x < mat16.Cols; x++)
            {
                var baseVal = (ushort)(10000 + (y * 400) + (x * 200));
                mat16.Set(y, x, new Vec4w(baseVal, (ushort)(baseVal + 1500), (ushort)(baseVal + 3000), 49321));
            }
        }

        using (var wrapper16 = new ImageWrapper(mat16))
        {
            var res16 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper16));
            res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
            res16.OutputData!["Channels"].Should().Be(4);
            using var out16 = res16.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var actual16 = out16.GetMat();
            actual16.Type().Should().Be(MatType.CV_16UC4);
            actual16.At<Vec4w>(10, 12).Item3.Should().Be(49321);
        }

        // 2. CV_32FC4
        var mat32 = new Mat(24, 32, MatType.CV_32FC4);
        for (var y = 0; y < mat32.Rows; y++)
        {
            for (var x = 0; x < mat32.Cols; x++)
            {
                var baseVal = 0.2f + (0.01f * y) + (0.008f * x);
                mat32.Set(y, x, new Vec4f(baseVal, baseVal + 0.05f, baseVal + 0.1f, 0.73f));
            }
        }

        using (var wrapper32 = new ImageWrapper(mat32))
        {
            var res32 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper32));
            res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
            res32.OutputData!["Channels"].Should().Be(4);
            using var out32 = res32.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var actual32 = out32.GetMat();
            actual32.Type().Should().Be(MatType.CV_32FC4);
            actual32.At<Vec4f>(10, 12).Item3.Should().BeApproximately(0.73f, 1e-6f);
        }
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloat32Input_ShouldFailClosed(float nonFiniteValue)
    {
        var op = new Operator("hist_nan", OperatorType.HistogramEqualization, 0, 0);
        var mat = new Mat(12, 12, MatType.CV_32FC1, Scalar.All(0.5));
        mat.Set(5, 5, nonFiniteValue);

        using var wrapper = new ImageWrapper(mat);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedDepthOrInvalidRuntimeParameters_ShouldFailClosed()
    {
        var validOp = new Operator("hist_64f", OperatorType.HistogramEqualization, 0, 0);
        using (var wrapper64F = new ImageWrapper(new Mat(12, 12, MatType.CV_64FC1, Scalar.All(0.5))))
        {
            var res64F = await _operator.ExecuteAsync(validOp, TestHelpers.CreateImageInputs(wrapper64F));
            res64F.IsSuccess.Should().BeFalse();
        }

        var invalidOp = new Operator("hist_bad_param", OperatorType.HistogramEqualization, 0, 0);
        invalidOp.AddParameter(TestHelpers.CreateParameter("TileGridSize", 0, "int"));
        using (var wrapper8U = TestHelpers.CreateTestImage())
        {
            var resInvalid = await _operator.ExecuteAsync(invalidOp, TestHelpers.CreateImageInputs(wrapper8U));
            resInvalid.IsSuccess.Should().BeFalse();
        }
    }

    private static ImageWrapper CreateColorGradientImage()
    {
        var mat = new Mat(48, 64, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                mat.Set(y, x, new Vec3b(
                    (byte)((x * 255) / mat.Cols),
                    (byte)((y * 255) / mat.Rows),
                    (byte)(((x * 2 + y) * 255) / (mat.Rows + mat.Cols * 2))));
            }
        }

        return new ImageWrapper(mat);
    }

    private static Mat CreateManualPerChannelClaheReference(Mat src, double clipLimit, int tileGridSize)
    {
        using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tileGridSize, tileGridSize));
        Cv2.Split(src, out var channels);
        var processed = new Mat[channels.Length];

        try
        {
            for (var i = 0; i < channels.Length; i++)
            {
                processed[i] = new Mat();
                clahe.Apply(channels[i], processed[i]);
            }

            var result = new Mat();
            Cv2.Merge(processed, result);
            return result;
        }
        finally
        {
            foreach (var mat in channels)
            {
                mat.Dispose();
            }

            foreach (var mat in processed)
            {
                mat?.Dispose();
            }
        }
    }

    private static Mat CreateManualLabClaheReference(Mat src, double clipLimit, int tileGridSize)
    {
        using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tileGridSize, tileGridSize));
        using var lab = new Mat();
        Cv2.CvtColor(src, lab, ColorConversionCodes.BGR2Lab);
        Cv2.Split(lab, out var channels);

        try
        {
            using var enhanced = new Mat();
            clahe.Apply(channels[0], enhanced);
            channels[0].Dispose();
            channels[0] = enhanced.Clone();

            using var merged = new Mat();
            Cv2.Merge(channels, merged);

            var result = new Mat();
            Cv2.CvtColor(merged, result, ColorConversionCodes.Lab2BGR);
            return result;
        }
        finally
        {
            foreach (var mat in channels)
            {
                mat.Dispose();
            }
        }
    }
}
