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
public class PolarUnwrapOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBePolarUnwrap()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.PolarUnwrap, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithValidRingImage_ShouldReturnUnwrappedImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "CenterX", 60 },
            { "CenterY", 60 },
            { "InnerRadius", 20 },
            { "OuterRadius", 50 },
            { "OutputWidth", 180 }
        });

        using var image = CreateRingImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(180, Convert.ToInt32(result.OutputData!["Width"]));
        Assert.Equal(30, Convert.ToInt32(result.OutputData["Height"]));

        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        var outputMat = outputImage.GetMat();
        Assert.Equal(180, outputMat.Width);
        Assert.Equal(30, outputMat.Height);
    }

    [Fact]
    public void ValidateParameters_WithInvalidRadii_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "InnerRadius", 50 },
            { "OuterRadius", 20 }
        });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WithoutOuterRadius_ShouldUseMetadataDefault()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "InnerRadius", 20 }
        });

        var validation = sut.ValidateParameters(op);

        Assert.True(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutOuterRadius_ShouldUseMetadataDefault()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "InnerRadius", 20 },
            { "OutputWidth", 180 },
            { "UseWarpPolar", false }
        });

        using var image = CreateRingImage(300);
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(180, Convert.ToInt32(result.OutputData!["Width"]));
        Assert.Equal(80, Convert.ToInt32(result.OutputData["Height"]));
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        Assert.Equal(180, outputImage.GetMat().Width);
        Assert.Equal(80, outputImage.GetMat().Height);
    }

    [Fact]
    public async Task ExecuteAsync_FullCircleWarpPolarAndRemap_ShouldBePixelIdenticalIncludingOutOfBoundsAndShiftedStart()
    {
        var sut = CreateSut();
        using var srcMat = new Mat(120, 140, MatType.CV_16UC4);
        for (var y = 0; y < srcMat.Rows; y++)
        {
            for (var x = 0; x < srcMat.Cols; x++)
            {
                srcMat.Set(y, x, new Vec4w(
                    (ushort)((x * 311) % 65535),
                    (ushort)((y * 421) % 65535),
                    (ushort)(((x + y) * 257) % 65535),
                    50000));
            }
        }

        // Near-edge center (18, 22) with OuterRadius=55 exercises out-of-bounds zero fill (WarpFillOutliers vs Scalar.All(0))
        // and aligned non-zero StartAngle=90..450 exercises cyclic row slicing.
        var warpPolarOp = CreateOperator(new Dictionary<string, object>
        {
            { "CenterX", 18 },
            { "CenterY", 22 },
            { "InnerRadius", 15 },
            { "OuterRadius", 55 },
            { "StartAngle", 90.0 },
            { "EndAngle", 450.0 },
            { "OutputWidth", 180 },
            { "UseWarpPolar", true }
        });
        var remapOp = CreateOperator(new Dictionary<string, object>
        {
            { "CenterX", 18 },
            { "CenterY", 22 },
            { "InnerRadius", 15 },
            { "OuterRadius", 55 },
            { "StartAngle", 90.0 },
            { "EndAngle", 450.0 },
            { "OutputWidth", 180 },
            { "UseWarpPolar", false }
        });

        using var img1 = new ImageWrapper(srcMat.Clone());
        using var img2 = new ImageWrapper(srcMat.Clone());
        var wpResult = await sut.ExecuteAsync(warpPolarOp, TestHelpers.CreateImageInputs(img1));
        var rmResult = await sut.ExecuteAsync(remapOp, TestHelpers.CreateImageInputs(img2));

        Assert.True(wpResult.IsSuccess, wpResult.ErrorMessage);
        Assert.True(rmResult.IsSuccess, rmResult.ErrorMessage);
        Assert.Equal("WarpPolar", wpResult.OutputData!["Method"]);
        Assert.Equal("Remap", rmResult.OutputData!["Method"]);

        using var wpOut = Assert.IsType<ImageWrapper>(wpResult.OutputData["Image"]);
        using var rmOut = Assert.IsType<ImageWrapper>(rmResult.OutputData["Image"]);
        var wpMat = wpOut.GetMat();
        var rmMat = rmOut.GetMat();

        Assert.Equal(MatType.CV_16UC4, wpMat.Type());
        Assert.Equal(MatType.CV_16UC4, rmMat.Type());
        Assert.Equal(0.0, Cv2.Norm(wpMat, rmMat, NormTypes.L1));

        // Verify out-of-bounds sample at 225 deg (x for 90 + 135 deg => x = 67) fills all 4 channels including alpha with 0
        var oobPixel = wpMat.At<Vec4w>(39, 67);
        Assert.Equal(new Vec4w(0, 0, 0, 0), oobPixel);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPreserveNativeDepthAndChannels_Across8U16U32FAnd1_3_4Channels()
    {
        var sut = CreateSut();

        foreach (var useWarpPolar in new[] { true, false })
        {
            // CV_16UC1 with high 16-bit intensity (> 255)
            using var mat16U = new Mat(100, 100, MatType.CV_16UC1, new Scalar(48320));
            using var wrap16U = new ImageWrapper(mat16U.Clone());
            var op16U = CreateOperator(new Dictionary<string, object>
            {
                { "CenterX", 50 },
                { "CenterY", 50 },
                { "InnerRadius", 10 },
                { "OuterRadius", 30 },
                { "OutputWidth", 120 },
                { "UseWarpPolar", useWarpPolar }
            });
            var res16U = await sut.ExecuteAsync(op16U, TestHelpers.CreateImageInputs(wrap16U));
            Assert.True(res16U.IsSuccess, res16U.ErrorMessage);
            using var out16U = Assert.IsType<ImageWrapper>(res16U.OutputData!["Image"]);
            Assert.Equal(MatType.CV_16UC1, out16U.GetMat().Type());
            Assert.Equal((ushort)48320, out16U.GetMat().At<ushort>(10, 30));

            // CV_32FC3 with fractional float intensity
            using var mat32F = new Mat(100, 100, MatType.CV_32FC3, new Scalar(0.375, -12.5, 1024.25));
            using var wrap32F = new ImageWrapper(mat32F.Clone());
            var res32F = await sut.ExecuteAsync(op16U, TestHelpers.CreateImageInputs(wrap32F));
            Assert.True(res32F.IsSuccess, res32F.ErrorMessage);
            using var out32F = Assert.IsType<ImageWrapper>(res32F.OutputData!["Image"]);
            Assert.Equal(MatType.CV_32FC3, out32F.GetMat().Type());
            var sample32F = out32F.GetMat().At<Vec3f>(10, 30);
            Assert.Equal(0.375f, sample32F.Item0, 1e-4f);
            Assert.Equal(-12.5f, sample32F.Item1, 1e-4f);
            Assert.Equal(1024.25f, sample32F.Item2, 1e-3f);

            // CV_8UC4 preserving alpha channel
            using var mat8UC4 = new Mat(100, 100, MatType.CV_8UC4, new Scalar(10, 20, 30, 199));
            using var wrap8UC4 = new ImageWrapper(mat8UC4.Clone());
            var res8UC4 = await sut.ExecuteAsync(op16U, TestHelpers.CreateImageInputs(wrap8UC4));
            Assert.True(res8UC4.IsSuccess, res8UC4.ErrorMessage);
            using var out8UC4 = Assert.IsType<ImageWrapper>(res8UC4.OutputData!["Image"]);
            Assert.Equal(MatType.CV_8UC4, out8UC4.GetMat().Type());
            Assert.Equal(new Vec4b(10, 20, 30, 199), out8UC4.GetMat().At<Vec4b>(10, 30));
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrUnsupportedDepthOrChannels_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "CenterX", 16 },
            { "CenterY", 16 },
            { "InnerRadius", 2 },
            { "OuterRadius", 10 },
            { "OutputWidth", 32 }
        });

        // 1. CV_32F NaN
        using var nanMat = new Mat(32, 32, MatType.CV_32FC1, new Scalar(1.0));
        nanMat.Set(10, 10, float.NaN);
        using var nanWrap = new ImageWrapper(nanMat.Clone());
        var nanRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(nanWrap));
        Assert.False(nanRes.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", nanRes.ErrorMessage ?? string.Empty);

        // 2. CV_32F Infinity
        using var infMat = new Mat(32, 32, MatType.CV_32FC3, new Scalar(1.0, 2.0, 3.0));
        infMat.Set(5, 5, new Vec3f(1f, float.PositiveInfinity, 3f));
        using var infWrap = new ImageWrapper(infMat.Clone());
        var infRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(infWrap));
        Assert.False(infRes.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", infRes.ErrorMessage ?? string.Empty);

        // 3. 2-channel CV_8UC2
        using var c2Mat = new Mat(32, 32, MatType.MakeType(MatType.CV_8U, 2));
        using var c2Wrap = new ImageWrapper(c2Mat.Clone());
        var c2Res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(c2Wrap));
        Assert.False(c2Res.IsSuccess);
        Assert.Contains("IMAGE_CHANNELS_UNSUPPORTED", c2Res.ErrorMessage ?? string.Empty);

        // 4. Unsupported depths: CV_8S, CV_16S, CV_32S, CV_64F
        foreach (var unsupportedType in new[] { MatType.CV_8SC1, MatType.CV_16SC1, MatType.CV_32SC1, MatType.CV_64FC1 })
        {
            using var badDepthMat = new Mat(32, 32, unsupportedType);
            using var badDepthWrap = new ImageWrapper(badDepthMat.Clone());
            var badDepthRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(badDepthWrap));
            Assert.False(badDepthRes.IsSuccess);
            Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", badDepthRes.ErrorMessage ?? string.Empty);
        }
    }

    [Fact]
    public async Task ExecuteAsync_CrossZeroPartialArcAndOffCenterOuterRadiusExceedingHalfShortSide_ShouldUnwrapAccurately()
    {
        var sut = CreateSut();

        // Off-center cropped arc ROI: image is 160x80 (min/2 = 40), circle center is at (10, 40) with OuterRadius=110 (> 40!)
        // Place bright marker at 0 deg => (10 + 100, 40) = (110, 40) inside the 160x80 image.
        using var croppedMat = new Mat(80, 160, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(croppedMat, new Point(110, 40), 4, new Scalar(250), -1);

        var arcOp = CreateOperator(new Dictionary<string, object>
        {
            { "CenterX", "INVALID_STATIC_OVERRIDDEN_BY_PORT" },
            { "CenterY", "INVALID_STATIC_OVERRIDDEN_BY_PORT" },
            { "InnerRadius", 90 },
            { "OuterRadius", 110 },
            { "StartAngle", 330.0 },
            { "EndAngle", 30.0 },
            { "OutputWidth", 61 },
            { "UseWarpPolar", true }
        });

        using var wrap = new ImageWrapper(croppedMat.Clone());
        var inputs = TestHelpers.CreateImageInputs(wrap);
        inputs["Center"] = new Position(10.0, 40.0);

        var result = await sut.ExecuteAsync(arcOp, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("Remap", result.OutputData!["Method"]);
        Assert.Equal(61, Convert.ToInt32(result.OutputData["Width"]));
        Assert.Equal(20, Convert.ToInt32(result.OutputData["Height"])); // Exact 110 - 90 = 20 without min(W,H)/2 truncation!

        using var outImg = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        var outMat = outImg.GetMat();
        // Midpoint of 330..30 (span=60, width=61) is x=30 (0 deg), radial y=10 (r=100) => hits the bright marker at (110, 40)!
        Assert.True(outMat.At<byte>(10, 30) >= 240);
        Assert.Equal((byte)0, outMat.At<byte>(10, 0));
        Assert.Equal((byte)0, outMat.At<byte>(10, 60));
    }

    [Fact]
    public async Task ExecuteAsync_WithMalformedDynamicCenterPort_ShouldFailClosedInsteadOfUsingStaticCenter()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "CenterX", 60 },
            { "CenterY", 60 },
            { "InnerRadius", 10 },
            { "OuterRadius", 40 },
            { "OutputWidth", 90 }
        });

        using var img1 = CreateRingImage();
        var badInputs = TestHelpers.CreateImageInputs(img1);
        badInputs["Center"] = new Point2f(float.NaN, 60f);
        var nanCenterResult = await sut.ExecuteAsync(op, badInputs);
        Assert.False(nanCenterResult.IsSuccess);

        using var img2 = CreateRingImage();
        var nullCenterInputs = TestHelpers.CreateImageInputs(img2);
        nullCenterInputs["Center"] = null!;
        var nullFallbackResult = await sut.ExecuteAsync(op, nullCenterInputs);
        Assert.True(nullFallbackResult.IsSuccess, nullFallbackResult.ErrorMessage);
    }

    private static PolarUnwrapOperator CreateSut()
    {
        return new PolarUnwrapOperator(Substitute.For<ILogger<PolarUnwrapOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("PolarUnwrap", OperatorType.PolarUnwrap, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateRingImage(int size = 120)
    {
        var center = size / 2;
        var mat = new Mat(size, size, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(center, center), Math.Max(2, size / 3), Scalar.White, 2);
        Cv2.Circle(mat, new Point(center, center), Math.Max(1, size / 5), new Scalar(127, 127, 127), 2);
        return new ImageWrapper(mat);
    }
}
