using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Industrial_Remediation")]
public class ColorDetectionOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_WithLabDeltaEMode_ShouldReturnNearZeroDeltaEForMatchingReference()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDeltaE" },
            { "DeltaEMethod", "CIEDE2000" },
            { "RoiW", 40 },
            { "RoiH", 40 },
            { "WhiteBalanceTolerance", 5.0 }
        });

        using var image = CreateSolidColorImage(new Scalar(128, 128, 128));
        var lab = CieLabConverter.BgrToLab(128, 128, 128);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["ReferenceColor"] = new Dictionary<string, object>
        {
            { "L", lab.L },
            { "A", lab.A },
            { "B", lab.B }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        Assert.True(Convert.ToDouble(result.OutputData!["DeltaE"]) < 0.1);
        Assert.Equal("LabDeltaE", result.OutputData["AnalysisMode"]);
        Assert.Equal("Balanced", result.OutputData["WhiteBalanceStatus"]);
        Assert.True(result.OutputData.ContainsKey("MeanColor"));
    }

    [Fact]
    public async Task ExecuteAsync_WithHsvInspectionAndHueWrap_ShouldDetectRedCoverage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "HsvInspection" },
            { "HueLow", 170 },
            { "HueHigh", 10 },
            { "SatLow", 150 },
            { "SatHigh", 255 },
            { "ValLow", 150 },
            { "ValHigh", 255 }
        });

        using var image = CreateSolidColorImage(new Scalar(0, 0, 255));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        Assert.True(Convert.ToDouble(result.OutputData!["Coverage"]) > 0.95);
        Assert.Equal("HsvInspection", result.OutputData["AnalysisMode"]);
        Assert.Equal("HSV", result.OutputData["ColorSpace"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithLabDeltaEModeAndPartialReferenceInput_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDeltaE" },
            { "DeltaEMethod", "CIEDE2000" },
            { "RoiW", 40 },
            { "RoiH", 40 }
        });

        using var image = CreateSolidColorImage(new Scalar(255, 0, 0));
        var lab = CieLabConverter.BgrToLab(255, 0, 0);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["ReferenceColor"] = new Dictionary<string, object>
        {
            { "L", lab.L },
            { "A", lab.A }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("requires a complete reference color", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithLabDeltaEModeAndPartialReferenceParameters_ShouldFailClosed()
    {
        var sut = CreateSut();
        using var image = CreateSolidColorImage(new Scalar(255, 0, 0));
        var lab = CieLabConverter.BgrToLab(255, 0, 0);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDeltaE" },
            { "DeltaEMethod", "CIEDE2000" },
            { "RefL", lab.L },
            { "RefA", lab.A },
            { "RoiW", 40 },
            { "RoiH", 40 }
        });

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Contains("requires a complete reference color", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateParameters_WithInvalidAnalysisMode_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDistance" }
        });

        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithUnknownAnalysisMode_ShouldFailClosedInsteadOfFallingBackToAverage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDistance" }
        });

        using var image = CreateSolidColorImage(new Scalar(128, 128, 128));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Contains("AnalysisMode", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithLabDeltaE_PartialReferencePort_EvenWhenRefParamsAreComplete_ShouldFailClosed()
    {
        var sut = CreateSut();
        var fallbackLab = CieLabConverter.BgrToLab(0, 255, 0);
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDeltaE" },
            { "DeltaEMethod", "CIEDE2000" },
            { "RefL", fallbackLab.L },
            { "RefA", fallbackLab.A },
            { "RefB", fallbackLab.B }
        });

        using var image = CreateSolidColorImage(new Scalar(0, 255, 0));
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["ReferenceColor"] = new Dictionary<string, object>
        {
            { "L", fallbackLab.L },
            { "A", fallbackLab.A }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("requires a complete reference color", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithDominantMode_SmallRoiAndDirtyHiddenParams_ShouldRemainDeterministicWithoutPhantomColors()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "Dominant" },
            { "DominantK", 5 },
            { "RoiX", 4 },
            { "RoiY", 4 },
            { "RoiW", 2 },
            { "RoiH", 2 },
            // Hidden parameters intentionally filled with invalid values
            { "ColorSpace", "INVALID" },
            { "DeltaEMethod", "INVALID" },
            { "SatLow", 250 },
            { "SatHigh", 10 },
            { "RefL", "NaN" }
        });

        using var mat = new Mat(20, 20, MatType.CV_8UC3, new Scalar(0, 0, 0));
        mat.Set(4, 4, new Vec3b(0, 0, 255));
        mat.Set(4, 5, new Vec3b(0, 0, 255));
        mat.Set(5, 4, new Vec3b(255, 0, 0));
        mat.Set(5, 5, new Vec3b(255, 0, 0));

        string? firstRunHexPair = null;
        for (var run = 0; run < 5; run++)
        {
            using var image = new ImageWrapper(mat.Clone());
            var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            Assert.True(result.IsSuccess, result.ErrorMessage);
            var dominant = Assert.IsType<List<Dictionary<string, object>>>(result.OutputData!["DominantColors"]);
            Assert.Equal(2, dominant.Count);
            Assert.Equal(0.5, Convert.ToDouble(dominant[0]["Percentage"]), 9);
            Assert.Equal(0.5, Convert.ToDouble(dominant[1]["Percentage"]), 9);

            var hexPair = $"{dominant[0]["Hex"]}|{dominant[1]["Hex"]}";
            Assert.Equal("#FF0000|#0000FF", hexPair);
            firstRunHexPair ??= hexPair;
            Assert.Equal(firstRunHexPair, hexPair);

            using var outImg = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        }
    }

    [Fact]
    public async Task ExecuteAsync_AcrossBgra16UAnd32FInputs_ShouldScaleByPhysicalSrgbDomainAndOutputCv8Uc3()
    {
        var sut = CreateSut();
        const byte b8 = 30, g8 = 90, r8 = 240;
        var expectedLab = CieLabConverter.BgrToLab(b8, g8, r8);

        var op = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "LabDeltaE" },
            { "DeltaEMethod", "CIEDE2000" },
            { "RefL", expectedLab.L },
            { "RefA", expectedLab.A },
            { "RefB", expectedLab.B }
        });

        using var bgr8 = new Mat(24, 24, MatType.CV_8UC3, new Scalar(b8, g8, r8));
        using var bgra8 = new Mat(24, 24, MatType.CV_8UC4, new Scalar(b8, g8, r8, 128));
        using var bgr16 = new Mat(24, 24, MatType.CV_16UC3, new Scalar(b8 * 257, g8 * 257, r8 * 257));
        using var bgra16 = new Mat(24, 24, MatType.CV_16UC4, new Scalar(b8 * 257, g8 * 257, r8 * 257, 65535));
        using var bgr32 = new Mat(24, 24, MatType.CV_32FC3, new Scalar(b8 / 255.0, g8 / 255.0, r8 / 255.0));
        using var bgra32 = new Mat(24, 24, MatType.CV_32FC4, new Scalar(b8 / 255.0, g8 / 255.0, r8 / 255.0, 1.0));

        foreach (var candidate in new[] { bgr8, bgra8, bgr16, bgra16, bgr32, bgra32 })
        {
            using var wrapper = new ImageWrapper(candidate.Clone());
            var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.True(Convert.ToDouble(result.OutputData!["DeltaE"]) < 0.05);
            using var outImg = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        }

        // Grayscale 16U and 32F in Average(HSV) mode
        var avgOp = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "Average" },
            { "ColorSpace", "HSV" }
        });
        using var gray16 = new Mat(16, 16, MatType.CV_16UC1, Scalar.All(128 * 257));
        using var gray32 = new Mat(16, 16, MatType.CV_32FC1, Scalar.All(128.0 / 255.0));
        foreach (var grayMat in new[] { gray16, gray32 })
        {
            using var wrapper = new ImageWrapper(grayMat.Clone());
            var result = await sut.ExecuteAsync(avgOp, TestHelpers.CreateImageInputs(wrapper));

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal("Balanced", result.OutputData!["WhiteBalanceStatus"]);
            var meanColor = Assert.IsType<Dictionary<string, object>>(result.OutputData["MeanColor"]);
            Assert.Equal(128.0, Convert.ToDouble(meanColor["Value"]), 1);
            using var outImg = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, outImg.GetMat().Type());
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFinite32F_UnsupportedDepths_OrTwoChannels_ShouldReturnStableErrorCodes()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "AnalysisMode", "Average" } });

        using var nan32 = new Mat(8, 8, MatType.CV_32FC3, new Scalar(0.5, 0.5, 0.5));
        nan32.Set(2, 3, new Vec3f(0.5f, float.NaN, 0.5f));
        using (var wrapper = new ImageWrapper(nan32.Clone()))
        {
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
            Assert.False(res.IsSuccess);
            Assert.StartsWith("IMAGE_NONFINITE_INPUT", res.ErrorMessage, StringComparison.Ordinal);
        }

        using var inf32 = new Mat(8, 8, MatType.CV_32FC1, Scalar.All(0.5));
        inf32.Set(0, 0, float.PositiveInfinity);
        using (var wrapper = new ImageWrapper(inf32.Clone()))
        {
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
            Assert.False(res.IsSuccess);
            Assert.StartsWith("IMAGE_NONFINITE_INPUT", res.ErrorMessage, StringComparison.Ordinal);
        }

        foreach (var unsupportedDepthType in new[] { MatType.CV_64FC3, MatType.CV_16SC1, MatType.CV_8SC3, MatType.CV_32SC1 })
        {
            using var badDepth = new Mat(8, 8, unsupportedDepthType, Scalar.All(10));
            using var wrapper = new ImageWrapper(badDepth.Clone());
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
            Assert.False(res.IsSuccess);
            Assert.StartsWith("IMAGE_DEPTH_UNSUPPORTED", res.ErrorMessage, StringComparison.Ordinal);
        }

        using var twoChannel = new Mat(8, 8, MatType.CV_8UC2, Scalar.All(64));
        using (var wrapper = new ImageWrapper(twoChannel.Clone()))
        {
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
            Assert.False(res.IsSuccess);
            Assert.StartsWith("IMAGE_CHANNELS_UNSUPPORTED", res.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithRangeMode_ShouldRejectInvertedBoundsAndHandleZeroMatchedMaskCleanly()
    {
        var sut = CreateSut();
        using var blueImage = CreateSolidColorImage(new Scalar(255, 0, 0));

        // Inverted SatLow > SatHigh must fail closed instead of silently returning zero coverage
        var invertedOp = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "Range" },
            { "ColorSpace", "HSV" },
            { "SatLow", 220 },
            { "SatHigh", 80 }
        });
        var invertedRes = await sut.ExecuteAsync(invertedOp, TestHelpers.CreateImageInputs(blueImage));
        Assert.False(invertedRes.IsSuccess);

        // Lab Range mode must reject wrapped HueLow > HueHigh
        using var blueImage2 = CreateSolidColorImage(new Scalar(255, 0, 0));
        var wrappedLabOp = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "Range" },
            { "ColorSpace", "Lab" },
            { "HueLow", 180 },
            { "HueHigh", 50 }
        });
        var wrappedLabRes = await sut.ExecuteAsync(wrappedLabOp, TestHelpers.CreateImageInputs(blueImage2));
        Assert.False(wrappedLabRes.IsSuccess);

        // Valid green range on pure blue image -> 0 matched pixels, Coverage = 0.0, MeanColor = (0,0,0)
        using var blueImage3 = CreateSolidColorImage(new Scalar(255, 0, 0));
        var zeroMatchOp = CreateOperator(new Dictionary<string, object>
        {
            { "AnalysisMode", "Range" },
            { "ColorSpace", "HSV" },
            { "HueLow", 50 },
            { "HueHigh", 70 },
            { "SatLow", 100 },
            { "SatHigh", 255 },
            { "ValLow", 100 },
            { "ValHigh", 255 }
        });
        var zeroMatchRes = await sut.ExecuteAsync(zeroMatchOp, TestHelpers.CreateImageInputs(blueImage3));
        Assert.True(zeroMatchRes.IsSuccess, zeroMatchRes.ErrorMessage);
        Assert.Equal(0.0, Convert.ToDouble(zeroMatchRes.OutputData!["Coverage"]), 12);
        var meanColor = Assert.IsType<Dictionary<string, object>>(zeroMatchRes.OutputData["MeanColor"]);
        Assert.Equal(0.0, Convert.ToDouble(meanColor["Channel1"]), 12);
        Assert.Equal(0.0, Convert.ToDouble(meanColor["Channel2"]), 12);
        Assert.Equal(0.0, Convert.ToDouble(meanColor["Channel3"]), 12);
        (zeroMatchRes.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    private static ColorDetectionOperator CreateSut()
    {
        return new ColorDetectionOperator(Substitute.For<ILogger<ColorDetectionOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ColorDetection", OperatorType.ColorDetection, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(TestHelpers.CreateParameter(name, value, "string"));
            }
        }

        return op;
    }

    private static ImageWrapper CreateSolidColorImage(Scalar color)
    {
        var mat = new Mat(60, 60, MatType.CV_8UC3, color);
        return new ImageWrapper(mat);
    }

    [Fact]
    public async Task ExecuteAsync_AverageHsvRedWrappingZero180Boundary_ShouldUseCircularHueMean()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["AnalysisMode"] = "Average",
            ["ColorSpace"] = "HSV"
        });

        // Left half: Hue=2 (red-orange), Right half: Hue=178 (red-magenta); arithmetic mean would be 90 (cyan!), circular mean is ~0 (red).
        using var hsv = new Mat(40, 40, MatType.CV_8UC3);
        using (var left = new Mat(hsv, new Rect(0, 0, 20, 40))) left.SetTo(new Scalar(2, 230, 220));
        using (var right = new Mat(hsv, new Rect(20, 0, 20, 40))) right.SetTo(new Scalar(178, 230, 220));
        using var bgr = new Mat();
        Cv2.CvtColor(hsv, bgr, ColorConversionCodes.HSV2BGR);

        using var wrapper = new ImageWrapper(bgr.Clone());
        var result = await CreateSut().ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var meanColor = (Dictionary<string, object>)result.OutputData!["MeanColor"];
        var meanHue = Convert.ToDouble(meanColor["Hue"]);
        var distFromRed = Math.Min(meanHue, 180.0 - meanHue);
        Assert.True(distFromRed < 5.0, $"Expected circular red hue near 0/180, got {meanHue}");
    }

    [Fact]
    public void ColorDifference_DeltaE00_WithVeryLargeFiniteChroma_ShouldStayFinite()
    {
        var c1 = new CieLab(50.0, 1e60, 1e60);
        var c2 = new CieLab(55.0, 1e60, 1e60);
        var de = ColorDifference.DeltaE00(c1, c2);
        Assert.True(double.IsFinite(de));
        Assert.True(de >= 0.0);
    }
}
