using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class GlcmTextureCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_ExactContractProvider_GenerationDependencies_AndPorts()
    {
        var operatorClrType = typeof(GlcmTextureOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(GlcmTextureExactImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(GlcmTextureCore),
            typeof(GlcmTextureExactImageContractProvider),
            typeof(GlcmTexture),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.GlcmTexture);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal(
            "Contrast",
            "Correlation",
            "Energy",
            "Homogeneity",
            "Entropy",
            "PerDirection");
        metadata.Parameters.Select(p => p.Name).Should().Equal(
            "Levels",
            "Distance",
            "DirectionsDeg",
            "Symmetric",
            "Normalize",
            "RoiX",
            "RoiY",
            "RoiW",
            "RoiH");
    }

    [Fact]
    public void ExactImageContractProvider_ShouldCoverAll28Variants_ZeroUnknown_RejectNonFinite32F_AndContainNoMinMax()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(GlcmTextureOperator),
            OperatorType.GlcmTexture);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        var twoChannelRejected = contract.Variants.Where(v =>
            v.Depth is "CV_8U" or "CV_16U" or "CV_32F" && v.Channels == 2).ToArray();
        twoChannelRejected.Should().HaveCount(3);
        twoChannelRejected.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.Verification == ImageContractVerification.VerifiedRejection &&
            v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var unsupportedDepthRejected = contract.Variants.Where(v =>
            v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F").ToArray();
        unsupportedDepthRejected.Should().HaveCount(16);
        unsupportedDepthRejected.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.Verification == ImageContractVerification.VerifiedRejection &&
            v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Theory]
    [InlineData("CV_8U", 1, true)]
    [InlineData("CV_8U", 3, true)]
    [InlineData("CV_8U", 4, true)]
    [InlineData("CV_16U", 1, true)]
    [InlineData("CV_16U", 3, true)]
    [InlineData("CV_16U", 4, true)]
    [InlineData("CV_32F", 1, true)]
    [InlineData("CV_32F", 3, true)]
    [InlineData("CV_32F", 4, true)]
    [InlineData("CV_8U", 2, false)]
    [InlineData("CV_16U", 2, false)]
    [InlineData("CV_32F", 2, false)]
    [InlineData("CV_8S", 1, false)]
    [InlineData("CV_16S", 1, false)]
    [InlineData("CV_32S", 1, false)]
    [InlineData("CV_64F", 1, false)]
    public void IsSupportedImageLayout_ShouldMatchExactContract(string depth, int channels, bool expectedSupported)
    {
        var ok = GlcmTextureCore.IsSupportedImageLayout(depth, channels, out var error);
        ok.Should().Be(expectedSupported);
        if (expectedSupported)
        {
            error.Should().BeEmpty();
        }
        else
        {
            error.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void ValidateParameters_WithValidAndModuloDirections_ShouldSucceedUnderCommaDecimalCulture()
    {
        var sut = new GlcmTextureOperator(NullLogger<GlcmTextureOperator>.Instance);
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var defaultOp = new Operator("glcm_default", OperatorType.GlcmTexture, 0, 0);
            sut.ValidateParameters(defaultOp).IsValid.Should().BeTrue();

            using var jsonDoc = JsonDocument.Parse("""{"levels": 32.0, "dist": 4, "dirs": "360, 405, -270, -225", "sym": false, "norm": true, "x": 10, "y": 20, "w": 0, "h": 64}""");
            var root = jsonDoc.RootElement;

            var configuredOp = new Operator("glcm_cfg", OperatorType.GlcmTexture, 0, 0);
            configuredOp.AddParameter(TestHelpers.CreateParameter("Levels", root.GetProperty("levels").Clone(), "int"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("Distance", root.GetProperty("dist").Clone(), "int"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("DirectionsDeg", root.GetProperty("dirs").Clone(), "string"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("Symmetric", root.GetProperty("sym").Clone(), "bool"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("Normalize", root.GetProperty("norm").Clone(), "bool"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("RoiX", root.GetProperty("x").Clone(), "int"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("RoiY", root.GetProperty("y").Clone(), "int"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("RoiW", root.GetProperty("w").Clone(), "int"));
            configuredOp.AddParameter(TestHelpers.CreateParameter("RoiH", root.GetProperty("h").Clone(), "int"));

            sut.ValidateParameters(configuredOp).IsValid.Should().BeTrue();
            GlcmTextureCore.TryParseParameters(configuredOp, out var parsed, out var err).Should().BeTrue(err);
            parsed.Levels.Should().Be(32);
            parsed.Distance.Should().Be(4);
            parsed.CanonicalDirectionsText.Should().Be("0,45,90,135");
            parsed.Symmetric.Should().BeFalse();
            parsed.Normalize.Should().BeTrue();
            parsed.RoiX.Should().Be(10);
            parsed.RoiY.Should().Be(20);
            parsed.RoiW.Should().Be(0);
            parsed.RoiH.Should().Be(64);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData("Levels", 1)]
    [InlineData("Levels", -5)]
    [InlineData("Levels", 257)]
    [InlineData("Levels", "16.5")]
    [InlineData("Levels", "1,000")]
    [InlineData("Levels", true)]
    [InlineData("Distance", 0)]
    [InlineData("Distance", -3)]
    [InlineData("Distance", 65)]
    [InlineData("Distance", "2.25")]
    [InlineData("Distance", "1,000")]
    [InlineData("Distance", false)]
    [InlineData("RoiX", -1)]
    [InlineData("RoiY", -2)]
    [InlineData("RoiW", -10)]
    [InlineData("RoiH", -4)]
    [InlineData("RoiX", "12.5")]
    [InlineData("RoiW", "1,024")]
    [InlineData("RoiH", true)]
    [InlineData("Symmetric", 1)]
    [InlineData("Symmetric", "yes")]
    [InlineData("Normalize", 0)]
    [InlineData("Normalize", "1")]
    [InlineData("DirectionsDeg", "30")]
    [InlineData("DirectionsDeg", "0,180")]
    [InlineData("DirectionsDeg", "0,0")]
    [InlineData("DirectionsDeg", "0,360")]
    [InlineData("DirectionsDeg", "45,-315")]
    [InlineData("DirectionsDeg", "0,,45")]
    [InlineData("DirectionsDeg", "0,")]
    [InlineData("DirectionsDeg", ",")]
    [InlineData("DirectionsDeg", "45.5")]
    [InlineData("DirectionsDeg", true)]
    public void ValidateParameters_WithInvalidValues_ShouldFailClosedWithoutSilentClamping(string paramName, object invalidValue)
    {
        var sut = new GlcmTextureOperator(NullLogger<GlcmTextureOperator>.Instance);
        var op = new Operator("glcm_bad", OperatorType.GlcmTexture, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue));

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse($"parameter '{paramName}' with value '{invalidValue}' must be rejected");
        validation.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void TryResolveRoi_ShouldExpandZeroWidthHeight_ClipRightBottomBoundary_AndRejectOutOfBoundsOrigin()
    {
        GlcmTextureCore.TryResolveRoi(10, 20, 0, 0, 100, 80, out var fullTail, out var err1)
            .Should().BeTrue(err1);
        fullTail.Should().Be(new GlcmTextureRoiRect(10, 20, 90, 60));

        GlcmTextureCore.TryResolveRoi(70, 50, 100, 100, 100, 80, out var clipped, out var err2)
            .Should().BeTrue(err2);
        clipped.Should().Be(new GlcmTextureRoiRect(70, 50, 30, 30));

        GlcmTextureCore.TryResolveRoi(100, 10, 20, 20, 100, 80, out _, out var errX)
            .Should().BeFalse();
        errX.Should().Contain("ROI");

        GlcmTextureCore.TryResolveRoi(10, 80, 20, 20, 100, 80, out _, out var errY)
            .Should().BeFalse();
        errY.Should().Contain("ROI");
    }

    [Fact]
    public void TryCompute_WhenAnyDirectionHasZeroValidPairs_ShouldFailClosedInsteadOfAveragingZeros()
    {
        var flatStrip = Enumerable.Repeat((byte)128, 10 * 2).ToArray();
        GlcmTextureCore.TryParseDirections("0,90", out var bothDirs, out _, out _).Should().BeTrue();
        GlcmTextureCore.TryParseDirections("0", out var horizontalOnly, out _, out _).Should().BeTrue();

        // Height = 2 with Distance = 2 gives 0 pairs along 90° (dy = -2).
        GlcmTextureCore.TryComputeFromUInt8(
                flatStrip,
                width: 10,
                height: 2,
                levels: 16,
                distance: 2,
                directions: bothDirs,
                symmetric: true,
                normalize: true,
                out _,
                out var failError)
            .Should().BeFalse();
        failError.Should().Contain("too small").And.Contain("90°");

        // Horizontal-only (0°, dx = 2, dy = 0) has (10 - 2) * 2 = 16 valid pairs.
        GlcmTextureCore.TryComputeFromUInt8(
                flatStrip,
                width: 10,
                height: 2,
                levels: 16,
                distance: 2,
                directions: horizontalOnly,
                symmetric: true,
                normalize: true,
                out var okResult,
                out var okError)
            .Should().BeTrue(okError);
        okResult.Mean.Energy.Should().Be(1.0);
        okResult.Mean.Homogeneity.Should().Be(1.0);
        okResult.Mean.Entropy.Should().Be(0.0);
    }

    [Fact]
    public void Compute_OnConstantBuffers_Across8U16U32F_ShouldGuaranteeNonNegativeZeroEntropy_AndZeroCorrelation()
    {
        // 8x8 with Distance=1 along 45° asymmetric has 7*7 = 49 pairs (where 49.0 * (1.0/49.0) != 1.0 in IEEE-754).
        var constant8U = Enumerable.Repeat((byte)255, 8 * 8).ToArray();
        GlcmTextureCore.TryComputeFromUInt8(
                constant8U,
                width: 8,
                height: 8,
                levels: 16,
                distance: 1,
                directions: null,
                symmetric: false,
                normalize: true,
                out var res8U,
                out var err8U)
            .Should().BeTrue(err8U);

        res8U.Mean.Contrast.Should().Be(0.0);
        res8U.Mean.Correlation.Should().Be(0.0);
        res8U.Mean.Energy.Should().Be(1.0);
        res8U.Mean.Homogeneity.Should().Be(1.0);
        res8U.Mean.Entropy.Should().Be(0.0);
        res8U.PerDirection.Values.Should().OnlyContain(f =>
            f.Entropy >= 0.0 &&
            f.Entropy == 0.0 &&
            f.Correlation == 0.0 &&
            double.IsFinite(f.Correlation));

        var constant16U = Enumerable.Repeat((ushort)32768, 8 * 8).ToArray();
        GlcmTextureCore.TryComputeFromUInt16(
                constant16U,
                width: 8,
                height: 8,
                levels: 64,
                distance: 1,
                directions: null,
                symmetric: true,
                normalize: true,
                out var res16U,
                out var err16U)
            .Should().BeTrue(err16U);
        res16U.Mean.Entropy.Should().Be(0.0);
        res16U.Mean.Correlation.Should().Be(0.0);
        res16U.Mean.Energy.Should().Be(1.0);
        res16U.Mean.Homogeneity.Should().Be(1.0);

        var constant32F = Enumerable.Repeat(-42.75f, 8 * 8).ToArray();
        GlcmTextureCore.TryComputeFromFloat32(
                constant32F,
                width: 8,
                height: 8,
                levels: 32,
                distance: 1,
                directions: null,
                symmetric: true,
                normalize: true,
                out var res32F,
                out var err32F)
            .Should().BeTrue(err32F);
        res32F.Mean.Contrast.Should().Be(0.0);
        res32F.Mean.Correlation.Should().Be(0.0);
        res32F.Mean.Energy.Should().Be(1.0);
        res32F.Mean.Homogeneity.Should().Be(1.0);
        res32F.Mean.Entropy.Should().Be(0.0);
    }

    [Fact]
    public void Compute_OnUnitCheckerboard_ShouldMatchExactAnalyticalHaralickOracle()
    {
        const int width = 8;
        const int height = 8;
        const int levels = 16;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = ((x + y) & 1) == 0 ? (byte)0 : (byte)255;
            }
        }

        GlcmTextureCore.TryComputeFromUInt8(
                pixels,
                width,
                height,
                levels,
                distance: 1,
                directions: null,
                symmetric: true,
                normalize: true,
                out var result,
                out var error)
            .Should().BeTrue(error);

        var dir0 = result.PerDirection[new GlcmDirection(1, 0, 0)];
        var dir45 = result.PerDirection[new GlcmDirection(1, -1, 45)];
        var dir90 = result.PerDirection[new GlcmDirection(0, -1, 90)];
        var dir135 = result.PerDirection[new GlcmDirection(-1, -1, 135)];

        // 0° and 90° have 7*8 = 56 pairs transitioning exclusively between bins 0 and 15: P(0,15)=0.5, P(15,0)=0.5.
        foreach (var axial in new[] { dir0, dir90 })
        {
            axial.Contrast.Should().BeApproximately(225.0, 1e-12);
            axial.Correlation.Should().BeApproximately(-1.0, 1e-12);
            axial.Correlation.Should().BeInRange(-1.0, 1.0);
            axial.Energy.Should().BeApproximately(0.5, 1e-12);
            axial.Homogeneity.Should().BeApproximately(1.0 / 16.0, 1e-12);
            axial.Entropy.Should().BeApproximately(Math.Log(2.0), 1e-12);
        }

        // 45° and 135° have 7*7 = 49 diagonal pairs (25 of one parity, 24 of the other):
        // diagonal weights are {24/49, 25/49}.
        const double pA = 24.0 / 49.0;
        const double pB = 25.0 / 49.0;
        const double expectedDiagEnergy = (pA * pA) + (pB * pB); // 1201 / 2401
        var expectedDiagEntropy = -(pA * Math.Log(pA)) - (pB * Math.Log(pB));

        foreach (var diag in new[] { dir45, dir135 })
        {
            diag.Contrast.Should().BeApproximately(0.0, 1e-12);
            diag.Correlation.Should().BeApproximately(1.0, 1e-12);
            diag.Correlation.Should().BeInRange(-1.0, 1.0);
            diag.Energy.Should().BeApproximately(expectedDiagEnergy, 1e-12);
            diag.Homogeneity.Should().BeApproximately(1.0, 1e-12);
            diag.Entropy.Should().BeApproximately(expectedDiagEntropy, 1e-12);
        }

        result.Mean.Contrast.Should().BeApproximately(112.5, 1e-12);
        result.Mean.Correlation.Should().BeApproximately(0.0, 1e-12);
        result.Mean.Energy.Should().BeApproximately(0.5 * (0.5 + expectedDiagEnergy), 1e-12);
        result.Mean.Homogeneity.Should().BeApproximately(0.5 * ((1.0 / 16.0) + 1.0), 1e-12);
        result.Mean.Entropy.Should().BeApproximately(0.5 * (Math.Log(2.0) + expectedDiagEntropy), 1e-12);
    }

    [Fact]
    public void Compute_SymmetricVsAsymmetric_AndUnnormalizedMode_ShouldMaintainValidCorrelationAndEntropy()
    {
        // 2x4 vertical split: left column = 0 (bin 0), right column = 255 (bin 1) at Levels = 2.
        var stepImage = new byte[]
        {
            0, 255,
            0, 255,
            0, 255,
            0, 255
        };
        var dir0 = new[] { new GlcmDirection(1, 0, 0) };

        // Asymmetric: 4 ordered pairs, all (0 -> 1) => single entry P(0, 1) = 1.0, sigx = 0, sigy = 0.
        GlcmTextureCore.TryComputeFromUInt8(
                stepImage, 2, 4, levels: 2, distance: 1, dir0, symmetric: false, normalize: true,
                out var asymNorm, out var err1)
            .Should().BeTrue(err1);
        asymNorm.Mean.Contrast.Should().BeApproximately(1.0, 1e-12);
        asymNorm.Mean.Energy.Should().BeApproximately(1.0, 1e-12);
        asymNorm.Mean.Homogeneity.Should().BeApproximately(0.5, 1e-12);
        asymNorm.Mean.Entropy.Should().Be(0.0);
        asymNorm.Mean.Correlation.Should().Be(0.0);

        // Symmetric + Unnormalized: counts[0,1] = 4, counts[1,0] = 4 (totalWeight = 8).
        GlcmTextureCore.TryComputeFromUInt8(
                stepImage, 2, 4, levels: 2, distance: 1, dir0, symmetric: true, normalize: false,
                out var symRaw, out var err2)
            .Should().BeTrue(err2);
        symRaw.Mean.Contrast.Should().BeApproximately(8.0, 1e-12);
        symRaw.Mean.Energy.Should().BeApproximately(32.0, 1e-12); // 4^2 + 4^2
        symRaw.Mean.Homogeneity.Should().BeApproximately(4.0, 1e-12); // (4 + 4) / 2
        symRaw.Mean.Correlation.Should().BeApproximately(-1.0, 1e-12);
        symRaw.Mean.Entropy.Should().BeApproximately(Math.Log(2.0), 1e-12);
    }

    [Fact]
    public void Quantize16U_And_Float32_ShouldAvoid8BitStaircaseArtifacts_AndRejectNonFiniteFloats()
    {
        // At Levels=200 over 16U [0, 65536), bin width is 327.68:
        // v1=192 -> bin 0, v2=384 -> bin 1. An intermediate 8U round(v*255/65535) collapsed both to byte 1 -> bin 0!
        var fine16U = new ushort[]
        {
            192, 384, 192, 65535,
            384, 192, 384, 0
        };
        var q16 = GlcmTextureCore.QuantizeUInt16(fine16U, levels: 200);
        q16[0].Should().Be(0);
        q16[1].Should().Be(1);
        q16[3].Should().Be(199);
        q16[7].Should().Be(0);

        // Low-noise 16U plateau within a single 256-level bin ([117*256=29952 .. 30207]) must have 0 contrast.
        var plateau16U = new ushort[]
        {
            30000, 30010, 30000, 30010,
            30010, 30000, 30010, 30000
        };
        var dir0 = new[] { new GlcmDirection(1, 0, 0) };
        GlcmTextureCore.TryComputeFromUInt16(
                plateau16U, 4, 2, levels: 256, distance: 1, dir0, symmetric: true, normalize: true,
                out var plateauRes, out var plateauErr)
            .Should().BeTrue(plateauErr);
        plateauRes.Mean.Contrast.Should().Be(0.0);

        // Float32 at Levels=200 over [0.0f, 1.0f]: 0.003f -> bin 0, 0.0055f -> bin 1 (old 8U intermediate collapsed both to byte 1 -> bin 0).
        var fine32F = new float[] { 0.0f, 0.003f, 0.0055f, 1.0f };
        GlcmTextureCore.TryQuantizeFloat32(fine32F, levels: 200, out var q32, out var q32Err)
            .Should().BeTrue(q32Err);
        q32[0].Should().Be(0);
        q32[1].Should().Be(0);
        q32[2].Should().Be(1);
        q32[3].Should().Be(199);

        // Extreme finite float range [-1e30f, +1e30f] must not overflow span calculation.
        var extreme32F = new float[] { -1e30f, 1e30f, -1e30f, 1e30f };
        GlcmTextureCore.TryComputeFromFloat32(
                extreme32F, 2, 2, levels: 16, distance: 1, dir0, symmetric: true, normalize: true,
                out var extremeRes, out var extremeErr)
            .Should().BeTrue(extremeErr);
        extremeRes.Mean.Contrast.Should().BeApproximately(225.0, 1e-12);

        // NaN, +Infinity, and -Infinity must be rejected fail-closed with IMAGE_NONFINITE_INPUT.
        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var bad = new float[] { 0.0f, 0.5f, nonFinite, 1.0f };
            GlcmTextureCore.TryComputeFromFloat32(
                    bad, 2, 2, levels: 16, distance: 1, dir0, symmetric: true, normalize: true,
                    out _, out var badErr)
                .Should().BeFalse();
            badErr.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
    }
}
