// CodeRecognitionOperatorTests.cs
// CodeRecognitionOperatorTests测试
// 作者：蘅芜君

using System.Diagnostics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using ZXing;
using ZXing.QrCode;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality", Suites = "RecognitionRegression")]

public class CodeRecognitionOperatorTests
{
    private readonly CodeRecognitionOperator _operator;

    public CodeRecognitionOperatorTests()
    {
        _operator = new CodeRecognitionOperator(Substitute.For<ILogger<CodeRecognitionOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeCodeRecognition()
    {
        _operator.OperatorType.Should().Be(OperatorType.CodeRecognition);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_WithGrayImage_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.CodeRecognition, 0, 0);
        using var image = TestHelpers.CreateGrayTestImage(80, 80, 240);

        Cv2.Rectangle(image.GetMat(), new Rect(16, 16, 48, 48), Scalar.Black, 2);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("CodeCount");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithNonContinuousRoiQrImage_ShouldDecodeExactPayload()
    {
        const string payload = "ROI-NONCONTIG-QR";
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CodeType", "CodeType", string.Empty, "enum", "QR"));

        using var full = new Mat(320, 420, MatType.CV_8UC1, Scalar.All(255));
        var roiRect = new Rect(60, 40, 220, 220);
        using var roi = new Mat(full, roiRect);
        roi.IsContinuous().Should().BeFalse();

        DrawQrIntoMat8U(roi, payload);

        using var roiWrapper = new ImageWrapper(new Mat(full, roiRect));
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(roiWrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Text");
        result.OutputData!["Text"].Should().Be(payload);
        result.OutputData["CodeType"].Should().Be(BarcodeFormat.QR_CODE.ToString());
        result.OutputData["CodeCount"].Should().Be(1);
        result.OutputData["ResultCount"].Should().Be(1);
        using var outputImage = result.OutputData["Image"] as ImageWrapper;
        outputImage.Should().NotBeNull();
        outputImage!.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task ExecuteAsync_With16UAnd32FImages_ShouldReturnBgr8CanvasAndDecode()
    {
        const string payload = "DEPTH-QR-OK";
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CodeType", "CodeType", string.Empty, "enum", "QR"));

        using var qr8 = new Mat(220, 220, MatType.CV_8UC1, Scalar.All(255));
        DrawQrIntoMat8U(qr8, payload);

        using var qr16 = new Mat();
        qr8.ConvertTo(qr16, MatType.CV_16UC1, 257.0);
        using (var wrapper16 = new ImageWrapper(qr16.Clone()))
        {
            var result16 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper16));
            result16.IsSuccess.Should().BeTrue(result16.ErrorMessage);
            result16.OutputData!["Text"].Should().Be(payload);
            using var out16 = result16.OutputData["Image"] as ImageWrapper;
            out16.Should().NotBeNull();
            out16!.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        using var qr32c1 = new Mat();
        qr8.ConvertTo(qr32c1, MatType.CV_32FC1, 1.0 / 255.0);
        using var qr32c3 = new Mat();
        Cv2.CvtColor(qr32c1, qr32c3, ColorConversionCodes.GRAY2BGR);
        using (var wrapper32 = new ImageWrapper(qr32c3.Clone()))
        {
            var result32 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper32));
            result32.IsSuccess.Should().BeTrue(result32.ErrorMessage);
            result32.OutputData!["Text"].Should().Be(payload);
            using var out32 = result32.OutputData["Image"] as ImageWrapper;
            out32.Should().NotBeNull();
            out32!.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFinite32FImage_ShouldFailWithContractCode()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        using var mat = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.5));
        mat.Set(5, 5, float.NaN);

        using var wrapper = new ImageWrapper(mat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedDepthOrChannels_ShouldBeRejectedByContract()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);

        using (var s8 = new ImageWrapper(new Mat(32, 32, MatType.CV_8SC1, Scalar.All(0))))
        {
            var resultS8 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(s8));
            resultS8.IsSuccess.Should().BeFalse();
            resultS8.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }

        using (var c2 = new ImageWrapper(new Mat(32, 32, MatType.CV_8UC2, Scalar.All(0))))
        {
            var resultC2 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(c2));
            resultC2.IsSuccess.Should().BeFalse();
            resultC2.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImagePort_ShouldNormalizeAndSucceed()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = new Dictionary<string, object> { { "image", image } };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputImage = result.OutputData!["Image"] as ImageWrapper;
        outputImage.Should().NotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_With64FC3And64FC4QrImages_ShouldDecodeAndReturnBgr8Canvas()
    {
        const string payload = "CV64F-COLOR-QR";
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CodeType", "CodeType", string.Empty, "enum", "QR"));

        using var qr8 = new Mat(220, 220, MatType.CV_8UC1, Scalar.All(255));
        DrawQrIntoMat8U(qr8, payload);

        using var bgr8 = new Mat();
        Cv2.CvtColor(qr8, bgr8, ColorConversionCodes.GRAY2BGR);
        using var bgr64 = new Mat();
        bgr8.ConvertTo(bgr64, MatType.CV_64FC3, 1.0 / 255.0);
        using (var wrapper64c3 = new ImageWrapper(bgr64.Clone()))
        {
            var res64c3 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper64c3));
            res64c3.IsSuccess.Should().BeTrue(res64c3.ErrorMessage);
            res64c3.OutputData!["Text"].Should().Be(payload);
            using var outImg = res64c3.OutputData["Image"] as ImageWrapper;
            outImg.Should().NotBeNull();
            outImg!.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        using var bgra8 = new Mat();
        Cv2.CvtColor(qr8, bgra8, ColorConversionCodes.GRAY2BGRA);
        using var bgra64 = new Mat();
        bgra8.ConvertTo(bgra64, MatType.CV_64FC4, 1.0 / 255.0);
        using (var wrapper64c4 = new ImageWrapper(bgra64.Clone()))
        {
            var res64c4 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper64c4));
            res64c4.IsSuccess.Should().BeTrue(res64c4.ErrorMessage);
            res64c4.OutputData!["Text"].Should().Be(payload);
            using var outImg = res64c4.OutputData["Image"] as ImageWrapper;
            outImg.Should().NotBeNull();
            outImg!.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithQrLocatedBeyond16384OnWideImage_ShouldDecodeAndAnnotateInFarRightRegion()
    {
        const string payload = "WIDE-FAR-RIGHT-QR";
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CodeType", "CodeType", string.Empty, "enum", "QR"));

        using var wide = new Mat(260, 19_000, MatType.CV_8UC1, Scalar.All(255));
        var qrRect = new Rect(18_600, 20, 220, 220);
        using (var qrRoi = new Mat(wide, qrRect))
        {
            DrawQrIntoMat8U(qrRoi, payload);
        }

        using var wrapper = new ImageWrapper(wide.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Text"].Should().Be(payload);
        using var outImg = result.OutputData["Image"] as ImageWrapper;
        outImg.Should().NotBeNull();
        var annotated = outImg!.GetMat();
        annotated.Cols.Should().Be(19_000);

        var hasGreenOverlayInFarRight = false;
        for (var y = qrRect.Top; y < qrRect.Bottom && !hasGreenOverlayInFarRight; y++)
        {
            for (var x = qrRect.Left; x < qrRect.Right; x++)
            {
                var px = annotated.At<Vec3b>(y, x);
                if (px.Item0 == 0 && px.Item1 == 255 && px.Item2 == 0)
                {
                    hasGreenOverlayInFarRight = true;
                    break;
                }
            }
        }

        hasGreenOverlayInFarRight.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithCanceledToken_ShouldThrowOperationCanceledException()
    {
        var op = new Operator("测试取消", OperatorType.CodeRecognition, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteAsync_WithTinyTimeoutMsOnNoiseImage_ShouldReturnControlledTimeoutDiagnostics()
    {
        var op = new Operator("测试超时", OperatorType.CodeRecognition, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CodeType", "CodeType", string.Empty, "enum", "All"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "TimeoutMs", "TimeoutMs", string.Empty, "int", 1));

        using var noiseMat = new Mat(1600, 1600, MatType.CV_8UC1);
        Cv2.Randu(noiseMat, new Scalar(0), new Scalar(256));
        using var wrapper = new ImageWrapper(noiseMat.Clone());

        var sw = Stopwatch.StartNew();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
        sw.Stop();

        using var outImg = result.OutputData?["Image"] as ImageWrapper;
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("TimedOut");
        result.OutputData!["TimedOut"].Should().Be(true);
        result.OutputData.Should().ContainKey("DiagnosticMessage");
        result.OutputData["DiagnosticMessage"].Should().BeOfType<string>().Which.Should().Contain("timed out");
        sw.ElapsedMilliseconds.Should().BeLessThan(5_000);
    }

    private static void DrawQrIntoMat8U(Mat dst, string payload)
    {
        var writer = new QRCodeWriter();
        var matrix = writer.encode(payload, BarcodeFormat.QR_CODE, dst.Cols, dst.Rows);
        for (var y = 0; y < matrix.Height; y++)
        {
            for (var x = 0; x < matrix.Width; x++)
            {
                dst.Set(y, x, matrix[x, y] ? (byte)0 : (byte)255);
            }
        }
    }
}
