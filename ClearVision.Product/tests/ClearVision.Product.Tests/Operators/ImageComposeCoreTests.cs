using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Batch8_Wave1")]
public class ImageComposeCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderDependenciesAndCnfRules()
    {
        var type = typeof(ImageComposeOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        Assert.NotNull(providerAttr);
        Assert.Equal(typeof(ImageComposeExactImageContractProvider), providerAttr!.ProviderType);

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(ImageComposeCore), depTypes);
        Assert.Contains(typeof(ImageComposeExactImageContractProvider), depTypes);
        Assert.Contains(typeof(ImageContractVariantFactory), depTypes);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), depTypes);
        Assert.Contains(typeof(OperatorImageDepthHelper), depTypes);

        var paddingRules = type.GetCustomAttributes<OperatorParameterRuleAttribute>()
            .Where(r => r.Parameter == "Padding")
            .ToArray();
        Assert.Single(paddingRules);
        Assert.Equal(new[] { "Mode==ChannelMerge" }, paddingRules[0].DisabledWhenAll);
        Assert.Equal(new[] { "Mode==ChannelMerge" }, paddingRules[0].HiddenWhenAll);
        Assert.Equal(new[] { "Mode==ChannelMerge" }, paddingRules[0].IgnoredWhenAll);
        Assert.Equal(ImageComposeCore.PaddingRuleReasonCode, paddingRules[0].ReasonCode);

        var bgParam = type.GetCustomAttributes<OperatorParamAttribute>()
            .Single(p => p.Name == "BackgroundColor");
        Assert.False(bgParam.IsRequired);

        var bgRules = type.GetCustomAttributes<OperatorParameterRuleAttribute>()
            .Where(r => r.Parameter == "BackgroundColor")
            .ToArray();
        Assert.Single(bgRules);
        Assert.Equal(OperatorParameterRequiredPolicy.Optional, bgRules[0].RequiredPolicy);
        Assert.Equal(new[] { "Mode==ChannelMerge" }, bgRules[0].DisabledWhenAll);
        Assert.Equal(new[] { "Mode==ChannelMerge" }, bgRules[0].HiddenWhenAll);
        Assert.Equal(new[] { "Mode==ChannelMerge" }, bgRules[0].IgnoredWhenAll);
        Assert.Equal(ImageComposeCore.BackgroundColorRuleReasonCode, bgRules[0].ReasonCode);
    }

    [Fact]
    public void ContractProvider_ShouldDeclare4PortsBy28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new ImageComposeExactImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.ImageCompose,
            ImageComposeCore.AllInputPorts,
            OperatorLifecycle.Stable);

        Assert.Equal(4, contracts.Count);
        Assert.Equal(ImageComposeCore.AllInputPorts, contracts.Select(c => c.InputPort).ToArray());

        foreach (var contract in contracts)
        {
            Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("MinMax", contract.DynamicRangePolicy, StringComparison.OrdinalIgnoreCase);

            Assert.Equal(28, contract.Variants.Count);
            Assert.DoesNotContain(contract.Variants, v => v.Admission == ImageContractAdmission.Unknown);

            var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
            var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
            Assert.Equal(9, allowed.Length);
            Assert.Equal(19, rejected.Length);

            foreach (var variant in allowed)
            {
                Assert.DoesNotContain("MinMax", variant.ConversionPolicy, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("MinMax", variant.Condition, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("MinMax", variant.DynamicRangePolicy, StringComparison.OrdinalIgnoreCase);

                if (variant.Depth == ImageComposeCore.DepthCv32F)
                {
                    Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, variant.InputValuePolicy);
                    Assert.Equal(ImageComposeCore.FailureCodeNonFiniteInput, variant.FailureCode);
                }
                else
                {
                    Assert.Equal(ImageContractInputValuePolicy.Any, variant.InputValuePolicy);
                }
            }

            var rejectedC2 = rejected.Where(v => v.Channels == 2).ToArray();
            Assert.Equal(7, rejectedC2.Length);
            Assert.All(rejectedC2, v => Assert.Equal(ImageComposeCore.FailureCodeChannelsUnsupported, v.FailureCode));

            var rejectedDepths = rejected.Where(v => v.Channels != 2).ToArray();
            Assert.Equal(12, rejectedDepths.Length);
            Assert.All(rejectedDepths, v => Assert.Equal(ImageComposeCore.FailureCodeDepthUnsupported, v.FailureCode));
        }
    }

    [Fact]
    public void TryResolveParameters_WhenChannelMerge_ShouldPhysicallyIgnoreInvalidPaddingAndBackgroundColor()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Mode", "ChannelMerge" },
            { "Padding", -999 },
            { "BackgroundColor", "not-a-hex-color" }
        });

        var ok = ImageComposeCore.TryResolveParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Equal(ImageComposeMode.ChannelMerge, parameters.Mode);
        Assert.Equal(ImageComposeCore.DefaultPadding, parameters.Padding);
        Assert.Equal(ImageComposeCore.DefaultColorRgb, parameters.BackgroundColor);
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateInvalidModePaddingAndHexColor()
    {
        var dupOp = new Operator("ImageCompose", OperatorType.ImageCompose, 0, 0);
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", string.Empty, "string", "Horizontal"));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "mode", "mode", string.Empty, "string", "Vertical"));
        Assert.False(ImageComposeCore.TryResolveParameters(dupOp, out _, out _));

        object[] invalidModes = ["", "   ", "Overlay", 123, true];
        foreach (var mode in invalidModes)
        {
            var op = CreateOperator(new Dictionary<string, object> { { "Mode", mode } });
            Assert.False(ImageComposeCore.TryResolveParameters(op, out _, out _));
        }

        object[] invalidPaddings =
        [
            -1,
            ImageComposeCore.MaxPaddingPx + 1,
            true,
            1.5,
            2.5f,
            "2.5",
            "1,000",
            "NaN",
            "Infinity",
            JsonDocument.Parse("2.5").RootElement
        ];
        foreach (var padding in invalidPaddings)
        {
            var op = CreateOperator(new Dictionary<string, object>
            {
                { "Mode", "Horizontal" },
                { "Padding", padding }
            });
            Assert.False(ImageComposeCore.TryResolveParameters(op, out _, out _));
        }

        string[] invalidColors = ["red", "#12345", "#GGGGGG", "112233", "#123", "#1234567", "#123456789"];
        foreach (var color in invalidColors)
        {
            var op = CreateOperator(new Dictionary<string, object>
            {
                { "Mode", "Horizontal" },
                { "BackgroundColor", color }
            });
            Assert.False(ImageComposeCore.TryResolveParameters(op, out _, out _));
        }
    }

    [Theory]
    [InlineData(null, 0, 0, 0, 255)]
    [InlineData("", 0, 0, 0, 255)]
    [InlineData("   ", 0, 0, 0, 255)]
    [InlineData("#112233", 0x11, 0x22, 0x33, 255)]
    [InlineData(" #aAbBcCdD ", 0xAA, 0xBB, 0xCC, 0xDD)]
    public void TryParseHexColor_ShouldHandleDefaultsAndValidFormats(string? raw, byte r, byte g, byte b, byte a)
    {
        var ok = ImageComposeCore.TryParseHexColor(raw, out var color, out var error);

        Assert.True(ok, error);
        Assert.Equal(new ImageComposeColorRgb(r, g, b, a), color);
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlaceAndRejectDuplicates()
    {
        var inputs = new Dictionary<string, object>
        {
            { "image1", "v1" },
            { "IMAGE2", "v2" },
            { "Image3", "v3" },
            { "iMaGe4", "v4" }
        };

        var ok = ImageComposeCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("Image1"));
        Assert.True(inputs.ContainsKey("Image2"));
        Assert.True(inputs.ContainsKey("Image3"));
        Assert.True(inputs.ContainsKey("Image4"));
        Assert.Equal(4, inputs.Count);

        var dupInputs = new Dictionary<string, object>
        {
            { "Image1", "v1" },
            { "image1", "v1_dup" }
        };
        Assert.False(ImageComposeCore.TryNormalizeInputPorts(dupInputs, out var dupError));
        Assert.Contains("Image1", dupError);
    }

    [Fact]
    public void TryBuildLayoutPlan_ShouldComputeGeometryForHorizontalVerticalGridAndChannelMerge()
    {
        var specs3 = new[]
        {
            new ImageComposeImageSpec(40, 30, ImageComposeCore.DepthCv8U, 3),
            new ImageComposeImageSpec(50, 20, ImageComposeCore.DepthCv8U, 3),
            new ImageComposeImageSpec(30, 40, ImageComposeCore.DepthCv8U, 1)
        };

        var hParams = new ImageComposeParameters(ImageComposeMode.Horizontal, 10, ImageComposeCore.DefaultColorRgb);
        Assert.True(ImageComposeCore.TryBuildLayoutPlan(hParams, specs3, out var hPlan, out var hErr), hErr);
        Assert.Equal(140, hPlan.OutputWidth);
        Assert.Equal(40, hPlan.OutputHeight);
        Assert.Equal(3, hPlan.Columns);
        Assert.Equal(1, hPlan.Rows);
        Assert.Equal(50, hPlan.Placements[1].X);
        Assert.Equal(110, hPlan.Placements[2].X);

        var vParams = new ImageComposeParameters(ImageComposeMode.Vertical, 5, ImageComposeCore.DefaultColorRgb);
        Assert.True(ImageComposeCore.TryBuildLayoutPlan(vParams, specs3, out var vPlan, out var vErr), vErr);
        Assert.Equal(50, vPlan.OutputWidth);
        Assert.Equal(100, vPlan.OutputHeight);
        Assert.Equal(1, vPlan.Columns);
        Assert.Equal(3, vPlan.Rows);
        Assert.Equal(35, vPlan.Placements[1].Y);
        Assert.Equal(60, vPlan.Placements[2].Y);

        var gParams = new ImageComposeParameters(ImageComposeMode.Grid, 10, ImageComposeCore.DefaultColorRgb);
        Assert.True(ImageComposeCore.TryBuildLayoutPlan(gParams, specs3, out var gPlan, out var gErr), gErr);
        Assert.Equal(110, gPlan.OutputWidth);
        Assert.Equal(90, gPlan.OutputHeight);
        Assert.Equal(2, gPlan.Columns);
        Assert.Equal(2, gPlan.Rows);
        Assert.Equal(60, gPlan.Placements[1].X);
        Assert.Equal(0, gPlan.Placements[1].Y);
        Assert.Equal(0, gPlan.Placements[2].X);
        Assert.Equal(50, gPlan.Placements[2].Y);

        // ChannelMerge preserves shared depth (16U) and ignores Image4.
        var mergeSpecs = new[]
        {
            new ImageComposeImageSpec(16, 12, ImageComposeCore.DepthCv16U, 1),
            new ImageComposeImageSpec(16, 12, ImageComposeCore.DepthCv16U, 1),
            new ImageComposeImageSpec(16, 12, ImageComposeCore.DepthCv16U, 1),
            new ImageComposeImageSpec(99, 99, ImageComposeCore.DepthCv8U, 3)
        };
        var mParams = new ImageComposeParameters(ImageComposeMode.ChannelMerge, 0, ImageComposeCore.DefaultColorRgb);
        Assert.True(ImageComposeCore.TryBuildLayoutPlan(mParams, mergeSpecs, out var mPlan, out var mErr), mErr);
        Assert.Equal(16, mPlan.OutputWidth);
        Assert.Equal(12, mPlan.OutputHeight);
        Assert.Equal(ImageComposeCore.DepthCv16U, mPlan.OutputDepthName);
        Assert.Equal(3, mPlan.OutputChannels);
        Assert.Equal(3, mPlan.Placements.Count);

        // ChannelMerge with mixed depths normalizes to CV_8U.
        var mixedSpecs = new[]
        {
            new ImageComposeImageSpec(16, 12, ImageComposeCore.DepthCv16U, 1),
            new ImageComposeImageSpec(16, 12, ImageComposeCore.DepthCv8U, 1)
        };
        Assert.True(ImageComposeCore.TryBuildLayoutPlan(mParams, mixedSpecs, out var mixedPlan, out var mixedErr), mixedErr);
        Assert.Equal(ImageComposeCore.DepthCv8U, mixedPlan.OutputDepthName);
    }

    [Fact]
    public void TryBuildLayoutPlan_ShouldRejectMismatchedChannelMergeAndOversizedCanvases()
    {
        var mParams = new ImageComposeParameters(ImageComposeMode.ChannelMerge, 0, ImageComposeCore.DefaultColorRgb);
        var mismatchSpecs = new[]
        {
            new ImageComposeImageSpec(16, 12, ImageComposeCore.DepthCv8U, 1),
            new ImageComposeImageSpec(20, 12, ImageComposeCore.DepthCv8U, 1)
        };
        Assert.False(ImageComposeCore.TryBuildLayoutPlan(mParams, mismatchSpecs, out _, out var mismatchError));
        Assert.Contains("identical dimensions", mismatchError);

        var hParams = new ImageComposeParameters(ImageComposeMode.Horizontal, 100, ImageComposeCore.DefaultColorRgb);
        var overWidthSpecs = new[]
        {
            new ImageComposeImageSpec(20_000, 100, ImageComposeCore.DepthCv8U, 3),
            new ImageComposeImageSpec(20_000, 100, ImageComposeCore.DepthCv8U, 3)
        };
        Assert.False(ImageComposeCore.TryBuildLayoutPlan(hParams, overWidthSpecs, out _, out var overWidthError));
        Assert.Contains("32768", overWidthError);

        var overPixelParams = new ImageComposeParameters(ImageComposeMode.Horizontal, 0, ImageComposeCore.DefaultColorRgb);
        var overPixelSpecs = new[]
        {
            new ImageComposeImageSpec(10_000, 6_000, ImageComposeCore.DepthCv8U, 3),
            new ImageComposeImageSpec(10_000, 6_000, ImageComposeCore.DepthCv8U, 3)
        };
        Assert.False(ImageComposeCore.TryBuildLayoutPlan(overPixelParams, overPixelSpecs, out _, out var overPixelError));
        Assert.Contains("100000000", overPixelError);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageCompose", OperatorType.ImageCompose, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }
}
