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
public sealed class ImageSubtractCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProvider_GenerationDependencies_AndPorts()
    {
        var operatorClrType = typeof(ImageSubtractOperator);

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ImageSubtractImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(ImageSubtractCore),
            typeof(ImageSubtractImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.ImageSubtract)!;
        metadata.Should().NotBeNull();
        metadata.InputPorts.Select(static p => p.Name).Should().Equal("Image1", "Image2");
        metadata.OutputPorts.Select(static p => p.Name).Should().Equal("Image", "MinDifference", "MaxDifference", "MeanDifference");
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28ExactVariantsPerPort_ZeroUnknown_AndNoMinMaxSubstring()
    {
        var forbiddenSubstring = string.Concat("Min", "Max");
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(ImageSubtractOperator),
            OperatorType.ImageSubtract);

        contracts.Should().HaveCount(2);
        contracts.Select(static c => c.InputPort).Should().Equal("Image1", "Image2");

        foreach (var contract in contracts)
        {
            contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            contract.SupportedChannels.Should().Equal(1, 3, 4);
            contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
            contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf(forbiddenSubstring);
            contract.InputDepthPolicy.Should().NotContainEquivalentOf(forbiddenSubstring);
            contract.OutputDepthPolicy.Should().NotContainEquivalentOf(forbiddenSubstring);
            contract.DynamicRangePolicy.Should().NotContainEquivalentOf(forbiddenSubstring);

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
                v.FailureCode == ImageSubtractCore.FailureCodeNonFiniteInput);

            var integerAllowed = allowed.Where(static v => v.Depth is "CV_8U" or "CV_16U").ToArray();
            integerAllowed.Should().HaveCount(6);
            integerAllowed.Should().OnlyContain(static v => v.InputValuePolicy == ImageContractInputValuePolicy.Any);

            var rejected = contract.Variants.Where(static v => v.Admission == ImageContractAdmission.Rejected).ToArray();
            rejected.Should().HaveCount(19);

            var c2Rejected = rejected.Where(static v => v.Channels == 2).ToArray();
            c2Rejected.Should().HaveCount(7);
            c2Rejected.Should().OnlyContain(static v => v.FailureCode == ImageSubtractCore.FailureCodeChannelsUnsupported);

            var depthRejected = rejected.Where(static v => v.Channels != 2).ToArray();
            depthRejected.Should().HaveCount(12);
            depthRejected.Should().OnlyContain(static v =>
                (v.Depth == "CV_8S" || v.Depth == "CV_16S" || v.Depth == "CV_32S" || v.Depth == "CV_64F") &&
                (v.Channels == 1 || v.Channels == 3 || v.Channels == 4) &&
                v.FailureCode == ImageSubtractCore.FailureCodeDepthUnsupported);

            foreach (var variant in contract.Variants)
            {
                var ok = ImageSubtractCore.TryValidateImageLayout(
                    variant.Depth,
                    variant.Channels,
                    contract.InputPort,
                    out _,
                    out var failureCode,
                    out _);

                if (variant.Admission == ImageContractAdmission.Allowed)
                {
                    ok.Should().BeTrue($"{contract.InputPort}:{variant.Depth}C{variant.Channels}");
                }
                else
                {
                    ok.Should().BeFalse($"{contract.InputPort}:{variant.Depth}C{variant.Channels}");
                    failureCode.Should().Be(variant.FailureCode);
                }
            }
        }
    }

    [Fact]
    public void ValidateParameters_WithValidBooleanForms_ShouldSucceed()
    {
        var sut = new ImageSubtractOperator(NullLogger<ImageSubtractOperator>.Instance);

        var opDefault = new Operator("Subtract", OperatorType.ImageSubtract, 0, 0);
        sut.ValidateParameters(opDefault).IsValid.Should().BeTrue();
        ImageSubtractCore.TryResolveParameters(opDefault, out var defaultParams, out _).Should().BeTrue();
        defaultParams.AbsoluteDiff.Should().BeTrue();

        foreach (var (raw, expected) in new (object, bool)[]
        {
            (true, true),
            (false, false),
            ("true", true),
            ("  FALSE ", false),
            (JsonDocument.Parse("true").RootElement.Clone(), true),
            (JsonDocument.Parse("false").RootElement.Clone(), false),
            (JsonDocument.Parse("\"true\"").RootElement.Clone(), true)
        })
        {
            var op = CreateOperator(("AbsoluteDiff", raw));
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
            ImageSubtractCore.TryResolveParameters(op, out var resolved, out var err).Should().BeTrue(err);
            resolved.AbsoluteDiff.Should().Be(expected);
        }
    }

    [Theory]
    [MemberData(nameof(InvalidAbsoluteDiffValues))]
    public void ValidateParameters_WithInvalidAbsoluteDiff_ShouldFailClosed(object rawValue)
    {
        var sut = new ImageSubtractOperator(NullLogger<ImageSubtractOperator>.Instance);
        var op = CreateOperator(("AbsoluteDiff", rawValue));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        ImageSubtractCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseStrictBool_WithNonFiniteDoubles_ShouldReturnFalse()
    {
        ImageSubtractCore.TryParseStrictBool(double.NaN, out _).Should().BeFalse();
        ImageSubtractCore.TryParseStrictBool(double.PositiveInfinity, out _).Should().BeFalse();
        ImageSubtractCore.TryParseStrictBool(double.NegativeInfinity, out _).Should().BeFalse();
    }

    public static IEnumerable<object[]> InvalidAbsoluteDiffValues()
    {
        yield return ["abc"];
        yield return [""];
        yield return ["   "];
        yield return ["1"];
        yield return ["0"];
        yield return [1];
        yield return [0];
        yield return ["NaN"];
        yield return ["Infinity"];
        yield return [JsonDocument.Parse("123").RootElement.Clone()];
    }

    [Fact]
    public void ValidateParameters_WithDuplicateCaseInsensitiveParameter_ShouldFailClosed()
    {
        var sut = new ImageSubtractOperator(NullLogger<ImageSubtractOperator>.Instance);
        var op = CreateOperator(("AbsoluteDiff", true), ("absolutediff", false));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveInputEntries_ShouldDetectDuplicateCaseInsensitiveKeys_AndMissingInputs()
    {
        var duplicate = new Dictionary<string, object>
        {
            ["Image1"] = new object(),
            ["image1"] = new object(),
            ["Image2"] = new object()
        };
        ImageSubtractCore.TryResolveInputEntries(duplicate, out _, out _, out _, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Image1");

        var missing2 = new Dictionary<string, object>
        {
            ["Image1"] = new object()
        };
        ImageSubtractCore.TryResolveInputEntries(missing2, out _, out _, out _, out _, out var missingError).Should().BeFalse();
        missingError.Should().Be("Image2 is required.");

        var lowerValid = new Dictionary<string, object>
        {
            ["image1"] = new object(),
            ["image2"] = new object()
        };
        ImageSubtractCore.TryResolveInputEntries(lowerValid, out var k1, out _, out var k2, out _, out _).Should().BeTrue();
        k1.Should().Be("image1");
        k2.Should().Be("image2");
    }

    [Fact]
    public void EvaluatePairLayout_ShouldAllowMatchingSupportedLayout_AndRejectMismatchOrUnsupported()
    {
        var same = ImageSubtractCore.EvaluatePairLayout("CV_16U", 3, 64, 48, "CV_16U", 3, 64, 48, out var depthSame);
        same.IsSuccess.Should().BeTrue();
        same.Kind.Should().Be(ImageSubtractAlignmentKind.DirectSameSize);
        depthSame.Should().Be(ImageSubtractDepth.Cv16U);

        var resize = ImageSubtractCore.EvaluatePairLayout("CV_32F", 4, 64, 48, "CV_32F", 4, 32, 24, out _);
        resize.IsSuccess.Should().BeTrue();
        resize.Kind.Should().Be(ImageSubtractAlignmentKind.ResizeToReference);

        var depthMismatch = ImageSubtractCore.EvaluatePairLayout("CV_8U", 1, 10, 10, "CV_16U", 1, 10, 10, out _);
        depthMismatch.IsSuccess.Should().BeFalse();
        depthMismatch.FailureCode.Should().Be(ImageSubtractCore.FailureCodePairMismatch);

        var channelMismatch = ImageSubtractCore.EvaluatePairLayout("CV_8U", 3, 10, 10, "CV_8U", 4, 10, 10, out _);
        channelMismatch.IsSuccess.Should().BeFalse();
        channelMismatch.FailureCode.Should().Be(ImageSubtractCore.FailureCodePairMismatch);

        var c2Rejected = ImageSubtractCore.EvaluatePairLayout("CV_8U", 2, 10, 10, "CV_8U", 2, 10, 10, out _);
        c2Rejected.IsSuccess.Should().BeFalse();
        c2Rejected.FailureCode.Should().Be(ImageSubtractCore.FailureCodeChannelsUnsupported);

        var f64Rejected = ImageSubtractCore.EvaluatePairLayout("CV_64F", 1, 10, 10, "CV_64F", 1, 10, 10, out _);
        f64Rejected.IsSuccess.Should().BeFalse();
        f64Rejected.FailureCode.Should().Be(ImageSubtractCore.FailureCodeDepthUnsupported);
    }

    [Theory]
    [InlineData("CV_8U", 1)]
    [InlineData("CV_8U", 3)]
    [InlineData("CV_8U", 4)]
    [InlineData("CV_16U", 1)]
    [InlineData("CV_16U", 3)]
    [InlineData("CV_16U", 4)]
    [InlineData("CV_32F", 1)]
    [InlineData("CV_32F", 3)]
    [InlineData("CV_32F", 4)]
    public void TryComputeManagedStatistics_AcrossAllAllowedVariants_ShouldPreserveExpectedPrecision(
        string depthName,
        int channels)
    {
        ImageSubtractCore.TryValidateImageLayout(depthName, channels, "Image1", out var depth, out _, out _).Should().BeTrue();
        var scale = depth == ImageSubtractDepth.Cv16U ? 1000.0 : depth == ImageSubtractDepth.Cv32F ? 0.25 : 1.0;
        var a = new double[2 * channels];
        var b = new double[2 * channels];

        for (var p = 0; p < 2; p++)
        {
            for (var c = 0; c < channels; c++)
            {
                a[(p * channels) + c] = p == 0 ? 50.0 * scale : 10.0 * scale;
                b[(p * channels) + c] = p == 0 ? 20.0 * scale : 40.0 * scale;
            }
        }

        ImageSubtractCore.TryComputeManagedStatistics(a, b, 2, 1, depth, channels, true, out var absStats, out _, out var errAbs)
            .Should().BeTrue(errAbs);
        absStats.MinDifference.Should().BeApproximately(30.0 * scale, 1e-6);
        absStats.MaxDifference.Should().BeApproximately(30.0 * scale, 1e-6);
        absStats.MeanDifference.Should().BeApproximately(30.0 * scale, 1e-6);

        ImageSubtractCore.TryComputeManagedStatistics(a, b, 2, 1, depth, channels, false, out var satStats, out _, out var errSat)
            .Should().BeTrue(errSat);
        if (depth == ImageSubtractDepth.Cv32F)
        {
            satStats.MinDifference.Should().BeApproximately(-30.0 * scale, 1e-6);
            satStats.MaxDifference.Should().BeApproximately(30.0 * scale, 1e-6);
            satStats.MeanDifference.Should().BeApproximately(0.0, 1e-6);
        }
        else
        {
            satStats.MinDifference.Should().BeApproximately(0.0, 1e-6);
            satStats.MaxDifference.Should().BeApproximately(30.0 * scale, 1e-6);
            satStats.MeanDifference.Should().BeApproximately(15.0 * scale, 1e-6);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryComputeManagedStatistics_Float32Overflow_ShouldFailClosed(bool absoluteDiff)
    {
        var a = new[] { 3.0e38 };
        var b = new[] { -3.0e38 };

        ImageSubtractCore.TryComputeManagedStatistics(
                a,
                b,
                1,
                1,
                ImageSubtractDepth.Cv32F,
                1,
                absoluteDiff,
                out _,
                out var failureCode,
                out _)
            .Should().BeFalse();
        failureCode.Should().Be(ImageSubtractCore.FailureCodeNonFiniteOutput);
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("Subtract", OperatorType.ImageSubtract, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
