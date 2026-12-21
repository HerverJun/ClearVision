using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionOpeningOperatorTests
{
    private readonly RegionOpeningOperator _sut = new(Substitute.For<ILogger<RegionOpeningOperator>>());

    [Fact]
    public async Task ExecuteAsync_WithoutReferenceImage_ShouldDenoiseAndReturnExpectedKeys()
    {
        var region = CreateNoisyRectangleRegion();
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "OriginalArea", "Area", "AreaChange", "ProcessingTimeMs", "Kernel");

            var opened = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            opened.Area.Should().BeLessThan(region.Area);
            opened.ContainsPoint(5, 5).Should().BeFalse();
            opened.ContainsPoint(20, 20).Should().BeTrue();
            result.OutputData["OriginalArea"].Should().Be(region.Area);
            result.OutputData["Area"].Should().Be(opened.Area);
            result.OutputData["AreaChange"].Should().Be(opened.Area - region.Area);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithSupportedReferenceImages_ShouldReturnBgr8Visualization()
    {
        var region = CreateRectangle(10, 10, 20, 20);
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);

        using var bgr8 = new Mat(60, 60, MatType.CV_8UC3, new Scalar(20, 40, 60));
        using var gray16 = new Mat(60, 60, MatType.CV_16UC1, new Scalar(1000));
        using var bgra32f = new Mat(60, 60, MatType.CV_32FC4, new Scalar(0.2, 0.3, 0.4, 1.0));

        foreach (var mat in new[] { bgr8, gray16, bgra32f })
        {
            using var wrapper = new ImageWrapper(mat.Clone());
            var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = wrapper
            });
            try
            {
                result.IsSuccess.Should().BeTrue();
                var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                outImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
                outImage.GetMat().Width.Should().Be(60);
                outImage.GetMat().Height.Should().Be(60);
            }
            finally
            {
                DisposeOutputImage(result.OutputData);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPartiallyOutOfBoundsRegion_ShouldClipAndRenderVisiblePart()
    {
        var region = CreateRectangle(-4, 10, 14, 12);
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        using var background = new Mat(40, 40, MatType.CV_8UC3, Scalar.Black);
        using var wrapper = new ImageWrapper(background.Clone());

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var pixel = outImage.GetMat().At<Vec3b>(15, 2);
            pixel.Item1.Should().BeGreaterThan(0); // Green channel blended inside viewport
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatReferenceImage_ShouldFailClosed()
    {
        var region = CreateRectangle(5, 5, 10, 10);
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        using var mat = new Mat(30, 30, MatType.CV_32FC1, Scalar.All(0.5));
        mat.Set(5, 5, float.NaN);
        using var wrapper = new ImageWrapper(mat.Clone());

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(RegionOpeningCore.FailureCodeNonFiniteInput);
    }

    [Theory]
    [InlineData("CV_8SC1")]
    [InlineData("CV_8UC2")]
    public async Task ExecuteAsync_WithUnsupportedReferenceImageContract_ShouldFailClosed(string matTypeName)
    {
        var region = CreateRectangle(5, 5, 10, 10);
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        var matType = matTypeName == "CV_8SC1" ? MatType.CV_8SC1 : MatType.CV_8UC2;
        using var mat = new Mat(30, 30, matType, Scalar.All(0));
        using var wrapper = new ImageWrapper(mat.Clone());

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutRegion_ShouldFailClosed()
    {
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region");
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyRegion_ShouldReturnStableEmptyOutput()
    {
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = new Region() });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "Area", "Message");
            ((Region)result.OutputData!["Region"]).IsEmpty.Should().BeTrue();
            result.OutputData["Area"].Should().Be(0);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercasePorts_ShouldNormalizeAndSucceed()
    {
        var region = CreateRectangle(8, 8, 12, 12);
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        var inputs = new Dictionary<string, object> { ["region"] = region };

        var result = await _sut.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue();
            inputs.Should().ContainKey("Region");
            inputs.Should().NotContainKey("region");
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    private static Region CreateRectangle(int x, int y, int width, int height)
    {
        var runs = new List<RunLength>(height);
        for (int row = y; row < y + height; row++)
        {
            runs.Add(new RunLength(row, x, x + width - 1));
        }
        return new Region(runs);
    }

    private static Region CreateNoisyRectangleRegion()
    {
        var runs = new List<RunLength>();
        runs.Add(new RunLength(5, 5, 5)); // isolated noise pixel
        for (int row = 15; row < 30; row++)
        {
            runs.Add(new RunLength(row, 15, 30));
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
        var sut = new RegionOpeningOperator(Substitute.For<ILogger<RegionOpeningOperator>>());
        var op = new Operator("RegionOpeningOperator", OperatorType.RegionOpening, 0, 0);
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
