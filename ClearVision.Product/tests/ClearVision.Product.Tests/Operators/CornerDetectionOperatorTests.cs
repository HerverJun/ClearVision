using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint6_Phase3")]
public class CornerDetectionOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeCornerDetection()
    {
        Assert.Equal(OperatorType.CornerDetection, CreateSut().OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithCornerImage_ShouldReturnCorners()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "ShiTomasi" }, { "MaxCorners", 50 } });
        using var image = CreateTestImage();

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) > 0);
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithRotatedNoisyRectangle_ShouldStillReturnCorners()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "ShiTomasi" }, { "MaxCorners", 50 } });
        using var image = CreateRotatedNoisyImage();

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.True(Convert.ToInt32(result.OutputData!["Count"]) > 0);
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        Assert.False(CreateSut().ValidateParameters(CreateOperator(new Dictionary<string, object> { { "Method", "FAST" } })).IsValid);
    }

    [Theory]
    [InlineData("CV_8U", 0.0)]
    [InlineData("CV_8U", 128.0)]
    [InlineData("CV_16U", 0.0)]
    [InlineData("CV_16U", 32768.0)]
    [InlineData("CV_32F", 0.0)]
    [InlineData("CV_32F", 0.75)]
    public async Task ExecuteAsync_WithFlatConstantOrBlackImage_ShouldReturnZeroCornersAndBgr8CanvasSafely(
        string depthName,
        double constantValue)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Harris" },
            { "EnableSubPixel", true }
        });

        var matType = depthName switch
        {
            "CV_8U" => MatType.CV_8UC1,
            "CV_16U" => MatType.CV_16UC1,
            _ => MatType.CV_32FC1
        };

        using var mat = new Mat(96, 96, matType, new Scalar(constantValue));
        using var wrapper = new ImageWrapper(mat.Clone());

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["Count"]));
        var corners = Assert.IsType<List<Position>>(result.OutputData["Corners"]);
        Assert.Empty(corners);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
    }

    [Theory]
    [InlineData("CV_8U", 1, "ShiTomasi")]
    [InlineData("CV_8U", 3, "Harris")]
    [InlineData("CV_8U", 4, "ShiTomasi")]
    [InlineData("CV_16U", 1, "ShiTomasi")]
    [InlineData("CV_16U", 3, "Harris")]
    [InlineData("CV_16U", 4, "ShiTomasi")]
    [InlineData("CV_32F", 1, "ShiTomasi")]
    [InlineData("CV_32F", 3, "Harris")]
    [InlineData("CV_32F", 4, "ShiTomasi")]
    public async Task ExecuteAsync_AcrossSupportedDepthsChannelsAndMethods_ShouldDetectFourSquareCornersAndOutputBgr8(
        string depthName,
        int channels,
        string method)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", method },
            { "MaxCorners", 10 },
            { "QualityLevel", 0.05 },
            { "MinDistance", 20.0 },
            { "BlockSize", 3 },
            { "HarrisK", 0.04 },
            { "EnableSubPixel", true },
            { "SubPixWinSize", 5 }
        });

        using var image = CreateFilledSquareImage(depthName, channels);
        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(4, Convert.ToInt32(result.OutputData!["Count"]));
        var corners = Assert.IsType<List<Position>>(result.OutputData["Corners"]);
        Assert.Equal(4, corners.Count);
        Assert.All(corners, pt =>
        {
            Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y));
            Assert.InRange(pt.X, 0.0, 159.0);
            Assert.InRange(pt.Y, 0.0, 159.0);
        });

        using var outWrapper = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        Assert.Equal(MatType.CV_8UC3, outWrapper.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithFine16BitAndExtremeRange32FFeatures_ShouldPreservePrecisionWithoutQuantizationCollapse()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Harris" },
            { "MaxCorners", 10 },
            { "QualityLevel", 0.05 },
            { "MinDistance", 20.0 }
        });

        // 16U 微对比度台阶 (30000 -> 30040)：若粗暴除以 256 截断至 8U 会坍缩为同一灰度 117 导致 0 角点
        using var fine16u = new Mat(120, 120, MatType.CV_16UC1, new Scalar(30000));
        Cv2.Rectangle(fine16u, new Rect(30, 30, 60, 60), new Scalar(30040), -1);
        using var fine16uWrapper = new ImageWrapper(fine16u.Clone());
        var res16u = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(fine16uWrapper));
        Assert.True(res16u.IsSuccess, res16u.ErrorMessage);
        Assert.Equal(4, Convert.ToInt32(res16u.OutputData!["Count"]));
        (res16u.OutputData["Image"] as IDisposable)?.Dispose();

        // 32F 巨幅值 (1e10) 与微幅值 (1e-10) 在 Harris 四次方下不发生 float32 上/下溢漏检
        foreach (var scale in new[] { 1e-10, 1e10 })
        {
            using var extreme32f = new Mat(120, 120, MatType.CV_32FC1, new Scalar(0.0));
            Cv2.Rectangle(extreme32f, new Rect(30, 30, 60, 60), new Scalar(scale), -1);
            using var extremeWrapper = new ImageWrapper(extreme32f.Clone());
            var res32f = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(extremeWrapper));
            Assert.True(res32f.IsSuccess, res32f.ErrorMessage);
            Assert.Equal(4, Convert.ToInt32(res32f.OutputData!["Count"]));
            (res32f.OutputData["Image"] as IDisposable)?.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrUnsupportedDepthOrChannels_ShouldFailClosed()
    {
        var op = CreateOperator();

        using var nanMat = new Mat(80, 80, MatType.CV_32FC1, new Scalar(0.2));
        nanMat.Set(20, 25, float.NaN);
        using var nanImg = new ImageWrapper(nanMat.Clone());
        var nanRes = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(nanImg));
        Assert.False(nanRes.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", nanRes.ErrorMessage ?? string.Empty);

        using var infMat = new Mat(80, 80, MatType.CV_32FC3, new Scalar(0.1, 0.1, 0.1));
        infMat.Set(10, 10, new Vec3f(0.1f, float.PositiveInfinity, 0.1f));
        using var infImg = new ImageWrapper(infMat.Clone());
        var infRes = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(infImg));
        Assert.False(infRes.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", infRes.ErrorMessage ?? string.Empty);

        using var f64Mat = new Mat(80, 80, MatType.CV_64FC1, new Scalar(0.5));
        using var f64Img = new ImageWrapper(f64Mat.Clone());
        var f64Res = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(f64Img));
        Assert.False(f64Res.IsSuccess);
        Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", f64Res.ErrorMessage ?? string.Empty);

        using var c2Mat = new Mat(80, 80, MatType.CV_8UC2, new Scalar(10, 20));
        using var c2Img = new ImageWrapper(c2Mat.Clone());
        var c2Res = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(c2Img));
        Assert.False(c2Res.IsSuccess);
        Assert.Contains("IMAGE_CHANNELS_UNSUPPORTED", c2Res.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_ConditionalIsolationAndSmallImageSubPixelClamp_ShouldSucceedEndToEnd()
    {
        // 1. ShiTomasi 模式下忽略非法 HarrisK；关闭 EnableSubPixel 时忽略非法 SubPixWinSize 并返回整像素角点
        var isolatedOp = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ShiTomasi" },
            { "HarrisK", "NaN" },
            { "EnableSubPixel", false },
            { "SubPixWinSize", -99 }
        });
        using var img = CreateFilledSquareImage("CV_8U", 1);
        var isolatedRes = await CreateSut().ExecuteAsync(isolatedOp, TestHelpers.CreateImageInputs(img));
        Assert.True(isolatedRes.IsSuccess, isolatedRes.ErrorMessage);
        var rawCorners = Assert.IsType<List<Position>>(isolatedRes.OutputData!["Corners"]);
        Assert.Equal(4, rawCorners.Count);
        Assert.All(rawCorners, pt =>
        {
            Assert.Equal(Math.Truncate(pt.X), pt.X);
            Assert.Equal(Math.Truncate(pt.Y), pt.Y);
        });
        (isolatedRes.OutputData["Image"] as IDisposable)?.Dispose();

        // OperatorBase.ExecuteAsync 会在生命周期结束时释放输入 ImageWrapper 的单次引用，第二次调用须创建独立包装实例
        var subPixEnabledOp = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ShiTomasi" },
            { "EnableSubPixel", true },
            { "SubPixWinSize", 5 }
        });
        using var subPixImg = CreateFilledSquareImage("CV_8U", 1);
        var subPixEnabledRes = await CreateSut().ExecuteAsync(subPixEnabledOp, TestHelpers.CreateImageInputs(subPixImg));
        Assert.True(subPixEnabledRes.IsSuccess, subPixEnabledRes.ErrorMessage);
        var refinedOutCorners = Assert.IsType<List<Position>>(subPixEnabledRes.OutputData!["Corners"]);
        Assert.Equal(4, refinedOutCorners.Count);
        Assert.All(refinedOutCorners, pt =>
        {
            Assert.True(Math.Abs(pt.X - Math.Truncate(pt.X)) > 1e-3);
            Assert.True(Math.Abs(pt.Y - Math.Truncate(pt.Y)) > 1e-3);
        });
        (subPixEnabledRes.OutputData["Image"] as IDisposable)?.Dispose();

        // 2. 小图像 (5x5, 10x10, 14x14) 在默认 SubPixWinSize=5 下不触发 OpenCV cornersubpix C++ 越界断言
        foreach (var dim in new[] { 5, 10, 14 })
        {
            using var smallMat = new Mat(dim, dim, MatType.CV_8UC1, Scalar.Black);
            Cv2.Rectangle(smallMat, new Rect(dim / 2, dim / 2, dim - (dim / 2), dim - (dim / 2)), Scalar.White, -1);
            using var smallImg = new ImageWrapper(smallMat.Clone());
            var smallOp = CreateOperator(new Dictionary<string, object>
            {
                { "EnableSubPixel", true },
                { "SubPixWinSize", 5 },
                { "MinDistance", 1.0 }
            });
            var smallRes = await CreateSut().ExecuteAsync(smallOp, TestHelpers.CreateImageInputs(smallImg));
            Assert.True(smallRes.IsSuccess, smallRes.ErrorMessage);
            (smallRes.OutputData!["Image"] as IDisposable)?.Dispose();
        }

        // 3. 非法活跃参数在 ExecuteAsync 中同样失败关闭（严禁静默钳位或回退默认方法）
        Dictionary<string, object>[] invalidConfigs =
        [
            new() { { "Method", "FAST" } },
            new() { { "QualityLevel", 0.0 } },
            new() { { "QualityLevel", 1.0 } },
            new() { { "BlockSize", 1 } },
            new() { { "Method", "Harris" }, { "HarrisK", 0.25 } }
        ];
        foreach (var bad in invalidConfigs)
        {
            using var validImg = CreateTestImage();
            var badRes = await CreateSut().ExecuteAsync(CreateOperator(bad), TestHelpers.CreateImageInputs(validImg));
            Assert.False(badRes.IsSuccess);
        }
    }

    private static CornerDetectionOperator CreateSut() => new(Substitute.For<ILogger<CornerDetectionOperator>>());

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("CornerDetection", OperatorType.CornerDetection, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateTestImage()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 80, 80), Scalar.White, 2);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateRotatedNoisyImage()
    {
        var mat = new Mat(160, 160, MatType.CV_8UC3, Scalar.Black);
        var pts = new[] { new Point(45, 30), new Point(120, 45), new Point(110, 120), new Point(35, 105) };
        Cv2.Polylines(mat, new[] { pts }, true, Scalar.White, 3);
        var rng = new Random(99);
        for (var i = 0; i < 80; i++)
        {
            mat.Set(rng.Next(mat.Rows), rng.Next(mat.Cols), new Vec3b(255, 255, 255));
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateFilledSquareImage(string depthName, int channels)
    {
        using var gray8 = new Mat(160, 160, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(gray8, new Rect(40, 40, 80, 80), Scalar.White, -1);

        using var singleDepth = new Mat();
        if (depthName == "CV_8U")
        {
            gray8.CopyTo(singleDepth);
        }
        else if (depthName == "CV_16U")
        {
            gray8.ConvertTo(singleDepth, MatType.CV_16UC1, 257.0);
        }
        else
        {
            gray8.ConvertTo(singleDepth, MatType.CV_32FC1, 1.0 / 255.0);
        }

        if (channels == 1)
        {
            return new ImageWrapper(singleDepth.Clone());
        }

        var color = new Mat();
        if (channels == 3)
        {
            Cv2.CvtColor(singleDepth, color, ColorConversionCodes.GRAY2BGR);
            return new ImageWrapper(color);
        }

        Cv2.CvtColor(singleDepth, color, ColorConversionCodes.GRAY2BGRA);
        return new ImageWrapper(color);
    }
}
