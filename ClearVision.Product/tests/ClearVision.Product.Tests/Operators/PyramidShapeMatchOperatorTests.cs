using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PyramidShapeMatchOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_TemplateMode_ShouldMatchOnlineAndOfflineTemplates()
    {
        using var template = CreateLShapeTemplate(80, 80);
        using var scene = new Mat(220, 260, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(scene, new Rect(90, 70, template.Width, template.Height)))
            template.CopyTo(roi);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var onlineOp = CreateOperator(
            ("MatchMode", "Template", "enum"),
            ("AngleRange", 0, "int"),
            ("PyramidLevels", 2, "int"),
            ("WeakThreshold", 20.0, "double"),
            ("StrongThreshold", 40.0, "double"),
            ("MinScore", 70.0, "double"));

        var onlineResult = await sut.ExecuteAsync(onlineOp, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(template.Clone())
        });

        try
        {
            Assert.True(onlineResult.IsSuccess, onlineResult.ErrorMessage);
            Assert.True((bool)onlineResult.OutputData!["IsMatch"]);
            Assert.True(Convert.ToDouble(onlineResult.OutputData["Score"]) >= 70.0);
            Assert.Equal("Template", onlineResult.OutputData["MatchMode"]);
        }
        finally
        {
            ReleaseOutputImages(onlineResult.OutputData);
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-pyr-tmpl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var templatePath = Path.Combine(tempDir, "tmpl.png");
        try
        {
            Cv2.ImWrite(templatePath, template);
            var fileOp = CreateOperator(
                ("MatchMode", "Template", "enum"),
                ("TemplatePath", templatePath, "file"),
                ("AngleRange", 0, "int"),
                ("PyramidLevels", 2, "int"),
                ("WeakThreshold", 20.0, "double"),
                ("StrongThreshold", 40.0, "double"),
                ("MinScore", 70.0, "double"));

            var fileResult = await sut.ExecuteAsync(fileOp, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(scene.Clone())
            });
            try
            {
                Assert.True(fileResult.IsSuccess, fileResult.ErrorMessage);
                Assert.True((bool)fileResult.OutputData!["IsMatch"]);
            }
            finally
            {
                ReleaseOutputImages(fileResult.OutputData);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ShapeDescriptorMode_PreFilterAreaFalse_ShouldMatchScaledTargetRejectedWhenTrue()
    {
        using var template = CreateLShapeTemplate(96, 96);
        using var scaled = new Mat();
        Cv2.Resize(template, scaled, new Size(), 1.5, 1.5, InterpolationFlags.Linear);

        using var scene = new Mat(280, 320, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(scene, new Rect(80, 60, scaled.Width, scaled.Height)))
            scaled.CopyTo(roi);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var strictAreaOp = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("PreFilterArea", true, "bool"),
            ("AreaTolerance", 0.05, "double"),
            ("MinScore", 60.0, "double"));

        var rejectedResult = await sut.ExecuteAsync(strictAreaOp, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(template.Clone())
        });
        try
        {
            Assert.True(rejectedResult.IsSuccess, rejectedResult.ErrorMessage);
            Assert.False((bool)rejectedResult.OutputData!["IsMatch"]);
        }
        finally
        {
            ReleaseOutputImages(rejectedResult.OutputData);
        }

        var unFilteredOp = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("PreFilterArea", false, "bool"),
            ("AreaTolerance", 0.05, "double"),
            ("MinScore", 60.0, "double"));

        var matchedResult = await sut.ExecuteAsync(unFilteredOp, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(template.Clone())
        });
        try
        {
            Assert.True(matchedResult.IsSuccess, matchedResult.ErrorMessage);
            Assert.True((bool)matchedResult.OutputData!["IsMatch"]);
            var matches = Assert.IsType<List<Dictionary<string, object>>>(matchedResult.OutputData["Matches"]);
            Assert.NotEmpty(matches);
            var estimatedScale = Convert.ToDouble(matches[0]["Scale"]);
            Assert.InRange(estimatedScale, 1.30, 1.70);
        }
        finally
        {
            ReleaseOutputImages(matchedResult.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_TemplateMode_SmallTemplateWithHighPyramidLevels_ShouldAutoFallbackEffectiveLevels()
    {
        using var smallTemplate = new Mat(20, 20, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(smallTemplate, new Rect(3, 3, 14, 14), Scalar.White, 2);
        Cv2.Line(smallTemplate, new Point(3, 10), new Point(16, 10), Scalar.White, 2);

        using var scene = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(scene, new Rect(48, 52, smallTemplate.Width, smallTemplate.Height)))
            smallTemplate.CopyTo(roi);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var op = CreateOperator(
            ("MatchMode", "Template", "enum"),
            ("PyramidLevels", 5, "int"),
            ("AngleRange", 0, "int"),
            ("WeakThreshold", 15.0, "double"),
            ("StrongThreshold", 30.0, "double"),
            ("NumFeatures", 50, "int"),
            ("SpreadT", 2, "int"),
            ("MinScore", 60.0, "double"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(smallTemplate.Clone())
        });
        try
        {
            Assert.True(result.IsSuccess, result.ErrorMessage);
            var config = Assert.IsType<Dictionary<string, object>>(result.OutputData!["MatcherConfig"]);
            var effectiveLevels = Assert.IsType<int>(config["PyramidLevels"]);
            Assert.InRange(effectiveLevels, 1, 2);
            Assert.True((bool)result.OutputData["IsMatch"]);
        }
        finally
        {
            ReleaseOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ParameterChange_ShouldRefreshMatcherCache_AndHonorCancellationToken()
    {
        using var template = CreateLShapeTemplate(72, 72);
        using var scene = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(scene, new Rect(40, 40, template.Width, template.Height)))
            template.CopyTo(roi);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var op1 = CreateOperator(("MatchMode", "Template", "enum"), ("AngleRange", 15, "int"), ("AngleStep", 5, "int"), ("SpreadT", 4, "int"));
        var op2 = CreateOperator(("MatchMode", "Template", "enum"), ("AngleRange", 15, "int"), ("AngleStep", 5, "int"), ("SpreadT", 6, "int"));

        var res1 = await sut.ExecuteAsync(op1, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(template.Clone())
        });
        ReleaseOutputImages(res1.OutputData);
        Assert.Equal(1, sut.CachedMatcherCount);

        var res1Repeat = await sut.ExecuteAsync(op1, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(template.Clone())
        });
        ReleaseOutputImages(res1Repeat.OutputData);
        Assert.Equal(1, sut.CachedMatcherCount);

        var res2 = await sut.ExecuteAsync(op2, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene.Clone()),
            ["Template"] = new ImageWrapper(template.Clone())
        });
        ReleaseOutputImages(res2.OutputData);
        Assert.Equal(2, sut.CachedMatcherCount);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(op1, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(scene.Clone()),
                ["Template"] = new ImageWrapper(template.Clone())
            }, cts.Token));
    }

    [Fact]
    public async Task ExecuteAsync_WhenTemplateBmpOverwrittenWithSameSizeAndTimestamp_ShouldRefreshCacheByContentHash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-pyr-bmp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var bmpPath = Path.Combine(tempDir, "same_size.bmp");
        try
        {
            using var lTemplate = CreateLShapeTemplate(80, 80);
            using var circleTemplate = new Mat(80, 80, MatType.CV_8UC3, Scalar.Black);
            Cv2.Circle(circleTemplate, new Point(40, 40), 26, Scalar.White, -1);

            using var circleScene = new Mat(200, 220, MatType.CV_8UC3, Scalar.Black);
            using (var roi = new Mat(circleScene, new Rect(70, 60, 80, 80)))
                circleTemplate.CopyTo(roi);

            Cv2.ImWrite(bmpPath, lTemplate);
            var frozenTimeUtc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(bmpPath, frozenTimeUtc);
            var firstLength = new FileInfo(bmpPath).Length;

            using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
            var op = CreateOperator(
                ("MatchMode", "ShapeDescriptor", "enum"),
                ("DescriptorTypes", "Hu+Fourier", "enum"),
                ("TemplatePath", bmpPath, "file"),
                ("MinScore", 85.0, "double"));

            var firstRun = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(circleScene.Clone())
            });
            try
            {
                Assert.True(firstRun.IsSuccess, firstRun.ErrorMessage);
                Assert.False((bool)firstRun.OutputData!["IsMatch"]);
            }
            finally
            {
                ReleaseOutputImages(firstRun.OutputData);
            }

            // 原地覆写相同分辨率未压缩 BMP，并强制锁死完全相同的字节长度与 LastWriteTimeUtc
            Cv2.ImWrite(bmpPath, circleTemplate);
            File.SetLastWriteTimeUtc(bmpPath, frozenTimeUtc);
            Assert.Equal(firstLength, new FileInfo(bmpPath).Length);
            Assert.Equal(frozenTimeUtc, File.GetLastWriteTimeUtc(bmpPath));

            var secondRun = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(circleScene.Clone())
            });
            try
            {
                Assert.True(secondRun.IsSuccess, secondRun.ErrorMessage);
                Assert.True((bool)secondRun.OutputData!["IsMatch"]);
                Assert.Equal(2, sut.CachedMatcherCount);
            }
            finally
            {
                ReleaseOutputImages(secondRun.OutputData);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_16SC3And64FC3JointQuantization_ShouldMatchInTemplateAndShapeDescriptorModes()
    {
        using var template8 = CreateLShapeTemplate(80, 80);
        using var scene8 = new Mat(220, 260, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(scene8, new Rect(90, 70, template8.Width, template8.Height)))
            template8.CopyTo(roi);

        using var template16S = new Mat();
        using var scene16S = new Mat();
        template8.ConvertTo(template16S, MatType.CV_16SC3, 10.0, -500.0);
        scene8.ConvertTo(scene16S, MatType.CV_16SC3, 10.0, -500.0);

        using var template64F = new Mat();
        using var scene64F = new Mat();
        template8.ConvertTo(template64F, MatType.CV_64FC3, 1.0 / 255.0, 0.0);
        scene8.ConvertTo(scene64F, MatType.CV_64FC3, 1.0 / 255.0, 0.0);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);

        var tmplOp = CreateOperator(
            ("MatchMode", "Template", "enum"),
            ("AngleRange", 0, "int"),
            ("PyramidLevels", 2, "int"),
            ("WeakThreshold", 20.0, "double"),
            ("StrongThreshold", 40.0, "double"),
            ("MinScore", 70.0, "double"));

        var res16S = await sut.ExecuteAsync(tmplOp, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene16S.Clone()),
            ["Template"] = new ImageWrapper(template16S.Clone())
        });
        try
        {
            Assert.True(res16S.IsSuccess, res16S.ErrorMessage);
            Assert.True((bool)res16S.OutputData!["IsMatch"]);
        }
        finally
        {
            ReleaseOutputImages(res16S.OutputData);
        }

        var descOp = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("DescriptorTypes", "Hu+Fourier", "enum"),
            ("MinScore", 70.0, "double"));

        var res64F = await sut.ExecuteAsync(descOp, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene64F.Clone()),
            ["Template"] = new ImageWrapper(template64F.Clone())
        });
        try
        {
            Assert.True(res64F.IsSuccess, res64F.ErrorMessage);
            Assert.True((bool)res64F.OutputData!["IsMatch"]);
        }
        finally
        {
            ReleaseOutputImages(res64F.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRejectNonFiniteFloatAndUnsupportedDepthOrChannels()
    {
        using var validTmpl = CreateLShapeTemplate(64, 64);
        using var nanScene = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0));
        nanScene.Set(10, 10, float.NaN);

        using var infScene64 = new Mat(64, 64, MatType.CV_64FC1, Scalar.All(0));
        infScene64.Set(10, 10, double.PositiveInfinity);

        using var ch2Scene = new Mat(64, 64, MatType.CV_8UC2, Scalar.All(0));
        using var s8Scene = new Mat(64, 64, MatType.CV_8SC1, Scalar.All(0));
        using var s32Scene = new Mat(64, 64, MatType.CV_32SC1, Scalar.All(0));

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var op = CreateOperator(("MatchMode", "Template", "enum"));

        var cases = new (Mat Scene, string ExpectedCode)[]
        {
            (nanScene, "IMAGE_NONFINITE_INPUT"),
            (infScene64, "IMAGE_NONFINITE_INPUT"),
            (ch2Scene, "IMAGE_CHANNELS_UNSUPPORTED"),
            (s8Scene, "IMAGE_DEPTH_UNSUPPORTED"),
            (s32Scene, "IMAGE_DEPTH_UNSUPPORTED")
        };

        foreach (var (scene, expectedCode) in cases)
        {
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(scene.Clone()),
                ["Template"] = new ImageWrapper(validTmpl.Clone())
            });
            try
            {
                Assert.False(result.IsSuccess);
                Assert.Contains(expectedCode, result.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
            }
            finally
            {
                ReleaseOutputImages(result.OutputData);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithInjectedParameterKeysAndSpatialContext_ShouldSucceed()
    {
        using var template = CreateLShapeTemplate(80, 80);
        using var scene = new Mat(200, 220, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(scene, new Rect(60, 50, template.Width, template.Height)))
            template.CopyTo(roi);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var op = CreateOperator(
            ("MatchMode", "Template", "enum"),
            ("AngleRange", 0, "int"),
            ("PyramidLevels", 2, "int"),
            ("MinScore", 70.0, "double"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image"] = new ImageWrapper(scene.Clone()),
            ["template"] = new ImageWrapper(template.Clone()),
            ["MinScore"] = 70.0,
            ["MatchMode"] = "Template",
            ["__spatial_context__"] = new Dictionary<string, object> { ["Origin"] = "FlowExecutionService" }
        });
        try
        {
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.True((bool)result.OutputData!["IsMatch"]);
        }
        finally
        {
            ReleaseOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WideCanvasOver18000Px_ShouldDrawSafelyWithoutOverflow()
    {
        using var template = CreateLShapeTemplate(80, 80);
        using var wideScene = new Mat(200, 18500, MatType.CV_8UC1, Scalar.Black);
        using var templateGray = new Mat();
        Cv2.CvtColor(template, templateGray, ColorConversionCodes.BGR2GRAY);
        using (var roi = new Mat(wideScene, new Rect(18200, 60, templateGray.Width, templateGray.Height)))
            templateGray.CopyTo(roi);

        using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var op = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("MinScore", 70.0, "double"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(wideScene.Clone()),
            ["Template"] = new ImageWrapper(templateGray.Clone())
        });
        try
        {
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.True((bool)result.OutputData!["IsMatch"]);
            Assert.True(Convert.ToInt32(result.OutputData["X"]) > 18000);
        }
        finally
        {
            ReleaseOutputImages(result.OutputData);
        }
    }

    private static Mat CreateLShapeTemplate(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        var poly = new[]
        {
            new Point(12, 12),
            new Point(36, 12),
            new Point(36, height - 34),
            new Point(width - 14, height - 34),
            new Point(width - 14, height - 12),
            new Point(12, height - 12)
        };
        Cv2.FillPoly(mat, new[] { poly }, Scalar.White);
        return mat;
    }

    private static Operator CreateOperator(params (string Name, object Value, string DataType)[] parameters)
    {
        var op = new Operator("pyr-e2e", OperatorType.PyramidShapeMatch, 0, 0);
        foreach (var (name, value, dataType) in parameters)
            op.AddParameter(TestHelpers.CreateParameter(name, value, dataType));
        return op;
    }

    private static void ReleaseOutputImages(Dictionary<string, object>? outputData)
    {
        if (outputData == null)
            return;
        foreach (var wrapper in outputData.Values.OfType<ImageWrapper>())
            wrapper.Release();
    }

    [Fact]
    public async Task ExecuteAsync_Offline16BitPngTemplateWithNarrowDynamicRange_ShouldPreserveDepthAndMatchScene()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"pyr_offline_16u_{Guid.NewGuid():N}.png");
        try
        {
            using var tmpl8 = CreateLShapeTemplate(80, 80);
            using var tmplGray8 = new Mat();
            Cv2.CvtColor(tmpl8, tmplGray8, ColorConversionCodes.BGR2GRAY);

            // Map 0 -> 1000 and 255 -> 1100 in CV_16UC1 (would collapse to <0.4 LSB in 8-bit if decoded with ImreadModes.Color)
            using var tmpl16 = new Mat();
            tmplGray8.ConvertTo(tmpl16, MatType.CV_16UC1, 100.0 / 255.0, 1000.0);
            Cv2.ImWrite(tempPath, tmpl16);

            using var scene16 = new Mat(220, 260, MatType.CV_16UC1, new Scalar(1000));
            using (var roi = new Mat(scene16, new Rect(90, 70, 80, 80)))
            {
                tmpl16.CopyTo(roi);
            }

            using var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
            var op = CreateOperator(
                ("TemplatePath", tempPath, "file"),
                ("MatchMode", "Template", "enum"),
                ("MinScore", 75.0, "double"),
                ("AngleRange", 0, "int"),
                ("PyramidLevels", 2, "int"));

            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(scene16.Clone())
            });
            try
            {
                Assert.True(result.IsSuccess, result.ErrorMessage);
                Assert.True((bool)result.OutputData!["IsMatch"]);
            }
            finally
            {
                ReleaseOutputImages(result.OutputData);
            }

            var secondResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(scene16.Clone())
            });
            try
            {
                Assert.True(secondResult.IsSuccess, secondResult.ErrorMessage);
                Assert.True((bool)secondResult.OutputData!["IsMatch"]);
                Assert.Equal(1, sut.OfflineTemplateDecodeCount);
                Assert.Equal(1, sut.CachedOfflineTemplateCount);
            }
            finally
            {
                ReleaseOutputImages(secondResult.OutputData);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
