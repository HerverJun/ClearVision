using System.Text.RegularExpressions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageSaveOperatorTests
{
    private readonly ImageSaveOperator _operator;

    public ImageSaveOperatorTests()
    {
        _operator = new ImageSaveOperator(Substitute.For<ILogger<ImageSaveOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeImageSave()
    {
        _operator.OperatorType.Should().Be(OperatorType.ImageSave);
    }

    [Fact]
    public void ValidateParameters_WithMetadataParameterNames_ShouldBeValid()
    {
        var outputDir = CreateOutputDirectory();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "sample_{timestamp}.jpg", "string"));
            op.AddParameter(TestHelpers.CreateParameter("Quality", 88, "int"));

            _operator.ValidateParameters(op).IsValid.Should().BeTrue();
        }
        finally
        {
            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithMetadataParameterNames_ShouldSaveImageAndExposeSuccessKeys()
    {
        var outputDir = CreateOutputDirectory();
        var image = TestHelpers.CreateTestImage();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "sample_{timestamp}_{Guid}.jpg", "string"));
            op.AddParameter(TestHelpers.CreateParameter("Quality", 88, "int"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().NotBeNull();
            result.OutputData!["IsSuccess"].Should().Be(true);
            result.OutputData["Success"].Should().Be(true);

            var filePath = result.OutputData["FilePath"].Should().BeOfType<string>().Subject;
            File.Exists(filePath).Should().BeTrue();
            Path.GetExtension(filePath).Should().Be(".jpg");
            Path.GetFileName(filePath).Should().NotContain("{Guid}");
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenFileNameTemplateIsMissing_ShouldUseExecutableMetadataDefault()
    {
        var outputDir = CreateOutputDirectory();
        var image = TestHelpers.CreateTestImage();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            Path.GetFileName(filePath).Should().MatchRegex(
                @"^NG_\d{8}_\d{6}_[0-9a-f]{32}\.jpg$");
            File.Exists(filePath).Should().BeTrue();
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task PendingDirectory_ShouldFailValidationAndExecuteBeforeWriting()
    {
        var image = TestHelpers.CreateTestImage();
        var op = new Operator("test", OperatorType.ImageSave, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Directory", "<pending-output-directory>", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "pending-guard.jpg", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        if (image.RefCount > 0)
        {
            image.Release();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLegacyParameterNames_ShouldAlsoSaveImage()
    {
        var outputDir = CreateOutputDirectory();
        var image = TestHelpers.CreateTestImage();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("FolderPath", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileName", "legacy_{timestamp}.bmp", "string"));
            op.AddParameter(TestHelpers.CreateParameter("Format", "bmp", "string"));
            op.AddParameter(TestHelpers.CreateParameter("JpegQuality", 95, "int"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue();
            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            File.Exists(filePath).Should().BeTrue();
            Path.GetExtension(filePath).Should().Be(".bmp");
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithInjectedMetadataDefaultsAndLegacyValues_ShouldPreferLegacyConfiguration()
    {
        var outputDir = CreateOutputDirectory();
        var image = TestHelpers.CreateTestImage();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);

            // Simulate migrated nodes where new metadata parameters were injected with defaults.
            op.AddParameter(TestHelpers.CreateParameter("Directory", "C:\\ClearVision\\NG_Images", "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "NG_{yyyyMMdd_HHmmss}_{Guid}.jpg", "string"));
            op.AddParameter(TestHelpers.CreateParameter("Quality", 90, "int"));

            // Existing legacy configuration should still win until the user explicitly edits the new fields.
            op.AddParameter(TestHelpers.CreateParameter("FolderPath", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileName", "legacy_{Guid}_{guid}.jpg", "string"));
            op.AddParameter(TestHelpers.CreateParameter("JpegQuality", 81, "int"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue();

            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            Path.GetDirectoryName(filePath).Should().Be(outputDir);

            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var match = Regex.Match(fileName, @"^legacy_([0-9a-f]{32})_([0-9a-f]{32})$");
            match.Success.Should().BeTrue();
            match.Groups[1].Value.Should().Be(match.Groups[2].Value);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenMetadataTemplateExplicitWithoutExtension_ShouldNotInheritLegacyExtension()
    {
        var outputDir = CreateOutputDirectory();
        var image = TestHelpers.CreateTestImage();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);

            op.AddParameter(TestHelpers.CreateParameter("Directory", "C:\\ClearVision\\NG_Images", "string"));
            var metadataTemplate = new Parameter(
                Guid.NewGuid(),
                "FileNameTemplate",
                "FileNameTemplate",
                string.Empty,
                "string",
                "NG_{yyyyMMdd_HHmmss}_{Guid}.jpg");
            metadataTemplate.SetValue("explicit_metadata_name");
            op.AddParameter(metadataTemplate);

            op.AddParameter(TestHelpers.CreateParameter("FolderPath", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileName", "legacy_name.bmp", "string"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue();

            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            Path.GetDirectoryName(filePath).Should().Be(outputDir);
            Path.GetFileNameWithoutExtension(filePath).Should().Be("explicit_metadata_name");
            Path.GetExtension(filePath).Should().Be(".png");
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public void ValidateParameters_WithPathTraversalFileName_ShouldBeInvalid()
    {
        var outputDir = CreateOutputDirectory();
        var op = new Operator("test", OperatorType.ImageSave, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
        op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "..\\escape.png", "string"));

        var validation = _operator.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(error => error.Contains("FileName", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WithPathTraversalFileName_ShouldFailWithoutWritingOutsideDirectory()
    {
        var outputDir = CreateOutputDirectory();
        var parentDir = Directory.GetParent(outputDir)!.FullName;
        var escapedPath = Path.Combine(parentDir, "escape.png");
        var image = TestHelpers.CreateTestImage();

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "..\\escape.png", "string"));

            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeFalse();
            File.Exists(escapedPath).Should().BeFalse();
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            if (File.Exists(escapedPath))
            {
                File.Delete(escapedPath);
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_With16BitPngAndTiff_ShouldPreserve16BitDepth()
    {
        var outputDir = CreateOutputDirectory();
        using var mat = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_16UC3, new OpenCvSharp.Scalar(1000, 20000, 50000));
        var image = new ImageWrapper(mat.Clone());

        try
        {
            foreach (var ext in new[] { "png", "tiff" })
            {
                var op = new Operator("test", OperatorType.ImageSave, 0, 0);
                op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
                op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", $"depth16.{ext}", "string"));

                image.AddRef();
                var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

                result.IsSuccess.Should().BeTrue(result.ErrorMessage);
                var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
                File.Exists(filePath).Should().BeTrue();
                using var decoded = OpenCvSharp.Cv2.ImRead(filePath, OpenCvSharp.ImreadModes.Unchanged);
                decoded.Empty().Should().BeFalse();
                decoded.Depth().Should().Be(OpenCvSharp.MatType.CV_16U);
            }
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Theory]
    [InlineData("jpg", "CV_8UC4")]
    [InlineData("jpg", "CV_16UC3")]
    [InlineData("jpg", "CV_16SC3")]
    [InlineData("jpg", "CV_32FC3")]
    [InlineData("jpg", "CV_64FC4")]
    [InlineData("bmp", "CV_16UC3")]
    [InlineData("bmp", "CV_16SC3")]
    [InlineData("bmp", "CV_32FC3")]
    [InlineData("bmp", "CV_64FC3")]
    [InlineData("png", "CV_16SC3")]
    [InlineData("png", "CV_64FC4")]
    [InlineData("tiff", "CV_16SC3")]
    [InlineData("tiff", "CV_64FC3")]
    public async Task ExecuteAsync_WithUnsupportedFormatDepthOrAlpha_ShouldSafelyEncode(string ext, string matTypeName)
    {
        var matType = matTypeName switch
        {
            "CV_8UC4" => OpenCvSharp.MatType.CV_8UC4,
            "CV_16UC3" => OpenCvSharp.MatType.CV_16UC3,
            "CV_16SC3" => OpenCvSharp.MatType.CV_16SC3,
            "CV_32FC3" => OpenCvSharp.MatType.CV_32FC3,
            "CV_64FC3" => OpenCvSharp.MatType.CV_64FC3,
            "CV_64FC4" => OpenCvSharp.MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName))
        };
        var outputDir = CreateOutputDirectory();
        using var mat = new OpenCvSharp.Mat(12, 12, matType, new OpenCvSharp.Scalar(10, 20, 30, 255));
        using var patch = new OpenCvSharp.Mat(mat, new OpenCvSharp.Rect(0, 0, 4, 4));
        patch.SetTo(new OpenCvSharp.Scalar(100, 120, 140, 255));
        var image = new ImageWrapper(mat.Clone());

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", $"safe_{ext}_{matTypeName}.{ext}", "string"));

            image.AddRef();
            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            File.Exists(filePath).Should().BeTrue();
            new FileInfo(filePath).Length.Should().BeGreaterThan(0);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithExtreme64FValues_ShouldSafelyEncodeWithoutOverflow()
    {
        var outputDir = CreateOutputDirectory();
        using var mat = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_64FC3, new OpenCvSharp.Scalar(0, 0, 0));
        mat.Set(0, 0, new OpenCvSharp.Vec3d(-double.MaxValue * 0.8, 0, double.MaxValue * 0.8));
        mat.Set(1, 1, new OpenCvSharp.Vec3d(double.MaxValue * 0.8, 100, -double.MaxValue * 0.8));
        var image = new ImageWrapper(mat.Clone());

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "extreme64f.jpg", "string"));

            image.AddRef();
            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            File.Exists(filePath).Should().BeTrue();
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNaNInput_ShouldFailByContract()
    {
        var outputDir = CreateOutputDirectory();
        using var mat = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_32FC1, new OpenCvSharp.Scalar(1.0f));
        mat.Set(2, 2, float.NaN);
        var image = new ImageWrapper(mat.Clone());

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "nan.png", "string"));

            image.AddRef();
            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithCv32SOrTwoChannel_ShouldFailByContract()
    {
        var outputDir = CreateOutputDirectory();
        using var mat32s = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_32SC1, new OpenCvSharp.Scalar(10));
        using var mat2ch = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_8UC2, new OpenCvSharp.Scalar(10, 20));
        var img32s = new ImageWrapper(mat32s.Clone());
        var img2ch = new ImageWrapper(mat2ch.Clone());

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "reject.png", "string"));

            img32s.AddRef();
            var res32s = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img32s));
            res32s.IsSuccess.Should().BeFalse();
            res32s.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

            img2ch.AddRef();
            var res2ch = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(img2ch));
            res2ch.IsSuccess.Should().BeFalse();
            res2ch.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }
        finally
        {
            if (img32s.RefCount > 0)
            {
                img32s.Release();
            }

            if (img2ch.RefCount > 0)
            {
                img2ch.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithMultiChannelFloatDifferentRanges_ShouldPreserveChannelRatios()
    {
        var outputDir = CreateOutputDirectory();
        using var mat = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_32FC3, new OpenCvSharp.Scalar(0.0, 0.0, 0.0));
        // B channel spans [0, 1], R channel spans [0, 100]; global range scaling must keep B weak (~3) rather than stretching B to 255.
        mat.Set(0, 0, new OpenCvSharp.Vec3f(1.0f, 50.0f, 100.0f));
        var image = new ImageWrapper(mat.Clone());

        try
        {
            var op = new Operator("test", OperatorType.ImageSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Directory", outputDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("FileNameTemplate", "ratio_preserve.png", "string"));

            image.AddRef();
            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var filePath = result.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            using var saved = OpenCvSharp.Cv2.ImRead(filePath, OpenCvSharp.ImreadModes.Unchanged);
            saved.Type().Should().Be(OpenCvSharp.MatType.CV_8UC3);
            var px = saved.At<OpenCvSharp.Vec3b>(0, 0);
            px.Item0.Should().BeLessThan(10);
            px.Item1.Should().BeInRange(120, 135);
            px.Item2.Should().Be(255);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            SafeDeleteDirectory(outputDir);
        }
    }

    private static string CreateOutputDirectory()
    {
        return Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "test_results",
            "image-save-tests",
            Guid.NewGuid().ToString("N")));
    }

    private static void SafeDeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }
}
