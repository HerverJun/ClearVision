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
[Trait("Category", "Batch7_Wave2")]
public class CopyMakeBorderCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderDependenciesAndCnfColorRule()
    {
        var type = typeof(CopyMakeBorderOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        Assert.NotNull(providerAttr);
        Assert.Equal(typeof(CopyMakeBorderImageContractProvider), providerAttr!.ProviderType);

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(CopyMakeBorderCore), depTypes);
        Assert.Contains(typeof(CopyMakeBorderImageContractProvider), depTypes);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), depTypes);

        var colorRules = type.GetCustomAttributes<OperatorParameterRuleAttribute>()
            .Where(r => r.Parameter == "Color")
            .ToArray();
        Assert.Single(colorRules);
        var rule = colorRules[0];
        Assert.Equal(new[] { "BorderType!=Constant" }, rule.DisabledWhenAll);
        Assert.Equal(new[] { "BorderType!=Constant" }, rule.HiddenWhenAll);
        Assert.Equal(new[] { "BorderType!=Constant" }, rule.IgnoredWhenAll);
        Assert.Equal(CopyMakeBorderCore.ColorRuleReasonCode, rule.ReasonCode);
    }

    [Fact]
    public void ContractProvider_ShouldDeclare28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new CopyMakeBorderImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.CopyMakeBorder,
            new[] { CopyMakeBorderCore.ImageInputPort },
            OperatorLifecycle.Stable);

        Assert.Single(contracts);
        var contract = contracts[0];
        Assert.Equal(CopyMakeBorderCore.ImageInputPort, contract.InputPort);
        Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(28, contract.Variants.Count);
        Assert.DoesNotContain(contract.Variants, v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        Assert.Equal(15, allowed.Length);
        Assert.Equal(13, rejected.Length);

        foreach (var variant in allowed)
        {
            Assert.DoesNotContain("MinMax", variant.ConversionPolicy, StringComparison.OrdinalIgnoreCase);
            if (variant.Depth is CopyMakeBorderCore.DepthCv32F or CopyMakeBorderCore.DepthCv64F)
            {
                Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, variant.InputValuePolicy);
            }
            else
            {
                Assert.Equal(ImageContractInputValuePolicy.Any, variant.InputValuePolicy);
            }
        }

        Assert.All(
            rejected.Where(v => v.Channels == 2 && v.Depth is not (CopyMakeBorderCore.DepthCv8S or CopyMakeBorderCore.DepthCv32S)),
            v => Assert.Equal("IMAGE_CHANNELS_UNSUPPORTED", v.FailureCode));
        Assert.All(
            rejected.Where(v => v.Depth is CopyMakeBorderCore.DepthCv8S or CopyMakeBorderCore.DepthCv32S),
            v => Assert.Equal("IMAGE_DEPTH_UNSUPPORTED", v.FailureCode));
    }

    [Theory]
    [InlineData("Replicate")]
    [InlineData("Reflect")]
    [InlineData("Reflect101")]
    [InlineData("Wrap")]
    [InlineData("reflect101")]
    public void TryResolveParameters_WhenBorderTypeNotConstant_ShouldPhysicallyIgnoreDirtyColor(string borderType)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Top", 2 },
            { "Bottom", 3 },
            { "Left", 4 },
            { "Right", 5 },
            { "BorderType", borderType },
            { "Color", "not-a-color" }
        });

        var ok = CopyMakeBorderCore.TryResolveParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Equal(CopyMakeBorderCore.DefaultColorRgba, parameters.Color);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("")]
    [InlineData("#GGGGGG")]
    [InlineData("112233")]
    [InlineData("#123")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#123456789")]
    public void TryResolveParameters_WhenConstantWithInvalidColor_ShouldFailClosed(string invalidColor)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "BorderType", "Constant" },
            { "Color", invalidColor }
        });

        var ok = CopyMakeBorderCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData("#112233", 0x11, 0x22, 0x33, 0xFF)]
    [InlineData("#11223344", 0x11, 0x22, 0x33, 0x44)]
    [InlineData(" #aAbBcCdD ", 0xAA, 0xBB, 0xCC, 0xDD)]
    public void TryParseHexColor_WithValidFormats_ShouldParseRgba(string raw, byte r, byte g, byte b, byte a)
    {
        var ok = CopyMakeBorderCore.TryParseHexColor(raw, out var color, out var error);

        Assert.True(ok, error);
        Assert.Equal(new CopyMakeBorderColorRgba(r, g, b, a), color);
    }

    [Theory]
    [InlineData("Constant", CopyMakeBorderMode.Constant)]
    [InlineData("replicate", CopyMakeBorderMode.Replicate)]
    [InlineData("REFLECT", CopyMakeBorderMode.Reflect)]
    [InlineData("Reflect101", CopyMakeBorderMode.Reflect101)]
    [InlineData(" wrap ", CopyMakeBorderMode.Wrap)]
    public void TryParseBorderType_WithValidValues_ShouldParseCaseInsensitively(string raw, CopyMakeBorderMode expected)
    {
        var ok = CopyMakeBorderCore.TryParseBorderType(raw, out var mode);

        Assert.True(ok);
        Assert.Equal(expected, mode);
    }

    [Theory]
    [InlineData("Mirror101")]
    [InlineData("Isolated")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseBorderType_WithInvalidValues_ShouldReturnFalse(string? raw)
    {
        Assert.False(CopyMakeBorderCore.TryParseBorderType(raw, out _));
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateInvalidAndOutOfRangePadding()
    {
        var dupOp = new Operator("CopyMakeBorder", OperatorType.CopyMakeBorder, 0, 0);
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "Top", "Top", string.Empty, "int", 1));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "top", "top", string.Empty, "int", 2));
        Assert.False(CopyMakeBorderCore.TryResolveParameters(dupOp, out _, out _));

        object[] invalidPaddingValues =
        [
            -1,
            CopyMakeBorderCore.MaxPaddingPx + 1,
            true,
            1.5,
            "1,000",
            "NaN",
            "Infinity",
            JsonDocument.Parse("1.25").RootElement
        ];

        foreach (var value in invalidPaddingValues)
        {
            var op = CreateOperator(new Dictionary<string, object> { { "Left", value } });
            Assert.False(CopyMakeBorderCore.TryResolveParameters(op, out _, out _));
        }
    }

    [Fact]
    public void TryBuildOutputPlan_ShouldEnforceCanvasLimitsAndAllowSinglePixelReflect101()
    {
        var reflect101 = new CopyMakeBorderParameters(2, 2, 3, 3, CopyMakeBorderMode.Reflect101, CopyMakeBorderCore.DefaultColorRgba);
        Assert.True(CopyMakeBorderCore.TryBuildOutputPlan(reflect101, 1, 1, CopyMakeBorderCore.DepthCv8U, 1, out var tinyPlan, out _));
        Assert.Equal(7, tinyPlan.OutputWidth);
        Assert.Equal(5, tinyPlan.OutputHeight);

        var hugeDim = new CopyMakeBorderParameters(0, 0, 10_000, 10_000, CopyMakeBorderMode.Constant, CopyMakeBorderCore.DefaultColorRgba);
        Assert.False(CopyMakeBorderCore.TryBuildOutputPlan(hugeDim, 20_000, 10, CopyMakeBorderCore.DepthCv8U, 3, out _, out _));

        var hugePixels = new CopyMakeBorderParameters(0, 0, 0, 0, CopyMakeBorderMode.Constant, CopyMakeBorderCore.DefaultColorRgba);
        Assert.False(CopyMakeBorderCore.TryBuildOutputPlan(hugePixels, 12_000, 10_000, CopyMakeBorderCore.DepthCv8U, 1, out _, out _));

        Assert.False(CopyMakeBorderCore.TryBuildOutputPlan(reflect101, 10, 10, CopyMakeBorderCore.DepthCv8S, 1, out _, out _));
        Assert.False(CopyMakeBorderCore.TryBuildOutputPlan(reflect101, 10, 10, CopyMakeBorderCore.DepthCv32S, 3, out _, out _));
        Assert.False(CopyMakeBorderCore.TryBuildOutputPlan(reflect101, 10, 10, CopyMakeBorderCore.DepthCv8U, 2, out _, out _));
    }

    [Fact]
    public void MapColorToScalar_ShouldScaleAcrossDepthsAndChannels()
    {
        var color = new CopyMakeBorderColorRgba(255, 0, 128, 64);

        var s8c3 = CopyMakeBorderCore.MapColorToScalar(color, CopyMakeBorderCore.DepthCv8U, 3);
        Assert.Equal(new CopyMakeBorderScalarValues(128, 0, 255, 0), s8c3);

        var s8c4 = CopyMakeBorderCore.MapColorToScalar(color, CopyMakeBorderCore.DepthCv8U, 4);
        Assert.Equal(new CopyMakeBorderScalarValues(128, 0, 255, 64), s8c4);

        var s8c1Red = CopyMakeBorderCore.MapColorToScalar(new CopyMakeBorderColorRgba(255, 0, 0, 255), CopyMakeBorderCore.DepthCv8U, 1);
        Assert.Equal(76, s8c1Red.V0);

        var white = new CopyMakeBorderColorRgba(255, 255, 255, 255);
        var s16u = CopyMakeBorderCore.MapColorToScalar(white, CopyMakeBorderCore.DepthCv16U, 3);
        Assert.Equal(new CopyMakeBorderScalarValues(65535, 65535, 65535, 0), s16u);

        var s16s = CopyMakeBorderCore.MapColorToScalar(white, CopyMakeBorderCore.DepthCv16S, 3);
        Assert.Equal(new CopyMakeBorderScalarValues(32767, 32767, 32767, 0), s16s);

        var s32f = CopyMakeBorderCore.MapColorToScalar(new CopyMakeBorderColorRgba(255, 0, 0, 255), CopyMakeBorderCore.DepthCv32F, 4);
        Assert.Equal(0.0, s32f.V0, 6);
        Assert.Equal(0.0, s32f.V1, 6);
        Assert.Equal(1.0, s32f.V2, 6);
        Assert.Equal(1.0, s32f.V3, 6);

        var s64f = CopyMakeBorderCore.MapColorToScalar(new CopyMakeBorderColorRgba(0, 255, 0, 128), CopyMakeBorderCore.DepthCv64F, 4);
        Assert.Equal(0.0, s64f.V0, 6);
        Assert.Equal(1.0, s64f.V1, 6);
        Assert.Equal(0.0, s64f.V2, 6);
        Assert.Equal(128.0 / 255.0, s64f.V3, 6);
    }

    [Fact]
    public void TryNormalizeInputImagePort_ShouldNormalizeSingleAliasAndRejectDuplicates()
    {
        var inputs = new Dictionary<string, object> { { "image", "payload" } };
        Assert.True(CopyMakeBorderCore.TryNormalizeInputImagePort(inputs, out var error));
        Assert.Empty(error);
        Assert.True(inputs.ContainsKey("Image"));
        Assert.False(inputs.ContainsKey("image"));

        var dupInputs = new Dictionary<string, object> { { "Image", "a" }, { "image", "b" } };
        Assert.False(CopyMakeBorderCore.TryNormalizeInputImagePort(dupInputs, out var dupError));
        Assert.NotEmpty(dupError);
    }

    [Fact]
    public void TryResolveParameters_WithPipeLabeledBorderType_ShouldParseValidAndRejectMalformed()
    {
        var okOp = CreateOperator(new Dictionary<string, object> { { "BorderType", "Reflect101|镜像反射101" } });
        Assert.True(CopyMakeBorderCore.TryResolveParameters(okOp, out var parsed, out var error), error);
        Assert.Equal(CopyMakeBorderMode.Reflect101, parsed.BorderType);

        var badOp = CreateOperator(new Dictionary<string, object> { { "BorderType", "Constant|" } });
        Assert.False(CopyMakeBorderCore.TryResolveParameters(badOp, out _, out _));
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("CopyMakeBorder", OperatorType.CopyMakeBorder, 0, 0);
        foreach (var (k, v) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
        }

        return op;
    }
}
