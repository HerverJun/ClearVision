using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint6_Phase3")]
public class HistogramAnalysisOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeHistogramAnalysis()
    {
        CreateSut().OperatorType.Should().Be(OperatorType.HistogramAnalysis);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnIntensityDomainStatistics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Channel"] = "Gray",
            ["BinCount"] = 64
        });

        using var image = CreateGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var mode = Convert.ToDouble(result.OutputData!["Mode"]);
        var median = Convert.ToDouble(result.OutputData["Median"]);
        mode.Should().BeGreaterThanOrEqualTo(0.0);
        median.Should().BeGreaterThanOrEqualTo(0.0);
        result.OutputData.Should().ContainKeys("ModeBinIndex", "MedianBinIndex", "PeakBinIndex", "ValleyBinIndex");
    }

    [Fact]
    public async Task ExecuteAsync_DiscreteDistribution_ShouldReturnExactBinStatistics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Channel"] = "Gray",
            ["BinCount"] = 256
        });

        using var image = CreateDiscreteDistributionImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Mean"]).Should().BeApproximately(110.8, 1e-6);
        Convert.ToDouble(result.OutputData["Mode"]).Should().BeApproximately(60.0, 1e-6);
        Convert.ToDouble(result.OutputData["Median"]).Should().BeApproximately(140.0, 1e-6);
        Convert.ToDouble(result.OutputData["Peak"]).Should().BeApproximately(60.0, 1e-6);
        Convert.ToInt32(result.OutputData["ModeBinIndex"]).Should().Be(60);
        Convert.ToInt32(result.OutputData["MedianBinIndex"]).Should().Be(140);
        Convert.ToInt32(result.OutputData["ValleyBinIndex"]).Should().BeGreaterThan(60).And.BeLessThan(140);
        Convert.ToDouble(result.OutputData["BinWidth"]).Should().BeApproximately(1.0, 1e-9);
        Convert.ToDouble(result.OutputData["ModeCount"]).Should().BeApproximately(29.0, 1e-6);
        Convert.ToDouble(result.OutputData["HistogramMass"]).Should().BeApproximately(100.0, 1e-6);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeApproximately(1.0 / Math.Sqrt(12.0), 1e-9);
    }

    [Fact]
    public void ValidateParameters_WithInvalidChannel_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "HSV" });
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithInvalidBinCountOrNegativeRoi_ShouldReturnInvalid()
    {
        var sut = CreateSut();

        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["BinCount"] = 1 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["BinCount"] = 257 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["BinCount"] = 32.5 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["BinCount"] = true })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RoiX"] = -1 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RoiY"] = -1 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RoiW"] = -10 })).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(new Dictionary<string, object> { ["RoiH"] = -10 })).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ExtendedStatisticsAndChartCanvas_ShouldExposeEntropyQuantilesMinMaxAndBgrChart()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Channel"] = "Gray",
            ["BinCount"] = 256
        });

        using var input = CreateDiscreteDistributionImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);

        using var outImage = result.OutputData!["Image"] as ImageWrapper;
        outImage.Should().NotBeNull();
        outImage!.MatReadOnly.Width.Should().Be(512);
        outImage.MatReadOnly.Height.Should().Be(220);
        outImage.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);

        Convert.ToDouble(result.OutputData["Min"]).Should().BeApproximately(10.0, 1e-9);
        Convert.ToDouble(result.OutputData["Max"]).Should().BeApproximately(220.0, 1e-9);
        Convert.ToDouble(result.OutputData["P10"]).Should().BeApproximately(10.0, 1e-9);
        Convert.ToDouble(result.OutputData["P25"]).Should().BeApproximately(60.0, 1e-9);
        Convert.ToDouble(result.OutputData["P75"]).Should().BeApproximately(140.0, 1e-9);
        Convert.ToDouble(result.OutputData["P90"]).Should().BeApproximately(220.0, 1e-9);
        Convert.ToDouble(result.OutputData["Entropy"]).Should().BeGreaterThan(1.9).And.BeLessThanOrEqualTo(2.0);
    }

    [Fact]
    public async Task ExecuteAsync_BgraSubRoiAndConstantImage_ShouldIsolateChannelAndReturnZeroEntropy()
    {
        var sut = CreateSut();

        // 构造 8x8 CV_8UC4 图像，全图默认 B=10,G=20,R=30,A=255，子区域 (2,2,4,4) 设为常值 B=40,G=80,R=200,A=0
        var mat = new Mat(8, 8, MatType.CV_8UC4, new Scalar(10, 20, 30, 255));
        for (var y = 2; y < 6; y++)
        {
            for (var x = 2; x < 6; x++)
            {
                mat.Set(y, x, new Vec4b(40, 80, 200, 0));
            }
        }

        var opRedRoi = CreateOperator(new Dictionary<string, object>
        {
            ["Channel"] = "R",
            ["BinCount"] = 256,
            ["RoiX"] = 2,
            ["RoiY"] = 2,
            ["RoiW"] = 4,
            ["RoiH"] = 4
        });

        using var inputWrapper = new ImageWrapper(mat);
        var result = await sut.ExecuteAsync(opRedRoi, TestHelpers.CreateImageInputs(inputWrapper));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);

        using var outChart = result.OutputData!["Image"] as ImageWrapper;
        outChart.Should().NotBeNull();

        Convert.ToDouble(result.OutputData["Mean"]).Should().BeApproximately(200.0, 1e-9);
        Convert.ToDouble(result.OutputData["StdDev"]).Should().BeApproximately(0.0, 1e-9);
        Convert.ToDouble(result.OutputData["Min"]).Should().BeApproximately(200.0, 1e-9);
        Convert.ToDouble(result.OutputData["Max"]).Should().BeApproximately(200.0, 1e-9);
        Convert.ToDouble(result.OutputData["Entropy"]).Should().Be(0.0);
        Convert.ToInt32(result.OutputData["ValleyBinIndex"]).Should().Be(-1);
        double.IsNaN(Convert.ToDouble(result.OutputData["Valley"])).Should().BeTrue();
    }

    private static HistogramAnalysisOperator CreateSut()
    {
        return new HistogramAnalysisOperator(Substitute.For<ILogger<HistogramAnalysisOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("HistogramAnalysis", OperatorType.HistogramAnalysis, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateGradientImage()
    {
        var mat = new Mat(80, 160, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var v = (byte)(x * 255 / mat.Cols);
                mat.Set(y, x, new Vec3b(v, v, v));
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateDiscreteDistributionImage()
    {
        var values = Enumerable.Repeat((byte)10, 20)
            .Concat(Enumerable.Repeat((byte)60, 29))
            .Concat(Enumerable.Repeat((byte)140, 26))
            .Concat(Enumerable.Repeat((byte)220, 25))
            .ToArray();

        var mat = new Mat(10, 10, MatType.CV_8UC3);
        for (var index = 0; index < values.Length; index++)
        {
            var y = index / 10;
            var x = index % 10;
            var value = values[index];
            mat.Set(y, x, new Vec3b(value, value, value));
        }

        return new ImageWrapper(mat);
    }
}
