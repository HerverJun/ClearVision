using ClearVision.Product.Infrastructure.ImageProcessing;
using FluentAssertions;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Infrastructure.ImageProcessing.Tests;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class LawsTextureFilterTests
{
    [Fact]
    public void Apply_AndComputeEnergy_OnConstantVsCheckerboard_ShouldShowHigherEnergyForTexture()
    {
        using var constant = new Mat(128, 128, MatType.CV_8UC1, Scalar.All(128));
        using var checker = BuildCheckerboard(128, 128, blockSize: 8);

        using var filteredConst = LawsTextureFilter.Apply(constant, kernelCombo: "E5E5", subtractLocalMean: false);
        using var energyConst = LawsTextureFilter.ComputeEnergy(filteredConst, windowSize: 15);

        using var filteredChk = LawsTextureFilter.Apply(checker, kernelCombo: "E5E5", subtractLocalMean: false);
        using var energyChk = LawsTextureFilter.ComputeEnergy(filteredChk, windowSize: 15);

        filteredConst.Type().Should().Be(MatType.CV_32FC1);
        energyConst.Type().Should().Be(MatType.CV_32FC1);
        filteredConst.Size().Should().Be(constant.Size());
        energyConst.Size().Should().Be(constant.Size());

        var meanConst = Cv2.Mean(energyConst).Val0;
        var meanChk = Cv2.Mean(energyChk).Val0;

        // Constant image should be near-zero for zero-sum kernels like E5E5.
        meanConst.Should().BeLessThan(1e-8);
        // Checkerboard should have noticeably higher energy.
        meanChk.Should().BeGreaterThan(1e-5);
    }

    [Fact]
    public void Apply_AndComputeEnergy_ShouldGuardInvalidWindowBorderNonFinite_AndIgnoreDisabledLocalMeanWindow()
    {
        using var checker8U = BuildCheckerboard(64, 64, blockSize: 8);
        using var checker16U = new Mat();
        checker8U.ConvertTo(checker16U, MatType.CV_16UC1, 257.0);
        using var checkerBgra = new Mat();
        Cv2.CvtColor(checker8U, checkerBgra, ColorConversionCodes.GRAY2BGRA);

        // When subtractLocalMean is false, localMeanWindowSize=-5 must be completely ignored.
        using var f8 = LawsTextureFilter.Apply(checker8U, "E5E5", subtractLocalMean: false, localMeanWindowSize: -5);
        using var e8 = LawsTextureFilter.ComputeEnergy(f8, windowSize: 15);

        using var f16 = LawsTextureFilter.Apply(checker16U, "e5e5", subtractLocalMean: false, localMeanWindowSize: -5);
        using var e16 = LawsTextureFilter.ComputeEnergy(f16, windowSize: 15);

        using var fBgra = LawsTextureFilter.Apply(checkerBgra, "E5E5", subtractLocalMean: false);
        using var eBgra = LawsTextureFilter.ComputeEnergy(fBgra, windowSize: 15);

        var mean8 = Cv2.Mean(e8).Val0;
        Cv2.Mean(e16).Val0.Should().BeApproximately(mean8, 1e-5);
        Cv2.Mean(eBgra).Val0.Should().BeApproximately(mean8, 1e-5);

        // ComputeEnergy windowSize=2 must throw instead of silently promoting to 3.
        Action badWindow = () => LawsTextureFilter.ComputeEnergy(f8, windowSize: 2);
        badWindow.Should().Throw<ArgumentOutOfRangeException>();

        // BorderTypes.Wrap must throw ArgumentOutOfRangeException before reaching OpenCV native code.
        Action wrapApply = () => LawsTextureFilter.Apply(checker8U, "E5E5", borderType: BorderTypes.Wrap);
        wrapApply.Should().Throw<ArgumentOutOfRangeException>();

        Action wrapEnergy = () => LawsTextureFilter.ComputeEnergy(f8, windowSize: 15, borderType: BorderTypes.Wrap);
        wrapEnergy.Should().Throw<ArgumentOutOfRangeException>();

        // Non-finite CV_32F must throw ArgumentException.
        using var nanSrc = new Mat(16, 16, MatType.CV_32FC1, Scalar.All(0.25));
        nanSrc.Set(4, 4, float.PositiveInfinity);
        Action nanApply = () => LawsTextureFilter.Apply(nanSrc, "E5E5");
        nanApply.Should().Throw<ArgumentException>();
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
