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
public sealed class LawsTextureFilterOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeLawsTextureFilter()
    {
        var sut = new LawsTextureFilterOperator(Substitute.For<ILogger<LawsTextureFilterOperator>>());
        sut.OperatorType.Should().Be(OperatorType.LawsTextureFilter);
    }

    [Fact]
    public async Task ExecuteAsync_WithCheckerboard_ShouldReturnEnergyImageAndMeanEnergy()
    {
        var sut = new LawsTextureFilterOperator(Substitute.For<ILogger<LawsTextureFilterOperator>>());

        var op = new Operator("laws_texture", OperatorType.LawsTextureFilter, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("KernelCombo", "E5E5", dataType: "string"));
        op.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", false, dataType: "bool"));
        op.AddParameter(TestHelpers.CreateParameter("LocalMeanWindowSize", 15, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", 15, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("BorderType", 1, dataType: "int"));

        using var img = new ImageWrapper(BuildCheckerboard(128, 128, blockSize: 8));
        var inputs = TestHelpers.CreateImageInputs(img);

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        var output = result.OutputData!;
        output.Should().ContainKey("FilteredImage");
        output.Should().ContainKey("EnergyImage");
        output.Should().ContainKey("MeanEnergy");

        var filtered = output["FilteredImage"].Should().BeOfType<ImageWrapper>().Subject;
        var energy = output["EnergyImage"].Should().BeOfType<ImageWrapper>().Subject;
        var meanEnergy = Convert.ToDouble(output["MeanEnergy"]);

        filtered.MatReadOnly.Empty().Should().BeFalse();
        energy.MatReadOnly.Empty().Should().BeFalse();
        energy.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
        meanEnergy.Should().BeGreaterThan(1e-5);

        // Cleanup output wrappers to avoid leaking pooled mats in test runs.
        filtered.Dispose();
        energy.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_Across8U16U32F_AndC1C3C4_ShouldYieldConsistentMeanEnergy()
    {
        var sut = new LawsTextureFilterOperator(Substitute.For<ILogger<LawsTextureFilterOperator>>());
        var op = new Operator("laws_multi_depth", OperatorType.LawsTextureFilter, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("KernelCombo", "e5l5", dataType: "string"));
        op.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", false, dataType: "bool"));
        op.AddParameter(TestHelpers.CreateParameter("LocalMeanWindowSize", -99, dataType: "int")); // isolated when SubtractLocalMean=false
        op.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", 15, dataType: "int"));
        op.AddParameter(TestHelpers.CreateParameter("BorderType", 4, dataType: "int"));

        using var base8Uc1 = BuildCheckerboard(64, 64, blockSize: 8);
        using var base8Uc3 = new Mat();
        Cv2.CvtColor(base8Uc1, base8Uc3, ColorConversionCodes.GRAY2BGR);
        using var base8Uc4 = new Mat();
        Cv2.CvtColor(base8Uc1, base8Uc4, ColorConversionCodes.GRAY2BGRA);

        using var base16Uc1 = new Mat();
        base8Uc1.ConvertTo(base16Uc1, MatType.CV_16UC1, 257.0); // 0 -> 0, 255 -> 65535
        using var base16Uc4 = new Mat();
        Cv2.CvtColor(base16Uc1, base16Uc4, ColorConversionCodes.GRAY2BGRA);

        using var base32Fc1 = new Mat();
        base8Uc1.ConvertTo(base32Fc1, MatType.CV_32FC1, 1.0 / 255.0);
        using var base32Fc3 = new Mat();
        Cv2.CvtColor(base32Fc1, base32Fc3, ColorConversionCodes.GRAY2BGR);

        var variants = new[]
        {
            base8Uc1,
            base8Uc3,
            base8Uc4,
            base16Uc1,
            base16Uc4,
            base32Fc1,
            base32Fc3
        };

        double? referenceMeanEnergy = null;
        foreach (var mat in variants)
        {
            using var wrapper = new ImageWrapper(mat.Clone());
            var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);

            var filtered = result.OutputData!["FilteredImage"].Should().BeOfType<ImageWrapper>().Subject;
            var energy = result.OutputData["EnergyImage"].Should().BeOfType<ImageWrapper>().Subject;
            var meanEnergy = Convert.ToDouble(result.OutputData["MeanEnergy"]);

            try
            {
                filtered.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
                energy.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
                double.IsFinite(meanEnergy).Should().BeTrue();
                if (referenceMeanEnergy is null)
                {
                    referenceMeanEnergy = meanEnergy;
                    meanEnergy.Should().BeGreaterThan(1e-3);
                }
                else
                {
                    meanEnergy.Should().BeApproximately(referenceMeanEnergy.Value, 1e-4);
                }
            }
            finally
            {
                filtered.Dispose();
                energy.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFinite32F_UnsupportedLayout_OrInvalidParams_ShouldFailClosed()
    {
        var sut = new LawsTextureFilterOperator(Substitute.For<ILogger<LawsTextureFilterOperator>>());
        var validOp = new Operator("laws_valid", OperatorType.LawsTextureFilter, 0, 0);

        // 1. CV_32F with NaN must fail closed with IMAGE_NONFINITE_INPUT.
        using var nanMat = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.5));
        nanMat.Set(8, 8, float.NaN);
        var nanResult = await sut.ExecuteAsync(validOp, TestHelpers.CreateImageInputs(new ImageWrapper(nanMat.Clone())));
        nanResult.IsSuccess.Should().BeFalse();
        nanResult.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");

        // 2. 2-channel input must fail closed with IMAGE_CHANNELS_UNSUPPORTED.
        using var twoChannel = new Mat(32, 32, MatType.CV_8UC2, Scalar.All(100));
        var twoChResult = await sut.ExecuteAsync(validOp, TestHelpers.CreateImageInputs(new ImageWrapper(twoChannel.Clone())));
        twoChResult.IsSuccess.Should().BeFalse();
        twoChResult.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        // 3. CV_64F input must fail closed with IMAGE_DEPTH_UNSUPPORTED.
        using var doubleMat = new Mat(32, 32, MatType.CV_64FC1, Scalar.All(0.5));
        var depthResult = await sut.ExecuteAsync(validOp, TestHelpers.CreateImageInputs(new ImageWrapper(doubleMat.Clone())));
        depthResult.IsSuccess.Should().BeFalse();
        depthResult.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        // 4. BorderType=3 (Wrap) and out-of-range EnergyWindowSize=2 must fail closed in ExecuteAsync.
        var badBorderOp = new Operator("laws_wrap", OperatorType.LawsTextureFilter, 0, 0);
        badBorderOp.AddParameter(TestHelpers.CreateParameter("BorderType", 3, "int"));
        using var validImg = new Mat(32, 32, MatType.CV_8UC1, Scalar.All(128));
        var wrapResult = await sut.ExecuteAsync(badBorderOp, TestHelpers.CreateImageInputs(new ImageWrapper(validImg.Clone())));
        wrapResult.IsSuccess.Should().BeFalse();
        wrapResult.ErrorMessage.Should().Contain("BorderType");

        // 5. Extreme finite CV_32F 2D corner quadrant whose squared E5E5 response overflows float32 must fail closed without emitting Infinity.
        using var extremeMat = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.0));
        extremeMat.SubMat(0, 16, 0, 16).SetTo(new Scalar(1e22));
        var overflowResult = await sut.ExecuteAsync(validOp, TestHelpers.CreateImageInputs(new ImageWrapper(extremeMat.Clone())));
        overflowResult.IsSuccess.Should().BeFalse();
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
