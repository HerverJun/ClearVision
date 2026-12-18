using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint5_Phase2")]
public class FrameAveragingOperatorTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorType_ShouldBeFrameAveraging()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.FrameAveraging, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_MeanModeAcrossTwoFrames_ShouldIncreaseFrameCount()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });

        using var frame1 = CreateSolidImage(20);
        using var frame2 = CreateSolidImage(60);

        var first = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame1));
        var second = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame2));

        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.True(second.IsSuccess, second.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(first.OutputData!["FrameCount"]));
        Assert.Equal(2, Convert.ToInt32(second.OutputData!["FrameCount"]));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldIsolateBufferedFramesByOperatorId()
    {
        var sut = CreateSut();
        var firstOperator = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });
        var secondOperator = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });

        using var firstFrame = CreateGrayImage(20);
        using var foreignFrame = CreateGrayImage(200);
        using var secondFrame = CreateGrayImage(30);

        var first = await sut.ExecuteAsync(firstOperator, TestHelpers.CreateImageInputs(firstFrame));
        var foreign = await sut.ExecuteAsync(secondOperator, TestHelpers.CreateImageInputs(foreignFrame));
        var second = await sut.ExecuteAsync(firstOperator, TestHelpers.CreateImageInputs(secondFrame));

        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.True(foreign.IsSuccess, foreign.ErrorMessage);
        Assert.True(second.IsSuccess, second.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(first.OutputData!["FrameCount"]));
        Assert.Equal(1, Convert.ToInt32(foreign.OutputData!["FrameCount"]));
        Assert.Equal(2, Convert.ToInt32(second.OutputData!["FrameCount"]));

        using var output = Assert.IsType<ImageWrapper>(second.OutputData["Image"]);
        using var resultMat = output.GetMat();
        Assert.Equal(25, resultMat.At<byte>(0, 0));
    }

    [Fact]
    public async Task ExecuteAsync_MeanMode_WhenWindowTrimsOldFrame_ShouldAverageRecentFramesOnly()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 2 },
            { "Mode", "Mean" }
        });

        using var frame1 = CreateGrayImage(10);
        using var frame2 = CreateGrayImage(50);
        using var frame3 = CreateGrayImage(90);

        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame1));
        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame2));
        var third = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame3));

        Assert.True(third.IsSuccess, third.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(third.OutputData!["FrameCount"]));

        using var output = Assert.IsType<ImageWrapper>(third.OutputData["Image"]);
        using var resultMat = output.GetMat();
        Assert.Equal(70, resultMat.At<byte>(0, 0));
    }

    [Fact]
    public async Task ExecuteAsync_MeanMode_WhenShapeChanges_ShouldResetBufferedFramesAndAccumulator()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });

        using var frame1 = CreateGrayImage(10, rows: 80, cols: 80);
        using var frame2 = CreateGrayImage(90, rows: 40, cols: 40);

        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame1));
        var second = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame2));

        Assert.True(second.IsSuccess, second.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(second.OutputData!["FrameCount"]));

        using var output = Assert.IsType<ImageWrapper>(second.OutputData["Image"]);
        using var resultMat = output.GetMat();
        Assert.Equal(40, resultMat.Rows);
        Assert.Equal(40, resultMat.Cols);
        Assert.Equal(90, resultMat.At<byte>(0, 0));
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "WeightedMean" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_MedianMode_GrayFrames_ShouldReturnMedianValue()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Median" }
        });

        using var frame1 = CreateGrayImage(10);
        using var frame2 = CreateGrayImage(200);
        using var frame3 = CreateGrayImage(100);

        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame1));
        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame2));
        var third = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame3));

        Assert.True(third.IsSuccess, third.ErrorMessage);
        Assert.NotNull(third.OutputData);

        using var output = Assert.IsType<ImageWrapper>(third.OutputData!["Image"]);
        using var resultMat = output.GetMat();
        Assert.Equal(100, resultMat.At<byte>(0, 0));
    }

    [Fact]
    public async Task ExecuteAsync_MedianMode_ColorFrames_ShouldUseMedianInsteadOfMean()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Median" }
        });

        using var frame1 = CreateSolidImage(0);
        using var frame2 = CreateSolidImage(0);
        using var frame3 = CreateSolidImage(255);

        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame1));
        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame2));
        var third = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame3));

        Assert.True(third.IsSuccess, third.ErrorMessage);
        Assert.NotNull(third.OutputData);

        using var output = Assert.IsType<ImageWrapper>(third.OutputData!["Image"]);
        using var resultMat = output.GetMat();
        var pixel = resultMat.At<Vec3b>(0, 0);

        Assert.Equal(0, pixel.Item0);
        Assert.Equal(0, pixel.Item1);
        Assert.Equal(0, pixel.Item2);
    }

    [Fact]
    public async Task ExecuteAsync_MedianMode_EvenFrameCount_ShouldUseUpperMedianOrder()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 4 },
            { "Mode", "Median" }
        });

        using var frame1 = CreateGrayImage(10);
        using var frame2 = CreateGrayImage(20);
        using var frame3 = CreateGrayImage(30);
        using var frame4 = CreateGrayImage(200);

        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame1));
        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame2));
        _ = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame3));
        var fourth = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(frame4));

        Assert.True(fourth.IsSuccess, fourth.ErrorMessage);
        Assert.NotNull(fourth.OutputData);

        using var output = Assert.IsType<ImageWrapper>(fourth.OutputData!["Image"]);
        using var resultMat = output.GetMat();
        Assert.Equal(30, resultMat.At<byte>(0, 0));
    }

    private static FrameAveragingOperator CreateSut()
    {
        return new FrameAveragingOperator(Substitute.For<ILogger<FrameAveragingOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("FrameAveraging", OperatorType.FrameAveraging, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateSolidImage(byte value)
    {
        var mat = new Mat(80, 80, MatType.CV_8UC3, new Scalar(value, value, value));
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateGrayImage(byte value, int rows = 80, int cols = 80)
    {
        var mat = new Mat(rows, cols, MatType.CV_8UC1, new Scalar(value));
        return new ImageWrapper(mat);
    }

    [Fact]
    public async Task ExecuteAsync_All12AdmittedDepthAndChannelVariants_ShouldPreserveTypeAndFuseAccurately()
    {
        using var sut = CreateSut();

        // CV_8U x C1/C3/C4
        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_8UC1,
            new Scalar(20),
            new Scalar(60),
            mat => Assert.Equal(40, mat.At<byte>(0, 0)),
            mat => Assert.Equal(60, mat.At<byte>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_8UC3,
            new Scalar(10, 20, 30),
            new Scalar(50, 60, 70),
            mat => Assert.Equal(new Vec3b(30, 40, 50), mat.At<Vec3b>(0, 0)),
            mat => Assert.Equal(new Vec3b(50, 60, 70), mat.At<Vec3b>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_8UC4,
            new Scalar(10, 20, 30, 255),
            new Scalar(50, 60, 70, 255),
            mat => Assert.Equal(new Vec4b(30, 40, 50, 255), mat.At<Vec4b>(0, 0)),
            mat => Assert.Equal(new Vec4b(50, 60, 70, 255), mat.At<Vec4b>(0, 0)));

        // CV_16U x C1/C3/C4
        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_16UC1,
            new Scalar(1000),
            new Scalar(3000),
            mat => Assert.Equal((ushort)2000, mat.At<ushort>(0, 0)),
            mat => Assert.Equal((ushort)3000, mat.At<ushort>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_16UC3,
            new Scalar(1000, 2000, 3000),
            new Scalar(3000, 4000, 5000),
            mat => Assert.Equal(new Vec3w(2000, 3000, 4000), mat.At<Vec3w>(0, 0)),
            mat => Assert.Equal(new Vec3w(3000, 4000, 5000), mat.At<Vec3w>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_16UC4,
            new Scalar(1000, 2000, 3000, 65535),
            new Scalar(3000, 4000, 5000, 65535),
            mat => Assert.Equal(new Vec4w(2000, 3000, 4000, 65535), mat.At<Vec4w>(0, 0)),
            mat => Assert.Equal(new Vec4w(3000, 4000, 5000, 65535), mat.At<Vec4w>(0, 0)));

        // CV_32F x C1/C3/C4 (even frame count Median uses exact continuous midpoint!)
        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_32FC1,
            new Scalar(10.0),
            new Scalar(30.0),
            mat => Assert.Equal(20.0f, mat.At<float>(0, 0)),
            mat => Assert.Equal(20.0f, mat.At<float>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_32FC3,
            new Scalar(10.0, 20.0, 30.0),
            new Scalar(30.0, 40.0, 50.0),
            mat => Assert.Equal(new Vec3f(20.0f, 30.0f, 40.0f), mat.At<Vec3f>(0, 0)),
            mat => Assert.Equal(new Vec3f(20.0f, 30.0f, 40.0f), mat.At<Vec3f>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_32FC4,
            new Scalar(10.0, 20.0, 30.0, 1.0),
            new Scalar(30.0, 40.0, 50.0, 1.0),
            mat => Assert.Equal(new Vec4f(20.0f, 30.0f, 40.0f, 1.0f), mat.At<Vec4f>(0, 0)),
            mat => Assert.Equal(new Vec4f(20.0f, 30.0f, 40.0f, 1.0f), mat.At<Vec4f>(0, 0)));

        // CV_64F x C1/C3/C4 (even frame count Median uses exact continuous midpoint!)
        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_64FC1,
            new Scalar(100.0),
            new Scalar(300.0),
            mat => Assert.Equal(200.0, mat.At<double>(0, 0)),
            mat => Assert.Equal(200.0, mat.At<double>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_64FC3,
            new Scalar(100.0, 200.0, 300.0),
            new Scalar(300.0, 400.0, 500.0),
            mat => Assert.Equal(new Vec3d(200.0, 300.0, 400.0), mat.At<Vec3d>(0, 0)),
            mat => Assert.Equal(new Vec3d(200.0, 300.0, 400.0), mat.At<Vec3d>(0, 0)));

        await AssertTwoFrameMeanAndMedianAsync(
            sut,
            MatType.CV_64FC4,
            new Scalar(100.0, 200.0, 300.0, 1.0),
            new Scalar(300.0, 400.0, 500.0, 1.0),
            mat => Assert.Equal(new Vec4d(200.0, 300.0, 400.0, 1.0), mat.At<Vec4d>(0, 0)),
            mat => Assert.Equal(new Vec4d(200.0, 300.0, 400.0, 1.0), mat.At<Vec4d>(0, 0)));
    }

    [Fact]
    public async Task ExecuteAsync_NonFiniteFloat32AndFloat64Frames_ShouldFailClosedWithoutContaminatingWindowHistory()
    {
        using var sut = CreateSut();

        // 1. CV_32FC1: buffer 2 valid frames, reject NaN and +Infinity, then seamlessly fuse 3rd valid frame
        var op32 = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });

        using var f32Valid1 = new ImageWrapper(new Mat(8, 8, MatType.CV_32FC1, new Scalar(10.0)));
        using var f32Valid2 = new ImageWrapper(new Mat(8, 8, MatType.CV_32FC1, new Scalar(30.0)));
        Assert.True((await sut.ExecuteAsync(op32, TestHelpers.CreateImageInputs(f32Valid1))).IsSuccess);
        var second32 = await sut.ExecuteAsync(op32, TestHelpers.CreateImageInputs(f32Valid2));
        Assert.True(second32.IsSuccess, second32.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(second32.OutputData!["FrameCount"]));
        using (var secondImg = Assert.IsType<ImageWrapper>(second32.OutputData["Image"]))
        {
            Assert.Equal(20.0f, secondImg.GetMat().At<float>(0, 0));
        }

        var nanMat32 = new Mat(8, 8, MatType.CV_32FC1, new Scalar(25.0));
        nanMat32.Set(3, 3, float.NaN);
        using var f32Nan = new ImageWrapper(nanMat32);
        var nanRes32 = await sut.ExecuteAsync(op32, TestHelpers.CreateImageInputs(f32Nan));
        Assert.False(nanRes32.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", nanRes32.ErrorMessage);

        var infMat32 = new Mat(8, 8, MatType.CV_32FC1, new Scalar(25.0));
        infMat32.Set(0, 0, float.PositiveInfinity);
        using var f32Inf = new ImageWrapper(infMat32);
        var infRes32 = await sut.ExecuteAsync(op32, TestHelpers.CreateImageInputs(f32Inf));
        Assert.False(infRes32.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", infRes32.ErrorMessage);

        using var f32Valid3 = new ImageWrapper(new Mat(8, 8, MatType.CV_32FC1, new Scalar(50.0)));
        var third32 = await sut.ExecuteAsync(op32, TestHelpers.CreateImageInputs(f32Valid3));
        Assert.True(third32.IsSuccess, third32.ErrorMessage);
        Assert.Equal(3, Convert.ToInt32(third32.OutputData!["FrameCount"]));
        using (var thirdImg = Assert.IsType<ImageWrapper>(third32.OutputData["Image"]))
        {
            Assert.Equal(30.0f, thirdImg.GetMat().At<float>(0, 0));
        }

        // 2. CV_64FC1: buffer 2 valid frames, reject NaN and -Infinity, then seamlessly fuse 3rd valid frame
        var op64 = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });

        using var f64Valid1 = new ImageWrapper(new Mat(8, 8, MatType.CV_64FC1, new Scalar(100.0)));
        using var f64Valid2 = new ImageWrapper(new Mat(8, 8, MatType.CV_64FC1, new Scalar(300.0)));
        Assert.True((await sut.ExecuteAsync(op64, TestHelpers.CreateImageInputs(f64Valid1))).IsSuccess);
        Assert.True((await sut.ExecuteAsync(op64, TestHelpers.CreateImageInputs(f64Valid2))).IsSuccess);

        var nanMat64 = new Mat(8, 8, MatType.CV_64FC1, new Scalar(200.0));
        nanMat64.Set(2, 2, double.NaN);
        using var f64Nan = new ImageWrapper(nanMat64);
        var nanRes64 = await sut.ExecuteAsync(op64, TestHelpers.CreateImageInputs(f64Nan));
        Assert.False(nanRes64.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", nanRes64.ErrorMessage);

        var negInfMat64 = new Mat(8, 8, MatType.CV_64FC1, new Scalar(200.0));
        negInfMat64.Set(1, 1, double.NegativeInfinity);
        using var f64NegInf = new ImageWrapper(negInfMat64);
        var negInfRes64 = await sut.ExecuteAsync(op64, TestHelpers.CreateImageInputs(f64NegInf));
        Assert.False(negInfRes64.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", negInfRes64.ErrorMessage);

        using var f64Valid3 = new ImageWrapper(new Mat(8, 8, MatType.CV_64FC1, new Scalar(500.0)));
        var third64 = await sut.ExecuteAsync(op64, TestHelpers.CreateImageInputs(f64Valid3));
        Assert.True(third64.IsSuccess, third64.ErrorMessage);
        Assert.Equal(3, Convert.ToInt32(third64.OutputData!["FrameCount"]));
        using (var thirdImg64 = Assert.IsType<ImageWrapper>(third64.OutputData["Image"]))
        {
            Assert.Equal(300.0, thirdImg64.GetMat().At<double>(0, 0));
        }
    }

    [Fact]
    public async Task ExecuteAsync_Float64ExtremeValues_ShouldPreventMeanAndMedianOverflow_AndAvoidSlideOutDrift()
    {
        using var sut = CreateSut();

        // 1. CV_64F Mean: [1.5e308, 1.5e308] -> exact 1.5e308 (no +Infinity overflow)
        var meanOp = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 2 },
            { "Mode", "Mean" }
        });

        using var meanF1 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(1.5e308)));
        using var meanF2 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(1.5e308)));
        Assert.True((await sut.ExecuteAsync(meanOp, TestHelpers.CreateImageInputs(meanF1))).IsSuccess);
        var meanExtremeRes = await sut.ExecuteAsync(meanOp, TestHelpers.CreateImageInputs(meanF2));
        Assert.True(meanExtremeRes.IsSuccess, meanExtremeRes.ErrorMessage);
        using (var meanExtremeImg = Assert.IsType<ImageWrapper>(meanExtremeRes.OutputData!["Image"]))
        {
            Assert.Equal(1.5e308, meanExtremeImg.GetMat().At<double>(0, 0));
        }

        // Slide out both 1.5e308 frames with [2.0, 4.0] -> exact 3.0 with zero cancellation residual drift
        using var meanF3 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(2.0)));
        using var meanF4 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(4.0)));
        Assert.True((await sut.ExecuteAsync(meanOp, TestHelpers.CreateImageInputs(meanF3))).IsSuccess);
        var meanAfterSlideRes = await sut.ExecuteAsync(meanOp, TestHelpers.CreateImageInputs(meanF4));
        Assert.True(meanAfterSlideRes.IsSuccess, meanAfterSlideRes.ErrorMessage);
        using (var meanAfterSlideImg = Assert.IsType<ImageWrapper>(meanAfterSlideRes.OutputData!["Image"]))
        {
            Assert.Equal(3.0, meanAfterSlideImg.GetMat().At<double>(0, 0));
        }

        // 2. CV_64F even-frame Median: [-1e308, 1e308] -> 0.0 and [1e308, 1.6e308] -> 1.3e308
        var medianOppositeOp = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 2 },
            { "Mode", "Median" }
        });

        using var medOpp1 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(-1e308)));
        using var medOpp2 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(1e308)));
        Assert.True((await sut.ExecuteAsync(medianOppositeOp, TestHelpers.CreateImageInputs(medOpp1))).IsSuccess);
        var medOppRes = await sut.ExecuteAsync(medianOppositeOp, TestHelpers.CreateImageInputs(medOpp2));
        Assert.True(medOppRes.IsSuccess, medOppRes.ErrorMessage);
        using (var medOppImg = Assert.IsType<ImageWrapper>(medOppRes.OutputData!["Image"]))
        {
            Assert.Equal(0.0, medOppImg.GetMat().At<double>(0, 0));
        }

        var medianSameSignOp = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 2 },
            { "Mode", "Median" }
        });

        using var medSame1 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(1e308)));
        using var medSame2 = new ImageWrapper(new Mat(4, 4, MatType.CV_64FC1, new Scalar(1.6e308)));
        Assert.True((await sut.ExecuteAsync(medianSameSignOp, TestHelpers.CreateImageInputs(medSame1))).IsSuccess);
        var medSameRes = await sut.ExecuteAsync(medianSameSignOp, TestHelpers.CreateImageInputs(medSame2));
        Assert.True(medSameRes.IsSuccess, medSameRes.ErrorMessage);
        using (var medSameImg = Assert.IsType<ImageWrapper>(medSameRes.OutputData!["Image"]))
        {
            Assert.Equal(1.3e308, medSameImg.GetMat().At<double>(0, 0));
        }
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseImageInputKey_ShouldEnforceAuthoritativeContractsAndPreserveHistory()
    {
        using var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 3 },
            { "Mode", "Mean" }
        });

        using var validFirst = CreateGrayImage(20, rows: 8, cols: 8);
        var first = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = validFirst });
        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(first.OutputData!["FrameCount"]));

        // Signed CV_16SC1 via lowercase "image" must be rejected with IMAGE_DEPTH_UNSUPPORTED
        using var signed16S = new ImageWrapper(new Mat(8, 8, MatType.CV_16SC1, new Scalar(10)));
        var signedRes = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = signed16S });
        Assert.False(signedRes.IsSuccess);
        Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", signedRes.ErrorMessage);

        // 2-channel CV_8UC2 via lowercase "image" must be rejected with IMAGE_CHANNELS_UNSUPPORTED
        using var twoChannel = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC2, new Scalar(10, 20)));
        var twoChannelRes = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = twoChannel });
        Assert.False(twoChannelRes.IsSuccess);
        Assert.Contains("IMAGE_CHANNELS_UNSUPPORTED", twoChannelRes.ErrorMessage);

        // Non-finite CV_64FC1 via lowercase "image" must be rejected with IMAGE_NONFINITE_INPUT
        var nan64 = new Mat(8, 8, MatType.CV_64FC1, new Scalar(0.0));
        nan64.Set(0, 0, double.NaN);
        using var nanWrapper = new ImageWrapper(nan64);
        var nanRes = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = nanWrapper });
        Assert.False(nanRes.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", nanRes.ErrorMessage);

        // Prior valid frame must still be intact: next valid CV_8UC1 frame (40) averages to 30 with FrameCount = 2
        using var validSecond = CreateGrayImage(40, rows: 8, cols: 8);
        var second = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = validSecond });
        Assert.True(second.IsSuccess, second.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(second.OutputData!["FrameCount"]));
        using var secondImg = Assert.IsType<ImageWrapper>(second.OutputData["Image"]);
        Assert.Equal(30, secondImg.GetMat().At<byte>(0, 0));
    }

    private static async Task AssertTwoFrameMeanAndMedianAsync(
        FrameAveragingOperator sut,
        MatType matType,
        Scalar firstScalar,
        Scalar secondScalar,
        Action<Mat> assertMean,
        Action<Mat> assertMedian)
    {
        var meanOp = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 2 },
            { "Mode", "Mean" }
        });

        using var meanFrame1 = new ImageWrapper(new Mat(6, 6, matType, firstScalar));
        using var meanFrame2 = new ImageWrapper(new Mat(6, 6, matType, secondScalar));
        var meanFirst = await sut.ExecuteAsync(meanOp, TestHelpers.CreateImageInputs(meanFrame1));
        var meanSecond = await sut.ExecuteAsync(meanOp, TestHelpers.CreateImageInputs(meanFrame2));
        Assert.True(meanFirst.IsSuccess, meanFirst.ErrorMessage);
        Assert.True(meanSecond.IsSuccess, meanSecond.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(meanSecond.OutputData!["FrameCount"]));
        using (var meanOut = Assert.IsType<ImageWrapper>(meanSecond.OutputData["Image"]))
        {
            var mat = meanOut.GetMat();
            Assert.Equal(matType, mat.Type());
            assertMean(mat);
        }

        var medianOp = CreateOperator(new Dictionary<string, object>
        {
            { "FrameCount", 2 },
            { "Mode", "Median" }
        });

        using var medFrame1 = new ImageWrapper(new Mat(6, 6, matType, firstScalar));
        using var medFrame2 = new ImageWrapper(new Mat(6, 6, matType, secondScalar));
        var medFirst = await sut.ExecuteAsync(medianOp, TestHelpers.CreateImageInputs(medFrame1));
        var medSecond = await sut.ExecuteAsync(medianOp, TestHelpers.CreateImageInputs(medFrame2));
        Assert.True(medFirst.IsSuccess, medFirst.ErrorMessage);
        Assert.True(medSecond.IsSuccess, medSecond.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(medSecond.OutputData!["FrameCount"]));
        using (var medOut = Assert.IsType<ImageWrapper>(medSecond.OutputData["Image"]))
        {
            var mat = medOut.GetMat();
            Assert.Equal(matType, mat.Type());
            assertMedian(mat);
        }
    }
}
