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
public sealed class ImageBlendCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareGenerationDependencies_AndPorts()
    {
        var operatorClrType = typeof(ImageBlendOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("图像融合");
        meta.CategoryId.Should().Be(OperatorCategoryId.ImagePreprocessing);

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ImageBlendImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(ImageBlendCore),
            typeof(ImageBlendImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.ImageBlend)!;
        metadata.Should().NotBeNull();
        metadata.InputPorts.Select(static p => p.Name).Should().Equal("Background", "Foreground");
        metadata.OutputPorts.Select(static p => p.Name).Should().Equal("Image");
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28ExactDefaultVariantsPerPort_ZeroUnknown_AndZeroForbiddenPolicySubstring()
    {
        var forbiddenPolicySubstring = string.Concat("Min", "Max");
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(ImageBlendOperator),
            OperatorType.ImageBlend);

        contracts.Should().HaveCount(2);
        contracts.Select(static c => c.InputPort).Should().Equal("Background", "Foreground");

        foreach (var contract in contracts)
        {
            contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            contract.SupportedChannels.Should().Equal(1, 3, 4);
            contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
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
            allowed.Should().HaveCount(9);
            allowed.Should().OnlyContain(static v => v.Verification == ImageContractVerification.VerifiedSupport);

            var floatingAllowed = allowed.Where(static v => v.Depth == "CV_32F").ToArray();
            floatingAllowed.Should().HaveCount(3);
            floatingAllowed.Should().OnlyContain(static v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == ImageBlendCore.FailureCodeNonFiniteInput);

            var integerAllowed = allowed.Where(static v => v.Depth is "CV_8U" or "CV_16U").ToArray();
            integerAllowed.Should().HaveCount(6);
            integerAllowed.Should().OnlyContain(static v => v.InputValuePolicy == ImageContractInputValuePolicy.Any);

            var rejected = contract.Variants.Where(static v => v.Admission == ImageContractAdmission.Rejected).ToArray();
            rejected.Should().HaveCount(19);

            var c2Rejected = rejected.Where(static v => v.Channels == 2).ToArray();
            c2Rejected.Should().HaveCount(7);
            c2Rejected.Should().OnlyContain(static v => v.FailureCode == ImageBlendCore.FailureCodeChannelsUnsupported);

            var depthRejected = rejected.Where(static v => v.Channels != 2).ToArray();
            depthRejected.Should().HaveCount(12);
            depthRejected.Should().OnlyContain(static v =>
                (v.Depth == "CV_8S" || v.Depth == "CV_16S" || v.Depth == "CV_32S" || v.Depth == "CV_64F") &&
                (v.Channels == 1 || v.Channels == 3 || v.Channels == 4) &&
                v.FailureCode == ImageBlendCore.FailureCodeDepthUnsupported);

            foreach (var variant in contract.Variants)
            {
                var ok = ImageBlendCore.TryValidateImageLayout(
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

    [Fact]
    public void ValidateParameters_WithInvariantStringsUnderGermanCulture_ShouldSucceed()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var sut = new ImageBlendOperator(NullLogger<ImageBlendOperator>.Instance);
            var op = CreateOperator(
                ("Alpha", "0.25"),
                ("Beta", "0.75"),
                ("Gamma", "-12.5"));

            sut.ValidateParameters(op).IsValid.Should().BeTrue();
            ImageBlendCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
            resolved.Alpha.Should().Be(0.25);
            resolved.Beta.Should().Be(0.75);
            resolved.Gamma.Should().Be(-12.5);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("Alpha", -0.001)]
    [InlineData("Alpha", 1.001)]
    [InlineData("Alpha", "0,5")]
    [InlineData("Alpha", "1,000")]
    [InlineData("Alpha", "NaN")]
    [InlineData("Alpha", "Infinity")]
    [InlineData("Alpha", true)]
    [InlineData("Beta", -0.1)]
    [InlineData("Beta", 1.1)]
    [InlineData("Beta", "0,5")]
    [InlineData("Beta", "-Infinity")]
    [InlineData("Beta", false)]
    [InlineData("Gamma", -255.01)]
    [InlineData("Gamma", 255.01)]
    [InlineData("Gamma", "12,5")]
    [InlineData("Gamma", "1,000")]
    [InlineData("Gamma", "NaN")]
    [InlineData("Gamma", "Infinity")]
    [InlineData("Gamma", "-Infinity")]
    [InlineData("Gamma", true)]
    public void ValidateParameters_WithInvalidValuesUnderGermanCulture_ShouldReject(
        string paramName,
        object invalidValue)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var sut = new ImageBlendOperator(NullLogger<ImageBlendOperator>.Instance);
            var op = CreateOperator((paramName, invalidValue));

            sut.ValidateParameters(op).IsValid.Should().BeFalse();
            ImageBlendCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
            error.Should().Contain(paramName);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolveParameters_WithDuplicateCaseInsensitiveParameterNames_ShouldReject()
    {
        var op = CreateOperator(("Alpha", 0.4));
        op.AddParameter(new Parameter(Guid.NewGuid(), "alpha", "alpha", "", "double", 0.6));

        var sut = new ImageBlendOperator(NullLogger<ImageBlendOperator>.Instance);
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        ImageBlendCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Alpha");
    }

    [Fact]
    public void StrictParser_WithJsonElementAndBoxedNonFiniteValues_ShouldHandleProperly()
    {
        using var doc = JsonDocument.Parse("""{"a": 0.5, "b": "0.25", "badBool": true, "badStr": "0,5"}""");
        ImageBlendCore.TryParseStrictFiniteDouble(doc.RootElement.GetProperty("a"), out var a).Should().BeTrue();
        a.Should().Be(0.5);
        ImageBlendCore.TryParseStrictFiniteDouble(doc.RootElement.GetProperty("b"), out var b).Should().BeTrue();
        b.Should().Be(0.25);
        ImageBlendCore.TryParseStrictFiniteDouble(doc.RootElement.GetProperty("badBool"), out _).Should().BeFalse();
        ImageBlendCore.TryParseStrictFiniteDouble(doc.RootElement.GetProperty("badStr"), out _).Should().BeFalse();

        foreach (var raw in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity, float.NegativeInfinity, true, false })
        {
            ImageBlendCore.TryParseStrictFiniteDouble(raw, out _).Should().BeFalse($"raw={raw}");
        }
    }

    [Fact]
    public void TryResolveInputEntries_ShouldAcceptCaseInsensitiveKeys_AndRejectDuplicateConflicts()
    {
        var lowercase = new Dictionary<string, object>
        {
            ["background"] = "bg",
            ["FOREGROUND"] = "fg"
        };

        ImageBlendCore.TryResolveInputEntries(lowercase, out var bgKey, out var bgVal, out var fgKey, out var fgVal, out var err)
            .Should().BeTrue(err);
        bgKey.Should().Be("background");
        bgVal.Should().Be("bg");
        fgKey.Should().Be("FOREGROUND");
        fgVal.Should().Be("fg");

        var duplicateBg = new Dictionary<string, object>
        {
            ["Background"] = "bg1",
            ["background"] = "bg2",
            ["Foreground"] = "fg"
        };
        ImageBlendCore.TryResolveInputEntries(duplicateBg, out _, out _, out _, out _, out var dupErr)
            .Should().BeFalse();
        dupErr.Should().Contain("Background");
    }

    [Fact]
    public void ComputeAlignmentPlan_ShouldResizeOnSizeDiff_AndRejectDepthOrChannelMismatch()
    {
        var same = ImageBlendCore.ComputeAlignmentPlan(4, 4, ImageBlendDepth.Cv8U, 3, 4, 4, ImageBlendDepth.Cv8U, 3);
        same.IsSuccess.Should().BeTrue();
        same.Kind.Should().Be(ImageBlendAlignmentKind.DirectSameSize);
        same.RequiresResize.Should().BeFalse();

        var resize = ImageBlendCore.ComputeAlignmentPlan(8, 6, ImageBlendDepth.Cv16U, 1, 4, 3, ImageBlendDepth.Cv16U, 1);
        resize.IsSuccess.Should().BeTrue();
        resize.Kind.Should().Be(ImageBlendAlignmentKind.ResizeForegroundToBackground);
        resize.RequiresResize.Should().BeTrue();
        resize.TargetWidth.Should().Be(8);
        resize.TargetHeight.Should().Be(6);

        var depthMismatch = ImageBlendCore.ComputeAlignmentPlan(4, 4, ImageBlendDepth.Cv8U, 3, 4, 4, ImageBlendDepth.Cv16U, 3);
        depthMismatch.IsSuccess.Should().BeFalse();
        depthMismatch.FailureCode.Should().Be(ImageBlendCore.FailureCodeTypeMismatch);

        var channelMismatch = ImageBlendCore.ComputeAlignmentPlan(4, 4, ImageBlendDepth.Cv32F, 1, 4, 4, ImageBlendDepth.Cv32F, 3);
        channelMismatch.IsSuccess.Should().BeFalse();
        channelMismatch.FailureCode.Should().Be(ImageBlendCore.FailureCodeTypeMismatch);
    }

    [Fact]
    public void TryExecuteManaged_ShouldVerifySaturation_Resize_AndFloatFiniteGates()
    {
        // 8U positive & negative Gamma saturation
        var satPos = new ImageBlendParameters(1.0, 1.0, 100.0);
        ImageBlendCore.TryExecuteManaged(
                [200], 1, 1, ImageBlendDepth.Cv8U, 1,
                [100], 1, 1, ImageBlendDepth.Cv8U, 1,
                satPos,
                out var out8Pos,
                out _,
                out _,
                out var err1)
            .Should().BeTrue(err1);
        out8Pos.Should().Equal(255);

        var satNeg = new ImageBlendParameters(1.0, 1.0, -100.0);
        ImageBlendCore.TryExecuteManaged(
                [20], 1, 1, ImageBlendDepth.Cv8U, 1,
                [30], 1, 1, ImageBlendDepth.Cv8U, 1,
                satNeg,
                out var out8Neg,
                out _,
                out _,
                out var err2)
            .Should().BeTrue(err2);
        out8Neg.Should().Equal(0);

        // 16U saturation
        ImageBlendCore.TryExecuteManaged(
                [60000], 1, 1, ImageBlendDepth.Cv16U, 1,
                [10000], 1, 1, ImageBlendDepth.Cv16U, 1,
                new ImageBlendParameters(1.0, 1.0, 0.0),
                out var out16,
                out _,
                out _,
                out var err3)
            .Should().BeTrue(err3);
        out16.Should().Equal(65535);

        // 32F pre-gate rejects NaN / Infinity
        ImageBlendCore.TryExecuteManaged(
                [double.NaN], 1, 1, ImageBlendDepth.Cv32F, 1,
                [1.0], 1, 1, ImageBlendDepth.Cv32F, 1,
                new ImageBlendParameters(0.5, 0.5, 0.0),
                out _,
                out _,
                out var preCode,
                out _)
            .Should().BeFalse();
        preCode.Should().Be(ImageBlendCore.FailureCodeNonFiniteInput);

        // 32F post-gate rejects overflow to +Infinity
        ImageBlendCore.TryExecuteManaged(
                [3.0e38], 1, 1, ImageBlendDepth.Cv32F, 1,
                [3.0e38], 1, 1, ImageBlendDepth.Cv32F, 1,
                new ImageBlendParameters(1.0, 1.0, 0.0),
                out var overflowOut,
                out _,
                out var postCode,
                out _)
            .Should().BeFalse();
        overflowOut.Should().BeNull();
        postCode.Should().Be(ImageBlendCore.FailureCodeNonFiniteOutput);
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("image_blend_test", OperatorType.ImageBlend, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, "", "any", value));
        }

        return op;
    }
}
