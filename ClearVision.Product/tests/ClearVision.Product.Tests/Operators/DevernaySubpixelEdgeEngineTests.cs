using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class DevernaySubpixelEdgeEngineTests
{
    [Fact]
    public void CreateGaussianKernels_ShouldProduceNormalizedSmoothingAndAntisymmetricDerivative()
    {
        var (smooth, deriv, radius) = DevernaySubpixelEdgeEngine.CreateGaussianKernels(sigma: 1.2);

        radius.Should().Be(4);
        smooth.Length.Should().Be((radius * 2) + 1);
        deriv.Length.Should().Be(smooth.Length);
        smooth.Sum().Should().BeApproximately(1.0, 1e-12);
        deriv.Sum().Should().BeApproximately(0.0, 1e-12);

        for (var i = 0; i < radius; i++)
        {
            smooth[i].Should().BeApproximately(smooth[smooth.Length - 1 - i], 1e-12);
            deriv[i].Should().BeApproximately(-deriv[deriv.Length - 1 - i], 1e-12);
        }

        // 正偏移侧导数核应为正（互相关语义：暗到亮阶跃产生正梯度）
        deriv[radius + 1].Should().BeGreaterThan(0.0);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.3)]
    [InlineData(0.5)]
    [InlineData(1.2)]
    public void CreateGaussianKernels_WithSmallAndNormalSigma_ShouldPreserveFirstMomentGainAndDetectStepEdge(double sigma)
    {
        var (smooth, deriv, radius) = DevernaySubpixelEdgeEngine.CreateGaussianKernels(sigma);

        smooth.Sum().Should().BeApproximately(1.0, 1e-12);
        double firstMoment = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            firstMoment += i * deriv[i + radius];
        }

        firstMoment.Should().BeApproximately(DevernaySubpixelEdgeEngine.DefaultSobelEquivalentGain, 1e-9);

        const int width = 32;
        const int height = 32;
        var gray = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                gray[(y * width) + x] = x >= 16 ? 255.0 : 0.0;
            }
        }

        var result = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(
            gray,
            width,
            height,
            sigma: sigma,
            lowThreshold: 50.0,
            highThreshold: 150.0);

        result.ContourCount.Should().Be(1);
        result.Points.Count.Should().BeGreaterOrEqualTo(height - 4);
        result.Points.Select(p => p.Strength).Max().Should().BeGreaterThan(250.0);
    }

    [Fact]
    public void DetectFromGrayBuffer_WithVerticalSubpixelStepEdge_ShouldLocalizeAccurately()
    {
        const int width = 64;
        const int height = 64;
        const double trueEdgeX = 31.35;
        var gray = RenderExactLinearEdge(width, height, (x, _) => Math.Clamp((x + 0.5) - trueEdgeX, 0.0, 1.0), 40.0, 200.0);

        var result = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(
            gray,
            width,
            height,
            sigma: 1.2,
            lowThreshold: 30.0,
            highThreshold: 80.0);

        result.ContourCount.Should().Be(1);
        var interior = result.Points.Where(p => p.Y >= 8 && p.Y <= height - 9).ToList();
        interior.Should().NotBeEmpty();

        var meanX = interior.Average(p => p.X);
        var rmse = Math.Sqrt(interior.Average(p => (p.X - trueEdgeX) * (p.X - trueEdgeX)));

        meanX.Should().BeApproximately(trueEdgeX, 0.02);
        rmse.Should().BeLessThan(0.02);
        interior.Average(p => p.NormalX).Should().BeGreaterThan(0.99);
    }

    [Fact]
    public void DetectFromGrayBuffer_WithHorizontalSubpixelStepEdge_ShouldLocalizeAccurately()
    {
        const int width = 64;
        const int height = 64;
        const double trueEdgeY = 29.72;
        var gray = RenderExactLinearEdge(width, height, (_, y) => Math.Clamp((y + 0.5) - trueEdgeY, 0.0, 1.0), 50.0, 210.0);

        var result = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(
            gray,
            width,
            height,
            sigma: 1.2,
            lowThreshold: 30.0,
            highThreshold: 80.0);

        result.ContourCount.Should().Be(1);
        var interior = result.Points.Where(p => p.X >= 8 && p.X <= width - 9).ToList();
        interior.Should().NotBeEmpty();

        var meanY = interior.Average(p => p.Y);
        var rmse = Math.Sqrt(interior.Average(p => (p.Y - trueEdgeY) * (p.Y - trueEdgeY)));

        meanY.Should().BeApproximately(trueEdgeY, 0.02);
        rmse.Should().BeLessThan(0.02);
        interior.Average(p => p.NormalY).Should().BeGreaterThan(0.99);
    }

    [Fact]
    public void DetectFromGrayBuffer_WithObliqueEdge_ShouldAchieveSubpixelRmse()
    {
        const int width = 96;
        const int height = 96;
        const double x0 = 48.27;
        const double y0 = 48.0;
        var angleRad = 23.7 * Math.PI / 180.0;
        var nx = Math.Cos(angleRad);
        var ny = Math.Sin(angleRad);

        var gray = RenderSupersampledImage(
            width,
            height,
            (x, y) => (((x - x0) * nx) + ((y - y0) * ny)) >= 0.0 ? 205.0 : 45.0);

        var result = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(
            gray,
            width,
            height,
            sigma: 1.2,
            lowThreshold: 30.0,
            highThreshold: 90.0);

        result.ContourCount.Should().Be(1);
        var interior = result.Points.Where(p => p.Y >= 12 && p.Y <= height - 13).ToList();
        interior.Count.Should().BeGreaterThan(50);

        var rmse = Math.Sqrt(interior.Average(p =>
        {
            var dist = ((p.X - x0) * nx) + ((p.Y - y0) * ny);
            return dist * dist;
        }));

        rmse.Should().BeLessThan(0.03);
        interior.Average(p => (p.NormalX * nx) + (p.NormalY * ny)).Should().BeGreaterThan(0.99);
    }

    [Fact]
    public void DetectFromGrayBuffer_WithSupersampledCircle_ShouldDetectSingleAccurateContour()
    {
        const int width = 96;
        const int height = 96;
        const double cx = 48.35;
        const double cy = 48.62;
        const double radius = 24.45;

        var gray = RenderSupersampledImage(
            width,
            height,
            (x, y) => (((x - cx) * (x - cx)) + ((y - cy) * (y - cy))) <= (radius * radius) ? 205.0 : 45.0);

        var result = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(
            gray,
            width,
            height,
            sigma: 1.2,
            lowThreshold: 30.0,
            highThreshold: 90.0);

        result.ContourCount.Should().Be(1);
        result.Points.Count.Should().BeGreaterThan(100);

        var radialRmse = Math.Sqrt(result.Points.Average(p =>
        {
            var err = Math.Sqrt(((p.X - cx) * (p.X - cx)) + ((p.Y - cy) * (p.Y - cy))) - radius;
            return err * err;
        }));

        radialRmse.Should().BeLessThan(0.04);
    }

    [Fact]
    public void DetectFromGradients_WithHysteresisBridge_ShouldKeepConnectedWeakEdgeAndDropIsolatedWeak()
    {
        const int width = 20;
        const int height = 20;
        var gradX = new double[width * height];
        var gradY = new double[width * height];

        // 真实边缘链：x=6，y=3..12（上半段强边缘 120，下半段弱边缘 45）
        for (var y = 3; y <= 12; y++)
        {
            var peak = y <= 7 ? 120.0 : 45.0;
            gradX[(y * width) + 5] = peak * 0.5;
            gradX[(y * width) + 6] = peak;
            gradX[(y * width) + 7] = peak * 0.5;
        }

        // 孤立弱边缘：x=14，y=4..10（全为 45，无强种子，应被滞后阈值过滤）
        for (var y = 4; y <= 10; y++)
        {
            gradX[(y * width) + 13] = 20.0;
            gradX[(y * width) + 14] = 45.0;
            gradX[(y * width) + 15] = 20.0;
        }

        // 极短强噪声碎片：x=11，y=15..16（仅 2 像素，低于 minContourLength=3，应被过滤）
        for (var y = 15; y <= 16; y++)
        {
            gradX[(y * width) + 10] = 40.0;
            gradX[(y * width) + 11] = 110.0;
            gradX[(y * width) + 12] = 40.0;
        }

        var result = DevernaySubpixelEdgeEngine.DetectFromGradients(
            gradX,
            gradY,
            width,
            height,
            lowThreshold: 30.0,
            highThreshold: 90.0,
            minContourLength: 3);

        result.ContourCount.Should().Be(1);
        result.Points.Should().HaveCount(10);
        result.Points.Should().OnlyContain(p => Math.Abs(p.X - 6.0) < 0.01);
    }

    [Fact]
    public void DetectFromGrayBuffer_WithUniformOrTinyImage_ShouldReturnEmpty()
    {
        var uniform = Enumerable.Repeat(128.0, 32 * 32).ToArray();
        var uniformResult = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(uniform, 32, 32, 1.0, 20.0, 60.0);
        uniformResult.Points.Should().BeEmpty();
        uniformResult.ContourCount.Should().Be(0);

        var tiny = new double[] { 0, 255, 0, 255 };
        var tinyResult = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(tiny, 2, 2, 1.0, 10.0, 30.0);
        tinyResult.Points.Should().BeEmpty();
        tinyResult.ContourCount.Should().Be(0);
    }

    [Fact]
    public void DetectFromGradients_WithNonFiniteValues_ShouldIgnoreSafely()
    {
        const int width = 16;
        const int height = 16;
        var gradX = new double[width * height];
        var gradY = new double[width * height];

        gradX[(5 * width) + 5] = double.NaN;
        gradY[(6 * width) + 6] = double.PositiveInfinity;

        for (var y = 3; y <= 10; y++)
        {
            gradX[(y * width) + 10] = 100.0;
        }

        var result = DevernaySubpixelEdgeEngine.DetectFromGradients(gradX, gradY, width, height, 20.0, 60.0);
        result.ContourCount.Should().Be(1);
        result.Points.Should().NotBeEmpty();
        result.Points.Should().OnlyContain(p => double.IsFinite(p.X) && double.IsFinite(p.Y));
    }

    [Fact]
    public void DetectFromGradients_WhenCancelled_ShouldThrowOperationCanceledException()
    {
        var gradX = Enumerable.Repeat(100.0, 32 * 32).ToArray();
        var gradY = new double[32 * 32];
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => DevernaySubpixelEdgeEngine.DetectFromGradients(
            gradX,
            gradY,
            32,
            32,
            20.0,
            60.0,
            cancellationToken: cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    private static double[] RenderExactLinearEdge(
        int width,
        int height,
        Func<int, int, double> foregroundFractionAt,
        double bg,
        double fg)
    {
        var buffer = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var frac = foregroundFractionAt(x, y);
                buffer[(y * width) + x] = bg + (frac * (fg - bg));
            }
        }

        return buffer;
    }

    private static double[] RenderSupersampledImage(int width, int height, Func<double, double, double> intensityAt, int samples = 8)
    {
        var buffer = new double[width * height];
        var invSamples = 1.0 / samples;
        var invTotal = 1.0 / (samples * samples);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double acc = 0.0;
                for (var sy = 0; sy < samples; sy++)
                {
                    var py = y + ((sy + 0.5) * invSamples) - 0.5;
                    for (var sx = 0; sx < samples; sx++)
                    {
                        var px = x + ((sx + 0.5) * invSamples) - 0.5;
                        acc += intensityAt(px, py);
                    }
                }

                buffer[(y * width) + x] = acc * invTotal;
            }
        }

        return buffer;
    }
}
