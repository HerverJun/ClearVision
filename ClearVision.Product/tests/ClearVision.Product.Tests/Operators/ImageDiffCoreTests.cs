using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageDiffCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndGenerationDependencies()
    {
        var type = typeof(ImageDiffOperator);

        var contractAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ImageDiffImageContractProvider));

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();

        deps.Should().Contain(typeof(ImageDiffCore));
        deps.Should().Contain(typeof(ImageDiffImageContractProvider));
        deps.Should().Contain(typeof(ImageContractVariantFactory));
        deps.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));

        var paramAttrs = type.GetCustomAttributes<OperatorParamAttribute>().ToArray();
        paramAttrs.Should().ContainSingle(p => p.Name == ImageDiffCore.ToleranceParamName && p.DataType == "double");
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28ExactVariantsPerPortWithZeroUnknownAndNoMinMaxSubstring()
    {
        var provider = new ImageDiffImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.ImageDiff,
            [ImageDiffCore.BaseImagePortName, ImageDiffCore.CompareImagePortName],
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(2);
        contracts.Select(c => c.InputPort).Should().BeEquivalentTo(
            [ImageDiffCore.BaseImagePortName, ImageDiffCore.CompareImagePortName]);

        foreach (var contract in contracts)
        {
            contract.Variants.Should().HaveCount(28);

            var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
            var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToList();

            allowed.Should().HaveCount(12);
            rejected.Should().HaveCount(16);
            contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
            contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

            foreach (var v in allowed)
            {
                if (v.Depth is ImageDiffCore.DepthCv32F or ImageDiffCore.DepthCv64F)
                {
                    v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                    v.FailureCode.Should().Be(ImageDiffCore.FailureCodeNonFiniteInput);
                }
                else
                {
                    v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.Any);
                }

                v.Condition.Should().NotContain("MinMax");
                v.OutputDepthPolicy.Should().NotContain("MinMax");
                v.DynamicRangePolicy.Should().NotContain("MinMax");
            }

            foreach (var v in rejected.Where(r => r.Channels == 2))
            {
                v.FailureCode.Should().Be(ImageDiffCore.FailureCodeChannelsUnsupported);
            }

            foreach (var v in rejected.Where(r => r.Channels != 2))
            {
                v.FailureCode.Should().Be(ImageDiffCore.FailureCodeDepthUnsupported);
            }

            contract.InputDepthPolicy.Should().NotContain("MinMax");
            contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
            contract.OutputDepthPolicy.Should().NotContain("MinMax");
            contract.DynamicRangePolicy.Should().NotContain("MinMax");
        }
    }

    [Fact]
    public void TryResolveParameters_ShouldAcceptDefaultAndValidTolerance_AndRejectInvalidOrDuplicates()
    {
        var opDefault = new Operator("ImageDiff", OperatorType.ImageDiff, 0, 0);
        ImageDiffCore.TryResolveParameters(opDefault, out var defaultParams, out var err).Should().BeTrue(err);
        defaultParams.Tolerance.Should().Be(0.0);

        var opValid = new Operator("ImageDiff", OperatorType.ImageDiff, 0, 0);
        opValid.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", string.Empty, "double", "1.5"));
        ImageDiffCore.TryResolveParameters(opValid, out var validParams, out err).Should().BeTrue(err);
        validParams.Tolerance.Should().Be(1.5);

        var opNegative = new Operator("ImageDiff", OperatorType.ImageDiff, 0, 0);
        opNegative.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", string.Empty, "double", -0.1));
        ImageDiffCore.TryResolveParameters(opNegative, out _, out err).Should().BeFalse();

        var opNaN = new Operator("ImageDiff", OperatorType.ImageDiff, 0, 0);
        opNaN.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", string.Empty, "double", "NaN"));
        ImageDiffCore.TryResolveParameters(opNaN, out _, out err).Should().BeFalse();

        var opDup = new Operator("ImageDiff", OperatorType.ImageDiff, 0, 0);
        opDup.AddParameter(new Parameter(Guid.NewGuid(), "Tolerance", "Tolerance", string.Empty, "double", 0.0));
        opDup.AddParameter(new Parameter(Guid.NewGuid(), "tolerance", "tolerance", string.Empty, "double", 1.0));
        ImageDiffCore.TryResolveParameters(opDup, out _, out err).Should().BeFalse();
        err.Should().Contain("重复");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseInPlaceAndRejectConflictingKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["baseimage"] = "a",
            ["COMPAREIMAGE"] = "b"
        };

        ImageDiffCore.TryNormalizeInputPorts(inputs, out var hadNonCanonical, out var err).Should().BeTrue(err);
        hadNonCanonical.Should().BeTrue();
        inputs.Keys.Should().BeEquivalentTo([ImageDiffCore.BaseImagePortName, ImageDiffCore.CompareImagePortName]);
        inputs[ImageDiffCore.BaseImagePortName].Should().Be("a");
        inputs[ImageDiffCore.CompareImagePortName].Should().Be("b");

        var conflicting = new Dictionary<string, object>
        {
            ["BaseImage"] = "a1",
            ["baseimage"] = "a2",
            ["CompareImage"] = "b"
        };

        ImageDiffCore.TryNormalizeInputPorts(conflicting, out _, out err).Should().BeFalse();
        err.Should().Contain("冲突");
    }

    [Fact]
    public void TryValidateImagePair_ShouldRejectSizeDepthChannelEmptyAndOversizedImages()
    {
        var base8uC3 = new ImageDiffImageSpec(16, 16, ImageDiffCore.DepthCv8U, 3);
        var ok = ImageDiffCore.TryValidateImagePair(base8uC3, base8uC3, out var plan, out var err);
        ok.Should().BeTrue(err);
        plan.TotalPixelCount.Should().Be(256L);
        plan.Depth.Should().Be(ImageDiffDepth.Cv8U);
        plan.Channels.Should().Be(3);

        // Size mismatch
        var diffSize = new ImageDiffImageSpec(16, 32, ImageDiffCore.DepthCv8U, 3);
        ImageDiffCore.TryValidateImagePair(base8uC3, diffSize, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodeSizeMismatch);

        // Depth mismatch
        var diffDepth = new ImageDiffImageSpec(16, 16, ImageDiffCore.DepthCv16U, 3);
        ImageDiffCore.TryValidateImagePair(base8uC3, diffDepth, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodeFormatMismatch);

        // Channel mismatch (C1 vs C3, C3 vs C4)
        var c1 = new ImageDiffImageSpec(16, 16, ImageDiffCore.DepthCv8U, 1);
        var c4 = new ImageDiffImageSpec(16, 16, ImageDiffCore.DepthCv8U, 4);
        ImageDiffCore.TryValidateImagePair(c1, base8uC3, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodeFormatMismatch);

        ImageDiffCore.TryValidateImagePair(base8uC3, c4, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodeFormatMismatch);

        // Empty image
        var empty = new ImageDiffImageSpec(0, 16, ImageDiffCore.DepthCv8U, 1);
        ImageDiffCore.TryValidateImagePair(empty, empty, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodeInvalidImage);

        // Oversized side and pixel budget exceeded
        var tooWide = new ImageDiffImageSpec(ImageDiffCore.MaxImageDimension + 1, 1, ImageDiffCore.DepthCv8U, 1);
        ImageDiffCore.TryValidateImagePair(tooWide, tooWide, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodePixelBudgetExceeded);

        var overBudget = new ImageDiffImageSpec(20_000, 20_000, ImageDiffCore.DepthCv8U, 1);
        ImageDiffCore.TryValidateImagePair(overBudget, overBudget, out _, out err).Should().BeFalse();
        err.Should().StartWith(ImageDiffCore.FailureCodePixelBudgetExceeded);
    }

    [Fact]
    public void ComputeDiffRate_ShouldUseLongPrecisionWithoutIntOverflow()
    {
        const long largeWidth = 50_000L;
        const long largeHeight = 50_000L;
        var totalPixels = largeWidth * largeHeight; // > int.MaxValue (2,500,000,000)

        var rate = ImageDiffCore.ComputeDiffRate(totalPixels / 4, totalPixels);
        rate.Should().BeApproximately(0.25, 1e-12);

        ImageDiffCore.ComputeDiffRate(0, totalPixels).Should().Be(0.0);
        ImageDiffCore.ComputeDiffRate(totalPixels + 100, totalPixels).Should().Be(1.0);
        ImageDiffCore.ComputeDiffRate(1, 0).Should().Be(0.0);
    }

    [Fact]
    public void CountChangedPixelsInterleaved_ShouldDetectSingleBlueStepAlphaAndSubGrayFloatDiffs()
    {
        // CV_8UC3: only blue channel differs by 1 on pixel index 1
        byte[] bgrA = [10, 20, 30, 10, 20, 30, 10, 20, 30, 10, 20, 30];
        byte[] bgrB = [10, 20, 30, 11, 20, 30, 10, 20, 30, 10, 20, 30];
        ImageDiffCore.CountChangedPixelsInterleaved<byte>(bgrA, bgrB, 2, 2, 3).Should().Be(1);
        ImageDiffCore.ComputeDiffRate(1, 4).Should().Be(0.25);

        // CV_8UC4: only alpha channel differs on 2 pixels
        byte[] bgraA = [50, 50, 50, 255, 50, 50, 50, 255];
        byte[] bgraB = [50, 50, 50, 254, 50, 50, 50, 128];
        ImageDiffCore.CountChangedPixelsInterleaved<byte>(bgraA, bgraB, 2, 1, 4).Should().Be(2);

        // CV_32FC1: sub-gray float difference (1e-6f)
        float[] fA = [0.5f, 0.5f, 0.5f, 0.5f];
        float[] fB = [0.5f, 0.5f + 1e-6f, 0.5f, 0.5f];
        ImageDiffCore.CountChangedPixelsInterleaved<float>(fA, fB, 2, 2, 1).Should().Be(1);
        ImageDiffCore.CountChangedPixelsInterleaved<float>(fA, fB, 2, 2, 1, tolerance: 1e-5).Should().Be(0);
    }
}
