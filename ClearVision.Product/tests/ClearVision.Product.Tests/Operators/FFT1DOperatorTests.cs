using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FFT1DOperatorTests
{
    private readonly FFT1DOperator _sut = new(NullLogger<FFT1DOperator>.Instance);

    [Fact]
    public async Task ExecuteAsync_1DSignalsAcrossDoubleFloatIntSingleSampleAndOddLengthRoundTrip_ShouldProduceAccurateSpectra()
    {
        var op = CreateOperator();
        var inverse = new InverseFFT1DOperator(NullLogger<InverseFFT1DOperator>.Instance);

        // 1. double[] 8-point signal: DC + Nyquist
        var doubleSignal = Enumerable.Range(0, 8)
            .Select(i => 2.0 + (i % 2 == 0 ? 1.0 : -1.0))
            .ToArray();
        var doubleResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = doubleSignal
        });

        doubleResult.IsSuccess.Should().BeTrue(doubleResult.ErrorMessage);
        doubleResult.OutputData!["TransformKind"].Should().Be("1DSignal");
        var spectrum = doubleResult.OutputData["Spectrum"].Should().BeOfType<Complex[]>().Subject;
        var magnitudes = doubleResult.OutputData["Magnitude"].Should().BeOfType<double[]>().Subject;
        var phases = doubleResult.OutputData["Phase"].Should().BeOfType<double[]>().Subject;
        using (var vis = doubleResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            vis.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
            vis.MatReadOnly.Empty().Should().BeFalse();
        }

        spectrum.Should().HaveCount(8);
        magnitudes[0].Should().BeApproximately(16.0, 1e-9);
        magnitudes[4].Should().BeApproximately(8.0, 1e-9);
        phases.Should().HaveCount(8);

        // 2. float[] and int[] inputs
        var floatResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = new[] { 1.0f, 0.0f, -1.0f, 0.0f }
        });
        floatResult.IsSuccess.Should().BeTrue(floatResult.ErrorMessage);
        using (floatResult.OutputData!["Image"] as IDisposable)
        {
            var floatMags = floatResult.OutputData["Magnitude"].Should().BeOfType<double[]>().Subject;
            floatMags[1].Should().BeApproximately(2.0, 1e-6);
            floatMags[3].Should().BeApproximately(2.0, 1e-6);
        }

        var intResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = new[] { 3, 3, 3, 3 }
        });
        intResult.IsSuccess.Should().BeTrue(intResult.ErrorMessage);
        using (intResult.OutputData!["Image"] as IDisposable)
        {
            var intMags = intResult.OutputData["Magnitude"].Should().BeOfType<double[]>().Subject;
            intMags[0].Should().BeApproximately(12.0, 1e-9);
            intMags[1].Should().BeApproximately(0.0, 1e-9);
        }

        // 3. Single-sample N = 1 signal: preview curve region must contain drawn horizontal line / marker
        var singleResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = new[] { -5.0 }
        });
        singleResult.IsSuccess.Should().BeTrue(singleResult.ErrorMessage);
        using (var singleVis = singleResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            var singleSpec = singleResult.OutputData["Spectrum"].Should().BeOfType<Complex[]>().Subject;
            singleSpec.Should().ContainSingle();
            singleSpec[0].Real.Should().BeApproximately(-5.0, 1e-9);

            // Magnitude line for single non-zero peak is drawn across y=30 at center x=256 (green BGR=(0,255,0))
            var centerMagPixel = singleVis.MatReadOnly.At<Vec3b>(30, singleVis.Width / 2);
            centerMagPixel.Item1.Should().Be(255, "N=1 signal must draw green magnitude baseline/marker");
        }

        // 4. Odd-length N = 65 1D FFT -> InverseFFT1D round-trip consistency
        var oddSignal = Enumerable.Range(0, 65)
            .Select(i => 0.75 + Math.Cos(2.0 * Math.PI * 3.0 * i / 65.0) - 0.4 * Math.Sin(2.0 * Math.PI * 9.0 * i / 65.0))
            .ToArray();
        var oddFft = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input"] = oddSignal });
        oddFft.IsSuccess.Should().BeTrue(oddFft.ErrorMessage);
        using (oddFft.OutputData!["Image"] as IDisposable)
        {
            var oddInv = await inverse.ExecuteAsync(
                new Operator("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0),
                new Dictionary<string, object> { ["Spectrum"] = oddFft.OutputData["Spectrum"] });
            oddInv.IsSuccess.Should().BeTrue(oddInv.ErrorMessage);
            using (oddInv.OutputData!["Image"] as IDisposable)
            {
                var reconstructed1D = oddInv.OutputData["Signal"].Should().BeOfType<double[]>().Subject;
                reconstructed1D.Should().HaveCount(65);
                for (var i = 0; i < 65; i++)
                {
                    reconstructed1D[i].Should().BeApproximately(oddSignal[i], 1e-4);
                }
            }
        }
    }

    [Theory]
    [InlineData(5, 7)]
    [InlineData(5, 3)]
    public async Task ExecuteAsync_OddSizedConstant2DImage_ShouldKeepSpectrumUnshiftedAndPlaceVisualDcPeakAtExactGeometricCenter(
        int cols,
        int rows)
    {
        using var constantMat = new Mat(rows, cols, MatType.CV_32FC1, new Scalar(40.0));
        using var inputWrapper = new ImageWrapper(constantMat.Clone());

        var result = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Input"] = inputWrapper
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        data["TransformKind"].Should().Be("2DImage");
        data["IsShifted"].Should().Be(false);

        using var spectrumWrapper = data["Spectrum"].Should().BeOfType<ImageWrapper>().Subject;
        using var magnitudeWrapper = data["Magnitude"].Should().BeOfType<ImageWrapper>().Subject;
        using var phaseWrapper = data["Phase"].Should().BeOfType<ImageWrapper>().Subject;
        using var visWrapper = data["Image"].Should().BeOfType<ImageWrapper>().Subject;

        spectrumWrapper.MatReadOnly.Type().Should().Be(MatType.CV_32FC2);
        magnitudeWrapper.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
        phaseWrapper.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
        visWrapper.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);

        // Unshifted magnitude peak must remain at (0, 0)
        var expectedDc = cols * rows * 40.0f;
        magnitudeWrapper.MatReadOnly.At<float>(0, 0).Should().BeApproximately(expectedDc, 1e-3f);
        magnitudeWrapper.MatReadOnly.At<float>(rows / 2, cols / 2).Should().BeApproximately(0.0f, 1e-4f);

        // Visualization uses standard fftshift: Jet(255) has Red > Blue at exact center (cols / 2, rows / 2),
        // while all non-center pixels (including the old buggy ifftshift cell (cols/2 + 1, rows/2 + 1)) map to Jet(0) (Blue > Red).
        var visMat = visWrapper.MatReadOnly;
        var centerX = cols / 2;
        var centerY = rows / 2;
        var peakColor = visMat.At<Vec3b>(centerY, centerX);
        peakColor.Item2.Should().BeGreaterThan(peakColor.Item0, "Jet(255) DC peak at geometric center must be red-dominant");

        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                if (x == centerX && y == centerY)
                {
                    continue;
                }

                var backgroundColor = visMat.At<Vec3b>(y, x);
                backgroundColor.Should().NotBe(peakColor);
                backgroundColor.Item0.Should().BeGreaterThan(backgroundColor.Item2, "Jet(0) zero-energy bins must be blue-dominant");
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_SpatialUnitImpulseAnd1x1NonZeroImages_ShouldNotCollapseConstantSpectrumToZeroColor()
    {
        // 1. All-zero reference image -> Jet(0) everywhere
        using var zeroMat = new Mat(7, 5, MatType.CV_32FC1, Scalar.All(0.0));
        using var zeroWrapper = new ImageWrapper(zeroMat.Clone());
        var zeroResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Input"] = zeroWrapper
        });
        zeroResult.IsSuccess.Should().BeTrue(zeroResult.ErrorMessage);
        using var zeroSpec = (IDisposable)zeroResult.OutputData!["Spectrum"];
        using var zeroMag = (IDisposable)zeroResult.OutputData["Magnitude"];
        using var zeroPhase = (IDisposable)zeroResult.OutputData["Phase"];
        using var zeroVis = zeroResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var zeroColor = zeroVis.MatReadOnly.At<Vec3b>(0, 0);

        // 2. Spatial unit impulse delta(x, y): (0, 0) = 100, rest = 0 -> constant magnitude = 100 across all bins
        using var impulseMat = new Mat(7, 5, MatType.CV_32FC1, Scalar.All(0.0));
        impulseMat.Set(0, 0, 100.0f);
        using var impulseWrapper = new ImageWrapper(impulseMat.Clone());
        var impulseResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Input"] = impulseWrapper
        });
        impulseResult.IsSuccess.Should().BeTrue(impulseResult.ErrorMessage);
        using var impulseSpec = (IDisposable)impulseResult.OutputData!["Spectrum"];
        using var impulseMag = impulseResult.OutputData["Magnitude"].Should().BeOfType<ImageWrapper>().Subject;
        using var impulsePhase = (IDisposable)impulseResult.OutputData["Phase"];
        using var impulseVis = impulseResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

        for (var y = 0; y < 7; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                impulseMag.MatReadOnly.At<float>(y, x).Should().BeApproximately(100.0f, 1e-4f);
                var pixelColor = impulseVis.MatReadOnly.At<Vec3b>(y, x);
                pixelColor.Should().NotBe(zeroColor, "constant positive impulse spectrum must not collapse to zero-spectrum color");
                pixelColor.Item2.Should().BeGreaterThan(pixelColor.Item0, "constant positive spectrum maps to Jet(255)");
            }
        }

        // 3. 1x1 positive image -> Jet(255) matching impulse highlight
        using var singlePixelMat = new Mat(1, 1, MatType.CV_32FC1, new Scalar(25.0));
        using var singlePixelWrapper = new ImageWrapper(singlePixelMat.Clone());
        var singleResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Input"] = singlePixelWrapper
        });
        singleResult.IsSuccess.Should().BeTrue(singleResult.ErrorMessage);
        using var singleSpec = (IDisposable)singleResult.OutputData!["Spectrum"];
        using var singleMag = (IDisposable)singleResult.OutputData["Magnitude"];
        using var singlePhase = (IDisposable)singleResult.OutputData["Phase"];
        using var singleVis = singleResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

        singleVis.MatReadOnly.At<Vec3b>(0, 0).Should().Be(impulseVis.MatReadOnly.At<Vec3b>(0, 0));
    }

    [Fact]
    public async Task ExecuteAsync_Across8U16U32F64FAndBgra4ChannelImages_ShouldSucceedAndRoundTripWithFilterAndInverseFft()
    {
        var filter = new FrequencyFilterOperator(NullLogger<FrequencyFilterOperator>.Instance);
        var inverse = new InverseFFT1DOperator(NullLogger<InverseFFT1DOperator>.Instance);

        Mat[] inputs =
        [
            CreatePatternMat(9, 7, MatType.CV_8UC1),
            CreatePatternMat(9, 7, MatType.CV_8UC3),
            CreatePatternMat(9, 7, MatType.CV_8UC4),
            CreatePatternMat(9, 7, MatType.CV_16UC1),
            CreatePatternMat(9, 7, MatType.CV_16UC4),
            CreatePatternMat(9, 7, MatType.CV_32FC1),
            CreatePatternMat(9, 7, MatType.CV_32FC4),
            CreatePatternMat(9, 7, MatType.CV_64FC1),
            CreatePatternMat(9, 7, MatType.CV_64FC4)
        ];

        try
        {
            foreach (var mat in inputs)
            {
                using var wrapper = new ImageWrapper(mat.Clone());
                var fftResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
                {
                    ["Input"] = wrapper
                });

                fftResult.IsSuccess.Should().BeTrue($"type {mat.Type()} should succeed: {fftResult.ErrorMessage}");
                using var spectrum = fftResult.OutputData!["Spectrum"].Should().BeOfType<ImageWrapper>().Subject;
                using var magnitude = fftResult.OutputData["Magnitude"].Should().BeOfType<ImageWrapper>().Subject;
                using var phase = fftResult.OutputData["Phase"].Should().BeOfType<ImageWrapper>().Subject;
                using var vis = fftResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

                spectrum.MatReadOnly.Type().Should().Be(MatType.CV_32FC2);
                magnitude.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
                phase.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
                vis.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);

                if (mat.Type() == MatType.CV_32FC1)
                {
                    // Verify odd-dimension 2D FFT -> FrequencyFilter compatibility and FFT -> InverseFFT1D round-trip consistency
                    var filterResult = await filter.ExecuteAsync(
                        new Operator("FrequencyFilter", OperatorType.FrequencyFilter, 0, 0),
                        new Dictionary<string, object>
                        {
                            ["Spectrum"] = spectrum.AddRef(),
                            ["FilterType"] = "lowpass",
                            ["CutoffLow"] = 0.25,
                            ["Order"] = 2
                        });
                    filterResult.IsSuccess.Should().BeTrue(filterResult.ErrorMessage);
                    using var filterMask = (IDisposable)filterResult.OutputData!["FilterMask"];
                    using var filterVis = (IDisposable)filterResult.OutputData["Image"];
                    using var filteredSpec = filterResult.OutputData["FilteredSpectrum"].Should().BeOfType<ImageWrapper>().Subject;
                    filteredSpec.MatReadOnly.At<Vec2f>(0, 0).Item0
                        .Should().BeApproximately(spectrum.MatReadOnly.At<Vec2f>(0, 0).Item0, 1e-3f);

                    var inverseResult = await inverse.ExecuteAsync(
                        new Operator("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0),
                        new Dictionary<string, object>
                        {
                            ["Spectrum"] = spectrum.AddRef()
                        });
                    inverseResult.IsSuccess.Should().BeTrue(inverseResult.ErrorMessage);
                    using var realOut = (IDisposable)inverseResult.OutputData!["Real"];
                    using var imagOut = (IDisposable)inverseResult.OutputData["Imaginary"];
                    using var invVis = (IDisposable)inverseResult.OutputData["Image"];
                    using var reconstructed = inverseResult.OutputData["Signal"].Should().BeOfType<ImageWrapper>().Subject;

                    for (var y = 0; y < mat.Rows; y++)
                    {
                        for (var x = 0; x < mat.Cols; x++)
                        {
                            reconstructed.MatReadOnly.At<float>(y, x)
                                .Should().BeApproximately(mat.At<float>(y, x), 1e-3f);
                        }
                    }
                }
            }
        }
        finally
        {
            foreach (var mat in inputs)
            {
                mat.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyUnsupportedOrNonFinite2DImages_ShouldFailClosed()
    {
        var op = CreateOperator();

        using var emptyMat = new Mat();
        (await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input"] = emptyMat }))
            .IsSuccess.Should().BeFalse();

        // 2-channel spatial input must fail closed
        using var twoChannelMat = new Mat(8, 8, MatType.CV_32FC2, new Scalar(1.0, 2.0));
        using var twoChannelWrapper = new ImageWrapper(twoChannelMat.Clone());
        var twoChannelResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = twoChannelWrapper
        });
        twoChannelResult.IsSuccess.Should().BeFalse();
        twoChannelResult.ErrorMessage.Should().Contain("channel");

        // Signed depth CV_16SC1 must fail closed
        using var signed16Mat = new Mat(8, 8, MatType.CV_16SC1, new Scalar(-10));
        using var signed16Wrapper = new ImageWrapper(signed16Mat.Clone());
        var signedResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = signed16Wrapper
        });
        signedResult.IsSuccess.Should().BeFalse();
        signedResult.ErrorMessage.Should().Contain("depth");

        // NaN in CV_32FC1 and Infinity in BGRA Alpha channel of CV_32FC4 must fail closed
        using var nanFloatMat = new Mat(6, 6, MatType.CV_32FC1, new Scalar(10.0));
        nanFloatMat.Set(2, 3, float.NaN);
        using var nanFloatWrapper = new ImageWrapper(nanFloatMat.Clone());
        var nanFloatResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = nanFloatWrapper
        });
        nanFloatResult.IsSuccess.Should().BeFalse();
        nanFloatResult.ErrorMessage.Should().Contain("non-finite");

        using var nanAlphaBgra = new Mat(6, 6, MatType.CV_32FC4, new Scalar(10.0, 20.0, 30.0, 1.0));
        nanAlphaBgra.Set(1, 1, new Vec4f(10f, 20f, 30f, float.PositiveInfinity));
        using var nanAlphaWrapper = new ImageWrapper(nanAlphaBgra.Clone());
        var nanAlphaResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = nanAlphaWrapper
        });
        nanAlphaResult.IsSuccess.Should().BeFalse();
        nanAlphaResult.ErrorMessage.Should().Contain("non-finite");

        // CV_64FC1 value overflowing float.MaxValue must fail closed
        using var overflow64Mat = new Mat(4, 4, MatType.CV_64FC1, new Scalar(1e100));
        using var overflow64Wrapper = new ImageWrapper(overflow64Mat.Clone());
        var overflow64Result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = overflow64Wrapper
        });
        overflow64Result.IsSuccess.Should().BeFalse();
        overflow64Result.ErrorMessage.Should().Contain("non-finite");
    }

    private static Operator CreateOperator() =>
        new("FFT1D", OperatorType.FFT1D, 0, 0);

    [Fact]
    public async Task ExecuteAsync_1DJsonAndListSignals_And2DPhaseRangeAndInputConflict_ShouldMatchContract()
    {
        var op = CreateOperator();

        using var doc = System.Text.Json.JsonDocument.Parse("[1.0, 2.0, 3.0, 4.0]");
        var jsonRes = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["input"] = doc.RootElement.Clone() });
        jsonRes.IsSuccess.Should().BeTrue(jsonRes.ErrorMessage);
        ((IDisposable)jsonRes.OutputData!["Image"]).Dispose();

        var listRes = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input"] = new List<double> { 1.0, -1.0, 1.0, -1.0 } });
        listRes.IsSuccess.Should().BeTrue(listRes.ErrorMessage);
        ((IDisposable)listRes.OutputData!["Image"]).Dispose();

        var dupRes = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Input"] = new[] { 1.0, 2.0 },
            ["input"] = new[] { 3.0, 4.0 }
        });
        dupRes.IsSuccess.Should().BeFalse();
        dupRes.ErrorMessage.Should().Contain("Ambiguous");

        using var img = new Mat(16, 16, MatType.CV_32FC1);
        for (var y = 0; y < 16; y++)
            for (var x = 0; x < 16; x++)
                img.Set(y, x, (float)(Math.Sin(2 * Math.PI * x / 8.0) + Math.Cos(2 * Math.PI * y / 4.0)));
        using var wrap = new ImageWrapper(img.Clone());
        var res2d = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input"] = wrap });
        res2d.IsSuccess.Should().BeTrue(res2d.ErrorMessage);
        using var specW = (ImageWrapper)res2d.OutputData!["Spectrum"];
        using var magW = (ImageWrapper)res2d.OutputData["Magnitude"];
        using var phaseW = (ImageWrapper)res2d.OutputData["Phase"];
        using var visW = (ImageWrapper)res2d.OutputData["Image"];
        Cv2.MinMaxLoc(phaseW.MatReadOnly, out double minPhase, out double maxPhase);
        minPhase.Should().BeGreaterOrEqualTo(-Math.PI - 1e-5);
        maxPhase.Should().BeLessOrEqualTo(Math.PI + 1e-5);
        minPhase.Should().BeLessThan(0.0);
    }

    private static Mat CreatePatternMat(int rows, int cols, MatType type)
    {
        var mat = new Mat(rows, cols, type);
        var depth = type.Depth;
        var channels = type.Channels;

        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var baseVal = 20.0 + (x * 7 + y * 11) % 180;
                if (depth == MatType.CV_8U)
                {
                    if (channels == 1) mat.Set(y, x, (byte)baseVal);
                    else if (channels == 3) mat.Set(y, x, new Vec3b((byte)baseVal, (byte)(baseVal * 0.8), (byte)(baseVal * 0.6)));
                    else mat.Set(y, x, new Vec4b((byte)baseVal, (byte)(baseVal * 0.8), (byte)(baseVal * 0.6), 255));
                }
                else if (depth == MatType.CV_16U)
                {
                    var u16 = (ushort)(baseVal * 200);
                    if (channels == 1) mat.Set(y, x, u16);
                    else mat.Set(y, x, new Vec4w(u16, (ushort)(u16 / 2), (ushort)(u16 / 3), ushort.MaxValue));
                }
                else if (depth == MatType.CV_32F)
                {
                    var f32 = (float)baseVal;
                    if (channels == 1) mat.Set(y, x, f32);
                    else mat.Set(y, x, new Vec4f(f32, f32 * 0.5f, f32 * 0.25f, 1.0f));
                }
                else
                {
                    if (channels == 1) mat.Set(y, x, baseVal);
                    else mat.Set(y, x, new Vec4d(baseVal, baseVal * 0.5, baseVal * 0.25, 1.0));
                }
            }
        }

        return mat;
    }
}
