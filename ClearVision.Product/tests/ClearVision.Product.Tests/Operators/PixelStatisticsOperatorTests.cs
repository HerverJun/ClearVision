using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Nightly, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint6_Phase3")]
public class PixelStatisticsOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBePixelStatistics()
    {
        CreateSut().OperatorType.Should().Be(OperatorType.PixelStatistics);
    }

    [Fact]
    public async Task ExecuteAsync_ConstantImage_ShouldReturnExpectedMean()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using var image = CreateConstantImage(100);
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Mean"]).Should().BeApproximately(100.0, 1e-3);
        Convert.ToDouble(result.OutputData["Min"]).Should().BeApproximately(100.0, 1e-3);
        Convert.ToDouble(result.OutputData["Max"]).Should().BeApproximately(100.0, 1e-3);
        Convert.ToDouble(result.OutputData["StdError"]).Should().BeApproximately(0.0, 1e-9);
        Convert.ToDouble(result.OutputData["MedianAbsoluteDeviation"]).Should().BeApproximately(0.0, 1e-9);
    }

    [Fact]
    public async Task ExecuteAsync_ChannelAll_ShouldFlattenChannelsAndExposePerChannelStats()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "All" });

        using var mat = new Mat(1, 2, MatType.CV_8UC3);
        mat.Set(0, 0, new Vec3b(10, 20, 30));
        mat.Set(0, 1, new Vec3b(40, 50, 60));

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Mean"]).Should().BeApproximately(35.0, 1e-3);
        result.OutputData["AggregationMode"].Should().Be("FlattenedChannels");

        var channelStats = result.OutputData["ChannelStats"]
            .Should()
            .BeOfType<Dictionary<string, object>>()
            .Subject;

        Convert.ToDouble(((Dictionary<string, object>)channelStats["B"])["Mean"]).Should().BeApproximately(25.0, 1e-3);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["G"])["Mean"]).Should().BeApproximately(35.0, 1e-3);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["R"])["Mean"]).Should().BeApproximately(45.0, 1e-3);
    }

    [Fact]
    public async Task ExecuteAsync_FloatImage_ShouldComputeExactMedian()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using var mat = new Mat(1, 4, MatType.CV_32FC1);
        mat.Set(0, 0, 0.1f);
        mat.Set(0, 1, 0.2f);
        mat.Set(0, 2, 1.7f);
        mat.Set(0, 3, 5.0f);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Median"]).Should().BeApproximately(0.95, 1e-6);
        Convert.ToDouble(result.OutputData["Max"]).Should().BeApproximately(5.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_FloatChannelAll_ShouldFlattenChannelsWithExactRobustStats()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "All" });

        using var mat = new Mat(1, 2, MatType.CV_32FC3);
        mat.Set(0, 0, new Vec3f(1.0f, 10.0f, 100.0f));
        mat.Set(0, 1, new Vec3f(3.0f, 20.0f, 200.0f));

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["AggregationMode"].Should().Be("FlattenedChannels");
        Convert.ToDouble(result.OutputData["Mean"]).Should().BeApproximately(334.0 / 6.0, 1e-6);
        Convert.ToDouble(result.OutputData["Median"]).Should().BeApproximately(15.0, 1e-6);
        Convert.ToDouble(result.OutputData["MedianAbsoluteDeviation"]).Should().BeApproximately(13.0, 1e-6);
        Convert.ToInt32(result.OutputData["SampleCount"]).Should().Be(6);

        var channelStats = result.OutputData["ChannelStats"]
            .Should()
            .BeOfType<Dictionary<string, object>>()
            .Subject;

        Convert.ToDouble(((Dictionary<string, object>)channelStats["B"])["Mean"]).Should().BeApproximately(2.0, 1e-6);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["G"])["Mean"]).Should().BeApproximately(15.0, 1e-6);
        Convert.ToDouble(((Dictionary<string, object>)channelStats["R"])["Mean"]).Should().BeApproximately(150.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_WithMask_ShouldReturnAnalyticStatsAndUncertainty()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using var mat = new Mat(2, 2, MatType.CV_32FC1);
        mat.Set(0, 0, 2.0f);
        mat.Set(0, 1, 4.0f);
        mat.Set(1, 0, 6.0f);
        mat.Set(1, 1, 8.0f);

        using var maskMat = new Mat(2, 2, MatType.CV_8UC1, Scalar.Black);
        maskMat.Set(0, 0, (byte)255);
        maskMat.Set(1, 0, (byte)255);
        maskMat.Set(1, 1, (byte)255);

        var inputs = TestHelpers.CreateImageInputs(new ImageWrapper(mat));
        inputs["Mask"] = new ImageWrapper(maskMat);

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Mean"]).Should().BeApproximately(16.0 / 3.0, 1e-6);
        Convert.ToDouble(result.OutputData["Median"]).Should().BeApproximately(6.0, 1e-6);
        Convert.ToDouble(result.OutputData["Range"]).Should().BeApproximately(6.0, 1e-6);
        Convert.ToDouble(result.OutputData["MedianAbsoluteDeviation"]).Should().BeApproximately(2.0, 1e-6);
        Convert.ToDouble(result.OutputData["StdDev"]).Should().BeApproximately(Math.Sqrt(56.0 / 9.0), 1e-6);
        Convert.ToDouble(result.OutputData["StdError"]).Should().BeApproximately(Math.Sqrt(56.0 / 27.0), 1e-6);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeApproximately(Math.Sqrt(56.0 / 27.0), 1e-6);
        Convert.ToInt32(result.OutputData["NonZeroCount"]).Should().Be(3);
        Convert.ToInt32(result.OutputData["SampleCount"]).Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithMask_ShouldNotDisposeBorrowedMaskImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        var mat = new Mat(2, 2, MatType.CV_8UC1, new Scalar(10));
        var maskMat = new Mat(2, 2, MatType.CV_8UC1, Scalar.White);
        using var image = new ImageWrapper(mat);
        using var mask = new ImageWrapper(maskMat);

        var inputs = TestHelpers.CreateImageInputs(image.AddRef());
        inputs["Mask"] = mask.AddRef();

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var borrowedMask = mask.GetMat();
        borrowedMask.IsDisposed.Should().BeFalse();
        borrowedMask.Width.Should().Be(2);
        borrowedMask.Height.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_RoiAndMismatchedMask_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Channel"] = "Gray",
            ["RoiX"] = 10,
            ["RoiY"] = 10,
            ["RoiW"] = 20,
            ["RoiH"] = 20
        });

        using var image = CreateConstantImage(100);
        using var mask = new ImageWrapper(new Mat(8, 8, MatType.CV_8UC1, Scalar.White));
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Mask"] = mask;

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Mask");
    }

    [Fact]
    public void ValidateParameters_WithInvalidChannel_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "LAB" });
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_HighMeanLowVariance64FAnd32S_ShouldPreservePrecisionWithoutCatastrophicCancellation()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using var mat64F = new Mat(1, 2, MatType.CV_64FC1);
        mat64F.Set(0, 0, 1e8 - 0.01);
        mat64F.Set(0, 1, 1e8 + 0.01);
        var result64F = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat64F)));

        result64F.IsSuccess.Should().BeTrue(result64F.ErrorMessage);
        Convert.ToDouble(result64F.OutputData!["Mean"]).Should().BeApproximately(1e8, 1e-6);
        Convert.ToDouble(result64F.OutputData["StdDev"]).Should().BeApproximately(0.01, 1e-6);
        Convert.ToDouble(result64F.OutputData["MedianAbsoluteDeviation"]).Should().BeApproximately(0.01, 1e-6);

        using var mat32S = new Mat(1, 3, MatType.CV_32SC1);
        mat32S.Set(0, 0, 999_999_999);
        mat32S.Set(0, 1, 1_000_000_000);
        mat32S.Set(0, 2, 1_000_000_001);
        var result32S = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat32S)));

        result32S.IsSuccess.Should().BeTrue(result32S.ErrorMessage);
        Convert.ToDouble(result32S.OutputData!["Mean"]).Should().BeApproximately(1_000_000_000.0, 1e-9);
        Convert.ToDouble(result32S.OutputData["StdDev"]).Should().BeApproximately(Math.Sqrt(2.0 / 3.0), 1e-12);
    }

    [Fact]
    public async Task ExecuteAsync_NonFiniteFloatAndDoubleInputs_ShouldFailClosedWithNonFiniteDiagnostic()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using var nan32F = new Mat(2, 2, MatType.CV_32FC1, new Scalar(1.0));
        nan32F.Set(0, 1, float.NaN);
        var nanRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(nan32F)));
        nanRes.IsSuccess.Should().BeFalse();
        nanRes.ErrorMessage.Should().Contain("NONFINITE");

        using var inf64F = new Mat(2, 2, MatType.CV_64FC1, new Scalar(2.0));
        inf64F.Set(1, 0, double.NegativeInfinity);
        var infRes = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(inf64F)));
        infRes.IsSuccess.Should().BeFalse();
        infRes.ErrorMessage.Should().Contain("NONFINITE");
    }

    [Fact]
    public async Task ExecuteAsync_OutOfBoundsRoiOrInvalidParameterValues_ShouldFailClosed()
    {
        var sut = CreateSut();

        var invalidCases = new[]
        {
            new Dictionary<string, object> { ["Channel"] = "Gray", ["RoiX"] = 80, ["RoiY"] = 0, ["RoiW"] = 0, ["RoiH"] = 0 },
            new Dictionary<string, object> { ["Channel"] = "Gray", ["RoiX"] = 70, ["RoiY"] = 10, ["RoiW"] = 15, ["RoiH"] = 10 },
            new Dictionary<string, object> { ["Channel"] = "Gray", ["RoiX"] = 10, ["RoiY"] = 50, ["RoiW"] = 10, ["RoiH"] = 15 },
            new Dictionary<string, object> { ["Channel"] = "Gray", ["RoiX"] = -1 },
            new Dictionary<string, object> { ["Channel"] = "Gray", ["RoiW"] = "1,000" },
            new Dictionary<string, object> { ["Channel"] = "Gray", ["RoiH"] = true }
        };

        foreach (var parameters in invalidCases)
        {
            using var image = CreateConstantImage(64);
            var op = CreateOperator(parameters);
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
            res.IsSuccess.Should().BeFalse();
        }
    }

    [Fact]
    public async Task ExecuteAsync_SubRoiWithBoundaryZeroExtent_RoiMask_AllZeroMask_And16UChannelExtraction_ShouldMatchContract()
    {
        var sut = CreateSut();

        // 4x3 CV_16UC3，ROI 从 (1, 1) 延伸至右下边界 (3x2)，配合 ROI 尺寸掩码提取 R 通道
        using var mat16U = new Mat(3, 4, MatType.CV_16UC3, new Scalar(10, 20, 30));
        mat16U.Set(1, 1, new Vec3w(100, 200, 1000));
        mat16U.Set(1, 2, new Vec3w(100, 200, 2000));
        mat16U.Set(2, 3, new Vec3w(100, 200, 3000));

        using var roiMask = new Mat(2, 3, MatType.CV_8UC1, Scalar.Black);
        roiMask.Set(0, 0, (byte)255); // -> (1, 1) R=1000
        roiMask.Set(0, 1, (byte)1);   // == 1 阈值规则下应被排除
        roiMask.Set(1, 2, (byte)255); // -> (2, 3) R=3000

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Channel"] = "R",
            ["RoiX"] = 1,
            ["RoiY"] = 1,
            ["RoiW"] = 0,
            ["RoiH"] = 0
        });

        var inputs = TestHelpers.CreateImageInputs(new ImageWrapper(mat16U));
        inputs["Mask"] = new ImageWrapper(roiMask);

        var result = await sut.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["SelectedChannel"].Should().Be("R");
        ((string[])result.OutputData["ChannelsAnalyzed"]).Should().Equal("R");
        result.OutputData["AggregationMode"].Should().Be("SingleChannel");
        result.OutputData.Should().NotContainKey("ChannelStats");
        Convert.ToDouble(result.OutputData["Mean"]).Should().BeApproximately(2000.0, 1e-9);
        Convert.ToDouble(result.OutputData["StdDev"]).Should().BeApproximately(1000.0, 1e-9);
        Convert.ToInt32(result.OutputData["SampleCount"]).Should().Be(2);

        // 全零掩码：SampleCount == 0 时返回全 0 摘要
        using var allZeroMask = new Mat(2, 3, MatType.CV_8UC1, Scalar.Black);
        var zeroInputs = TestHelpers.CreateImageInputs(new ImageWrapper(mat16U.Clone()));
        zeroInputs["Mask"] = new ImageWrapper(allZeroMask);
        var zeroResult = await sut.ExecuteAsync(op, zeroInputs);
        zeroResult.IsSuccess.Should().BeTrue(zeroResult.ErrorMessage);
        Convert.ToInt32(zeroResult.OutputData!["SampleCount"]).Should().Be(0);
        Convert.ToInt32(zeroResult.OutputData["NonZeroCount"]).Should().Be(0);
        Convert.ToDouble(zeroResult.OutputData["Mean"]).Should().Be(0.0);
        Convert.ToDouble(zeroResult.OutputData["StdDev"]).Should().Be(0.0);
    }

    [Fact]
    public async Task ExecuteAsync_64FOppositeSignAndSameSignExtremeValues_ShouldReturnFiniteMedianMadAndStdDev()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using (var oppMat = new Mat(1, 2, MatType.CV_64FC1))
        {
            oppMat.Set(0, 0, -1e308);
            oppMat.Set(0, 1, 1e308);

            var oppResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(oppMat.Clone())));
            oppResult.IsSuccess.Should().BeTrue(oppResult.ErrorMessage);
            Convert.ToDouble(oppResult.OutputData!["Mean"]).Should().Be(0.0);
            Convert.ToDouble(oppResult.OutputData["Median"]).Should().Be(0.0);
            Convert.ToDouble(oppResult.OutputData["MedianAbsoluteDeviation"]).Should().Be(1e308);
            Convert.ToDouble(oppResult.OutputData["StdDev"]).Should().Be(1e308);
            double.IsFinite(Convert.ToDouble(oppResult.OutputData["Range"])).Should().BeTrue();
            Convert.ToDouble(oppResult.OutputData["Range"]).Should().Be(double.MaxValue);
            double.IsFinite(Convert.ToDouble(oppResult.OutputData["StdError"])).Should().BeTrue();
            double.IsFinite(Convert.ToDouble(oppResult.OutputData["Confidence"])).Should().BeTrue();
        }

        using (var sameMat = new Mat(1, 2, MatType.CV_64FC1))
        {
            sameMat.Set(0, 0, 1e308);
            sameMat.Set(0, 1, 1.6e308);

            var sameResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(sameMat.Clone())));
            sameResult.IsSuccess.Should().BeTrue(sameResult.ErrorMessage);
            Convert.ToDouble(sameResult.OutputData!["Median"]).Should().BeApproximately(1.3e308, 1e293);
            Convert.ToDouble(sameResult.OutputData["MedianAbsoluteDeviation"]).Should().BeApproximately(0.3e308, 1e293);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseMaskKey_ShouldApplyMaskAndRejectConflictingCasing()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["Channel"] = "Gray" });

        using var src = new Mat(2, 2, MatType.CV_8UC1);
        src.Set(0, 0, (byte)10);
        src.Set(0, 1, (byte)10);
        src.Set(1, 0, (byte)200);
        src.Set(1, 1, (byte)200);

        using var mask = new Mat(2, 2, MatType.CV_8UC1, Scalar.Black);
        mask.Set(1, 0, (byte)255);
        mask.Set(1, 1, (byte)255);

        var inputs = TestHelpers.CreateImageInputs(new ImageWrapper(src.Clone()));
        inputs["mask"] = new ImageWrapper(mask.Clone());
        var result = await sut.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["SampleCount"]).Should().Be(2);
        Convert.ToDouble(result.OutputData["Mean"]).Should().BeApproximately(200.0, 1e-9);

        var conflictInputs = TestHelpers.CreateImageInputs(new ImageWrapper(src.Clone()));
        conflictInputs["Mask"] = new ImageWrapper(mask.Clone());
        conflictInputs["mask"] = new ImageWrapper(mask.Clone());
        var conflictResult = await sut.ExecuteAsync(op, conflictInputs);
        conflictResult.IsSuccess.Should().BeFalse();
        conflictResult.ErrorMessage.Should().ContainEquivalentOf("conflict");
    }

    private static PixelStatisticsOperator CreateSut()
    {
        return new PixelStatisticsOperator(Substitute.For<ILogger<PixelStatisticsOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("PixelStatistics", OperatorType.PixelStatistics, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateConstantImage(byte value)
    {
        var mat = new Mat(60, 80, MatType.CV_8UC3, new Scalar(value, value, value));
        return new ImageWrapper(mat);
    }
}
