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
public class RegionSkeletonOperatorTests
{
    private static RegionSkeletonOperator CreateSut() =>
        new(Substitute.For<ILogger<RegionSkeletonOperator>>());

    private static Region CreateThickCrossRegion()
    {
        var pixels = new HashSet<(int X, int Y)>();
        for (var y = 12; y < 62; y++)
            for (var x = 34; x < 46; x++)
                pixels.Add((x, y));
        for (var y = 30; y < 42; y++)
            for (var x = 18; x < 62; x++)
                pixels.Add((x, y));

        var runs = new List<RunLength>();
        foreach (var g in pixels.GroupBy(p => p.Y).OrderBy(g => g.Key))
        {
            var xs = g.Select(p => p.X).OrderBy(x => x).ToArray();
            var start = xs[0];
            var prev = xs[0];
            for (var i = 1; i < xs.Length; i++)
            {
                if (xs[i] == prev + 1)
                {
                    prev = xs[i];
                    continue;
                }
                runs.Add(new RunLength(g.Key, start, prev));
                start = xs[i];
                prev = xs[i];
            }
            runs.Add(new RunLength(g.Key, start, prev));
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
    public async Task ExecuteAsync_WithoutReferenceImage_ShouldReturnSkeletonAndStandaloneCanvas()
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        var region = CreateThickCrossRegion();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var data = result.OutputData!;
            var skeleton = data["Region"].Should().BeOfType<Region>().Subject;
            skeleton.Area.Should().BeGreaterThan(0).And.BeLessThan(region.Area);
            data["SkeletonLength"].Should().Be(skeleton.Area);
            data["OriginalArea"].Should().Be(region.Area);
            data["Algorithm"].Should().Be("Zhang-Suen");
            data["Connectivity"].Should().Be(8);
            data["PreserveTopology"].Should().Be(true);
            data["ReductionRatio"].Should().BeOfType<double>().Which.Should().BeGreaterThan(0.0);
            data["BranchPoints"].Should().BeOfType<int>().Which.Should().BeGreaterThan(0);
            data.Should().ContainKey("ProcessingTimeMs");

            var vis = data["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Theory]
    [InlineData("CV_8UC3")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_32FC4")]
    public async Task ExecuteAsync_WithSupportedReferenceImage_ShouldOverlayBgr8Canvas(string layout)
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        var region = CreateThickCrossRegion();

        var matType = layout switch
        {
            "CV_8UC3" => MatType.CV_8UC3,
            "CV_16UC1" => MatType.CV_16UC1,
            "CV_32FC4" => MatType.CV_32FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(layout))
        };

        using var bg = new Mat(80, 80, matType, Scalar.All(20));
        var result = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = new ImageWrapper(bg.Clone())
            });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
            vis.GetMat().Rows.Should().Be(80);
            vis.GetMat().Cols.Should().Be(80);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPartiallyOutOfBoundsRegionOnSmallImage_ShouldClipSafely()
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        var region = new Region([new RunLength(10, -15, 50)]);
        using var bg = new Mat(30, 30, MatType.CV_8UC3, Scalar.Black);

        var result = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = new ImageWrapper(bg.Clone())
            });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var mat = vis.GetMat();
            mat.Type().Should().Be(MatType.CV_8UC3);
            // Clipped run covers x=[0..29] on y=10
            var midPixel = mat.At<Vec3b>(10, 15);
            midPixel.Item1.Should().BeGreaterThan(0);
            midPixel.Item2.Should().BeGreaterThan(0);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNaNFloatReferenceImage_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        var region = new Region([new RunLength(5, 5, 15)]);
        using var bg = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.5));
        bg.Set(3, 3, float.NaN);

        var result = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = new ImageWrapper(bg.Clone())
            });
        try
        {
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain(RegionSkeletonCore.FailureCodeNonFiniteInput);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedReferenceImageDepthOrChannels_ShouldReject()
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        var region = new Region([new RunLength(5, 5, 15)]);

        using var cv8s = new Mat(32, 32, MatType.CV_8SC1, Scalar.All(0));
        var r8s = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = new ImageWrapper(cv8s.Clone())
        });
        try
        {
            r8s.IsSuccess.Should().BeFalse();
        }
        finally
        {
            DisposeOutputImage(r8s.OutputData);
        }

        using var cv8uC2 = new Mat(32, 32, MatType.CV_8UC2, Scalar.All(0));
        var rC2 = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = new ImageWrapper(cv8uC2.Clone())
        });
        try
        {
            rC2.IsSuccess.Should().BeFalse();
        }
        finally
        {
            DisposeOutputImage(rC2.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyRegionAndLowercasePorts_ShouldReturnStableEmptyOutput()
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        using var bg = new Mat(32, 32, MatType.CV_8UC3, Scalar.Black);

        var result = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["region"] = new Region(),
                ["image"] = new ImageWrapper(bg.Clone())
            });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var data = result.OutputData!;
            data["Region"].Should().BeOfType<Region>().Subject.IsEmpty.Should().BeTrue();
            data["SkeletonLength"].Should().Be(0);
            data["EndPoints"].Should().Be(0);
            data["BranchPoints"].Should().Be(0);
            data["Algorithm"].Should().Be("Zhang-Suen");
            data["Connectivity"].Should().Be(8);
            data["Message"].Should().Be("Input region is empty");
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16SC3And64FC4ReferenceImages_ShouldRenderBgr8CanvasWithoutCvtColorFailure()
    {
        var sut = new RegionSkeletonOperator(Substitute.For<ILogger<RegionSkeletonOperator>>());
        var op = new Operator("RegionSkeletonOperator", OperatorType.RegionSkeleton, 0, 0);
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

    [Fact]
    public async Task ExecuteAsync_WithRegionBeyond16384OnWideReferenceImage_ShouldRenderOverlayInFarRightRegion()
    {
        var sut = CreateSut();
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        var farRegion = new Region(
        [
            new RunLength(20, 18_500, 18_520),
            new RunLength(21, 18_500, 18_520),
            new RunLength(22, 18_500, 18_520)
        ]);

        using var wideBg = new Mat(60, 20_000, MatType.CV_8UC3, Scalar.Black);
        var result = await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["Region"] = farRegion,
                ["Image"] = new ImageWrapper(wideBg.Clone())
            });
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var mat = vis.GetMat();
            mat.Cols.Should().Be(20_000);

            var hasFarRightOverlay = false;
            for (var y = 18; y <= 24 && !hasFarRightOverlay; y++)
            {
                for (var x = 18_498; x <= 18_522; x++)
                {
                    var px = mat.At<Vec3b>(y, x);
                    if (px.Item1 > 0 || px.Item2 > 0)
                    {
                        hasFarRightOverlay = true;
                        break;
                    }
                }
            }

            hasFarRightOverlay.Should().BeTrue();
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }
}
