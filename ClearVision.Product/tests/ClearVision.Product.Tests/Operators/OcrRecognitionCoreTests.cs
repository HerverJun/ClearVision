// OcrRecognitionCoreTests.cs
// OCR 识别纯托管核心逻辑与 28 变体契约单元测试（零 OpenCV / 零 PaddleOCR 原生依赖）

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class OcrRecognitionCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_WithNullDictionary_ShouldSucceed()
    {
        OcrRecognitionCore.TryNormalizeInputPorts(null, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseInsensitivePortAndPreserveUnknownKeys()
    {
        var imgToken = new object();
        var extToken = new object();
        var inputs = new Dictionary<string, object>
        {
            ["iMaGe"] = imgToken,
            ["CustomMeta"] = extToken
        };

        OcrRecognitionCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("iMaGe");
        inputs["Image"].Should().BeSameAs(imgToken);
        inputs.Should().ContainKey("CustomMeta");
        inputs["CustomMeta"].Should().BeSameAs(extToken);
    }

    [Fact]
    public void TryNormalizeInputPorts_WithDuplicateCaseInsensitiveKeys_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        OcrRecognitionCore.TryNormalizeInputPorts(inputs, out var error).Should().BeFalse();
        error.Should().Contain("Image");
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1920, 1080, true)]
    [InlineData(32768, 32768, true)]
    [InlineData(0, 100, false)]
    [InlineData(100, 0, false)]
    [InlineData(-5, 100, false)]
    [InlineData(32769, 100, false)]
    [InlineData(100, 32769, false)]
    public void TryValidateDimensions_ShouldEnforceBounds(int width, int height, bool expectedValid)
    {
        var ok = OcrRecognitionCore.TryValidateDimensions(width, height, out var error);
        ok.Should().Be(expectedValid);
        if (expectedValid)
            error.Should().BeEmpty();
        else
            error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ValidateParameters_WithNullOperator_ShouldBeInvalid()
    {
        var result = OcrRecognitionCore.ValidateParameters(null);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithEmptyOrMissingModelPath_ShouldBeValid()
    {
        var op = new Operator("OCR", OperatorType.OcrRecognition, 0, 0);
        OcrRecognitionCore.ValidateParameters(op).IsValid.Should().BeTrue();

        op.Parameters.Add(new Parameter(Guid.NewGuid(), "ModelPath", "模型路径", "OCR模型路径", "string", "   "));
        OcrRecognitionCore.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithNonExistentModelPath_ShouldBeInvalid()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"cv_ocr_missing_{Guid.NewGuid():N}");
        var op = new Operator("OCR", OperatorType.OcrRecognition, 0, 0);
        op.Parameters.Add(new Parameter(Guid.NewGuid(), "modelpath", "模型路径", "OCR模型路径", "string", missingPath));

        var result = OcrRecognitionCore.ValidateParameters(op);
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains(missingPath, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(0.0, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 10.0)]
    public void TryComputeQuantizationTransform_WithNonFiniteBounds_ShouldFail(double min, double max)
    {
        OcrRecognitionCore.TryComputeQuantizationTransform(min, max, isFloatingPoint: true, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("NaN/Infinity");
    }

    [Fact]
    public void TryComputeQuantizationTransform_WithConstantRange_ShouldReturnConstantTransform()
    {
        OcrRecognitionCore.TryComputeQuantizationTransform(42.0, 42.0, isFloatingPoint: false, out var transform, out var error)
            .Should().BeTrue();
        error.Should().BeEmpty();
        transform.IsConstant.Should().BeTrue();
        transform.UseHalfRangeGuard.Should().BeFalse();
        transform.Scale.Should().Be(0.0);
        transform.Shift.Should().Be(0.0);
    }

    [Fact]
    public void TryComputeQuantizationTransform_WithNormalizedFloatRange_ShouldMapZeroOneTo255()
    {
        OcrRecognitionCore.TryComputeQuantizationTransform(0.0, 0.8, isFloatingPoint: true, out var transform, out var error)
            .Should().BeTrue();
        error.Should().BeEmpty();
        transform.IsConstant.Should().BeFalse();
        transform.UseHalfRangeGuard.Should().BeFalse();
        transform.Scale.Should().BeApproximately(255.0, 1e-9);
        transform.Shift.Should().BeApproximately(0.0, 1e-9);
    }

    [Fact]
    public void TryComputeQuantizationTransform_WithGeneralRange_ShouldComputeLinearScaleAndShift()
    {
        OcrRecognitionCore.TryComputeQuantizationTransform(-100.0, 155.0, isFloatingPoint: false, out var transform, out var error)
            .Should().BeTrue();
        error.Should().BeEmpty();
        transform.IsConstant.Should().BeFalse();
        transform.UseHalfRangeGuard.Should().BeFalse();
        transform.Scale.Should().BeApproximately(1.0, 1e-9);
        transform.Shift.Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void TryComputeQuantizationTransform_WithExtremeDoubleRange_ShouldEnableHalfRangeGuard()
    {
        OcrRecognitionCore.TryComputeQuantizationTransform(-1e308, 1e308, isFloatingPoint: true, out var transform, out var error)
            .Should().BeTrue();
        error.Should().BeEmpty();
        transform.IsConstant.Should().BeFalse();
        transform.UseHalfRangeGuard.Should().BeTrue();
        double.IsFinite(transform.Scale).Should().BeTrue();
        double.IsFinite(transform.Shift).Should().BeTrue();
        (((-1e308 * 0.5) * transform.Scale) + transform.Shift).Should().BeApproximately(0.0, 1e-6);
        (((1e308 * 0.5) * transform.Scale) + transform.Shift).Should().BeApproximately(255.0, 1e-6);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("   \r\n\t  ", "")]
    [InlineData("  LOT_2026_001 \r\n\r\n  SN\t\t123  ", "LOT_2026_001\nSN 123")]
    public void NormalizeRecognizedText_ShouldTrimCollapseAndRemoveBlankLines(string? raw, string expected)
    {
        OcrRecognitionCore.NormalizeRecognizedText(raw).Should().Be(expected);
    }

    [Fact]
    public void JoinTextLines_ShouldSkipBlankLinesAndNormalize()
    {
        var result = OcrRecognitionCore.JoinTextLines([null, "  ", " Line  1 ", "\tLine\t2\t"]);
        result.Should().Be("Line 1\nLine 2");
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionAndGenerationDependencies()
    {
        var opType = typeof(OcrRecognitionOperator);

        var meta = opType.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractProviderAttr = opType.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(OcrRecognitionImageContractProvider));

        var depTypes = opType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .Where(t => t != null)
            .ToArray();

        depTypes.Should().Contain(typeof(OcrRecognitionCore));
        depTypes.Should().Contain(typeof(OcrRecognitionImageContractProvider));
        depTypes.Should().Contain(typeof(OcrEngineProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28VariantsWithZeroUnknown()
    {
        var provider = new OcrRecognitionImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.OcrRecognition,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        allowed.Should().HaveCount(15);

        foreach (var v in allowed.Where(v => v.Depth is "CV_32F" or "CV_64F"))
        {
            v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            v.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
        }

        var rejectedChannels = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S"))
            .ToList();
        rejectedChannels.Should().HaveCount(5);
        rejectedChannels.Should().OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var rejectedDepths = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is "CV_8S" or "CV_32S")
            .ToList();
        rejectedDepths.Should().HaveCount(8);
        rejectedDepths.Should().OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void TryComputeQuantizationTransform_WithSubnormalNegativeSpan_ShouldFallbackToConstantWithFiniteCoefficients()
    {
        var ok = OcrRecognitionCore.TryComputeQuantizationTransform(
            globalMin: -1e-320,
            globalMax: 0.0,
            isFloatingPoint: true,
            out var transform,
            out var error);

        ok.Should().BeTrue(error);
        transform.IsConstant.Should().BeTrue();
        double.IsFinite(transform.Scale).Should().BeTrue();
        double.IsFinite(transform.Shift).Should().BeTrue();
    }
}
