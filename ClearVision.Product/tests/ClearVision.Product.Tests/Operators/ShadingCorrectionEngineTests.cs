using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ShadingCorrectionEngineTests
{
    [Fact]
    public void FitAndEvaluatePolynomialSurface_Order2DownsampledWithLargeDarkPart_ShouldReconstructFullResolutionAccurately()
    {
        const int fullW = 320;
        const int fullH = 240;
        var (gridW, gridH) = ShadingCorrectionEngine.ComputePolynomialGridSize(fullW, fullH, maxDim: 64);

        var grid = new float[gridW * gridH];
        for (var y = 0; y < gridH; y++)
        {
            var ny = ShadingCorrectionEngine.NormalizedPixelCenter(y, gridH);
            for (var x = 0; x < gridW; x++)
            {
                var nx = ShadingCorrectionEngine.NormalizedPixelCenter(x, gridW);
                var bg = (float)(200.0 - 45.0 * (nx * nx + ny * ny) - 25.0 * nx + 10.0 * ny);

                // 中心约 20% 面积的大块暗工件
                var isDarkPart = x is >= 14 and <= 36 && y is >= 12 and <= 32;
                grid[y * gridW + x] = isDarkPart ? bg * 0.30f : bg;
            }
        }

        var fit = ShadingCorrectionEngine.FitRobustPolynomialBackground(
            grid,
            gridW,
            gridH,
            new ShadingPolynomialOptions(Order: 2, Polarity: ShadingForegroundPolarity.DarkForeground, MaxIterations: 6));

        Assert.Equal(6, fit.Coefficients.Length);
        Assert.True(fit.IterationsPerformed >= 1);

        var fullBg = new float[fullW * fullH];
        ShadingCorrectionEngine.EvaluatePolynomialSurface(fit, fullW, fullH, fullBg);

        var maxErr = 0.0;
        for (var y = 0; y < fullH; y++)
        {
            var ny = ShadingCorrectionEngine.NormalizedPixelCenter(y, fullH);
            for (var x = 0; x < fullW; x++)
            {
                var nx = ShadingCorrectionEngine.NormalizedPixelCenter(x, fullW);
                var expected = 200.0 - 45.0 * (nx * nx + ny * ny) - 25.0 * nx + 10.0 * ny;
                maxErr = Math.Max(maxErr, Math.Abs(fullBg[y * fullW + x] - expected));
            }
        }

        Assert.True(maxErr < 0.5, $"Expected full-resolution analytic reconstruction max error < 0.5 gray levels, actual={maxErr:F4}");
    }

    [Fact]
    public void FitAndEvaluatePolynomialSurface_Order3WithLargeBrightForeground_ShouldRecoverTrueIllumination()
    {
        const int w = 64;
        const int h = 48;
        var grid = new double[w * h];
        var trueBg = new double[w * h];

        for (var y = 0; y < h; y++)
        {
            var ny = ShadingCorrectionEngine.NormalizedPixelCenter(y, h);
            for (var x = 0; x < w; x++)
            {
                var nx = ShadingCorrectionEngine.NormalizedPixelCenter(x, w);
                var bg = 80.0 - 15.0 * nx * nx - 10.0 * ny * ny + 12.0 * nx * nx * nx - 8.0 * nx * ny * ny;
                trueBg[y * w + x] = bg;

                var isBrightPart = x is >= 20 and <= 40 && y is >= 15 and <= 30;
                grid[y * w + x] = isBrightPart ? Math.Min(255.0, bg * 2.8) : bg;
            }
        }

        var fit = ShadingCorrectionEngine.FitRobustPolynomialBackground(
            (ReadOnlySpan<double>)grid,
            w,
            h,
            new ShadingPolynomialOptions(Order: 3, Polarity: ShadingForegroundPolarity.BrightForeground, MaxIterations: 6));

        Assert.Equal(10, fit.Coefficients.Length);

        var reconstructed = new double[w * h];
        ShadingCorrectionEngine.EvaluatePolynomialSurface(fit, w, h, reconstructed);

        var maxErr = 0.0;
        for (var i = 0; i < trueBg.Length; i++)
        {
            maxErr = Math.Max(maxErr, Math.Abs(reconstructed[i] - trueBg[i]));
        }

        Assert.True(maxErr < 0.5, $"Expected order-3 bright-foreground robust fit max error < 0.5, actual={maxErr:F4}");
    }

    [Fact]
    public void FitAndEvaluatePolynomialSurface_MajorityCenteredDarkPartWithSpecularGlare_ShouldNotCollapseIntoBowl()
    {
        // 56.25% 面积的中心实心大暗工件 + 饱和高光孤立点，验证极性分位数种子与内点 MAD 不会掉入中心凹碗局部极小值
        const int w = 64;
        const int h = 48;
        var grid = new double[w * h];
        var trueBg = new double[w * h];

        for (var y = 0; y < h; y++)
        {
            var ny = ShadingCorrectionEngine.NormalizedPixelCenter(y, h);
            for (var x = 0; x < w; x++)
            {
                var nx = ShadingCorrectionEngine.NormalizedPixelCenter(x, w);
                var bg = 200.0 - 45.0 * (nx * nx + ny * ny) - 25.0 * nx + 10.0 * ny;
                trueBg[y * w + x] = bg;

                var isHugeDarkPart = x is >= 8 and < 56 && y is >= 6 and < 42; // 48*36 / (64*48) = 56.25%
                var val = isHugeDarkPart ? bg * 0.30 : bg;
                if ((x * 31 + y * 17) % 53 == 0)
                {
                    val = 255.0; // ~1.9% 刺眼高光饱和噪点
                }

                grid[y * w + x] = val;
            }
        }

        var fit = ShadingCorrectionEngine.FitRobustPolynomialBackground(
            (ReadOnlySpan<double>)grid,
            w,
            h,
            new ShadingPolynomialOptions(Order: 2, Polarity: ShadingForegroundPolarity.DarkForeground, MaxIterations: 6));

        var reconstructed = new double[w * h];
        ShadingCorrectionEngine.EvaluatePolynomialSurface(fit, w, h, reconstructed);

        var maxErr = 0.0;
        for (var i = 0; i < trueBg.Length; i++)
        {
            maxErr = Math.Max(maxErr, Math.Abs(reconstructed[i] - trueBg[i]));
        }

        Assert.True(maxErr < 1.0, $"Expected 56% centered dark part + glare fit max error < 1.0, actual={maxErr:F4}");
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_Float01Domain_ShouldNotDistortScale()
    {
        const int n = 200;
        var src = new float[n];
        var bg = new float[n];
        var dst = new float[n];

        for (var i = 0; i < n; i++)
        {
            var illum = 0.25f + 0.65f * i / (n - 1);
            bg[i] = illum;
            src[i] = 0.80f * illum;
        }

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            src,
            bg,
            dst,
            new ShadingFlatFieldOptions(MaxGain: 6.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 0.8));

        var expected = 0.80 * stats.AppliedTargetLevel;
        for (var i = 0; i < n; i++)
        {
            Assert.InRange(dst[i], expected - 1e-3, expected + 1e-3);
        }

        Assert.Equal(0.0, stats.ClampedPixelRatio);
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_DoubleExtremeLargeAndTinyDomains_ShouldPreservePrecisionWithoutOverflow()
    {
        // 1. 超过 float.MaxValue (3.4e38) 的合法 CV_64F 数值域
        var largeBg = new double[] { 1e45, 2e45, 4e45, 4e45 };
        var largeSrc = new double[] { 0.5e45, 1.0e45, 2.0e45, 2.0e45 };
        var largeDst = new double[4];

        var largeStats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            largeSrc,
            largeBg,
            largeDst,
            new ShadingFlatFieldOptions(MaxGain: 6.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 1.0));

        Assert.All(largeDst, v => Assert.True(double.IsFinite(v)));
        var expectedLarge = 0.5 * largeStats.AppliedTargetLevel;
        Assert.All(largeDst, v => Assert.InRange(v, expectedLarge * 0.999999, expectedLarge * 1.000001));

        // 2. 低于 1e-6 的微弱科学辐射度域 (1e-9)
        var tinyBg = new double[] { 1e-9, 2e-9, 4e-9, 4e-9 };
        var tinySrc = new double[] { 0.5e-9, 1.0e-9, 2.0e-9, 2.0e-9 };
        var tinyDst = new double[4];

        var tinyStats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            tinySrc,
            tinyBg,
            tinyDst,
            new ShadingFlatFieldOptions(MaxGain: 6.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 1.0));

        var expectedTiny = 0.5 * tinyStats.AppliedTargetLevel;
        Assert.All(tinyDst, v => Assert.InRange(v, expectedTiny * 0.9999, expectedTiny * 1.0001));
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_AllZeroBackground_ShouldKeepZeroTargetAndZeroClampRatio()
    {
        var zeroBg = new float[16];
        var zeroSrc = new float[16];
        var dst = new float[16];

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            zeroSrc,
            zeroBg,
            dst,
            new ShadingFlatFieldOptions(MaxGain: 4.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 180.0));

        Assert.Equal(0.0, stats.AppliedTargetLevel);
        Assert.Equal(0.0, stats.ClampedPixelRatio);
        Assert.All(dst, v => Assert.Equal(0f, v));
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_WithExtremeVignetting_ShouldClampGainAndReportRatio()
    {
        var bg = new float[] { 10f, 20f, 100f, 200f, 200f, 200f, 200f, 200f };
        var src = new float[] { 10f, 20f, 100f, 200f, 200f, 200f, 200f, 200f };
        var dst = new float[bg.Length];

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            src,
            bg,
            dst,
            new ShadingFlatFieldOptions(MaxGain: 4.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 180.0));

        Assert.Equal(2.0 / 8.0, stats.ClampedPixelRatio, precision: 6);
        Assert.InRange(dst[0], 39.9f, 40.1f);
        Assert.InRange(dst[1], 79.9f, 80.1f);
        Assert.InRange(dst[2], 199.9f, 200.1f);
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_WithDarkOffsetAndFixedTarget_ShouldSubtractOffsetBeforeRatio()
    {
        var bg = new float[] { 60f, 100f, 100f, 100f };
        var src = new float[] { 60f, 100f, 100f, 100f };
        var dst = new float[4];

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            src,
            bg,
            dst,
            new ShadingFlatFieldOptions(MaxGain: 5.0, DarkOffset: 20.0, TargetLevelMode: ShadingTargetLevelMode.Fixed, FixedTargetLevel: 180.0));

        Assert.InRange(stats.AppliedTargetLevel, 179.99, 180.01);
        Assert.All(dst, v => Assert.InRange(v, 179.9f, 180.1f));
    }

    [Fact]
    public void FitRobustPolynomialBackground_TinyGridSmallerThanTerms_ShouldFallbackGracefully()
    {
        var grid = new float[] { 100f, 110f, 120f, 130f };
        var fit = ShadingCorrectionEngine.FitRobustPolynomialBackground(
            grid,
            2,
            2,
            new ShadingPolynomialOptions(Order: 2, Polarity: ShadingForegroundPolarity.Auto, MaxIterations: 4));

        Assert.Equal(0, fit.IterationsPerformed);
        var eval = new float[4];
        ShadingCorrectionEngine.EvaluatePolynomialSurface(fit, 2, 2, eval);
        Assert.All(eval, v => Assert.InRange(v, 114.9f, 115.1f));
    }

    [Fact]
    public void ParameterRules_ShouldToggleIgnoredAndDisabledStatesAccuratelyAcrossMethods()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.ShadingCorrection)!;

        var polyStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?>
                {
                    ["Method"] = "PolynomialSurface",
                    ["TargetLevelMode"] = "BackgroundMedian"
                })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        Assert.True(polyStates["KernelSize"].EffectiveIgnored);
        Assert.False(polyStates["PolynomialOrder"].EffectiveIgnored);
        Assert.False(polyStates["ForegroundPolarity"].EffectiveIgnored);
        Assert.True(polyStates["DownsampleFactor"].EffectiveIgnored);
        Assert.False(polyStates["MaxGain"].EffectiveIgnored);
        Assert.True(polyStates["TargetLevel"].EffectiveIgnored);

        var tophatStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?>
                {
                    ["Method"] = "MorphologicalTopHat",
                    ["TargetLevelMode"] = "Fixed"
                })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        Assert.False(tophatStates["KernelSize"].EffectiveIgnored);
        Assert.True(tophatStates["MaxGain"].EffectiveIgnored);
        Assert.True(tophatStates["DarkOffset"].EffectiveIgnored);
        Assert.True(tophatStates["TargetLevelMode"].EffectiveIgnored);
        Assert.True(tophatStates["TargetLevel"].EffectiveIgnored);
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_PowerOfTwoLargeHorizontalRamp_ShouldAvoidSpatialAliasingInMedian()
    {
        // 4096x4096 图像在固定线性步长 1024 下每行仅采到 0/1024/2048/3072 列（中位数偏低至 137.5）；
        // 黄金比例分层采样应在 float 与 double 重载下均准确收敛到 150.0
        const int wFloat = 4096;
        const int hFloat = 4096;
        var bgFloat = new float[wFloat * hFloat];
        var dstFloat = new float[wFloat * hFloat];
        for (var x = 0; x < wFloat; x++)
        {
            bgFloat[x] = 100f + 100f * x / (wFloat - 1);
        }

        for (var y = 1; y < hFloat; y++)
        {
            Array.Copy(bgFloat, 0, bgFloat, y * wFloat, wFloat);
        }

        var floatStats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            bgFloat,
            bgFloat,
            dstFloat,
            new ShadingFlatFieldOptions(MaxGain: 4.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 128.0));

        Assert.InRange(floatStats.BackgroundMedian, 149.5, 150.5);
        Assert.InRange(floatStats.AppliedTargetLevel, 149.5, 150.5);
        Assert.InRange(dstFloat[wFloat * 2048 + 2048], 149.5f, 150.5f);

        const int wDouble = 2048;
        const int hDouble = 2048;
        var bgDouble = new double[wDouble * hDouble];
        var dstDouble = new double[wDouble * hDouble];
        for (var x = 0; x < wDouble; x++)
        {
            bgDouble[x] = 100.0 + 100.0 * x / (wDouble - 1);
        }

        for (var y = 1; y < hDouble; y++)
        {
            Array.Copy(bgDouble, 0, bgDouble, y * wDouble, wDouble);
        }

        var doubleStats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            bgDouble,
            bgDouble,
            dstDouble,
            new ShadingFlatFieldOptions(MaxGain: 4.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 128.0));

        Assert.InRange(doubleStats.BackgroundMedian, 149.5, 150.5);
        Assert.InRange(doubleStats.AppliedTargetLevel, 149.5, 150.5);
        Assert.InRange(dstDouble[wDouble * 1024 + 1024], 149.5, 150.5);

        var basicStats = ShadingCorrectionEngine.ComputeBasicStats(bgDouble);
        Assert.InRange(basicStats.BackgroundMedian, 149.5, 150.5);
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_IsolatedHotPixelOnDarkBackground_ShouldNotInflateGainFloorOrTarget()
    {
        // 1024x1024 暗背景（值=5）含单个 65535 饱和坏点时，P95 仍为 5，不应被全局最大值拉高 eps 与目标电平
        const int count = 1024 * 1024;
        var bg = new float[count];
        Array.Fill(bg, 5f);
        bg[12345] = 65535f;
        var dst = new float[count];

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(
            bg,
            bg,
            dst,
            new ShadingFlatFieldOptions(MaxGain: 4.0, DarkOffset: 0.0, TargetLevelMode: ShadingTargetLevelMode.BackgroundMedian, FixedTargetLevel: 128.0));

        Assert.InRange(stats.BackgroundMedian, 4.9, 5.1);
        Assert.InRange(stats.AppliedTargetLevel, 4.9, 5.1);
        Assert.InRange(dst[0], 4.95f, 5.05f);
        Assert.InRange(dst[count - 1], 4.95f, 5.05f);
        Assert.True(stats.ClampedPixelRatio < 0.001, $"Expected near-zero clamped ratio, actual={stats.ClampedPixelRatio:F6}");
    }

    [Fact]
    public void ComputePolynomialGridSize_ExtremeAspectRatioStrip_ShouldPreserveShortAxisSamplesForFitting()
    {
        var (gw, gh) = ShadingCorrectionEngine.ComputePolynomialGridSize(4096, 32, maxDim: 64);
        Assert.Equal(64, gw);
        Assert.True(gh >= 8, $"Expected short-axis samples >= 8 for 4096x32 strip, actual={gh}");

        // 短于 8 的轴不应放大
        var (gwTiny, ghTiny) = ShadingCorrectionEngine.ComputePolynomialGridSize(4096, 4, maxDim: 64);
        Assert.Equal(64, gwTiny);
        Assert.Equal(4, ghTiny);

        // 在保留的 64x8 网格上拟合垂直线性+二次光照斜坡，还原误差应接近零
        var grid = new float[gw * gh];
        for (var y = 0; y < gh; y++)
        {
            var yn = ShadingCorrectionEngine.NormalizedPixelCenter(y, gh);
            var val = (float)(150.0 + 40.0 * yn - 10.0 * yn * yn);
            for (var x = 0; x < gw; x++)
            {
                grid[y * gw + x] = val;
            }
        }

        var fit = ShadingCorrectionEngine.FitRobustPolynomialBackground(
            grid, gw, gh, new ShadingPolynomialOptions(2, ShadingForegroundPolarity.Auto));
        var eval = new float[gw * gh];
        ShadingCorrectionEngine.EvaluatePolynomialSurface(fit, gw, gh, eval);

        double maxErr = 0.0;
        for (var i = 0; i < grid.Length; i++)
        {
            maxErr = Math.Max(maxErr, Math.Abs(eval[i] - grid[i]));
        }

        Assert.True(maxErr < 0.05, $"Expected vertical ramp reconstruction maxErr < 0.05, actual={maxErr:F6}");
    }

    [Fact]
    public void ComputeMorphologyDownsample_ThinStripImage_ShouldScaleKernelIndependentlyPerAxis()
    {
        var (sw, sh, kw, kh, smw, smh) = ShadingCorrectionEngine.ComputeMorphologyDownsample(
            width: 4096, height: 32, kernelSize: 51, downsampleFactor: 4);

        Assert.Equal(1024, sw);
        Assert.Equal(16, sh);
        Assert.Equal(13, kw);
        Assert.Equal(27, kh);
        Assert.True(smw >= 3 && smw % 2 == 1);
        Assert.True(smh >= 3 && smh % 2 == 1);
        Assert.True(kh > kw, $"Expected vertical kernel ({kh}) > horizontal kernel ({kw}) under anisotropic resize.");
    }

    [Fact]
    public void ApplySafeFlatFieldDivision_LowerBoundGainClamp_ShouldCountInClampedPixelRatio()
    {
        var opts = new ShadingFlatFieldOptions(
            MaxGain: 4.0,
            DarkOffset: 0.0,
            TargetLevelMode: ShadingTargetLevelMode.Fixed,
            FixedTargetLevel: 1.0);

        var srcF = new float[64];
        var bgF = new float[64];
        var dstF = new float[64];
        Array.Fill(srcF, 200f);
        Array.Fill(bgF, 200f);

        var statsF = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(srcF, bgF, dstF, opts);
        Assert.Equal(1.0, statsF.ClampedPixelRatio, 6);
        Assert.InRange(dstF[0], 49.9f, 50.1f);

        var srcD = new double[64];
        var bgD = new double[64];
        var dstD = new double[64];
        Array.Fill(srcD, 200.0);
        Array.Fill(bgD, 200.0);

        var statsD = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(srcD, bgD, dstD, opts);
        Assert.Equal(1.0, statsD.ClampedPixelRatio, 6);
        Assert.InRange(dstD[0], 49.9, 50.1);
    }
}
