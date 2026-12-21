using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint5_Phase2")]
public class GapMeasurementOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeGapMeasurement()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.GapMeasurement, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithPointList_ShouldReturnGapStatistics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Direction", "Horizontal" } });
        var points = new List<Position>
        {
            new(10, 20),
            new(20, 20),
            new(35, 20),
            new(50, 20)
        };

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Points", points } });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);

        var gaps = Assert.IsType<List<double>>(result.OutputData!["Gaps"]);
        Assert.Equal(3, gaps.Count);
        Assert.Equal(10.0, gaps[0], 6);
        Assert.Equal(15.0, gaps[1], 6);
        Assert.Equal(15.0, gaps[2], 6);
        Assert.Equal(13.333333, Convert.ToDouble(result.OutputData["MeanGap"]), 3);
        Assert.Equal(3, Convert.ToInt32(result.OutputData["Count"]));
        Assert.Equal("OK", result.OutputData["StatusCode"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutImageOrPoints_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var result = await sut.ExecuteAsync(op, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("Image or Points", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public void ValidateParameters_WithInvalidRange_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinGap", 20.0 },
            { "MaxGap", 10.0 }
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WithInvalidOutlierSigma_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "OutlierSigmaK", 0.1 }
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutlierDominatedProjection_ShouldKeepRegularGapPeaks()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "ExpectedCount", 2 }
        });

        using var profileImage = new Mat(60, 200, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(profileImage, new Point(30, 0), new Point(30, 59), new Scalar(30), 1);
        Cv2.Line(profileImage, new Point(70, 0), new Point(70, 59), new Scalar(30), 1);
        Cv2.Line(profileImage, new Point(110, 0), new Point(110, 59), new Scalar(30), 1);
        Cv2.Rectangle(profileImage, new Rect(160, 0, 20, 60), new Scalar(255), -1);

        using var image = new ImageWrapper(profileImage.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);

        var gaps = Assert.IsType<List<double>>(result.OutputData!["Gaps"]);
        Assert.Equal(2, gaps.Count);
        Assert.InRange(gaps[0], 35.0, 45.0);
        Assert.InRange(gaps[1], 35.0, 45.0);
        Assert.True(result.OutputData.ContainsKey("P95Gap"));
        Assert.True(result.OutputData.ContainsKey("StdDev"));
        Assert.True(result.OutputData.ContainsKey("ValidSampleRate"));
    }

    [Fact]
    public async Task ExecuteAsync_WithLowContrastImage_ShouldReturnLowContrastFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "RobustMode", true }
        });

        using var lowContrast = new Mat(120, 200, MatType.CV_8UC1, new Scalar(120));
        using var image = new ImageWrapper(lowContrast.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        Assert.False(result.IsSuccess);
        Assert.Contains("LowContrast", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentStripeWidths_ShouldMeasureEdgeToEdgeGapInsteadOfCenterPitch()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" }
        });

        using var profileImage = new Mat(80, 120, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(profileImage, new Rect(20, 10, 10, 60), new Scalar(220), -1);
        Cv2.Rectangle(profileImage, new Rect(50, 10, 20, 60), new Scalar(220), -1);
        using var image = new ImageWrapper(profileImage.Clone());

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var gaps = Assert.IsType<List<double>>(result.OutputData!["Gaps"]);
        Assert.Single(gaps);
        Assert.InRange(gaps[0], 18.0, 22.0);
        Assert.InRange(Convert.ToDouble(result.OutputData["MeanGap"]), 18.0, 22.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithIndustrialStripePattern_ShouldMeetIndustrialTolerance()
    {
        const double expectedGap = 18.5;
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "ExpectedCount", 2 },
            { "RobustMode", true },
            { "MultiScanCount", 16 },
            { "MinValidSamples", 2 }
        });

        using var image = IndustrialMeasurementSceneFactory.CreateStripesImage(
            width: 140,
            height: 80,
            stripes: new[]
            {
                (20.0, 30.0, 10.0, 70.0),
                (48.5, 63.5, 10.0, 70.0),
                (82.0, 92.0, 10.0, 70.0)
            });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var gaps = Assert.IsType<List<double>>(result.OutputData!["Gaps"]);
        Assert.Equal(2, gaps.Count);
        gaps.Should().OnlyContain(gap => Math.Abs(gap - expectedGap) <= 0.15);
        Convert.ToDouble(result.OutputData["MeanGap"]).Should().BeApproximately(expectedGap, 0.15);
        Convert.ToDouble(result.OutputData["P95Gap"]).Should().BeLessThan(expectedGap + 0.30);
        Convert.ToDouble(result.OutputData["StdDev"]).Should().BeLessThan(0.15);
        Convert.ToDouble(result.OutputData["ValidSampleRate"]).Should().BeApproximately(1.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_WithSmallOrthogonalHeightBelowMultiScanCount_ShouldMeasureAccuratelyWithoutSubBandDistortion()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "MultiScanCount", 32 },
            { "RobustMode", true }
        });

        using var tinyStrip = new Mat(3, 150, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(tinyStrip, new Rect(20, 0, 10, 3), new Scalar(230), -1);
        Cv2.Rectangle(tinyStrip, new Rect(50, 0, 10, 3), new Scalar(230), -1);
        Cv2.Rectangle(tinyStrip, new Rect(80, 0, 10, 3), new Scalar(230), -1);
        Cv2.Rectangle(tinyStrip, new Rect(110, 0, 10, 3), new Scalar(230), -1);

        using var image = new ImageWrapper(tinyStrip.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var gaps = result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject;
        gaps.Should().HaveCount(3);
        gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);
        using var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.GetMat().Channels().Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraMultiChannelInputAndZeroMadMissingStripeOutlier_ShouldRejectOutlierGap()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "RobustMode", true },
            { "OutlierSigmaK", 3.0 }
        });

        using var bgra = new Mat(60, 260, MatType.CV_8UC4, new Scalar(10, 10, 10, 255));
        int[] stripeXs = [15, 45, 75, 105, 135, 195]; // four 20px gaps + one 50px missing-stripe outlier (MAD == 0)
        foreach (var x in stripeXs)
        {
            Cv2.Rectangle(bgra, new Rect(x, 6, 10, 48), new Scalar(235, 235, 235, 255), -1);
        }

        using var image = new ImageWrapper(bgra.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var gaps = result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject;
        gaps.Should().HaveCount(4);
        gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);
        using var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.GetMat().Channels().Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidActiveParametersOrCanceledToken_ShouldFailOrCancelAndIgnoreInactiveOutlierSigmaK()
    {
        var sut = CreateSut();
        using var baseMat = new Mat(60, 120, MatType.CV_8UC3, new Scalar(0, 0, 0));
        Cv2.Rectangle(baseMat, new Rect(20, 8, 10, 44), new Scalar(230, 230, 230), -1);
        Cv2.Rectangle(baseMat, new Rect(50, 8, 10, 44), new Scalar(230, 230, 230), -1);
        Cv2.Rectangle(baseMat, new Rect(80, 8, 10, 44), new Scalar(230, 230, 230), -1);

        // Inactive OutlierSigmaK when RobustMode == false must be ignored and succeed on BGR input
        using (var okImg = new ImageWrapper(baseMat.Clone()))
        {
            var nonRobustOp = CreateOperator(new Dictionary<string, object>
            {
                { "Direction", "Horizontal" },
                { "RobustMode", false },
                { "OutlierSigmaK", "NaN" }
            });
            var ok = await sut.ExecuteAsync(nonRobustOp, new Dictionary<string, object> { { "Image", okImg } });
            ok.IsSuccess.Should().BeTrue(ok.ErrorMessage);
        }

        // Invalid cross-parameter MinGap > MaxGap and non-finite MinGap must fail in ExecuteAsync
        using (var badImg = new ImageWrapper(baseMat.Clone()))
        {
            var badRangeOp = CreateOperator(new Dictionary<string, object>
            {
                { "MinGap", 40.0 },
                { "MaxGap", 15.0 }
            });
            var badRange = await sut.ExecuteAsync(badRangeOp, new Dictionary<string, object> { { "Image", badImg } });
            badRange.IsSuccess.Should().BeFalse();
        }

        using (var nanImg = new ImageWrapper(baseMat.Clone()))
        {
            var nanOp = CreateOperator(new Dictionary<string, object> { { "MinGap", "NaN" } });
            var nanRes = await sut.ExecuteAsync(nanOp, new Dictionary<string, object> { { "Image", nanImg } });
            nanRes.IsSuccess.Should().BeFalse();
        }

        // Pre-canceled CancellationToken must throw OperationCanceledException
        using var cancelImg = new ImageWrapper(baseMat.Clone());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object> { { "Image", cancelImg } }, cts.Token));
    }

    [Theory]
    [InlineData("CV_16SC3")]
    [InlineData("CV_16SC4")]
    [InlineData("CV_64FC3")]
    [InlineData("CV_64FC4")]
    public async Task ExecuteAsync_WithMultiChannel16SOr64FInput_ShouldMeasureWithoutCvtColorCrash(string matTypeName)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "RobustMode", true }
        });

        var matType = matTypeName switch
        {
            "CV_16SC3" => MatType.CV_16SC3,
            "CV_16SC4" => MatType.CV_16SC4,
            "CV_64FC3" => MatType.CV_64FC3,
            "CV_64FC4" => MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName), matTypeName, null)
        };
        using var src = new Mat(60, 140, matType, new Scalar(10, 10, 10, 255));
        Cv2.Rectangle(src, new Rect(20, 8, 10, 44), new Scalar(230, 230, 230, 255), -1);
        Cv2.Rectangle(src, new Rect(50, 8, 10, 44), new Scalar(230, 230, 230, 255), -1);
        Cv2.Rectangle(src, new Rect(80, 8, 10, 44), new Scalar(230, 230, 230, 255), -1);

        using var image = new ImageWrapper(src.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var gaps = result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject;
        gaps.Should().HaveCount(2);
        gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);
        using var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrDoubleImage_ShouldFailWithImageNonFiniteInput()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Direction", "Horizontal" } });

        using (var nanMat = new Mat(40, 80, MatType.CV_32FC1, new Scalar(50.0)))
        {
            nanMat.Set(10, 10, float.NaN);
            using var image = new ImageWrapper(nanMat.Clone());
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        using (var infMat = new Mat(40, 80, MatType.CV_64FC1, new Scalar(50.0)))
        {
            infMat.Set(10, 10, double.PositiveInfinity);
            using var image = new ImageWrapper(infMat.Clone());
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedChannelsOrDepth_ShouldFailWithContractCode()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Direction", "Horizontal" } });

        using (var twoCh = new Mat(40, 80, MatType.CV_8UC2, new Scalar(10, 20)))
        {
            using var image = new ImageWrapper(twoCh.Clone());
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }

        using (var s8 = new Mat(40, 80, MatType.CV_8SC1, new Scalar(10)))
        {
            using var image = new ImageWrapper(s8.Clone());
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }

        using (var s32 = new Mat(40, 80, MatType.CV_32SC1, new Scalar(10)))
        {
            using var image = new ImageWrapper(s32.Clone());
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPointsOnlyAndExtraInjectedKeys_ShouldSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Direction", "Horizontal" } });
        var inputs = new Dictionary<string, object>
        {
            { "Points", new List<Position> { new(10, 20), new(30, 20), new(50, 20) } },
            { "Direction", "Horizontal" },
            { "MinGap", 5.0 },
            { "__spatial_context__", "spatial-metadata" }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject.Should().Equal(20.0, 20.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithImageAndExtraInjectedKeys_ShouldSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Direction", "Horizontal" } });

        using var src = new Mat(60, 120, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(src, new Rect(20, 8, 10, 44), new Scalar(220), -1);
        Cv2.Rectangle(src, new Rect(50, 8, 10, 44), new Scalar(220), -1);
        Cv2.Rectangle(src, new Rect(80, 8, 10, 44), new Scalar(220), -1);

        using var image = new ImageWrapper(src.Clone());
        var inputs = new Dictionary<string, object>
        {
            { "image", image },
            { "Direction", "Horizontal" },
            { "MinGap", 10.0 },
            { "__spatial_context__", "spatial-metadata" }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var gaps = result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject;
        gaps.Should().HaveCount(2);
        gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);
        inputs.Should().ContainKey("Image");
        inputs.Should().ContainKey("__spatial_context__");
    }

    [Fact]
    public async Task ExecuteAsync_WithWide20000x64Canvas_ShouldMeasureAndDrawWithoutOverflow()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "RobustMode", true }
        });

        using var wide = new Mat(64, 20_000, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(wide, new Rect(18_200, 8, 10, 48), new Scalar(230), -1);
        Cv2.Rectangle(wide, new Rect(18_230, 8, 10, 48), new Scalar(230), -1);
        Cv2.Rectangle(wide, new Rect(18_260, 8, 10, 48), new Scalar(230), -1);

        using var image = new ImageWrapper(wide.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { { "Image", image } });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var gaps = result.OutputData!["Gaps"].Should().BeOfType<List<double>>().Subject;
        gaps.Should().HaveCount(2);
        gaps.Should().OnlyContain(g => g >= 18.0 && g <= 22.0);
        using var outWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.GetMat().Cols.Should().Be(20_000);
        outWrapper.GetMat().Rows.Should().Be(64);
    }

    private static GapMeasurementOperator CreateSut()
    {
        return new GapMeasurementOperator(Substitute.For<ILogger<GapMeasurementOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("GapMeasurement", OperatorType.GapMeasurement, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }
}
