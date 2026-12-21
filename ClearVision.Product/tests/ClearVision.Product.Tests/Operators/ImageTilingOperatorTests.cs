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
[Trait("Category", "Sprint6_Phase3")]
public class ImageTilingOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeImageTiling()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ImageTiling, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_With2x2Grid_ShouldReturnFourTiles()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Rows", 2 },
            { "Cols", 2 },
            { "Overlap", 0 }
        });

        using var image = CreateImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(4, Convert.ToInt32(result.OutputData!["Count"]));
        var tiles = Assert.IsType<List<ImageWrapper>>(result.OutputData["Tiles"]);
        Assert.Equal(4, tiles.Count);
    }

    [Fact]
    public void ValidateParameters_WithInvalidRowsCols_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Rows", 0 }, { "Cols", 0 } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonDivisibleSizeAndOverlap_ShouldAbsorbRemainderAndClamp()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Rows", 3 },
            { "Cols", 4 },
            { "Overlap", 5 },
            { "OutputMode", "Array" }
        });

        using var image = new ImageWrapper(new Mat(77, 103, MatType.CV_8UC3, Scalar.White));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.NotNull(result.OutputData);
            Assert.Equal(12, Convert.ToInt32(result.OutputData!["Count"]));

            var tiles = Assert.IsType<List<ImageWrapper>>(result.OutputData["Tiles"]);
            Assert.Equal(12, tiles.Count);
            Assert.Equal(35, tiles[0].GetMat().Width);
            Assert.Equal(35, tiles[0].GetMat().Height);
            Assert.Equal(33, tiles[11].GetMat().Width);
            Assert.Equal(32, tiles[11].GetMat().Height);

            var annotated = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, annotated.GetMat().Type());
            Assert.Equal(103, annotated.GetMat().Width);
            Assert.Equal(77, annotated.GetMat().Height);
        }
        finally
        {
            DisposeOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16UC1And32FC4_ShouldPreserveTileTypesAndRenderBgr8Preview()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Rows", 2 },
            { "Cols", 2 },
            { "Overlap", 2 }
        });

        using var image16 = new ImageWrapper(new Mat(40, 40, MatType.CV_16UC1, new Scalar(12345)));
        var result16 = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image16));
        try
        {
            Assert.True(result16.IsSuccess, result16.ErrorMessage);
            var tiles = Assert.IsType<List<ImageWrapper>>(result16.OutputData!["Tiles"]);
            Assert.Equal(4, tiles.Count);
            Assert.All(tiles, t => Assert.Equal(MatType.CV_16UC1, t.GetMat().Type()));
            Assert.Equal(12345, tiles[0].GetMat().At<ushort>(0, 0));

            var annotated = Assert.IsType<ImageWrapper>(result16.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, annotated.GetMat().Type());
            // Top-left border pixel should be yellow (B=0, G=255, R=255).
            Assert.Equal(new Vec3b(0, 255, 255), annotated.GetMat().At<Vec3b>(0, 0));
        }
        finally
        {
            DisposeOutputs(result16);
        }

        using var image32f = new ImageWrapper(new Mat(40, 40, MatType.CV_32FC4, new Scalar(0.25, 0.5, 0.75, 1.0)));
        var result32f = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image32f));
        try
        {
            Assert.True(result32f.IsSuccess, result32f.ErrorMessage);
            var tiles = Assert.IsType<List<ImageWrapper>>(result32f.OutputData!["Tiles"]);
            Assert.Equal(4, tiles.Count);
            Assert.All(tiles, t => Assert.Equal(MatType.CV_32FC4, t.GetMat().Type()));
            var px = tiles[0].GetMat().At<Vec4f>(0, 0);
            Assert.Equal(0.25f, px.Item0, 5);
            Assert.Equal(0.5f, px.Item1, 5);
            Assert.Equal(0.75f, px.Item2, 5);
            Assert.Equal(1.0f, px.Item3, 5);

            var annotated = Assert.IsType<ImageWrapper>(result32f.OutputData["Image"]);
            Assert.Equal(MatType.CV_8UC3, annotated.GetMat().Type());
        }
        finally
        {
            DisposeOutputs(result32f);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenColsExceedWidth_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Rows", 5 },
            { "Cols", 5 },
            { "Overlap", 0 }
        });

        using var tiny = new ImageWrapper(new Mat(3, 3, MatType.CV_8UC3, Scalar.Black));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(tiny));

        Assert.False(result.IsSuccess);
        Assert.Contains("Cols", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_With32FNaN_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Rows", 2 }, { "Cols", 2 } });

        var mat = new Mat(20, 20, MatType.CV_32FC1, new Scalar(0.5));
        mat.Set(5, 5, float.NaN);
        using var image = new ImageWrapper(mat);
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupported32SC1_ShouldBeRejectedByContract()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Rows", 2 }, { "Cols", 2 } });

        using var image = new ImageWrapper(new Mat(20, 20, MatType.CV_32SC1, new Scalar(1)));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImagePort_ShouldNormalizeAndSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Rows", 2 }, { "Cols", 2 } });

        using var image = new ImageWrapper(new Mat(40, 40, MatType.CV_8UC3, Scalar.White));
        var inputs = new Dictionary<string, object> { { "image", image } };
        var result = await sut.ExecuteAsync(op, inputs);
        try
        {
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(4, Convert.ToInt32(result.OutputData!["Count"]));
        }
        finally
        {
            DisposeOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16SC3_16SC4_64FC3_64FC4_ShouldPreserveTileTypesAndRenderBgr8Preview()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Rows", 2 }, { "Cols", 2 } });

        var cases = new (MatType Type, Scalar Value)[]
        {
            (MatType.CV_16SC3, new Scalar(-1200, 0, 15000)),
            (MatType.CV_16SC4, new Scalar(-5000, 2000, 12000, 32767)),
            (MatType.CV_64FC3, new Scalar(-0.25, 0.5, 1.75)),
            (MatType.CV_64FC4, new Scalar(0.1, 0.4, 0.8, 1.0))
        };

        foreach (var (matType, value) in cases)
        {
            var mat = new Mat(24, 24, matType, value);
            using var input = new ImageWrapper(mat);
            var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(input));
            try
            {
                Assert.True(result.IsSuccess, $"{matType}: {result.ErrorMessage}");
                var tiles = Assert.IsType<List<ImageWrapper>>(result.OutputData!["Tiles"]);
                Assert.Equal(4, tiles.Count);
                Assert.All(tiles, t => Assert.Equal(matType, t.GetMat().Type()));

                var annotated = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
                Assert.Equal(MatType.CV_8UC3, annotated.GetMat().Type());
                Assert.Equal(new Vec3b(0, 255, 255), annotated.GetMat().At<Vec3b>(0, 0));
            }
            finally
            {
                DisposeOutputs(result);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_With20000x100WideImage_ShouldDrawGridBordersBeyond16384UpToRightEdge()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Rows", 2 },
            { "Cols", 2 },
            { "Overlap", 0 }
        });

        using var wide = new ImageWrapper(new Mat(100, 20_000, MatType.CV_8UC3, Scalar.Black));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wide));
        try
        {
            Assert.True(result.IsSuccess, result.ErrorMessage);
            var annotated = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            var mat = annotated.GetMat();
            Assert.Equal(20_000, mat.Width);
            Assert.Equal(100, mat.Height);

            var yellow = new Vec3b(0, 255, 255);
            Assert.Equal(yellow, mat.At<Vec3b>(25, 10_000));
            Assert.Equal(yellow, mat.At<Vec3b>(0, 18_500));
            Assert.Equal(yellow, mat.At<Vec3b>(99, 18_500));
            Assert.Equal(yellow, mat.At<Vec3b>(75, 19_999));
            Assert.Equal(new Vec3b(0, 0, 0), mat.At<Vec3b>(25, 18_500));
        }
        finally
        {
            DisposeOutputs(result);
        }
    }

    private static void DisposeOutputs(ClearVision.Product.Core.Operators.OperatorExecutionOutput result)
    {
        if (result.OutputData == null)
        {
            return;
        }

        if (result.OutputData.TryGetValue("Tiles", out var tilesObj) && tilesObj is List<ImageWrapper> tiles)
        {
            foreach (var tile in tiles)
            {
                tile.Dispose();
            }
        }

        if (result.OutputData.TryGetValue("Image", out var imgObj) && imgObj is ImageWrapper wrapper)
        {
            wrapper.Dispose();
        }
    }

    private static ImageTilingOperator CreateSut()
    {
        return new ImageTilingOperator(Substitute.For<ILogger<ImageTilingOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageTiling", OperatorType.ImageTiling, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }

    private static ImageWrapper CreateImage()
    {
        var mat = new Mat(100, 100, MatType.CV_8UC3, Scalar.White);
        return new ImageWrapper(mat);
    }
}
