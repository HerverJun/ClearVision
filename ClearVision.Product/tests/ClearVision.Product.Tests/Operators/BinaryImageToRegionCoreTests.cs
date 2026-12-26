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
[Trait("Category", "Batch8_Wave6")]
public class BinaryImageToRegionCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderDependenciesCnfRuleAndLegacyMetadata()
    {
        var type = typeof(BinaryImageToRegionOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        Assert.NotNull(providerAttr);
        Assert.Equal(typeof(BinaryImageToRegionImageContractProvider), providerAttr!.ProviderType);

        var depAttrs = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        var depTypes = depAttrs.Select(a => a.DependencyType).ToArray();
        Assert.Contains(typeof(BinaryImageToRegionCore), depTypes);
        Assert.Contains(typeof(BinaryImageToRegionImageContractProvider), depTypes);
        Assert.Contains(typeof(ImageContractVariantFactory), depTypes);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), depTypes);
        Assert.Contains(typeof(OperatorImageDepthHelper), depTypes);

        var depPaths = depAttrs.Select(a => a.SourcePath).Where(p => p is not null).ToArray();
        Assert.Contains("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs", depPaths);

        var thresholdRules = type.GetCustomAttributes<OperatorParameterRuleAttribute>()
            .Where(r => r.Parameter == "Threshold")
            .ToArray();
        Assert.Single(thresholdRules);
        var rule = thresholdRules[0];
        Assert.Equal(new[] { "ForegroundMode!=Threshold" }, rule.DisabledWhenAll);
        Assert.Equal(new[] { "ForegroundMode!=Threshold" }, rule.HiddenWhenAll);
        Assert.Equal(new[] { "ForegroundMode!=Threshold" }, rule.IgnoredWhenAll);
        Assert.Equal(BinaryImageToRegionCore.ThresholdRuleReasonCode, rule.ReasonCode);

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        Assert.NotNull(meta);
        Assert.Equal("二值图转区域", meta!.DisplayName);
        Assert.Contains("像素区域 Region", meta.Description, StringComparison.Ordinal);
        Assert.NotNull(meta.Keywords);
        Assert.Contains("二值图转区域", meta.Keywords!);
        Assert.Contains("图像转区域", meta.Keywords!);
        Assert.Contains("掩膜", meta.Keywords!);
        Assert.Contains("Region", meta.Keywords!);
        Assert.Contains("mask", meta.Keywords!);

        var inputs = type.GetCustomAttributes<InputPortAttribute>().ToArray();
        Assert.Contains(inputs, p => p.Name == "Image" && p.DataType == PortDataType.Image && p.IsRequired);

        var outputs = type.GetCustomAttributes<OutputPortAttribute>().ToArray();
        Assert.Contains(outputs, p => p.Name == "Region" && p.DataType == PortDataType.Region);
        Assert.Contains(outputs, p => p.Name == "Image" && p.DataType == PortDataType.Image);
        Assert.Contains(outputs, p => p.Name == "Area" && p.DataType == PortDataType.Integer);
    }

    [Fact]
    public void ContractProvider_ShouldDeclare28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new BinaryImageToRegionImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.BinaryImageToRegion,
            new[] { BinaryImageToRegionCore.ImageInputPort },
            OperatorLifecycle.Stable);

        Assert.Single(contracts);
        var contract = contracts[0];
        Assert.Equal(BinaryImageToRegionCore.ImageInputPort, contract.InputPort);
        Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(28, contract.Variants.Count);
        Assert.DoesNotContain(contract.Variants, v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        Assert.Equal(12, allowed.Length);
        Assert.Equal(16, rejected.Length);

        foreach (var variant in allowed)
        {
            Assert.DoesNotContain("MinMax", variant.ConversionPolicy, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("MinMax", variant.Condition, StringComparison.OrdinalIgnoreCase);
            if (variant.Depth is BinaryImageToRegionCore.DepthCv32F or BinaryImageToRegionCore.DepthCv64F)
            {
                Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, variant.InputValuePolicy);
                Assert.Equal("IMAGE_NONFINITE_INPUT", variant.FailureCode);
            }
            else
            {
                Assert.Equal(ImageContractInputValuePolicy.Any, variant.InputValuePolicy);
            }
        }

        Assert.Equal(7, rejected.Count(v => v.Channels == 2 && v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED"));
        Assert.Equal(9, rejected.Count(v =>
            v.Depth is BinaryImageToRegionCore.DepthCv8S or BinaryImageToRegionCore.DepthCv16S or BinaryImageToRegionCore.DepthCv32S &&
            v.Channels is 1 or 3 or 4 &&
            v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED"));
    }

    [Fact]
    public void TryResolveParameters_WithDefaults_ShouldReturnNonZeroDefaultThresholdAndNoInvert()
    {
        var op = new Operator("BinaryImageToRegion", OperatorType.BinaryImageToRegion, 0, 0);

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Equal(BinaryImageToRegionForegroundMode.NonZero, parameters.ForegroundMode);
        Assert.Equal(BinaryImageToRegionCore.DefaultThreshold, parameters.Threshold);
        Assert.False(parameters.Invert);
    }

    [Fact]
    public void TryResolveParameters_WithDuplicateParameterNames_ShouldFailClosed()
    {
        var op = new Operator("BinaryImageToRegion", OperatorType.BinaryImageToRegion, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("ForegroundMode", "NonZero", "enum"));
        op.Parameters.Add(TestHelpers.CreateParameter("foregroundmode", "Threshold", "enum"));

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("Duplicate parameter", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("InvalidMode")]
    [InlineData("Binary")]
    public void TryResolveParameters_WithInvalidForegroundModeString_ShouldFailClosed(string mode)
    {
        var op = CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = mode });

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("ForegroundMode", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryResolveParameters_WithNonStringForegroundMode_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["ForegroundMode"] = 123 });

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("ForegroundMode", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-99)]
    [InlineData(999)]
    [InlineData("bad")]
    [InlineData(1.5)]
    public void TryResolveParameters_InNonZeroMode_ShouldPhysicallyIgnoreInvalidThreshold(object dirtyThreshold)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ForegroundMode"] = "NonZero",
            ["Threshold"] = dirtyThreshold
        });

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Equal(BinaryImageToRegionForegroundMode.NonZero, parameters.ForegroundMode);
        Assert.Equal(BinaryImageToRegionCore.DefaultThreshold, parameters.Threshold);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    [InlineData("bad")]
    [InlineData("1,000")]
    [InlineData(12.5)]
    [InlineData(true)]
    public void TryResolveParameters_InThresholdMode_WithInvalidThreshold_ShouldFailClosed(object invalidThreshold)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ForegroundMode"] = "Threshold",
            ["Threshold"] = invalidThreshold
        });

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("Threshold", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(1.0)]
    [InlineData("yes")]
    public void TryResolveParameters_WithInvalidInvert_ShouldFailClosed(object invalidInvert)
    {
        var op = CreateOperator(new Dictionary<string, object> { ["Invert"] = invalidInvert });

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("Invert", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryResolveParameters_WithJsonElements_ShouldParseStrictly()
    {
        using var modeDoc = JsonDocument.Parse("\"threshold\"");
        using var thresholdDoc = JsonDocument.Parse("128");
        using var invertDoc = JsonDocument.Parse("true");

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ForegroundMode"] = modeDoc.RootElement.Clone(),
            ["Threshold"] = thresholdDoc.RootElement.Clone(),
            ["Invert"] = invertDoc.RootElement.Clone()
        });

        var ok = BinaryImageToRegionCore.TryResolveParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Equal(BinaryImageToRegionForegroundMode.Threshold, parameters.ForegroundMode);
        Assert.Equal(128, parameters.Threshold);
        Assert.True(parameters.Invert);
    }

    [Fact]
    public void TryNormalizeInputImagePort_ShouldNormalizeCaseAndRejectAmbiguity()
    {
        var inputs = new Dictionary<string, object> { ["image"] = new object() };
        var ok = BinaryImageToRegionCore.TryNormalizeInputImagePort(inputs, out var error);
        Assert.True(ok, error);
        Assert.True(inputs.ContainsKey("Image"));
        Assert.False(inputs.ContainsKey("image"));

        var ambiguous = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };
        var okAmbiguous = BinaryImageToRegionCore.TryNormalizeInputImagePort(ambiguous, out var ambiguousError);
        Assert.False(okAmbiguous);
        Assert.Contains("Ambiguous", ambiguousError, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-5, 10)]
    [InlineData(32769, 1)]
    [InlineData(1, 32769)]
    [InlineData(10001, 10001)]
    public void TryValidateImageDimensions_OutOfBudget_ShouldFailClosed(int width, int height)
    {
        var ok = BinaryImageToRegionCore.TryValidateImageDimensions(width, height, out var pixelCount, out var error);

        Assert.False(ok);
        Assert.Equal(0, pixelCount);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void BuildRegionFromBinaryMask8U_ShouldHandleEmptyFullMultiSegmentAndCheckerboard()
    {
        var empty = new byte[12];
        var emptyRegion = BinaryImageToRegionCore.BuildRegionFromBinaryMask8U(empty, 4, 3);
        Assert.True(emptyRegion.IsEmpty);
        Assert.Equal(0, emptyRegion.Area);

        var full = Enumerable.Repeat((byte)255, 12).ToArray();
        var fullRegion = BinaryImageToRegionCore.BuildRegionFromBinaryMask8U(full, 4, 3);
        Assert.Equal(12, fullRegion.Area);
        Assert.Equal(3, fullRegion.RunLengths.Count);
        Assert.Equal(new RunLength(0, 0, 3), fullRegion.RunLengths[0]);
        Assert.Equal(new RunLength(2, 0, 3), fullRegion.RunLengths[2]);

        byte[] multiSegment =
        [
            1, 2, 0, 255, 128,
            0, 0, 0, 0,   0,
            255, 0, 1, 0, 255
        ];
        var multiRegion = BinaryImageToRegionCore.BuildRegionFromBinaryMask8U(multiSegment, 5, 3);
        Assert.Equal(7, multiRegion.Area);
        Assert.Equal(5, multiRegion.RunLengths.Count);
        Assert.Equal(new RunLength(0, 0, 1), multiRegion.RunLengths[0]);
        Assert.Equal(new RunLength(0, 3, 4), multiRegion.RunLengths[1]);
        Assert.Equal(new RunLength(2, 0, 0), multiRegion.RunLengths[2]);
        Assert.Equal(new RunLength(2, 2, 2), multiRegion.RunLengths[3]);
        Assert.Equal(new RunLength(2, 4, 4), multiRegion.RunLengths[4]);

        var checker = new byte[4 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                checker[y * 4 + x] = (byte)(((x + y) % 2 == 0) ? 255 : 0);
            }
        }

        var checkerRegion = BinaryImageToRegionCore.BuildRegionFromBinaryMask8U(checker, 4, 4);
        Assert.Equal(8, checkerRegion.Area);
        Assert.Equal(8, checkerRegion.RunLengths.Count);
        Assert.True(checkerRegion.ContainsPoint(0, 0));
        Assert.False(checkerRegion.ContainsPoint(1, 0));
    }

    [Fact]
    public void BuildRegionFromGrayBuffer_ShouldSupportNonZeroThresholdZeroAndInvert()
    {
        double[] gray =
        [
            0.0, 50.0, 128.0, 255.0,
            10.0, 0.0, 200.0, 127.0
        ];

        var nonZero = BinaryImageToRegionCore.BuildRegionFromGrayBuffer(
            gray, 4, 2, new BinaryImageToRegionParameters(BinaryImageToRegionForegroundMode.NonZero, 1, false), 0.0);
        Assert.Equal(6, nonZero.Area);
        Assert.Equal(3, nonZero.RunLengths.Count);

        var threshold128 = BinaryImageToRegionCore.BuildRegionFromGrayBuffer(
            gray, 4, 2, new BinaryImageToRegionParameters(BinaryImageToRegionForegroundMode.Threshold, 128, false), 128.0);
        Assert.Equal(3, threshold128.Area);
        Assert.Equal(new[] { new RunLength(0, 2, 3), new RunLength(1, 2, 2) }, threshold128.RunLengths);

        var thresholdZero = BinaryImageToRegionCore.BuildRegionFromGrayBuffer(
            gray, 4, 2, new BinaryImageToRegionParameters(BinaryImageToRegionForegroundMode.Threshold, 0, false), 0.0);
        Assert.Equal(8, thresholdZero.Area);
        Assert.Equal(2, thresholdZero.RunLengths.Count);

        var invertedThreshold128 = BinaryImageToRegionCore.BuildRegionFromGrayBuffer(
            gray, 4, 2, new BinaryImageToRegionParameters(BinaryImageToRegionForegroundMode.Threshold, 128, true), 128.0);
        Assert.Equal(5, invertedThreshold128.Area);
        Assert.Equal(
            new[] { new RunLength(0, 0, 1), new RunLength(1, 0, 1), new RunLength(1, 3, 3) },
            invertedThreshold128.RunLengths);
    }

    [Fact]
    public void ResolveNativeThreshold_ShouldPreserveNominalDomainOnUniformDarkFramesAndAvoidOverflow()
    {
        // Uniform all-black 16U frame (0..0) with Threshold=128 must map to ~32896, NOT 0!
        var t16 = BinaryImageToRegionCore.ResolveNativeThreshold("CV_16U", 128, observedMin: 0.0, observedMax: 0.0);
        Assert.Equal((128.0 / 255.0) * ushort.MaxValue, t16, 6);

        // Uniform all-zero 32F frame (0..0) with Threshold=128 must map to 128/255 in unit domain, NOT 0!
        var t32 = BinaryImageToRegionCore.ResolveNativeThreshold("CV_32F", 128, observedMin: 0.0, observedMax: 0.0);
        Assert.Equal(128.0 / 255.0, t32, 9);

        // Extreme symmetric 64F range [-1e308, +1e308] must not overflow observedMax - observedMin to Infinity
        var t64 = BinaryImageToRegionCore.ResolveNativeThreshold("CV_64F", 128, observedMin: -1e308, observedMax: 1e308);
        Assert.True(double.IsFinite(t64));

        // Flat constant negative floating-point image must resolve to a positive threshold so it is NOT classified as 100% foreground
        var tNegFlat = BinaryImageToRegionCore.ResolveNativeThreshold("CV_32F", 128, observedMin: -5.0, observedMax: -5.0);
        Assert.True(tNegFlat > 0.0);
    }

    private static Operator CreateOperator(Dictionary<string, object> values)
    {
        var op = new Operator("BinaryImageToRegion", OperatorType.BinaryImageToRegion, 0, 0);
        foreach (var (key, value) in values)
        {
            op.Parameters.Add(TestHelpers.CreateParameter(key, value, "object"));
        }

        return op;
    }
}
