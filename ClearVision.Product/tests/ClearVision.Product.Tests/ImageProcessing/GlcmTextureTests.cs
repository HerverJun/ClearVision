using ClearVision.Product.Infrastructure.ImageProcessing;
using FluentAssertions;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Infrastructure.ImageProcessing.Tests;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class GlcmTextureTests
{
    [Fact]
    public void Compute_OnConstantImage_ShouldHaveZeroContrastAndLowEntropy()
    {
        using var constant = new Mat(128, 128, MatType.CV_8UC1, Scalar.All(128));

        var (mean, per) = GlcmTexture.Compute(constant, levels: 16, distance: 1);

        mean.Contrast.Should().BeApproximately(0.0, 1e-12);
        mean.Homogeneity.Should().BeApproximately(1.0, 1e-12);
        mean.Energy.Should().BeApproximately(1.0, 1e-12);
        mean.Entropy.Should().BeLessThan(1e-8);
        per.Count.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Compute_OnCheckerboard_ShouldHaveHigherContrastThanConstant()
    {
        using var constant = new Mat(128, 128, MatType.CV_8UC1, Scalar.All(128));
        using var checker = BuildCheckerboard(128, 128, blockSize: 8);

        var (c0, _) = GlcmTexture.Compute(constant, levels: 16, distance: 1);
        var (c1, _) = GlcmTexture.Compute(checker, levels: 16, distance: 1);

        c1.Contrast.Should().BeGreaterThan(c0.Contrast + 0.1);
        c1.Energy.Should().BeLessThan(0.8);
        c1.Entropy.Should().BeGreaterThan(0.01);
    }

    [Fact]
    public void Compute_OnConstantImage_ShouldNeverProduceNegativeEntropy()
    {
        using var constant = new Mat(32, 32, MatType.CV_8UC1, Scalar.All(200));

        var (mean, per) = GlcmTexture.Compute(constant, levels: 16, distance: 1);

        mean.Entropy.Should().Be(0.0);
        per.Values.Should().OnlyContain(f => f.Entropy >= 0.0 && f.Entropy == 0.0);
    }

    [Fact]
    public void Compute_ShouldSupportBgra_Preserve16UPrecision_AndRejectNonFinite32FOrSmallRoi()
    {
        using var gray = BuildCheckerboard(64, 64, blockSize: 4);
        using var bgra = new Mat();
        Cv2.CvtColor(gray, bgra, ColorConversionCodes.GRAY2BGRA);

        var (grayMean, _) = GlcmTexture.Compute(gray, levels: 16, distance: 1);
        var (bgraMean, _) = GlcmTexture.Compute(bgra, levels: 16, distance: 1);
        bgraMean.Contrast.Should().BeApproximately(grayMean.Contrast, 1e-12);

        using var fine16U = new Mat(8, 8, MatType.CV_16UC1);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                fine16U.Set(y, x, ((x + y) & 1) == 0 ? (ushort)192 : (ushort)384);
            }
        }
        fine16U.Set(0, 7, ushort.MaxValue);
        var (mean16U, _) = GlcmTexture.Compute(fine16U, levels: 200, distance: 1);
        mean16U.Contrast.Should().BeGreaterThan(0.0);

        using var bad32F = new Mat(16, 16, MatType.CV_32FC1, Scalar.All(1.0));
        bad32F.Set(2, 3, float.PositiveInfinity);
        var actNonFinite = () => GlcmTexture.Compute(bad32F, levels: 16, distance: 1);
        actNonFinite.Should().Throw<ArgumentException>().WithMessage("*IMAGE_NONFINITE_INPUT*");

        using var tiny = new Mat(4, 4, MatType.CV_8UC1, Scalar.All(64));
        var actTooSmall = () => GlcmTexture.Compute(tiny, levels: 16, distance: 4);
        actTooSmall.Should().Throw<ArgumentException>().WithMessage("*too small*");
    }

    private static Mat BuildCheckerboard(int width, int height, int blockSize)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1);
        var idx = mat.GetGenericIndexer<byte>();
        for (var y = 0; y < height; y++)
        {
            var by = (y / blockSize) & 1;
            for (var x = 0; x < width; x++)
            {
                var bx = (x / blockSize) & 1;
                idx[y, x] = (byte)(((bx ^ by) == 0) ? 0 : 255);
            }
        }
        return mat;
    }
}
