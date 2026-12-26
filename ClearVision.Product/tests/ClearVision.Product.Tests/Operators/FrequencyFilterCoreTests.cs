using System.Globalization;
using System.Numerics;
using System.Reflection;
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

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FrequencyFilterCoreTests
{
    [Fact]
    public void Metadata_DefaultsRulesAndGenerationDependencies_ShouldBeConsistent()
    {
        var operatorType = typeof(FrequencyFilterOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false).ToArray();
        deps.Select(d => d.DependencyType).Should().Contain(typeof(FrequencyFilterCore));

        var paramAttrs = operatorType
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .ToDictionary(a => a.Name, StringComparer.Ordinal);

        paramAttrs["FilterType"].DefaultValue.Should().Be(FrequencyFilterCore.DefaultFilterType);
        paramAttrs["CutoffLow"].DefaultValue.Should().Be(FrequencyFilterCore.DefaultCutoffLow);
        paramAttrs["CutoffLow"].Min.Should().Be(FrequencyFilterCore.MinCutoff);
        paramAttrs["CutoffLow"].Max.Should().Be(FrequencyFilterCore.MaxNormalizedCutoff);
        paramAttrs["CutoffHigh"].DefaultValue.Should().Be(FrequencyFilterCore.DefaultCutoffHigh);
        paramAttrs["CutoffHigh"].Min.Should().Be(FrequencyFilterCore.MinCutoff);
        paramAttrs["CutoffHigh"].Max.Should().Be(FrequencyFilterCore.MaxNormalizedCutoff);
        paramAttrs["Order"].DefaultValue.Should().Be(FrequencyFilterCore.DefaultOrder);
        paramAttrs["Order"].Min.Should().Be(FrequencyFilterCore.MinOrder);
        paramAttrs["Order"].Max.Should().Be(FrequencyFilterCore.MaxOrder);

        var op = CreateOperator();
        FrequencyFilterCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.FilterType.Should().Be(FrequencyFilterCore.DefaultFilterType);
        parsed.CutoffLow.Should().Be(FrequencyFilterCore.DefaultCutoffLow);
        parsed.CutoffHigh.Should().Be(FrequencyFilterCore.DefaultCutoffHigh);
        parsed.Order.Should().Be(FrequencyFilterCore.DefaultOrder);

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(r => r.Parameter, StringComparer.Ordinal);

        rules.Should().ContainKey("CutoffHigh");
        var rule = rules["CutoffHigh"];
        var expectedConditions = new[]
        {
            "FilterType==lowpass",
            "FilterType==low",
            "FilterType==highpass",
            "FilterType==high"
        };
        rule.DisabledWhenAny.Should().Equal(expectedConditions);
        rule.HiddenWhenAny.Should().Equal(expectedConditions);
        rule.IgnoredWhenAny.Should().Equal(expectedConditions);
        rule.ReasonCode.Should().Be(FrequencyFilterCore.CutoffHighRuleReasonCode);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.FrequencyFilter)!;

        foreach (var singleBandMode in new[] { "lowpass", "low", "highpass", "high" })
        {
            var states = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["FilterType"] = singleBandMode })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
            states["CutoffHigh"].EffectiveDisabled.Should().BeTrue();
            states["CutoffHigh"].EffectiveVisible.Should().BeFalse();
            states["CutoffHigh"].EffectiveIgnored.Should().BeTrue();
        }

        foreach (var bandMode in new[] { "bandpass", "bandstop" })
        {
            var states = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["FilterType"] = bandMode })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
            states["CutoffHigh"].EffectiveDisabled.Should().BeFalse();
            states["CutoffHigh"].EffectiveVisible.Should().BeTrue();
            states["CutoffHigh"].EffectiveIgnored.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("FilterType", "unknown")]
    [InlineData("FilterType", "")]
    [InlineData("CutoffLow", "NaN")]
    [InlineData("CutoffLow", "Infinity")]
    [InlineData("CutoffLow", "-Infinity")]
    [InlineData("CutoffLow", "∞")]
    [InlineData("CutoffLow", "-∞")]
    [InlineData("CutoffLow", "abc")]
    [InlineData("CutoffLow", "0,2")]
    [InlineData("CutoffLow", "0")]
    [InlineData("CutoffLow", "0.5001")]
    [InlineData("Order", "0")]
    [InlineData("Order", "33")]
    [InlineData("Order", "2.5")]
    [InlineData("Order", "NaN")]
    [InlineData("Order", "Infinity")]
    public void ValidateParameters_WithInvalidStaticParameters_ShouldReject(string paramName, string rawValue)
    {
        var sut = new FrequencyFilterOperator(NullLogger<FrequencyFilterOperator>.Instance);
        var op = CreateOperator((paramName, rawValue));

        FrequencyFilterCore.ValidateParameters(op).IsValid.Should().BeFalse();
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("bandpass", "NaN")]
    [InlineData("bandpass", "Infinity")]
    [InlineData("bandpass", "∞")]
    [InlineData("bandpass", "0,3")]
    [InlineData("bandpass", "-0.1")]
    [InlineData("bandstop", "0.8")]
    [InlineData("band", "0")]
    [InlineData("notch", "abc")]
    public void ValidateParameters_InBandModesWithInvalidCutoffHigh_ShouldReject(string filterType, string rawCutoffHigh)
    {
        var sut = new FrequencyFilterOperator(NullLogger<FrequencyFilterOperator>.Instance);
        var op = CreateOperator(("FilterType", filterType), ("CutoffHigh", rawCutoffHigh));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("lowpass", "NaN")]
    [InlineData("low", "Infinity")]
    [InlineData("highpass", "-5.0")]
    [InlineData("high", "not-a-number")]
    public void ValidateParameters_InLowpassOrHighpass_ShouldIgnoreInvalidCutoffHigh(string filterType, object ignoredCutoffHigh)
    {
        var sut = new FrequencyFilterOperator(NullLogger<FrequencyFilterOperator>.Instance);
        var op = CreateOperator(
            ("FilterType", filterType),
            ("CutoffLow", 0.15),
            ("CutoffHigh", ignoredCutoffHigh),
            ("Order", 4));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        FrequencyFilterCore.TryResolveRuntimeOptions(op, null, out var runtime, out var error).Should().BeTrue(error);
        runtime.EffectiveCutoffLow.Should().BeApproximately(0.15, 1e-12);
        runtime.EffectiveOrder.Should().Be(4);
        runtime.WasClamped.Should().BeFalse();
    }

    [Fact]
    public void TryParseParameters_AndRuntimeOptions_UnderDeDeCultureAndJsonElements_ShouldWorkAndPreferInputs()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            using var doc = JsonDocument.Parse("""{"type": "BAND", "low": "0.125", "high": 0.375, "order": "6", "badComma": "0,2"}""");

            var op = CreateOperator(
                ("FilterType", doc.RootElement.GetProperty("type").Clone()),
                ("CutoffLow", doc.RootElement.GetProperty("low").Clone()),
                ("CutoffHigh", doc.RootElement.GetProperty("high").Clone()),
                ("Order", doc.RootElement.GetProperty("order").Clone()));

            FrequencyFilterCore.TryParseParameters(op, out var parsed, out var parseError).Should().BeTrue(parseError);
            parsed.FilterType.Should().Be("bandpass");
            parsed.CutoffLow.Should().BeApproximately(0.125, 1e-12);
            parsed.CutoffHigh.Should().BeApproximately(0.375, 1e-12);
            parsed.Order.Should().Be(6);

            // Input ports override node parameters and clamp out-of-range finite values at runtime
            var inputs = new Dictionary<string, object>
            {
                ["FilterType"] = "notch",
                ["CutoffLow"] = -0.2,
                ["CutoffHigh"] = 0.9,
                ["Order"] = 100L
            };
            FrequencyFilterCore.TryResolveRuntimeOptions(op, inputs, out var runtime, out var runtimeError).Should().BeTrue(runtimeError);
            runtime.FilterType.Should().Be("bandstop");
            runtime.EffectiveCutoffLow.Should().Be(FrequencyFilterCore.MinCutoff);
            runtime.EffectiveCutoffHigh.Should().Be(FrequencyFilterCore.MaxNormalizedCutoff);
            runtime.EffectiveOrder.Should().Be(FrequencyFilterCore.MaxOrder);
            runtime.WasClamped.Should().BeTrue();

            // Comma decimal in de-DE must fail closed instead of parsing "0,2" as 0.2
            var commaInputs = new Dictionary<string, object>
            {
                ["CutoffLow"] = doc.RootElement.GetProperty("badComma").Clone()
            };
            FrequencyFilterCore.TryResolveRuntimeOptions(op, commaInputs, out _, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData("CutoffLow", double.NaN)]
    [InlineData("CutoffLow", double.PositiveInfinity)]
    [InlineData("CutoffHigh", "Infinity")]
    [InlineData("CutoffHigh", "∞")]
    [InlineData("Order", 2.5)]
    [InlineData("Order", "2.5")]
    [InlineData("FilterType", "invalid-mode")]
    public void TryResolveRuntimeOptions_WithMalformedOrNonFiniteInputs_ShouldFailClosed(string key, object badValue)
    {
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { [key] = badValue };

        FrequencyFilterCore.TryResolveRuntimeOptions(op, inputs, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1_073_741_824)]
    [InlineData(int.MaxValue)]
    public void ButterworthAndBandFilters_WithLargeOrder_ShouldNotOverflowAndShouldClampSymmetrically(int hugeOrder)
    {
        // Regression for 2 * order signed 32-bit overflow (previously inverted lowpass into highpass!)
        var lowpassDc = FrequencyFilterCore.ButterworthLowpass(0.0, 0.2, hugeOrder);
        var lowpassPass = FrequencyFilterCore.ButterworthLowpass(0.05, 0.2, hugeOrder);
        var lowpassCutoff = FrequencyFilterCore.ButterworthLowpass(0.2, 0.2, hugeOrder);
        var lowpassStop = FrequencyFilterCore.ButterworthLowpass(0.4, 0.2, hugeOrder);

        lowpassDc.Should().Be(1.0);
        lowpassPass.Should().BeGreaterThan(0.9999);
        lowpassCutoff.Should().BeApproximately(0.5, 1e-12);
        lowpassStop.Should().BeLessThan(1e-15);

        // Symmetric clamping to MaxOrder=32 across lowpass, highpass, bandpass, and bandstop
        foreach (var filterType in new[] { "lowpass", "highpass", "bandpass", "bandstop" })
        {
            foreach (var freq in new[] { 0.0, 0.05, 0.1, 0.2, 0.3, 0.45 })
            {
                var hugeGain = FrequencyFilterCore.EvaluateFilter(filterType, freq, 0.1, 0.3, hugeOrder);
                var maxClampedGain = FrequencyFilterCore.EvaluateFilter(filterType, freq, 0.1, 0.3, FrequencyFilterCore.MaxOrder);
                hugeGain.Should().BeApproximately(maxClampedGain, 1e-15);
            }
        }
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(5, 7)]
    [InlineData(7, 5)]
    [InlineData(1, 1)]
    public void ShiftQuadrantsBuffer_EvenAndOddDimensions_ShouldPlaceDcAtGeometricCenterAndOrderFrequenciesMonotonically(
        int width,
        int height)
    {
        // Standard fftfreq convention in [-0.5, +0.5): index < (N + 1) / 2 is non-negative, otherwise negative (including Nyquist -0.5 for even N)
        static double StandardFftFreq(int srcIndex, int n) =>
            srcIndex < (n + 1) / 2 ? (double)srcIndex / n : (double)(srcIndex - n) / n;

        var shiftedFreqX = Enumerable.Range(0, width)
            .Select(dstX => StandardFftFreq(FrequencyFilterCore.ComputeFftShiftSourceIndex(dstX, width), width))
            .ToArray();
        var shiftedFreqY = Enumerable.Range(0, height)
            .Select(dstY => StandardFftFreq(FrequencyFilterCore.ComputeFftShiftSourceIndex(dstY, height), height))
            .ToArray();

        shiftedFreqX[width / 2].Should().Be(0.0, "DC X bin must land at geometric center width / 2");
        shiftedFreqY[height / 2].Should().Be(0.0, "DC Y bin must land at geometric center height / 2");

        for (var i = 1; i < width; i++)
        {
            shiftedFreqX[i].Should().BeGreaterThan(shiftedFreqX[i - 1], "fftshift X frequencies in [-0.5, 0.5) must be strictly increasing");
        }

        for (var i = 1; i < height; i++)
        {
            shiftedFreqY[i].Should().BeGreaterThan(shiftedFreqY[i - 1], "fftshift Y frequencies in [-0.5, 0.5) must be strictly increasing");
        }

        // Verify 2D lowpass mask peak lands squarely at (width / 2, height / 2) and radial distance from center is monotonic
        var mask = FrequencyFilterCore.CreateFilterMask2DBuffer("lowpass", width, height, 0.15, 0.3, 4);
        mask[0].Should().Be(1.0f);

        var shifted = FrequencyFilterCore.ShiftQuadrantsBuffer(mask, width, height);
        var centerIndex = (height / 2) * width + (width / 2);
        shifted[centerIndex].Should().Be(1.0f);

        if (width > 1 || height > 1)
        {
            for (var idx = 0; idx < shifted.Length; idx++)
            {
                if (idx != centerIndex)
                {
                    shifted[idx].Should().BeLessThan(1.0f);
                }
            }
        }
    }

    [Fact]
    public void CreateFilterMask1D_And2DBuffer_ShouldPreserveConjugateSymmetryForEvenAndOddSizes()
    {
        foreach (var n in new[] { 64, 65 })
        {
            foreach (var mode in new[] { "lowpass", "highpass", "bandpass", "bandstop" })
            {
                var mask1D = FrequencyFilterCore.CreateFilterMask1D(mode, n, 0.12, 0.28, 4);
                for (var k = 1; k < n; k++)
                {
                    mask1D[k].Should().BeApproximately(mask1D[n - k], 1e-12);
                }
            }
        }

        const int width = 9;
        const int height = 7;
        var mask2D = FrequencyFilterCore.CreateFilterMask2DBuffer("bandpass", width, height, 0.1, 0.32, 3);
        for (var y = 0; y < height; y++)
        {
            var conjY = (height - y) % height;
            for (var x = 0; x < width; x++)
            {
                var conjX = (width - x) % width;
                mask2D[y * width + x].Should().BeApproximately(mask2D[conjY * width + conjX], 1e-6f);
            }
        }
    }

    [Fact]
    public async Task PureManaged1DAndValidationGuards_ShouldRejectEmptyAndNonFiniteSpectraWithoutOpenCv()
    {
        FrequencyFilterCore.TryFilterSpectrum1D(
                Array.Empty<Complex>(), "lowpass", 0.1, 0.3, 2, out _, out _, out var emptyError)
            .Should().BeFalse();
        emptyError.Should().Contain("empty");

        FrequencyFilterCore.TryFilterSpectrum1D(
                [Complex.One, new Complex(double.NaN, 0.0)], "lowpass", 0.1, 0.3, 2, out _, out _, out var nanError)
            .Should().BeFalse();
        nanError.Should().Contain("non-finite");

        FrequencyFilterCore.TryFilterSpectrum1D(
                [Complex.One, new Complex(0.0, double.NegativeInfinity)], "lowpass", 0.1, 0.3, 2, out _, out _, out var infError)
            .Should().BeFalse();
        infError.Should().Contain("non-finite");

        // Operator.ExecuteAsync fail-closed branches before OpenCV visualization is touched
        var sut = new FrequencyFilterOperator(NullLogger<FrequencyFilterOperator>.Instance);
        var op = CreateOperator();

        var emptyResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = Array.Empty<Complex>()
        });
        emptyResult.IsSuccess.Should().BeFalse();

        var nanResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { Complex.One, new Complex(double.PositiveInfinity, 1.0) }
        });
        nanResult.IsSuccess.Should().BeFalse();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> cancelAct = () => sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { Complex.One, Complex.Zero }
        }, cts.Token);
        await cancelAct.Should().ThrowAsync<OperationCanceledException>();
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("FrequencyFilter", OperatorType.FrequencyFilter, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    [Fact]
    public void BandCutoffOrdering_JsonIntegralFloatOrder_AndIgnoredCutoffHighIsolation_ShouldBehaveConsistently()
    {
        // 1. Static ValidateParameters rejects CutoffLow > CutoffHigh in bandpass/bandstop
        var invertedBandOp = CreateOperator(
            ("FilterType", "bandpass"),
            ("CutoffLow", 0.35),
            ("CutoffHigh", 0.15));
        FrequencyFilterCore.ValidateParameters(invertedBandOp).IsValid.Should().BeFalse();

        // 2. JsonElement integral float (e.g. 5.0) is accepted for Order
        using var doc = JsonDocument.Parse("""{"order": 5.0}""");
        var floatIntOrderOp = CreateOperator(("Order", doc.RootElement.GetProperty("order").Clone()));
        FrequencyFilterCore.TryParseParameters(floatIntOrderOp, out var parsedOrder, out var orderErr).Should().BeTrue(orderErr);
        parsedOrder.Order.Should().Be(5);

        // 3. Out-of-range ignored CutoffHigh parameter in lowpass does not pollute EffectiveCutoffHigh
        var lowpassIgnoredHighOp = CreateOperator(
            ("FilterType", "lowpass"),
            ("CutoffLow", 0.18),
            ("CutoffHigh", -5.0));
        FrequencyFilterCore.TryResolveRuntimeOptions(lowpassIgnoredHighOp, null, out var lowpassRuntime, out var lowpassErr).Should().BeTrue(lowpassErr);
        lowpassRuntime.EffectiveCutoffHigh.Should().Be(FrequencyFilterCore.DefaultCutoffHigh);
        lowpassRuntime.WasClamped.Should().BeFalse();

        // 4. Runtime port override with inverted CutoffLow/CutoffHigh in bandpass reports ordered EffectiveCutoffLow <= EffectiveCutoffHigh
        var runtimeInvertedInputs = new Dictionary<string, object>
        {
            ["FilterType"] = "bandpass",
            ["CutoffLow"] = 0.36,
            ["CutoffHigh"] = 0.12
        };
        FrequencyFilterCore.TryResolveRuntimeOptions(CreateOperator(), runtimeInvertedInputs, out var bandRuntime, out var bandErr).Should().BeTrue(bandErr);
        bandRuntime.EffectiveCutoffLow.Should().BeApproximately(0.12, 1e-12);
        bandRuntime.EffectiveCutoffHigh.Should().BeApproximately(0.36, 1e-12);
    }

    [Theory]
    [InlineData("lowpass")]
    [InlineData("highpass")]
    public void SingleCutoffFilters_WhenCutoffLowExceedsHiddenCutoffHigh_ShouldUseCutoffLowIndependently(string filterType)
    {
        // Regression for Codex #4928063543: CutoffLow=0.40 with default hidden CutoffHigh=0.30 must yield -3dB gain 0.5 at f=0.40.
        var gainAtCutoff = FrequencyFilterCore.EvaluateFilter(filterType, normalizedFrequency: 0.40, cutoffLow: 0.40, cutoffHigh: 0.30, order: 2);
        gainAtCutoff.Should().BeApproximately(0.5, 1e-12);

        var mask1D = FrequencyFilterCore.CreateFilterMask1D(filterType, sampleCount: 10, cutoffLow: 0.40, cutoffHigh: 0.15, order: 2);
        // Bin index 4 of N=10 has normalized frequency 4/10 = 0.40 -> exact 0.5 gain
        mask1D[4].Should().BeApproximately(0.5, 1e-12);

        var mask2D = FrequencyFilterCore.CreateFilterMask2DBuffer(filterType, width: 10, height: 10, cutoffLow: 0.40, cutoffHigh: 0.15, order: 2);
        // Row y=0 (fy=0), col x=4 (fx=0.40) -> radius = 0.40 -> exact 0.5 gain
        mask2D[4].Should().BeApproximately(0.5f, 1e-6f);
    }

    [Fact]
    public void NarrowbandButterworthBandstopAndBandpass_ShouldFullyNotchCenterAndPreserveSymmetricHalfPowerEdges()
    {
        const double low = 0.14;
        const double high = 0.16;
        var center = Math.Sqrt(low * high);

        // 标准 Butterworth 带阻：中心完全抑制 (=0)，直流完全保留 (=1)，两侧截止频率精确 -3dB (=0.5)
        FrequencyFilterCore.EvaluateFilter("bandstop", center, low, high, 2).Should().BeApproximately(0.0, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandstop", 0.0, low, high, 2).Should().BeApproximately(1.0, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandstop", low, low, high, 2).Should().BeApproximately(0.5, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandstop", high, low, high, 2).Should().BeApproximately(0.5, 1e-9);

        // 标准 Butterworth 带通：中心无衰减 (=1)，直流归零 (=0)，两侧截止频率精确 -3dB (=0.5)
        FrequencyFilterCore.EvaluateFilter("bandpass", center, low, high, 2).Should().BeApproximately(1.0, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandpass", 0.0, low, high, 2).Should().BeApproximately(0.0, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandpass", low, low, high, 2).Should().BeApproximately(0.5, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandpass", high, low, high, 2).Should().BeApproximately(0.5, 1e-9);

        // Pipe-labeled FilterType & duplicate parameter/port conflict fail-closed
        var pipeOp = CreateOperator(("FilterType", "bandstop|带阻滤波"), ("CutoffLow", 0.1), ("CutoffHigh", 0.2));
        FrequencyFilterCore.TryParseParameters(pipeOp, out var parsed, out var err).Should().BeTrue(err);
        parsed.FilterType.Should().Be("bandstop");

        var dupOp = CreateOperator(("Order", 2), ("order", 4));
        FrequencyFilterCore.TryParseParameters(dupOp, out _, out _).Should().BeFalse();

        var dupInputs = new Dictionary<string, object> { ["CutoffLow"] = 0.1, ["cutofflow"] = 0.2 };
        FrequencyFilterCore.TryResolveRuntimeOptions(CreateOperator(), dupInputs, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void LowFrequencyNarrowbandButterworth_NearMinCutoff_ShouldKeepHalfPowerCutoffEdges()
    {
        // Regression for PR #147 Codex finding: absolute 1e-15 center tolerance treated cutoff edge near MinCutoff as center.
        const double low = 1e-6;
        const double high = 1.0001e-6;
        var center = Math.Sqrt(low * high);

        var maskStop = FrequencyFilterCore.CreateFilterMask1D("bandstop", 1_000_000, low, high, 2);
        maskStop[1].Should().BeApproximately(0.5, 1e-6);
        FrequencyFilterCore.EvaluateFilter("bandstop", center, low, high, 2).Should().BeApproximately(0.0, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandstop", high, low, high, 2).Should().BeApproximately(0.5, 1e-6);

        var maskPass = FrequencyFilterCore.CreateFilterMask1D("bandpass", 1_000_000, low, high, 2);
        maskPass[1].Should().BeApproximately(0.5, 1e-6);
        FrequencyFilterCore.EvaluateFilter("bandpass", center, low, high, 2).Should().BeApproximately(1.0, 1e-9);
        FrequencyFilterCore.EvaluateFilter("bandpass", high, low, high, 2).Should().BeApproximately(0.5, 1e-6);
    }
}
