// SpatialFilterCoreTests.cs
// 空域滤波纯托管核心单元测试（零 OpenCvSharp 依赖，可在 Spark Linux 直接运行）

using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class SpatialFilterCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_NullOrEmptyDictionary_ShouldReturnTrue()
    {
        SpatialFilterCore.TryNormalizeInputPorts(null, out var nullError).Should().BeTrue();
        nullError.Should().BeEmpty();

        var empty = new Dictionary<string, object>();
        SpatialFilterCore.TryNormalizeInputPorts(empty, out var emptyError).Should().BeTrue();
        emptyError.Should().BeEmpty();
        empty.Should().BeEmpty();
    }

    [Fact]
    public void TryNormalizeInputPorts_ExactKey_ShouldKeepKeyAndExtensionKeys()
    {
        var imgObj = new object();
        var extObj = new object();
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = imgObj,
            ["__FlowContext"] = extObj
        };

        SpatialFilterCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey("Image").WhoseValue.Should().BeSameAs(imgObj);
        inputs.Should().ContainKey("__FlowContext").WhoseValue.Should().BeSameAs(extObj);
    }

    [Theory]
    [InlineData("image")]
    [InlineData("IMAGE")]
    [InlineData("iMaGe")]
    public void TryNormalizeInputPorts_CaseVariantKey_ShouldNormalizeInPlaceAndPreserveExtensions(string key)
    {
        var imgObj = new object();
        var extObj = new object();
        var inputs = new Dictionary<string, object>
        {
            [key] = imgObj,
            ["ExtraParam"] = extObj
        };
        var originalRef = inputs;

        SpatialFilterCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().BeSameAs(originalRef);
        inputs.Should().NotContainKey(key);
        inputs.Should().ContainKey("Image").WhoseValue.Should().BeSameAs(imgObj);
        inputs.Should().ContainKey("ExtraParam").WhoseValue.Should().BeSameAs(extObj);
    }

    [Fact]
    public void TryNormalizeInputPorts_ConflictingCaseKeys_ShouldReturnFailure()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        SpatialFilterCore.TryNormalizeInputPorts(inputs, out var error).Should().BeFalse();
        error.Should().Contain("冲突");
    }

    [Theory]
    [InlineData(null, "Gaussian")]
    [InlineData("", "Gaussian")]
    [InlineData("   ", "Gaussian")]
    [InlineData("gaussian", "Gaussian")]
    [InlineData("Mean", "Mean")]
    [InlineData("BOX", "Mean")]
    [InlineData("median", "Median")]
    [InlineData("BiLaTeRaL", "Bilateral")]
    public void TryParseMode_ValidNames_ShouldParseCorrectly(string? raw, string expectedName)
    {
        var expected = Enum.Parse<SpatialFilterMode>(expectedName);
        SpatialFilterCore.TryParseMode(raw, out var mode).Should().BeTrue();
        mode.Should().Be(expected);
    }

    [Theory]
    [InlineData("Sobel")]
    [InlineData("Laplacian")]
    [InlineData("Unknown")]
    public void TryParseMode_InvalidNames_ShouldReturnFalse(string raw)
    {
        SpatialFilterCore.TryParseMode(raw, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void TryValidate_AllowedBorderTypes_ShouldPass(int borderType)
    {
        var settings = new SpatialFilterSettings(SpatialFilterMode.Mean, KernelSize: 5, BorderType: borderType);
        SpatialFilterCore.TryValidate(settings, out var error).Should().BeTrue(error);
    }

    [Theory]
    [InlineData("Gaussian", 3)]
    [InlineData("Mean", 3)]
    [InlineData("Bilateral", 3)]
    [InlineData("Mean", 5)]
    [InlineData("Gaussian", -1)]
    public void TryValidate_InvalidBorderType_ShouldFailForNonMedian(string modeName, int borderType)
    {
        var mode = Enum.Parse<SpatialFilterMode>(modeName);
        var settings = new SpatialFilterSettings(mode, BorderType: borderType);
        SpatialFilterCore.TryValidate(settings, out var error).Should().BeFalse();
        error.Should().Contain("BorderType");
    }

    [Fact]
    public void TryValidate_InvalidBorderType_ShouldBeIgnoredForMedian()
    {
        var settings = new SpatialFilterSettings(SpatialFilterMode.Median, KernelSize: 5, BorderType: 3);
        SpatialFilterCore.TryValidate(settings, out var error).Should().BeTrue(error);
    }

    [Theory]
    [InlineData("Gaussian", 0, false)]
    [InlineData("Gaussian", 1, true)]
    [InlineData("Gaussian", 31, true)]
    [InlineData("Gaussian", 32, false)]
    [InlineData("Median", 0, false)]
    [InlineData("Median", 1, true)]
    [InlineData("Median", 31, true)]
    [InlineData("Median", 32, false)]
    [InlineData("Mean", 0, false)]
    [InlineData("Mean", 1, true)]
    [InlineData("Mean", 63, true)]
    [InlineData("Mean", 64, false)]
    public void TryValidate_KernelSizeBounds_ShouldMatchContract(string modeName, int kernelSize, bool expected)
    {
        var mode = Enum.Parse<SpatialFilterMode>(modeName);
        var settings = new SpatialFilterSettings(mode, KernelSize: kernelSize);
        SpatialFilterCore.TryValidate(settings, out var error).Should().Be(expected, error);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.05)]
    [InlineData(10.1)]
    public void TryValidate_GaussianSigmaXInvalid_ShouldFail(double sigmaX)
    {
        var settings = new SpatialFilterSettings(SpatialFilterMode.Gaussian, SigmaX: sigmaX);
        SpatialFilterCore.TryValidate(settings, out var error).Should().BeFalse();
        error.Should().Contain("SigmaX");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.1)]
    [InlineData(10.1)]
    public void TryValidate_GaussianSigmaYInvalid_ShouldFail(double sigmaY)
    {
        var settings = new SpatialFilterSettings(SpatialFilterMode.Gaussian, SigmaY: sigmaY);
        SpatialFilterCore.TryValidate(settings, out var error).Should().BeFalse();
        error.Should().Contain("SigmaY");
    }

    [Theory]
    [InlineData(0, 75.0, 75.0, false)]
    [InlineData(26, 75.0, 75.0, false)]
    [InlineData(9, double.NaN, 75.0, false)]
    [InlineData(9, double.PositiveInfinity, 75.0, false)]
    [InlineData(9, -0.01, 75.0, false)]
    [InlineData(9, 0.0, 75.0, false)]
    [InlineData(9, 0.0005, 75.0, false)]
    [InlineData(9, 0.001, 75.0, true)]
    [InlineData(9, 0.05, 75.0, true)]
    [InlineData(9, 0.5, 75.0, true)]
    [InlineData(9, 255.1, 75.0, false)]
    [InlineData(9, 75.0, double.NaN, false)]
    [InlineData(9, 75.0, double.NegativeInfinity, false)]
    [InlineData(9, 75.0, 0.5, false)]
    [InlineData(9, 75.0, 255.1, false)]
    [InlineData(1, 1.0, 1.0, true)]
    [InlineData(25, 255.0, 255.0, true)]
    public void TryValidate_BilateralParameters_ShouldMatchContract(
        int diameter,
        double sigmaColor,
        double sigmaSpace,
        bool expected)
    {
        var settings = new SpatialFilterSettings(
            SpatialFilterMode.Bilateral,
            Diameter: diameter,
            SigmaColor: sigmaColor,
            SigmaSpace: sigmaSpace);
        SpatialFilterCore.TryValidate(settings, out var error).Should().Be(expected, error);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(3, 3)]
    [InlineData(4, 5)]
    [InlineData(31, 31)]
    public void NormalizeOddKernelSize_ShouldReturnExpectedOddValue(int input, int expected)
    {
        SpatialFilterCore.NormalizeOddKernelSize(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    [InlineData(3, 3)]
    [InlineData(4, 5)]
    [InlineData(8, 9)]
    [InlineData(9, 9)]
    [InlineData(25, 25)]
    public void NormalizeBilateralDiameter_ShouldReturnOddAtLeastThree(int input, int expected)
    {
        SpatialFilterCore.NormalizeBilateralDiameter(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("Gaussian", 5, "Gaussian")]
    [InlineData("Mean", 4, "Mean")]
    [InlineData("Bilateral", 9, "Bilateral")]
    [InlineData("Median", 1, "Median:Identity")]
    [InlineData("Median", 2, "Median:Kernel3Or5")]
    [InlineData("Median", 3, "Median:Kernel3Or5")]
    [InlineData("Median", 4, "Median:Kernel3Or5")]
    [InlineData("Median", 5, "Median:Kernel3Or5")]
    [InlineData("Median", 6, "Median:Kernel7Plus")]
    [InlineData("Median", 7, "Median:Kernel7Plus")]
    [InlineData("Median", 31, "Median:Kernel7Plus")]
    public void ResolveContractMode_ShouldMatchExpectedVariantKey(string modeName, int kernelSize, string expected)
    {
        var mode = Enum.Parse<SpatialFilterMode>(modeName);
        var settings = new SpatialFilterSettings(mode, KernelSize: kernelSize);
        SpatialFilterCore.ResolveContractMode(settings).Should().Be(expected);
    }

    [Fact]
    public void ValidateParameters_ShouldValidateUnifiedAndFixedModes()
    {
        var invalidModeOp = CreateOperator(OperatorType.Filtering, ("FilterMode", "InvalidMode"));
        SpatialFilterCore.ValidateParameters(invalidModeOp).IsValid.Should().BeFalse();

        var invalidBorderOp = CreateOperator(OperatorType.MeanFilter, ("BorderType", 3));
        SpatialFilterCore.ValidateParameters(invalidBorderOp, SpatialFilterMode.Mean).IsValid.Should().BeFalse();

        var validMeanOp = CreateOperator(OperatorType.MeanFilter, ("KernelSize", 63), ("BorderType", 4));
        SpatialFilterCore.ValidateParameters(validMeanOp, SpatialFilterMode.Mean).IsValid.Should().BeTrue();

        var invalidMedianOp = CreateOperator(OperatorType.MedianBlur, ("KernelSize", 32));
        SpatialFilterCore.ValidateParameters(invalidMedianOp, SpatialFilterMode.Median).IsValid.Should().BeFalse();

        var invalidBilateralOp = CreateOperator(OperatorType.BilateralFilter, ("SigmaColor", "NaN"));
        SpatialFilterCore.ValidateParameters(invalidBilateralOp, SpatialFilterMode.Bilateral).IsValid.Should().BeFalse();
    }

    [Fact]
    public void MeanFilterOperator_BorderTypeOptions_ShouldExcludeWrapThree()
    {
        var borderParam = typeof(MeanFilterOperator)
            .GetCustomAttributes<OperatorParamAttribute>()
            .Single(attr => attr.Name == "BorderType");

        borderParam.Options.Should().NotBeNull();
        borderParam.Options!.Should().NotContain(option => option.StartsWith("3|", StringComparison.Ordinal));
        borderParam.Options.Should().Contain(option => option.StartsWith("0|", StringComparison.Ordinal));
        borderParam.Options.Should().Contain(option => option.StartsWith("1|", StringComparison.Ordinal));
        borderParam.Options.Should().Contain(option => option.StartsWith("2|", StringComparison.Ordinal));
        borderParam.Options.Should().Contain(option => option.StartsWith("4|", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(GaussianBlurOperator))]
    [InlineData(typeof(MeanFilterOperator))]
    [InlineData(typeof(MedianBlurOperator))]
    [InlineData(typeof(BilateralFilterOperator))]
    public void AllSpatialFilterOperators_ShouldDeclareCoreAndKernelDependencies(Type operatorType)
    {
        var deps = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(attr => attr.DependencyType)
            .ToArray();

        deps.Should().Contain(typeof(SpatialFilterCore));
        deps.Should().Contain(typeof(SpatialFilterKernel));
    }

    [Fact]
    public void ValidateParameters_ShouldRejectUnparseableStringsAndPreserveHistoricalKernelErrorText()
    {
        var outOfRangeGaussian = CreateOperator(OperatorType.Filtering, ("KernelSize", 50));
        var res = SpatialFilterCore.ValidateParameters(outOfRangeGaussian);
        res.IsValid.Should().BeFalse();
        res.Errors.Should().Contain("核大小必须在 1-31 之间");

        var nonNumericKernel = CreateOperator(OperatorType.Filtering, ("KernelSize", "abc"));
        SpatialFilterCore.ValidateParameters(nonNumericKernel).IsValid.Should().BeFalse();

        var nonNumericSigma = CreateOperator(OperatorType.Filtering, ("SigmaX", "not_a_double"));
        SpatialFilterCore.ValidateParameters(nonNumericSigma).IsValid.Should().BeFalse();

        var commaDecimalSigma = CreateOperator(OperatorType.Filtering, ("SigmaX", "0,5"));
        SpatialFilterCore.ValidateParameters(commaDecimalSigma).IsValid.Should().BeFalse();

        // Dedicated BilateralFilterOperator does not declare BorderType and must ignore legacy/residual BorderType values.
        var bilateralWithResidualBorder = CreateOperator(
            OperatorType.BilateralFilter,
            ("Diameter", 9),
            ("SigmaColor", 75.0),
            ("SigmaSpace", 75.0),
            ("BorderType", 3));
        SpatialFilterCore.TryBuildAndValidateSettings(
            bilateralWithResidualBorder,
            SpatialFilterMode.Bilateral,
            out var bilateralSettings,
            out var bilateralErr).Should().BeTrue(bilateralErr);
        bilateralSettings.BorderType.Should().Be(SpatialFilterCore.DefaultBorderType);

        // Unified Filtering operator with FilterMode=Bilateral does declare BorderType and validates it strictly.
        var unifiedBilateralInvalidBorder = CreateOperator(
            OperatorType.Filtering,
            ("FilterMode", "Bilateral"),
            ("BorderType", 3));
        SpatialFilterCore.ValidateParameters(unifiedBilateralInvalidBorder).IsValid.Should().BeFalse();
    }

    [Fact]
    public void BilateralSigmaColor_LowerBoundMetadataAndValidation_ShouldAllowNormalizedFloatRangeAndRejectBelowMin()
    {
        var dedicatedSigmaColor = typeof(BilateralFilterOperator)
            .GetCustomAttributes<OperatorParamAttribute>()
            .Single(attr => attr.Name == "SigmaColor");
        dedicatedSigmaColor.Min.Should().Be(0.001);
        dedicatedSigmaColor.Max.Should().Be(255.0);

        var unifiedSigmaColor = typeof(GaussianBlurOperator)
            .GetCustomAttributes<OperatorParamAttribute>()
            .Single(attr => attr.Name == "SigmaColor");
        unifiedSigmaColor.Min.Should().Be(0.001);
        unifiedSigmaColor.Max.Should().Be(255.0);

        var validLowerBound = CreateOperator(OperatorType.BilateralFilter, ("SigmaColor", 0.001), ("SigmaSpace", 5.0));
        SpatialFilterCore.ValidateParameters(validLowerBound, SpatialFilterMode.Bilateral).IsValid.Should().BeTrue();

        var validNormalizedFloat = CreateOperator(
            OperatorType.Filtering,
            ("FilterMode", "Bilateral"),
            ("SigmaColor", 0.05),
            ("SigmaSpace", 5.0));
        SpatialFilterCore.ValidateParameters(validNormalizedFloat).IsValid.Should().BeTrue();

        var belowLowerBound = CreateOperator(OperatorType.BilateralFilter, ("SigmaColor", 0.0005), ("SigmaSpace", 5.0));
        var belowResult = SpatialFilterCore.ValidateParameters(belowLowerBound, SpatialFilterMode.Bilateral);
        belowResult.IsValid.Should().BeFalse();
        string.Join(";", belowResult.Errors).Should().Contain("0.001");

        var unifiedBelowLowerBound = CreateOperator(
            OperatorType.Filtering,
            ("FilterMode", "Bilateral"),
            ("SigmaColor", 0.0005),
            ("SigmaSpace", 5.0));
        SpatialFilterCore.ValidateParameters(unifiedBelowLowerBound).IsValid.Should().BeFalse();
    }

    private static Operator CreateOperator(OperatorType type, params (string Name, object Value)[] parameters)
    {
        var op = new Operator(type.ToString(), type, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }

    [Fact]
    public void ValidateParameters_WithNonStringJsonFilterModeJsonIntegralFloatPipeBorderAndDuplicateParams_ShouldHandleCleanly()
    {
        // 1. 非字符串 JsonElement FilterMode 不再抛 InvalidOperationException，而是平稳返回 Invalid
        using var numDoc = System.Text.Json.JsonDocument.Parse("123");
        var nonStringModeOp = CreateOperator(OperatorType.Filtering, ("FilterMode", numDoc.RootElement.Clone()));
        SpatialFilterCore.ValidateParameters(nonStringModeOp).IsValid.Should().BeFalse();

        // 2. JSON 整浮点 5.0 与 Value|Label 边界枚举 "4|默认边界" 均应被正确接受
        using var floatIntDoc = System.Text.Json.JsonDocument.Parse("5.0");
        var jsonFloatKernelOp = CreateOperator(
            OperatorType.MeanFilter,
            ("KernelSize", floatIntDoc.RootElement.Clone()),
            ("BorderType", "4|默认边界"));
        SpatialFilterCore.TryBuildAndValidateSettings(jsonFloatKernelOp, SpatialFilterMode.Mean, out var meanSettings, out var meanErr)
            .Should().BeTrue(meanErr);
        meanSettings.KernelSize.Should().Be(5);
        meanSettings.BorderType.Should().Be(4);

        // 3. FilterMode 支持 Value|Label 枚举选项格式
        var pipeModeOp = CreateOperator(OperatorType.Filtering, ("FilterMode", "Bilateral|双边滤波"));
        SpatialFilterCore.TryBuildAndValidateSettings(pipeModeOp, null, out var biSettings, out var biErr).Should().BeTrue(biErr);
        biSettings.Mode.Should().Be(SpatialFilterMode.Bilateral);

        // 4. 重复/大小写冲突参数应 fail-closed
        var dupCaseOp = CreateOperator(OperatorType.MedianBlur, ("KernelSize", 3), ("kernelsize", 5));
        SpatialFilterCore.ValidateParameters(dupCaseOp, SpatialFilterMode.Median).IsValid.Should().BeFalse();
    }
}
