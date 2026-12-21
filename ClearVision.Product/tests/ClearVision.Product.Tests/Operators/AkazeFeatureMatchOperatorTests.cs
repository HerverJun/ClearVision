// AkazeFeatureMatchOperatorTests.cs
// AKAZE 特征匹配生产入口 ExecuteAsync 端到端测试（覆盖在线/离线模板优先级、OriginMode、多位深/BGRA、业务级 NG vs 硬失败闭环、取消透传与 ImageWrapper 引用计数安全）

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class AkazeFeatureMatchOperatorTests
{
    private readonly AkazeFeatureMatchOperator _sut = new(NullLogger<AkazeFeatureMatchOperator>.Instance);

    [Fact]
    public void OperatorType_ShouldBeAkazeFeatureMatch()
    {
        _sut.OperatorType.Should().Be(OperatorType.AkazeFeatureMatch);
    }

    [Fact]
    public async Task ExecuteAsync_OnlineTemplatePort_ShouldOverrideBrokenOfflineTemplatePath()
    {
        using var pair = CreateSyntheticTranslatedPair(offsetX: 76, offsetY: 88);
        var op = CreateConfiguredOperator(new Dictionary<string, object?>
        {
            ["TemplatePath"] = Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.png"),
            ["MinMatchCount"] = 6,
            ["MaxFeatures"] = 900
        });

        using var sceneWrapper = new ImageWrapper(pair.Scene.Clone());
        using var templateWrapper = new ImageWrapper(pair.Template.Clone());
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper,
            ["Template"] = templateWrapper
        };

        var result = await _sut.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["IsMatch"].Should().Be(true);
            var pos = (Position)result.OutputData["Position"];
            pos.X.Should().BeApproximately(76 + (pair.Template.Width / 2.0), 6.0);
            pos.Y.Should().BeApproximately(88 + (pair.Template.Height / 2.0), 6.0);
            AssertAllOutputsFiniteAndComplete(result.OutputData);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Theory]
    [InlineData("Center", 0.0, 0.0, 154.0, 152.0)]
    [InlineData("TopLeft", "NaN", "Infinity", 74.0, 92.0)]
    [InlineData("Custom", 35.0, 46.0, 109.0, 138.0)]
    public async Task ExecuteAsync_OriginModes_ShouldProjectAccurateReferenceCoordinates(
        string originMode,
        object originX,
        object originY,
        double expectedX,
        double expectedY)
    {
        using var pair = CreateSyntheticTranslatedPair(offsetX: 74, offsetY: 92);
        var op = CreateConfiguredOperator(new Dictionary<string, object?>
        {
            ["MinMatchCount"] = 6,
            ["MaxFeatures"] = 900,
            ["OriginMode"] = originMode,
            ["OriginX"] = originX,
            ["OriginY"] = originY
        });

        using var sceneWrapper = new ImageWrapper(pair.Scene.Clone());
        using var templateWrapper = new ImageWrapper(pair.Template.Clone());
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper,
            ["Template"] = templateWrapper
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["IsMatch"].Should().Be(true);
            var pos = (Position)result.OutputData["Position"];
            pos.X.Should().BeApproximately(expectedX, 6.0);
            pos.Y.Should().BeApproximately(expectedY, 6.0);
            ((double)result.OutputData["X"]).Should().Be(pos.X);
            ((double)result.OutputData["Y"]).Should().Be(pos.Y);
            AssertAllOutputsFiniteAndComplete(result.OutputData);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Theory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_8UC4")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16UC3")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_32FC4")]
    public async Task ExecuteAsync_MultiDepthAndBgraInputs_ShouldMatchAndEmitBgr8Visualization(string variant)
    {
        using var basePair = CreateSyntheticTranslatedPair(offsetX: 84, offsetY: 78);
        using var convertedScene = ConvertTestVariant(basePair.Scene, variant);
        using var convertedTemplate = ConvertTestVariant(basePair.Template, variant);

        var op = CreateConfiguredOperator(new Dictionary<string, object?>
        {
            ["MinMatchCount"] = 6,
            ["MaxFeatures"] = 900
        });

        using var sceneWrapper = new ImageWrapper(convertedScene.Clone());
        using var templateWrapper = new ImageWrapper(convertedTemplate.Clone());
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper,
            ["Template"] = templateWrapper
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["IsMatch"].Should().Be(true);

            var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImg.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
            outImg.MatReadOnly.Width.Should().Be(convertedScene.Width);
            outImg.MatReadOnly.Height.Should().Be(convertedScene.Height);

            var pos = (Position)result.OutputData["Position"];
            pos.X.Should().BeApproximately(84 + (basePair.Template.Width / 2.0), 7.0);
            pos.Y.Should().BeApproximately(78 + (basePair.Template.Height / 2.0), 7.0);
            AssertAllOutputsFiniteAndComplete(result.OutputData);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_SubnormalFloat32Inputs_ShouldQuantizeSafelyWithoutNaNOverflow()
    {
        using var basePair = CreateSyntheticTranslatedPair(offsetX: 80, offsetY: 84);
        using var subnormalScene = ConvertToSubnormalFloat32(basePair.Scene);
        using var subnormalTemplate = ConvertToSubnormalFloat32(basePair.Template);

        var op = CreateConfiguredOperator(new Dictionary<string, object?>
        {
            ["MinMatchCount"] = 6,
            ["MaxFeatures"] = 900
        });

        using var sceneWrapper = new ImageWrapper(subnormalScene.Clone());
        using var templateWrapper = new ImageWrapper(subnormalTemplate.Clone());
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper,
            ["Template"] = templateWrapper
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["IsMatch"].Should().Be(true);
            AssertAllOutputsFiniteAndComplete(result.OutputData);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_BlankImages_ShouldReturnBusinessNgWithFiniteMetrics()
    {
        var op = CreateConfiguredOperator(new Dictionary<string, object?>
        {
            ["MinMatchCount"] = 6
        });

        using var blankScene = new Mat(240, 320, MatType.CV_8UC3, new Scalar(180, 180, 180));
        using var pair = CreateSyntheticTranslatedPair(60, 60);
        using (var sw = new ImageWrapper(blankScene.Clone()))
        using (var tw = new ImageWrapper(pair.Template.Clone()))
        {
            var res = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = sw, ["Template"] = tw });
            try
            {
                res.IsSuccess.Should().BeTrue(res.ErrorMessage);
                res.OutputData!["IsMatch"].Should().Be(false);
                res.OutputData["Score"].Should().Be(0.0);
                AssertAllOutputsFiniteAndComplete(res.OutputData);
            }
            finally
            {
                DisposeOutputImages(res.OutputData);
            }
        }

        using var blankTemplate = new Mat(120, 160, MatType.CV_8UC1, new Scalar(200));
        using (var sw = new ImageWrapper(pair.Scene.Clone()))
        using (var tw = new ImageWrapper(blankTemplate.Clone()))
        {
            var res = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = sw, ["Template"] = tw });
            try
            {
                res.IsSuccess.Should().BeTrue(res.ErrorMessage);
                res.OutputData!["IsMatch"].Should().Be(false);
                res.OutputData["Score"].Should().Be(0.0);
                AssertAllOutputsFiniteAndComplete(res.OutputData);
            }
            finally
            {
                DisposeOutputImages(res.OutputData);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_MissingImage_CorruptedTemplatePath_UnsupportedDepth_OrNaNFloat_ShouldFailClosed()
    {
        var defaultOp = new Operator("akaze", OperatorType.AkazeFeatureMatch, 0, 0);

        var noImgResult = await _sut.ExecuteAsync(defaultOp, new Dictionary<string, object>());
        noImgResult.IsSuccess.Should().BeFalse();

        using var pair = CreateSyntheticTranslatedPair(60, 60);

        var missingPathOp = CreateConfiguredOperator(new Dictionary<string, object?>
        {
            ["TemplatePath"] = Path.Combine(Path.GetTempPath(), $"akaze_nonexistent_{Guid.NewGuid():N}.png")
        });
        using (var sw = new ImageWrapper(pair.Scene.Clone()))
        {
            var missingRes = await _sut.ExecuteAsync(missingPathOp, new Dictionary<string, object> { ["Image"] = sw });
            missingRes.IsSuccess.Should().BeFalse();
        }

        var corruptFile = Path.Combine(Path.GetTempPath(), $"akaze_corrupt_{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(corruptFile, [0x00, 0x11, 0x22, 0x33, 0xFF]);
        try
        {
            var corruptPathOp = CreateConfiguredOperator(new Dictionary<string, object?>
            {
                ["TemplatePath"] = corruptFile
            });
            using var sw = new ImageWrapper(pair.Scene.Clone());
            var corruptRes = await _sut.ExecuteAsync(corruptPathOp, new Dictionary<string, object> { ["Image"] = sw });
            corruptRes.IsSuccess.Should().BeFalse();
        }
        finally
        {
            if (File.Exists(corruptFile))
            {
                File.Delete(corruptFile);
            }
        }

        using var floatNanMat = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0.5));
        floatNanMat.Set(10, 10, float.NaN);
        using (var nanWrapper = new ImageWrapper(floatNanMat.Clone()))
        {
            var nanRes = await _sut.ExecuteAsync(defaultOp, new Dictionary<string, object> { ["Image"] = nanWrapper });
            nanRes.IsSuccess.Should().BeFalse();
            nanRes.ErrorMessage.Should().Contain(AkazeFeatureMatchCore.FailureCodeNonFiniteInput);
        }

        using var f64Mat = new Mat(64, 64, MatType.CV_64FC1, new Scalar(0.5));
        using (var f64Wrapper = new ImageWrapper(f64Mat.Clone()))
        {
            var f64Res = await _sut.ExecuteAsync(defaultOp, new Dictionary<string, object> { ["Image"] = f64Wrapper });
            f64Res.IsSuccess.Should().BeFalse();
            f64Res.ErrorMessage.Should().Contain(AkazeFeatureMatchCore.FailureCodeDepthUnsupported);
        }
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedCallsWithAddRefLowercaseKeysAndCancellation_ShouldBeSafe()
    {
        using var pair = CreateSyntheticTranslatedPair(offsetX: 96, offsetY: 82);
        var tempTemplateFile = Path.Combine(Path.GetTempPath(), $"akaze_cache_{Guid.NewGuid():N}.png");
        Cv2.ImWrite(tempTemplateFile, pair.Template);

        try
        {
            var op = CreateConfiguredOperator(new Dictionary<string, object?>
            {
                ["TemplatePath"] = tempTemplateFile,
                ["MinMatchCount"] = 6,
                ["MaxFeatures"] = 900,
                ["EnableCandidateProfile"] = true,
                ["CandidateProfile"] = "default_v3"
            });

            using var sharedSceneWrapper = new ImageWrapper(pair.Scene.Clone());
            for (var iter = 0; iter < 3; iter++)
            {
                sharedSceneWrapper.AddRef();
                var res = await _sut.ExecuteAsync(op, new Dictionary<string, object>
                {
                    ["image"] = sharedSceneWrapper
                });

                try
                {
                    res.IsSuccess.Should().BeTrue(res.ErrorMessage);
                    res.OutputData!["IsMatch"].Should().Be(true);
                    res.OutputData["CandidateProfileEnabled"].Should().Be(true);
                    res.OutputData["CandidateProfile"].Should().Be("default_v3");
                    res.OutputData["CandidateProfileApplied"].Should().Be(true);
                    sharedSceneWrapper.RefCount.Should().Be(1);
                    AssertAllOutputsFiniteAndComplete(res.OutputData);
                }
                finally
                {
                    DisposeOutputImages(res.OutputData);
                }
            }

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            using var cancelWrapper = new ImageWrapper(pair.Scene.Clone());
            await FluentActions.Invoking(() =>
                    _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = cancelWrapper }, cts.Token))
                .Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            if (File.Exists(tempTemplateFile))
            {
                File.Delete(tempTemplateFile);
            }
        }
    }

    private static Operator CreateConfiguredOperator(IReadOnlyDictionary<string, object?> values)
    {
        var op = new Operator("akaze-test", OperatorType.AkazeFeatureMatch, 0, 0);
        foreach (var (name, value) in values)
        {
            var dataType = value switch
            {
                bool => "bool",
                int => "int",
                double or float => "double",
                _ => "string"
            };
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, value));
        }

        return op;
    }

    private static void AssertAllOutputsFiniteAndComplete(Dictionary<string, object> outputData)
    {
        string[] requiredKeys =
        [
            "Image", "Position", "MatchPoint", "IsMatch", "Score",
            "InlierRatio", "MeanReprojectionError", "MaxReprojectionError",
            "AreaRatio", "CornersInsideCount", "ProjectedCenterInside",
            "Corners", "HomographyFailureReason", "OriginMode"
        ];

        foreach (var key in requiredKeys)
        {
            outputData.Should().ContainKey(key);
        }

        double.IsFinite(Convert.ToDouble(outputData["Score"])).Should().BeTrue();
        double.IsFinite(Convert.ToDouble(outputData["InlierRatio"])).Should().BeTrue();
        double.IsFinite(Convert.ToDouble(outputData["MeanReprojectionError"])).Should().BeTrue();
        double.IsFinite(Convert.ToDouble(outputData["MaxReprojectionError"])).Should().BeTrue();
        double.IsFinite(Convert.ToDouble(outputData["AreaRatio"])).Should().BeTrue();

        var pos = (Position)outputData["Position"];
        double.IsFinite(pos.X).Should().BeTrue();
        double.IsFinite(pos.Y).Should().BeTrue();

        var matchPt = (Position)outputData["MatchPoint"];
        double.IsFinite(matchPt.X).Should().BeTrue();
        double.IsFinite(matchPt.Y).Should().BeTrue();

        var corners = (IReadOnlyList<Position>)outputData["Corners"];
        foreach (var corner in corners)
        {
            double.IsFinite(corner.X).Should().BeTrue();
            double.IsFinite(corner.Y).Should().BeTrue();
        }
    }

    private static SyntheticPair CreateSyntheticTranslatedPair(int offsetX, int offsetY)
    {
        var template = new Mat(120, 160, MatType.CV_8UC3, new Scalar(246, 246, 246));
        Cv2.Rectangle(template, new Rect(4, 4, 152, 112), new Scalar(20, 20, 20), 3);
        Cv2.Line(template, new Point(10, 105), new Point(148, 16), new Scalar(30, 30, 30), 2);
        Cv2.Line(template, new Point(14, 20), new Point(145, 98), new Scalar(65, 65, 65), 2);
        Cv2.Circle(template, new Point(38, 36), 14, new Scalar(0, 0, 180), -1);
        Cv2.Circle(template, new Point(116, 78), 18, new Scalar(0, 150, 0), 3);
        Cv2.Rectangle(template, new Rect(64, 18, 28, 24), new Scalar(190, 20, 20), -1);
        Cv2.PutText(template, "CV42", new Point(24, 76), HersheyFonts.HersheySimplex, 0.85, Scalar.Black, 2);

        var rng = new Random(3100);
        for (var i = 0; i < 42; i++)
        {
            var pt = new Point(rng.Next(8, template.Width - 8), rng.Next(8, template.Height - 8));
            var col = new Scalar(rng.Next(30, 230), rng.Next(30, 230), rng.Next(30, 230));
            Cv2.Circle(template, pt, rng.Next(2, 5), col, -1);
        }

        var scene = new Mat(320, 440, MatType.CV_8UC3, new Scalar(232, 232, 232));
        var bgRng = new Random(9100);
        for (var i = 0; i < 90; i++)
        {
            var p1 = new Point(bgRng.Next(0, scene.Width), bgRng.Next(0, scene.Height));
            var p2 = new Point(bgRng.Next(0, scene.Width), bgRng.Next(0, scene.Height));
            var shade = bgRng.Next(208, 244);
            Cv2.Line(scene, p1, p2, new Scalar(shade, shade, shade), 1);
        }

        using var roi = new Mat(scene, new Rect(offsetX, offsetY, template.Width, template.Height));
        template.CopyTo(roi);
        return new SyntheticPair(scene, template);
    }

    private static Mat ConvertTestVariant(Mat bgr8, string variant)
    {
        switch (variant)
        {
            case "CV_8UC1":
            {
                var gray = new Mat();
                Cv2.CvtColor(bgr8, gray, ColorConversionCodes.BGR2GRAY);
                return gray;
            }
            case "CV_8UC4":
            {
                var bgra = new Mat();
                Cv2.CvtColor(bgr8, bgra, ColorConversionCodes.BGR2BGRA);
                return bgra;
            }
            case "CV_16UC1":
            {
                using var gray = new Mat();
                Cv2.CvtColor(bgr8, gray, ColorConversionCodes.BGR2GRAY);
                var u16 = new Mat();
                gray.ConvertTo(u16, MatType.CV_16UC1, 257.0);
                return u16;
            }
            case "CV_16UC3":
            {
                var u16C3 = new Mat();
                bgr8.ConvertTo(u16C3, MatType.CV_16UC3, 257.0);
                return u16C3;
            }
            case "CV_32FC1":
            {
                using var gray = new Mat();
                Cv2.CvtColor(bgr8, gray, ColorConversionCodes.BGR2GRAY);
                var f32 = new Mat();
                gray.ConvertTo(f32, MatType.CV_32FC1, 1.0 / 255.0);
                return f32;
            }
            case "CV_32FC4":
            {
                using var bgra = new Mat();
                Cv2.CvtColor(bgr8, bgra, ColorConversionCodes.BGR2BGRA);
                var f32C4 = new Mat();
                bgra.ConvertTo(f32C4, MatType.CV_32FC4, 1.0 / 255.0);
                return f32C4;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(variant), variant, "Unsupported variant.");
        }
    }

    private static Mat ConvertToSubnormalFloat32(Mat bgr8)
    {
        using var gray = new Mat();
        Cv2.CvtColor(bgr8, gray, ColorConversionCodes.BGR2GRAY);
        var f32 = new Mat(gray.Rows, gray.Cols, MatType.CV_32FC1);
        for (var r = 0; r < gray.Rows; r++)
        {
            for (var c = 0; c < gray.Cols; c++)
            {
                f32.Set(r, c, gray.At<byte>(r, c) * 1.4e-42f);
            }
        }

        return f32;
    }

    private sealed class SyntheticPair : IDisposable
    {
        public SyntheticPair(Mat scene, Mat template)
        {
            Scene = scene;
            Template = template;
        }

        public Mat Scene { get; }

        public Mat Template { get; }

        public void Dispose()
        {
            Scene.Dispose();
            Template.Dispose();
        }
    }

    private static void DisposeOutputImages(Dictionary<string, object>? outputData)
    {
        if (outputData is null)
        {
            return;
        }

        var released = new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
        foreach (var img in outputData.Values.OfType<ImageWrapper>())
        {
            if (released.Add(img))
            {
                img.Release();
            }
        }
    }
}
