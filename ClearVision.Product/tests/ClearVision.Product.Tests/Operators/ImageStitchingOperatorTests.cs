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
[Trait("Category", "Sprint6_Phase3")]
public class ImageStitchingOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeImageStitching()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ImageStitching, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_ManualMode_ShouldReturnMergedImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 25.0 },
            { "BlendMode", "Linear" }
        });

        using var img1 = CreateImage1();
        using var img2 = CreateImage2();
        var inputs = new Dictionary<string, object>
        {
            { "Image1", img1 },
            { "Image2", img2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(Convert.ToDouble(result.OutputData!["OverlapRatio"]) > 0);
        Assert.True(Convert.ToInt32(result.OutputData["Width"]) > 120);
        Assert.Equal("FeatherDistanceBlend", result.OutputData["BlendImplementation"]);
    }

    [Fact]
    public async Task ExecuteAsync_MultiBandMode_ShouldUseDifferentBlendImplementationThanLinear()
    {
        var sut = CreateSut();
        using var linearImg1 = CreateTexturedExposureImage(leftImage: true);
        using var linearImg2 = CreateTexturedExposureImage(leftImage: false);
        var linearInputs = new Dictionary<string, object>
        {
            { "Image1", linearImg1 },
            { "Image2", linearImg2 }
        };

        var linear = await sut.ExecuteAsync(CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 50.0 },
            { "BlendMode", "Linear" }
        }), linearInputs);

        using var multiBandImg1 = CreateTexturedExposureImage(leftImage: true);
        using var multiBandImg2 = CreateTexturedExposureImage(leftImage: false);
        var multiBandInputs = new Dictionary<string, object>
        {
            { "Image1", multiBandImg1 },
            { "Image2", multiBandImg2 }
        };

        var multiBand = await sut.ExecuteAsync(CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 50.0 },
            { "BlendMode", "MultiBand" }
        }), multiBandInputs);

        Assert.True(linear.IsSuccess);
        Assert.True(multiBand.IsSuccess);
        Assert.Equal("FeatherDistanceBlend", linear.OutputData!["BlendImplementation"]);
        Assert.Equal("LaplacianPyramidMultiBand", multiBand.OutputData!["BlendImplementation"]);

        var linearImage = Assert.IsType<ImageWrapper>(linear.OutputData["Image"]);
        var multiBandImage = Assert.IsType<ImageWrapper>(multiBand.OutputData["Image"]);
        using var diff = new Mat();
        Cv2.Absdiff(linearImage.GetMat(), multiBandImage.GetMat(), diff);
        var meanDiff = Cv2.Mean(diff);
        var totalMeanDiff = meanDiff.Val0 + meanDiff.Val1 + meanDiff.Val2;
        Assert.True(totalMeanDiff > 0.1, $"Expected MultiBand output to differ from Linear/Feather output, got mean diff {totalMeanDiff:F4}.");
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "HomographyOnly" } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    private static ImageStitchingOperator CreateSut()
    {
        return new ImageStitchingOperator(Substitute.For<ILogger<ImageStitchingOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageStitching", OperatorType.ImageStitching, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }

    private static ImageWrapper CreateImage1()
    {
        var mat = new Mat(80, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(20, 20, 60, 30), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateImage2()
    {
        var mat = new Mat(80, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(10, 20, 60, 30), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTexturedExposureImage(bool leftImage)
    {
        var mat = new Mat(96, 96, MatType.CV_8UC3, Scalar.Black);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var checker = ((x / 6) + (y / 6)) % 2 == 0 ? 70 : 0;
                var ramp = leftImage ? x : 95 - x;
                var exposure = leftImage ? 80 : 130;
                var value = (byte)Math.Clamp(exposure + checker + ramp, 0, 255);
                mat.Set(y, x, new Vec3b(value, (byte)Math.Clamp(value * 0.8, 0, 255), (byte)Math.Clamp(value * 0.6, 0, 255)));
            }
        }

        return new ImageWrapper(mat);
    }

    [Theory]
    [InlineData("Linear")]
    [InlineData("MultiBand")]
    public async Task ExecuteAsync_With16UAnd32FInputs_ShouldPreserveBitDepthAndSucceed(string blendMode)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 25.0 },
            { "BlendMode", blendMode }
        });

        using (var img1 = new ImageWrapper(new Mat(48, 64, MatType.CV_16UC3, new Scalar(12000, 18000, 24000))))
        using (var img2 = new ImageWrapper(new Mat(48, 64, MatType.CV_16UC3, new Scalar(16000, 22000, 28000))))
        {
            var result16 = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                { "Image1", img1 },
                { "Image2", img2 }
            });
            Assert.True(result16.IsSuccess, result16.ErrorMessage);
            using var stitched16 = Assert.IsType<ImageWrapper>(result16.OutputData!["Image"]);
            Assert.Equal(MatType.CV_16UC3, stitched16.GetMat().Type());
        }

        using (var img1 = new ImageWrapper(new Mat(48, 64, MatType.CV_32FC1, new Scalar(0.3))))
        using (var img2 = new ImageWrapper(new Mat(48, 64, MatType.CV_32FC1, new Scalar(0.6))))
        {
            var result32 = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                { "Image1", img1 },
                { "Image2", img2 }
            });
            Assert.True(result32.IsSuccess, result32.ErrorMessage);
            using var stitched32 = Assert.IsType<ImageWrapper>(result32.OutputData!["Image"]);
            Assert.Equal(MatType.CV_32FC1, stitched32.GetMat().Type());
        }
    }

    [Fact]
    public async Task ExecuteAsync_With32FNonFiniteInput_ShouldFailWithNonFiniteCode()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 20.0 },
            { "BlendMode", "Linear" }
        });

        var nanMat = new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5));
        nanMat.Set(5, 5, float.NaN);
        using var img1 = new ImageWrapper(nanMat);
        using var img2 = new ImageWrapper(new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5)));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Image1", img1 },
            { "Image2", img2 }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains(ImageStitchingCore.FailureCodeNonFiniteInput, result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WithTinyImagesInMultiBandMode_ShouldAdaptPyramidLevelsWithoutThrowing()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 50.0 },
            { "BlendMode", "MultiBand" }
        });

        using var img1 = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC3, new Scalar(80, 120, 160)));
        using var img2 = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC3, new Scalar(120, 160, 200)));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Image1", img1 },
            { "Image2", img2 }
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var stitched = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(MatType.CV_8UC3, stitched.GetMat().Type());
    }

    [Fact]
    public async Task ExecuteAsync_WithNonCanonicalLowercaseKeys_ShouldNormalizeAndSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 20.0 },
            { "BlendMode", "Linear" }
        });

        using var img1 = CreateImage1();
        using var img2 = CreateImage2();
        var inputs = new Dictionary<string, object>
        {
            { "image1", img1 },
            { "IMAGE2", img2 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(inputs.ContainsKey("Image1"));
        Assert.True(inputs.ContainsKey("Image2"));
        Assert.False(inputs.ContainsKey("image1"));
        Assert.False(inputs.ContainsKey("IMAGE2"));
    }

    [Fact]
    public async Task ExecuteAsync_WithPreCancelledToken_ShouldThrowOperationCanceledException()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "Manual" },
            { "OverlapPercent", 25.0 },
            { "BlendMode", "MultiBand" }
        });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var img1 = CreateImage1();
        using var img2 = CreateImage2();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                { "Image1", img1 },
                { "Image2", img2 }
            }, cts.Token));
    }

    [Fact]
    public void TryFeatureBasedStitch_WithValidDarkAndBlackPixelRegions_ShouldPreserveDarkPixelsWithoutHoles()
    {
        // 1. Direct verification: geometric mask keeps 100% of pixels valid regardless of dark image content
        using (var identity = Mat.Eye(3, 3, MatType.CV_64FC1).ToMat())
        using (var geometricMask = ImageStitchingOperator.CreateWarpedValidMask8U(new Size(60, 40), identity, new Size(60, 40)))
        {
            Assert.Equal(60 * 40, Cv2.CountNonZero(geometricMask));
        }

        // 2. End-to-end feature stitch on textured panorama containing legitimate pure black (0) and dark (1) regions
        using var panorama = CreateTexturedPanoramaWithDarkRegions();
        using var src1 = new Mat(panorama, new Rect(0, 0, 260, 240)).Clone();
        using var src2 = new Mat(panorama, new Rect(100, 0, 260, 240)).Clone();

        var ok = ImageStitchingOperator.TryFeatureBasedStitch(
            src1,
            src2,
            ImageStitchingBlendMode.Linear,
            CancellationToken.None,
            out var stitched,
            out var overlapRatio,
            out var failureReason);

        using var stitchedMat = stitched;
        Assert.True(ok, failureReason);
        Assert.NotNull(stitchedMat);
        Assert.InRange(stitchedMat!.Width, 350, 370);
        Assert.InRange(stitchedMat.Height, 230, 250);

        // Theoretical geometric overlap ratio = (160 * 240) / (360 * 240) = 0.444...
        Assert.InRange(overlapRatio, 0.38, 0.50);

        // Non-overlapping left dark region (value = 1) must NOT be dropped as a hole to 0
        using (var leftDarkCenter = new Mat(stitchedMat, new Rect(36, 106, 12, 12)))
        {
            var leftMean = Cv2.Mean(leftDarkCenter);
            Assert.InRange(leftMean.Val0, 0.9, 1.1);
            Assert.InRange(leftMean.Val1, 0.9, 1.1);
            Assert.InRange(leftMean.Val2, 0.9, 1.1);
        }

        // Non-overlapping right dark region (value = 1) must NOT be dropped as a hole to 0
        using (var rightDarkCenter = new Mat(stitchedMat, new Rect(stitchedMat.Width - 48, 106, 12, 12)))
        {
            var rightMean = Cv2.Mean(rightDarkCenter);
            Assert.InRange(rightMean.Val0, 0.9, 1.1);
            Assert.InRange(rightMean.Val1, 0.9, 1.1);
            Assert.InRange(rightMean.Val2, 0.9, 1.1);
        }

        // Overlapping pure black (0) and dark (1) regions remain exact without holes or drift
        using (var overlapBlackCenter = new Mat(stitchedMat, new Rect(170, 36, 12, 12)))
        {
            var blackMean = Cv2.Mean(overlapBlackCenter);
            Assert.InRange(blackMean.Val0, 0.0, 0.1);
            Assert.InRange(blackMean.Val1, 0.0, 0.1);
            Assert.InRange(blackMean.Val2, 0.0, 0.1);
        }

        using (var overlapDarkCenter = new Mat(stitchedMat, new Rect(170, 192, 12, 12)))
        {
            var overlapDarkMean = Cv2.Mean(overlapDarkCenter);
            Assert.InRange(overlapDarkMean.Val0, 0.9, 1.1);
            Assert.InRange(overlapDarkMean.Val1, 0.9, 1.1);
            Assert.InRange(overlapDarkMean.Val2, 0.9, 1.1);
        }
    }

    [Fact]
    public void TryEstimateValidatedHomography_WithLowInliersOrOutlierDominatedMatches_ShouldReject_AndHighInliersShouldPass()
    {
        // Case 1: Only 6 consistent translation matches + 18 gross outliers -> rejected (inlier count < 8)
        var (lowCountSrc, lowCountDst) = BuildSyntheticMatchSet(inlierCols: 3, inlierRows: 2, outlierCount: 18, seed: 202601);
        var lowCountOk = ImageStitchingOperator.TryEstimateValidatedHomography(
            lowCountSrc,
            lowCountDst,
            out var lowCountH,
            out _,
            out _,
            out var lowCountReason);
        lowCountH?.Dispose();
        Assert.False(lowCountOk);
        Assert.Contains("RANSAC", lowCountReason, StringComparison.OrdinalIgnoreCase);

        // Case 2: 9 consistent matches (>= 8) + 36 gross outliers (inlier ratio = 20% < 25%) -> rejected
        var (lowRatioSrc, lowRatioDst) = BuildSyntheticMatchSet(inlierCols: 3, inlierRows: 3, outlierCount: 36, seed: 202602);
        var lowRatioOk = ImageStitchingOperator.TryEstimateValidatedHomography(
            lowRatioSrc,
            lowRatioDst,
            out var lowRatioH,
            out _,
            out _,
            out var lowRatioReason);
        lowRatioH?.Dispose();
        Assert.False(lowRatioOk);
        Assert.Contains("RANSAC", lowRatioReason, StringComparison.OrdinalIgnoreCase);

        // Case 3: 16 consistent matches + 2 outliers (inlier ratio = 88.9%) -> accepted
        var (goodSrc, goodDst) = BuildSyntheticMatchSet(inlierCols: 4, inlierRows: 4, outlierCount: 2, seed: 202603);
        var goodOk = ImageStitchingOperator.TryEstimateValidatedHomography(
            goodSrc,
            goodDst,
            out var goodH,
            out var inlierCount,
            out var inlierRatio,
            out var goodReason);
        using var goodHomography = goodH;
        Assert.True(goodOk, goodReason);
        Assert.NotNull(goodHomography);
        Assert.True(inlierCount >= 16);
        Assert.True(inlierRatio >= 0.85);
    }

    [Fact]
    public void FeatherBlend_AndCreateFeatherWeight_ShouldSmoothlyBlendOverlapAndPreserveNonOverlapExactValues()
    {
        const int height = 40;
        const int width = 120;

        using var mask1 = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
        using var mask2 = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
        using (var roi1 = new Mat(mask1, new Rect(0, 4, 80, 32)))
        using (var roi2 = new Mat(mask2, new Rect(40, 4, 80, 32)))
        {
            roi1.SetTo(Scalar.White);
            roi2.SetTo(Scalar.White);
        }

        // 1. CV_8UC3 smooth overlap transition + exact non-overlap preservation (including dark value 1)
        using (var first8 = new Mat(height, width, MatType.CV_8UC3, Scalar.Black))
        using (var second8 = new Mat(height, width, MatType.CV_8UC3, Scalar.Black))
        {
            using (var r1 = new Mat(first8, new Rect(0, 4, 80, 32)))
            using (var darkR1 = new Mat(first8, new Rect(5, 10, 10, 10)))
            using (var r2 = new Mat(second8, new Rect(40, 4, 80, 32)))
            using (var exactR2 = new Mat(second8, new Rect(95, 10, 10, 10)))
            {
                r1.SetTo(new Scalar(200, 100, 50));
                darkR1.SetTo(new Scalar(1, 1, 1));
                r2.SetTo(new Scalar(20, 220, 250));
                exactR2.SetTo(new Scalar(7, 13, 19));
            }

            using var blended8 = ImageStitchingOperator.FeatherBlend(first8, second8, mask1, mask2, CancellationToken.None);
            Assert.Equal(new Vec3b(0, 0, 0), blended8.At<Vec3b>(0, 60));
            Assert.Equal(new Vec3b(1, 1, 1), blended8.At<Vec3b>(15, 10));
            Assert.Equal(new Vec3b(200, 100, 50), blended8.At<Vec3b>(20, 25));
            Assert.Equal(new Vec3b(7, 13, 19), blended8.At<Vec3b>(15, 100));
            Assert.Equal(new Vec3b(20, 220, 250), blended8.At<Vec3b>(20, 85));

            var c42 = blended8.At<Vec3b>(20, 42).Item0;
            var c50 = blended8.At<Vec3b>(20, 50).Item0;
            var c60 = blended8.At<Vec3b>(20, 60).Item0;
            var c70 = blended8.At<Vec3b>(20, 70).Item0;
            var c78 = blended8.At<Vec3b>(20, 78).Item0;
            Assert.True(c42 > c50 && c50 > c60 && c60 > c70 && c70 > c78,
                $"Expected monotonic feather transition across overlap, got [{c42}, {c50}, {c60}, {c70}, {c78}].");
            Assert.InRange(c60, 95, 125);
        }

        // 2. Weight map verification (MultiBand input)
        using (var weight = ImageStitchingOperator.CreateFeatherWeight(mask1, mask2, CancellationToken.None))
        {
            Assert.Equal(0.0, (double)weight.At<float>(0, 60), 5);
            Assert.Equal(1.0, (double)weight.At<float>(20, 20), 5);
            Assert.Equal(0.0, (double)weight.At<float>(20, 100), 5);

            var w42 = weight.At<float>(20, 42);
            var w50 = weight.At<float>(20, 50);
            var w60 = weight.At<float>(20, 60);
            var w70 = weight.At<float>(20, 70);
            var w78 = weight.At<float>(20, 78);
            Assert.True(w42 > w50 && w50 > w60 && w60 > w70 && w70 > w78,
                $"Expected monotonic feather weights, got [{w42:F3}, {w50:F3}, {w60:F3}, {w70:F3}, {w78:F3}].");
            Assert.InRange(w60, 0.45f, 0.55f);
        }

        // 3. CV_32FC1 exact non-overlap preservation and finite overlap blending
        using (var first32 = new Mat(height, width, MatType.CV_32FC1, Scalar.All(0.0)))
        using (var second32 = new Mat(height, width, MatType.CV_32FC1, Scalar.All(0.0)))
        {
            using (var r1 = new Mat(first32, new Rect(0, 4, 80, 32)))
            using (var leftUnique = new Mat(first32, new Rect(0, 4, 40, 32)))
            using (var r2 = new Mat(second32, new Rect(40, 4, 80, 32)))
            using (var rightUnique = new Mat(second32, new Rect(80, 4, 40, 32)))
            {
                r1.SetTo(Scalar.All(1.0));
                leftUnique.SetTo(Scalar.All(0.123456));
                r2.SetTo(Scalar.All(0.0));
                rightUnique.SetTo(Scalar.All(0.876543));
            }

            using var blended32 = ImageStitchingOperator.FeatherBlend(first32, second32, mask1, mask2, CancellationToken.None);
            Assert.True(Cv2.CheckRange(blended32, quiet: true));
            Assert.Equal(0.123456f, blended32.At<float>(20, 20));
            Assert.Equal(0.876543f, blended32.At<float>(20, 100));
            Assert.InRange(blended32.At<float>(20, 60), 0.45f, 0.55f);
        }
    }

    private static Mat CreateTexturedPanoramaWithDarkRegions()
    {
        var panorama = new Mat(240, 360, MatType.CV_8UC3, new Scalar(40, 45, 50));
        var rng = new Random(2026);
        for (var i = 0; i < 180; i++)
        {
            var x = rng.Next(4, 340);
            var y = rng.Next(4, 220);
            var w = rng.Next(8, 28);
            var h = rng.Next(8, 28);
            var color = new Scalar(rng.Next(60, 250), rng.Next(60, 250), rng.Next(60, 250));
            if (i % 3 == 0)
            {
                Cv2.Rectangle(panorama, new Rect(x, y, w, h), color, -1);
                Cv2.Rectangle(panorama, new Rect(x, y, w, h), new Scalar(255 - color.Val0, 255 - color.Val1, 255 - color.Val2), 1);
            }
            else if (i % 3 == 1)
            {
                Cv2.Circle(panorama, new Point(x, y), rng.Next(4, 14), color, -1);
            }
            else
            {
                Cv2.Line(panorama, new Point(x, y), new Point(Math.Min(355, x + w), Math.Min(235, y + h)), color, 2);
            }
        }

        // Paint clean legitimate dark (1) and pure black (0) regions after texture generation
        Cv2.Rectangle(panorama, new Rect(20, 90, 44, 44), new Scalar(1, 1, 1), -1);
        Cv2.Rectangle(panorama, new Rect(156, 22, 40, 40), new Scalar(0, 0, 0), -1);
        Cv2.Rectangle(panorama, new Rect(156, 178, 40, 40), new Scalar(1, 1, 1), -1);
        Cv2.Rectangle(panorama, new Rect(296, 90, 44, 44), new Scalar(1, 1, 1), -1);
        return panorama;
    }

    private static (Point2f[] Src, Point2f[] Dst) BuildSyntheticMatchSet(
        int inlierCols,
        int inlierRows,
        int outlierCount,
        int seed)
    {
        var total = (inlierCols * inlierRows) + outlierCount;
        var src = new Point2f[total];
        var dst = new Point2f[total];
        var idx = 0;

        for (var r = 0; r < inlierRows; r++)
        {
            for (var c = 0; c < inlierCols; c++)
            {
                var x = 40f + (c * 55f) + ((r % 2) * 11f);
                var y = 35f + (r * 50f) + ((c % 2) * 7f);
                src[idx] = new Point2f(x, y);
                dst[idx] = new Point2f(x + 40f, y + 10f);
                idx++;
            }
        }

        var rng = new Random(seed);
        for (var i = 0; i < outlierCount; i++)
        {
            var sx = (float)(rng.NextDouble() * 600.0);
            var sy = (float)(rng.NextDouble() * 600.0);
            float dx;
            float dy;
            do
            {
                dx = (float)(rng.NextDouble() * 900.0);
                dy = (float)(rng.NextDouble() * 900.0);
            }
            while (Math.Abs((dx - sx) - 40f) < 80f && Math.Abs((dy - sy) - 10f) < 80f);

            src[idx] = new Point2f(sx, sy);
            dst[idx] = new Point2f(dx, dy);
            idx++;
        }

        return (src, dst);
    }

    [Fact]
    public async Task ExecuteAsync_FeatureBasedFallbackAndUniformMultiBand_ShouldReportManualFallbackAndAvoidDarkHalo()
    {
        var sut = CreateSut();
        // 1. 纯色无特征图走 FeatureBased 时必须回退并诚实报告 ManualFallback + FallbackTriggered=true
        var fallbackOp = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "FeatureBased" },
            { "BlendMode", "MultiBand" },
            { "OverlapPercent", 20.0 }
        });
        using var flat1 = new ImageWrapper(new Mat(80, 120, MatType.CV_8UC3, new Scalar(200, 200, 200)));
        using var flat2 = new ImageWrapper(new Mat(80, 120, MatType.CV_8UC3, new Scalar(200, 200, 200)));
        var res = await sut.ExecuteAsync(fallbackOp, new Dictionary<string, object>
        {
            { "Image1", flat1 },
            { "Image2", flat2 }
        });

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal("ManualFallback", res.OutputData!["MethodApplied"]);
        Assert.Equal(true, res.OutputData["FallbackTriggered"]);

        // 2. 相同常值亮图做 MultiBand 融合时，不能因掩膜外黑背景渗入而在拼缝或内部出现暗晕/振铃
        using var outImg = Assert.IsType<ImageWrapper>(res.OutputData["Image"]);
        using var gray = new Mat();
        Cv2.CvtColor(outImg.GetMat(), gray, ColorConversionCodes.BGR2GRAY);
        Cv2.MinMaxLoc(gray, out double minVal, out double maxVal);
        Assert.InRange(minVal, 198.0, 202.0);
        Assert.InRange(maxVal, 198.0, 202.0);
    }
}
