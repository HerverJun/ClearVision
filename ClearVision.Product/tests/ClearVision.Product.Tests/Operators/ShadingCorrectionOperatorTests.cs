using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint5_Phase2")]
public class ShadingCorrectionOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeShadingCorrection()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ShadingCorrection, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithGaussianModel_ShouldReturnCorrectedImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GaussianModel" },
            { "KernelSize", 31 }
        });

        using var image = CreateGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var outputMat = outputImage.GetMat();
        Assert.Equal(200, outputMat.Width);
        Assert.Equal(120, outputMat.Height);
    }

    [Fact]
    public async Task ExecuteAsync_WithColorInput_ShouldPreserveColorSemanticsByDefault()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GaussianModel" },
            { "KernelSize", 31 },
            { "ColorMode", "LumaOnly" }
        });

        using var image = CreateColorGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var pixel = outputImage.GetMat().At<Vec3b>(30, 40);
        Assert.False(pixel.Item0 == pixel.Item1 && pixel.Item1 == pixel.Item2);
        Assert.Equal("LumaOnly", result.OutputData["ColorMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithPerChannelColorMode_ShouldKeepThreeChannels()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GaussianModel" },
            { "KernelSize", 31 },
            { "ColorMode", "PerChannel" }
        });

        using var image = CreateColorGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(3, outputImage.GetMat().Channels());
        Assert.Equal("PerChannel", result.OutputData["ColorMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithSixteenBitColorInputInLumaOnlyMode_ShouldPreserveSixteenBitColorImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GaussianModel" },
            { "KernelSize", 31 },
            { "ColorMode", "LumaOnly" }
        });

        using var image = CreateColorGradientImage16U();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var outputMat = outputImage.GetMat();
        Assert.Equal(MatType.CV_16UC3, outputMat.Type());
        Assert.Equal(3, outputMat.Channels());

        var pixel = outputMat.At<Vec3w>(30, 40);
        Assert.False(pixel.Item0 == pixel.Item1 && pixel.Item1 == pixel.Item2);
        Assert.Equal("LumaOnly", result.OutputData["ColorMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithThirtyTwoBitColorInputInLumaOnlyMode_ShouldPreserveThirtyTwoBitColorImage()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "GaussianModel",
            ["KernelSize"] = 31,
            ["ColorMode"] = "LumaOnly"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_32FC3, new Scalar(0.2, 0.4, 0.6)));

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_32FC3, output.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithSixtyFourBitColorInputInLumaOnlyMode_ShouldRejectBeforeNativeColorConversion()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "GaussianModel",
            ["KernelSize"] = 31,
            ["ColorMode"] = "LumaOnly"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_64FC3, new Scalar(0.2, 0.4, 0.6)));

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_MODE_DEPTH_UNSUPPORTED", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCVException", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Assertion failed", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("(-215:", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithSixtyFourBitColorInputInPerChannelMode_ShouldPreserveSixtyFourBitColorImage()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "GaussianModel",
            ["KernelSize"] = 31,
            ["ColorMode"] = "PerChannel"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_64FC3, new Scalar(0.2, 0.4, 0.6)));

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_64FC3, output.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithSixtyFourBitGrayInput_ShouldPreserveSixtyFourBitSingleChannelImage()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "GaussianModel",
            ["KernelSize"] = 31,
            ["ColorMode"] = "LumaOnly"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_64FC1, Scalar.All(0.4)));

        var result = await CreateSut().ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_64FC1, output.GetMat().Type());
        Assert.Equal("Gray", result.OutputData["ColorMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_DivideByBackgroundWithCompatibleSharedGrayBackground_ShouldSucceed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["ColorMode"] = "PerChannel"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_16UC3, Scalar.All(4000)));
        using var background = new ImageWrapper(new Mat(32, 48, MatType.CV_16UC1, Scalar.All(2000)));

        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = image,
            ["Background"] = background
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_16UC3, output.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_DivideByBackgroundWithMismatchedSize_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["ColorMode"] = "PerChannel"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_8UC3, Scalar.All(40)));
        using var background = new ImageWrapper(new Mat(16, 48, MatType.CV_8UC3, Scalar.All(20)));

        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = image,
            ["Background"] = background
        });

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_BACKGROUND_SIZE_MISMATCH", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_DivideByBackgroundWithMismatchedDepth_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["ColorMode"] = "PerChannel"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_16UC3, Scalar.All(4000)));
        using var background = new ImageWrapper(new Mat(32, 48, MatType.CV_32FC3, Scalar.All(20)));

        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = image,
            ["Background"] = background
        });

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_BACKGROUND_DEPTH_MISMATCH", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_DivideByBackgroundForGrayInputWithColorBackground_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["ColorMode"] = "LumaOnly"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_8UC1, Scalar.All(40)));
        using var background = new ImageWrapper(new Mat(32, 48, MatType.CV_8UC3, Scalar.All(20)));

        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = image,
            ["Background"] = background
        });

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_BACKGROUND_CHANNEL_MISMATCH", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_BackgroundProvidedForGaussianModel_ShouldRejectUnusedMode()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "GaussianModel",
            ["ColorMode"] = "PerChannel"
        });
        using var image = new ImageWrapper(new Mat(32, 48, MatType.CV_8UC3, Scalar.All(40)));
        using var background = new ImageWrapper(new Mat(32, 48, MatType.CV_8UC3, Scalar.All(20)));

        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = image,
            ["Background"] = background
        });

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_BACKGROUND_MODE_UNSUPPORTED", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_DivideByBackgroundWithoutBackground_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "DivideByBackground" } });

        using var image = CreateGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "Homomorphic" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithPolynomialSurface_ShouldFlattenLargeDarkPartVignettingAndOutputDiagnostics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "PolynomialSurface",
            ["PolynomialOrder"] = "3",
            ["ForegroundPolarity"] = "DarkForeground",
            ["MaxGain"] = 4.0,
            ["TargetLevelMode"] = "BackgroundMedian"
        });

        using var mat = new Mat(160, 200, MatType.CV_8UC1);
        for (var y = 0; y < mat.Rows; y++)
        {
            var ny = -1.0 + (2.0 * y) / (mat.Rows - 1);
            for (var x = 0; x < mat.Cols; x++)
            {
                var nx = -1.0 + (2.0 * x) / (mat.Cols - 1);
                var illum = Math.Clamp(0.95 - 0.30 * (nx * nx + ny * ny) - 0.20 * nx, 0.30, 1.0);
                var isPart = x is >= 35 and <= 100 && y is >= 45 and <= 115;
                var albedo = isPart ? 65.0 : 215.0;
                mat.Set(y, x, (byte)Math.Clamp(Math.Round(albedo * illum), 0, 255));
            }
        }

        using var input = new ImageWrapper(mat.Clone());
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var outMat = output.GetMat();
        Assert.Equal(MatType.CV_8UC1, outMat.Type());
        Assert.True(result.OutputData.ContainsKey("BackgroundMin"));
        Assert.True(result.OutputData.ContainsKey("BackgroundMax"));
        Assert.True(result.OutputData.ContainsKey("BackgroundMean"));
        Assert.True(result.OutputData.ContainsKey("AppliedTargetLevel"));
        Assert.True(result.OutputData.ContainsKey("ClampedPixelRatio"));

        // 验证大块暗目标内部仍保持明显暗于背景（无 Gaussian 式对比度坍塌）
        var partCenter = outMat.At<byte>(80, 65);
        var bgCorner = outMat.At<byte>(15, 180);
        Assert.True(bgCorner - partCenter > 80, $"Expected preserved contrast > 80, bg={bgCorner}, part={partCenter}");
    }

    [Fact]
    public async Task ExecuteAsync_WithMorphologicalBackground_ShouldSucceedAndRejectUnusedBackgroundPort()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "MorphologicalBackground",
            ["KernelSize"] = 51,
            ["DownsampleFactor"] = 4,
            ["ForegroundPolarity"] = "DarkForeground",
            ["MaxGain"] = 4.0
        });

        using var image = CreateGradientImage();
        var okResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
        Assert.True(okResult.IsSuccess, okResult.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(okResult.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());

        using var imageForReject = CreateGradientImage();
        using var extraBg = CreateGradientImage();
        var rejected = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = imageForReject,
            ["Background"] = extraBg
        });
        Assert.False(rejected.IsSuccess);
        Assert.StartsWith("IMAGE_BACKGROUND_MODE_UNSUPPORTED", rejected.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_DivideByBackgroundOnFloat01Image_ShouldFlattenAccuratelyWithoutPlusOneDistortion()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["MaxGain"] = 6.0,
            ["TargetLevelMode"] = "BackgroundMedian"
        });

        using var srcMat = new Mat(64, 96, MatType.CV_32FC1);
        using var bgMat = new Mat(64, 96, MatType.CV_32FC1);
        for (var y = 0; y < srcMat.Rows; y++)
        {
            for (var x = 0; x < srcMat.Cols; x++)
            {
                var illum = 0.25f + 0.65f * x / (srcMat.Cols - 1);
                bgMat.Set(y, x, illum);
                srcMat.Set(y, x, 0.80f * illum);
            }
        }

        using var srcImg = new ImageWrapper(srcMat.Clone());
        using var bgImg = new ImageWrapper(bgMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = srcImg,
            ["Background"] = bgImg
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var outMat = outImg.GetMat();
        Assert.Equal(MatType.CV_32FC1, outMat.Type());
        Cv2.MeanStdDev(outMat, out var mean, out var std);
        Assert.True(std.Val0 < 0.005, $"Expected flat [0,1] output std < 0.005, actual={std.Val0:F6}, mean={mean.Val0:F4}");
    }

    [Theory]
    [InlineData("PolynomialSurface", "BackgroundMedian", "PolynomialOrder", "4")]
    [InlineData("PolynomialSurface", "BackgroundMedian", "ForegroundPolarity", "Sideways")]
    [InlineData("GaussianModel", "BackgroundMedian", "MaxGain", "0.5")]
    [InlineData("GaussianModel", "BackgroundMedian", "MaxGain", "Infinity")]
    [InlineData("GaussianModel", "BackgroundMedian", "MaxGain", "∞")]
    [InlineData("GaussianModel", "BackgroundMedian", "DarkOffset", "-1")]
    [InlineData("GaussianModel", "BackgroundMedian", "TargetLevelMode", "Unknown")]
    [InlineData("GaussianModel", "Fixed", "TargetLevel", "0")]
    [InlineData("MorphologicalBackground", "BackgroundMedian", "DownsampleFactor", "0")]
    public void ValidateParameters_WithInvalidActiveParameters_ShouldReturnInvalid(
        string method,
        string targetLevelMode,
        string paramName,
        string paramValue)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = method,
            ["TargetLevelMode"] = targetLevelMode,
            [paramName] = paramValue
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WhenFixedTargetLevelNotGreaterThanDarkOffset_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["DarkOffset"] = 40.0,
            ["TargetLevelMode"] = "Fixed",
            ["TargetLevel"] = 40.0
        });

        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public void ValidateParameters_WhenInactiveIgnoredParametersContainStaleValues_ShouldRemainValid()
    {
        var sut = CreateSut();
        var polyOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "PolynomialSurface",
            ["KernelSize"] = 0, // ignored in PolynomialSurface
            ["DownsampleFactor"] = 99, // ignored in PolynomialSurface
            ["TargetLevelMode"] = "BackgroundMedian",
            ["TargetLevel"] = -5.0 // ignored when TargetLevelMode != Fixed
        });
        Assert.True(sut.ValidateParameters(polyOp).IsValid);

        var topHatOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "MorphologicalTopHat",
            ["KernelSize"] = 31,
            ["MaxGain"] = "invalid", // ignored in MorphologicalTopHat
            ["DarkOffset"] = -10.0, // ignored in MorphologicalTopHat
            ["TargetLevelMode"] = "Fixed",
            ["TargetLevel"] = 0.0 // ignored in MorphologicalTopHat
        });
        Assert.True(sut.ValidateParameters(topHatOp).IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInputOrBackground_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Method"] = "PolynomialSurface" });
        using var nanMat = new Mat(16, 16, MatType.CV_32FC1, Scalar.All(0.5));
        nanMat.Set(4, 4, float.NaN);
        using var nanImg = new ImageWrapper(nanMat.Clone());

        var nanResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(nanImg));
        Assert.False(nanResult.IsSuccess);
        Assert.StartsWith("IMAGE_NONFINITE_INPUT", nanResult.ErrorMessage, StringComparison.Ordinal);

        var divOp = CreateOperator(new Dictionary<string, object> { ["Method"] = "DivideByBackground" });
        using var okImg = new ImageWrapper(new Mat(16, 16, MatType.CV_64FC1, Scalar.All(0.5)));
        using var infBgMat = new Mat(16, 16, MatType.CV_64FC1, Scalar.All(0.5));
        infBgMat.Set(2, 2, double.PositiveInfinity);
        using var infBg = new ImageWrapper(infBgMat.Clone());

        var infBgResult = await sut.ExecuteAsync(divOp, new Dictionary<string, object>
        {
            ["Image"] = okImg,
            ["Background"] = infBg
        });
        Assert.False(infBgResult.IsSuccess);
        Assert.StartsWith("IMAGE_NONFINITE_INPUT", infBgResult.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_WithLargeDoubleDomainBeyondFloatMax_ShouldPreserveFinite64BitPrecision()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "DivideByBackground",
            ["MaxGain"] = 6.0
        });

        using var srcMat = new Mat(16, 24, MatType.CV_64FC1);
        using var bgMat = new Mat(16, 24, MatType.CV_64FC1);
        for (var y = 0; y < srcMat.Rows; y++)
        {
            for (var x = 0; x < srcMat.Cols; x++)
            {
                var bg = (1.0 + (double)x / (srcMat.Cols - 1)) * 1e45;
                bgMat.Set(y, x, bg);
                srcMat.Set(y, x, 0.5 * bg);
            }
        }

        using var srcImg = new ImageWrapper(srcMat.Clone());
        using var bgImg = new ImageWrapper(bgMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = srcImg,
            ["Background"] = bgImg
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var outMat = outImg.GetMat();
        Assert.Equal(MatType.CV_64FC1, outMat.Type());
        var expectedVal = 0.5 * Convert.ToDouble(result.OutputData["AppliedTargetLevel"]);
        for (var y = 0; y < outMat.Rows; y++)
        {
            for (var x = 0; x < outMat.Cols; x++)
            {
                var actual = outMat.At<double>(y, x);
                Assert.True(double.IsFinite(actual));
                Assert.InRange(actual, expectedVal * 0.999999, expectedVal * 1.000001);
            }
        }
    }

    private static ShadingCorrectionOperator CreateSut()
    {
        return new ShadingCorrectionOperator(Substitute.For<ILogger<ShadingCorrectionOperator>>());
    }

    [Fact]
    public async Task ExecuteAsync_WithPipeLabeledEnumOptions_ShouldValidateEvaluateContractAndExecute()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "PolynomialSurface|鲁棒多项式曲面",
            ["ColorMode"] = "PerChannel|逐通道独立处理",
            ["PolynomialOrder"] = "3|3阶曲面",
            ["ForegroundPolarity"] = "DarkForeground|暗目标(亮背景)",
            ["TargetLevelMode"] = "Fixed|固定电平",
            ["TargetLevel"] = 180.0
        });

        Assert.True(sut.ValidateParameters(op).IsValid);

        using var image = CreateColorGradientImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        Assert.True(
            ImageInputRuntimeContractEvaluator.TryValidate(
                typeof(ShadingCorrectionOperator),
                OperatorType.ShadingCorrection,
                op,
                inputs,
                out var contractError),
            contractError);

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        Assert.Equal("PolynomialSurface", result.OutputData["Method"]);
        Assert.Equal("PerChannel", result.OutputData["ColorMode"]);
    }

    [Theory]
    [InlineData("Method", "GaussianModel|")]
    [InlineData("Method", "|高斯背景模型")]
    [InlineData("Method", "GaussianModel|a|b")]
    [InlineData("ColorMode", "LumaOnly|")]
    public void ValidateParameters_WithMalformedPipeLabeledOption_ShouldFailClosed(string paramName, string malformedValue)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { [paramName] = malformedValue });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithMorphologicalTopHat_ShouldComputeStatsFromOpenedBackgroundNotRawInput()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "MorphologicalTopHat|形态学顶帽",
            ["KernelSize"] = 15
        });

        using var mat = new Mat(64, 64, MatType.CV_8UC1, new Scalar(60));
        Cv2.Rectangle(mat, new Rect(28, 28, 5, 5), new Scalar(240), -1);

        using var input = new ImageWrapper(mat.Clone());
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
        Assert.True(result.IsSuccess, result.ErrorMessage);

        var bgMax = Convert.ToDouble(result.OutputData!["BackgroundMax"]);
        var bgMin = Convert.ToDouble(result.OutputData["BackgroundMin"]);
        Assert.InRange(bgMin, 59.0, 61.0);
        Assert.InRange(bgMax, 59.0, 61.0);
    }

    [Fact]
    public async Task ValidateAndExecute_WithDuplicateCaseConflictingParameters_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Method"] = "GaussianModel" });
        op.AddParameter(new Parameter(Guid.NewGuid(), "method", "method", string.Empty, "string", "MorphologicalTopHat"));

        Assert.False(sut.ValidateParameters(op).IsValid);
        using var image = CreateGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledException()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Method"] = "GaussianModel" });
        using var image = CreateGradientImage();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token));
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ShadingCorrection", OperatorType.ShadingCorrection, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateGradientImage()
    {
        var mat = new Mat(120, 200, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var value = (byte)Math.Clamp((x * 255) / mat.Cols, 0, 255);
                mat.Set(y, x, new Vec3b(value, value, value));
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateColorGradientImage()
    {
        var mat = new Mat(120, 200, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var blue = (byte)Math.Clamp(x * 255 / Math.Max(1, mat.Cols - 1), 0, 255);
                var green = (byte)Math.Clamp(y * 255 / Math.Max(1, mat.Rows - 1), 0, 255);
                var red = (byte)Math.Clamp((x + y) * 255 / Math.Max(1, mat.Rows + mat.Cols - 2), 0, 255);
                mat.Set(y, x, new Vec3b(blue, green, red));
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateColorGradientImage16U()
    {
        var mat = new Mat(120, 200, MatType.CV_16UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var blue = (ushort)Math.Clamp(x * ushort.MaxValue / Math.Max(1, mat.Cols - 1), 0, ushort.MaxValue);
                var green = (ushort)Math.Clamp(y * ushort.MaxValue / Math.Max(1, mat.Rows - 1), 0, ushort.MaxValue);
                var red = (ushort)Math.Clamp((x + y) * ushort.MaxValue / Math.Max(1, mat.Rows + mat.Cols - 2), 0, ushort.MaxValue);
                mat.Set(y, x, new Vec3w(blue, green, red));
            }
        }

        return new ImageWrapper(mat);
    }
}
