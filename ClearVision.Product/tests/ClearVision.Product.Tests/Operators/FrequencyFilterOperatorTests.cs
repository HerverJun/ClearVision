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
public class FrequencyFilterOperatorTests
{
    private readonly FrequencyFilterOperator _sut = new(NullLogger<FrequencyFilterOperator>.Instance);

    [Theory]
    [InlineData("lowpass")]
    [InlineData("highpass")]
    [InlineData("bandpass")]
    [InlineData("bandstop")]
    public async Task ExecuteAsync_1DSpectrumWithNodeParameters_ShouldProduceExpectedFilterMaskAndOutputs(string filterType)
    {
        var op = CreateOperator(
            ("FilterType", filterType),
            ("CutoffLow", 0.10),
            ("CutoffHigh", 0.28),
            ("Order", 4));

        const int n = 64;
        var spectrum = Enumerable.Range(0, n)
            .Select(i => new Complex(1.0 + (i % 5) * 0.2, (i == 0 || i == n / 2) ? 0.0 : 0.1))
            .ToArray();

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = spectrum
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        data["SpectrumKind"].Should().Be("1DSignal");
        data["EffectiveCutoffLow"].Should().Be(0.10);
        data["EffectiveCutoffHigh"].Should().Be(0.28);
        data["EffectiveOrder"].Should().Be(4);
        data["WasClamped"].Should().Be(false);
        data.Should().ContainKey("ProcessingTimeMs");

        var filtered = data["FilteredSpectrum"].Should().BeOfType<Complex[]>().Subject;
        var mask = data["FilterMask"].Should().BeOfType<double[]>().Subject;
        filtered.Length.Should().Be(n);
        mask.Length.Should().Be(n);

        for (var i = 0; i < n; i++)
        {
            var expectedGain = FrequencyFilterCore.EvaluateFilter(filterType, Math.Abs(FrequencyFilterCore.SignedFrequency(i, n)), 0.10, 0.28, 4);
            mask[i].Should().BeApproximately(expectedGain, 1e-12);
            filtered[i].Real.Should().BeApproximately(spectrum[i].Real * expectedGain, 1e-12);
            filtered[i].Imaginary.Should().BeApproximately(spectrum[i].Imaginary * expectedGain, 1e-12);
        }

        using var vis = data["Image"].Should().BeOfType<ImageWrapper>().Subject;
        vis.MatReadOnly.Empty().Should().BeFalse();
        vis.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
    }

    [Theory]
    [InlineData("lowpass", true)]
    [InlineData("highpass", false)]
    [InlineData("bandpass", true)]
    [InlineData("bandstop", false)]
    public async Task ExecuteAsync_2DComplexSpectra32FAnd64F_ShouldFilterAccuratelyAcrossAllModes(
        string filterType,
        bool use64FInput)
    {
        var op = CreateOperator();
        const int height = 16;
        const int width = 20;

        using var spectrumMat = use64FInput
            ? CreateComplexMat64F(height, width)
            : CreateComplexMat32F(height, width);
        using var wrapper = new ImageWrapper(spectrumMat.Clone());

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = wrapper,
            ["FilterType"] = filterType,
            ["CutoffLow"] = 0.12,
            ["CutoffHigh"] = 0.32,
            ["Order"] = 3
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        data["SpectrumKind"].Should().Be("2DComplexImage");
        data["IsShifted"].Should().Be(false);
        data["EffectiveOrder"].Should().Be(3);
        data["WasClamped"].Should().Be(false);

        using var visWrapper = data["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var filteredWrapper = data["FilteredSpectrum"].Should().BeOfType<ImageWrapper>().Subject;
        using var maskWrapper = data["FilterMask"].Should().BeOfType<ImageWrapper>().Subject;

        var filteredMat = filteredWrapper.MatReadOnly;
        var maskMat = maskWrapper.MatReadOnly;
        filteredMat.Type().Should().Be(MatType.CV_32FC2);
        maskMat.Type().Should().Be(MatType.CV_32FC1);
        visWrapper.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);

        for (var y = 0; y < height; y++)
        {
            var fy = FrequencyFilterCore.SignedFrequency(y, height);
            for (var x = 0; x < width; x++)
            {
                var fx = FrequencyFilterCore.SignedFrequency(x, width);
                var expectedGain = (float)FrequencyFilterCore.EvaluateFilter(filterType, Math.Sqrt(fx * fx + fy * fy), 0.12, 0.32, 3);
                maskMat.At<float>(y, x).Should().BeApproximately(expectedGain, 1e-5f);

                var srcComplex = use64FInput
                    ? new Vec2f((float)spectrumMat.At<Vec2d>(y, x).Item0, (float)spectrumMat.At<Vec2d>(y, x).Item1)
                    : spectrumMat.At<Vec2f>(y, x);
                var dstComplex = filteredMat.At<Vec2f>(y, x);
                dstComplex.Item0.Should().BeApproximately(srcComplex.Item0 * expectedGain, 1e-4f);
                dstComplex.Item1.Should().BeApproximately(srcComplex.Item1 * expectedGain, 1e-4f);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_OddSized2DSpectrumAndConstantPassMask_ShouldCenterPeakAndPreserveLinearGainVisualization()
    {
        const int height = 7;
        const int width = 9;
        using var oddSpectrum = CreateComplexMat32F(height, width);
        using var oddWrapper = new ImageWrapper(oddSpectrum.Clone());

        var result = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = oddWrapper,
            ["FilterType"] = "lowpass",
            ["CutoffLow"] = 0.15,
            ["Order"] = 4
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var mask = result.OutputData["FilterMask"].Should().BeOfType<ImageWrapper>().Subject;
        using var filtered = result.OutputData["FilteredSpectrum"].Should().BeOfType<ImageWrapper>().Subject;

        // Turbo colormap for gain=1.0 (value 255) must appear at geometric center (width/2, height/2),
        // and symmetric pixels around center must have identical colors.
        var visMat = vis.MatReadOnly;
        var centerX = width / 2;
        var centerY = height / 2;
        visMat.At<Vec3b>(centerY, centerX - 1).Should().Be(visMat.At<Vec3b>(centerY, centerX + 1));
        visMat.At<Vec3b>(centerY - 1, centerX).Should().Be(visMat.At<Vec3b>(centerY + 1, centerX));
        visMat.At<Vec3b>(centerY, centerX).Should().NotBe(visMat.At<Vec3b>(0, 0));

        // 1x1 DC-only constant passband mask (gain == 1.0) must map to Turbo(255) rather than collapsing to Turbo(0)
        using var singlePixel = new Mat(1, 1, MatType.CV_32FC2, new Scalar(5.0, 0.0));
        using var singleWrapper = new ImageWrapper(singlePixel.Clone());
        var singleResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = singleWrapper,
            ["FilterType"] = "lowpass",
            ["CutoffLow"] = 0.5
        });

        singleResult.IsSuccess.Should().BeTrue(singleResult.ErrorMessage);
        using var singleVis = singleResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var singleMask = singleResult.OutputData["FilterMask"].Should().BeOfType<ImageWrapper>().Subject;
        using var singleFiltered = singleResult.OutputData["FilteredSpectrum"].Should().BeOfType<ImageWrapper>().Subject;

        singleVis.MatReadOnly.At<Vec3b>(0, 0).Should().Be(visMat.At<Vec3b>(centerY, centerX));
    }

    [Fact]
    public async Task ExecuteAsync_WithOrderAsLongJsonElementOrIntMaxValue_ShouldClampWithoutIntegerOverflow()
    {
        var spectrum = new[]
        {
            new Complex(10.0, 0.0),
            new Complex(2.0, -1.0),
            new Complex(1.0, 0.0),
            new Complex(2.0, 1.0)
        };

        using var doc = JsonDocument.Parse("""{"order": 5}""");
        var jsonOrder = doc.RootElement.GetProperty("order").Clone();

        var jsonResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = spectrum,
            ["FilterType"] = "lowpass",
            ["CutoffLow"] = 0.3,
            ["Order"] = jsonOrder
        });
        jsonResult.IsSuccess.Should().BeTrue(jsonResult.ErrorMessage);
        jsonResult.OutputData!["EffectiveOrder"].Should().Be(5);
        ((ImageWrapper)jsonResult.OutputData["Image"]).Release();

        var longOrderResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = spectrum,
            ["FilterType"] = "lowpass",
            ["CutoffLow"] = 0.3,
            ["Order"] = 8L
        });
        longOrderResult.IsSuccess.Should().BeTrue(longOrderResult.ErrorMessage);
        longOrderResult.OutputData!["EffectiveOrder"].Should().Be(8);
        ((ImageWrapper)longOrderResult.OutputData["Image"]).Release();

        var hugeOrderResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = spectrum,
            ["FilterType"] = "lowpass",
            ["CutoffLow"] = 0.2,
            ["Order"] = int.MaxValue
        });
        hugeOrderResult.IsSuccess.Should().BeTrue(hugeOrderResult.ErrorMessage);
        hugeOrderResult.OutputData!["EffectiveOrder"].Should().Be(FrequencyFilterCore.MaxOrder);
        hugeOrderResult.OutputData["WasClamped"].Should().Be(true);
        var hugeMask = hugeOrderResult.OutputData["FilterMask"].Should().BeOfType<double[]>().Subject;
        hugeMask[0].Should().Be(1.0);
        hugeMask[2].Should().BeLessThan(1e-15, "Nyquist bin must be attenuated in lowpass even for Order=int.MaxValue");
        ((ImageWrapper)hugeOrderResult.OutputData["Image"]).Release();
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyOrNonFiniteSpectra_ShouldFailClosed()
    {
        var empty1D = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = Array.Empty<Complex>()
        });
        empty1D.IsSuccess.Should().BeFalse();

        using var nanMat32 = CreateComplexMat32F(8, 8);
        nanMat32.Set(3, 4, new Vec2f(1.0f, float.NaN));
        using var nanWrapper32 = new ImageWrapper(nanMat32.Clone());
        var nan2DResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = nanWrapper32
        });
        nan2DResult.IsSuccess.Should().BeFalse();
        nan2DResult.ErrorMessage.Should().Contain("non-finite");

        using var infMat64 = CreateComplexMat64F(6, 6);
        infMat64.Set(2, 2, new Vec2d(double.PositiveInfinity, 0.0));
        using var infWrapper64 = new ImageWrapper(infMat64.Clone());
        var inf2DResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = infWrapper64
        });
        inf2DResult.IsSuccess.Should().BeFalse();
        inf2DResult.ErrorMessage.Should().Contain("non-finite");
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

    private static Mat CreateComplexMat32F(int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_32FC2);
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                mat.Set(y, x, new Vec2f(1.0f + x * 0.5f, (y - x) * 0.25f));
            }
        }

        return mat;
    }

    private static Mat CreateComplexMat64F(int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_64FC2);
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                mat.Set(y, x, new Vec2d(2.0 + x * 0.25, (x + y) * 0.125));
            }
        }

        return mat;
    }

    [Fact]
    public async Task ExecuteAsync_LowpassWithCutoffLowAboveDefaultCutoffHigh_ShouldAttenuateAtCutoffLowNotHiddenCutoffHigh()
    {
        var op = CreateOperator(
            ("FilterType", "lowpass"),
            ("CutoffLow", 0.40),
            ("CutoffHigh", 0.30),
            ("Order", 2));

        var spectrum = Enumerable.Repeat(new Complex(1.0, 0.0), 10).ToArray();
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Spectrum"] = spectrum
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var vis = result.OutputData!["Image"] as IDisposable;
        result.OutputData["EffectiveCutoffLow"].Should().Be(0.40);
        var mask = result.OutputData["FilterMask"].Should().BeOfType<double[]>().Subject;
        mask[4].Should().BeApproximately(0.5, 1e-12);
    }

    [Fact]
    public async Task ExecuteAsync_WithInteger2ChannelSpectrumOrDuplicateSpectrumKey_ShouldFailClosed()
    {
        using var int2Ch = new Mat(8, 8, MatType.CV_8UC2, new Scalar(10, 20));
        using var wrap = new ImageWrapper(int2Ch.Clone());
        var intRes = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object> { ["Spectrum"] = wrap });
        intRes.IsSuccess.Should().BeFalse();
        intRes.ErrorMessage.Should().Contain("floating-point");

        var dupRes = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Spectrum"] = new[] { new Complex(1.0, 0.0) },
            ["spectrum"] = new[] { new Complex(2.0, 0.0) }
        });
        dupRes.IsSuccess.Should().BeFalse();
        dupRes.ErrorMessage.Should().Contain("Ambiguous");
    }
}
