using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageSaveCoreTests
{
    [Fact]
    public void OperatorMeta_ShouldDeclareVersion110AndContractProvider()
    {
        var type = typeof(ImageSaveOperator);
        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(ImageSaveImageContractProvider));

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        depTypes.Should().Contain(typeof(ImageSaveCore));
        depTypes.Should().Contain(typeof(ImageSaveImageContractProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
    }

    [Fact]
    public void ContractProvider_ShouldExpose28VariantsWithZeroUnknown()
    {
        var provider = new ImageSaveImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.ImageSave,
            [ImageSaveCore.ImagePortName],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

        // 5 admitted depths * 3 admitted channels = 15 allowed
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(15);
        // 5 admitted depths * 1 (2-ch) + 2 rejected depths * 4 channels = 13 rejected
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(13);

        // 32F / 64F must reject non-finite
        var floatVariants = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Allowed && v.Depth is "CV_32F" or "CV_64F")
            .ToArray();
        floatVariants.Should().HaveCount(6);
        floatVariants.Should().OnlyContain(v =>
            v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
            v.FailureCode == "IMAGE_NONFINITE_INPUT");

        // 2-channel rejected
        contract.Variants
            .Where(v => v.Depth is "CV_8U" or "CV_16U" or "CV_16S" or "CV_32F" or "CV_64F" && v.Channels == 2)
            .Should().OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        // CV_8S / CV_32S rejected across all 4 channel counts
        contract.Variants
            .Where(v => v.Depth is "CV_8S" or "CV_32S")
            .Should().HaveCount(8)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../escape.png")]
    [InlineData("..\\escape.png")]
    [InlineData("sub/file.png")]
    [InlineData("sub\\file.png")]
    [InlineData("C:file.png")]
    [InlineData("a..b.png")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("bad\0name.png")]
    [InlineData("bad\nname.png")]
    public void TryValidateFileName_ShouldRejectTraversalAndInvalidNames(string fileName)
    {
        ImageSaveCore.TryValidateFileName(fileName, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("sample.png")]
    [InlineData("NG_{yyyyMMdd_HHmmss}_{Guid}.jpg")]
    [InlineData("frame_001.tiff")]
    public void TryValidateFileName_ShouldAcceptCleanFileNames(string fileName)
    {
        ImageSaveCore.TryValidateFileName(fileName, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryParseParameters_ShouldPreferExplicitCanonicalAndFallbackToLegacy()
    {
        var opFallback = new Operator("test", OperatorType.ImageSave, 0, 0);
        opFallback.AddParameter(TestHelpers.CreateParameter("Directory", "C:\\ClearVision\\NG_Images", "string"));
        opFallback.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", ImageSaveCore.DefaultFileNameTemplate, "string"));
        opFallback.AddParameter(TestHelpers.CreateParameter("Quality", 90, "int"));
        opFallback.AddParameter(TestHelpers.CreateParameter("FolderPath", "/tmp/legacy-dir", "string"));
        opFallback.AddParameter(TestHelpers.CreateParameter("FileName", "legacy.tif", "string"));
        opFallback.AddParameter(TestHelpers.CreateParameter("JpegQuality", 77, "int"));

        ImageSaveCore.TryParseParameters(opFallback, out var parsed, out var error).Should().BeTrue(error);
        parsed.Directory.Should().Be("/tmp/legacy-dir");
        parsed.FileNameTemplate.Should().Be("legacy.tif");
        parsed.Format.Should().Be("tiff");
        parsed.Extension.Should().Be(".tiff");
        parsed.Quality.Should().Be(77);

        var opExplicit = new Operator("test", OperatorType.ImageSave, 0, 0);
        var dirParam = new Parameter(Guid.NewGuid(), "Directory", "Directory", "", "string", "C:\\ClearVision\\NG_Images");
        dirParam.SetValue("/tmp/canonical-dir");
        opExplicit.AddParameter(dirParam);
        opExplicit.AddParameter(TestHelpers.CreateParameter("FolderPath", "/tmp/legacy-dir", "string"));

        var qualParam = new Parameter(Guid.NewGuid(), "Quality", "Quality", "", "int", 90);
        qualParam.SetValue(65);
        opExplicit.AddParameter(qualParam);
        opExplicit.AddParameter(TestHelpers.CreateParameter("JpegQuality", 77, "int"));

        ImageSaveCore.TryParseParameters(opExplicit, out var explicitParsed, out error).Should().BeTrue(error);
        explicitParsed.Directory.Should().Be("/tmp/canonical-dir");
        explicitParsed.Quality.Should().Be(65);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("90.5")]
    [InlineData("1,000")]
    [InlineData("   ")]
    public void TryParseParameters_ShouldRejectInvalidQuality(string rawQuality)
    {
        var op = new Operator("test", OperatorType.ImageSave, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Directory", "/tmp/out", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "ok.jpg", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Quality", rawQuality, "string"));

        ImageSaveCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("yes")]
    [InlineData("2")]
    public void TryParseParameters_ShouldRejectInvalidOverwriteBool(string rawBool)
    {
        var op = new Operator("test", OperatorType.ImageSave, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Directory", "/tmp/out", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "ok.png", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Overwrite", rawBool, "string"));

        ImageSaveCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("gif")]
    [InlineData("webp")]
    [InlineData("raw")]
    public void TryParseParameters_ShouldRejectUnsupportedFormat(string format)
    {
        var op = new Operator("test", OperatorType.ImageSave, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Directory", "/tmp/out", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "ok.png", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Format", format, "string"));

        ImageSaveCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ResolveUniqueOutputPath_ShouldAppendSequentialSuffixWhenOverwriteDisabled()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cv-image-save-core-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var basePath = Path.Combine(tempDir, "shot.png");
            File.WriteAllText(basePath, "a");
            File.WriteAllText(Path.Combine(tempDir, "shot_001.png"), "b");

            ImageSaveCore.ResolveUniqueOutputPath(tempDir, "shot.png", overwrite: false, out var actualName, out var fullPath);
            actualName.Should().Be("shot_002.png");
            fullPath.Should().Be(Path.Combine(tempDir, "shot_002.png"));

            ImageSaveCore.ResolveUniqueOutputPath(tempDir, "shot.png", overwrite: true, out var overwriteName, out var overwritePath);
            overwriteName.Should().Be("shot.png");
            overwritePath.Should().Be(basePath);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Theory]
    [InlineData("png", "CV_8U", 3, false, false)]
    [InlineData("png", "CV_16U", 3, false, false)]
    [InlineData("png", "CV_16S", 3, false, true)]
    [InlineData("png", "CV_32F", 1, false, true)]
    [InlineData("png", "CV_64F", 4, false, true)]
    [InlineData("tiff", "CV_8U", 3, false, false)]
    [InlineData("tiff", "CV_16U", 4, false, false)]
    [InlineData("tif", "CV_32F", 3, false, false)]
    [InlineData("tiff", "CV_16S", 3, false, true)]
    [InlineData("tiff", "CV_64F", 3, false, true)]
    [InlineData("jpg", "CV_8U", 1, false, false)]
    [InlineData("jpg", "CV_8U", 3, false, false)]
    [InlineData("jpeg", "CV_8U", 4, true, false)]
    [InlineData("jpg", "CV_16U", 4, true, true)]
    [InlineData("jpg", "CV_16S", 3, false, true)]
    [InlineData("jpg", "CV_32F", 3, false, true)]
    [InlineData("jpg", "CV_64F", 4, true, true)]
    [InlineData("bmp", "CV_8U", 4, false, false)]
    [InlineData("bmp", "CV_16U", 3, false, true)]
    [InlineData("bmp", "CV_32F", 1, false, true)]
    public void BuildEncodingPlan_ShouldMatchFormatNativeCapabilities(
        string format,
        string depth,
        int channels,
        bool expectedDropAlpha,
        bool expectedConvertTo8Bit)
    {
        var plan = ImageSaveCore.BuildEncodingPlan(format, depth, channels);
        plan.DropAlphaToBgr.Should().Be(expectedDropAlpha);
        plan.ConvertTo8Bit.Should().Be(expectedConvertTo8Bit);
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCasePreserveExtrasAndRejectDuplicates()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "mock-image",
            ["ExtraParam"] = 42
        };

        ImageSaveCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
        inputs["ExtraParam"].Should().Be(42);

        var conflict = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };

        ImageSaveCore.TryNormalizeInputPorts(conflict, out error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-1, 10)]
    [InlineData(32769, 10)]
    [InlineData(10, 32769)]
    public void TryValidateDimensions_ShouldRejectInvalidSizes(int width, int height)
    {
        ImageSaveCore.TryValidateDimensions(width, height, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ExpandFileNameTemplate_ShouldFormatTimestampAndSharedGuid()
    {
        var ts = new DateTime(2026, 12, 22, 10, 15, 30);
        var rendered = ImageSaveCore.ExpandFileNameTemplate(
            "NG_{timestamp}_{date}_{time}_{year}{month}{day}_{Guid}_{guid}.png",
            ts,
            "0123456789abcdef0123456789abcdef");

        rendered.Should().Be(
            "NG_20261222_101530_20261222_101530_20261222_0123456789abcdef0123456789abcdef_0123456789abcdef0123456789abcdef.png");
    }

    [Fact]
    public void TryResolveContainedPath_WithFilesystemRootDirectory_ShouldSucceedWithoutDoublingSeparator()
    {
        var rootDir = Path.GetPathRoot(Path.GetTempPath())!;
        var ok = ImageSaveCore.TryResolveContainedPath(rootDir, "root_capture.png", out var fullPath, out var error);

        ok.Should().BeTrue(error);
        error.Should().BeEmpty();
        fullPath.Should().Be(Path.Combine(rootDir, "root_capture.png"));
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("D:\\", "D:\\")]
    [InlineData("C:/", "C:/")]
    public void EnsureSingleTrailingDirectorySeparator_WithRootPaths_ShouldNotDoubleSeparator(string input, string expectedPrefix)
    {
        var result = ImageSaveCore.EnsureSingleTrailingDirectorySeparator(input);
        result.Should().Be(expectedPrefix);
    }

    [Fact]
    public void TryResolveUniqueOutputPath_WithPositiveStartCounter_ShouldAdvanceMonotonicallyAndEnforceLimit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"imagesave_core_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var ok = ImageSaveCore.TryResolveUniqueOutputPath(
                tempDir,
                "frame.png",
                overwrite: false,
                startCounter: 1,
                out var fileName,
                out var fullPath,
                out var nextCounter,
                out var error);

            ok.Should().BeTrue(error);
            fileName.Should().Be("frame_001.png");
            fullPath.Should().Be(Path.Combine(tempDir, "frame_001.png"));
            nextCounter.Should().Be(2);

            var exhausted = ImageSaveCore.TryResolveUniqueOutputPath(
                tempDir,
                "frame.png",
                overwrite: false,
                startCounter: ImageSaveCore.MaxUniqueOutputAttempts + 1,
                out _,
                out _,
                out _,
                out var exhaustedError);

            exhausted.Should().BeFalse();
            exhaustedError.Should().Contain("attempts");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
