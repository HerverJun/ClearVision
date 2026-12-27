using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Measurement,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "operator-quality")]
public sealed class HistogramAnalysisCoreTests
{
    private readonly HistogramAnalysisOperator _operator = new(NullLogger<HistogramAnalysisOperator>.Instance);

    [Fact]
    public void OperatorAttributes_ShouldPreserve8UContractProvider_DeclareGenerationDependencies_AndExposeExtendedPorts()
    {
        var type = typeof(HistogramAnalysisOperator);

        var contractProvider = type.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProvider.Should().NotBeNull();
        contractProvider!.ProviderType.Should().Be(typeof(HistogramImageContractProvider));

        var dependencies = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain([
            typeof(HistogramAnalysisCore),
            typeof(HistogramImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(MeasurementRoiHelper),
            typeof(MeasurementStatisticsHelper)
        ]);

        var metadata = new OperatorFactory().GetAllMetadata().Single(m => m.Type == OperatorType.HistogramAnalysis);
        metadata.ImageInputContracts.Single().SupportedDepths.Should().Equal("CV_8U");

        var outputPortNames = metadata.OutputPorts.Select(p => p.Name).ToArray();
        outputPortNames.Should().Contain([
            "Image", "Mean", "StdDev", "Mode", "Median", "Peak", "Valley",
            "ModeBinIndex", "MedianBinIndex", "PeakBinIndex", "ValleyBinIndex",
            "Entropy", "Min", "Max", "P10", "P25", "P75", "P90"
        ]);
    }

    [Fact]
    public void ValidateParameters_AndTryResolveParameters_ShouldBeCultureInvariantAndRejectMalformedValues()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            using var jsonBinCount = JsonDocument.Parse("128.0");
            using var jsonChannel = JsonDocument.Parse("\"r\"");
            var validOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Channel"] = jsonChannel.RootElement,
                ["BinCount"] = jsonBinCount.RootElement,
                ["RoiX"] = "10",
                ["RoiY"] = 20.0,
                ["RoiW"] = 100L,
                ["RoiH"] = 0
            });

            _operator.ValidateParameters(validOp).IsValid.Should().BeTrue();
            HistogramAnalysisCore.TryResolveParameters(validOp, out var resolved, out var err).Should().BeTrue(err);
            resolved.Channel.Should().Be(HistogramAnalysisChannel.R);
            resolved.CanonicalChannelName.Should().Be("R");
            resolved.BinCount.Should().Be(128);
            resolved.RoiX.Should().Be(10);
            resolved.RoiY.Should().Be(20);
            resolved.RoiW.Should().Be(100);
            resolved.RoiH.Should().Be(0);

            object?[] invalidChannels = ["HSV", "All", "", " Gray ", true, 123];
            foreach (var invalidChannel in invalidChannels)
            {
                var op = CreateOperator(new Dictionary<string, object?> { ["Channel"] = invalidChannel });
                _operator.ValidateParameters(op).IsValid.Should().BeFalse();
            }

            HistogramAnalysisCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
            HistogramAnalysisCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
            HistogramAnalysisCore.TryParseStrictInt(double.NegativeInfinity, out _).Should().BeFalse();
            HistogramAnalysisCore.TryParseStrictInt(float.NaN, out _).Should().BeFalse();
            HistogramAnalysisCore.TryParseStrictInt(float.PositiveInfinity, out _).Should().BeFalse();

            object?[] invalidBinCounts =
            [
                1, 0, -10, 257, 65536, 64.5, "64.5", "64,5", "1,000", "2,56",
                true, false, "NaN", "Infinity", "-Infinity", (long)int.MaxValue + 1L, "abc"
            ];
            foreach (var invalidBinCount in invalidBinCounts)
            {
                var op = CreateOperator(new Dictionary<string, object?> { ["BinCount"] = invalidBinCount });
                _operator.ValidateParameters(op).IsValid.Should().BeFalse($"BinCount={invalidBinCount} should be rejected");
            }

            foreach (var roiKey in new[] { "RoiX", "RoiY", "RoiW", "RoiH" })
            {
                foreach (var badValue in new object?[] { -1, "-5", 3.5, "3.5", "1,000", true, "NaN", "Infinity" })
                {
                    var op = CreateOperator(new Dictionary<string, object?> { [roiKey] = badValue });
                    _operator.ValidateParameters(op).IsValid.Should().BeFalse($"{roiKey}={badValue} should be rejected");
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void TryAnalyze8U_DiscreteDistribution_ShouldMatchExactReferenceStatisticsAndQuantiles()
    {
        var values = Enumerable.Repeat((byte)10, 20)
            .Concat(Enumerable.Repeat((byte)60, 29))
            .Concat(Enumerable.Repeat((byte)140, 26))
            .Concat(Enumerable.Repeat((byte)220, 25))
            .ToArray();

        var bgr = new byte[values.Length * 3];
        for (var i = 0; i < values.Length; i++)
        {
            bgr[(i * 3) + 0] = values[i];
            bgr[(i * 3) + 1] = values[i];
            bgr[(i * 3) + 2] = values[i];
        }

        HistogramAnalysisCore.TryAnalyze8U(bgr, 3, HistogramAnalysisChannel.Gray, 256, out var stats, out var error)
            .Should().BeTrue(error);

        stats.Mean.Should().BeApproximately(110.8, 1e-12);
        stats.Min.Should().Be(10.0);
        stats.Max.Should().Be(220.0);
        stats.Mode.Should().BeApproximately(60.0, 1e-12);
        stats.Median.Should().BeApproximately(140.0, 1e-12);
        stats.Peak.Should().BeApproximately(60.0, 1e-12);
        stats.ModeBinIndex.Should().Be(60);
        stats.MedianBinIndex.Should().Be(140);
        stats.PeakBinIndex.Should().Be(60);
        stats.ValleyBinIndex.Should().BeGreaterThan(60).And.BeLessThan(140);
        stats.P10.Should().BeApproximately(10.0, 1e-12);
        stats.P25.Should().BeApproximately(60.0, 1e-12);
        stats.P75.Should().BeApproximately(140.0, 1e-12);
        stats.P90.Should().BeApproximately(220.0, 1e-12);
        stats.BinWidth.Should().BeApproximately(1.0, 1e-12);
        stats.ModeCount.Should().Be(29);
        stats.HistogramMass.Should().Be(100.0);
        stats.UncertaintyPx.Should().BeApproximately(1.0 / Math.Sqrt(12.0), 1e-12);

        var expectedEntropy = -(0.20 * Math.Log2(0.20)
                              + 0.29 * Math.Log2(0.29)
                              + 0.26 * Math.Log2(0.26)
                              + 0.25 * Math.Log2(0.25));
        stats.Entropy.Should().BeApproximately(expectedEntropy, 1e-12);

        var expectedStdDev = Math.Sqrt(
            (20 * Math.Pow(10.0 - 110.8, 2)
           + 29 * Math.Pow(60.0 - 110.8, 2)
           + 26 * Math.Pow(140.0 - 110.8, 2)
           + 25 * Math.Pow(220.0 - 110.8, 2)) / 100.0);
        stats.StdDev.Should().BeApproximately(expectedStdDev, 1e-12);
    }

    [Fact]
    public void TryAnalyze8U_MultiChannelAndBt601Precision_ShouldExtractChannelsIgnoreAlphaAndAvoidBinDrift()
    {
        // 验证 C1 拒绝 B/G/R，仅允许 Gray
        byte[] c1 = [23, 127, 254];
        HistogramAnalysisCore.TryAnalyze8U(c1, 1, HistogramAnalysisChannel.R, 256, out _, out var c1Err).Should().BeFalse();
        c1Err.Should().StartWith("IMAGE_CHANNELS_UNSUPPORTED");

        // 验证 IEEE-754 易发生 0.114*v+0.587*v+0.299*v < v 漂移的等值三通道（23, 127, 254）在 256 箱下零漂移落入精确箱
        byte[] equalTripletsBgr = [23, 23, 23, 127, 127, 127, 254, 254, 254];
        HistogramAnalysisCore.TryAnalyze8U(equalTripletsBgr, 3, HistogramAnalysisChannel.Gray, 256, out var driftCheck, out _)
            .Should().BeTrue();
        driftCheck.BinCounts[23].Should().Be(1);
        driftCheck.BinCounts[127].Should().Be(1);
        driftCheck.BinCounts[254].Should().Be(1);

        // 验证 C4 BGRA 忽略 Alpha 且精确执行 0.114*B + 0.587*G + 0.299*R 与独立 B/G/R 提取
        byte[] bgra =
        [
            100, 150, 200, 0,     // Gray = 11.4 + 88.05 + 59.8 = 159.25
            50, 100, 250, 255     // Gray = 5.7 + 58.7 + 74.75 = 139.15
        ];

        HistogramAnalysisCore.TryAnalyze8U(bgra, 4, HistogramAnalysisChannel.Gray, 256, out var grayStats, out _).Should().BeTrue();
        grayStats.Mean.Should().BeApproximately((159.25 + 139.15) / 2.0, 1e-12);
        grayStats.Min.Should().BeApproximately(139.15, 1e-12);
        grayStats.Max.Should().BeApproximately(159.25, 1e-12);

        HistogramAnalysisCore.TryAnalyze8U(bgra, 4, HistogramAnalysisChannel.B, 256, out var bStats, out _).Should().BeTrue();
        bStats.Mean.Should().BeApproximately(75.0, 1e-12);
        bStats.Min.Should().Be(50.0);
        bStats.Max.Should().Be(100.0);

        HistogramAnalysisCore.TryAnalyze8U(bgra, 4, HistogramAnalysisChannel.G, 256, out var gStats, out _).Should().BeTrue();
        gStats.Mean.Should().BeApproximately(125.0, 1e-12);

        HistogramAnalysisCore.TryAnalyze8U(bgra, 4, HistogramAnalysisChannel.R, 256, out var rStats, out _).Should().BeTrue();
        rStats.Mean.Should().BeApproximately(225.0, 1e-12);
    }

    [Fact]
    public void TryAnalyze16U_Full16BitDomain_ShouldSupportAllChannelLayoutsAndExact65536Bins()
    {
        ushort[] c1 = [0, 1024, 1024, 32768, 65535];
        HistogramAnalysisCore.TryAnalyze16U(c1, 1, HistogramAnalysisChannel.B, 256, out _, out var c1Err).Should().BeFalse();
        c1Err.Should().StartWith("IMAGE_CHANNELS_UNSUPPORTED");

        HistogramAnalysisCore.TryAnalyze16U(c1, 1, HistogramAnalysisChannel.Gray, 65536, out var exactStats, out var err)
            .Should().BeTrue(err);
        exactStats.HistogramRangeMin.Should().Be(0.0);
        exactStats.HistogramRangeMax.Should().Be(65536.0);
        exactStats.BinWidth.Should().BeApproximately(1.0, 1e-12);
        exactStats.ModeBinIndex.Should().Be(1024);
        exactStats.Mode.Should().BeApproximately(1024.0, 1e-12);
        exactStats.Min.Should().Be(0.0);
        exactStats.Max.Should().Be(65535.0);
        exactStats.BinCounts[65535].Should().Be(1);

        // C3 & C4 16U 多通道测试
        ushort[] bgra16 =
        [
            1000, 2000, 3000, 65535, // Gray = 114 + 1174 + 897 = 2185.0
            10000, 20000, 30000, 0   // Gray = 1140 + 11740 + 8970 = 21850.0
        ];
        HistogramAnalysisCore.TryAnalyze16U(bgra16, 4, HistogramAnalysisChannel.Gray, 256, out var gray16, out _).Should().BeTrue();
        gray16.Mean.Should().BeApproximately((2185.0 + 21850.0) / 2.0, 1e-10);
        gray16.StdDev.Should().BeApproximately((21850.0 - 2185.0) / 2.0, 1e-10);

        HistogramAnalysisCore.TryAnalyze16U(bgra16, 4, HistogramAnalysisChannel.R, 256, out var r16, out _).Should().BeTrue();
        r16.Mean.Should().BeApproximately(16500.0, 1e-10);
        r16.Min.Should().Be(3000.0);
        r16.Max.Should().Be(30000.0);
    }

    [Fact]
    public void TryAnalyze32F_ShouldRejectNonFiniteValuesAcrossAllChannels()
    {
        foreach (var bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            float[] c1 = [0.1f, 0.5f, bad, 0.9f];
            HistogramAnalysisCore.TryAnalyze32F(c1, 1, HistogramAnalysisChannel.Gray, 64, out _, out var err1).Should().BeFalse();
            err1.Should().StartWith("IMAGE_NONFINITE_INPUT");

            // 即使非有限值位于未选中的 Alpha 或 B 通道，前置扫描也必须立即拦截
            float[] c4 = [0.2f, 0.4f, 0.6f, bad];
            HistogramAnalysisCore.TryAnalyze32F(c4, 4, HistogramAnalysisChannel.R, 64, out _, out var err4).Should().BeFalse();
            err4.Should().StartWith("IMAGE_NONFINITE_INPUT");
        }
    }

    [Fact]
    public void TryAnalyze32F_ConstantExtremeRangeAndCompensatedVariance_ShouldBeExactAndSafe()
    {
        // 1. 常值平坦 32F 图像：全部落入 bin 0，binWidth = 0，UncertaintyPx = 0，Entropy = 0，Valley = NaN
        float[] constant = Enumerable.Repeat(42.5f, 64).ToArray();
        HistogramAnalysisCore.TryAnalyze32F(constant, 1, HistogramAnalysisChannel.Gray, 32, out var constStats, out var constErr)
            .Should().BeTrue(constErr);
        constStats.Mean.Should().Be(42.5);
        constStats.StdDev.Should().Be(0.0);
        constStats.Min.Should().Be(42.5);
        constStats.Max.Should().Be(42.5);
        constStats.BinWidth.Should().Be(0.0);
        constStats.UncertaintyPx.Should().Be(0.0);
        constStats.Entropy.Should().Be(0.0);
        constStats.BinCounts[0].Should().Be(64);
        constStats.ModeBinIndex.Should().Be(0);
        constStats.Mode.Should().Be(42.5);
        constStats.Median.Should().Be(42.5);
        constStats.P10.Should().Be(42.5);
        constStats.P90.Should().Be(42.5);
        constStats.ValleyBinIndex.Should().Be(-1);
        double.IsNaN(constStats.Valley).Should().BeTrue();

        // 2. 大均值微方差防灾难性相消：10,000,000 ± 1（float 精确可表示）
        float[] highOffset = [9_999_999f, 10_000_001f, 9_999_999f, 10_000_001f];
        HistogramAnalysisCore.TryAnalyze32F(highOffset, 1, HistogramAnalysisChannel.Gray, 16, out var compStats, out _)
            .Should().BeTrue();
        compStats.Mean.Should().BeApproximately(10_000_000.0, 1e-12);
        compStats.StdDev.Should().BeApproximately(1.0, 1e-12);
        compStats.BinCounts[0].Should().Be(2);
        compStats.BinCounts[15].Should().Be(2);
        compStats.Entropy.Should().BeApproximately(1.0, 1e-12);

        // 3. 极端动态范围 [-float.MaxValue, +float.MaxValue] 及显式 [-double.MaxValue, +double.MaxValue] 防溢出与防越界
        float[] extreme = [float.MinValue, -1e20f, 0.0f, 1e20f, float.MaxValue];
        HistogramAnalysisCore.TryAnalyze32F(extreme, 1, HistogramAnalysisChannel.Gray, 16, out var extStats, out var extErr)
            .Should().BeTrue(extErr);
        double.IsFinite(extStats.Mean).Should().BeTrue();
        double.IsFinite(extStats.StdDev).Should().BeTrue();
        double.IsFinite(extStats.BinWidth).Should().BeTrue();
        extStats.HistogramMass.Should().Be(5.0);
        extStats.BinCounts[0].Should().BeGreaterThanOrEqualTo(1);
        extStats.BinCounts[15].Should().BeGreaterThanOrEqualTo(1);

        HistogramAnalysisCore.TryAnalyze32F(
                extreme,
                1,
                HistogramAnalysisChannel.Gray,
                8,
                out var explicitExtremeStats,
                out var explicitErr,
                explicitRangeMin: -double.MaxValue,
                explicitRangeMax: double.MaxValue)
            .Should().BeTrue(explicitErr);
        double.IsFinite(explicitExtremeStats.BinWidth).Should().BeTrue();
        explicitExtremeStats.HistogramMass.Should().Be(5.0);

        // 4. 32F C3/C4 通道提取与 C1 拒绝非 Gray
        float[] c3Float = [1.0f, 2.0f, 3.0f, 4.0f, 5.0f, 6.0f];
        HistogramAnalysisCore.TryAnalyze32F(c3Float, 3, HistogramAnalysisChannel.Gray, 8, out var gray32, out _).Should().BeTrue();
        var expectedGray0 = (0.114 * 1.0) + (0.587 * 2.0) + (0.299 * 3.0);
        var expectedGray1 = (0.114 * 4.0) + (0.587 * 5.0) + (0.299 * 6.0);
        gray32.Mean.Should().BeApproximately((expectedGray0 + expectedGray1) / 2.0, 1e-12);

        HistogramAnalysisCore.TryAnalyze32F([1.0f, 2.0f], 1, HistogramAnalysisChannel.G, 8, out _, out var c1FloatErr).Should().BeFalse();
        c1FloatErr.Should().StartWith("IMAGE_CHANNELS_UNSUPPORTED");
    }

    [Fact]
    public void TryAnalyzeImage2DRoi_Entropy_Valley_AndChartSegments_ShouldSatisfyAllInvariants()
    {
        // 2D ROI 裁剪隔离测试：4x4 C1 图像，外圈全 250，中心 2x2 为 [10, 20, 30, 40]
        byte[] image4x4 =
        [
            250, 250, 250, 250,
            250,  10,  20, 250,
            250,  30,  40, 250,
            250, 250, 250, 250
        ];
        var roiParams = new HistogramAnalysisParameters(HistogramAnalysisChannel.Gray, "Gray", 256, 1, 1, 2, 2);
        HistogramAnalysisCore.TryAnalyzeImage8U(image4x4, 4, 4, 1, roiParams, out var roiStats, out var roiErr)
            .Should().BeTrue(roiErr);
        roiStats.SampleCount.Should().Be(4);
        roiStats.Min.Should().Be(10.0);
        roiStats.Max.Should().Be(40.0);
        roiStats.Mean.Should().BeApproximately(25.0, 1e-12);
        roiStats.Entropy.Should().BeApproximately(2.0, 1e-12); // 4 个等概率箱 -> log2(4) = 2 bits

        // 越界 ROI 失败关闭
        var outOfBoundsParams = new HistogramAnalysisParameters(HistogramAnalysisChannel.Gray, "Gray", 256, 4, 0, 2, 2);
        HistogramAnalysisCore.TryAnalyzeImage8U(image4x4, 4, 4, 1, outOfBoundsParams, out _, out _).Should().BeFalse();

        // 均匀分布 8 箱信息熵 = 3.0 bits，且平顶无双峰谷底
        long[] uniform8 = [10, 10, 10, 10, 10, 10, 10, 10];
        HistogramAnalysisCore.ComputeShannonEntropyBits(uniform8, 80).Should().BeApproximately(3.0, 1e-12);
        HistogramAnalysisCore.TryFindValleyBetweenDominantPeaks(uniform8, out var flatValley).Should().BeFalse();
        flatValley.Should().Be(-1);

        // 清晰双峰 [5, 50, 12, 4, 40, 6] 谷底在索引 3
        long[] bimodal = [5, 50, 12, 4, 40, 6];
        HistogramAnalysisCore.TryFindValleyBetweenDominantPeaks(bimodal, out var valleyIdx).Should().BeTrue();
        valleyIdx.Should().Be(3);

        // 画布安全坐标规划：空输入、全零频数、标准 512x220、极端非有限浮点及超大尺寸 40000x40000 钳位 [-16384, 16384]
        HistogramAnalysisCore.BuildChartSegments(ReadOnlySpan<long>.Empty, 512, 220).Should().BeEmpty();

        long[] allZero = new long[64];
        var zeroSegments = HistogramAnalysisCore.BuildChartSegments(allZero, 512, 220);
        zeroSegments.Should().HaveCount(63);
        zeroSegments.Should().OnlyContain(seg =>
            seg.X1 >= 0 && seg.X1 <= 511 &&
            seg.X2 >= 0 && seg.X2 <= 511 &&
            seg.Y1 == 219 && seg.Y2 == 219);

        var oversizedSegments = HistogramAnalysisCore.BuildChartSegments(bimodal, 40000, 40000);
        oversizedSegments.Should().HaveCount(bimodal.Length - 1);
        oversizedSegments.Should().OnlyContain(seg =>
            seg.X1 >= 0 && seg.X1 <= HistogramAnalysisCore.OpenCvFixedPointSafeCoordLimit &&
            seg.X2 >= 0 && seg.X2 <= HistogramAnalysisCore.OpenCvFixedPointSafeCoordLimit &&
            seg.Y1 >= 0 && seg.Y1 <= HistogramAnalysisCore.OpenCvFixedPointSafeCoordLimit &&
            seg.Y2 >= 0 && seg.Y2 <= HistogramAnalysisCore.OpenCvFixedPointSafeCoordLimit);

        double[] extremeDoubles = [double.NaN, double.PositiveInfinity, -10.0, 0.0, double.MaxValue];
        var doubleSegments = HistogramAnalysisCore.BuildChartSegments(extremeDoubles, 512, 220);
        doubleSegments.Should().HaveCount(extremeDoubles.Length - 1);
        doubleSegments.Should().OnlyContain(seg =>
            seg.X1 >= 0 && seg.X1 <= 511 &&
            seg.X2 >= 0 && seg.X2 <= 511 &&
            seg.Y1 >= 0 && seg.Y1 <= 219 &&
            seg.Y2 >= 0 && seg.Y2 <= 219);
    }

    [Fact]
    public void TryFindValleyBetweenDominantPeaks_WithFlatTopPeaksAndFlankRipple_ShouldLocateTrueCenteredValley()
    {
        // 1. Flat-top primary peak [1..3] and second peak [6], valley at [4..5]
        long[] flatTop = [0, 100, 100, 100, 15, 15, 80, 0];
        HistogramAnalysisCore.TryFindValleyBetweenDominantPeaks(flatTop, out var flatValley).Should().BeTrue();
        flatValley.Should().BeInRange(4, 5);

        // 2. 1-bin quantization ripple near primary peak (1000 @ 10, 995 @ 11, 998 @ 12) plus true secondary peak (650 @ 30)
        //    with wide zero valley [16..24] -> must ignore shallow flank ripple and center inside [16..24] at 20.
        long[] rippledBimodal = new long[40];
        rippledBimodal[10] = 1000;
        rippledBimodal[11] = 995;
        rippledBimodal[12] = 998;
        rippledBimodal[13] = 500;
        rippledBimodal[14] = 200;
        rippledBimodal[15] = 40;
        // [16..24] = 0 (midpoint 20)
        rippledBimodal[25] = 40;
        rippledBimodal[28] = 300;
        rippledBimodal[30] = 650;
        rippledBimodal[32] = 200;

        HistogramAnalysisCore.TryFindValleyBetweenDominantPeaks(rippledBimodal, out var centeredValley).Should().BeTrue();
        centeredValley.Should().Be(20);

        // 3. 16U-scale 65536 bins with >256 early small noise peaks followed by dominant peaks at 10000 and 50000
        var highDepthBins = new long[65536];
        for (var k = 0; k < 300; k++)
        {
            highDepthBins[k * 2] = 5;
        }
        highDepthBins[10000] = 5000;
        highDepthBins[50000] = 4000;

        HistogramAnalysisCore.TryFindValleyBetweenDominantPeaks(highDepthBins, out var highDepthValley).Should().BeTrue();
        highDepthValley.Should().Be(30000);
    }

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("HistogramAnalysis", OperatorType.HistogramAnalysis, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "any", value!));
            }
        }

        return op;
    }
}
