using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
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
public sealed class PixelStatisticsCoreTests
{
    private readonly PixelStatisticsOperator _operator = new(NullLogger<PixelStatisticsOperator>.Instance);

    [Fact]
    public void OperatorMetadata_ShouldPreserveContractProvider_DeclareDependencies_AndEnforceSingleCnfParameterRules()
    {
        var type = typeof(PixelStatisticsOperator);

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("像素统计");
        meta.Version.Should().Be("1.1.0");

        var contractProvider = type.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProvider.Should().NotBeNull();
        contractProvider!.ProviderType.Should().Be(typeof(PixelStatisticsImageContractProvider));

        var dependencies = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain([
            typeof(PixelStatisticsCore),
            typeof(PixelStatisticsImageContractProvider),
            typeof(MeasurementRoiHelper),
            typeof(MeasurementStatisticsHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        rules.Should().HaveCount(5);
        rules.Select(r => r.Parameter.ToUpperInvariant()).Should().OnlyHaveUniqueItems();
        rules.Select(r => r.Parameter).Should().BeEquivalentTo(["RoiX", "RoiY", "RoiW", "RoiH", "Channel"]);
        rules.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.ReasonCode));

        var metadata = new OperatorFactory().GetMetadata(OperatorType.PixelStatistics);
        metadata.Should().NotBeNull();
        metadata!.ParameterConstraints.Should().HaveCount(5);
        OperatorParameterConstraintEvaluator.Validate(metadata, new Dictionary<string, object?>()).Should().BeEmpty();

        var imageContract = metadata.ImageInputContracts.Single(c => c.InputPort == "Image");
        imageContract.SupportedDepths.Should().BeEquivalentTo(
            ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"]);
        var maskContract = metadata.ImageInputContracts.Single(c => c.InputPort == "Mask");
        maskContract.SupportedDepths.Should().Equal("CV_8U");
        maskContract.SupportedChannels.Should().Equal(1, 3, 4);
    }

    [Fact]
    public async Task ValidateParameters_AndExecuteAsync_ShouldUseInvariantCultureAndRejectMalformedInputsWithoutOpenCv()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var defaultOp = CreateOperator();
            _operator.ValidateParameters(defaultOp).IsValid.Should().BeTrue();
            PixelStatisticsCore.TryResolveParameters(defaultOp, out var defaults, out var defaultErr).Should().BeTrue(defaultErr);
            defaults.Channel.Should().Be(PixelStatisticsChannel.Gray);
            defaults.CanonicalChannelName.Should().Be("Gray");
            defaults.RoiX.Should().Be(0);
            defaults.RoiY.Should().Be(0);
            defaults.RoiW.Should().Be(0);
            defaults.RoiH.Should().Be(0);

            using var jsonRoiW = JsonDocument.Parse("120");
            using var jsonChannel = JsonDocument.Parse("\"all\"");
            var validOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Channel"] = jsonChannel.RootElement,
                ["RoiX"] = "15",
                ["RoiY"] = 25.0,
                ["RoiW"] = jsonRoiW.RootElement,
                ["RoiH"] = 40L
            });
            _operator.ValidateParameters(validOp).IsValid.Should().BeTrue();
            PixelStatisticsCore.TryResolveParameters(validOp, out var resolved, out var validErr).Should().BeTrue(validErr);
            resolved.Channel.Should().Be(PixelStatisticsChannel.All);
            resolved.CanonicalChannelName.Should().Be("All");
            resolved.RoiX.Should().Be(15);
            resolved.RoiY.Should().Be(25);
            resolved.RoiW.Should().Be(120);
            resolved.RoiH.Should().Be(40);

            object?[] invalidChannels = ["LAB", "HSV", "", "   ", " Gray ", true, false, 0, 123];
            foreach (var badChannel in invalidChannels)
            {
                var op = CreateOperator(new Dictionary<string, object?> { ["Channel"] = badChannel });
                _operator.ValidateParameters(op).IsValid.Should().BeFalse($"Channel={badChannel} must be rejected");
                var execResult = await _operator.ExecuteAsync(op, inputs: null);
                execResult.IsSuccess.Should().BeFalse();
            }

            foreach (var rawDirectInvalid in new object?[]
                     {
                         double.NaN, double.PositiveInfinity, double.NegativeInfinity,
                         float.NaN, float.PositiveInfinity, float.NegativeInfinity,
                         (float)int.MaxValue
                     })
            {
                PixelStatisticsCore.TryParseStrictNonNegativeInt(rawDirectInvalid, out _).Should().BeFalse();
            }

            object?[] invalidRoiValues =
            [
                -1, "-5", 3.5, "3.5", "20.0", "20,5", "1,000", "1_000",
                true, false, "true", (float)uint.MaxValue,
                "NaN", "Infinity", "-Infinity", (long)int.MaxValue + 1L, "abc", ""
            ];

            foreach (var roiParam in new[] { "RoiX", "RoiY", "RoiW", "RoiH" })
            {
                foreach (var badVal in invalidRoiValues)
                {
                    PixelStatisticsCore.TryParseStrictNonNegativeInt(badVal, out _).Should().BeFalse();
                    var op = CreateOperator(new Dictionary<string, object?> { [roiParam] = badVal });
                    _operator.ValidateParameters(op).IsValid.Should().BeFalse($"{roiParam}={badVal} must be rejected");
                    var execResult = await _operator.ExecuteAsync(op, inputs: null);
                    execResult.IsSuccess.Should().BeFalse();
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void CompensatedTwoPassStatistics_OnHighMeanLowVarianceSamples_ShouldEliminateCatastrophicCancellation()
    {
        // 案例 1：1e8 ± 0.01（旧版 sumSquares/N - mean^2 在 ULP(1e16)=2 下方差完全坍缩为 0）
        double[] pair1e8 = [1e8 - 0.01, 1e8 + 0.01];
        PixelStatisticsCore.TryComputeStatistics(pair1e8, out var stats1e8, out var err1).Should().BeTrue(err1);
        stats1e8.Mean.Should().BeApproximately(1e8, 1e-9);
        stats1e8.StdDev.Should().BeApproximately(0.01, 1e-7);
        stats1e8.Median.Should().BeApproximately(1e8, 1e-9);
        stats1e8.MedianAbsoluteDeviation.Should().BeApproximately(0.01, 1e-7);
        stats1e8.Range.Should().BeApproximately(0.02, 1e-7);

        // 案例 2：1e9 + { -1, 0, +1 }（CV_32S 大整数场景，旧版在 3e18 处 ULP=512 坍缩为 0）
        double[] triple1e9 = [999_999_999.0, 1_000_000_000.0, 1_000_000_001.0];
        PixelStatisticsCore.TryComputeStatistics(triple1e9, out var stats1e9Int, out var err2).Should().BeTrue(err2);
        stats1e9Int.Mean.Should().BeApproximately(1_000_000_000.0, 1e-12);
        stats1e9Int.StdDev.Should().BeApproximately(Math.Sqrt(2.0 / 3.0), 1e-14);
        stats1e9Int.Median.Should().Be(1_000_000_000.0);
        stats1e9Int.MedianAbsoluteDeviation.Should().Be(1.0);
        stats1e9Int.StdError.Should().BeApproximately(Math.Sqrt(2.0 / 9.0), 1e-14);

        // 案例 3：mean = 1e9, stdDev = 1e-4 极限高均值微弱波动
        var delta = (1e9 + 1e-4) - 1e9;
        double[] microSpread = [1e9 - delta, 1e9 + delta];
        PixelStatisticsCore.TryComputeStatistics(microSpread, out var microStats, out var err3).Should().BeTrue(err3);
        microStats.Mean.Should().BeApproximately(1e9, 1e-7);
        microStats.StdDev.Should().BeApproximately(delta, 1e-15);
        microStats.StdDev.Should().BeApproximately(1e-4, 1e-6);

        // 案例 4：100,000 个高偏移交替样本检验 Neumaier 补偿累加无漂移
        var largeSamples = new double[100_000];
        for (var i = 0; i < largeSamples.Length; i++)
        {
            largeSamples[i] = 1e8 + ((i & 1) == 0 ? -0.05 : 0.05);
        }

        PixelStatisticsCore.TryComputeStatistics(largeSamples, out var largeStats, out var err4).Should().BeTrue(err4);
        largeStats.Mean.Should().BeApproximately(1e8, 1e-9);
        largeStats.StdDev.Should().BeApproximately(0.05, 1e-8);
        largeStats.Median.Should().BeApproximately(1e8, 1e-9);
        largeStats.MedianAbsoluteDeviation.Should().BeApproximately(0.05, 1e-8);
        largeStats.SampleCount.Should().Be(100_000);
        largeStats.NonZeroCount.Should().Be(100_000);

        // 案例 5：常值样本 0.1 * 999 零浮点抖动
        var constantSamples = Enumerable.Repeat(0.1, 999).ToArray();
        PixelStatisticsCore.TryComputeStatistics(constantSamples, out var constStats, out var err5).Should().BeTrue(err5);
        constStats.Mean.Should().Be(0.1);
        constStats.StdDev.Should().Be(0.0);
        constStats.Range.Should().Be(0.0);
        constStats.MedianAbsoluteDeviation.Should().Be(0.0);
        constStats.StdError.Should().Be(0.0);

        // 案例 6：接近 double.MaxValue 的大尺度有限样本防平方溢出
        double[] extremeFinite = [0.5e308, 1.5e308];
        PixelStatisticsCore.TryComputeStatistics(extremeFinite, out var extremeStats, out var err6).Should().BeTrue(err6);
        extremeStats.Mean.Should().BeApproximately(1.0e308, 1e293);
        extremeStats.StdDev.Should().BeApproximately(0.5e308, 1e293);
    }

    [Fact]
    public void Histogram8BitFastPath_ShouldMatchExactCenteredMomentsAndHalfStepMad_IncludingMillionPixelHighMean()
    {
        // 10,000,000 像素（254 与 255 各 5,000,000）检验 8 位直方图中心化方差无累加舍入误差
        var histogram = new long[256];
        histogram[254] = 5_000_000;
        histogram[255] = 5_000_000;

        PixelStatisticsCore.TryCompute8BitStatisticsFromHistogram(histogram, out var high8Bit, out var histErr)
            .Should().BeTrue(histErr);
        high8Bit.Mean.Should().Be(254.5);
        high8Bit.StdDev.Should().BeApproximately(0.5, 1e-15);
        high8Bit.Median.Should().Be(254.5);
        high8Bit.MedianAbsoluteDeviation.Should().Be(0.5);
        high8Bit.Min.Should().Be(254.0);
        high8Bit.Max.Should().Be(255.0);
        high8Bit.Range.Should().Be(1.0);
        high8Bit.SampleCount.Should().Be(10_000_000);
        high8Bit.NonZeroCount.Should().Be(10_000_000);

        // 带行填充 stride 与掩码的 8U 单通道快速通道与双精度快选精确对照（含 0.5 半整数中位数与 0.5 步长 MAD）
        const int width = 4;
        const int height = 3;
        const int srcStride = 7;
        const int maskStride = 6;
        var paddedSrc = new byte[height * srcStride];
        var paddedMask = new byte[height * maskStride];

        byte[,] pixels =
        {
            { 0, 1, 2, 10 },
            { 3, 200, 7, 9 },
            { 4, 250, 11, 15 }
        };
        byte[,] mask =
        {
            { 255, 255, 255, 255 },
            { 0, 0, 0, 0 },
            { 255, 0, 255, 0 }
        };

        var expectedSelected = new List<double>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                paddedSrc[(y * srcStride) + x] = pixels[y, x];
                paddedMask[(y * maskStride) + x] = mask[y, x];
                if (mask[y, x] != 0)
                {
                    expectedSelected.Add(pixels[y, x]);
                }
            }
        }

        PixelStatisticsCore.TryAnalyze8BitSingleChannel(
                paddedSrc, width, height, srcStride,
                hasMask: true, paddedMask, maskStride,
                out var fastSummary, out var fastErr)
            .Should().BeTrue(fastErr);

        PixelStatisticsCore.TryComputeStatistics(expectedSelected.ToArray(), out var oracleSummary, out var oracleErr)
            .Should().BeTrue(oracleErr);

        fastSummary.Mean.Should().BeApproximately(oracleSummary.Mean, 1e-14);
        fastSummary.StdDev.Should().BeApproximately(oracleSummary.StdDev, 1e-14);
        fastSummary.Min.Should().Be(oracleSummary.Min);
        fastSummary.Max.Should().Be(oracleSummary.Max);
        fastSummary.Median.Should().Be(oracleSummary.Median);
        fastSummary.Range.Should().Be(oracleSummary.Range);
        fastSummary.MedianAbsoluteDeviation.Should().Be(oracleSummary.MedianAbsoluteDeviation);
        fastSummary.StdError.Should().BeApproximately(oracleSummary.StdError, 1e-14);
        fastSummary.NonZeroCount.Should().Be(oracleSummary.NonZeroCount);
        fastSummary.SampleCount.Should().Be(oracleSummary.SampleCount);
    }

    [Fact]
    public void MultiChannel8BitAndFullDepthBuffers_ShouldProduceExactOutputContractAndZeroMaskSummary()
    {
        // 2x1 CV_8UC4 All 模式：验证 B/G/R/A 展平与分通道字典全部 18 个输出键
        byte[] bgra = [10, 20, 30, 40, 50, 60, 70, 80];
        PixelStatisticsCore.TryAnalyze8BitMultiChannelAll(
                bgra, width: 2, height: 1, sourceStrideBytes: 8, channels: 4,
                selectedChannel: "All", hasMask: false, ReadOnlySpan<byte>.Empty, 0,
                out var bgraAllResult, out var bgraErr)
            .Should().BeTrue(bgraErr);

        var dict = PixelStatisticsCore.CreateOutputDictionary(bgraAllResult);
        dict.Keys.Should().BeEquivalentTo([
            "Mean", "StdDev", "Min", "Max", "Median", "Range",
            "MedianAbsoluteDeviation", "StdError", "NonZeroCount", "SampleCount",
            "SelectedChannel", "ChannelsAnalyzed", "AggregationMode", "ChannelStats",
            "StatusCode", "StatusMessage", "Confidence", "UncertaintyPx"
        ]);
        dict["SelectedChannel"].Should().Be("All");
        dict["AggregationMode"].Should().Be("FlattenedChannels");
        ((string[])dict["ChannelsAnalyzed"]).Should().Equal("B", "G", "R", "A");
        Convert.ToDouble(dict["Mean"]).Should().BeApproximately(45.0, 1e-12);
        Convert.ToInt32(dict["SampleCount"]).Should().Be(8);

        var channelStats = dict["ChannelStats"].Should().BeOfType<Dictionary<string, object>>().Subject;
        channelStats.Keys.Should().BeEquivalentTo(["B", "G", "R", "A"]);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["B"])["Mean"]).Should().Be(30.0);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["G"])["Mean"]).Should().Be(40.0);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["R"])["Mean"]).Should().Be(50.0);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["A"])["Mean"]).Should().Be(60.0);

        // 全零掩码：SampleCount == 0 时返回全 0 统计摘要且不崩溃
        byte[] zeroMask = [0, 0];
        PixelStatisticsCore.TryAnalyze8BitMultiChannelAll(
                bgra, width: 2, height: 1, sourceStrideBytes: 8, channels: 4,
                selectedChannel: "All", hasMask: true, zeroMask, maskStrideBytes: 2,
                out var zeroResult, out var zeroErr)
            .Should().BeTrue(zeroErr);
        zeroResult.Aggregate.Should().Be(PixelStatisticsSummary.Empty);
        var zeroDict = PixelStatisticsCore.CreateOutputDictionary(zeroResult);
        Convert.ToDouble(zeroDict["Confidence"]).Should().Be(1.0);
        Convert.ToDouble(zeroDict["UncertaintyPx"]).Should().Be(0.0);
    }

    [Fact]
    public void AllSevenDepths_AndMultiChannel16U32F_ShouldComputeExactNativeDomainStatistics()
    {
        // CV_8S (有符号负值)
        sbyte[] s8 = [-128, -20, 0, 40, 108];
        PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                MemoryMarshal.AsBytes(s8.AsSpan()), 5, 1, 5, PixelStatisticsDepth.Cv8S,
                hasMask: false, ReadOnlySpan<byte>.Empty, 0, out var s8Summary, out var s8Err)
            .Should().BeTrue(s8Err);
        s8Summary.Mean.Should().Be(0.0);
        s8Summary.Min.Should().Be(-128.0);
        s8Summary.Max.Should().Be(108.0);
        s8Summary.NonZeroCount.Should().Be(4);

        // CV_16U (无 8 位截断，保持 65535 满量程精度)
        ushort[] u16 = [65000, 65100, 65200, 65500];
        PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                MemoryMarshal.AsBytes(u16.AsSpan()), 4, 1, 8, PixelStatisticsDepth.Cv16U,
                hasMask: false, ReadOnlySpan<byte>.Empty, 0, out var u16Summary, out var u16Err)
            .Should().BeTrue(u16Err);
        u16Summary.Mean.Should().Be(65200.0);
        u16Summary.Median.Should().Be(65150.0);
        u16Summary.Range.Should().Be(500.0);

        // CV_16S
        short[] s16 = [-30000, -10000, 10000, 30000];
        PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                MemoryMarshal.AsBytes(s16.AsSpan()), 4, 1, 8, PixelStatisticsDepth.Cv16S,
                hasMask: false, ReadOnlySpan<byte>.Empty, 0, out var s16Summary, out var s16Err)
            .Should().BeTrue(s16Err);
        s16Summary.Mean.Should().Be(0.0);
        s16Summary.Median.Should().Be(0.0);
        s16Summary.MedianAbsoluteDeviation.Should().Be(20000.0);

        // CV_32S (高均值大整数无灾难性相消)
        int[] s32 = [1_000_000_000 - 2, 1_000_000_000, 1_000_000_000 + 2];
        PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                MemoryMarshal.AsBytes(s32.AsSpan()), 3, 1, 12, PixelStatisticsDepth.Cv32S,
                hasMask: false, ReadOnlySpan<byte>.Empty, 0, out var s32Summary, out var s32Err)
            .Should().BeTrue(s32Err);
        s32Summary.Mean.Should().Be(1_000_000_000.0);
        s32Summary.StdDev.Should().BeApproximately(Math.Sqrt(8.0 / 3.0), 1e-14);

        // CV_32FC3 分通道提取 (R) 与 All 展平
        float[] f32C3 = [1.5f, 10.5f, 100.25f, 3.5f, 20.5f, 200.75f];
        PixelStatisticsCore.TryAnalyzeInterleavedChannelBuffer(
                MemoryMarshal.AsBytes(f32C3.AsSpan()), 2, 1, 24, PixelStatisticsDepth.Cv32F,
                channels: 3, componentIndex: 2, hasMask: false, ReadOnlySpan<byte>.Empty, 0,
                out var rSummary, out var rErr)
            .Should().BeTrue(rErr);
        rSummary.Mean.Should().BeApproximately(150.5, 1e-6);
        rSummary.StdDev.Should().BeApproximately(50.25, 1e-6);

        // CV_64FC1（使用精确二进制幂次偏移 2^-9 = 1/512，使得 1e9 ± step 在 IEEE-754 double 中零舍入损失）
        const double exactStep = 1.0 / 512.0;
        double[] f64 = [1e9 - exactStep, 1e9, 1e9 + exactStep];
        PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                MemoryMarshal.AsBytes(f64.AsSpan()), 3, 1, 24, PixelStatisticsDepth.Cv64F,
                hasMask: false, ReadOnlySpan<byte>.Empty, 0, out var f64Summary, out var f64Err)
            .Should().BeTrue(f64Err);
        f64Summary.Mean.Should().Be(1e9);
        f64Summary.StdDev.Should().BeApproximately(exactStep * Math.Sqrt(2.0 / 3.0), 1e-15);
    }

    [Fact]
    public void NonFiniteFloatingPointSamples_ShouldFailClosedAcrossAllFloatingPaths()
    {
        foreach (var bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            double[] samples = [1.0, 2.0, bad, 4.0];
            PixelStatisticsCore.TryComputeStatistics(samples, out _, out var sampleErr).Should().BeFalse();
            sampleErr.Should().Contain("NONFINITE");

            byte[] maskExcludingBad = [255, 255, 0, 255];
            PixelStatisticsCore.TryAnalyzeSingleChannelBuffer(
                    MemoryMarshal.AsBytes(samples.AsSpan()), 4, 1, 32, PixelStatisticsDepth.Cv64F,
                    hasMask: true, maskExcludingBad, 4, out _, out var f64Err)
                .Should().BeFalse("masked-out non-finite CV_64F values must still fail closed per image contract");
            f64Err.Should().Contain("NONFINITE");
        }

        foreach (var badFloat in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            float[] c3 = [1.0f, 2.0f, 3.0f, 4.0f, badFloat, 6.0f];
            byte[] maskOnlyFirst = [255, 0];

            PixelStatisticsCore.TryAnalyzeInterleavedChannelBuffer(
                    MemoryMarshal.AsBytes(c3.AsSpan()), 2, 1, 24, PixelStatisticsDepth.Cv32F,
                    channels: 3, componentIndex: 0, hasMask: true, maskOnlyFirst, 2, out _, out var compErr)
                .Should().BeFalse();
            compErr.Should().Contain("NONFINITE");

            PixelStatisticsCore.TryAnalyzeMultiChannelAllBuffer(
                    MemoryMarshal.AsBytes(c3.AsSpan()), 2, 1, 24, PixelStatisticsDepth.Cv32F,
                    channels: 3, selectedChannel: "All", hasMask: true, maskOnlyFirst, 2, out _, out var allErr)
                .Should().BeFalse();
            allErr.Should().Contain("NONFINITE");
        }
    }

    [Fact]
    public void RoiMaskAndChannelPlanValidation_ShouldEnforceStrictBoundsAndSingleChannelFallback()
    {
        // ROI 正常延伸至右下边界
        PixelStatisticsCore.TryResolveRoi(10, 15, 0, 0, 80, 60, out var toEdgeRoi, out var roiErr)
            .Should().BeTrue(roiErr);
        toEdgeRoi.Should().Be(new PixelStatisticsRoi(10, 15, 70, 45));

        // ROI 起点越界与显式宽高越界严格拦截
        PixelStatisticsCore.TryResolveRoi(80, 0, 0, 0, 80, 60, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryResolveRoi(0, 60, 0, 0, 80, 60, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryResolveRoi(70, 10, 11, 20, 80, 60, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryResolveRoi(10, 50, 20, 11, 80, 60, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryResolveRoi(10, 10, int.MaxValue, 10, 80, 60, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryResolveRoi(-1, 0, 10, 10, 80, 60, out _, out _).Should().BeFalse();

        // Mask 尺寸对齐：全图尺寸 -> ROI 裁剪；ROI 尺寸 -> 原点对齐；其他 -> 失败关闭
        var subRoi = new PixelStatisticsRoi(10, 15, 20, 25);
        PixelStatisticsCore.TryResolveMaskCrop(80, 60, 80, 60, subRoi, out var fullCrop, out _).Should().BeTrue();
        fullCrop.Should().Be(subRoi);

        PixelStatisticsCore.TryResolveMaskCrop(20, 25, 80, 60, subRoi, out var roiCrop, out _).Should().BeTrue();
        roiCrop.Should().Be(new PixelStatisticsRoi(0, 0, 20, 25));

        PixelStatisticsCore.TryResolveMaskCrop(8, 8, 80, 60, subRoi, out _, out var mismatchErr).Should().BeFalse();
        mismatchErr.Should().Contain("Mask");

        // Mask 位深/通道契约与 > 1 阈值规则
        PixelStatisticsCore.TryValidateMaskLayout("CV_16U", 1, out var maskDepthErr).Should().BeFalse();
        maskDepthErr.Should().Contain("Mask");
        PixelStatisticsCore.TryValidateMaskLayout("CV_8U", 2, out var maskChErr).Should().BeFalse();
        maskChErr.Should().Contain("Mask");

        byte[] rawMask = [0, 1, 2, 255];
        Span<byte> binMask = stackalloc byte[4];
        PixelStatisticsCore.TryBuildBinaryRoiMask8U(
                rawMask, 4, 1, 1, 4, 4, 1, new PixelStatisticsRoi(0, 0, 4, 1), binMask, out var binErr)
            .Should().BeTrue(binErr);
        binMask.ToArray().Should().Equal(0, 0, 255, 255);

        // 单通道输入请求 R/G/B/All 回退为 ChannelsAnalyzed = ["Gray"] 且无 ChannelStats
        foreach (var ch in new[] { PixelStatisticsChannel.Gray, PixelStatisticsChannel.R, PixelStatisticsChannel.G, PixelStatisticsChannel.B, PixelStatisticsChannel.All })
        {
            PixelStatisticsCore.TryBuildChannelPlan(1, ch, ch.ToString(), out var c1Plan, out var planErr)
                .Should().BeTrue(planErr);
            c1Plan.Mode.Should().Be(PixelStatisticsChannelPlanMode.SingleChannelDirect);
            c1Plan.SelectedChannel.Should().Be(ch.ToString());
            c1Plan.ChannelsAnalyzed.Should().Equal("Gray");
            c1Plan.AggregationMode.Should().Be("SingleChannel");

            var singleDict = PixelStatisticsCore.CreateOutputDictionary(
                PixelStatisticsCore.BuildSingleChannelResult(PixelStatisticsSummary.Empty, c1Plan));
            singleDict.Should().NotContainKey("ChannelStats");
        }

        // Image 位深 × 通道契约矩阵核对
        PixelStatisticsCore.TryValidateImageLayout("CV_64F", 1, out _, out _).Should().BeTrue();
        PixelStatisticsCore.TryValidateImageLayout("CV_64F", 3, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryValidateImageLayout("CV_32S", 1, out _, out _).Should().BeTrue();
        PixelStatisticsCore.TryValidateImageLayout("CV_32S", 3, out _, out _).Should().BeFalse();
        PixelStatisticsCore.TryValidateImageLayout("CV_16U", 4, out _, out _).Should().BeTrue();
        PixelStatisticsCore.TryValidateImageLayout("CV_8U", 2, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void SelectKth_OnAdversarialLargeSequences_ShouldMatchSortedOrderStatistics()
    {
        const int n = 4096;
        var sorted = Enumerable.Range(0, n).Select(i => (double)i).ToArray();
        var reversed = sorted.Reverse().ToArray();
        var organPipe = new double[n];
        for (var i = 0; i < n / 2; i++)
        {
            organPipe[i] = i * 2;
            organPipe[n - 1 - i] = (i * 2) + 1;
        }

        var sawtooth = Enumerable.Range(0, n).Select(i => (double)((i * 97) % 113)).ToArray();
        var mostlyEqual = Enumerable.Repeat(42.0, n).ToArray();
        mostlyEqual[0] = -100.0;
        mostlyEqual[n - 1] = 999.0;

        foreach (var dataset in new[] { sorted, reversed, organPipe, sawtooth, mostlyEqual })
        {
            var oracle = (double[])dataset.Clone();
            Array.Sort(oracle);

            foreach (var k in new[] { 0, 1, (n / 2) - 1, n / 2, n - 2, n - 1 })
            {
                var work = (double[])dataset.Clone();
                PixelStatisticsCore.SelectKth(work, k).Should().Be(oracle[k]);
            }

            var medianWork = (double[])dataset.Clone();
            var expectedMedian = (oracle[(n - 1) / 2] + oracle[n / 2]) * 0.5;
            PixelStatisticsCore.ComputeMedianInPlace(medianWork).Should().Be(expectedMedian);
        }
    }

    [Fact]
    public void TryComputeStatistics_WithOppositeSignAndSameSignExtremeDoubleBounds_ShouldNotOverflowMedianOrMad()
    {
        // Opposite-sign extreme CV_64F pair [-1e308, 1e308]: upper - lower overflows double, midpoint must remain 0
        PixelStatisticsCore.TryComputeStatistics([-1e308, 1e308], out var oppSummary, out var oppErr)
            .Should().BeTrue(oppErr);
        oppSummary.Mean.Should().Be(0.0);
        oppSummary.Median.Should().Be(0.0);
        oppSummary.MedianAbsoluteDeviation.Should().Be(1e308);
        oppSummary.StdDev.Should().Be(1e308);
        double.IsFinite(oppSummary.Range).Should().BeTrue();
        oppSummary.Range.Should().Be(double.MaxValue);
        double.IsFinite(oppSummary.StdError).Should().BeTrue();

        // Full IEEE-754 bounds [-double.MaxValue, double.MaxValue]
        PixelStatisticsCore.TryComputeStatistics([-double.MaxValue, double.MaxValue], out var maxSummary, out var maxErr)
            .Should().BeTrue(maxErr);
        maxSummary.Mean.Should().Be(0.0);
        maxSummary.Median.Should().Be(0.0);
        maxSummary.MedianAbsoluteDeviation.Should().Be(double.MaxValue);
        maxSummary.StdDev.Should().Be(double.MaxValue);
        double.IsFinite(maxSummary.Range).Should().BeTrue();
        maxSummary.Range.Should().Be(double.MaxValue);

        // Same-sign extreme positive [1e308, 1.6e308] and negative [-1.6e308, -1e308]: lower + upper would overflow, span path stays exact
        PixelStatisticsCore.TryComputeStatistics([1e308, 1.6e308], out var posSummary, out var posErr)
            .Should().BeTrue(posErr);
        posSummary.Median.Should().BeApproximately(1.3e308, 1e293);
        posSummary.MedianAbsoluteDeviation.Should().BeApproximately(0.3e308, 1e293);

        PixelStatisticsCore.TryComputeStatistics([-1.6e308, -1e308], out var negSummary, out var negErr)
            .Should().BeTrue(negErr);
        negSummary.Median.Should().BeApproximately(-1.3e308, 1e293);
        negSummary.MedianAbsoluteDeviation.Should().BeApproximately(0.3e308, 1e293);

        // Asymmetric 4-element opposite-sign extreme values [-1.7e308, -0.5e308, 1.5e308, 1.7e308]
        PixelStatisticsCore.TryComputeStatistics([-1.7e308, -0.5e308, 1.5e308, 1.7e308], out var asymSummary, out var asymErr)
            .Should().BeTrue(asymErr);
        asymSummary.Median.Should().BeApproximately(0.5e308, 1e293);
        asymSummary.MedianAbsoluteDeviation.Should().BeApproximately(1.1e308, 1e293);
        double.IsFinite(asymSummary.StdDev).Should().BeTrue();

        // Opposite-sign subnormal midpoint [-double.Epsilon, 3 * double.Epsilon] and subnormal variance [1e-200, 2e-200, 3e-200]
        PixelStatisticsCore.TryComputeStatistics([-double.Epsilon, 3.0 * double.Epsilon], out var subSummary, out var subErr)
            .Should().BeTrue(subErr);
        subSummary.Median.Should().Be(double.Epsilon);
        subSummary.MedianAbsoluteDeviation.Should().Be(2.0 * double.Epsilon);

        PixelStatisticsCore.TryComputeStatistics([1e-200, 2e-200, 3e-200], out var tinyVarSummary, out var tinyVarErr)
            .Should().BeTrue(tinyVarErr);
        tinyVarSummary.StdDev.Should().BeApproximately(Math.Sqrt(2.0 / 3.0) * 1e-200, 1e-212);
    }

    [Theory]
    [InlineData("Gray|灰度强度", "Gray")]
    [InlineData("All|全部通道展平与分通道统计", "All")]
    [InlineData("R|R红色通道", "R")]
    public void TryParseChannel_WithPipeLabel_ShouldNormalizeCanonicalChannel(
        string raw,
        string expectedCanonical)
    {
        PixelStatisticsCore.TryParseChannel(raw, out var channel, out var canonical, out var error)
            .Should().BeTrue(error);
        channel.Should().Be(Enum.Parse<PixelStatisticsChannel>(expectedCanonical));
        canonical.Should().Be(expectedCanonical);
    }

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("PixelStatistics", OperatorType.PixelStatistics, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "any", value));
            }
        }

        return op;
    }
}
