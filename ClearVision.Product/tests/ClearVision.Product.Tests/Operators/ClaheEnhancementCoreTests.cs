using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ClaheEnhancementCoreTests
{
    [Fact]
    public void TryParseParameters_WithEmptyOperator_ShouldMatchDeclaredDefaults()
    {
        var op = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);

        var ok = ClaheEnhancementCore.TryParseParameters(op, out var parsed, out var error);

        Assert.True(ok, error);
        Assert.Equal(2.0, parsed.ClipLimit);
        Assert.Equal(8, parsed.TileWidth);
        Assert.Equal(8, parsed.TileHeight);
        Assert.Equal("Lab", parsed.ColorSpace);
        Assert.Equal("Auto", parsed.Channel);
    }

    [Theory]
    [InlineData("ClipLimit", 0.0)]
    [InlineData("ClipLimit", 0.005)]
    [InlineData("ClipLimit", -0.5)]
    [InlineData("ClipLimit", 40.01)]
    [InlineData("ClipLimit", "NaN")]
    [InlineData("ClipLimit", "Infinity")]
    [InlineData("ClipLimit", "-Infinity")]
    [InlineData("ClipLimit", "∞")]
    [InlineData("ClipLimit", "not-a-number")]
    [InlineData("TileWidth", 1)]
    [InlineData("TileWidth", 65)]
    [InlineData("TileWidth", 8.5)]
    [InlineData("TileWidth", "8.5")]
    [InlineData("TileWidth", "NaN")]
    [InlineData("TileHeight", 0)]
    [InlineData("TileHeight", 100)]
    [InlineData("TileHeight", "abc")]
    [InlineData("Channel", "Hue")]
    [InlineData("Channel", "")]
    [InlineData("Channel", 123)]
    [InlineData("ColorSpace", "YCrCb")]
    [InlineData("ColorSpace", "XYZ")]
    [InlineData("ColorSpace", "")]
    [InlineData("ColorSpace", true)]
    public void ValidateParameters_WithInvalidOrNonFiniteValues_ShouldReturnInvalid(string paramName, object invalidValue)
    {
        var sut = new ClaheEnhancementOperator(Substitute.For<ILogger<ClaheEnhancementOperator>>());
        var op = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", invalidValue));

        var result = sut.ValidateParameters(op);

        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void TryParseParameters_ShouldParseInvariantDecimalsUnderCommaCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var op = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "ClipLimit", "ClipLimit", string.Empty, "double", JsonSerializer.SerializeToElement("12.5")));
            op.AddParameter(new Parameter(Guid.NewGuid(), "TileWidth", "TileWidth", string.Empty, "int", JsonSerializer.SerializeToElement(16)));
            op.AddParameter(new Parameter(Guid.NewGuid(), "TileHeight", "TileHeight", string.Empty, "int", "32"));

            var ok = ClaheEnhancementCore.TryParseParameters(op, out var parsed, out var error);

            Assert.True(ok, error);
            Assert.Equal(12.5, parsed.ClipLimit, 6);
            Assert.Equal(16, parsed.TileWidth);
            Assert.Equal(32, parsed.TileHeight);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("L", "InvalidSpace")]
    [InlineData("V", "YCrCb")]
    [InlineData("Y", "")]
    [InlineData("All", "NotASpace")]
    public void ValidateParameters_WhenChannelIsNotAuto_ShouldIgnoreColorSpaceValidation(string channel, string ignoredColorSpace)
    {
        var sut = new ClaheEnhancementOperator(Substitute.For<ILogger<ClaheEnhancementOperator>>());
        var op = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Channel", "Channel", string.Empty, "enum", channel));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ColorSpace", "ColorSpace", string.Empty, "enum", ignoredColorSpace));

        var validation = sut.ValidateParameters(op);
        var parsedOk = ClaheEnhancementCore.TryParseParameters(op, out var parsed, out var error);

        Assert.True(validation.IsValid);
        Assert.True(parsedOk, error);
        Assert.Equal(channel, parsed.Channel, ignoreCase: true);
    }

    [Theory]
    [InlineData("CV_8U", 1, "Auto", "Lab", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_8U", 1, "L", "Lab", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_8U", 1, "V", "HSV", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_8U", 1, "Y", "Lab", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_16U", 1, "L", "Lab", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_16U", 1, "V", "HSV", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_8U", 3, "Auto", "Lab", "Lab", "Lab", "L", false, 3)]
    [InlineData("CV_8U", 3, "Auto", "HSV", "Hsv", "HSV", "V", false, 3)]
    [InlineData("CV_8U", 3, "Auto", "Gray", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_8U", 3, "Auto", "All", "All", "BGR", "All", false, 3)]
    [InlineData("CV_8U", 3, "Y", "IgnoredInvalid", "YCrCb", "YCrCb", "Y", false, 3)]
    [InlineData("CV_8U", 4, "Auto", "Lab", "Lab", "Lab", "L", true, 4)]
    [InlineData("CV_8U", 4, "V", "Lab", "Hsv", "HSV", "V", true, 4)]
    [InlineData("CV_8U", 4, "Y", "Lab", "YCrCb", "YCrCb", "Y", true, 4)]
    [InlineData("CV_8U", 4, "All", "Lab", "All", "BGR", "All", true, 4)]
    [InlineData("CV_8U", 4, "Auto", "Gray", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_16U", 3, "Y", "Lab", "YCrCb", "YCrCb", "Y", false, 3)]
    [InlineData("CV_16U", 3, "All", "Lab", "All", "BGR", "All", false, 3)]
    [InlineData("CV_16U", 3, "Auto", "Gray", "Gray", "Gray", "Gray", false, 1)]
    [InlineData("CV_16U", 4, "Y", "Lab", "YCrCb", "YCrCb", "Y", true, 4)]
    [InlineData("CV_16U", 4, "Auto", "All", "All", "BGR", "All", true, 4)]
    [InlineData("CV_16U", 4, "Auto", "Gray", "Gray", "Gray", "Gray", false, 1)]
    public void TryBuildExecutionPlan_WithValidCombination_ShouldResolveExpectedRoute(
        string depth,
        int inputChannels,
        string channel,
        string colorSpace,
        string expectedModeName,
        string expectedColorSpace,
        string expectedChannel,
        bool expectedPreserveAlpha,
        int expectedOutputChannels)
    {
        var parameters = new ClaheParameters(2.0, 8, 8, colorSpace, channel);
        var expectedMode = Enum.Parse<ClaheExecutionMode>(expectedModeName);

        var ok = ClaheEnhancementCore.TryBuildExecutionPlan(parameters, depth, inputChannels, out var plan, out var error);

        Assert.True(ok, error);
        Assert.Equal(expectedMode, plan.Mode);
        Assert.Equal(expectedColorSpace, plan.ResolvedColorSpace);
        Assert.Equal(expectedChannel, plan.ResolvedChannel);
        Assert.Equal(expectedPreserveAlpha, plan.PreserveAlpha);
        Assert.Equal(expectedOutputChannels, plan.OutputChannels);
    }

    [Theory]
    [InlineData("CV_16U", 3, "Auto", "Lab", "BGR2Lab")]
    [InlineData("CV_16U", 3, "L", "Gray", "BGR2Lab")]
    [InlineData("CV_16U", 3, "Auto", "HSV", "BGR2HSV")]
    [InlineData("CV_16U", 4, "V", "Gray", "BGR2HSV")]
    [InlineData("CV_32F", 1, "Auto", "Gray", "CV_8U and CV_16U")]
    [InlineData("CV_64F", 3, "Y", "Lab", "CV_8U and CV_16U")]
    [InlineData("CV_8S", 1, "Auto", "Lab", "CV_8U and CV_16U")]
    [InlineData("CV_16S", 1, "Auto", "Lab", "CV_8U and CV_16U")]
    [InlineData("CV_32S", 1, "Auto", "Lab", "CV_8U and CV_16U")]
    [InlineData("CV_8U", 2, "Auto", "Gray", "1, 3, or 4 channels")]
    [InlineData("CV_8U", 5, "All", "All", "1, 3, or 4 channels")]
    public void TryBuildExecutionPlan_WithUnsupportedDepthChannelOr16BitLabHsv_ShouldFailWithClearDiagnostic(
        string depth,
        int inputChannels,
        string channel,
        string colorSpace,
        string expectedMessageFragment)
    {
        var parameters = new ClaheParameters(2.0, 8, 8, colorSpace, channel);

        var ok = ClaheEnhancementCore.TryBuildExecutionPlan(parameters, depth, inputChannels, out _, out var error);

        Assert.False(ok);
        Assert.Contains(expectedMessageFragment, error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionDependenciesParameterRulesAndImageContracts()
    {
        var metaAttr = typeof(ClaheEnhancementOperator)
            .GetCustomAttributes(typeof(OperatorMetaAttribute), inherit: false)
            .Cast<OperatorMetaAttribute>()
            .Single();
        Assert.Equal("1.1.0", metaAttr.Version);

        var deps = typeof(ClaheEnhancementOperator)
            .GetCustomAttributes(typeof(OperatorGenerationDependencyAttribute), inherit: false)
            .Cast<OperatorGenerationDependencyAttribute>()
            .Select(attr => attr.DependencyType)
            .ToArray();
        Assert.Contains(typeof(ClaheEnhancementCore), deps);
        Assert.Contains(typeof(ImageContractVariantFactory), deps);

        var providerAttr = typeof(ClaheEnhancementOperator)
            .GetCustomAttributes(typeof(OperatorImageContractProviderAttribute), inherit: false)
            .Cast<OperatorImageContractProviderAttribute>()
            .Single();
        Assert.Equal(typeof(ClaheEnhancementImageContractProvider), providerAttr.ProviderType);

        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.ClaheEnhancement);
        Assert.Equal(5, metadata.Parameters.Count);

        var defaultStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?>())
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        Assert.False(defaultStates["ColorSpace"].EffectiveDisabled);
        Assert.True(defaultStates["ColorSpace"].EffectiveVisible);
        Assert.False(defaultStates["ColorSpace"].EffectiveIgnored);
        Assert.Equal(ClaheEnhancementCore.ColorSpaceRuleReasonCode, defaultStates["ColorSpace"].Constraint.ReasonCode);

        foreach (var nonAutoChannel in new[] { "L", "V", "Y", "All" })
        {
            var states = OperatorParameterConstraintEvaluator
                .ResolveStates(metadata, new Dictionary<string, object?> { ["Channel"] = nonAutoChannel })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
            Assert.True(states["ColorSpace"].EffectiveDisabled);
            Assert.False(states["ColorSpace"].EffectiveVisible);
            Assert.True(states["ColorSpace"].EffectiveIgnored);
        }

        var contract = Assert.Single(metadata.ImageInputContracts);
        Assert.Equal("Image", contract.InputPort);
        Assert.Equal(new[] { "CV_8U", "CV_16U" }, contract.SupportedDepths);
        Assert.Equal(new[] { 1, 3, 4 }, contract.SupportedChannels);
    }
}
