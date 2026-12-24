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
[Trait("Category", "Sprint5_Phase2")]
public class AffineTransformOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeAffineTransform()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.AffineTransform, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_RotateScaleTranslateMode_ShouldReturnMatrixAndImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "RotateScaleTranslate" },
            { "Angle", 0.0 },
            { "Scale", 1.0 },
            { "TranslateX", 10.0 },
            { "TranslateY", 5.0 },
            { "OutputWidth", 160 },
            { "OutputHeight", 120 }
        });

        using var image = CreateTestImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);

        var matrix = Assert.IsType<double[][]>(result.OutputData!["TransformMatrix"]);
        Assert.Equal(10.0, matrix[0][2], 1);
        Assert.Equal(5.0, matrix[1][2], 1);
        Assert.Equal(160, Convert.ToInt32(result.OutputData["Width"]));
        Assert.Equal(120, Convert.ToInt32(result.OutputData["Height"]));
    }

    [Fact]
    public async Task ExecuteAsync_ThreePointModeWithInvalidPoints_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "ThreePoint" },
            { "SrcPoints", "[]" },
            { "DstPoints", "[[0,0],[10,0],[0,10]]" }
        });

        using var image = CreateTestImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Mode", "Projective" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Theory]
    [InlineData("[[0,0],[20,0],[40,0]]", "[[0,0],[20,0],[0,20]]")]
    [InlineData("[[0,0],[20,0],[0,20]]", "[[5,5],[5,5],[25,35]]")]
    public async Task ExecuteAsync_ThreePointModeWithCollinearOrCoincidentPoints_ShouldReturnFailure(
        string srcPoints,
        string dstPoints)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "ThreePoint" },
            { "SrcPoints", srcPoints },
            { "DstPoints", dstPoints }
        });

        using var image = CreateTestImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteAsync_SixteenBitMultiChannelImage_ShouldPreserveDepthChannelsAndOutputSizeOverride()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "ThreePoint" },
            { "SrcPoints", "[[0,0],[50,0],[0,40]]" },
            { "DstPoints", "[[6,4],[56,4],[6,44]]" },
            { "OutputWidth", 96 },
            { "OutputHeight", 72 }
        });

        var mat16 = new Mat(60, 80, MatType.CV_16UC3, new Scalar(0, 0, 0));
        Cv2.Rectangle(mat16, new Rect(10, 10, 20, 20), new Scalar(12000, 34000, 56000), -1);
        using var image16 = new ImageWrapper(mat16);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image16));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(96, Convert.ToInt32(result.OutputData!["Width"]));
        Assert.Equal(72, Convert.ToInt32(result.OutputData["Height"]));

        using var outWrapper = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        var outMat = outWrapper.GetMat();
        Assert.Equal(MatType.CV_16UC3, outMat.Type());
        Assert.Equal(96, outMat.Width);
        Assert.Equal(72, outMat.Height);

        // Source interior pixel (20, 20) shifted by (+6, +4) -> (26, 24)
        var pixel = outMat.At<Vec3w>(24, 26);
        Assert.Equal((ushort)12000, pixel.Item0);
        Assert.Equal((ushort)34000, pixel.Item1);
        Assert.Equal((ushort)56000, pixel.Item2);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancellationRequested_ShouldThrowOperationCanceledException()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "RotateScaleTranslate" },
            { "Angle", 15.0 },
            { "Scale", 1.0 }
        });

        using var image = CreateTestImage();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token));
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImageKeyInOrdinalDictionaryAndInvalidMat_ShouldRejectByImageContract()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "RotateScaleTranslate" },
            { "Angle", 10.0 },
            { "Scale", 1.0 }
        });

        // CV_8SC1 is explicitly rejected by AffineTransform's image contract.
        using var invalidMat = new Mat(32, 32, MatType.CV_8SC1, Scalar.All(1));
        using var wrapper = new ImageWrapper(invalidMat.Clone());
        wrapper.AddRef();

        // Default StringComparer.Ordinal dictionary with lowercase "image" key must NOT bypass contract validation.
        var ordinalInputs = new Dictionary<string, object>
        {
            ["image"] = wrapper
        };

        var result = await sut.ExecuteAsync(op, ordinalInputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_DEPTH_UNSUPPORTED", result.ErrorMessage ?? string.Empty);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ExecuteAsync_WithFloatingPointNonFiniteInput_ShouldRejectWithNonFiniteError(bool useFloat64, bool useInfinity)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "RotateScaleTranslate" },
            { "Angle", 5.0 },
            { "Scale", 1.0 }
        });

        using var mat = new Mat(32, 32, useFloat64 ? MatType.CV_64FC1 : MatType.CV_32FC1, Scalar.All(1.0));
        if (useFloat64)
        {
            mat.Set(10, 10, useInfinity ? double.PositiveInfinity : double.NaN);
        }
        else
        {
            mat.Set(10, 10, useInfinity ? float.PositiveInfinity : float.NaN);
        }

        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["image"] = wrapper });

        Assert.False(result.IsSuccess);
        Assert.Contains("IMAGE_NONFINITE_INPUT", result.ErrorMessage ?? string.Empty);
    }

    private static AffineTransformOperator CreateSut()
    {
        return new AffineTransformOperator(Substitute.For<ILogger<AffineTransformOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("AffineTransform", OperatorType.AffineTransform, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateTestImage()
    {
        var mat = new Mat(120, 160, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(40, 30, 40, 30), Scalar.White, -1);
        return new ImageWrapper(mat);
    }
}
