using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageSubtractOperatorTests
{
    private readonly ImageSubtractOperator _operator;

    public ImageSubtractOperatorTests()
    {
        _operator = new ImageSubtractOperator(Substitute.For<ILogger<ImageSubtractOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeImageSubtract()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageSubtract);
    }

    [Fact]
    public async Task ExecuteAsync_WithColorImages_ShouldReturnStatistics()
    {
        var op = new Operator("Subtract", OperatorType.ImageSubtract, 0, 0);
        using var image1 = CreateImage(new Scalar(100, 30, 10), 200, 120);
        using var image2 = CreateImage(new Scalar(80, 50, 5), 200, 120);
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("MinDifference");
        result.OutputData.Should().ContainKey("MaxDifference");
        result.OutputData.Should().ContainKey("MeanDifference");
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentSizes_ShouldResizeAndSucceed()
    {
        var op = new Operator("Subtract", OperatorType.ImageSubtract, 0, 0);
        using var image1 = CreateImage(new Scalar(100, 30, 10), 220, 160);
        using var image2 = CreateImage(new Scalar(80, 50, 5), 100, 80);
        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    private static ImageWrapper CreateImage(Scalar color, int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, color);
        return new ImageWrapper(mat);
    }

    [Theory]
    [InlineData("CV_8U", 1, true)]
    [InlineData("CV_8U", 3, true)]
    [InlineData("CV_8U", 4, true)]
    [InlineData("CV_8U", 1, false)]
    [InlineData("CV_16U", 1, true)]
    [InlineData("CV_16U", 3, true)]
    [InlineData("CV_16U", 4, true)]
    [InlineData("CV_16U", 1, false)]
    [InlineData("CV_32F", 1, true)]
    [InlineData("CV_32F", 3, true)]
    [InlineData("CV_32F", 4, true)]
    [InlineData("CV_32F", 1, false)]
    public async Task ExecuteAsync_AcrossSupportedDepthsAndChannels_ShouldPreserveTypeAndAccurateStats(
        string depthName,
        int channels,
        bool absoluteDiff)
    {
        var matType = depthName switch
        {
            "CV_8U" => MatType.MakeType(MatType.CV_8U, channels),
            "CV_16U" => MatType.MakeType(MatType.CV_16U, channels),
            "CV_32F" => MatType.MakeType(MatType.CV_32F, channels),
            _ => throw new ArgumentOutOfRangeException(nameof(depthName))
        };
        var op = CreateOperator(("AbsoluteDiff", absoluteDiff));
        var scale = matType.Depth == MatType.CV_16U ? 500.0 : matType.Depth == MatType.CV_32F ? 0.5 : 1.0;

        using var m1 = new Mat(8, 8, matType, Scalar.All(100.0 * scale));
        using var m2 = new Mat(8, 8, matType, Scalar.All(40.0 * scale));
        using var w1 = new ImageWrapper(m1);
        using var w2 = new ImageWrapper(m2);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = w1,
            ["Image2"] = w2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Type().Should().Be(matType);

        var expected = 60.0 * scale;
        Convert.ToDouble(result.OutputData["MinDifference"]).Should().BeApproximately(expected, 1e-3);
        Convert.ToDouble(result.OutputData["MaxDifference"]).Should().BeApproximately(expected, 1e-3);
        Convert.ToDouble(result.OutputData["MeanDifference"]).Should().BeApproximately(expected, 1e-3);
    }

    [Fact]
    public async Task ExecuteAsync_With16UAnd32FHighDynamicRangeMultiChannel_ShouldPreserveLosslessStatistics()
    {
        // 16U C3: B=1000, G=20000, R=50000 => Y = 0.114*1000 + 0.587*20000 + 0.299*50000 = 26804.0
        using var m16a = new Mat(4, 4, MatType.CV_16UC3, new Scalar(1000, 20000, 50000));
        using var m16b = new Mat(4, 4, MatType.CV_16UC3, Scalar.All(0));
        using var w16a = new ImageWrapper(m16a);
        using var w16b = new ImageWrapper(m16b);

        var res16 = await _operator.ExecuteAsync(
            CreateOperator(("AbsoluteDiff", true)),
            new Dictionary<string, object> { ["Image1"] = w16a, ["Image2"] = w16b });

        res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
        using (res16.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject) { }
        var expected16 = (0.114 * 1000.0) + (0.587 * 20000.0) + (0.299 * 50000.0);
        Convert.ToDouble(res16.OutputData["MeanDifference"]).Should().BeApproximately(expected16, 1e-4);

        // 32F C3: B=1000.25, G=2000.5, R=3000.75
        using var m32a = new Mat(4, 4, MatType.CV_32FC3, new Scalar(1000.25, 2000.5, 3000.75));
        using var m32b = new Mat(4, 4, MatType.CV_32FC3, Scalar.All(0));
        using var w32a = new ImageWrapper(m32a);
        using var w32b = new ImageWrapper(m32b);

        var res32 = await _operator.ExecuteAsync(
            CreateOperator(("AbsoluteDiff", false)),
            new Dictionary<string, object> { ["Image1"] = w32a, ["Image2"] = w32b });

        res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
        using (res32.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject) { }
        var expected32 = (0.114 * 1000.25) + (0.587 * 2000.5) + (0.299 * 3000.75);
        Convert.ToDouble(res32.OutputData["MeanDifference"]).Should().BeApproximately(expected32, 1e-3);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloat32Input_ShouldFailClosed(float badValue)
    {
        using var m1 = new Mat(4, 4, MatType.CV_32FC1, Scalar.All(badValue));
        using var m2 = new Mat(4, 4, MatType.CV_32FC1, Scalar.All(1.0));
        using var w1 = new ImageWrapper(m1);
        using var w2 = new ImageWrapper(m2);

        var result = await _operator.ExecuteAsync(
            CreateOperator(("AbsoluteDiff", true)),
            new Dictionary<string, object> { ["Image1"] = w1, ["Image2"] = w2 });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(ImageSubtractCore.FailureCodeNonFiniteInput);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_WithFloat32SubtractionOverflow_ShouldFailClosed(bool absoluteDiff)
    {
        using var m1 = new Mat(4, 4, MatType.CV_32FC1, Scalar.All(3.0e38));
        using var m2 = new Mat(4, 4, MatType.CV_32FC1, Scalar.All(-3.0e38));
        using var w1 = new ImageWrapper(m1);
        using var w2 = new ImageWrapper(m2);

        var result = await _operator.ExecuteAsync(
            CreateOperator(("AbsoluteDiff", absoluteDiff)),
            new Dictionary<string, object> { ["Image1"] = w1, ["Image2"] = w2 });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(ImageSubtractCore.FailureCodeNonFiniteOutput);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercasePortKeys_ShouldNormalizeInPlaceAndSucceed()
    {
        using var w1 = CreateImage(new Scalar(100, 100, 100), 16, 16);
        using var w2 = CreateImage(new Scalar(40, 40, 40), 16, 16);
        var inputs = new Dictionary<string, object>
        {
            ["image1"] = w1,
            ["image2"] = w2
        };

        var result = await _operator.ExecuteAsync(CreateOperator(("AbsoluteDiff", true)), inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using (result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject) { }
        inputs.Should().ContainKey("Image1").And.ContainKey("Image2");
        inputs.Should().NotContainKey("image1").And.NotContainKey("image2");
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("Subtract", OperatorType.ImageSubtract, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
