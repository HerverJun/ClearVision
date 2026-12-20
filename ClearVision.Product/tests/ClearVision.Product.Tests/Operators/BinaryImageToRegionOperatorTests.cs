using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Batch8_Wave6")]
public class BinaryImageToRegionOperatorTests
{
    private static BinaryImageToRegionOperator CreateSut() =>
        new(Substitute.For<ILogger<BinaryImageToRegionOperator>>());

    [Fact]
    public async Task ExecuteAsync_Cv8Uc1_NonZeroAndThresholdAndInvert_ShouldProduceExpectedAreas()
    {
        var sut = CreateSut();

        using (var src = new Mat(10, 10, MatType.CV_8UC1, Scalar.Black))
        using (var input = new ImageWrapper(src.Clone()))
        {
            Cv2.Rectangle(src, new Rect(2, 2, 4, 4), new Scalar(100), -1);
            Cv2.Rectangle(src, new Rect(7, 2, 2, 2), new Scalar(200), -1);
            using var actualInput = new ImageWrapper(src.Clone());

            var nonZeroResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "NonZero", ["Threshold"] = 999 }),
                new Dictionary<string, object> { ["Image"] = actualInput });
            Assert.True(nonZeroResult.IsSuccess, nonZeroResult.ErrorMessage);
            try
            {
                var region = Assert.IsType<Region>(nonZeroResult.OutputData!["Region"]);
                Assert.Equal(20, region.Area);
                Assert.Equal(20, nonZeroResult.OutputData["Area"]);
                Assert.Equal("NonZero", nonZeroResult.OutputData["ForegroundMode"]);
            }
            finally
            {
                DisposeOutputImage(nonZeroResult.OutputData);
            }
        }

        using (var src = new Mat(10, 10, MatType.CV_8UC1, Scalar.Black))
        {
            Cv2.Rectangle(src, new Rect(2, 2, 4, 4), new Scalar(100), -1);
            Cv2.Rectangle(src, new Rect(7, 2, 2, 2), new Scalar(200), -1);
            using var thresholdInput = new ImageWrapper(src.Clone());

            var thresholdResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "Threshold", ["Threshold"] = 150 }),
                new Dictionary<string, object> { ["Image"] = thresholdInput });
            Assert.True(thresholdResult.IsSuccess, thresholdResult.ErrorMessage);
            try
            {
                var region = Assert.IsType<Region>(thresholdResult.OutputData!["Region"]);
                Assert.Equal(4, region.Area);
            }
            finally
            {
                DisposeOutputImage(thresholdResult.OutputData);
            }

            using var invertInput = new ImageWrapper(src.Clone());
            var invertResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>
                {
                    ["ForegroundMode"] = "Threshold",
                    ["Threshold"] = 150,
                    ["Invert"] = true
                }),
                new Dictionary<string, object> { ["Image"] = invertInput });
            Assert.True(invertResult.IsSuccess, invertResult.ErrorMessage);
            try
            {
                var region = Assert.IsType<Region>(invertResult.OutputData!["Region"]);
                Assert.Equal(96, region.Area);
            }
            finally
            {
                DisposeOutputImage(invertResult.OutputData);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_Cv16Uc1_ShouldNotCrashAndOutputCv8Uc3Visualization()
    {
        var sut = CreateSut();
        using var src = new Mat(16, 16, MatType.CV_16UC1, Scalar.All(0));
        Cv2.Rectangle(src, new Rect(4, 4, 6, 5), Scalar.All(50000), -1);
        using var input = new ImageWrapper(src.Clone());

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "Threshold", ["Threshold"] = 128 }),
            new Dictionary<string, object> { ["Image"] = input });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        try
        {
            var region = Assert.IsType<Region>(result.OutputData!["Region"]);
            Assert.Equal(30, region.Area);
            var preview = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, preview.GetMat().Type());
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_Cv32Fc3AndCv8Uc4_ShouldProduceRegionAndCv8Uc3Visualization()
    {
        var sut = CreateSut();

        using (var src32f = new Mat(16, 16, MatType.CV_32FC3, Scalar.All(0.0)))
        {
            Cv2.Rectangle(src32f, new Rect(2, 2, 4, 4), new Scalar(1.0, 1.0, 1.0), -1);
            using var input32f = new ImageWrapper(src32f.Clone());
            var result32f = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "NonZero" }),
                new Dictionary<string, object> { ["Image"] = input32f });

            Assert.True(result32f.IsSuccess, result32f.ErrorMessage);
            try
            {
                var region = Assert.IsType<Region>(result32f.OutputData!["Region"]);
                Assert.Equal(16, region.Area);
                var preview = Assert.IsType<ImageWrapper>(result32f.OutputData["Image"]);
                Assert.Equal(MatType.CV_8UC3, preview.GetMat().Type());
            }
            finally
            {
                DisposeOutputImage(result32f.OutputData);
            }
        }

        using (var src8uc4 = new Mat(16, 16, MatType.CV_8UC4, new Scalar(0, 0, 0, 255)))
        {
            Cv2.Rectangle(src8uc4, new Rect(3, 3, 5, 5), new Scalar(255, 255, 255, 255), -1);
            using var input8uc4 = new ImageWrapper(src8uc4.Clone());
            var result8uc4 = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "NonZero" }),
                new Dictionary<string, object> { ["Image"] = input8uc4 });

            Assert.True(result8uc4.IsSuccess, result8uc4.ErrorMessage);
            try
            {
                var region = Assert.IsType<Region>(result8uc4.OutputData!["Region"]);
                Assert.Equal(25, region.Area);
                var preview = Assert.IsType<ImageWrapper>(result8uc4.OutputData["Image"]);
                Assert.Equal(MatType.CV_8UC3, preview.GetMat().Type());
            }
            finally
            {
                DisposeOutputImage(result8uc4.OutputData);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_Cv32FWithNaN_ShouldFailClosedWithNonFiniteCode()
    {
        var sut = CreateSut();
        using var src = new Mat(8, 8, MatType.CV_32FC1, Scalar.All(0.0));
        src.Set(2, 2, float.NaN);
        using var input = new ImageWrapper(src.Clone());

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "NonZero" }),
            new Dictionary<string, object> { ["Image"] = input });

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_UnsupportedDepthAndChannels_ShouldFailClosed()
    {
        var sut = CreateSut();

        using (var signed = new Mat(8, 8, MatType.CV_8SC1, Scalar.All(0)))
        using (var signedInput = new ImageWrapper(signed.Clone()))
        {
            var signedResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>()),
                new Dictionary<string, object> { ["Image"] = signedInput });
            Assert.False(signedResult.IsSuccess);
            Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", signedResult.ErrorMessage, StringComparison.Ordinal);
        }

        using (var twoChannel = new Mat(8, 8, MatType.CV_8UC2, Scalar.All(0)))
        using (var twoChannelInput = new ImageWrapper(twoChannel.Clone()))
        {
            var twoChannelResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>()),
                new Dictionary<string, object> { ["Image"] = twoChannelInput });
            Assert.False(twoChannelResult.IsSuccess);
            Assert.Contains("IMAGE_CHANNELS_UNSUPPORTED", twoChannelResult.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseImagePort_ShouldNormalizeAndSucceed()
    {
        var sut = CreateSut();
        using var src = new Mat(8, 8, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(src, new Rect(1, 1, 3, 2), Scalar.White, -1);
        using var input = new ImageWrapper(src.Clone());

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object>()),
            new Dictionary<string, object> { ["image"] = input });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        try
        {
            var region = Assert.IsType<Region>(result.OutputData!["Region"]);
            Assert.Equal(6, region.Area);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_UniformBlackCv16Uc1_WithPositiveThreshold_ShouldReturnEmptyRegion()
    {
        var sut = CreateSut();
        using var black16 = new Mat(12, 12, MatType.CV_16UC1, Scalar.All(0));
        using var input = new ImageWrapper(black16.Clone());

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "Threshold", ["Threshold"] = 128 }),
            new Dictionary<string, object> { ["Image"] = input });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        try
        {
            var region = Assert.IsType<Region>(result.OutputData!["Region"]);
            Assert.True(region.IsEmpty);
            Assert.Equal(0, region.Area);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_Cv64Fc3AndCv64Fc4_ShouldProduceRegionAndBgr8Canvas()
    {
        var sut = CreateSut();

        foreach (var matType in new[] { MatType.CV_64FC3, MatType.CV_64FC4 })
        {
            using var mat = new Mat(16, 16, matType, Scalar.All(0.0));
            Cv2.Rectangle(mat, new Rect(3, 4, 5, 6), new Scalar(1.0, 1.0, 1.0, 1.0), -1);
            using var input = new ImageWrapper(mat.Clone());

            var result = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = "Threshold", ["Threshold"] = 128 }),
                new Dictionary<string, object> { ["Image"] = input });

            Assert.True(result.IsSuccess, $"{matType}: {result.ErrorMessage}");
            try
            {
                var region = Assert.IsType<Region>(result.OutputData!["Region"]);
                Assert.Equal(30, region.Area);
                var preview = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
                Assert.Equal(MatType.CV_8UC3, preview.GetMat().Type());
            }
            finally
            {
                DisposeOutputImage(result.OutputData);
            }
        }
    }

    private static Operator CreateOperator(Dictionary<string, object> values)
    {
        var op = new Operator("BinaryImageToRegion", OperatorType.BinaryImageToRegion, 0, 0);
        foreach (var (key, value) in values)
        {
            op.Parameters.Add(TestHelpers.CreateParameter(key, value, "object"));
        }

        return op;
    }

    private static void DisposeOutputImage(Dictionary<string, object>? outputData)
    {
        if (outputData?.TryGetValue("Image", out var image) == true && image is ImageWrapper wrapper)
        {
            wrapper.Dispose();
        }
    }
}
