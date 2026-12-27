using System.Globalization;
using System.Numerics;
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
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class InverseFFT1DCoreTests
{
    [Fact]
    public void Metadata_VersionPortsAndGenerationDependencies_ShouldBeConsistent()
    {
        var operatorType = typeof(InverseFFT1DOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("信号/图像逆傅里叶变换（IFFT）");
        meta.CategoryId.Should().Be(OperatorCategoryId.ImagePreprocessing);
        meta.IconName.Should().Be("ifft-1d");
        meta.Version.Should().Be("1.1.0");

        var deps = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(d => d.DependencyType)
            .ToArray();
        deps.Should().Contain(typeof(InverseFFT1DCore));

        InverseFFT1DCore.DepthCv32F.Should().Be(MatType.CV_32F);
        InverseFFT1DCore.DepthCv64F.Should().Be(MatType.CV_64F);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.InverseFFT1D);
        metadata.Should().NotBeNull();
        metadata!.GenerationDependencies.Should().Contain($"type:{typeof(InverseFFT1DCore).FullName}");
        metadata.InputPorts.Select(p => (p.Name, p.DataType, p.IsRequired)).Should().Equal(
            ("Spectrum", PortDataType.Any, true),
            ("OutputSize", PortDataType.Integer, false));
        metadata.OutputPorts.Select(p => (p.Name, p.DataType)).Should().Equal(
            ("Signal", PortDataType.Any),
            ("Real", PortDataType.Any),
            ("Imaginary", PortDataType.Any),
            ("Image", PortDataType.Image));

        var sut = new InverseFFT1DOperator(NullLogger<InverseFFT1DOperator>.Instance);
        var op = new Operator("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0);
        sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task EmptyAndNonFinite1DSpectra_ShouldFailClosedImmediatelyWithoutCallingOpenCv()
    {
        object[] emptySpectra =
        [
            Array.Empty<Complex>(),
            new List<Complex>()
        ];

        var sut = new InverseFFT1DOperator(NullLogger<InverseFFT1DOperator>.Instance);
        var op = new Operator("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0);

        foreach (var emptySpectrum in emptySpectra)
        {
            InverseFFT1DCore.TryResolveSpectrum1D(
                    emptySpectrum,
                    requestedOutputSize: null,
                    out var isSpectrum1D,
                    out var resolved,
                    out var error)
                .Should().BeFalse();
            isSpectrum1D.Should().BeTrue();
            resolved.Should().BeEmpty();
            error.Should().Contain("empty");

            var execResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Spectrum"] = emptySpectrum
            });
            execResult.IsSuccess.Should().BeFalse();
            execResult.ErrorMessage.Should().Contain("empty");
            execResult.ErrorMessage.Should().NotContain("2-channel complex image");
        }

        object[] nonFiniteSpectra =
        [
            new[] { Complex.One, new Complex(double.NaN, 0.0) },
            new[] { new Complex(0.0, double.NaN), Complex.Zero },
            new[] { new Complex(double.PositiveInfinity, 1.0) },
            new[] { new Complex(1.0, double.NegativeInfinity) },
            new List<Complex> { Complex.One, new Complex(double.NaN, -1.0) }
        ];

        foreach (var badSpectrum in nonFiniteSpectra)
        {
            InverseFFT1DCore.TryResolveSpectrum1D(
                    badSpectrum,
                    requestedOutputSize: null,
                    out var isSpectrum1D,
                    out _,
                    out var error)
                .Should().BeFalse();
            isSpectrum1D.Should().BeTrue();
            error.Should().Contain("non-finite");

            var execResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Spectrum"] = badSpectrum
            });
            execResult.IsSuccess.Should().BeFalse();
            execResult.ErrorMessage.Should().Contain("non-finite");
        }

        // Non-finite element beyond requested OutputSize truncation window must also fail closed
        var poisonedTail = new[]
        {
            new Complex(4.0, 0.0),
            new Complex(1.0, -1.0),
            new Complex(double.NaN, 0.0)
        };
        InverseFFT1DCore.TryResolveSpectrum1D(poisonedTail, requestedOutputSize: 2, out var tailIs1D, out _, out var tailError)
            .Should().BeFalse();
        tailIs1D.Should().BeTrue();
        tailError.Should().Contain("index 2");
    }

    [Fact]
    public async Task TryResolveOutputSize_UnderDeDeAndTrTrCultures_ShouldEnforcePositiveIntegralValuesAndRejectInvalidTypes()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var sut = new InverseFFT1DOperator(NullLogger<InverseFFT1DOperator>.Instance);
        var op = new Operator("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0);
        var validSpectrum = new[] { Complex.One, Complex.Zero, Complex.One, Complex.Zero };

        try
        {
            foreach (var cultureName in new[] { "de-DE", "tr-TR" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);

                // 1. Omitted or null -> null (preserve full spectrum length)
                InverseFFT1DCore.TryResolveOutputSize(null, out var omittedNullDict, out _).Should().BeTrue();
                omittedNullDict.Should().BeNull();

                InverseFFT1DCore.TryResolveOutputSize(new Dictionary<string, object>(), out var omittedKey, out _).Should().BeTrue();
                omittedKey.Should().BeNull();

                using var nullJsonDoc = JsonDocument.Parse("""{"size": null, "intNum": 16, "intFloat": 24.0, "intStr": " 32 ", "badComma": "16,5", "badFloat": 16.5, "boolVal": true, "zeroVal": 0}""");
                InverseFFT1DCore.TryParseStrictPositiveOutputSize(nullJsonDoc.RootElement.GetProperty("size"), out var jsonNullSize, out _)
                    .Should().BeTrue();
                jsonNullSize.Should().BeNull();

                // 2. Valid integral representations
                (object Raw, int Expected)[] validCases =
                [
                    (8, 8),
                    (12L, 12),
                    ((short)6, 6),
                    ((ushort)10, 10),
                    ((byte)4, 4),
                    ((sbyte)5, 5),
                    (14u, 14),
                    (18ul, 18),
                    (32.0, 32),
                    (16.0f, 16),
                    (20m, 20),
                    (" 48 ", 48),
                    ("+64", 64),
                    (nullJsonDoc.RootElement.GetProperty("intNum").Clone(), 16),
                    (nullJsonDoc.RootElement.GetProperty("intFloat").Clone(), 24),
                    (nullJsonDoc.RootElement.GetProperty("intStr").Clone(), 32)
                ];

                foreach (var (raw, expected) in validCases)
                {
                    InverseFFT1DCore.TryParseStrictPositiveOutputSize(raw, out var parsed, out var err)
                        .Should().BeTrue($"value '{raw}' under {cultureName} should succeed: {err}");
                    parsed.Should().Be(expected);
                }

                // 3. Invalid OutputSize: <= 0, bool, fractional, culture-comma, NaN/Infinity, overflow, garbage strings
                object[] invalidCases =
                [
                    0,
                    -1,
                    -64L,
                    0.0,
                    -4.0f,
                    0m,
                    "0",
                    "-8",
                    true,
                    false,
                    16.5,
                    16.25f,
                    16.5m,
                    "16.5",
                    "16,5",
                    "1,024",
                    double.NaN,
                    double.PositiveInfinity,
                    double.NegativeInfinity,
                    float.NaN,
                    float.PositiveInfinity,
                    "NaN",
                    "Infinity",
                    "-Infinity",
                    "∞",
                    "",
                    "   ",
                    "abc",
                    (long)int.MaxValue + 1L,
                    ulong.MaxValue,
                    1e20,
                    "2147483648",
                    nullJsonDoc.RootElement.GetProperty("badComma").Clone(),
                    nullJsonDoc.RootElement.GetProperty("badFloat").Clone(),
                    nullJsonDoc.RootElement.GetProperty("boolVal").Clone(),
                    nullJsonDoc.RootElement.GetProperty("zeroVal").Clone()
                ];

                foreach (var invalid in invalidCases)
                {
                    InverseFFT1DCore.TryParseStrictPositiveOutputSize(invalid, out var rejectedValue, out var err)
                        .Should().BeFalse($"invalid OutputSize '{invalid}' ({invalid.GetType().Name}) under {cultureName} must fail closed");
                    rejectedValue.Should().BeNull();
                    err.Should().Contain("OutputSize");

                    var execResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
                    {
                        ["Spectrum"] = validSpectrum,
                        ["OutputSize"] = invalid
                    });
                    execResult.IsSuccess.Should().BeFalse();
                    execResult.ErrorMessage.Should().Contain("OutputSize");
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void TryResolveSpectrum1D_ShouldTruncateWhenOutputSizeSmallerClampWhenLargerAndSnapshotInput()
    {
        var source = new[]
        {
            new Complex(10.0, 0.0),
            new Complex(2.0, -1.0),
            new Complex(-3.0, 0.5),
            new Complex(2.0, 1.0)
        };

        // OutputSize < Length -> truncates to OutputSize and isolates snapshot
        InverseFFT1DCore.TryResolveSpectrum1D(source, requestedOutputSize: 2, out var is1D, out var truncated, out var err)
            .Should().BeTrue(err);
        is1D.Should().BeTrue();
        truncated.Should().Equal(new Complex(10.0, 0.0), new Complex(2.0, -1.0));

        var savedFirst = source[0];
        source[0] = new Complex(double.NaN, double.NaN);
        truncated[0].Should().Be(savedFirst, "TryResolveSpectrum1D must take an isolated snapshot");
        source[0] = savedFirst;

        // OutputSize > Length -> clamps to Length (no zero-padding, preserves existing contract)
        InverseFFT1DCore.TryResolveSpectrum1D(source, requestedOutputSize: 128, out _, out var clamped, out var clampErr)
            .Should().BeTrue(clampErr);
        clamped.Should().Equal(source);

        // IEnumerable<Complex> (List<Complex>) support
        var listSource = new List<Complex>(source);
        InverseFFT1DCore.TryResolveSpectrum1D(listSource, requestedOutputSize: 3, out var listIs1D, out var listTruncated, out _)
            .Should().BeTrue();
        listIs1D.Should().BeTrue();
        listTruncated.Should().HaveCount(3);
    }

    [Fact]
    public async Task MissingUnsupportedOrCanceledInputs_ShouldFailClosedOrPropagateCancellation()
    {
        var sut = new InverseFFT1DOperator(NullLogger<InverseFFT1DOperator>.Instance);
        var op = new Operator("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0);

        (await sut.ExecuteAsync(op, null)).IsSuccess.Should().BeFalse();
        (await sut.ExecuteAsync(op, new Dictionary<string, object>())).IsSuccess.Should().BeFalse();

        var unsupported = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = "unsupported-string-payload"
        });
        unsupported.IsSuccess.Should().BeFalse();
        unsupported.ErrorMessage.Should().Contain("2-channel complex image");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> act = () => sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { Complex.One, Complex.Zero }
        }, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void TryValidateSpectrumImageMetadata_AndAreAllFinite_ShouldAcceptOnly2Channel32FAnd64F()
    {
        InverseFFT1DCore.TryValidateSpectrumImageMetadata(32, 24, 2, InverseFFT1DCore.DepthCv32F, out var err32)
            .Should().BeTrue(err32);
        InverseFFT1DCore.TryValidateSpectrumImageMetadata(32, 24, 2, InverseFFT1DCore.DepthCv64F, out var err64)
            .Should().BeTrue(err64);

        // Empty dimensions
        InverseFFT1DCore.TryValidateSpectrumImageMetadata(0, 24, 2, InverseFFT1DCore.DepthCv32F, out var emptyErr)
            .Should().BeFalse();
        emptyErr.Should().Contain("empty");
        InverseFFT1DCore.TryValidateSpectrumImageMetadata(24, 0, 2, InverseFFT1DCore.DepthCv32F, out _)
            .Should().BeFalse();

        // Wrong channel counts (e.g. CV_32FC1 Magnitude or CV_8UC3 / CV_8UC4 preview image)
        foreach (var badChannels in new[] { 1, 3, 4 })
        {
            InverseFFT1DCore.TryValidateSpectrumImageMetadata(16, 16, badChannels, InverseFFT1DCore.DepthCv32F, out var chErr)
                .Should().BeFalse();
            chErr.Should().Contain("2-channel complex spectrum");
        }

        // Non-floating bit depths (CV_8U=0, CV_8S=1, CV_16U=2, CV_16S=3, CV_32S=4, CV_16F=7) must be rejected
        foreach (var badDepth in new[] { 0, 1, 2, 3, 4, 7 })
        {
            InverseFFT1DCore.TryValidateSpectrumImageMetadata(16, 16, 2, badDepth, out var depthErr)
                .Should().BeFalse();
            depthErr.Should().Contain("depth");
        }

        // Dimensions overflowing int.MaxValue interleaved buffer
        InverseFFT1DCore.TryValidateSpectrumImageMetadata(40_000, 40_000, 2, InverseFFT1DCore.DepthCv32F, out var hugeErr)
            .Should().BeFalse();
        hugeErr.Should().Contain("exceed");

        InverseFFT1DCore.AreAllFinite(new float[] { -1.5f, 0f, 42.25f }).Should().BeTrue();
        InverseFFT1DCore.AreAllFinite(new float[] { 1f, float.NaN }).Should().BeFalse();
        InverseFFT1DCore.AreAllFinite(new float[] { float.PositiveInfinity }).Should().BeFalse();
        InverseFFT1DCore.AreAllFinite(new double[] { -1e100, 0.0, 1e100 }).Should().BeTrue();
        InverseFFT1DCore.AreAllFinite(new double[] { double.NegativeInfinity }).Should().BeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(17)]
    [InlineData(64)]
    [InlineData(65)]
    public void PureManaged1DDftIdftRoundTrip_AndInterleavedCodec_ShouldMatchMathematicalGoldenTruth(int n)
    {
        var originalSignal = Enumerable.Range(0, n)
            .Select(i => 1.25 + (0.8 * Math.Cos((2.0 * Math.PI * 3.0 * i) / n)) - (0.35 * Math.Sin((2.0 * Math.PI * 5.0 * i) / n)))
            .ToArray();

        FFT1DCore.TryResolveSignal1D(originalSignal, out _, out var validatedSignal, out var sigErr)
            .Should().BeTrue(sigErr);

        var spectrum = InverseFFT1DCore.ComputeReferenceDft1D(validatedSignal);
        spectrum.Should().HaveCount(n);

        var packed64 = InverseFFT1DCore.PackComplexSpectrumToInterleaved64(spectrum);
        packed64.Should().HaveCount(n * 2);

        var interleavedIdft = InverseFFT1DCore.ComputeReferenceIdftInterleaved64(spectrum);
        InverseFFT1DCore.TryUnpackReconstructedSignal1D(
                interleavedIdft,
                n,
                out var reconstructedSignal,
                out var reconstructedReal,
                out var reconstructedImaginary,
                out var unpackErr)
            .Should().BeTrue(unpackErr);

        ReferenceEquals(reconstructedSignal, reconstructedReal)
            .Should().BeFalse("Signal and Real output arrays must be isolated instances to prevent aliasing mutation");

        for (var i = 0; i < n; i++)
        {
            reconstructedSignal[i].Should().BeApproximately(originalSignal[i], 1e-11);
            reconstructedReal[i].Should().Be(reconstructedSignal[i]);
            Math.Abs(reconstructedImaginary[i]).Should().BeLessThan(1e-11);
        }
    }

    [Fact]
    public void InterleavedCodec_ShouldGuardFloat32NarrowingOverflowAndPreserveFloat64LargeAmplitudes()
    {
        var largeDoubleSpectrum = new[]
        {
            new Complex(1e50, -2e50),
            new Complex(-1e50, 2e50)
        };

        // 32-bit float packing explicitly fails closed when double exceeds float.MaxValue (~3.4e38)
        InverseFFT1DCore.TryPackComplexSpectrumToInterleaved32(largeDoubleSpectrum, out _, out var f32Err)
            .Should().BeFalse();
        f32Err.Should().Contain("overflows");

        // 64-bit double packing and unpacking preserves 1e50 without overflow
        var packed64 = InverseFFT1DCore.PackComplexSpectrumToInterleaved64(largeDoubleSpectrum);
        packed64.Should().Equal(1e50, -2e50, -1e50, 2e50);

        var idft64 = InverseFFT1DCore.ComputeReferenceIdftInterleaved64(largeDoubleSpectrum);
        InverseFFT1DCore.TryUnpackReconstructedSignal1D(idft64, 2, out var sig, out _, out var imag, out var unpackErr)
            .Should().BeTrue(unpackErr);
        sig[0].Should().BeApproximately(0.0, 1e36);
        sig[1].Should().BeApproximately(1e50, 1e36);
        imag[1].Should().BeApproximately(-2e50, 1e36);

        // Unpacking rejects non-finite output elements
        InverseFFT1DCore.TryUnpackReconstructedSignal1D(new[] { 1.0, double.NaN }, 1, out _, out _, out _, out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain("non-finite");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    [InlineData(5, 7)]
    [InlineData(7, 5)]
    [InlineData(6, 8)]
    public void InverseShiftQuadrants_OddAndEvenDimensions_ShouldInvertFftShiftExactly(int width, int height)
    {
        var unshiftedComplex = new float[width * height * 2];
        var unshiftedReal = new float[width * height];
        var unshiftedImag = new float[width * height];

        for (var i = 0; i < width * height; i++)
        {
            var re = i == 0 ? 1000.0f : (i * 2.0f) + 1.0f;
            var im = i == 0 ? -500.0f : -(i + 0.5f);
            unshiftedReal[i] = re;
            unshiftedImag[i] = im;
            unshiftedComplex[i * 2] = re;
            unshiftedComplex[i * 2 + 1] = im;
        }

        var shiftedReal = FFT1DCore.ShiftQuadrantsBuffer(unshiftedReal, width, height);
        var shiftedImag = FFT1DCore.ShiftQuadrantsBuffer(unshiftedImag, width, height);
        var shiftedInterleaved = new float[width * height * 2];
        for (var i = 0; i < width * height; i++)
        {
            shiftedInterleaved[i * 2] = shiftedReal[i];
            shiftedInterleaved[i * 2 + 1] = shiftedImag[i];
        }

        var recovered = InverseFFT1DCore.InverseShiftQuadrantsInterleavedComplexBuffer(shiftedInterleaved, width, height);
        recovered.Should().Equal(unshiftedComplex);
    }

    [Fact]
    public void BuildSignalWaveformPlotPlan_SingleSampleConstantDcExtremeDynamicRangeAndHugeLength_ShouldStaySafeWithin16384()
    {
        // 1. N = 1 single-sample signals (zero, positive, negative): no 0/0 or (N-1)==0 division, draws baseline + point
        var singleZero = InverseFFT1DCore.BuildSignalWaveformPlotPlan(new[] { 0.0 });
        singleZero.Width.Should().Be(InverseFFT1DCore.MinSignalVisualizationWidth);
        singleZero.Height.Should().Be(InverseFFT1DCore.SignalVisualizationHeight);
        singleZero.Segments.Should().ContainSingle().Which.Should().Be(new WaveformSegment2D(0, 150, 511, 150));
        singleZero.SingleSamplePoint.Should().Be(new WaveformPoint2D(256, 150));

        var singlePos = InverseFFT1DCore.BuildSignalWaveformPlotPlan(new[] { 42.0 });
        singlePos.Segments.Should().ContainSingle().Which.Should().Be(new WaveformSegment2D(0, 100, 511, 100));
        singlePos.SingleSamplePoint.Should().Be(new WaveformPoint2D(256, 100));

        var singleNeg = InverseFFT1DCore.BuildSignalWaveformPlotPlan(new[] { -15.0 });
        singleNeg.Segments.Should().ContainSingle().Which.Should().Be(new WaveformSegment2D(0, 200, 511, 200));
        singleNeg.SingleSamplePoint.Should().Be(new WaveformPoint2D(256, 200));

        // 2. Constant DC signal with DFT floating-point rounding jitter (~1e-14): must NOT amplify jitter into full-scale sawtooth
        var jitteredDc = Enumerable.Range(0, 65)
            .Select(i => 10.0 + ((i % 2 == 0 ? 1.0 : -1.0) * 1e-14))
            .ToArray();
        var dcPlan = InverseFFT1DCore.BuildSignalWaveformPlotPlan(jitteredDc);
        dcPlan.Segments.Should().HaveCount(64);
        dcPlan.Segments.Should().OnlyContain(s => s.Y1 == 100 && s.Y2 == 100);

        // 3. Extreme IEEE-754 dynamic range (-1e308 to +1e308): max - min would overflow double.MaxValue without half-range scaling
        var extremePlan = InverseFFT1DCore.BuildSignalWaveformPlotPlan(new[] { -1e308, 0.0, 1e308 });
        extremePlan.Segments.Should().HaveCount(2);
        extremePlan.Segments[0].Y1.Should().Be(200);
        extremePlan.Segments[0].Y2.Should().Be(150);
        extremePlan.Segments[1].Y2.Should().Be(100);

        // 4. Huge N = 50,000 (> 16384 OpenCV XY_SHIFT=16 limit) with narrow spike: decimated to Width=4096 and preserves peak
        var hugeSignal = new double[50_000];
        Array.Fill(hugeSignal, -1.0);
        hugeSignal[25_003] = 10.0;

        var hugePlan = InverseFFT1DCore.BuildSignalWaveformPlotPlan(hugeSignal);
        hugePlan.Width.Should().Be(InverseFFT1DCore.MaxSignalVisualizationWidth);
        hugePlan.Segments.Length.Should().BeLessOrEqualTo(InverseFFT1DCore.MaxSignalVisualizationWidth * 2);
        AssertSegmentWithinSafeBounds(hugePlan.CenterAxisSegment, hugePlan.Width, hugePlan.Height);
        foreach (var seg in hugePlan.Segments)
        {
            AssertSegmentWithinSafeBounds(seg, hugePlan.Width, hugePlan.Height);
        }

        hugePlan.Segments.Should().Contain(
            s => s.Y1 == 100 || s.Y2 == 100,
            "min-max envelope decimation must preserve sharp narrow peaks in high-density signals");
    }

    [Fact]
    public void TryNormalizeRealImageToByteBuffer_ZeroConstantPositiveDcJitterAndNormalImages_ShouldPreventCollapse()
    {
        // 1. All-zero 2D signal -> all 0 bytes
        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(new float[35], 5, 7, out var zeroBytes, out var zeroErr)
            .Should().BeTrue(zeroErr);
        zeroBytes.Should().OnlyContain(b => b == 0);

        // 2. Constant positive DC = 128.0f with single-precision DFT rounding jitter -> uniform 128 (never collapses to 0 or speckle!)
        var jittered128 = Enumerable.Range(0, 35)
            .Select(i => 128.0f + ((i % 3 - 1) * 2e-5f))
            .ToArray();
        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(jittered128, 5, 7, out var gray128Bytes, out var grayErr)
            .Should().BeTrue(grayErr);
        gray128Bytes.Should().OnlyContain(b => b == 128);

        // 3. Unit-normalized constant float DC = 0.5f -> uniform 128; 1.0f -> 255; 255.0f -> 255; negative constant -> 0
        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(Enumerable.Repeat(0.5f, 12).ToArray(), 4, 3, out var halfBytes, out _)
            .Should().BeTrue();
        halfBytes.Should().OnlyContain(b => b == 128);

        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(new[] { 1.0f }, 1, 1, out var unitOneBytes, out _)
            .Should().BeTrue();
        unitOneBytes.Should().Equal(255);

        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(Enumerable.Repeat(-5.0f, 6).ToArray(), 3, 2, out var negBytes, out _)
            .Should().BeTrue();
        negBytes.Should().OnlyContain(b => b == 0);

        // 4. Normal dynamic range -> linear [0, 255] MinMax stretch
        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(new[] { 10.0f, 20.0f, 30.0f }, 3, 1, out var rampBytes, out _)
            .Should().BeTrue();
        rampBytes.Should().Equal(0, 128, 255);

        // 5. Non-finite pixel fails closed
        InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(new[] { 1.0f, float.NaN, 2.0f, 3.0f }, 2, 2, out _, out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain("non-finite");
    }

    [Fact]
    public void TryResolveOutputSize_AndPortCaseConflict_ShouldSupportParameterFallbackAndRejectConflicts()
    {
        var op = new Operator("ifft", OperatorType.InverseFFT1D, 0, 0);
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "OutputSize", "OutputSize", string.Empty, "int", 64));

        InverseFFT1DCore.TryResolveOutputSize(op, null, out var fromParam, out var paramErr).Should().BeTrue(paramErr);
        fromParam.Should().Be(64);

        var dupInputs = new Dictionary<string, object> { ["Spectrum"] = Array.Empty<Complex>(), ["spectrum"] = Array.Empty<Complex>() };
        InverseFFT1DCore.TryGetInputEntryCaseInsensitive(dupInputs, "Spectrum", out _, out _, out var dupErr).Should().BeFalse();
        dupErr.Should().Contain("Ambiguous");
    }

    private static void AssertSegmentWithinSafeBounds(WaveformSegment2D segment, int width, int height)
    {
        segment.X1.Should().BeInRange(0, width - 1);
        segment.X2.Should().BeInRange(0, width - 1);
        segment.Y1.Should().BeInRange(0, height - 1);
        segment.Y2.Should().BeInRange(0, height - 1);
        Math.Abs(segment.X1).Should().BeLessOrEqualTo(InverseFFT1DCore.OpenCvSafeCoordLimit);
        Math.Abs(segment.X2).Should().BeLessOrEqualTo(InverseFFT1DCore.OpenCvSafeCoordLimit);
        Math.Abs(segment.Y1).Should().BeLessOrEqualTo(InverseFFT1DCore.OpenCvSafeCoordLimit);
        Math.Abs(segment.Y2).Should().BeLessOrEqualTo(InverseFFT1DCore.OpenCvSafeCoordLimit);
    }
}
