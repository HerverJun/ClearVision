using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageAcquisitionCoreTests
{
    [Fact]
    public void TryParseParameters_WithDefaultOperator_ShouldReturnDefaults()
    {
        var op = CreateOperator();

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.SourceType.Should().Be("File");
        parameters.FilePath.Should().BeEmpty();
        parameters.CameraId.Should().BeEmpty();
        parameters.ExposureTimeUs.Should().Be(5000.0);
        parameters.GainDb.Should().Be(1.0);
        parameters.TriggerMode.Should().Be("Software");
    }

    [Theory]
    [InlineData("File", "File")]
    [InlineData("File|文件", "File")]
    [InlineData("文件", "File")]
    [InlineData("Camera", "Camera")]
    [InlineData("Camera|相机", "Camera")]
    [InlineData("相机", "Camera")]
    public void TryParseParameters_WithLocalizedSourceType_ShouldNormalize(string raw, string expected)
    {
        var op = CreateOperator(("SourceType", raw));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.SourceType.Should().Be(expected);
    }

    [Fact]
    public void TryParseParameters_WithDeprecatedSourceTypeAlias_ShouldResolveWhenCanonicalMissing()
    {
        var op = CreateOperator(("sourceType", "Camera"));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.SourceType.Should().Be("Camera");
    }

    [Fact]
    public void TryParseParameters_WithConflictingSourceTypeAndAlias_ShouldFail()
    {
        var op = CreateOperator(("SourceType", "File"), ("sourceType", "Camera"));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Conflicting values");
    }

    [Theory]
    [InlineData("CameraId", "cam-1")]
    [InlineData("CameraBindingId", "cam-2")]
    [InlineData("cameraId", "cam-3")]
    public void TryParseParameters_WithCameraIdAliases_ShouldResolve(string paramName, string expectedId)
    {
        var op = CreateOperator(("SourceType", "Camera"), (paramName, expectedId));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.CameraId.Should().Be(expectedId);
    }

    [Fact]
    public void TryParseParameters_WithConflictingCameraIdAndAlias_ShouldFail()
    {
        var op = CreateOperator(
            ("SourceType", "Camera"),
            ("CameraId", "cam-primary"),
            ("CameraBindingId", "cam-alias"));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Conflicting values");
    }

    [Fact]
    public void TryParseParameters_WithMatchingCameraIdAndAliases_ShouldSucceed()
    {
        var op = CreateOperator(
            ("SourceType", "Camera"),
            ("CameraId", "cam-same"),
            ("CameraBindingId", "cam-same"),
            ("cameraId", "cam-same"));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.CameraId.Should().Be("cam-same");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-100.0)]
    [InlineData(0.5)]
    [InlineData(10_000_001.0)]
    public void TryParseParameters_WithOutOfRangeExposureTime_ShouldFail(double exposureTime)
    {
        var op = CreateOperator(("ExposureTime", exposureTime));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ExposureTime");
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryParseParameters_WithNonFiniteExposureTimeString_ShouldFail(string raw)
    {
        var op = CreateOperator(("ExposureTime", raw));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("ExposureTime");
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    public void TryParseParameters_WithOutOfRangeGain_ShouldFail(double gain)
    {
        var op = CreateOperator(("Gain", gain));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Gain");
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryParseParameters_WithNonFiniteGainString_ShouldFail(string raw)
    {
        var op = CreateOperator(("Gain", raw));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Gain");
    }

    [Fact]
    public void TryParseParameters_WithExplicitEmptyCameraIdAndAlias_ShouldKeepEmptyCanonical()
    {
        var op = CreateOperator(
            ("SourceType", "Camera"),
            ("CameraId", string.Empty),
            ("CameraBindingId", "line-camera-01"));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.CameraId.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Software", "Software")]
    [InlineData("External|外部触发", "External")]
    [InlineData("连续采集", "Continuous")]
    [InlineData("continuous", "Continuous")]
    public void TryParseParameters_WithValidTriggerMode_ShouldNormalize(string raw, string expected)
    {
        var op = CreateOperator(("TriggerMode", raw));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.TriggerMode.Should().Be(expected);
    }

    [Theory]
    [InlineData("HardwareBurst")]
    [InlineData("Invalid")]
    public void TryParseParameters_WithInvalidTriggerMode_ShouldFail(string raw)
    {
        var op = CreateOperator(("TriggerMode", raw));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("TriggerMode");
    }

    [Fact]
    public void TryParseParameters_WithInvariantCultureNumericStrings_ShouldParse()
    {
        using var exposureDoc = JsonDocument.Parse("\"2500.5\"");
        using var gainDoc = JsonDocument.Parse("3.25");
        var op = CreateOperator(
            ("ExposureTime", exposureDoc.RootElement.Clone()),
            ("Gain", gainDoc.RootElement.Clone()));

        var ok = ImageAcquisitionCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.ExposureTimeUs.Should().Be(2500.5);
        parameters.GainDb.Should().Be(3.25);
    }

    [Fact]
    public void ValidateParameters_WithCameraSourceAndMissingCameraId_ShouldFail()
    {
        var op = CreateOperator(("SourceType", "Camera"));

        var result = ImageAcquisitionCore.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain("CameraId is required when SourceType is Camera.");
    }

    [Fact]
    public void TryValidateDimensions_ShouldEnforcePositiveAndMaxLimit()
    {
        ImageAcquisitionCore.TryValidateDimensions(1920, 1080, out _).Should().BeTrue();
        ImageAcquisitionCore.TryValidateDimensions(32768, 32768, out _).Should().BeTrue();
        ImageAcquisitionCore.TryValidateDimensions(0, 100, out _).Should().BeFalse();
        ImageAcquisitionCore.TryValidateDimensions(100, -1, out _).Should().BeFalse();
        ImageAcquisitionCore.TryValidateDimensions(32769, 100, out _).Should().BeFalse();
        ImageAcquisitionCore.TryValidateDimensions(100, 32769, out _).Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeDeclaredPortsAndPreserveExtensionKeys()
    {
        var sentinelEnvelope = new object();
        var sentinelImage = new object();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = sentinelImage,
            ["filepath"] = "/tmp/sample.png",
            ["ProvidedFrameEnvelope"] = sentinelEnvelope,
            ["CustomTag"] = "keep-me"
        };

        var ok = ImageAcquisitionCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Image").WhoseValue.Should().BeSameAs(sentinelImage);
        inputs.Should().ContainKey("FilePath").WhoseValue.Should().Be("/tmp/sample.png");
        inputs.Should().ContainKey("ProvidedFrameEnvelope").WhoseValue.Should().BeSameAs(sentinelEnvelope);
        inputs.Should().ContainKey("CustomTag").WhoseValue.Should().Be("keep-me");
        inputs.Should().NotContainKey("image");
        inputs.Should().NotContainKey("filepath");
    }

    [Fact]
    public void TryNormalizeInputPorts_WithCaseDuplicateDeclaredPorts_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        var ok = ImageAcquisitionCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Image");
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28VariantsWithZeroUnknown()
    {
        var provider = new ImageAcquisitionImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.ImageAcquisition,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(15);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(13);

        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Allowed && v.Depth is "CV_32F" or "CV_64F")
            .Should()
            .OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants
            .Where(v => v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_16S" or "CV_32F" or "CV_64F")
            .Should()
            .OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        contract.Variants
            .Where(v => v.Depth is "CV_8S" or "CV_32S")
            .Should()
            .OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("ImageAcquisition", OperatorType.ImageAcquisition, 0, 0);

        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    [Fact]
    public void TryParseParameters_WithDuplicateOrCaseCollidingNonAliasParams_ShouldFailClosed()
    {
        var dupExact = CreateOperator(("ExposureTime", 1000.0), ("ExposureTime", 2000.0));
        ImageAcquisitionCore.TryParseParameters(dupExact, out _, out var err1).Should().BeFalse();
        err1.Should().Contain("Duplicate parameter");

        var dupCase = CreateOperator(("Gain", 1.0), ("gain", 2.0));
        ImageAcquisitionCore.TryParseParameters(dupCase, out _, out var err2).Should().BeFalse();
        err2.Should().Contain("Duplicate case-colliding");
    }
}
