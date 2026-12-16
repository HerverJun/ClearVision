using System.Numerics;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FFT1DCoreTests
{
    [Fact]
    public void Metadata_VersionPortsAndGenerationDependencies_ShouldBeConsistent()
    {
        var operatorType = typeof(FFT1DOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(d => d.DependencyType)
            .ToArray();
        deps.Should().Contain(typeof(FFT1DCore));
        deps.Should().Contain(typeof(OperatorImageDepthHelper));

        FFT1DCore.DepthCv8U.Should().Be(MatType.CV_8U);
        FFT1DCore.DepthCv16U.Should().Be(MatType.CV_16U);
        FFT1DCore.DepthCv32F.Should().Be(MatType.CV_32F);
        FFT1DCore.DepthCv64F.Should().Be(MatType.CV_64F);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.FFT1D);
        metadata.Should().NotBeNull();
        metadata!.GenerationDependencies.Should().Contain($"type:{typeof(FFT1DCore).FullName}");
        metadata.GenerationDependencies.Should().Contain($"type:{typeof(OperatorImageDepthHelper).FullName}");
        metadata.InputPorts.Select(p => p.Name).Should().Equal("Input", "Axis");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Spectrum", "Magnitude", "Phase", "Image");
    }

    [Fact]
    public async Task EmptySignalArrays_ShouldFailClosedImmediatelyWithoutFallingThroughToImageBranch()
    {
        object[] emptySignals =
        [
            Array.Empty<double>(),
            Array.Empty<float>(),
            Array.Empty<int>()
        ];

        var sut = new FFT1DOperator(NullLogger<FFT1DOperator>.Instance);
        var op = new Operator("FFT1D", OperatorType.FFT1D, 0, 0);

        foreach (var emptySignal in emptySignals)
        {
            FFT1DCore.TryResolveSignal1D(emptySignal, out var isSignalInput, out var resolved, out var error)
                .Should().BeFalse();
            isSignalInput.Should().BeTrue();
            resolved.Should().BeEmpty();
            error.Should().Contain("empty");

            var execResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Input"] = emptySignal
            });
            execResult.IsSuccess.Should().BeFalse();
            execResult.ErrorMessage.Should().Contain("empty");
            execResult.ErrorMessage.Should().NotContain("Input must be a numeric 1D array or image");
        }
    }

    [Fact]
    public async Task NonFiniteSignalArrays_DoubleAndFloat_ShouldFailClosedWithoutCallingOpenCv()
    {
        object[] nonFiniteSignals =
        [
            new[] { 1.0, double.NaN, 2.0 },
            new[] { double.PositiveInfinity, 0.0 },
            new[] { 0.0, -1.0, double.NegativeInfinity },
            new[] { 1.0f, float.NaN },
            new[] { float.PositiveInfinity, 2.0f },
            new[] { 3.0f, float.NegativeInfinity }
        ];

        var sut = new FFT1DOperator(NullLogger<FFT1DOperator>.Instance);
        var op = new Operator("FFT1D", OperatorType.FFT1D, 0, 0);

        foreach (var badSignal in nonFiniteSignals)
        {
            FFT1DCore.TryResolveSignal1D(badSignal, out var isSignalInput, out _, out var error)
                .Should().BeFalse();
            isSignalInput.Should().BeTrue();
            error.Should().Contain("non-finite");

            var execResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Input"] = badSignal
            });
            execResult.IsSuccess.Should().BeFalse();
            execResult.ErrorMessage.Should().Contain("non-finite");
        }
    }

    [Fact]
    public async Task MissingUnsupportedOrCanceledInputs_ShouldFailClosedOrPropagateCancellation()
    {
        var sut = new FFT1DOperator(NullLogger<FFT1DOperator>.Instance);
        var op = new Operator("FFT1D", OperatorType.FFT1D, 0, 0);

        (await sut.ExecuteAsync(op, null)).IsSuccess.Should().BeFalse();
        (await sut.ExecuteAsync(op, new Dictionary<string, object>())).IsSuccess.Should().BeFalse();

        var unsupported = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = "unsupported-string-payload"
        });
        unsupported.IsSuccess.Should().BeFalse();
        unsupported.ErrorMessage.Should().Contain("numeric 1D array or image");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> act = () => sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = new[] { 1.0, 2.0 }
        }, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void ValidSignalExtraction_AndComplexUnpacking_ShouldSnapshotValuesAndGuardHypotOverflow()
    {
        var rawDoubles = new[] { 1.5, -2.25, 4.0 };
        FFT1DCore.TryResolveSignal1D(rawDoubles, out var isDoubleSig, out var doubleSnap, out var doubleErr)
            .Should().BeTrue(doubleErr);
        isDoubleSig.Should().BeTrue();
        rawDoubles[0] = double.NaN;
        doubleSnap[0].Should().Be(1.5, "TryResolveSignal1D must take an isolated snapshot");

        FFT1DCore.TryResolveSignal1D(new[] { -1.5f, 3.25f }, out var isFloatSig, out var floatConverted, out _)
            .Should().BeTrue();
        isFloatSig.Should().BeTrue();
        floatConverted.Should().Equal(-1.5, 3.25);

        FFT1DCore.TryResolveSignal1D(new[] { -10, 0, 25 }, out var isIntSig, out var intConverted, out _)
            .Should().BeTrue();
        isIntSig.Should().BeTrue();
        intConverted.Should().Equal(-10.0, 0.0, 25.0);

        FFT1DCore.TryResolveSignal1D(new byte[] { 1, 2, 3 }, out var isByteSig, out _, out _)
            .Should().BeFalse();
        isByteSig.Should().BeFalse("byte[] is reserved for encoded image payloads, not 1D signals");

        var interleaved = FFT1DCore.PackRealSignalToInterleavedComplex64(new[] { 3.0, -4.0 });
        interleaved.Should().Equal(3.0, 0.0, -4.0, 0.0);

        FFT1DCore.TryUnpackComplexSpectrum1D(new[] { 3.0, 4.0, 0.0, -2.0 }, 2, out var spec, out var mags, out var phases, out var unpackErr)
            .Should().BeTrue(unpackErr);
        spec[0].Should().Be(new Complex(3.0, 4.0));
        mags[0].Should().BeApproximately(5.0, 1e-12);
        mags[1].Should().BeApproximately(2.0, 1e-12);
        phases[1].Should().BeApproximately(-Math.PI / 2.0, 1e-12);

        // Non-finite complex component and Hypot overflow (1.5e308, 1.5e308 -> Magnitude = +Infinity) must fail closed
        FFT1DCore.TryUnpackComplexSpectrum1D(new[] { 1.0, double.NaN }, 1, out _, out _, out _, out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain("non-finite");

        FFT1DCore.TryUnpackComplexSpectrum1D(new[] { 1.5e308, 1.5e308 }, 1, out _, out _, out _, out var overflowErr)
            .Should().BeFalse();
        overflowErr.Should().Contain("overflowed");
    }

    [Fact]
    public void TryValidateImageMetadata_AndAreAllFinite_ShouldEnforceChannelsDepthsAndDimensions()
    {
        foreach (var channels in new[] { 1, 3, 4 })
        {
            foreach (var depth in new[] { FFT1DCore.DepthCv8U, FFT1DCore.DepthCv16U, FFT1DCore.DepthCv32F, FFT1DCore.DepthCv64F })
            {
                FFT1DCore.TryValidateImageMetadata(16, 12, channels, depth, out var err).Should().BeTrue(err);
            }
        }

        FFT1DCore.TryValidateImageMetadata(0, 12, 1, FFT1DCore.DepthCv8U, out var emptyErr).Should().BeFalse();
        emptyErr.Should().Contain("empty");
        FFT1DCore.TryValidateImageMetadata(12, 0, 1, FFT1DCore.DepthCv8U, out _).Should().BeFalse();

        FFT1DCore.TryValidateImageMetadata(12, 12, 2, FFT1DCore.DepthCv32F, out var ch2Err).Should().BeFalse();
        ch2Err.Should().Contain("channel");

        // Signed depths CV_8S=1, CV_16S=3, CV_32S=4 and CV_16F=7 must fail closed
        foreach (var unsupportedDepth in new[] { 1, 3, 4, 7 })
        {
            FFT1DCore.TryValidateImageMetadata(12, 12, 1, unsupportedDepth, out var depthErr).Should().BeFalse();
            depthErr.Should().Contain("depth");
        }

        FFT1DCore.TryValidateImageMetadata(50_000, 50_000, 4, FFT1DCore.DepthCv32F, out var hugeErr).Should().BeFalse();
        hugeErr.Should().Contain("exceed");

        FFT1DCore.AreAllFinite(ReadOnlySpan<float>.Empty).Should().BeTrue();
        FFT1DCore.AreAllFinite(new float[] { 0f, -1.5f, 100f }).Should().BeTrue();
        FFT1DCore.AreAllFinite(new float[] { 0f, float.NaN }).Should().BeFalse();
        FFT1DCore.AreAllFinite(new float[] { float.PositiveInfinity }).Should().BeFalse();
        FFT1DCore.AreAllFinite(new float[] { float.NegativeInfinity }).Should().BeFalse();

        FFT1DCore.AreAllFinite(new double[] { 0.0, -2.5, 42.0 }).Should().BeTrue();
        FFT1DCore.AreAllFinite(new double[] { 1.0, double.NaN }).Should().BeFalse();
        FFT1DCore.AreAllFinite(new double[] { double.NegativeInfinity }).Should().BeFalse();
    }

    [Theory]
    [InlineData(5, 7)]
    [InlineData(3, 5)]
    [InlineData(7, 3)]
    [InlineData(4, 4)]
    [InlineData(6, 8)]
    [InlineData(1, 1)]
    public void ShiftQuadrantsBuffer_OddAndEvenDimensions_ShouldPlaceDcAtExactGeometricCenterAndMatchFrequencyFilterCore(
        int width,
        int height)
    {
        static double StandardFftFreq(int srcIndex, int n) =>
            srcIndex < (n + 1) / 2 ? (double)srcIndex / n : (double)(srcIndex - n) / n;

        var shiftedFreqX = Enumerable.Range(0, width)
            .Select(dstX => StandardFftFreq(FFT1DCore.ComputeFftShiftSourceIndex(dstX, width), width))
            .ToArray();
        var shiftedFreqY = Enumerable.Range(0, height)
            .Select(dstY => StandardFftFreq(FFT1DCore.ComputeFftShiftSourceIndex(dstY, height), height))
            .ToArray();

        shiftedFreqX[width / 2].Should().Be(0.0, "DC X bin (srcX=0) must land strictly at geometric center width / 2");
        shiftedFreqY[height / 2].Should().Be(0.0, "DC Y bin (srcY=0) must land strictly at geometric center height / 2");

        for (var i = 1; i < width; i++)
        {
            shiftedFreqX[i].Should().BeGreaterThan(shiftedFreqX[i - 1]);
        }

        for (var i = 1; i < height; i++)
        {
            shiftedFreqY[i].Should().BeGreaterThan(shiftedFreqY[i - 1]);
        }

        var unshifted = new float[width * height];
        for (var idx = 0; idx < unshifted.Length; idx++)
        {
            unshifted[idx] = idx == 0 ? 999.0f : idx + 1.0f;
        }

        var shifted = FFT1DCore.ShiftQuadrantsBuffer(unshifted, width, height);
        var filterCoreShifted = FrequencyFilterCore.ShiftQuadrantsBuffer(unshifted, width, height);
        shifted.Should().Equal(filterCoreShifted);

        var centerIndex = (height / 2) * width + (width / 2);
        shifted[centerIndex].Should().Be(999.0f, "DC component from (0,0) must land at (width/2, height/2)");
    }

    [Fact]
    public void NormalizeLogMagnitudeToByteBuffer_ShouldDistinguishZeroSpectrumFromFlatPositiveSpectrumAndStretchDynamicRange()
    {
        // 1. All-zero dead spectrum -> all 0 bytes (no 0/0 NaN)
        var zeroBytes = FFT1DCore.CreateShiftedLogMagnitudeByteBuffer(new float[15], 5, 3);
        zeroBytes.Should().OnlyContain(b => b == 0);

        var tinyNoiseBytes = FFT1DCore.NormalizeLogMagnitudeToByteBuffer(new float[] { 0f, 1e-15f, 5e-13f });
        tinyNoiseBytes.Should().OnlyContain(b => b == 0);

        // 2. Non-zero flat constant spectrum (spatial unit impulse or 1x1 positive pixel) -> uniform 255 (never collapses to 0!)
        var impulseMagnitudes = Enumerable.Repeat(100.0f, 35).ToArray();
        var impulseBytes = FFT1DCore.CreateShiftedLogMagnitudeByteBuffer(impulseMagnitudes, 5, 7);
        impulseBytes.Should().OnlyContain(b => b == FFT1DCore.ConstantNonZeroSpectrumByte);

        var singlePixelBytes = FFT1DCore.CreateShiftedLogMagnitudeByteBuffer(new float[] { 12.5f }, 1, 1);
        singlePixelBytes.Should().Equal(FFT1DCore.ConstantNonZeroSpectrumByte);

        var nearFlatLog = new[] { 3.0f, 3.0f + 1e-7f, 3.0f - 1e-7f };
        FFT1DCore.NormalizeLogMagnitudeToByteBuffer(nearFlatLog)
            .Should().OnlyContain(b => b == FFT1DCore.ConstantNonZeroSpectrumByte);

        // 3. Normal dynamic range -> linear [0, 255] stretch with DC peak centered at (Cols/2, Rows/2)
        const int width = 5;
        const int height = 7;
        var dcOnlyLinear = new float[width * height];
        dcOnlyLinear[0] = 250.0f;

        var dcShiftedBytes = FFT1DCore.CreateShiftedLogMagnitudeByteBuffer(dcOnlyLinear, width, height);
        var centerIdx = (height / 2) * width + (width / 2);
        dcShiftedBytes[centerIdx].Should().Be(255);
        for (var i = 0; i < dcShiftedBytes.Length; i++)
        {
            if (i != centerIdx)
            {
                dcShiftedBytes[i].Should().Be(0);
            }
        }

        var rampBytes = FFT1DCore.NormalizeLogMagnitudeToByteBuffer(new float[] { 1.0f, 2.0f, 3.0f });
        rampBytes.Should().Equal(0, 128, 255);
    }

    [Fact]
    public void BuildSignalSpectrumPlotPlan_SingleSampleAndZeroSignal_ShouldProduceNonEmptySegmentsWithinBounds()
    {
        // N = 1 non-zero sample: previously drew 0 segments because i < Count - 1 never executed
        var singleNonZeroPlan = FFT1DCore.BuildSignalSpectrumPlotPlan(new[] { 42.0 }, new[] { Math.PI / 2.0 });
        singleNonZeroPlan.Width.Should().Be(FFT1DCore.MinSignalVisualizationWidth);
        singleNonZeroPlan.Height.Should().Be(FFT1DCore.SignalVisualizationHeight);
        singleNonZeroPlan.MagnitudeSegments.Should().ContainSingle();
        singleNonZeroPlan.PhaseSegments.Should().ContainSingle();
        singleNonZeroPlan.SingleMagnitudePoint.Should().NotBeNull();
        singleNonZeroPlan.SinglePhasePoint.Should().NotBeNull();
        singleNonZeroPlan.MagnitudeSegments[0].Y1.Should().Be(30);
        singleNonZeroPlan.PhaseSegments[0].Y1.Should().Be(230);

        // N = 1 zero sample: finite baseline without 0/0 division
        var singleZeroPlan = FFT1DCore.BuildSignalSpectrumPlotPlan(new[] { 0.0 }, new[] { 0.0 });
        singleZeroPlan.MagnitudeSegments.Should().ContainSingle();
        singleZeroPlan.MagnitudeSegments[0].Y1.Should().Be(130);
        singleZeroPlan.PhaseSegments[0].Y1.Should().Be(250);

        // N = 8 all-zero signal: 7 finite horizontal baseline segments
        var multiZeroPlan = FFT1DCore.BuildSignalSpectrumPlotPlan(new double[8], new double[8]);
        multiZeroPlan.MagnitudeSegments.Should().HaveCount(7);
        multiZeroPlan.MagnitudeSegments.Should().OnlyContain(s => s.Y1 == 130 && s.Y2 == 130);
        multiZeroPlan.SingleMagnitudePoint.Should().BeNull();
    }
}
