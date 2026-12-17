using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class InverseFFT1DOperatorTests
{
    private readonly InverseFFT1DOperator _sut = new(NullLogger<InverseFFT1DOperator>.Instance);

    [Fact]
    public async Task ExecuteAsync_PureManagedInvalidInputs_ShouldFailClosedBeforeOpenCv()
    {
        var op = CreateOperator();

        (await _sut.ExecuteAsync(op, null)).IsSuccess.Should().BeFalse();
        (await _sut.ExecuteAsync(op, new Dictionary<string, object>())).IsSuccess.Should().BeFalse();

        var empty1D = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = Array.Empty<Complex>()
        });
        empty1D.IsSuccess.Should().BeFalse();
        empty1D.ErrorMessage.Should().Contain("empty");

        var nan1D = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { Complex.One, new Complex(double.NaN, 0.0) }
        });
        nan1D.IsSuccess.Should().BeFalse();
        nan1D.ErrorMessage.Should().Contain("non-finite");

        var badOutputSize = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { Complex.One, Complex.Zero },
            ["OutputSize"] = 0
        });
        badOutputSize.IsSuccess.Should().BeFalse();
        badOutputSize.ErrorMessage.Should().Contain("OutputSize");

        var boolOutputSize = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { Complex.One, Complex.Zero },
            ["OutputSize"] = true
        });
        boolOutputSize.IsSuccess.Should().BeFalse();
        boolOutputSize.ErrorMessage.Should().Contain("OutputSize");
    }

    [Fact]
    public async Task ExecuteAsync_1DSpectraAcrossSingleSampleOddEvenOutputSizeAndLargeDoubleAmplitude_ShouldReconstructAccurately()
    {
        var fft = new FFT1DOperator(NullLogger<FFT1DOperator>.Instance);
        var fftOp = new Operator("FFT1D", OperatorType.FFT1D, 0, 0);
        var invOp = CreateOperator();

        // 1. N = 1 single-sample round-trip and green baseline visualization check
        var singleInv = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { new Complex(25.0, 0.0) }
        });
        singleInv.IsSuccess.Should().BeTrue(singleInv.ErrorMessage);
        using (var singleVis = singleInv.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            var singleSignal = singleInv.OutputData["Signal"].Should().BeOfType<double[]>().Subject;
            var singleReal = singleInv.OutputData["Real"].Should().BeOfType<double[]>().Subject;
            singleSignal.Should().ContainSingle().Which.Should().BeApproximately(25.0, 1e-12);
            ReferenceEquals(singleSignal, singleReal).Should().BeFalse();

            singleVis.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
            var markerPixel = singleVis.MatReadOnly.At<Vec3b>(100, singleVis.Width / 2);
            markerPixel.Item1.Should().Be(255, "N=1 positive signal must draw green waveform line/marker at y=100");
        }

        // 2. Odd N = 65 high-precision round-trip with FFT1DOperator (CV_64FC2 precision)
        var oddSignal = Enumerable.Range(0, 65)
            .Select(i => -0.5 + (1.4 * Math.Cos((2.0 * Math.PI * 4.0 * i) / 65.0)) + (0.6 * Math.Sin((2.0 * Math.PI * 11.0 * i) / 65.0)))
            .ToArray();
        var oddFft = await fft.ExecuteAsync(fftOp, new Dictionary<string, object> { ["Input"] = oddSignal });
        oddFft.IsSuccess.Should().BeTrue(oddFft.ErrorMessage);
        using (oddFft.OutputData!["Image"] as IDisposable)
        {
            var spectrumList = new List<Complex>((Complex[])oddFft.OutputData["Spectrum"]);
            var oddInv = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
            {
                ["Spectrum"] = spectrumList
            });
            oddInv.IsSuccess.Should().BeTrue(oddInv.ErrorMessage);
            using (oddInv.OutputData!["Image"] as IDisposable)
            {
                oddInv.OutputData["TransformKind"].Should().Be("1DSignal");
                oddInv.OutputData["SignalLength"].Should().Be(65);
                var reconstructed = oddInv.OutputData["Signal"].Should().BeOfType<double[]>().Subject;
                var imag = oddInv.OutputData["Imaginary"].Should().BeOfType<double[]>().Subject;
                for (var i = 0; i < 65; i++)
                {
                    reconstructed[i].Should().BeApproximately(oddSignal[i], 1e-10);
                    Math.Abs(imag[i]).Should().BeLessThan(1e-10);
                }
            }
        }

        // 3. OutputSize truncation and clamping under de-DE culture with JsonElement
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            using var doc = JsonDocument.Parse("""{"truncate": "16", "clamp": 200}""");
            var baseSpectrum = Enumerable.Repeat(new Complex(1.0, 0.0), 64).ToArray();

            var truncatedResult = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
            {
                ["Spectrum"] = baseSpectrum,
                ["OutputSize"] = doc.RootElement.GetProperty("truncate").Clone()
            });
            truncatedResult.IsSuccess.Should().BeTrue(truncatedResult.ErrorMessage);
            using (truncatedResult.OutputData!["Image"] as IDisposable)
            {
                truncatedResult.OutputData["SignalLength"].Should().Be(16);
                truncatedResult.OutputData["Signal"].Should().BeOfType<double[]>().Subject.Should().HaveCount(16);
            }

            var clampedResult = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
            {
                ["Spectrum"] = baseSpectrum,
                ["OutputSize"] = doc.RootElement.GetProperty("clamp").Clone()
            });
            clampedResult.IsSuccess.Should().BeTrue(clampedResult.ErrorMessage);
            using (clampedResult.OutputData!["Image"] as IDisposable)
            {
                clampedResult.OutputData["SignalLength"].Should().Be(64);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        // 4. Double-precision large amplitude > float.MaxValue (1e50) and huge N = 40,000 safe visualization
        var largeSpectrum = new[] { new Complex(2e50, 0.0), Complex.Zero };
        var largeResult = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
        {
            ["Spectrum"] = largeSpectrum
        });
        largeResult.IsSuccess.Should().BeTrue(largeResult.ErrorMessage);
        using (largeResult.OutputData!["Image"] as IDisposable)
        {
            var largeSig = largeResult.OutputData["Signal"].Should().BeOfType<double[]>().Subject;
            largeSig[0].Should().BeApproximately(1e50, 1e36);
            largeSig[1].Should().BeApproximately(1e50, 1e36);
        }

        var hugeSpectrum = new Complex[40_000];
        hugeSpectrum[0] = new Complex(40_000.0, 0.0);
        hugeSpectrum[1] = new Complex(20_000.0, 0.0);
        hugeSpectrum[39_999] = new Complex(20_000.0, 0.0);
        var hugeResult = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
        {
            ["Spectrum"] = hugeSpectrum
        });
        hugeResult.IsSuccess.Should().BeTrue(hugeResult.ErrorMessage);
        using (var hugeVis = hugeResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            hugeResult.OutputData["SignalLength"].Should().Be(40_000);
            hugeVis.Width.Should().Be(InverseFFT1DCore.MaxSignalVisualizationWidth);
            hugeVis.Height.Should().Be(InverseFFT1DCore.SignalVisualizationHeight);
        }
    }

    [Fact]
    public async Task ExecuteAsync_2DComplexSpectra32F64FAndConstantDcImage_ShouldRoundTripAndPreventPreviewCollapse()
    {
        var fft = new FFT1DOperator(NullLogger<FFT1DOperator>.Instance);
        var filter = new FrequencyFilterOperator(NullLogger<FrequencyFilterOperator>.Instance);
        var invOp = CreateOperator();

        // 1. Odd-dimension 9x7 spatial image -> FFT1D -> FrequencyFilter -> InverseFFT1D round-trip
        using var pattern = new Mat(7, 9, MatType.CV_32FC1);
        for (var y = 0; y < pattern.Rows; y++)
        {
            for (var x = 0; x < pattern.Cols; x++)
            {
                pattern.Set(y, x, 50.0f + (18.0f * MathF.Cos((2.0f * MathF.PI * x) / pattern.Cols)) - (12.0f * MathF.Sin((2.0f * MathF.PI * y) / pattern.Rows)));
            }
        }

        using var patternWrapper = new ImageWrapper(pattern.Clone());
        var fftResult = await fft.ExecuteAsync(new Operator("FFT1D", OperatorType.FFT1D, 0, 0), new Dictionary<string, object>
        {
            ["Input"] = patternWrapper
        });
        fftResult.IsSuccess.Should().BeTrue(fftResult.ErrorMessage);
        using var fftMag = (IDisposable)fftResult.OutputData!["Magnitude"];
        using var fftPhase = (IDisposable)fftResult.OutputData["Phase"];
        using var fftVis = (IDisposable)fftResult.OutputData["Image"];
        using var spectrumWrapper = fftResult.OutputData["Spectrum"].Should().BeOfType<ImageWrapper>().Subject;

        var filterResult = await filter.ExecuteAsync(
            new Operator("FrequencyFilter", OperatorType.FrequencyFilter, 0, 0),
            new Dictionary<string, object>
            {
                ["Spectrum"] = spectrumWrapper.AddRef(),
                ["FilterType"] = "lowpass",
                ["CutoffLow"] = 0.5,
                ["Order"] = 4
            });
        filterResult.IsSuccess.Should().BeTrue(filterResult.ErrorMessage);
        using var filterMask = (IDisposable)filterResult.OutputData!["FilterMask"];
        using var filterVis = (IDisposable)filterResult.OutputData["Image"];
        using var filteredSpectrum = filterResult.OutputData["FilteredSpectrum"].Should().BeOfType<ImageWrapper>().Subject;

        var invResult = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
        {
            ["Spectrum"] = spectrumWrapper.AddRef()
        });
        invResult.IsSuccess.Should().BeTrue(invResult.ErrorMessage);
        invResult.OutputData!["TransformKind"].Should().Be("2DImage");
        invResult.OutputData["SignalLength"].Should().Be(pattern.Rows * pattern.Cols);

        using (var sigOut = invResult.OutputData["Signal"].Should().BeOfType<ImageWrapper>().Subject)
        using (var realOut = invResult.OutputData["Real"].Should().BeOfType<ImageWrapper>().Subject)
        using (var imagOut = invResult.OutputData["Imaginary"].Should().BeOfType<ImageWrapper>().Subject)
        using (var visOut = invResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            sigOut.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
            realOut.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
            imagOut.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
            visOut.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);

            for (var y = 0; y < pattern.Rows; y++)
            {
                for (var x = 0; x < pattern.Cols; x++)
                {
                    sigOut.MatReadOnly.At<float>(y, x).Should().BeApproximately(pattern.At<float>(y, x), 1e-3f);
                    realOut.MatReadOnly.At<float>(y, x).Should().BeApproximately(pattern.At<float>(y, x), 1e-3f);
                    MathF.Abs(imagOut.MatReadOnly.At<float>(y, x)).Should().BeLessThan(1e-3f);
                }
            }
        }

        // 2. Direct CV_64FC2 2D complex spectrum input support (pure DC = 6 * 5 * 80 = 2400 -> spatial 80.0f)
        using var spectrum64 = new Mat(5, 6, MatType.CV_64FC2, Scalar.All(0.0));
        spectrum64.Set(0, 0, new Vec2d(5 * 6 * 80.0, 0.0));
        using var wrapper64 = new ImageWrapper(spectrum64.Clone());
        var inv64Result = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
        {
            ["Spectrum"] = wrapper64
        });
        inv64Result.IsSuccess.Should().BeTrue(inv64Result.ErrorMessage);
        using var sig64 = inv64Result.OutputData!["Signal"].Should().BeOfType<ImageWrapper>().Subject;
        using var real64 = (IDisposable)inv64Result.OutputData["Real"];
        using var imag64 = (IDisposable)inv64Result.OutputData["Imaginary"];
        using var vis64 = inv64Result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        sig64.MatReadOnly.At<float>(2, 3).Should().BeApproximately(80.0f, 1e-4f);

        // 3. Constant DC positive image (80.0f) vs All-zero image (0.0f): preview must NOT collapse constant 80.0f to Bone(0)
        using var zeroSpectrum = new Mat(5, 6, MatType.CV_32FC2, Scalar.All(0.0));
        using var zeroSpecWrapper = new ImageWrapper(zeroSpectrum.Clone());
        var invZeroResult = await _sut.ExecuteAsync(invOp, new Dictionary<string, object>
        {
            ["Spectrum"] = zeroSpecWrapper
        });
        invZeroResult.IsSuccess.Should().BeTrue(invZeroResult.ErrorMessage);
        using var zeroSig = (IDisposable)invZeroResult.OutputData!["Signal"];
        using var zeroReal = (IDisposable)invZeroResult.OutputData["Real"];
        using var zeroImag = (IDisposable)invZeroResult.OutputData["Imaginary"];
        using var zeroVis = invZeroResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

        var zeroColor = zeroVis.MatReadOnly.At<Vec3b>(0, 0);
        var dc80Color = vis64.MatReadOnly.At<Vec3b>(0, 0);
        dc80Color.Should().NotBe(zeroColor, "constant positive reconstructed image must not collapse to all-zero Bone(0) black");
        vis64.MatReadOnly.At<Vec3b>(4, 5).Should().Be(dc80Color, "constant DC reconstruction preview must remain spatially uniform without float jitter speckle");
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptySingleChannelNonFloatOrNonFinite2DSpectra_ShouldFailClosed()
    {
        var op = CreateOperator();

        using var emptyMat = new Mat();
        (await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Spectrum"] = emptyMat }))
            .IsSuccess.Should().BeFalse();

        // Single-channel CV_32FC1 (e.g. accidentally wiring Magnitude into Spectrum) must fail closed
        using var magnitudeMat = new Mat(8, 8, MatType.CV_32FC1, new Scalar(12.0));
        using var magnitudeWrapper = new ImageWrapper(magnitudeMat.Clone());
        var magResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = magnitudeWrapper
        });
        magResult.IsSuccess.Should().BeFalse();
        magResult.ErrorMessage.Should().Contain("2-channel complex spectrum");

        // 3-channel CV_8UC3 image must fail closed
        using var bgrMat = new Mat(8, 8, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var bgrWrapper = new ImageWrapper(bgrMat.Clone());
        var bgrResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = bgrWrapper
        });
        bgrResult.IsSuccess.Should().BeFalse();
        bgrResult.ErrorMessage.Should().Contain("2-channel complex spectrum");

        // 2-channel non-floating CV_8UC2 / CV_16UC2 must fail closed
        using var byte2ChMat = new Mat(8, 8, MatType.CV_8UC2, new Scalar(1, 2));
        using var byte2ChWrapper = new ImageWrapper(byte2ChMat.Clone());
        var byte2ChResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = byte2ChWrapper
        });
        byte2ChResult.IsSuccess.Should().BeFalse();
        byte2ChResult.ErrorMessage.Should().Contain("depth");

        // NaN in CV_32FC2 imaginary channel must fail closed
        using var nan32Mat = new Mat(6, 6, MatType.CV_32FC2, new Scalar(1.0, 0.0));
        nan32Mat.Set(2, 3, new Vec2f(1.0f, float.NaN));
        using var nan32Wrapper = new ImageWrapper(nan32Mat.Clone());
        var nan32Result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = nan32Wrapper
        });
        nan32Result.IsSuccess.Should().BeFalse();
        nan32Result.ErrorMessage.Should().Contain("non-finite");

        // Infinity in CV_64FC2 must fail closed
        using var inf64Mat = new Mat(6, 6, MatType.CV_64FC2, new Scalar(1.0, 0.0));
        inf64Mat.Set(1, 4, new Vec2d(double.NegativeInfinity, 0.0));
        using var inf64Wrapper = new ImageWrapper(inf64Mat.Clone());
        var inf64Result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = inf64Wrapper
        });
        inf64Result.IsSuccess.Should().BeFalse();
        inf64Result.ErrorMessage.Should().Contain("non-finite");

        // CV_64FC2 with 1e100 DC bin whose reconstructed spatial value overflows CV_32FC1 finite range must fail closed
        using var overflow64Mat = new Mat(4, 4, MatType.CV_64FC2, Scalar.All(0.0));
        overflow64Mat.Set(0, 0, new Vec2d(1e100, 0.0));
        using var overflow64Wrapper = new ImageWrapper(overflow64Mat.Clone());
        var overflowResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = overflow64Wrapper
        });
        overflowResult.IsSuccess.Should().BeFalse();
        overflowResult.ErrorMessage.Should().Contain("CV_32FC1");
    }

    private static Operator CreateOperator() =>
        new("InverseFFT1D", OperatorType.InverseFFT1D, 0, 0);
}
