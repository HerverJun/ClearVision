using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class AdaptiveThresholdCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_GenerationDependencies_ParameterBounds_AndImageContract()
    {
        var operatorClrType = typeof(AdaptiveThresholdOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(AdaptiveThresholdImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(AdaptiveThresholdCore),
            typeof(AdaptiveThresholdImageContractProvider),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.AdaptiveThreshold);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Image");

        var paramsByName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        paramsByName["MaxValue"].MinValue.Should().Be(AdaptiveThresholdCore.MinMaxValue);
        paramsByName["MaxValue"].MaxValue.Should().Be(AdaptiveThresholdCore.MaxMaxValue);
        paramsByName["BlockSize"].MinValue.Should().Be(AdaptiveThresholdCore.MinBlockSize);
        paramsByName["BlockSize"].MaxValue.Should().Be(AdaptiveThresholdCore.MaxBlockSize);
        paramsByName["C"].MinValue.Should().Be(AdaptiveThresholdCore.MinC);
        paramsByName["C"].MaxValue.Should().Be(AdaptiveThresholdCore.MaxC);
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28ExactVariants_ZeroUnknown_AndNoMinMaxPolicy()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(AdaptiveThresholdOperator),
            OperatorType.AdaptiveThreshold);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Where(v => v.Channels == 1)
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedSupport);
        allowed.Where(v => v.Channels is 3 or 4)
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == AdaptiveThresholdCore.FailureCodeNonFiniteInput);

        var twoChannelRejected = contract.Variants.Where(v =>
            v.Depth is "CV_8U" or "CV_16U" or "CV_32F" && v.Channels == 2).ToArray();
        twoChannelRejected.Should().HaveCount(3);
        twoChannelRejected.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.Verification == ImageContractVerification.VerifiedRejection &&
            v.FailureCode == AdaptiveThresholdCore.FailureCodeChannelsUnsupported);

        var unsupportedDepthRejected = contract.Variants.Where(v =>
            v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F").ToArray();
        unsupportedDepthRejected.Should().HaveCount(16);
        unsupportedDepthRejected.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.Verification == ImageContractVerification.VerifiedRejection &&
            v.FailureCode == AdaptiveThresholdCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void ValidateParameters_ShouldRejectEvenOutOfBoundsFractionalBoolAndThousandsBlockSize()
    {
        var sut = new AdaptiveThresholdOperator(NullLogger<AdaptiveThresholdOperator>.Instance);

        object[] invalidBlockSizes =
        [
            -5, 0, 1, 2, 4, 10, 50, 52, 100, 254, 256, 257, 1001,
            3.5, 11.25f, "4", "10", "11.5", "1,011", "11,0", "NaN", "Infinity", "", "   ", true, false
        ];

        foreach (var badBlock in invalidBlockSizes)
        {
            var op = CreateOperator(("BlockSize", badBlock, "int"));
            AdaptiveThresholdCore.TryParseParameters(op, out _, out var coreError)
                .Should().BeFalse($"BlockSize={badBlock} must be rejected");
            coreError.Should().Contain("BlockSize");
            sut.ValidateParameters(op).IsValid.Should().BeFalse($"BlockSize={badBlock} must fail ValidateParameters");
        }

        object[] validBlockSizes = [3, 5, 11, 51, 101, 255, 11.0, "3", "21", "255", "15.0"];
        foreach (var goodBlock in validBlockSizes)
        {
            var op = CreateOperator(("BlockSize", goodBlock, "int"));
            AdaptiveThresholdCore.TryParseParameters(op, out var parsed, out var error)
                .Should().BeTrue($"BlockSize={goodBlock} should succeed: {error}");
            (parsed.BlockSize % 2).Should().Be(1);
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }
    }

    [Fact]
    public void ValidateParameters_ShouldRejectInvalidMaxValue_C_AdaptiveMethod_AndThresholdType()
    {
        var sut = new AdaptiveThresholdOperator(NullLogger<AdaptiveThresholdOperator>.Instance);

        object[] invalidMaxValues =
        [
            -0.001, -1.0, 255.001, 65535.0,
            "NaN", "Infinity", "-Infinity", "∞", "-∞", "1,000", "128,5", "", "abc", true, false
        ];
        foreach (var badMax in invalidMaxValues)
        {
            var op = CreateOperator(("MaxValue", badMax, "double"));
            sut.ValidateParameters(op).IsValid.Should().BeFalse($"MaxValue={badMax} must fail");
        }

        object[] invalidCs =
        [
            -65535.1, 65535.1,
            "NaN", "Infinity", "-Infinity", "∞", "-∞", "1,000", "2,5", "", "bad", true, false
        ];
        foreach (var badC in invalidCs)
        {
            var op = CreateOperator(("C", badC, "double"));
            sut.ValidateParameters(op).IsValid.Should().BeFalse($"C={badC} must fail");
        }

        object[] invalidMethods = ["", "   ", "Median", "Bilateral", "Box", "Gaussian|Invalid", 0, 1, true];
        foreach (var badMethod in invalidMethods)
        {
            var op = CreateOperator(("AdaptiveMethod", badMethod, "enum"));
            sut.ValidateParameters(op).IsValid.Should().BeFalse($"AdaptiveMethod={badMethod} must fail");
        }

        object[] invalidTypes = ["", "   ", "Otsu", "Triangle", "Trunc", "ToZero", "Binary|Invalid", 0, 1, false];
        foreach (var badType in invalidTypes)
        {
            var op = CreateOperator(("ThresholdType", badType, "enum"));
            sut.ValidateParameters(op).IsValid.Should().BeFalse($"ThresholdType={badType} must fail");
        }

        // Also verify direct struct-level non-finite float rejection in managed kernels
        var sample8 = new byte[9];
        foreach (var nonFinite in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var badMaxStruct = new AdaptiveThresholdParameters(
                nonFinite, AdaptiveThresholdKernelMethod.Gaussian, "Gaussian", AdaptiveThresholdPolarity.Binary, "Binary", 3, 2.0);
            AdaptiveThresholdCore.TryApplyByte(sample8, 3, 3, badMaxStruct, out _, out _).Should().BeFalse();

            var badCStruct = new AdaptiveThresholdParameters(
                255.0, AdaptiveThresholdKernelMethod.Gaussian, "Gaussian", AdaptiveThresholdPolarity.Binary, "Binary", 3, nonFinite);
            AdaptiveThresholdCore.TryApplyByte(sample8, 3, 3, badCStruct, out _, out _).Should().BeFalse();
        }
    }

    [Fact]
    public void ParameterParsing_UnderDeDeAndTrTrCultures_ShouldBeStrictlyCultureInvariant()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var cultureName in new[] { "de-DE", "tr-TR" })
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;

                using var jsonDoc = JsonDocument.Parse("""
                {
                    "maxVal": "200.5",
                    "method": "GAUSSIAN",
                    "polarity": "BINARYINV",
                    "block": 21.0,
                    "c": -12.75
                }
                """);

                var op = CreateOperator(
                    ("MaxValue", jsonDoc.RootElement.GetProperty("maxVal"), "double"),
                    ("AdaptiveMethod", jsonDoc.RootElement.GetProperty("method"), "enum"),
                    ("ThresholdType", jsonDoc.RootElement.GetProperty("polarity"), "enum"),
                    ("BlockSize", jsonDoc.RootElement.GetProperty("block"), "int"),
                    ("C", jsonDoc.RootElement.GetProperty("c"), "double"));

                AdaptiveThresholdCore.TryParseParameters(op, out var parsed, out var error)
                    .Should().BeTrue($"{cultureName}: {error}");
                parsed.MaxValue.Should().Be(200.5);
                parsed.AdaptiveMethod.Should().Be(AdaptiveThresholdKernelMethod.Gaussian);
                parsed.CanonicalAdaptiveMethod.Should().Be("Gaussian");
                parsed.ThresholdType.Should().Be(AdaptiveThresholdPolarity.BinaryInv);
                parsed.CanonicalThresholdType.Should().Be("BinaryInv");
                parsed.BlockSize.Should().Be(21);
                parsed.C.Should().Be(-12.75);

                // Localized comma decimals and thousands separators must fail closed even under de-DE / tr-TR.
                AdaptiveThresholdCore.TryParseParameters(
                    CreateOperator(("C", "2,5", "double")), out _, out _).Should().BeFalse();
                AdaptiveThresholdCore.TryParseParameters(
                    CreateOperator(("MaxValue", "128,5", "double")), out _, out _).Should().BeFalse();
                AdaptiveThresholdCore.TryParseParameters(
                    CreateOperator(("BlockSize", "1,011", "int")), out _, out _).Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void GaussianKernel_AndSeparableReplicateBorderMean_ShouldMatchOpenCvAnalyticalTruth()
    {
        AdaptiveThresholdCore.ComputeGaussianSigma(3).Should().BeApproximately(0.8, 1e-15);
        AdaptiveThresholdCore.ComputeGaussianSigma(5).Should().BeApproximately(1.1, 1e-15);
        AdaptiveThresholdCore.ComputeGaussianSigma(7).Should().BeApproximately(1.4, 1e-15);
        AdaptiveThresholdCore.ComputeGaussianSigma(11).Should().BeApproximately(2.0, 1e-15);

        foreach (var blockSize in new[] { 3, 5, 11, 21, 51, 101, 255 })
        {
            var kernel = AdaptiveThresholdCore.CreateGaussianKernel1D(blockSize);
            kernel.Should().HaveCount(blockSize);
            kernel.Sum().Should().BeApproximately(1.0, 1e-15);
            var radius = blockSize / 2;
            for (var i = 0; i < radius; i++)
            {
                kernel[i].Should().BeGreaterThan(0.0);
                kernel[i].Should().Be(kernel[blockSize - 1 - i]);
                kernel[i].Should().BeLessThan(kernel[i + 1]);
            }
        }

        // Verify 3x3 BORDER_REPLICATE local box mean on an impulse at top-left corner (0, 0) = 90.0:
        // Replicate padding of (0,0) places 90.0 at (-1,-1), (-1,0), (0,-1), (0,0) -> 4 out of 9 taps = 40.0!
        // Center pixel (1,1) sees only (0,0) once -> 1 out of 9 taps = 10.0!
        // Bottom-right (2,2) sees 0 -> 0.0!
        double[] impulse3x3 =
        [
            90.0, 0.0, 0.0,
             0.0, 0.0, 0.0,
             0.0, 0.0, 0.0
        ];
        var meanMap = AdaptiveThresholdCore.ComputeLocalMeanMap(
            impulse3x3, 3, 3, blockSize: 3, AdaptiveThresholdKernelMethod.Mean);
        meanMap[0].Should().BeApproximately(40.0, 1e-12); // (0,0): 4 * 90 / 9
        meanMap[1].Should().BeApproximately(20.0, 1e-12); // (0,1): 2 * 90 / 9
        meanMap[4].Should().BeApproximately(10.0, 1e-12); // (1,1): 1 * 90 / 9
        meanMap[8].Should().BeApproximately(0.0, 1e-15);  // (2,2): 0
    }

    [Fact]
    public void UniformImages_ShouldRespectPolarity_AndEliminateUlpSpeckleAtZeroOffset()
    {
        // 1. Exact alignment with existing uniform 8U contract: value=128, BlockSize=3, C=2.0 -> Binary=255, BinaryInv=0
        var uniform8u = Enumerable.Repeat((byte)128, 9 * 9).ToArray();
        var binParams = new AdaptiveThresholdParameters(
            255.0, AdaptiveThresholdKernelMethod.Mean, "Mean", AdaptiveThresholdPolarity.Binary, "Binary", 3, 2.0);
        var invParams = binParams with { ThresholdType = AdaptiveThresholdPolarity.BinaryInv, CanonicalThresholdType = "BinaryInv" };

        AdaptiveThresholdCore.TryApplyByte(uniform8u, 9, 9, binParams, out var outBin, out var err1).Should().BeTrue(err1);
        outBin.Should().OnlyContain(v => v == 255);

        AdaptiveThresholdCore.TryApplyByte(uniform8u, 9, 9, invParams, out var outInv, out var err2).Should().BeTrue(err2);
        outInv.Should().OnlyContain(v => v == 0);

        // 2. At C = 0.0 across flat 16U (30000) and 32F (0.3f) images and Gaussian kernels (including BlockSize=51),
        // ULP tolerance must prevent false-positive foreground speckle: Binary -> all 0, BinaryInv -> all Foreground.
        var flat16u = Enumerable.Repeat((ushort)30000, 15 * 15).ToArray();
        var flat32f = Enumerable.Repeat(0.3f, 15 * 15).ToArray();

        foreach (var blockSize in new[] { 3, 5, 11, 21, 51 })
        {
            foreach (var method in new[] { AdaptiveThresholdKernelMethod.Mean, AdaptiveThresholdKernelMethod.Gaussian })
            {
                var pZeroBin = new AdaptiveThresholdParameters(
                    255.0, method, method.ToString(), AdaptiveThresholdPolarity.Binary, "Binary", blockSize, 0.0);
                var pZeroInv = pZeroBin with
                {
                    ThresholdType = AdaptiveThresholdPolarity.BinaryInv,
                    CanonicalThresholdType = "BinaryInv"
                };

                AdaptiveThresholdCore.TryApplyUInt16(flat16u, 15, 15, pZeroBin, out var u16Bin, out _).Should().BeTrue();
                u16Bin.Should().OnlyContain(v => v == 0, $"16U flat C=0 Binary (method={method}, B={blockSize})");

                AdaptiveThresholdCore.TryApplyUInt16(flat16u, 15, 15, pZeroInv, out var u16Inv, out _).Should().BeTrue();
                u16Inv.Should().OnlyContain(v => v == ushort.MaxValue, $"16U flat C=0 BinaryInv (method={method}, B={blockSize})");

                AdaptiveThresholdCore.TryApplyFloat32(flat32f, 15, 15, pZeroBin, out var f32Bin, out _).Should().BeTrue();
                f32Bin.Should().OnlyContain(v => v == 0.0f, $"32F flat C=0 Binary (method={method}, B={blockSize})");

                AdaptiveThresholdCore.TryApplyFloat32(flat32f, 15, 15, pZeroInv, out var f32Inv, out _).Should().BeTrue();
                f32Inv.Should().OnlyContain(v => v == 1.0f, $"32F flat C=0 BinaryInv (method={method}, B={blockSize})");
            }
        }
    }

    [Theory]
    [InlineData("Mean")]
    [InlineData("Gaussian")]
    public void HighBitDepth16U_MicroContrast30000Vs30060_UnderFull0To65535Range_ShouldNotCollapse(
        string methodName)
    {
        AdaptiveThresholdCore.TryParseAdaptiveMethod(methodName, out var method, out var canonicalMethod)
            .Should().BeTrue();

        // Regression proof against legacy 8-bit truncation bug:
        // Global image spans [0, 65535] (1 byte LSB = 257 grey levels, where 30000 and 30060 both collapsed to 117).
        // Interior 13x13 plateau is 30000 with a center micro-defect at (10, 10) = 30060 (delta = 60 < 257).
        const int width = 21;
        const int height = 21;
        var img16 = new ushort[width * height];
        Array.Fill(img16, (ushort)30000);

        // Set top-left 2x2 corner to 0 and bottom-right 2x2 corner to 65535 to force full 16-bit global dynamic range.
        img16[0] = 0;
        img16[1] = 0;
        img16[width] = 0;
        img16[width + 1] = 0;
        img16[(height * width) - 1] = ushort.MaxValue;
        img16[(height * width) - 2] = ushort.MaxValue;
        img16[((height - 1) * width) - 1] = ushort.MaxValue;
        img16[((height - 1) * width) - 2] = ushort.MaxValue;

        const int defectX = 10;
        const int defectY = 10;
        var defectIdx = (defectY * width) + defectX;
        img16[defectIdx] = 30060;

        // C = -15.0 => threshold = localMean + 15.0.
        // Inside the interior plateau (away from 2x2 corners with BlockSize = 5), localMean around (10,10) is ~30002.4..30006.
        // Defect 30060 > ~30021 -> Foreground (65535); surrounding plateau 30000 <= ~30015 -> Background (0).
        var parameters = new AdaptiveThresholdParameters(
            255.0,
            method,
            canonicalMethod,
            AdaptiveThresholdPolarity.Binary,
            "Binary",
            BlockSize: 5,
            C: -15.0);

        AdaptiveThresholdCore.TryApplyUInt16(img16, width, height, parameters, out var binary16, out var error)
            .Should().BeTrue(error);

        binary16[defectIdx].Should().Be(ushort.MaxValue, "micro-contrast 30060 vs 30000 must be preserved in 16U");

        // All surrounding pixels in the interior plateau [6..14, 6..14] except (10,10) must be suppressed to 0.
        for (var y = 6; y <= 14; y++)
        {
            for (var x = 6; x <= 14; x++)
            {
                if (x == defectX && y == defectY)
                {
                    continue;
                }

                binary16[(y * width) + x].Should().Be(0, $"plateau pixel ({x},{y}) should remain background 0");
            }
        }

        // Polarity complement & custom MaxValue scaling check (MaxValue = 127.5 -> round(127.5 / 255 * 65535) = 32768)
        var invScaledParams = parameters with
        {
            MaxValue = 127.5,
            ThresholdType = AdaptiveThresholdPolarity.BinaryInv,
            CanonicalThresholdType = "BinaryInv"
        };
        AdaptiveThresholdCore.TryApplyUInt16(img16, width, height, invScaledParams, out var inv16, out var invErr)
            .Should().BeTrue(invErr);
        inv16[defectIdx].Should().Be(0);
        inv16[(8 * width) + 8].Should().Be(32768);
        for (var i = 0; i < img16.Length; i++)
        {
            (binary16[i] > 0).Should().Be(inv16[i] == 0);
        }
    }

    [Fact]
    public void Float32_ShouldPreserveSubtleNormalizedContrast_AndRejectNonFinitePixelsFailClosed()
    {
        const int width = 15;
        const int height = 15;
        var img32 = Enumerable.Repeat(0.4500f, width * height).ToArray();
        img32[0] = 0.0f;
        img32[^1] = 1.0f;

        // Subtle delta = 0.001f (< 1/255 = 0.00392f) at center (7, 7)
        var centerIdx = (7 * width) + 7;
        img32[centerIdx] = 0.4510f;

        var parameters = new AdaptiveThresholdParameters(
            127.5, // Scaled float32 foreground = 127.5 / 255.0 = 0.5f
            AdaptiveThresholdKernelMethod.Gaussian,
            "Gaussian",
            AdaptiveThresholdPolarity.Binary,
            "Binary",
            BlockSize: 5,
            C: -0.0003);

        AdaptiveThresholdCore.TryApplyFloat32(img32, width, height, parameters, out var out32, out var error)
            .Should().BeTrue(error);
        out32[centerIdx].Should().BeApproximately(0.5f, 1e-6f);
        out32[(5 * width) + 5].Should().Be(0.0f);

        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            foreach (var badIdx in new[] { 0, centerIdx, img32.Length - 1 })
            {
                var corrupted = (float[])img32.Clone();
                corrupted[badIdx] = nonFinite;
                AdaptiveThresholdCore.TryApplyFloat32(corrupted, width, height, parameters, out _, out var nfError)
                    .Should().BeFalse();
                nfError.Should().Contain(AdaptiveThresholdCore.FailureCodeNonFiniteInput);
            }
        }
    }

    private static Operator CreateOperator(params (string Name, object Value, string DataType)[] parameters)
    {
        var op = new Operator("adaptive_test", OperatorType.AdaptiveThreshold, 0, 0);
        foreach (var (name, value, dataType) in parameters)
        {
            op.AddParameter(TestHelpers.CreateParameter(name, value, dataType));
        }

        return op;
    }

    [Fact]
    public void TryParseParameters_DuplicateCasing_ShouldFailClosed()
    {
        var op = CreateOperator(("BlockSize", 11, "int"), ("blocksize", 15, "int"));
        AdaptiveThresholdCore.TryParseParameters(op, out _, out var err).Should().BeFalse();
        err.Should().Contain("Duplicate");
    }
}
