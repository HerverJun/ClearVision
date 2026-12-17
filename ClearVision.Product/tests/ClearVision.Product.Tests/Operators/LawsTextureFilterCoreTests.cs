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
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class LawsTextureFilterCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_GenerationDependencies_SingleCnfRule_AndImageContract()
    {
        var operatorClrType = typeof(LawsTextureFilterOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(LawsTextureFilterImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(LawsTextureFilterCore),
            typeof(LawsTextureFilterImageContractProvider),
            typeof(LawsTextureFilter),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().ContainSingle(r => r.Parameter == "LocalMeanWindowSize");

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.LawsTextureFilter);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("FilteredImage", "EnergyImage", "MeanEnergy");

        var disabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["SubtractLocalMean"] = false })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        disabledStates["LocalMeanWindowSize"].EffectiveDisabled.Should().BeTrue();
        disabledStates["LocalMeanWindowSize"].EffectiveVisible.Should().BeFalse();
        disabledStates["LocalMeanWindowSize"].EffectiveIgnored.Should().BeTrue();

        var enabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["SubtractLocalMean"] = true })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        enabledStates["LocalMeanWindowSize"].EffectiveDisabled.Should().BeFalse();
        enabledStates["LocalMeanWindowSize"].EffectiveVisible.Should().BeTrue();
        enabledStates["LocalMeanWindowSize"].EffectiveIgnored.Should().BeFalse();
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28ExactVariants_ZeroUnknown_AndNoMinMaxPolicy()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(LawsTextureFilterOperator),
            OperatorType.LawsTextureFilter);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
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

    [Fact]
    public void All25LawsKernels_ShouldHaveExactOuterProductTruth_Orientation_AndDcSumProperties()
    {
        var combos = LawsTextureFilterCore.GetAllCanonicalKernelCombos();
        combos.Should().HaveCount(25);
        combos.Should().OnlyHaveUniqueItems();

        LawsTextureFilterCore.GetBasisVector1D(LawsBasisCode.L).Should().Equal(1f, 4f, 6f, 4f, 1f);
        LawsTextureFilterCore.GetBasisVector1D(LawsBasisCode.E).Should().Equal(-1f, -2f, 0f, 2f, 1f);
        LawsTextureFilterCore.GetBasisVector1D(LawsBasisCode.S).Should().Equal(-1f, 0f, 2f, 0f, -1f);
        LawsTextureFilterCore.GetBasisVector1D(LawsBasisCode.W).Should().Equal(-1f, 2f, 0f, -2f, 1f);
        LawsTextureFilterCore.GetBasisVector1D(LawsBasisCode.R).Should().Equal(1f, -4f, 6f, -4f, 1f);

        foreach (var combo in combos)
        {
            LawsTextureFilterCore.TryParseKernelCombo(combo.ToLowerInvariant(), out var spec, out var error)
                .Should().BeTrue(error);
            spec.CanonicalCode.Should().Be(combo);

            var kernel = LawsTextureFilterCore.CreateKernel2D(spec);
            var sum = LawsTextureFilterCore.ComputeKernelSum(kernel);
            if (combo == "L5L5")
            {
                spec.IsZeroMean.Should().BeFalse();
                sum.Should().Be(256);
                kernel[2, 2].Should().Be(36f);
            }
            else
            {
                spec.IsZeroMean.Should().BeTrue($"{combo} must have zero DC response");
                sum.Should().Be(0, $"{combo} must be zero-sum");
            }
        }

        // Orientation check: E5L5 uses E5 along Y (row) and L5 along X (col); L5E5 is its exact transpose.
        LawsTextureFilterCore.TryParseKernelCombo("e5l5", out var e5l5Spec, out _).Should().BeTrue();
        LawsTextureFilterCore.TryParseKernelCombo("L5E5", out var l5e5Spec, out _).Should().BeTrue();
        var kE5L5 = LawsTextureFilterCore.CreateKernel2D(e5l5Spec);
        var kL5E5 = LawsTextureFilterCore.CreateKernel2D(l5e5Spec);

        kE5L5[0, 2].Should().Be(-6f); // E5[0]=-1 * L5[2]=6
        kE5L5[2, 0].Should().Be(0f);  // E5[2]=0  * L5[0]=1
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                kE5L5[y, x].Should().Be(kL5E5[x, y]);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("X5E5")]
    [InlineData("E5Z5")]
    [InlineData("E3E3")]
    [InlineData("E5_L5")]
    [InlineData("E5-L5")]
    [InlineData("E5L55")]
    [InlineData("E5")]
    [InlineData("I5E5")]
    public void InvalidKernelCombos_ShouldFailClosedInCoreAndValidateParameters(string invalidCombo)
    {
        LawsTextureFilterCore.TryParseKernelCombo(invalidCombo, out _, out var coreError).Should().BeFalse();
        coreError.Should().Contain("KernelCombo");

        var sut = new LawsTextureFilterOperator(NullLogger<LawsTextureFilterOperator>.Instance);
        var op = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("KernelCombo", invalidCombo, "string"));

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void SubtractLocalMeanFalse_ShouldCompletelyIsolateInvalidLocalMeanWindowSize()
    {
        object[] garbageWindowValues = [-5, 0, 2, 102, 99999, "bad", 15.75, "NaN", "Infinity", true];
        var sut = new LawsTextureFilterOperator(NullLogger<LawsTextureFilterOperator>.Instance);

        foreach (var badValue in garbageWindowValues)
        {
            var op = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("KernelCombo", "E5E5", "string"));
            op.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", false, "bool"));
            op.AddParameter(TestHelpers.CreateParameter("LocalMeanWindowSize", badValue, "int"));
            op.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", 15, "int"));
            op.AddParameter(TestHelpers.CreateParameter("BorderType", 1, "int"));

            LawsTextureFilterCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
            parsed.SubtractLocalMean.Should().BeFalse();
            parsed.EffectiveLocalMeanWindowSize.Should().Be(LawsTextureFilterCore.DefaultLocalMeanWindowSize);
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }
    }

    [Fact]
    public void SubtractLocalMeanTrue_WithInvalidWindowOrBorderOrBool_ShouldFailClosedWithoutSilentClamping()
    {
        var sut = new LawsTextureFilterOperator(NullLogger<LawsTextureFilterOperator>.Instance);

        object[] invalidWindows = [-5, 0, 2, 102, 500, 15.5, "15.5", "bad", true, "NaN", "Infinity"];
        foreach (var badWin in invalidWindows)
        {
            var opMean = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
            opMean.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", true, "bool"));
            opMean.AddParameter(TestHelpers.CreateParameter("LocalMeanWindowSize", badWin, "int"));
            sut.ValidateParameters(opMean).IsValid.Should().BeFalse($"LocalMeanWindowSize={badWin} must fail");

            var opEnergy = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
            opEnergy.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", false, "bool"));
            opEnergy.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", badWin, "int"));
            sut.ValidateParameters(opEnergy).IsValid.Should().BeFalse($"EnergyWindowSize={badWin} must fail");
        }

        // BorderType=3 (Wrap), 5 (Transparent), 0 (Constant), 99, and invalid strings must fail closed.
        object[] invalidBorders = [0, 3, 5, 99, "3", "Wrap", "Transparent", "invalid", true, 1.5];
        foreach (var badBorder in invalidBorders)
        {
            var opBorder = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
            opBorder.AddParameter(TestHelpers.CreateParameter("BorderType", badBorder, "enum"));
            sut.ValidateParameters(opBorder).IsValid.Should().BeFalse($"BorderType={badBorder} must fail");
        }

        LawsTextureFilterCore.IsSupportedLowLevelBorderType(BorderTypes.Wrap, out var wrapError).Should().BeFalse();
        wrapError.Should().Contain("Wrap");
        LawsTextureFilterCore.IsSupportedLowLevelBorderType(BorderTypes.Transparent, out _).Should().BeFalse();
        LawsTextureFilterCore.IsSupportedLowLevelBorderType(BorderTypes.Replicate, out _).Should().BeTrue();
        LawsTextureFilterCore.IsSupportedLowLevelBorderType(BorderTypes.Reflect, out _).Should().BeTrue();
        LawsTextureFilterCore.IsSupportedLowLevelBorderType(BorderTypes.Default, out _).Should().BeTrue();

        // Invalid boolean token must fail closed instead of falling back to true.
        var opBadBool = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
        opBadBool.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", "not_a_bool", "bool"));
        sut.ValidateParameters(opBadBool).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ParameterParsing_UnderDeDeAndTrTrCultures_ShouldRemainStrictlyCultureInvariant()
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

                var validJsonDoc = JsonDocument.Parse("""
                {
                    "kernel": "r5e5",
                    "subtract": "false",
                    "energyWin": 16.0,
                    "border": "4|Default (默认对称反射)"
                }
                """);

                var op = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
                op.AddParameter(TestHelpers.CreateParameter("KernelCombo", validJsonDoc.RootElement.GetProperty("kernel"), "string"));
                op.AddParameter(TestHelpers.CreateParameter("SubtractLocalMean", validJsonDoc.RootElement.GetProperty("subtract"), "bool"));
                op.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", validJsonDoc.RootElement.GetProperty("energyWin"), "int"));
                op.AddParameter(TestHelpers.CreateParameter("BorderType", validJsonDoc.RootElement.GetProperty("border"), "enum"));

                LawsTextureFilterCore.TryParseParameters(op, out var parsed, out var error)
                    .Should().BeTrue($"{cultureName}: {error}");
                parsed.CanonicalKernelCombo.Should().Be("R5E5");
                parsed.SubtractLocalMean.Should().BeFalse();
                parsed.RequestedEnergyWindowSize.Should().Be(16);
                parsed.EffectiveEnergyWindowSize.Should().Be(17); // even 16 promoted to odd 17
                parsed.OpenCvBorderType.Should().Be(BorderTypes.Reflect101);

                // Invariant string "15.0" must succeed under de-DE, whereas localized comma string "15,0" must fail.
                var opDot = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
                opDot.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", "15.0", "int"));
                LawsTextureFilterCore.TryParseParameters(opDot, out var dotParsed, out _).Should().BeTrue();
                dotParsed.EffectiveEnergyWindowSize.Should().Be(15);

                var opComma = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);
                opComma.AddParameter(TestHelpers.CreateParameter("EnergyWindowSize", "15,0", "int"));
                LawsTextureFilterCore.TryParseParameters(opComma, out _, out _).Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void ManagedEvaluation_ConstantImage_DirectionalSelectivity_AndVisualizationZeroSpan_ShouldBeExact()
    {
        const int width = 32;
        const int height = 32;

        // 1. Constant flat image -> all 24 zero-mean kernels produce exact 0 energy; visualization avoids div-by-zero.
        var constant = Enumerable.Repeat(0.5f, width * height).ToArray();
        foreach (var combo in LawsTextureFilterCore.GetAllCanonicalKernelCombos().Where(c => c != "L5L5"))
        {
            LawsTextureFilterCore.TryParseKernelCombo(combo, out var spec, out _).Should().BeTrue();
            var eval = LawsTextureFilterCore.EvaluateManagedGray(
                constant,
                width,
                height,
                spec,
                subtractLocalMean: false,
                energyWindowSize: 7,
                borderMode: LawsBorderMode.Reflect101);
            eval.MeanEnergy.Should().Be(0.0, $"{combo} must yield zero energy on constant image");
            eval.MaxEnergy.Should().Be(0.0);
        }

        var (visScale, visShift) = LawsTextureFilterCore.ComputeEnergyVisualizationTransform(0.0, 0.0);
        visScale.Should().Be(0.0);
        visShift.Should().Be(0.0);

        // 2. Horizontal stripes (varying along Y, constant along X): E5L5 responds strongly, L5E5 is identically 0.
        var horizontalStripes = new float[width * height];
        var verticalStripes = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                horizontalStripes[(y * width) + x] = ((y / 4) % 2 == 0) ? 0.0f : 1.0f;
                verticalStripes[(y * width) + x] = ((x / 4) % 2 == 0) ? 0.0f : 1.0f;
            }
        }

        LawsTextureFilterCore.TryParseKernelCombo("E5L5", out var e5l5, out _).Should().BeTrue();
        LawsTextureFilterCore.TryParseKernelCombo("L5E5", out var l5e5, out _).Should().BeTrue();

        var horizWithE5L5 = LawsTextureFilterCore.EvaluateManagedGray(horizontalStripes, width, height, e5l5, subtractLocalMean: false, energyWindowSize: 5);
        var horizWithL5E5 = LawsTextureFilterCore.EvaluateManagedGray(horizontalStripes, width, height, l5e5, subtractLocalMean: false, energyWindowSize: 5);
        horizWithE5L5.MeanEnergy.Should().BeGreaterThan(10.0);
        horizWithL5E5.MeanEnergy.Should().Be(0.0);

        var vertWithE5L5 = LawsTextureFilterCore.EvaluateManagedGray(verticalStripes, width, height, e5l5, subtractLocalMean: false, energyWindowSize: 5);
        var vertWithL5E5 = LawsTextureFilterCore.EvaluateManagedGray(verticalStripes, width, height, l5e5, subtractLocalMean: false, energyWindowSize: 5);
        vertWithL5E5.MeanEnergy.Should().BeApproximately(horizWithE5L5.MeanEnergy, 1e-5);
        vertWithE5L5.MeanEnergy.Should().Be(0.0);
    }

    [Fact]
    public void NominalLinearScaling_Across8U16UAnd32F_ShouldProduceConsistentPhysicalEnergy_AndRejectNonFinite32F()
    {
        const int width = 32;
        const int height = 32;
        var img8U = new byte[width * height];
        var img16U = new ushort[width * height];
        var img32F = new float[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Use exact 3-level pattern {0, 1/3, 1} representable cleanly in 8U (0, 85, 255) and 16U (0, 21845, 65535).
                var level = (x / 4 + y / 4) % 3;
                var idx = (y * width) + x;
                img8U[idx] = (byte)(level * 85);
                img16U[idx] = (ushort)(level * 21845);
                img32F[idx] = level / 3.0f;
            }
        }

        var norm8U = LawsTextureFilterCore.NormalizeByteSamples(img8U);
        var norm16U = LawsTextureFilterCore.NormalizeUInt16Samples(img16U);
        LawsTextureFilterCore.TryNormalizeFloat32Samples(img32F, out var norm32F, out var finError)
            .Should().BeTrue(finError);

        LawsTextureFilterCore.TryParseKernelCombo("E5E5", out var e5e5, out _).Should().BeTrue();
        var eval8U = LawsTextureFilterCore.EvaluateManagedGray(norm8U, width, height, e5e5, subtractLocalMean: true, localMeanWindowSize: 9, energyWindowSize: 9);
        var eval16U = LawsTextureFilterCore.EvaluateManagedGray(norm16U, width, height, e5e5, subtractLocalMean: true, localMeanWindowSize: 9, energyWindowSize: 9);
        var eval32F = LawsTextureFilterCore.EvaluateManagedGray(norm32F, width, height, e5e5, subtractLocalMean: true, localMeanWindowSize: 9, energyWindowSize: 9);

        eval8U.MeanEnergy.Should().BeGreaterThan(1e-3);
        eval16U.MeanEnergy.Should().BeApproximately(eval8U.MeanEnergy, 1e-6);
        eval32F.MeanEnergy.Should().BeApproximately(eval8U.MeanEnergy, 1e-6);

        for (var i = 0; i < eval8U.Energy.Length; i++)
        {
            eval16U.Energy[i].Should().BeApproximately(eval8U.Energy[i], 1e-5f);
            eval32F.Energy[i].Should().BeApproximately(eval8U.Energy[i], 1e-5f);
        }

        // Non-finite CV_32F inputs must be rejected with IMAGE_NONFINITE_INPUT.
        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var bad32F = (float[])img32F.Clone();
            bad32F[17] = nonFinite;
            LawsTextureFilterCore.TryNormalizeFloat32Samples(bad32F, out _, out var nfError).Should().BeFalse();
            nfError.Should().StartWith("IMAGE_NONFINITE_INPUT");
        }

        // Extreme finite float32 2D corner step whose squared E5E5 response overflows float.MaxValue must fail closed with OverflowException.
        var extremeFinite = new float[width * height];
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                extremeFinite[(y * width) + x] = 1e22f;
            }
        }

        var act = () => LawsTextureFilterCore.EvaluateManagedGray(extremeFinite, width, height, e5e5, subtractLocalMean: false, energyWindowSize: 5);
        act.Should().Throw<OverflowException>();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutInputImage_ShouldFailClosedWithoutCallingOpenCv()
    {
        var sut = new LawsTextureFilterOperator(NullLogger<LawsTextureFilterOperator>.Instance);
        var op = new Operator("laws", OperatorType.LawsTextureFilter, 0, 0);

        var resultNull = await sut.ExecuteAsync(op, null);
        resultNull.IsSuccess.Should().BeFalse();
        resultNull.ErrorMessage.Should().Contain("Input image is required");

        var resultEmptyDict = await sut.ExecuteAsync(op, new Dictionary<string, object>());
        resultEmptyDict.IsSuccess.Should().BeFalse();
        resultEmptyDict.ErrorMessage.Should().Contain("Input image is required");
    }
}
