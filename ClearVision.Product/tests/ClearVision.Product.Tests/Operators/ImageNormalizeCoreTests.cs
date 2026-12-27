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
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class ImageNormalizeCoreTests
{
    [Fact]
    public void TryParseParameters_WithEmptyOperator_ShouldReturnDeclaredDefaults()
    {
        var op = new Operator("norm", OperatorType.ImageNormalize, 0, 0);

        var ok = ImageNormalizeCore.TryParseParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Method.Should().Be(ImageNormalizeMethod.MinMax);
        parsed.NormalizedMethod.Should().Be("MinMax");
        parsed.Alpha.Should().Be(0.0);
        parsed.Beta.Should().Be(255.0);
        parsed.ColorMode.Should().Be(ImageNormalizeColorMode.LumaOnly);
        parsed.NormalizedColorMode.Should().Be("LumaOnly");
    }

    [Theory]
    [InlineData("minmax", ImageNormalizeMethod.MinMax, "MinMax", "lumaonly", ImageNormalizeColorMode.LumaOnly, "LumaOnly")]
    [InlineData("  MINMAX ", ImageNormalizeMethod.MinMax, "MinMax", " PERCHANNEL ", ImageNormalizeColorMode.PerChannel, "PerChannel")]
    [InlineData("MinMax|极值范围映射", ImageNormalizeMethod.MinMax, "MinMax", "LumaOnly|仅亮度通道", ImageNormalizeColorMode.LumaOnly, "LumaOnly")]
    [InlineData("zscore", ImageNormalizeMethod.ZScore, "ZScore", "PerChannel|逐通道独立处理", ImageNormalizeColorMode.PerChannel, "PerChannel")]
    [InlineData("ZScore|标准分归一化", ImageNormalizeMethod.ZScore, "ZScore", "perchannel", ImageNormalizeColorMode.PerChannel, "PerChannel")]
    [InlineData("HISTOGRAM", ImageNormalizeMethod.Histogram, "Histogram", "LumaOnly", ImageNormalizeColorMode.LumaOnly, "LumaOnly")]
    [InlineData("Histogram|直方图均衡", ImageNormalizeMethod.Histogram, "Histogram", "PerChannel", ImageNormalizeColorMode.PerChannel, "PerChannel")]
    public void TryParseParameters_ShouldNormalizeCaseAndOptionLabels(
        string rawMethod,
        object expectedMethodObj,
        string expectedMethodName,
        string rawColorMode,
        object expectedColorModeObj,
        string expectedColorModeName)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = rawMethod,
            ["ColorMode"] = rawColorMode
        });

        var ok = ImageNormalizeCore.TryParseParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Method.Should().Be((ImageNormalizeMethod)expectedMethodObj);
        parsed.NormalizedMethod.Should().Be(expectedMethodName);
        parsed.ColorMode.Should().Be((ImageNormalizeColorMode)expectedColorModeObj);
        parsed.NormalizedColorMode.Should().Be(expectedColorModeName);
    }

    [Theory]
    [InlineData("Method", "CLAHE")]
    [InlineData("Method", "")]
    [InlineData("Method", "   ")]
    [InlineData("Method", "MinMax|")]
    [InlineData("Method", "|MinMax")]
    [InlineData("Method", "MinMax|极值|多余")]
    [InlineData("Method", 0)]
    [InlineData("Method", 1)]
    [InlineData("Method", true)]
    [InlineData("ColorMode", "Gray")]
    [InlineData("ColorMode", "HSV")]
    [InlineData("ColorMode", "")]
    [InlineData("ColorMode", "LumaOnly|")]
    [InlineData("ColorMode", 0)]
    [InlineData("ColorMode", false)]
    [InlineData("Alpha", -10000.01)]
    [InlineData("Alpha", 10000.01)]
    [InlineData("Alpha", "NaN")]
    [InlineData("Alpha", "Infinity")]
    [InlineData("Alpha", "-Infinity")]
    [InlineData("Alpha", "∞")]
    [InlineData("Alpha", "-∞")]
    [InlineData("Alpha", "1,5")]
    [InlineData("Alpha", "1,000")]
    [InlineData("Alpha", "invalid")]
    [InlineData("Alpha", true)]
    [InlineData("Beta", -10000.01)]
    [InlineData("Beta", 10000.01)]
    [InlineData("Beta", "NaN")]
    [InlineData("Beta", "Infinity")]
    [InlineData("Beta", "-Infinity")]
    [InlineData("Beta", "∞")]
    [InlineData("Beta", "1,000")]
    [InlineData("Beta", "bad")]
    [InlineData("Beta", false)]
    public void ValidateParameters_InMinMaxMode_ShouldRejectInvalidEnumOrMalformedRangeValues(
        string paramName,
        object invalidValue)
    {
        var sut = new ImageNormalizeOperator(Substitute.For<ILogger<ImageNormalizeOperator>>());
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "MinMax",
            [paramName] = invalidValue
        });

        var result = sut.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void TryParseStrictFiniteDouble_ShouldRejectRawNonFiniteFloatsDoublesBooleansAndThousandsStrings()
    {
        object?[] invalidPayloads =
        [
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity,
            float.NaN,
            float.PositiveInfinity,
            float.NegativeInfinity,
            true,
            false,
            "NaN",
            "Infinity",
            "-Infinity",
            "1,000",
            "12,5",
            null
        ];

        foreach (var payload in invalidPayloads)
        {
            ImageNormalizeCore.TryParseStrictFiniteDouble(payload, out _).Should().BeFalse();
        }

        ImageNormalizeCore.TryParseStrictFiniteDouble(-125.5, out var parsedDouble).Should().BeTrue();
        parsedDouble.Should().Be(-125.5);

        ImageNormalizeCore.TryParseStrictFiniteDouble(" -250.25 ", out var parsedStr).Should().BeTrue();
        parsedStr.Should().Be(-250.25);
    }

    [Theory]
    [InlineData(50.0, 50.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(255.0, 0.0)]
    [InlineData(10.0, -10.0)]
    public void ValidateParameters_InMinMaxModeWithDegenerateOrInvertedRange_ShouldReject(double alpha, double beta)
    {
        var sut = new ImageNormalizeOperator(Substitute.For<ILogger<ImageNormalizeOperator>>());
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "MinMax",
            ["Alpha"] = alpha,
            ["Beta"] = beta
        });

        var result = sut.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(msg => msg.Contains("Alpha must be strictly less than Beta", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ZScore", "invalid", "bad")]
    [InlineData("ZScore", "NaN", "Infinity")]
    [InlineData("ZScore", true, false)]
    [InlineData("ZScore", -50000.0, 50000.0)]
    [InlineData("ZScore", 300.0, 100.0)]
    [InlineData("ZScore", 50.0, 50.0)]
    [InlineData("Histogram", "invalid", "1,000")]
    [InlineData("Histogram", "-Infinity", "NaN")]
    [InlineData("Histogram", true, 99999.0)]
    [InlineData("Histogram", 255.0, 0.0)]
    [InlineData("Histogram|直方图均衡", "garbage", -99999.0)]
    public void ValidateParameters_WhenMethodIsNotMinMax_ShouldPhysicallyIsolateHiddenAlphaAndBeta(
        string activeMethod,
        object dirtyAlpha,
        object dirtyBeta)
    {
        var sut = new ImageNormalizeOperator(Substitute.For<ILogger<ImageNormalizeOperator>>());
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = activeMethod,
            ["Alpha"] = dirtyAlpha,
            ["Beta"] = dirtyBeta,
            ["ColorMode"] = "PerChannel"
        });

        var validation = sut.ValidateParameters(op);
        var parsedOk = ImageNormalizeCore.TryParseParameters(op, out var parsed, out var error);

        validation.IsValid.Should().BeTrue();
        parsedOk.Should().BeTrue(error);
        parsed.Alpha.Should().Be(ImageNormalizeCore.DefaultAlpha);
        parsed.Beta.Should().Be(ImageNormalizeCore.DefaultBeta);
    }

    [Fact]
    public void TryParseParameters_UnderCommaDecimalCulture_ShouldParseInvariantNumbersAndRejectJsonBooleans()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var op = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = JsonSerializer.SerializeToElement("MinMax"),
                ["Alpha"] = JsonSerializer.SerializeToElement(" -12.5 "),
                ["Beta"] = JsonSerializer.SerializeToElement(125.75),
                ["ColorMode"] = JsonSerializer.SerializeToElement("PerChannel")
            });

            var ok = ImageNormalizeCore.TryParseParameters(op, out var parsed, out var error);

            ok.Should().BeTrue(error);
            parsed.Alpha.Should().BeApproximately(-12.5, 1e-12);
            parsed.Beta.Should().BeApproximately(125.75, 1e-12);

            var badJsonOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = "MinMax",
                ["Alpha"] = JsonSerializer.SerializeToElement(true),
                ["Beta"] = 255.0
            });
            ImageNormalizeCore.TryParseParameters(badJsonOp, out _, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void MetadataAndAttributes_ShouldKeepProviderAndDeclareSingleCnfRulePerParameterAndGenerationDependencies()
    {
        var opType = typeof(ImageNormalizeOperator);

        var contractAttr = opType.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ImageNormalizeImageContractProvider));

        var depTypes = opType.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(attr => attr.DependencyType)
            .ToHashSet();
        depTypes.Should().Contain(typeof(ImageNormalizeCore));
        depTypes.Should().Contain(typeof(ImageNormalizeImageContractProvider));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));

        var rules = opType.GetCustomAttributes<OperatorParameterRuleAttribute>().ToArray();
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var metadata = new OperatorMetadataScanner()
            .Scan()
            .Single(item => item.Type == OperatorType.ImageNormalize);

        foreach (var nonMinMax in new[] { "ZScore", "Histogram" })
        {
            var states = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["Method"] = nonMinMax })
                .ToDictionary(item => item.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

            states["Alpha"].EffectiveDisabled.Should().BeTrue();
            states["Alpha"].EffectiveIgnored.Should().BeTrue();
            states["Alpha"].EffectiveVisible.Should().BeFalse();
            states["Beta"].EffectiveDisabled.Should().BeTrue();
            states["Beta"].EffectiveIgnored.Should().BeTrue();
            states["Beta"].EffectiveVisible.Should().BeFalse();
        }

        var minMaxStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Method"] = "MinMax" })
            .ToDictionary(item => item.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        minMaxStates["Alpha"].EffectiveVisible.Should().BeTrue();
        minMaxStates["Alpha"].EffectiveIgnored.Should().BeFalse();
        minMaxStates["Beta"].EffectiveVisible.Should().BeTrue();
        minMaxStates["Beta"].EffectiveIgnored.Should().BeFalse();
    }

    [Theory]
    [InlineData("CV_8U", 0.0, 255.0, 0.0, 255.0)]
    [InlineData("CV_16U", 0.0, 255.0, 0.0, 65535.0)]
    [InlineData("CV_32F", 0.0, 255.0, 0.0, 1.0)]
    [InlineData("CV_64F", 0.0, 255.0, 0.0, 1.0)]
    [InlineData("CV_16U", 100.0, 5000.0, 100.0, 5000.0)]
    [InlineData("CV_32F", -1.0, 1.0, -1.0, 1.0)]
    [InlineData("CV_64F", -50.0, 50.0, -50.0, 50.0)]
    public void ResolveTargetRange_ShouldApplyDefaultBitDepthConventionsAndPreserveExplicitRanges(
        string depth,
        double alpha,
        double beta,
        double expectedAlpha,
        double expectedBeta)
    {
        var (resolvedAlpha, resolvedBeta) = ImageNormalizeCore.ResolveTargetRange(depth, alpha, beta);

        resolvedAlpha.Should().Be(expectedAlpha);
        resolvedBeta.Should().Be(expectedBeta);
    }

    [Fact]
    public void TryBuildExecutionPlan_ShouldEnforceModeAndDepthContractsConsistently()
    {
        var zScoreLumaParams = new ImageNormalizeParameters(
            ImageNormalizeMethod.ZScore, "ZScore", 0.0, 255.0, ImageNormalizeColorMode.LumaOnly, "LumaOnly");

        ImageNormalizeCore.TryBuildExecutionPlan(zScoreLumaParams, "CV_8U", 1, out var grayPlan, out var grayErr)
            .Should().BeTrue(grayErr);
        grayPlan.EffectiveColorMode.Should().Be("Gray");
        grayPlan.ContractMode.Should().Be("ZScore:Gray");
        grayPlan.OutputDepth.Should().Be("CV_32F");

        ImageNormalizeCore.TryBuildExecutionPlan(zScoreLumaParams, "CV_8U", 3, out _, out var zColorErr)
            .Should().BeFalse();
        zColorErr.Should().StartWith("IMAGE_MODE_UNSUPPORTED");
        zColorErr.Should().Contain("Mode=ZScore:LumaOnly");

        var minMaxLumaParams = new ImageNormalizeParameters(
            ImageNormalizeMethod.MinMax, "MinMax", 0.0, 255.0, ImageNormalizeColorMode.LumaOnly, "LumaOnly");
        ImageNormalizeCore.TryBuildExecutionPlan(minMaxLumaParams, "CV_64F", 3, out _, out var mm64Err)
            .Should().BeFalse();
        mm64Err.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");

        var histLumaParams = new ImageNormalizeParameters(
            ImageNormalizeMethod.Histogram, "Histogram", 0.0, 255.0, ImageNormalizeColorMode.LumaOnly, "LumaOnly");
        ImageNormalizeCore.TryBuildExecutionPlan(histLumaParams, "CV_64F", 4, out _, out var hist64Err)
            .Should().BeFalse();
        hist64Err.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");

        ImageNormalizeCore.TryBuildExecutionPlan(histLumaParams, "CV_16U", 4, out var bgraPlan, out var bgraErr)
            .Should().BeTrue(bgraErr);
        bgraPlan.PreserveAlpha.Should().BeTrue();
        bgraPlan.OutputDepth.Should().Be("CV_8U");
        bgraPlan.OutputChannels.Should().Be(4);

        ImageNormalizeCore.TryBuildExecutionPlan(minMaxLumaParams, "CV_8U", 2, out _, out var chErr)
            .Should().BeFalse();
        chErr.Should().StartWith("IMAGE_CHANNELS_UNSUPPORTED");

        ImageNormalizeCore.TryBuildExecutionPlan(minMaxLumaParams, "CV_16S", 1, out _, out var depthErr)
            .Should().BeFalse();
        depthErr.Should().StartWith("IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void NormalizeMinMax_AcrossAllDepthsAndExtremeRanges_ShouldMapLinearlyAndHandleFlatConstantImages()
    {
        var out8 = ImageNormalizeCore.NormalizeMinMax8U([20, 70, 120], 0.0, 255.0);
        out8.Should().Equal(0, 128, 255);

        var flat8 = ImageNormalizeCore.NormalizeMinMax8U([42, 42, 42, 42], 15.0, 240.0);
        flat8.Should().Equal(15, 15, 15, 15);

        var out16 = ImageNormalizeCore.NormalizeMinMax16U([1000, 3000, 5000], 0.0, 255.0);
        out16.Should().Equal(0, 32768, 65535);

        var flat16 = ImageNormalizeCore.NormalizeMinMax16U([9000, 9000], -20.0, 500.0);
        flat16.Should().Equal(0, 0);

        ImageNormalizeCore.TryNormalizeMinMax32F([-2.0f, 0.0f, 2.0f], 0.0, 255.0, "MinMax:Gray", out var out32, out var err32)
            .Should().BeTrue(err32);
        out32[0].Should().BeApproximately(0.0f, 1e-6f);
        out32[1].Should().BeApproximately(0.5f, 1e-6f);
        out32[2].Should().BeApproximately(1.0f, 1e-6f);

        ImageNormalizeCore.TryNormalizeMinMax32F([3.5f, 3.5f, 3.5f], -5.0, 5.0, "MinMax:Gray", out var flat32, out _)
            .Should().BeTrue();
        flat32.Should().Equal(-5.0f, -5.0f, -5.0f);

        // Extreme [-double.MaxValue, +double.MaxValue] span should not overflow smax - smin to +Infinity
        ImageNormalizeCore.TryNormalizeMinMax64F(
                [-double.MaxValue, 0.0, double.MaxValue],
                -100.0,
                100.0,
                "MinMax:Gray",
                out var out64,
                out var err64)
            .Should().BeTrue(err64);
        out64[0].Should().BeApproximately(-100.0, 1e-9);
        out64[1].Should().BeApproximately(0.0, 1e-9);
        out64[2].Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void NormalizeZScore_ShouldComputeCompensatedStandardScoresAndHandleDegenerateOrExtremeFloat32Inputs()
    {
        var z8 = ImageNormalizeCore.NormalizeZScore8U([10, 20, 35, 50, 80, 120, 170, 230]);
        z8.SigmaDegenerate.Should().BeFalse();
        ComputeMeanAndPopulationSigma(z8.Data, out var mean8, out var sigma8);
        mean8.Should().BeApproximately(0.0, 1e-6);
        sigma8.Should().BeApproximately(1.0, 1e-6);

        var flatZ16 = ImageNormalizeCore.NormalizeZScore16U([12345, 12345, 12345, 12345]);
        flatZ16.SigmaDegenerate.Should().BeTrue();
        flatZ16.Data.Should().OnlyContain(v => v == 0.0f);

        // Large mean + small fluctuation: two-pass compensated variance avoids catastrophic cancellation
        ImageNormalizeCore.TryNormalizeZScore32F(
                [1_000_000f - 3f, 1_000_000f - 1f, 1_000_000f + 1f, 1_000_000f + 3f],
                "ZScore:Gray",
                out var offsetZ,
                out var offsetErr)
            .Should().BeTrue(offsetErr);
        offsetZ.SigmaDegenerate.Should().BeFalse();
        ComputeMeanAndPopulationSigma(offsetZ.Data, out var meanOffset, out var sigmaOffset);
        meanOffset.Should().BeApproximately(0.0, 1e-5);
        sigmaOffset.Should().BeApproximately(1.0, 1e-5);

        // Extreme valid CV_32F values near ±float.MaxValue must not overflow intermediate subtraction to ±Infinity
        ImageNormalizeCore.TryNormalizeZScore32F(
                [3.4e38f, -3.4e38f, -3.4e38f],
                "ZScore:Gray",
                out var extremeZ,
                out var extremeErr)
            .Should().BeTrue(extremeErr);
        extremeZ.SigmaDegenerate.Should().BeFalse();
        extremeZ.Data.Should().OnlyContain(v => float.IsFinite(v));
        ComputeMeanAndPopulationSigma(extremeZ.Data, out var meanExt, out var sigmaExt);
        meanExt.Should().BeApproximately(0.0, 1e-5);
        sigmaExt.Should().BeApproximately(1.0, 1e-5);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void AllThreeModes_WithNonFiniteFloat32Input_ShouldFailFastWithNonFiniteCode(float badValue)
    {
        float[] samples = [0.1f, 0.5f, badValue, 0.9f];

        ImageNormalizeCore.TryNormalizeMinMax32F(samples, 0.0, 1.0, "MinMax:Gray", out _, out var minMaxErr)
            .Should().BeFalse();
        minMaxErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");
        minMaxErr.Should().Contain("Mode=MinMax:Gray");
        minMaxErr.Should().Contain("Input contains NaN or Infinity");

        ImageNormalizeCore.TryNormalizeZScore32F(samples, "ZScore:Gray", out _, out var zScoreErr)
            .Should().BeFalse();
        zScoreErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");
        zScoreErr.Should().Contain("Mode=ZScore:Gray");

        ImageNormalizeCore.TryEqualizeHistogram32FTo8U(samples, "Histogram:Gray", out _, out var histErr)
            .Should().BeFalse();
        histErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");
        histErr.Should().Contain("Mode=Histogram:Gray");

        ImageNormalizeCore.TryQuantizeAlpha32FTo8U(samples, "Histogram:LumaOnly", out _, out var alphaErr)
            .Should().BeFalse();
        alphaErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");
    }

    [Fact]
    public void Float64Validation_ShouldRejectNonFiniteAcrossAllModesAndRejectFloat32OverflowInZScore()
    {
        double[] nonFinite = [1.0, double.NegativeInfinity, 3.0];

        ImageNormalizeCore.TryNormalizeMinMax64F(nonFinite, 0.0, 1.0, "MinMax:PerChannel", out _, out var mmErr)
            .Should().BeFalse();
        mmErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");
        mmErr.Should().Contain("Mode=MinMax:PerChannel");

        ImageNormalizeCore.TryEqualizeHistogram64FTo8U(nonFinite, "Histogram:PerChannel", out _, out var histErr)
            .Should().BeFalse();
        histErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");

        double[] hugeFinite = [-1e100, 1e100];
        ImageNormalizeCore.TryNormalizeZScore64F(hugeFinite, "ZScore:Gray", out _, out var overflowErr)
            .Should().BeFalse();
        overflowErr.Should().StartWith("IMAGE_NORMALIZE_NONFINITE_INPUT");
        overflowErr.Should().Contain("outside the representable CV_32F range");

        // If an array contains both >float.MaxValue and NaN, NaN diagnostic takes precedence
        double[] mixed = [1e100, double.NaN];
        ImageNormalizeCore.TryNormalizeZScore64F(mixed, "ZScore:Gray", out _, out var mixedErr)
            .Should().BeFalse();
        mixedErr.Should().Contain("Input contains NaN or Infinity");
    }

    [Fact]
    public void EqualizeHistogramAndAlphaQuantization_ShouldStretchDynamicRangePreserveFlatConstantsAndKeepAlphaDeterministic()
    {
        var eq8 = ImageNormalizeCore.EqualizeHistogram8U([10, 20, 30, 40]);
        eq8.Should().Equal(0, 85, 170, 255);

        // Flat constant 8U / 16U / 32F / 64F should preserve constant equivalent intensity instead of collapsing to 0
        ImageNormalizeCore.EqualizeHistogram8U([37, 37, 37]).Should().Equal(37, 37, 37);
        ImageNormalizeCore.EqualizeHistogram16UTo8U([32896, 32896, 32896]).Should().Equal(128, 128, 128);

        ImageNormalizeCore.TryEqualizeHistogram32FTo8U([0.5f, 0.5f, 0.5f], "Histogram:Gray", out var flat32, out _)
            .Should().BeTrue();
        flat32.Should().Equal(128, 128, 128);

        ImageNormalizeCore.TryEqualizeHistogram64FTo8U([91.0, 91.0], "Histogram:Gray", out var flat64, out _)
            .Should().BeTrue();
        flat64.Should().Equal(91, 91);

        // 12-bit narrow dynamic range 16U image stretches cleanly across [0..255]
        var narrow16 = ImageNormalizeCore.EqualizeHistogram16UTo8U([100, 120, 140, 160]);
        narrow16.Should().Equal(0, 85, 170, 255);

        // Deterministic 16U & 32F Alpha scaling for 4-channel BGRA Histogram:LumaOnly
        var alpha16 = ImageNormalizeCore.QuantizeAlpha16UTo8U([0, 23387, 32896, 65535]);
        alpha16.Should().Equal(0, 91, 128, 255);

        ImageNormalizeCore.TryQuantizeAlpha32FTo8U([0.0f, 0.5f, 1.0f], "Histogram:LumaOnly", out var alphaUnit, out _)
            .Should().BeTrue();
        alphaUnit.Should().Equal(0, 128, 255);

        ImageNormalizeCore.TryQuantizeAlpha32FTo8U([91.0f, 91.0f], "Histogram:LumaOnly", out var alphaByteDomain, out _)
            .Should().BeTrue();
        alphaByteDomain.Should().Equal(91, 91);

        ImageNormalizeCore.TryQuantizeColorChannels32FTo8U(
                [-2.0f, 2.0f],
                [0.0f, 2.0f],
                [-2.0f, 0.0f],
                "Histogram:LumaOnly",
                out var b8,
                out var g8,
                out var r8,
                out _)
            .Should().BeTrue();
        b8.Should().Equal(0, 255);
        g8.Should().Equal(128, 255);
        r8.Should().Equal(0, 128);
    }

    [Fact]
    public void NormalizeMinMax64F_AndEqualizeHistogram64F_WithSubnormalAndExtremeTinyRanges_ShouldNotOverflowReciprocalOrEmitNaN()
    {
        // Subnormal CV_64F range where (dmax - dmin) / range = 1.0 / 1e-310 overflows to +Infinity
        double[] subnormalSamples = [1e-310, 1.5e-310, 2e-310];

        ImageNormalizeCore.TryNormalizeMinMax64F(
                subnormalSamples,
                0.0,
                255.0,
                "MinMax:Gray",
                out var subnormalMinMax,
                out var mmErr)
            .Should().BeTrue(mmErr);
        subnormalMinMax.Should().OnlyContain(v => double.IsFinite(v));
        subnormalMinMax[0].Should().BeApproximately(0.0, 1e-12);
        subnormalMinMax[1].Should().BeApproximately(0.5, 1e-12);
        subnormalMinMax[2].Should().BeApproximately(1.0, 1e-12);

        // Explicit large target span [-10000, 10000] on minimum IEEE-754 subnormal step double.Epsilon
        double[] epsilonSamples = [double.Epsilon, 2.0 * double.Epsilon, 3.0 * double.Epsilon];
        ImageNormalizeCore.TryNormalizeMinMax64F(
                epsilonSamples,
                -10000.0,
                10000.0,
                "MinMax:PerChannel",
                out var epsMinMax,
                out var epsErr)
            .Should().BeTrue(epsErr);
        epsMinMax.Should().OnlyContain(v => double.IsFinite(v));
        epsMinMax[0].Should().BeApproximately(-10000.0, 1e-9);
        epsMinMax[1].Should().BeApproximately(0.0, 1e-9);
        epsMinMax[2].Should().BeApproximately(10000.0, 1e-9);

        // Converse extreme: large source span [-1e300, 1e300] mapped into tiny target span [0, 1e-300] (scale underflows to 0)
        ImageNormalizeCore.TryNormalizeMinMax64F(
                [-1e300, 0.0, 1e300],
                0.0,
                1e-300,
                "MinMax:Gray",
                out var tinyTargetOut,
                out var tinyTargetErr)
            .Should().BeTrue(tinyTargetErr);
        tinyTargetOut.Should().OnlyContain(v => double.IsFinite(v));
        tinyTargetOut[0].Should().Be(0.0);
        tinyTargetOut[1].Should().BeApproximately(0.5e-300, 1e-312);
        tinyTargetOut[2].Should().BeApproximately(1.0e-300, 1e-312);

        // Histogram 64F quantization on subnormal range must preserve midpoint 128 rather than saturating to 255
        ImageNormalizeCore.TryEqualizeHistogram64FTo8U(
                subnormalSamples,
                "Histogram:Gray",
                out var subnormalHist,
                out var histErr)
            .Should().BeTrue(histErr);
        subnormalHist.Should().Equal(0, 128, 255);

        ImageNormalizeCore.TryEqualizeHistogram64FTo8U(
                epsilonSamples,
                "Histogram:PerChannel",
                out var epsHist,
                out var epsHistErr)
            .Should().BeTrue(epsHistErr);
        epsHist.Should().Equal(0, 128, 255);
    }

    [Fact]
    public void TryResolveRuntimeContractMode_WithPipeLabelWhitespaceAndJsonNull_ShouldMatchValidateParameters()
    {
        var pipeOp = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "MinMax|极值范围映射",
            ["ColorMode"] = " PerChannel|逐通道独立处理 "
        });
        ImageNormalizeCore.TryParseParameters(pipeOp, out _, out var parseErr).Should().BeTrue(parseErr);
        ImageNormalizeCore.TryResolveRuntimeContractMode(pipeOp, 3, out var pipeMode, out var pipeErr)
            .Should().BeTrue(pipeErr);
        pipeMode.Should().Be("MinMax:PerChannel");

        using var nullDoc = System.Text.Json.JsonDocument.Parse("null");
        var jsonNullOp = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = nullDoc.RootElement.Clone(),
            ["ColorMode"] = " LumaOnly "
        });
        ImageNormalizeCore.TryParseParameters(jsonNullOp, out _, out var nullParseErr).Should().BeTrue(nullParseErr);
        ImageNormalizeCore.TryResolveRuntimeContractMode(jsonNullOp, 1, out var grayMode, out var grayErr)
            .Should().BeTrue(grayErr);
        grayMode.Should().Be("MinMax:Gray");
    }

    [Fact]
    public void TryParseParameters_AndRuntimeContract_WithDuplicateCaseConflictingParameters_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object?> { ["Method"] = "MinMax" });
        op.AddParameter(new Parameter(Guid.NewGuid(), "method", "method", string.Empty, "object", "ZScore"));

        ImageNormalizeCore.TryParseParameters(op, out _, out var parseErr).Should().BeFalse();
        parseErr.Should().Contain("Duplicate");
        ImageNormalizeCore.TryResolveRuntimeContractMode(op, 3, out _, out var modeErr).Should().BeFalse();
        modeErr.Should().Contain("Duplicate");
    }

    private static Operator CreateOperator(Dictionary<string, object?> parameters)
    {
        var op = new Operator("ImageNormalize", OperatorType.ImageNormalize, 0, 0);
        foreach (var (key, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "object", value));
        }

        return op;
    }

    private static void ComputeMeanAndPopulationSigma(ReadOnlySpan<float> values, out double mean, out double sigma)
    {
        var sum = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            sum += values[i];
        }

        mean = sum / values.Length;
        var sumSq = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            var d = values[i] - mean;
            sumSq += d * d;
        }

        sigma = Math.Sqrt(sumSq / values.Length);
    }
}
