using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class ImageAddCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_GenerationDependencies_SingleCnfParameterRules_AndImageContracts()
    {
        var operatorClrType = typeof(ImageAddOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.DisplayName.Should().Be("图像加法");
        meta.CategoryId.Should().Be(OperatorCategoryId.ImagePreprocessing);

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ImageAddImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(ImageAddCore),
            typeof(ImageAddImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        // 每个条件参数仅声明 1 条 CNF [OperatorParameterRule]
        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(2);
        rules.GroupBy(static r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(static g => g.Count() == 1);

        var rulesByParam = rules.ToDictionary(static r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var offsetParam in new[] { "OffsetX", "OffsetY" })
        {
            rulesByParam.Should().ContainKey(offsetParam);
            rulesByParam[offsetParam].DisabledWhenAll.Should().Equal("SizeMismatchPolicy!=AnchorPaste");
            rulesByParam[offsetParam].HiddenWhenAll.Should().Equal("SizeMismatchPolicy!=AnchorPaste");
            rulesByParam[offsetParam].IgnoredWhenAll.Should().Equal("SizeMismatchPolicy!=AnchorPaste");
            rulesByParam[offsetParam].ReasonCode.Should().Be(ImageAddCore.AnchorOffsetRuleReasonCode);
        }

        var metadata = new OperatorFactory().GetMetadata(OperatorType.ImageAdd)!;
        metadata.Should().NotBeNull();
        metadata.InputPorts.Select(static p => p.Name).Should().Equal("Image1", "Image2");
        metadata.OutputPorts.Select(static p => p.Name).Should().Equal("Image");

        foreach (var inactivePolicy in new[] { "Resize", "Fail", "Crop" })
        {
            var inactiveStates = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["SizeMismatchPolicy"] = inactivePolicy })
                .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

            inactiveStates["OffsetX"].EffectiveIgnored.Should().BeTrue(inactivePolicy);
            inactiveStates["OffsetX"].EffectiveDisabled.Should().BeTrue(inactivePolicy);
            inactiveStates["OffsetX"].EffectiveVisible.Should().BeFalse(inactivePolicy);
            inactiveStates["OffsetY"].EffectiveIgnored.Should().BeTrue(inactivePolicy);
            inactiveStates["OffsetY"].EffectiveDisabled.Should().BeTrue(inactivePolicy);
            inactiveStates["OffsetY"].EffectiveVisible.Should().BeFalse(inactivePolicy);
        }

        var activeStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["SizeMismatchPolicy"] = "AnchorPaste" })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        activeStates["OffsetX"].EffectiveIgnored.Should().BeFalse();
        activeStates["OffsetX"].EffectiveDisabled.Should().BeFalse();
        activeStates["OffsetX"].EffectiveVisible.Should().BeTrue();
        activeStates["OffsetY"].EffectiveIgnored.Should().BeFalse();
        activeStates["OffsetY"].EffectiveDisabled.Should().BeFalse();
        activeStates["OffsetY"].EffectiveVisible.Should().BeTrue();
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28ExactDefaultVariantsPerPort_ZeroUnknown_AndZeroImplicitRangeScalingSubstring()
    {
        var forbiddenPolicySubstring = string.Concat("Min", "Max");
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(ImageAddOperator),
            OperatorType.ImageAdd);

        contracts.Should().HaveCount(2);
        contracts.Select(static c => c.InputPort).Should().Equal("Image1", "Image2");

        foreach (var contract in contracts)
        {
            contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F", "CV_64F");
            contract.SupportedChannels.Should().Equal(1, 3, 4);
            contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F", "CV_64F");
            contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
            contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);
            contract.InputDepthPolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);
            contract.OutputDepthPolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);
            contract.DynamicRangePolicy.Should().NotContainEquivalentOf(forbiddenPolicySubstring);

            contract.Variants.Should().HaveCount(28);
            contract.Variants.Should().OnlyContain(static v => v.Mode == "Default");
            contract.Variants.Should().NotContain(static v =>
                v.Admission == ImageContractAdmission.Unknown ||
                v.Verification == ImageContractVerification.Unknown ||
                v.EvidenceLevel == "Unknown");

            var allowed = contract.Variants.Where(static v => v.Admission == ImageContractAdmission.Allowed).ToArray();
            allowed.Should().HaveCount(12);

            if (contract.InputPort == "Image1")
            {
                allowed.Should().OnlyContain(static v => v.Verification == ImageContractVerification.VerifiedSupport);
            }
            else
            {
                allowed.Should().OnlyContain(static v =>
                    v.Verification == ImageContractVerification.VerifiedConversion &&
                    !string.IsNullOrWhiteSpace(v.ConversionPolicy) &&
                    !string.IsNullOrWhiteSpace(v.OutputDepthPolicy) &&
                    !string.IsNullOrWhiteSpace(v.DynamicRangePolicy));
            }

            var floatingAllowed = allowed.Where(static v => v.Depth is "CV_32F" or "CV_64F").ToArray();
            floatingAllowed.Should().HaveCount(6);
            floatingAllowed.Should().OnlyContain(static v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == ImageAddCore.FailureCodeNonFiniteInput);

            var integerAllowed = allowed.Where(static v => v.Depth is "CV_8U" or "CV_16U").ToArray();
            integerAllowed.Should().HaveCount(6);
            integerAllowed.Should().OnlyContain(static v => v.InputValuePolicy == ImageContractInputValuePolicy.Any);

            var rejected = contract.Variants.Where(static v => v.Admission == ImageContractAdmission.Rejected).ToArray();
            rejected.Should().HaveCount(16);

            var c2Rejected = rejected.Where(static v => v.Channels == 2).ToArray();
            c2Rejected.Should().HaveCount(7);
            c2Rejected.Should().OnlyContain(static v => v.FailureCode == ImageAddCore.FailureCodeChannelsUnsupported);

            var depthRejected = rejected.Where(static v => v.Channels != 2).ToArray();
            depthRejected.Should().HaveCount(9);
            depthRejected.Should().OnlyContain(static v =>
                (v.Depth == "CV_8S" || v.Depth == "CV_16S" || v.Depth == "CV_32S") &&
                (v.Channels == 1 || v.Channels == 3 || v.Channels == 4) &&
                v.FailureCode == ImageAddCore.FailureCodeDepthUnsupported);

            // 验证全部 28 个变体与 ImageAddCore.TryValidateImageLayout 准入/拒绝码 1:1 严格对齐
            foreach (var variant in contract.Variants)
            {
                var ok = ImageAddCore.TryValidateImageLayout(
                    variant.Depth,
                    variant.Channels,
                    contract.InputPort,
                    out _,
                    out var runtimeFailureCode,
                    out _);

                if (variant.Admission == ImageContractAdmission.Allowed)
                {
                    ok.Should().BeTrue($"{contract.InputPort}:{variant.Depth}C{variant.Channels}");
                }
                else
                {
                    ok.Should().BeFalse($"{contract.InputPort}:{variant.Depth}C{variant.Channels}");
                    runtimeFailureCode.Should().Be(variant.FailureCode);
                }
            }
        }
    }

    [Theory]
    [InlineData(null, "Resize")]
    [InlineData("", "Resize")]
    [InlineData("   ", "Resize")]
    [InlineData("resize", "Resize")]
    [InlineData("Resize|缩放对齐", "Resize")]
    [InlineData("  fAiL  ", "Fail")]
    [InlineData("Fail|严格报错", "Fail")]
    [InlineData("crop", "Crop")]
    [InlineData("Crop|重叠区裁剪", "Crop")]
    [InlineData("croptooverlap", "Crop")]
    [InlineData("anchorpaste", "AnchorPaste")]
    [InlineData("  anchorpaste | 锚点偏移粘贴 ", "AnchorPaste")]
    [InlineData("UnknownMode", "UnknownMode")]
    public void NormalizePolicy_ShouldPreserveLegacyCaseInsensitiveAndTokenLabelSemantics(
        string? rawPolicy,
        string expected)
    {
        ImageAddOperator.NormalizePolicy(rawPolicy).Should().Be(expected);
        ImageAddCore.NormalizePolicy(rawPolicy).Should().Be(expected);
    }

    [Theory]
    [InlineData("Resize", "Resize")]
    [InlineData("  resize  ", "Resize")]
    [InlineData("Resize|缩放对齐", "Resize")]
    [InlineData("  fAiL | 严格报错 ", "Fail")]
    [InlineData("CROP", "Crop")]
    [InlineData("AnchorPaste|锚点偏移粘贴", "AnchorPaste")]
    public void ValidateParameters_WithFormalPoliciesAndTurkishOrGermanCulture_ShouldSucceed(
        string rawPolicy,
        string expectedCanonical)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var sut = new ImageAddOperator(NullLogger<ImageAddOperator>.Instance);
            var op = CreateOperator(
                ("SizeMismatchPolicy", rawPolicy),
                ("Scale1", "1.25"),
                ("Scale2", "0.75"),
                ("Offset", "-12.5"));

            sut.ValidateParameters(op).IsValid.Should().BeTrue();
            ImageAddCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
            resolved.CanonicalPolicy.Should().Be(expectedCanonical);
            resolved.Scale1.Should().Be(1.25);
            resolved.Scale2.Should().Be(0.75);
            resolved.Offset.Should().Be(-12.5);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("croptooverlap")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Unknown")]
    [InlineData("|缩放对齐")]
    [InlineData("Resize|")]
    [InlineData("Resize|缩放|多余")]
    public void ValidateParameters_WithUnexposedAliasOrMalformedPolicy_ShouldReject(string invalidPolicy)
    {
        var sut = new ImageAddOperator(NullLogger<ImageAddOperator>.Instance);
        var op = CreateOperator(("SizeMismatchPolicy", invalidPolicy));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        ImageAddCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("SizeMismatchPolicy");
    }

    [Theory]
    [InlineData("Resize")]
    [InlineData("Fail")]
    [InlineData("Crop")]
    public void TryResolveParameters_WhenPolicyIsNotAnchorPaste_ShouldPhysicallyIsolateDirtyOffsetParameters(string policy)
    {
        var sut = new ImageAddOperator(NullLogger<ImageAddOperator>.Instance);
        var op = CreateOperator(
            ("SizeMismatchPolicy", policy),
            ("OffsetX", "completely_invalid_garbage"),
            ("OffsetY", 999999999));
        // 即使存在重复大小写冲突的隐藏参数，也不得读取或阻塞非 AnchorPaste 模式
        op.AddParameter(new Parameter(Guid.NewGuid(), "offsetx", "offsetx", "", "int", true));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        ImageAddCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        resolved.OffsetX.Should().Be(0);
        resolved.OffsetY.Should().Be(0);
    }

    [Theory]
    [InlineData("OffsetX", true)]
    [InlineData("OffsetX", 1.5)]
    [InlineData("OffsetX", "1.5")]
    [InlineData("OffsetX", "10.0")]
    [InlineData("OffsetX", "1,000")]
    [InlineData("OffsetX", -100001)]
    [InlineData("OffsetX", 100001)]
    [InlineData("OffsetX", "NaN")]
    [InlineData("OffsetY", false)]
    [InlineData("OffsetY", -2.25)]
    [InlineData("OffsetY", "1,500")]
    [InlineData("OffsetY", -100001)]
    [InlineData("OffsetY", 100001)]
    [InlineData("OffsetY", "Infinity")]
    public void ValidateParameters_InAnchorPasteMode_WithInvalidOffsets_ShouldReject(string paramName, object invalidValue)
    {
        var sut = new ImageAddOperator(NullLogger<ImageAddOperator>.Instance);
        var op = CreateOperator(
            ("SizeMismatchPolicy", "AnchorPaste"),
            (paramName, invalidValue));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        ImageAddCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(paramName);
    }

    [Fact]
    public void TryResolveParameters_InAnchorPasteMode_WithBoundaryAndJsonIntegralOffsets_ShouldSucceed()
    {
        using var doc = JsonDocument.Parse("""{"ox": -100000, "oy": "100000"}""");
        var op = CreateOperator(
            ("SizeMismatchPolicy", "AnchorPaste"),
            ("OffsetX", doc.RootElement.GetProperty("ox").Clone()),
            ("OffsetY", doc.RootElement.GetProperty("oy").Clone()));

        ImageAddCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        resolved.OffsetX.Should().Be(-100000);
        resolved.OffsetY.Should().Be(100000);
    }

    [Theory]
    [InlineData("Scale1", -0.001)]
    [InlineData("Scale1", 10.001)]
    [InlineData("Scale1", "NaN")]
    [InlineData("Scale1", "Infinity")]
    [InlineData("Scale1", true)]
    [InlineData("Scale1", "1,000")]
    [InlineData("Scale1", "1,5")]
    [InlineData("Scale2", -0.1)]
    [InlineData("Scale2", 10.1)]
    [InlineData("Scale2", "-Infinity")]
    [InlineData("Scale2", false)]
    [InlineData("Scale2", "2,5")]
    [InlineData("Offset", -255.01)]
    [InlineData("Offset", 255.01)]
    [InlineData("Offset", "NaN")]
    [InlineData("Offset", "Infinity")]
    [InlineData("Offset", "-Infinity")]
    [InlineData("Offset", true)]
    [InlineData("Offset", "1,000")]
    [InlineData("Offset", "12,5")]
    public void ValidateParameters_WithInvalidFloatingPointParametersUnderCommaDecimalCulture_ShouldReject(
        string paramName,
        object invalidValue)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var sut = new ImageAddOperator(NullLogger<ImageAddOperator>.Instance);
            var op = CreateOperator((paramName, invalidValue));

            sut.ValidateParameters(op).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void StrictParsers_WithBoxedNonFiniteDoubleAndFloatValues_ShouldReject()
    {
        foreach (var raw in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity, float.NegativeInfinity, true, false })
        {
            ImageAddCore.TryParseStrictFiniteDouble(raw, out _).Should().BeFalse($"raw={raw}");
            ImageAddCore.TryParseStrictInt(raw, out _).Should().BeFalse($"raw={raw}");
        }
    }

    [Fact]
    public void TryResolveInputEntries_ShouldAcceptCaseInsensitiveKeys_AndRejectDuplicateCaseConflicts()
    {
        var lowercaseInputs = new Dictionary<string, object>
        {
            ["image1"] = "dummy1",
            ["IMAGE2"] = "dummy2"
        };

        ImageAddCore.TryResolveInputEntries(
                lowercaseInputs,
                out var k1,
                out var v1,
                out var k2,
                out var v2,
                out var err)
            .Should().BeTrue(err);
        k1.Should().Be("image1");
        v1.Should().Be("dummy1");
        k2.Should().Be("IMAGE2");
        v2.Should().Be("dummy2");

        var duplicateImage1 = new Dictionary<string, object>
        {
            ["Image1"] = "a",
            ["image1"] = "b",
            ["Image2"] = "c"
        };
        ImageAddCore.TryResolveInputEntries(duplicateImage1, out _, out _, out _, out _, out var dupErr1)
            .Should().BeFalse();
        dupErr1.Should().Contain("Image1");

        var duplicateImage2 = new Dictionary<string, object>
        {
            ["Image1"] = "a",
            ["Image2"] = "b",
            ["image2"] = "c"
        };
        ImageAddCore.TryResolveInputEntries(duplicateImage2, out _, out _, out _, out _, out var dupErr2)
            .Should().BeFalse();
        dupErr2.Should().Contain("Image2");
    }

    [Fact]
    public void ComputeAlignmentPlan_AnchorPaste_ShouldHandleNegativeOffsets_SameSizeOffsets_ExtremeIntMinValue_AndZeroOverlapGracefully()
    {
        // 1. 负偏移左上部分重叠：Image1=10x8, Image2=6x5, Offset=(-2, -3) -> src=(2,3,4,2), dst=(0,0,4,2)
        var negParams = new ImageAddParameters(1.0, 1.0, 0.0, ImageAddSizeMismatchPolicy.AnchorPaste, "AnchorPaste", -2, -3);
        var negPlan = ImageAddCore.ComputeAlignmentPlan(10, 8, 6, 5, negParams);
        negPlan.IsSuccess.Should().BeTrue();
        negPlan.Kind.Should().Be(ImageAddAlignmentKind.AnchorPasteCopy);
        negPlan.AppliedPolicy.Should().Be("AnchorPaste");
        negPlan.SourceRect.Should().Be(new ImageAddRect(2, 3, 4, 2));
        negPlan.DestinationRect.Should().Be(new ImageAddRect(0, 0, 4, 2));

        // 2. Image2 大于 Image1 且负偏移四边同时裁剪：Image1=4x3, Image2=10x9, Offset=(-3, -2) -> src=(3,2,4,3), dst=(0,0,4,3)
        var fourSidePlan = ImageAddCore.ComputeAlignmentPlan(4, 3, 10, 9,
            new ImageAddParameters(1.0, 1.0, 0.0, ImageAddSizeMismatchPolicy.AnchorPaste, "AnchorPaste", -3, -2));
        fourSidePlan.IsSuccess.Should().BeTrue();
        fourSidePlan.Kind.Should().Be(ImageAddAlignmentKind.AnchorPasteCopy);
        fourSidePlan.SourceRect.Should().Be(new ImageAddRect(3, 2, 4, 3));
        fourSidePlan.DestinationRect.Should().Be(new ImageAddRect(0, 0, 4, 3));

        // 3. 同尺寸设置 AnchorPaste 偏移，不应像历史版本一样退化为 SameSize 忽略偏移
        var sameSizeOffsetPlan = ImageAddCore.ComputeAlignmentPlan(8, 6, 8, 6,
            new ImageAddParameters(1.0, 1.0, 0.0, ImageAddSizeMismatchPolicy.AnchorPaste, "AnchorPaste", 3, -2));
        sameSizeOffsetPlan.IsSuccess.Should().BeTrue();
        sameSizeOffsetPlan.Kind.Should().Be(ImageAddAlignmentKind.AnchorPasteCopy);
        sameSizeOffsetPlan.AppliedPolicy.Should().Be("AnchorPaste");
        sameSizeOffsetPlan.SourceRect.Should().Be(new ImageAddRect(0, 2, 5, 4));
        sameSizeOffsetPlan.DestinationRect.Should().Be(new ImageAddRect(3, 0, 5, 4));

        // 4. 完全移出画布边界（含 int.MinValue 与 int.MaxValue 极端偏移无溢出）：平滑退化为全零对齐画布而不报错
        foreach (var (ox, oy) in new[] { (-6, 0), (10, 0), (0, -5), (0, 8), (int.MinValue, int.MinValue), (int.MaxValue, int.MaxValue) })
        {
            var zeroPlan = ImageAddCore.ComputeAlignmentPlan(10, 8, 6, 5,
                new ImageAddParameters(1.0, 1.0, 0.0, ImageAddSizeMismatchPolicy.AnchorPaste, "AnchorPaste", ox, oy));
            zeroPlan.IsSuccess.Should().BeTrue($"offset=({ox},{oy})");
            zeroPlan.Kind.Should().Be(ImageAddAlignmentKind.AnchorPasteZeroOverlap);
            zeroPlan.AppliedPolicy.Should().Be("AnchorPaste");
            zeroPlan.PolicyMessage.Should().Contain("zero overlap");
        }
    }

    [Fact]
    public void TryExecuteManaged_AnchorPasteNegativeAndZeroOverlap_On4ChannelBgra_ShouldKeepBackgroundZeroWithoutAlpha255Pollution()
    {
        // Image1: 2x1 CV_8UC4，像素0=(10, 20, 30, 40)，像素1=(50, 60, 70, 80)
        double[] img1 = [10, 20, 30, 40, 50, 60, 70, 80];
        // Image2: 2x1 CV_8UC4，像素0=(1, 2, 3, 4)，像素1=(5, 6, 7, 8)
        double[] img2 = [1, 2, 3, 4, 5, 6, 7, 8];

        // OffsetX = -1：仅 Image2 像素1 贴到 Image1 像素0；Image1 像素1 背景对齐像素全 0（包括 Alpha 通道必须为 0，而非 Scalar.Black 的 255！）
        var partialParams = new ImageAddParameters(2.0, 1.0, 5.0, ImageAddSizeMismatchPolicy.AnchorPaste, "AnchorPaste", -1, 0);
        ImageAddCore.TryExecuteManaged(
                img1, 2, 1, ImageAddDepth.Cv8U, 4,
                img2, 2, 1, ImageAddDepth.Cv8U, 4,
                partialParams,
                out var partialOut,
                out var partialPlan,
                out _,
                out var err1)
            .Should().BeTrue(err1);

        partialPlan.AppliedPolicy.Should().Be("AnchorPaste");
        // 像素0: 10*2+5+5=30, 20*2+6+5=51, 30*2+7+5=72, 40*2+8+5=93
        // 像素1: 50*2+0+5=105, 60*2+0+5=125, 70*2+0+5=145, 80*2+0+5=165
        partialOut.Should().Equal(30, 51, 72, 93, 105, 125, 145, 165);

        // 完全出界 OffsetX = -50：输出精确等于 saturate(Image1 * Scale1 + Offset)
        var zeroOverlapParams = new ImageAddParameters(2.0, 3.0, 5.0, ImageAddSizeMismatchPolicy.AnchorPaste, "AnchorPaste", -50, 40);
        ImageAddCore.TryExecuteManaged(
                img1, 2, 1, ImageAddDepth.Cv8U, 4,
                img2, 2, 1, ImageAddDepth.Cv8U, 4,
                zeroOverlapParams,
                out var zeroOut,
                out var zeroPlan,
                out _,
                out var err2)
            .Should().BeTrue(err2);

        zeroPlan.Kind.Should().Be(ImageAddAlignmentKind.AnchorPasteZeroOverlap);
        zeroPlan.AppliedPolicy.Should().Be("AnchorPaste");
        zeroOut.Should().Equal(25, 45, 65, 85, 105, 125, 145, 165);
    }

    [Fact]
    public void TryExecuteManaged_All144CrossDepthAndChannelCombinations_ShouldAlignDeterministicallyIncludingCv64FLuminanceAndOpaqueAlpha()
    {
        var depths = new[] { ImageAddDepth.Cv8U, ImageAddDepth.Cv16U, ImageAddDepth.Cv32F, ImageAddDepth.Cv64F };
        var channels = new[] { 1, 3, 4 };
        var parameters = new ImageAddParameters(1.0, 1.0, 0.0, ImageAddSizeMismatchPolicy.Resize, "Resize", 0, 0);

        foreach (var d1 in depths)
        {
            foreach (var c1 in channels)
            {
                var img1 = CreateConstantPixel(c1, 10.0);
                foreach (var d2 in depths)
                {
                    foreach (var c2 in channels)
                    {
                        double[] img2 = c2 switch
                        {
                            1 => [20.0],
                            3 => [10.0, 20.0, 30.0],
                            _ => [10.0, 20.0, 30.0, 1.0]
                        };

                        var ok = ImageAddCore.TryExecuteManaged(
                            img1, 1, 1, d1, c1,
                            img2, 1, 1, d2, c2,
                            parameters,
                            out var output,
                            out var plan,
                            out _,
                            out var error);

                        ok.Should().BeTrue($"{d1}C{c1} + {d2}C{c2}: {error}");
                        plan.AppliedPolicy.Should().Be("SameSize");
                        output.Should().NotBeNull();
                        output!.Should().HaveCount(c1);
                    }
                }
            }
        }

        // 专项校验 CV_64FC1 + CV_64FC3 精确双精度亮度 0.114*10 + 0.587*20 + 0.299*30 = 21.85
        ImageAddCore.TryExecuteManaged(
                [5.0], 1, 1, ImageAddDepth.Cv64F, 1,
                [10.0, 20.0, 30.0], 1, 1, ImageAddDepth.Cv64F, 3,
                parameters,
                out var lum64Out,
                out _,
                out _,
                out var lumErr)
            .Should().BeTrue(lumErr);
        lum64Out![0].Should().BeApproximately(5.0 + 21.85, 1e-12);

        // 专项校验 1->4 不透明 Alpha 在 8U 补 255、在 16U 补 65535、在 64F 补 1.0
        ImageAddCore.TryExecuteManaged(
                [0, 0, 0, 0], 1, 1, ImageAddDepth.Cv8U, 4,
                [40.0], 1, 1, ImageAddDepth.Cv64F, 1,
                parameters,
                out var alpha8Out,
                out _,
                out _,
                out _)
            .Should().BeTrue();
        alpha8Out.Should().Equal(40, 40, 40, 255);

        ImageAddCore.TryExecuteManaged(
                [0, 0, 0, 0], 1, 1, ImageAddDepth.Cv64F, 4,
                [40.0], 1, 1, ImageAddDepth.Cv8U, 1,
                parameters,
                out var alpha64Out,
                out _,
                out _,
                out _)
            .Should().BeTrue();
        alpha64Out.Should().Equal(40.0, 40.0, 40.0, 1.0);
    }

    [Fact]
    public void TryExecuteManaged_FloatingPointPreAndPostFiniteGates_ShouldRejectNaNAndAdditionOverflow()
    {
        var parameters = new ImageAddParameters(2.0, 2.0, 0.0, ImageAddSizeMismatchPolicy.Resize, "Resize", 0, 0);

        // 1. 前置拦截 CV_32F / CV_64F 输入 NaN 与 ±Infinity
        ImageAddCore.TryExecuteManaged(
                [double.NaN], 1, 1, ImageAddDepth.Cv32F, 1,
                [1.0], 1, 1, ImageAddDepth.Cv32F, 1,
                parameters,
                out _,
                out _,
                out var preCode1,
                out _)
            .Should().BeFalse();
        preCode1.Should().Be(ImageAddCore.FailureCodeNonFiniteInput);

        ImageAddCore.TryExecuteManaged(
                [1.0], 1, 1, ImageAddDepth.Cv64F, 1,
                [double.NegativeInfinity], 1, 1, ImageAddDepth.Cv64F, 1,
                parameters,
                out _,
                out _,
                out var preCode2,
                out _)
            .Should().BeFalse();
        preCode2.Should().Be(ImageAddCore.FailureCodeNonFiniteInput);

        // 2. 后置拦截 CV_32F 合成溢出（3e38f * 2 + 3e38f * 2 -> +Infinity）
        ImageAddCore.TryExecuteManaged(
                [3.0e38], 1, 1, ImageAddDepth.Cv32F, 1,
                [3.0e38], 1, 1, ImageAddDepth.Cv32F, 1,
                parameters,
                out var overflowOut32,
                out _,
                out var postCode32,
                out _)
            .Should().BeFalse();
        overflowOut32.Should().BeNull();
        postCode32.Should().Be(ImageAddCore.FailureCodeNonFiniteOutput);

        // 3. 后置拦截 CV_64F 合成溢出（1e308 * 2 + 1e308 * 2 -> +Infinity）
        ImageAddCore.TryExecuteManaged(
                [1.0e308], 1, 1, ImageAddDepth.Cv64F, 1,
                [1.0e308], 1, 1, ImageAddDepth.Cv64F, 1,
                parameters,
                out var overflowOut64,
                out _,
                out var postCode64,
                out _)
            .Should().BeFalse();
        overflowOut64.Should().BeNull();
        postCode64.Should().Be(ImageAddCore.FailureCodeNonFiniteOutput);

        // 4. 后置拦截 CV_64F (1e308) 向 CV_32F 对齐时的位深窄化上溢（即使 Scale2 == 0 也绝不产生 0 * Inf = NaN）
        var zeroScale2Params = new ImageAddParameters(1.0, 0.0, 0.0, ImageAddSizeMismatchPolicy.Resize, "Resize", 0, 0);
        ImageAddCore.TryExecuteManaged(
                [10.0], 1, 1, ImageAddDepth.Cv32F, 1,
                [1.0e308], 1, 1, ImageAddDepth.Cv64F, 1,
                zeroScale2Params,
                out _,
                out _,
                out var narrowOverflowCode,
                out _)
            .Should().BeFalse();
        narrowOverflowCode.Should().Be(ImageAddCore.FailureCodeNonFiniteOutput);
    }

    private static double[] CreateConstantPixel(int channels, double value)
    {
        var pixel = new double[channels];
        Array.Fill(pixel, value);
        return pixel;
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("image_add_test", OperatorType.ImageAdd, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, "", "any", value));
        }

        return op;
    }
}
