using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class GlcmTextureOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeGlcmTexture()
    {
        var sut = new GlcmTextureOperator(Substitute.For<ILogger<GlcmTextureOperator>>());
        sut.OperatorType.Should().Be(OperatorType.GlcmTexture);
    }

    [Fact]
    public async Task ExecuteAsync_WithCheckerboard_ShouldReturnTextureFeatures()
    {
        var sut = new GlcmTextureOperator(Substitute.For<ILogger<GlcmTextureOperator>>());

        var op = new Operator("glcm", OperatorType.GlcmTexture, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Levels", 16, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("Distance", 1, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("DirectionsDeg", "0,45,90,135", dataType: "string"));
        op.AddParameter(TestHelpers.CreateParameter("Symmetric", true, dataType: "bool"));
        op.AddParameter(TestHelpers.CreateParameter("Normalize", true, dataType: "bool"));

        using var img = new ImageWrapper(BuildCheckerboard(128, 128, blockSize: 8));
        var inputs = TestHelpers.CreateImageInputs(img);

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        var output = result.OutputData!;

        Convert.ToDouble(output["Contrast"]).Should().BeGreaterThan(0.1);
        Convert.ToDouble(output["Energy"]).Should().BeLessThan(0.8);
        Convert.ToDouble(output["Entropy"]).Should().BeGreaterThan(0.01);
        output.Should().ContainKey("PerDirection");
    }

    [Fact]
    public async Task ExecuteAsync_With4ChannelBgraAndSubRoi_ShouldMatchEquivalentBgrGrayscale()
    {
        var sut = new GlcmTextureOperator(Substitute.For<ILogger<GlcmTextureOperator>>());

        var op = new Operator("glcm_bgra", OperatorType.GlcmTexture, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Levels", 16, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("Distance", 1, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("DirectionsDeg", "0,90", dataType: "string"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", 8, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", 8, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiW", 32, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiH", 32, dataType: "int"));

        using var grayChecker = BuildCheckerboard(64, 64, blockSize: 4);
        using var bgrMat = new Mat();
        using var bgraMat = new Mat();
        Cv2.CvtColor(grayChecker, bgrMat, ColorConversionCodes.GRAY2BGR);
        Cv2.CvtColor(bgrMat, bgraMat, ColorConversionCodes.BGR2BGRA);

        using var bgrWrapper = new ImageWrapper(bgrMat.Clone());
        var bgrResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgrWrapper));
        bgrResult.IsSuccess.Should().BeTrue(bgrResult.ErrorMessage);

        using var bgraWrapper = new ImageWrapper(bgraMat.Clone());
        var bgraResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgraWrapper));
        bgraResult.IsSuccess.Should().BeTrue(bgraResult.ErrorMessage);

        Convert.ToDouble(bgraResult.OutputData!["Contrast"])
            .Should().BeApproximately(Convert.ToDouble(bgrResult.OutputData!["Contrast"]), 1e-12);
        Convert.ToDouble(bgraResult.OutputData["Entropy"])
            .Should().BeApproximately(Convert.ToDouble(bgrResult.OutputData["Entropy"]), 1e-12);
    }

    [Fact]
    public async Task ExecuteAsync_With16UAnd32FConstantImage_ShouldReturnNonNegativeZeroEntropy()
    {
        var sut = new GlcmTextureOperator(Substitute.For<ILogger<GlcmTextureOperator>>());
        var op = new Operator("glcm_const", OperatorType.GlcmTexture, 0, 0);

        using var img16U = new ImageWrapper(new Mat(32, 32, MatType.CV_16UC1, Scalar.All(32768)));
        var res16U = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(img16U));
        res16U.IsSuccess.Should().BeTrue(res16U.ErrorMessage);
        Convert.ToDouble(res16U.OutputData!["Entropy"]).Should().Be(0.0);
        Convert.ToDouble(res16U.OutputData["Correlation"]).Should().Be(0.0);

        using var img32F = new ImageWrapper(new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.42)));
        var res32F = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(img32F));
        res32F.IsSuccess.Should().BeTrue(res32F.ErrorMessage);
        Convert.ToDouble(res32F.OutputData!["Entropy"]).Should().Be(0.0);
        Convert.ToDouble(res32F.OutputData["Correlation"]).Should().Be(0.0);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldFailClosedOnNonFinite32F_UnsupportedLayout_AndSmallRoiVsDistance()
    {
        var sut = new GlcmTextureOperator(Substitute.For<ILogger<GlcmTextureOperator>>());
        var op = new Operator("glcm_guard", OperatorType.GlcmTexture, 0, 0);

        var nanMat = new Mat(16, 16, MatType.CV_32FC1, Scalar.All(0.5));
        nanMat.Set(4, 4, float.NaN);
        using var nanWrapper = new ImageWrapper(nanMat);
        var nanResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(nanWrapper));
        nanResult.IsSuccess.Should().BeFalse();
        nanResult.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");

        using var twoChWrapper = new ImageWrapper(new Mat(16, 16, MatType.CV_8UC2, Scalar.All(10)));
        var twoChResult = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(twoChWrapper));
        twoChResult.IsSuccess.Should().BeFalse();
        twoChResult.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        var smallRoiOp = new Operator("glcm_small_roi", OperatorType.GlcmTexture, 0, 0);
        smallRoiOp.AddParameter(TestHelpers.CreateParameter("Distance", 8, dataType: "int"));
        smallRoiOp.AddParameter(TestHelpers.CreateParameter("RoiW", 8, dataType: "int"));
        smallRoiOp.AddParameter(TestHelpers.CreateParameter("RoiH", 8, dataType: "int"));
        using var smallRoiWrapper = new ImageWrapper(new Mat(32, 32, MatType.CV_8UC1, Scalar.All(100)));
        var smallRoiResult = await sut.ExecuteAsync(smallRoiOp, TestHelpers.CreateImageInputs(smallRoiWrapper));
        smallRoiResult.IsSuccess.Should().BeFalse();
        smallRoiResult.ErrorMessage.Should().Contain("too small");
    }

    private static Mat BuildCheckerboard(int width, int height, int blockSize)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1);
        var idx = mat.GetGenericIndexer<byte>();
        for (var y = 0; y < height; y++)
        {
            var by = (y / blockSize) & 1;
            for (var x = 0; x < width; x++)
            {
                var bx = (x / blockSize) & 1;
                idx[y, x] = (byte)(((bx ^ by) == 0) ? 0 : 255);
            }
        }
        return mat;
    }
}
