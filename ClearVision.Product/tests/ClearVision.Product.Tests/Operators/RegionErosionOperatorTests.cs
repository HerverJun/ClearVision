using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class RegionErosionOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_WithoutReferenceImage_ShouldErodeAndReturnExpectedKeys()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var region = CreateRectangleRegion(10, 10, 20, 16);
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().NotBeNull();
            var eroded = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            eroded.Area.Should().Be(18 * 14);
            result.OutputData["OriginalArea"].Should().Be(region.Area);
            result.OutputData["Area"].Should().Be(eroded.Area);
            result.OutputData["AreaReduction"].Should().Be(region.Area - eroded.Area);
            result.OutputData.Should().ContainKeys("ReductionRatio", "Iterations", "Kernel", "ProcessingTimeMs", "Image");
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithSupportedReferenceImages_ShouldOverlayBgr8Visualization()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var region = CreateRectangleRegion(5, 5, 16, 16);
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);

        using var img8uc3 = new Mat(40, 40, MatType.CV_8UC3, new Scalar(20, 20, 20));
        using var img16uc1 = new Mat(40, 40, MatType.CV_16UC1, new Scalar(1000));
        using var img32fc4 = new Mat(40, 40, MatType.CV_32FC4, new Scalar(0.2, 0.3, 0.4, 1.0));

        foreach (var mat in new[] { img8uc3, img16uc1, img32fc4 })
        {
            using var wrapper = new ImageWrapper(mat.Clone());
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = wrapper
            });

            try
            {
                result.IsSuccess.Should().BeTrue();
                var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
                outImg.GetMat().Width.Should().Be(40);
                outImg.GetMat().Height.Should().Be(40);
            }
            finally
            {
                DisposeOutputImage(result.OutputData);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPartiallyOutOfBoundsRegion_ShouldClipAndRenderOverlay()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var region = CreateRectangleRegion(-5, -5, 20, 20);
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        using var bg = new Mat(30, 30, MatType.CV_8UC3, Scalar.Black);
        using var wrapper = new ImageWrapper(bg.Clone());

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });

        try
        {
            result.IsSuccess.Should().BeTrue();
            var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var pixel = outImg.GetMat().At<Vec3b>(5, 5);
            pixel.Item1.Should().BeGreaterThan(0); // Green channel from eroded overlay
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteCv32FReferenceImage_ShouldFailClosed()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var region = CreateRectangleRegion(2, 2, 10, 10);
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        using var nanMat = new Mat(20, 20, MatType.CV_32FC1, new Scalar(0.5f));
        nanMat.Set(5, 5, float.NaN);
        using var wrapper = new ImageWrapper(nanMat.Clone());

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(RegionErosionCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedImageDepthOrChannels_ShouldFailClosed()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var region = CreateRectangleRegion(2, 2, 10, 10);
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);

        using var cv8sc1 = new Mat(20, 20, MatType.CV_8SC1, Scalar.All(0));
        using var w8sc1 = new ImageWrapper(cv8sc1.Clone());
        var r1 = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region, ["Image"] = w8sc1 });
        r1.IsSuccess.Should().BeFalse();

        using var cv8uc2 = new Mat(20, 20, MatType.CV_8UC2, Scalar.All(0));
        using var w8uc2 = new ImageWrapper(cv8uc2.Clone());
        var r2 = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region, ["Image"] = w8uc2 });
        r2.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingRegionEmptyRegionAndLowercasePorts_ShouldBehaveCorrectly()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);

        var missing = await sut.ExecuteAsync(op, new Dictionary<string, object>());
        missing.IsSuccess.Should().BeFalse();

        var emptyResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = new Region() });
        try
        {
            emptyResult.IsSuccess.Should().BeTrue();
            emptyResult.OutputData!["Area"].Should().Be(0);
            emptyResult.OutputData.Should().ContainKey("Message");
        }
        finally
        {
            DisposeOutputImage(emptyResult.OutputData);
        }

        var lowercaseInputs = new Dictionary<string, object> { ["region"] = CreateRectangleRegion(4, 4, 10, 10) };
        var lowerResult = await sut.ExecuteAsync(op, lowercaseInputs);
        try
        {
            lowerResult.IsSuccess.Should().BeTrue();
            lowercaseInputs.Should().ContainKey("Region").And.NotContainKey("region");
        }
        finally
        {
            DisposeOutputImage(lowerResult.OutputData);
        }
    }

    private static Region CreateRectangleRegion(int x, int y, int width, int height)
    {
        var runs = new List<RunLength>(height);
        for (int row = y; row < y + height; row++)
        {
            runs.Add(new RunLength(row, x, x + width - 1));
        }

        return new Region(runs);
    }

    private static void DisposeOutputImage(Dictionary<string, object>? outputData)
    {
        if (outputData?.TryGetValue("Image", out var image) == true && image is ImageWrapper wrapper)
        {
            wrapper.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16SC3And64FC4ReferenceImages_ShouldRenderBgr8CanvasWithoutCvtColorFailure()
    {
        var sut = new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>());
        var op = new Operator("RegionErosionOperator", OperatorType.RegionErosion, 0, 0);
        var region = new Region(new[]
        {
            new RunLength(6, 6, 14),
            new RunLength(7, 6, 14),
            new RunLength(8, 6, 14),
            new RunLength(9, 6, 14),
            new RunLength(10, 6, 14)
        });

        foreach (var matType in new[] { MatType.CV_16SC3, MatType.CV_64FC4 })
        {
            using var bg = new Mat(24, 24, matType, new Scalar(100, 200, 300, 1));
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = new ImageWrapper(bg.Clone())
            });
            try
            {
                result.IsSuccess.Should().BeTrue($"{matType}: {result.ErrorMessage}");
                var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
            }
            finally
            {
                if (result.OutputData?.TryGetValue("Image", out var img) == true && img is ImageWrapper w)
                {
                    w.Dispose();
                }
            }
        }
    }
}
