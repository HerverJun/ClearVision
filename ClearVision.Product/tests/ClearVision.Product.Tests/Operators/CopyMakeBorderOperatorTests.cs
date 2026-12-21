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
public class CopyMakeBorderOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeCopyMakeBorder()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.CopyMakeBorder, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithPadding_ShouldExpandImageSize()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 5 },
            { "Bottom", 6 },
            { "Left", 7 },
            { "Right", 8 },
            { "BorderType", "Constant" },
            { "Color", "#112233" }
        });

        using var image = CreateImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(55, Convert.ToInt32(result.OutputData!["Height"]));
        Assert.Equal(65, Convert.ToInt32(result.OutputData["Width"]));
    }

    [Fact]
    public void ValidateParameters_WithInvalidBorderType_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "BorderType", "Mirror101" } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    private static CopyMakeBorderOperator CreateSut()
    {
        return new CopyMakeBorderOperator(Substitute.For<ILogger<CopyMakeBorderOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("CopyMakeBorder", OperatorType.CopyMakeBorder, 0, 0);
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
        var mat = new Mat(44, 50, MatType.CV_8UC3, Scalar.White);
        return new ImageWrapper(mat);
    }
}

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Batch7_Wave2")]
public class CopyMakeBorderOperatorHardeningTests
{
    [Fact]
    public async Task ExecuteAsync_WithAllAdmittedDepthsAndChannels_ShouldPreserveTypeAndSize()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 2 },
            { "Bottom", 3 },
            { "Left", 4 },
            { "Right", 5 },
            { "BorderType", "Constant" },
            { "Color", "#FFFFFF" }
        });

        int[] depths = [MatType.CV_8U, MatType.CV_16U, MatType.CV_16S, MatType.CV_32F, MatType.CV_64F];
        int[] channels = [1, 3, 4];

        foreach (var depth in depths)
        {
            foreach (var ch in channels)
            {
                using var mat = new Mat(10, 12, MatType.MakeType(depth, ch), Scalar.All(0));
                using var wrapper = new ImageWrapper(mat);
                var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

                Assert.True(result.IsSuccess, $"Failed for depth={depth}, ch={ch}: {result.ErrorMessage}");
                var outWrapper = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
                try
                {
                    var outMat = outWrapper.GetMat();
                    Assert.Equal(depth, outMat.Depth());
                    Assert.Equal(ch, outMat.Channels());
                    Assert.Equal(15, outMat.Rows);
                    Assert.Equal(21, outMat.Cols);
                }
                finally
                {
                    outWrapper.Dispose();
                }
            }
        }
    }

    [Theory]
    [InlineData("Constant")]
    [InlineData("Replicate")]
    [InlineData("Reflect")]
    [InlineData("Reflect101")]
    [InlineData("Wrap")]
    public async Task ExecuteAsync_WithAllBorderTypes_ShouldSucceedAndIgnoreDirtyColorWhenNotConstant(string borderType)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 2 },
            { "Bottom", 2 },
            { "Left", 2 },
            { "Right", 2 },
            { "BorderType", borderType },
            { "Color", borderType == "Constant" ? "#FF0000" : "not-a-color" }
        });

        using var mat = new Mat(8, 10, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var wrapper = new ImageWrapper(mat);
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var outWrapper = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        outWrapper.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_ConstantColorFill_ShouldScale16U_32F_AndBgraCorrectly()
    {
        var sut = CreateSut();

        var op16 = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 1 }, { "Bottom", 1 }, { "Left", 1 }, { "Right", 1 },
            { "BorderType", "Constant" }, { "Color", "#FFFFFF" }
        });
        using (var mat16 = new Mat(4, 4, MatType.CV_16UC3, Scalar.All(0)))
        using (var wrap16 = new ImageWrapper(mat16))
        {
            var res = await sut.ExecuteAsync(op16, TestHelpers.CreateImageInputs(wrap16));
            Assert.True(res.IsSuccess, res.ErrorMessage);
            var outWrap = Assert.IsType<ImageWrapper>(res.OutputData!["Image"]);
            try
            {
                var px = outWrap.GetMat().At<Vec3w>(0, 0);
                Assert.Equal(65535, px.Item0);
                Assert.Equal(65535, px.Item1);
                Assert.Equal(65535, px.Item2);
            }
            finally
            {
                outWrap.Dispose();
            }
        }

        var op32 = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 1 }, { "Bottom", 1 }, { "Left", 1 }, { "Right", 1 },
            { "BorderType", "Constant" }, { "Color", "#FF000080" }
        });
        using (var mat32 = new Mat(4, 4, MatType.CV_32FC4, Scalar.All(0)))
        using (var wrap32 = new ImageWrapper(mat32))
        {
            var res = await sut.ExecuteAsync(op32, TestHelpers.CreateImageInputs(wrap32));
            Assert.True(res.IsSuccess, res.ErrorMessage);
            var outWrap = Assert.IsType<ImageWrapper>(res.OutputData!["Image"]);
            try
            {
                var px = outWrap.GetMat().At<Vec4f>(0, 0);
                Assert.Equal(0.0f, px.Item0, 5);
                Assert.Equal(0.0f, px.Item1, 5);
                Assert.Equal(1.0f, px.Item2, 5);
                Assert.Equal(128.0f / 255.0f, px.Item3, 5);
            }
            finally
            {
                outWrap.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatOrDoubleInput_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 1 }, { "Bottom", 1 }, { "Left", 1 }, { "Right", 1 },
            { "BorderType", "Replicate" }
        });

        using (var mat32 = new Mat(4, 4, MatType.CV_32FC1, Scalar.All(0.5)))
        {
            mat32.Set(1, 1, float.NaN);
            using var wrap32 = new ImageWrapper(mat32);
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap32));
            Assert.False(res.IsSuccess);
            Assert.Contains("IMAGE_NONFINITE_INPUT", res.ErrorMessage, StringComparison.Ordinal);
        }

        using (var mat64 = new Mat(4, 4, MatType.CV_64FC1, Scalar.All(0.5)))
        {
            mat64.Set(2, 2, double.PositiveInfinity);
            using var wrap64 = new ImageWrapper(mat64);
            var res = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap64));
            Assert.False(res.IsSuccess);
            Assert.Contains("IMAGE_NONFINITE_INPUT", res.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImagePortKey_ShouldNormalizeInPlace()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 1 }, { "Bottom", 1 }, { "Left", 1 }, { "Right", 1 },
            { "BorderType", "Constant" }, { "Color", "#00FF00" }
        });

        using var mat = new Mat(6, 6, MatType.CV_8UC3, Scalar.All(10));
        using var wrapper = new ImageWrapper(mat);
        var inputs = new Dictionary<string, object> { { "image", wrapper } };

        var res = await sut.ExecuteAsync(op, inputs);

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.True(inputs.ContainsKey("Image"));
        Assert.False(inputs.ContainsKey("image"));
        var outWrap = Assert.IsType<ImageWrapper>(res.OutputData!["Image"]);
        outWrap.Dispose();
    }

    [Fact]
    public void ValidateParameters_WithNonConstantAndDirtyColor_ShouldBeValid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "BorderType", "Reflect101" },
            { "Color", "not-a-color" }
        });

        Assert.True(sut.ValidateParameters(op).IsValid);
    }

    private static CopyMakeBorderOperator CreateSut() =>
        new(Substitute.For<ILogger<CopyMakeBorderOperator>>());

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("CopyMakeBorder", OperatorType.CopyMakeBorder, 0, 0);
        foreach (var (k, v) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
        }

        return op;
    }
}
