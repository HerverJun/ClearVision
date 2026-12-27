using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime.Tensors;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class EdgeDetectionOperatorTests
{
    private readonly CannyEdgeOperator _operator =
        new(Substitute.For<ILogger<CannyEdgeOperator>>());

    [Fact]
    public void OperatorType_ShouldMapToEdgeDetection()
    {
        _operator.OperatorType.Should().Be(OperatorType.EdgeDetection);
    }

    [Fact]
    public async Task ExecuteAsync_WithShapeImage_ShouldReturnEdgeOutputs()
    {
        using var image = TestHelpers.CreateShapeTestImage();
        var result = await _operator.ExecuteAsync(CreateOperator(), TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Edges");
        result.OutputData!["Edges"].Should().BeOfType<byte[]>();
        result.OutputData["AutoThreshold"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraImage_ShouldConvertToGrayAndReturnEdgeOutputs()
    {
        using var image = CreateBgraShapeImage();
        var result = await _operator.ExecuteAsync(CreateOperator(), TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Edges");
        result.OutputData!["Edges"].Should().BeOfType<byte[]>();
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedChannelCount_ShouldReturnClearFailure()
    {
        using var image = CreateTwoChannelImage();
        var result = await _operator.ExecuteAsync(CreateOperator(), TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Unsupported image channel count");
    }

    [Fact]
    public async Task ExecuteAsync_WithAutoThreshold_ShouldExposeThresholdsUsed()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("AutoThreshold", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThresholdSigma", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("GaussianKernelSize", 4, "int"));

        using var image = TestHelpers.CreateGradientTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToBoolean(result.OutputData!["AutoThreshold"]).Should().BeTrue();
        Convert.ToDouble(result.OutputData["Threshold2Used"])
            .Should().BeGreaterThan(Convert.ToDouble(result.OutputData["Threshold1Used"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithGradientPercentileAutoThreshold_ShouldExposeEdgeDensity()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("AutoThreshold", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThresholdStrategy", "GradientPercentile", "string"));

        using var image = TestHelpers.CreateShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["AutoThresholdStrategy"].Should().Be("GradientPercentile");
        Convert.ToDouble(result.OutputData["Threshold2Used"])
            .Should().BeGreaterThan(Convert.ToDouble(result.OutputData["Threshold1Used"]));
        Convert.ToDouble(result.OutputData["EdgePixelRatio"]).Should().BeGreaterThan(0.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowContrastNoisyRectangle_ShouldKeepSparseUsableEdges()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Threshold1", 6.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold2", 12.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnableGaussianBlur", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("GaussianKernelSize", 7, "int"));

        using var image = CreateLowContrastNoisyRectangleImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var edgeDensity = Convert.ToDouble(result.OutputData!["EdgePixelRatio"]);
        edgeDensity.Should().BeGreaterThan(0.003);
        edgeDensity.Should().BeLessThan(0.08);
        Convert.ToDouble(result.OutputData["Threshold2Used"])
            .Should().BeGreaterThan(Convert.ToDouble(result.OutputData["Threshold1Used"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithoutImage_ShouldReturnFailure()
    {
        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("Canny")]
    [InlineData("Sobel")]
    [InlineData("Scharr")]
    [InlineData("Laplacian")]
    public async Task ExecuteAsync_With16BitSub8BitLsbStep_ShouldPreserveGradientPrecisionEndToEnd(string method)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EnableGaussianBlur", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThreshold", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold1", 0.20, "double"));
        if (method == "Canny")
        {
            op.AddParameter(TestHelpers.CreateParameter("Threshold2", 0.45, "double"));
        }
        else
        {
            // 非 Canny 模式下注入隐藏脏参数验证运行期彻底物理隔离
            op.AddParameter(TestHelpers.CreateParameter("Threshold2", -999.0, "double"));
        }

        using var inputWrapper = Create16BitSubLsbStepImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(inputWrapper));
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().NotBeNull();
            result.OutputData!["Method"].Should().Be(method);
            var pngBytes = result.OutputData["Edges"].Should().BeOfType<byte[]>().Subject;
            pngBytes.Should().NotBeEmpty();

            var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var outMat = outWrapper.GetMat();
            outMat.Type().Should().Be(MatType.CV_8UC1);
            Cv2.CountNonZero(outMat).Should().BeGreaterThan(20);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloat32Image_ShouldFailClosed(float nonFiniteValue)
    {
        var mat = new Mat(24, 24, MatType.CV_32FC3, new Scalar(0.25, 0.25, 0.25));
        mat.Set(10, 10, new Vec3f(0.25f, nonFiniteValue, 0.25f));
        using var inputWrapper = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(CreateOperator(), TestHelpers.CreateImageInputs(inputWrapper));
        try
        {
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Theory]
    [InlineData("Sobel", "5")]
    [InlineData("Scharr", "99")]
    [InlineData("Laplacian", "3")]
    public async Task ExecuteAsync_WithFiniteFloat32BgraAndExtendedMethods_ShouldSucceedWithIsolatedDirtyParams(
        string method,
        string aperture)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThreshold", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThresholdStrategy", "OtsuGradient", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold1", "NaN", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold2", -500.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThresholdSigma", -10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ApertureSize", aperture, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeBinarizationThreshold", 99.0, "double"));

        var mat = new Mat(64, 64, MatType.CV_32FC4, new Scalar(0.15, 0.15, 0.15, 1.0));
        Cv2.Rectangle(mat, new Rect(16, 16, 32, 32), new Scalar(0.85, 0.85, 0.85, 1.0), -1);
        using var inputWrapper = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(inputWrapper));
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Method"].Should().Be(method);
            Convert.ToDouble(result.OutputData["EdgePixelRatio"]).Should().BeGreaterThan(0.0);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public void BuildOnnxEdgeInput_With16UAndFinite32F_ShouldNormalizeRgbChannelsAccurately()
    {
        using var bgr16 = new Mat(4, 4, MatType.CV_16UC3, new Scalar(13_107, 26_214, 52_428));
        var tensor16 = CannyEdgeOperator.BuildOnnxEdgeInput(bgr16, 4, 4);
        tensor16[0, 0, 0, 0].Should().BeApproximately(52_428f / 65_535f, 1e-4f);
        tensor16[0, 1, 0, 0].Should().BeApproximately(26_214f / 65_535f, 1e-4f);
        tensor16[0, 2, 0, 0].Should().BeApproximately(13_107f / 65_535f, 1e-4f);

        using var bgra32f = new Mat(4, 4, MatType.CV_32FC4, new Scalar(0.1, 0.4, 0.8, 0.5));
        var tensor32 = CannyEdgeOperator.BuildOnnxEdgeInput(bgra32f, 4, 4);
        tensor32[0, 0, 0, 0].Should().BeApproximately(0.8f, 1e-4f);
        tensor32[0, 1, 0, 0].Should().BeApproximately(0.4f, 1e-4f);
        tensor32[0, 2, 0, 0].Should().BeApproximately(0.1f, 1e-4f);
    }

    private static Operator CreateOperator()
    {
        return new Operator("EdgeDetection", OperatorType.EdgeDetection, 0, 0);
    }

    private static ImageWrapper CreateBgraShapeImage()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC4, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 40, 40), new Scalar(255, 255, 255, 255), -1);
        Cv2.Circle(mat, new Point(85, 75), 18, new Scalar(180, 180, 180, 255), -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTwoChannelImage()
    {
        var mat = new Mat(32, 32, MatType.CV_8UC2, Scalar.All(128));
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateLowContrastNoisyRectangleImage()
    {
        var mat = new Mat(120, 180, MatType.CV_8UC1, Scalar.All(96));
        Cv2.Rectangle(mat, new Rect(45, 30, 90, 55), Scalar.All(112), -1);

        var rng = new Random(223);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var noise = rng.Next(-2, 3);
                var value = Math.Clamp(mat.At<byte>(y, x) + noise, 0, 255);
                mat.Set(y, x, (byte)value);
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper Create16BitSubLsbStepImage()
    {
        var mat = new Mat(48, 48, MatType.CV_16UC1);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                mat.Set(y, x, x < 24 ? (ushort)20_000 : (ushort)20_040);
            }
        }

        mat.Set(0, 0, (ushort)0);
        mat.Set(0, mat.Cols - 1, ushort.MaxValue);
        return new ImageWrapper(mat);
    }

    private static void DisposeOutputImages(Dictionary<string, object>? outputData)
    {
        if (outputData is null)
        {
            return;
        }

        foreach (var value in outputData.Values)
        {
            if (value is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_OtsuGradientOnLowContrastStepEdge_ShouldDenormalizeAndDetectEdges()
    {
        var op = new Operator("edge_otsu_low_contrast", OperatorType.EdgeDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "Canny", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThreshold", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AutoThresholdStrategy", "OtsuGradient", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("EnableGaussianBlur", false, "bool"));

        // Low-contrast 8-bit step (100 -> 115): Sobel magnitude is ~60, previously MinMax-stretched Otsu returned high~147 > 60 -> 0 edges!
        using var img = new Mat(80, 80, MatType.CV_8UC1, Scalar.All(100));
        using (var right = new Mat(img, new Rect(40, 0, 40, 80)))
        {
            right.SetTo(Scalar.All(115));
        }

        using var wrapper = new ImageWrapper(img.Clone());
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            Convert.ToDouble(result.OutputData!["EdgePixelRatio"]).Should().BeGreaterThan(0.005);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public void EdgeOutputToProbabilityMap_WithMixedLogitsAndNonFiniteValues_ShouldKeepInvalidPixelsZeroAfterSigmoid()
    {
        var tensor = new DenseTensor<float>(new[] { 1, 1, 1, 4 });
        tensor[0, 0, 0, 0] = -2f;
        tensor[0, 0, 0, 1] = float.NegativeInfinity;
        tensor[0, 0, 0, 2] = 2f;
        tensor[0, 0, 0, 3] = float.NaN;

        using var probMap = CannyEdgeOperator.EdgeOutputToProbabilityMap(tensor, 4, 1);
        probMap.At<float>(0, 0).Should().BeApproximately(1f / (1f + MathF.Exp(2f)), 1e-5f);
        probMap.At<float>(0, 1).Should().Be(0f);
        probMap.At<float>(0, 2).Should().BeApproximately(1f / (1f + MathF.Exp(-2f)), 1e-5f);
        probMap.At<float>(0, 3).Should().Be(0f);
    }
}
