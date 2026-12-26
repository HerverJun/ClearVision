// ImageResizeCoreTests.cs
// ImageResizeCore 纯托管单元测试（零 OpenCV 调用）

using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageResizeCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndGenerationDependencies()
    {
        var type = typeof(ImageResizeOperator);

        var contractProvider = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractProvider.Should().NotBeNull();
        contractProvider!.ProviderType.Should().Be(typeof(ImageResizeImageContractProvider));

        var dependencies = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(ImageResizeCore));
        dependencies.Should().Contain(typeof(ImageResizeImageContractProvider));
        dependencies.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));
    }

    [Fact]
    public void OperatorParameterRules_ShouldIsolateWidthHeightAndScaleFactorWithSingleCnfRule()
    {
        var rules = typeof(ImageResizeOperator).GetCustomAttributes<OperatorParameterRuleAttribute>().ToArray();

        var widthRule = rules.Should().ContainSingle(r => r.Parameter == "Width").Subject;
        widthRule.DisabledWhenAll.Should().Equal("UseScale==true");
        widthRule.HiddenWhenAll.Should().Equal("UseScale==true");
        widthRule.IgnoredWhenAll.Should().Equal("UseScale==true");

        var heightRule = rules.Should().ContainSingle(r => r.Parameter == "Height").Subject;
        heightRule.DisabledWhenAll.Should().Equal("UseScale==true");
        heightRule.HiddenWhenAll.Should().Equal("UseScale==true");
        heightRule.IgnoredWhenAll.Should().Equal("UseScale==true");

        var scaleRule = rules.Should().ContainSingle(r => r.Parameter == "ScaleFactor").Subject;
        scaleRule.DisabledWhenAll.Should().Equal("UseScale!=true");
        scaleRule.HiddenWhenAll.Should().Equal("UseScale!=true");
        scaleRule.IgnoredWhenAll.Should().Equal("UseScale!=true");
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28VariantsWithNoUnknownAndNoMinMax()
    {
        var provider = new ImageResizeImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.ImageResize, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.NonFinitePolicy.Should().Contain("Reject");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Should().NotContain(v => v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(15);
        allowed.Select(v => v.Depth).Distinct().Should().BeEquivalentTo(["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"]);
        allowed.Select(v => v.Channels).Distinct().Should().BeEquivalentTo([1, 3, 4]);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite);

        var rejectedDepth = contract.Variants.Where(v => v.FailureCode == ImageResizeCore.DepthUnsupportedFailureCode).ToArray();
        rejectedDepth.Should().HaveCount(6);
        rejectedDepth.Select(v => v.Depth).Distinct().Should().BeEquivalentTo(["CV_8S", "CV_32S"]);

        var rejectedChannels = contract.Variants.Where(v => v.FailureCode == ImageResizeCore.ChannelsUnsupportedFailureCode).ToArray();
        rejectedChannels.Should().HaveCount(7);
        rejectedChannels.Should().OnlyContain(v => v.Channels == 2);
    }

    [Fact]
    public void TryResolveParameters_WithBareOperator_ShouldReturnLegacyDefaults()
    {
        var op = new Operator("Resize", OperatorType.ImageResize, 0, 0);

        ImageResizeCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.UseScale.Should().BeFalse();
        parameters.Width.Should().Be(640);
        parameters.Height.Should().Be(480);
        parameters.ScaleFactor.Should().Be(1.0);
        parameters.Interpolation.Should().Be(ImageResizeInterpolation.Linear);
        parameters.NormalizedInterpolation.Should().Be("Linear");
    }

    [Fact]
    public void TryResolveParameters_ShouldPhysicallyIsolateHiddenDirtyParameters()
    {
        var fixedMode = CreateOperator(
            ("UseScale", false),
            ("Width", 320),
            ("Height", 240),
            ("ScaleFactor", "bad"));
        ImageResizeCore.ValidateParameters(fixedMode).IsValid.Should().BeTrue();
        ImageResizeCore.TryResolveParameters(fixedMode, out var fixedParams, out _).Should().BeTrue();
        fixedParams.ScaleFactor.Should().Be(1.0);

        var scaleMode = CreateOperator(
            ("UseScale", true),
            ("Width", -999),
            ("Height", "invalid"),
            ("ScaleFactor", 2.5));
        ImageResizeCore.ValidateParameters(scaleMode).IsValid.Should().BeTrue();
        ImageResizeCore.TryResolveParameters(scaleMode, out var scaleParams, out _).Should().BeTrue();
        scaleParams.Width.Should().Be(640);
        scaleParams.Height.Should().Be(480);
        scaleParams.ScaleFactor.Should().Be(2.5);
    }

    [Theory]
    [InlineData("nearest", "Nearest")]
    [InlineData("Linear", "Linear")]
    [InlineData("CUBIC", "Cubic")]
    [InlineData("Area", "Area")]
    [InlineData("lanczos4", "Lanczos4")]
    public void TryResolveParameters_ShouldParseAllSupportedInterpolationsCaseInsensitively(
        string raw, string expectedNormalized)
    {
        var op = CreateOperator(("Interpolation", raw));

        ImageResizeCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.Interpolation.ToString().Should().Be(expectedNormalized);
        parameters.NormalizedInterpolation.Should().Be(expectedNormalized);
    }

    [Theory]
    [InlineData("Bilinear")]
    [InlineData("Unknown")]
    [InlineData("")]
    public void TryResolveParameters_ShouldRejectUnknownInterpolation(string raw)
    {
        var op = CreateOperator(("Interpolation", raw));

        ImageResizeCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateParameterNames()
    {
        var op = CreateOperator(("Width", 320), ("width", 640));

        ImageResizeCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("320.5")]
    [InlineData(true)]
    [InlineData(0)]
    [InlineData(8193)]
    public void TryResolveParameters_ShouldRejectInvalidWidth(object rawWidth)
    {
        var op = CreateOperator(("UseScale", false), ("Width", rawWidth));

        ImageResizeCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1,5")]
    [InlineData(true)]
    [InlineData(0.005)]
    [InlineData(10.5)]
    public void TryResolveParameters_ShouldRejectInvalidScaleFactorWhenUseScaleIsTrue(object rawScale)
    {
        var op = CreateOperator(("UseScale", true), ("ScaleFactor", rawScale));

        ImageResizeCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldUseInvariantCultureEvenUnderCommaDecimalCulture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var op = CreateOperator(
                ("UseScale", JsonDocument.Parse("true").RootElement),
                ("ScaleFactor", "1.25"));

            ImageResizeCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
            parameters.UseScale.Should().BeTrue();
            parameters.ScaleFactor.Should().Be(1.25);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolveTargetDimensions_ShouldRejectSubPixelScaledResult()
    {
        var parameters = new ImageResizeParameters(
            UseScale: true,
            Width: 640,
            Height: 480,
            ScaleFactor: 0.04,
            Interpolation: ImageResizeInterpolation.Linear,
            NormalizedInterpolation: "Linear");

        ImageResizeCore.TryResolveTargetDimensions(10, 10, parameters, out _, out var error).Should().BeFalse();
        error.Should().Contain("1x1");
    }

    [Fact]
    public void TryResolveTargetDimensions_ShouldRejectScaledOverflowAndExcessiveTotalPixels()
    {
        var hugeScale = new ImageResizeParameters(
            UseScale: true,
            Width: 640,
            Height: 480,
            ScaleFactor: 10.0,
            Interpolation: ImageResizeInterpolation.Linear,
            NormalizedInterpolation: "Linear");

        // 4000 * 10 = 40000 > 32768
        ImageResizeCore.TryResolveTargetDimensions(4000, 1000, hugeScale, out _, out var sideError).Should().BeFalse();
        sideError.Should().Contain("32768");

        // 20000 * 20000 = 400_000_000 > 268_435_456
        ImageResizeCore.TryResolveTargetDimensions(2000, 2000, hugeScale, out _, out var totalError).Should().BeFalse();
        totalError.Should().Contain("268435456");
    }

    [Fact]
    public void TryResolveParameters_WithPipeLabeledInterpolation_ShouldParseValidAndRejectMalformed()
    {
        var okOp = CreateOperator(("Interpolation", "Lanczos4|Lanczos插值"));
        ImageResizeCore.TryResolveParameters(okOp, out var parsed, out var err).Should().BeTrue(err);
        parsed.Interpolation.Should().Be(ImageResizeInterpolation.Lanczos4);
        parsed.NormalizedInterpolation.Should().Be("Lanczos4");

        var badOp = CreateOperator(("Interpolation", "Linear|"));
        ImageResizeCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeImageInputKey_ShouldCanonicalizeLowercaseKeyAndRejectDuplicates()
    {
        var payload = new object();
        var inputs = new Dictionary<string, object> { ["image"] = payload };

        ImageResizeCore.TryNormalizeImageInputKey(inputs, out var hasEntry, out var error).Should().BeTrue(error);
        hasEntry.Should().BeTrue();
        inputs.Should().ContainKey("Image").And.NotContainKey("image");
        inputs["Image"].Should().BeSameAs(payload);

        var ambiguous = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };
        ImageResizeCore.TryNormalizeImageInputKey(ambiguous, out _, out var dupError).Should().BeFalse();
        dupError.Should().NotBeNullOrWhiteSpace();
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("Resize", OperatorType.ImageResize, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
