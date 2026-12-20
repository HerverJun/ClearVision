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
public class RegionDilationOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_WithoutReferenceImage_ShouldDilateAndPreserveOutputKeys()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var region = new Region(
        [
            new RunLength(20, 20, 22),
            new RunLength(21, 20, 22),
            new RunLength(22, 20, 22)
        ]);
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", 3, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Rectangle", "string"));
        op.Parameters.Add(TestHelpers.CreateParameter("Iterations", 1, "int"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region });
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var data = result.OutputData!;
            data.Should().ContainKeys("Region", "Image", "OriginalArea", "Area", "AreaIncrease", "IncreaseRatio", "Iterations", "Kernel", "ProcessingTimeMs");

            var dilated = data["Region"].Should().BeOfType<Region>().Subject;
            dilated.Area.Should().Be(25);
            data["OriginalArea"].Should().Be(9);
            data["Area"].Should().Be(25);
            data["AreaIncrease"].Should().Be(16);
            data["Iterations"].Should().Be(1);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Theory]
    [InlineData("8UC3")]
    [InlineData("16UC1")]
    [InlineData("32FC4")]
    public async Task ExecuteAsync_WithSupportedReferenceImage_ShouldRenderBgr8Visualization(string layout)
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var region = new Region([new RunLength(10, 10, 15), new RunLength(11, 10, 15)]);
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);

        using var bg = layout switch
        {
            "8UC3" => new Mat(40, 40, MatType.CV_8UC3, new Scalar(10, 20, 30)),
            "16UC1" => new Mat(40, 40, MatType.CV_16UC1, Scalar.All(12000)),
            "32FC4" => new Mat(40, 40, MatType.CV_32FC4, new Scalar(0.2, 0.4, 0.6, 1.0)),
            _ => throw new ArgumentOutOfRangeException(nameof(layout))
        };

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = new ImageWrapper(bg.Clone())
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var img = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            img.GetMat().Type().Should().Be(MatType.CV_8UC3);
            img.GetMat().Width.Should().Be(40);
            img.GetMat().Height.Should().Be(40);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithOutOfBoundsRegionAndReferenceImage_ShouldClipSafely()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var region = new Region([new RunLength(-2, -3, 5), new RunLength(0, 18, 25)]);
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        using var bg = new Mat(20, 20, MatType.CV_8UC3, Scalar.Black);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = new ImageWrapper(bg.Clone())
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var dilated = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            dilated.Area.Should().BeGreaterThan(region.Area);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32ReferenceImage_ShouldFailClosed()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var region = new Region([new RunLength(5, 5, 8)]);
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        using var bg = new Mat(20, 20, MatType.CV_32FC1, Scalar.All(0.5));
        bg.Set(2, 3, float.NaN);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = new ImageWrapper(bg.Clone())
        });

        try
        {
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Theory]
    [InlineData("8SC1")]
    [InlineData("8UC2")]
    public async Task ExecuteAsync_WithUnsupportedReferenceImageContract_ShouldFailClosed(string layout)
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var region = new Region([new RunLength(5, 5, 8)]);
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        using var bg = layout == "8SC1"
            ? new Mat(20, 20, MatType.CV_8SC1, Scalar.All(10))
            : new Mat(20, 20, MatType.CV_8UC2, Scalar.All(10));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = new ImageWrapper(bg.Clone())
        });

        try
        {
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().MatchRegex("IMAGE_(DEPTH|CHANNELS)_UNSUPPORTED");
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingRegion_ShouldFailClosed()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region");
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyRegion_ShouldReturnStableEmptyOutput()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = new Region() });
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var dilated = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            dilated.IsEmpty.Should().BeTrue();
            result.OutputData["Area"].Should().Be(0);
            result.OutputData["Message"].Should().Be("Input region is empty");
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercasePortKeys_ShouldNormalizeAndSucceed()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        using var bg = new Mat(30, 30, MatType.CV_8UC3, Scalar.Black);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["region"] = new Region([new RunLength(10, 10, 12)]),
            ["image"] = new ImageWrapper(bg.Clone())
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var dilated = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            dilated.Area.Should().Be(15);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    private static void DisposeOutputImage(Dictionary<string, object>? outputData)
    {
        if (outputData?.TryGetValue("Image", out var image) == true && image is ImageWrapper imageWrapper)
        {
            imageWrapper.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16SC3And64FC4ReferenceImages_ShouldRenderBgr8CanvasWithoutCvtColorFailure()
    {
        var sut = new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>());
        var op = new Operator("RegionDilationOperator", OperatorType.RegionDilation, 0, 0);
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
