using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class GradientShapeMatchOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_RotatedTarget_ShouldMatchPositionAndAngleAccurately()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(61, 61);
        using var rotatedPatch = RotatePatch(templateMat, clockwiseAngleDeg: 35.0);
        using var sceneMat = new Mat(220, 240, MatType.CV_8UC3, Scalar.Black);

        const int targetTopLeftX = 95;
        const int targetTopLeftY = 75;
        using (var targetSub = new Mat(sceneMat, new Rect(targetTopLeftX, targetTopLeftY, rotatedPatch.Width, rotatedPatch.Height)))
        {
            rotatedPatch.CopyTo(targetSub);
        }

        var op = new Operator("grad_rot", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("AngleRange", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 65.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        try
        {
            Convert.ToBoolean(result.OutputData!["IsMatch"]).Should().BeTrue();
            var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
            pos.X.Should().BeApproximately(targetTopLeftX + (templateMat.Width / 2), 3.0);
            pos.Y.Should().BeApproximately(targetTopLeftY + (templateMat.Height / 2), 3.0);
            Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(35.0, 5.0);
            result.OutputData.Should().ContainKey("BoundingBox");
            result.OutputData.Should().ContainKey("Corners");
        }
        finally
        {
            (result.OutputData?["Image"] as ImageWrapper)?.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUseRoiEnabled_ShouldSearchLocallyRestoreSceneCoordinatesAndRenderOnFullImage()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(49, 49);
        using var sceneMat = new Mat(220, 260, MatType.CV_8UC3, Scalar.Black);

        // 在 ROI 外放置完全相同的干扰物 (20, 20)，在 ROI 内放置真实目标 (160, 120)
        using (var distractor = new Mat(sceneMat, new Rect(20, 20, templateMat.Width, templateMat.Height)))
        {
            templateMat.CopyTo(distractor);
        }

        using (var target = new Mat(sceneMat, new Rect(160, 120, templateMat.Width, templateMat.Height)))
        {
            templateMat.CopyTo(target);
        }

        // ROI 右下角故意超出图像边界 (140+150=290 > 260, 100+150=250 > 220)，验证边界裁剪与坐标还原
        var op = new Operator("grad_roi", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", 140, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", 150, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiHeight", 150, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleRange", 15, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 70.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        try
        {
            // 结果图必须为完整原图尺寸而非裁剪后的 ROI 子图
            outImage.Width.Should().Be(sceneMat.Width);
            outImage.Height.Should().Be(sceneMat.Height);

            var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
            pos.X.Should().BeApproximately(160 + (templateMat.Width / 2), 2.0);
            pos.Y.Should().BeApproximately(120 + (templateMat.Height / 2), 2.0);

            var searchRegion = result.OutputData["SearchRegion"].Should().BeOfType<Dictionary<string, object>>().Subject;
            searchRegion["Enabled"].Should().Be(true);
            searchRegion["X"].Should().Be(140);
            searchRegion["Y"].Should().Be(100);
            searchRegion["Width"].Should().Be(120);
            searchRegion["Height"].Should().Be(120);
        }
        finally
        {
            outImage.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_NonSquare100x20TemplateRotated45DegreesIn86x86Roi_ShouldMatchAndRejectWhenAngleRangeExcludesFit()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = new Mat(20, 100, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(templateMat, new Rect(6, 7, 88, 6), Scalar.White, -1);
        Cv2.Rectangle(templateMat, new Rect(10, 3, 10, 14), Scalar.White, -1);
        Cv2.Circle(templateMat, new Point(86, 10), 4, Scalar.White, -1);

        // 将 100x20 模板顺时针旋转 45° 后绘制到 86x86 贴片中心 (42.5, 42.5)，并嵌入 150x150 场景的 ROI (25, 30, 86, 86)
        using var rotated86 = new Mat(86, 86, MatType.CV_8UC3, Scalar.Black);
        var srcCenter = new Point2f((templateMat.Width - 1) * 0.5f, (templateMat.Height - 1) * 0.5f);
        using (var rotMat = Cv2.GetRotationMatrix2D(srcCenter, -45.0, 1.0))
        {
            rotMat.Set(0, 2, rotMat.At<double>(0, 2) + (42.5 - srcCenter.X));
            rotMat.Set(1, 2, rotMat.At<double>(1, 2) + (42.5 - srcCenter.Y));
            Cv2.WarpAffine(templateMat, rotated86, rotMat, new Size(86, 86), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        }

        using var sceneMat = new Mat(150, 150, MatType.CV_8UC3, Scalar.Black);
        using (var roiSub = new Mat(sceneMat, new Rect(25, 30, 86, 86)))
        {
            rotated86.CopyTo(roiSub);
        }

        var matchOp = new Operator("grad_100x20_rot45", OperatorType.GradientShapeMatch, 0, 0);
        matchOp.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        matchOp.AddParameter(TestHelpers.CreateParameter("RoiX", 25, "int"));
        matchOp.AddParameter(TestHelpers.CreateParameter("RoiY", 30, "int"));
        matchOp.AddParameter(TestHelpers.CreateParameter("RoiWidth", 86, "int"));
        matchOp.AddParameter(TestHelpers.CreateParameter("RoiHeight", 86, "int"));
        matchOp.AddParameter(TestHelpers.CreateParameter("AngleRange", 45, "int"));
        matchOp.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
        matchOp.AddParameter(TestHelpers.CreateParameter("MinScore", 60.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var okResult = await sut.ExecuteAsync(matchOp, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        okResult.IsSuccess.Should().BeTrue(okResult.ErrorMessage);
        try
        {
            Convert.ToBoolean(okResult.OutputData!["IsMatch"]).Should().BeTrue();
            var pos = okResult.OutputData["Position"].Should().BeOfType<Position>().Subject;
            pos.X.Should().BeApproximately(25 + 43, 3.0);
            pos.Y.Should().BeApproximately(30 + 43, 3.0);
            Convert.ToDouble(okResult.OutputData["Angle"]).Should().BeApproximately(45.0, 5.0);
        }
        finally
        {
            (okResult.OutputData?["Image"] as ImageWrapper)?.Dispose();
        }

        // 当 AngleRange=0 时，唯一许可的 0° 模型宽度 (~90) 超过 86x86 搜索区域，应安全失败
        var rejectOp = new Operator("grad_100x20_rot0_reject", OperatorType.GradientShapeMatch, 0, 0);
        rejectOp.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        rejectOp.AddParameter(TestHelpers.CreateParameter("RoiX", 25, "int"));
        rejectOp.AddParameter(TestHelpers.CreateParameter("RoiY", 30, "int"));
        rejectOp.AddParameter(TestHelpers.CreateParameter("RoiWidth", 86, "int"));
        rejectOp.AddParameter(TestHelpers.CreateParameter("RoiHeight", 86, "int"));
        rejectOp.AddParameter(TestHelpers.CreateParameter("AngleRange", 0, "int"));
        rejectOp.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));

        var rejectResult = await sut.ExecuteAsync(rejectOp, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });
        rejectResult.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(10, 10, 30, 30)]   // ROI 小于 56x56 模板
    [InlineData(240, 200, 60, 60)] // ROI 完全越界
    [InlineData(10, 10, 0, 60)]    // RoiWidth <= 0
    public async Task ExecuteAsync_WithInvalidOrUndersizedRoi_ShouldFailSafely(int roiX, int roiY, int roiWidth, int roiHeight)
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(56, 56);
        using var sceneMat = new Mat(180, 200, MatType.CV_8UC3, Scalar.Black);

        var op = new Operator("grad_bad_roi", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", roiX, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", roiY, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", roiWidth, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiHeight", roiHeight, "int"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ExecuteAsync_WithUncachedModeAndVariousChannels_ShouldNotPopulateCacheOrLeak(int channels)
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var baseTemplate = CreateAsymmetricLTemplate(48, 48);
        using var templateMat = ConvertChannels(baseTemplate, channels);
        using var sceneMat = ConvertChannels(baseTemplate, channels);

        var op = new Operator("grad_uncached", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("EnableCache", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleRange", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 70.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        try
        {
            sut.CachedMatcherCount.Should().Be(0);
            Convert.ToBoolean(result.OutputData["IsMatch"]).Should().BeTrue();
            outImage.Channels.Should().Be(3);
        }
        finally
        {
            outImage.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_ShouldPropagateOperationCanceledException()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(48, 48);
        using var sceneMat = new Mat(160, 160, MatType.CV_8UC3, Scalar.Black);
        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());

        var op = new Operator("grad_cancel", OperatorType.GradientShapeMatch, 0, 0);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["Image"] = sceneWrapper.AddRef(),
                ["Template"] = templateWrapper.AddRef()
            },
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("CV_16SC3")]
    [InlineData("CV_64FC3")]
    [InlineData("CV_64FC4")]
    public async Task ExecuteAsync_MultiChannel16SAnd64F_ShouldMatchUsingDepthSafeBt601AndJointQuantization(string matTypeName)
    {
        var matType = matTypeName switch
        {
            "CV_16SC3" => MatType.CV_16SC3,
            "CV_64FC3" => MatType.CV_64FC3,
            "CV_64FC4" => MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName))
        };
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var baseTemplate = CreateAsymmetricLTemplate(49, 49);
        using var baseScene = new Mat(160, 180, MatType.CV_8UC3, Scalar.Black);
        using (var target = new Mat(baseScene, new Rect(80, 60, baseTemplate.Width, baseTemplate.Height)))
        {
            baseTemplate.CopyTo(target);
        }

        using var templateBgrOrBgra = ConvertChannels(baseTemplate, matType.Channels);
        using var sceneBgrOrBgra = ConvertChannels(baseScene, matType.Channels);
        using var templateMat = new Mat();
        using var sceneMat = new Mat();
        templateBgrOrBgra.ConvertTo(templateMat, matType);
        sceneBgrOrBgra.ConvertTo(sceneMat, matType);

        var op = new Operator("grad_depth_match", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("AngleRange", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 70.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        try
        {
            Convert.ToBoolean(result.OutputData["IsMatch"]).Should().BeTrue();
            outImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
            var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
            pos.X.Should().BeApproximately(80 + (baseTemplate.Width / 2), 3.0);
            pos.Y.Should().BeApproximately(60 + (baseTemplate.Height / 2), 3.0);
        }
        finally
        {
            outImage.Dispose();
        }
    }

    [Theory]
    [InlineData("CV_32FC1", double.NaN)]
    [InlineData("CV_64FC1", double.PositiveInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloatInput_ShouldRejectWithNonFiniteCode(string matTypeName, double badValue)
    {
        var matType = matTypeName == "CV_32FC1" ? MatType.CV_32FC1 : MatType.CV_64FC1;
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(48, 48);
        using var sceneMat = new Mat(120, 120, matType, Scalar.All(0));
        if (matType.Depth == MatType.CV_32F)
            sceneMat.Set(10, 10, (float)badValue);
        else
            sceneMat.Set(10, 10, badValue);

        var op = new Operator("grad_nonfinite", OperatorType.GradientShapeMatch, 0, 0);
        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Theory]
    [InlineData("CV_8UC2", "IMAGE_CHANNELS_UNSUPPORTED")]
    [InlineData("CV_8SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_32SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    public async Task ExecuteAsync_WithUnsupportedChannelsOrDepth_ShouldRejectByContract(string matTypeName, string expectedCode)
    {
        var matType = matTypeName switch
        {
            "CV_8UC2" => MatType.CV_8UC2,
            "CV_8SC1" => MatType.CV_8SC1,
            "CV_32SC1" => MatType.CV_32SC1,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName))
        };
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(48, 48);
        using var sceneMat = new Mat(120, 120, matType, Scalar.All(0));

        var op = new Operator("grad_unsupported_contract", OperatorType.GradientShapeMatch, 0, 0);
        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithInjectedParameterAndSidecarKeys_ShouldSucceed()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(49, 49);
        using var sceneMat = new Mat(140, 160, MatType.CV_8UC3, Scalar.Black);
        using (var target = new Mat(sceneMat, new Rect(50, 40, templateMat.Width, templateMat.Height)))
        {
            templateMat.CopyTo(target);
        }

        var op = new Operator("grad_sidecar", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("AngleRange", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 70.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image"] = sceneWrapper.AddRef(),
            ["template"] = templateWrapper.AddRef(),
            ["MinScore"] = 70.0,
            ["AngleStep"] = 5,
            ["__spatial_context__"] = new Dictionary<string, object> { ["FrameId"] = 42 }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        try
        {
            Convert.ToBoolean(result.OutputData!["IsMatch"]).Should().BeTrue();
        }
        finally
        {
            (result.OutputData?["Image"] as ImageWrapper)?.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_Wide20000x64CanvasWithHighXRoi_ShouldMatchAndDrawWithoutOverflow()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var templateMat = CreateAsymmetricLTemplate(40, 40);
        using var sceneMat = new Mat(64, 20000, MatType.CV_8UC3, Scalar.Black);

        const int targetX = 18500;
        const int targetY = 12;
        using (var target = new Mat(sceneMat, new Rect(targetX, targetY, templateMat.Width, templateMat.Height)))
        {
            templateMat.CopyTo(target);
        }

        var op = new Operator("grad_wide", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", 18400, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", 400, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiHeight", 64, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleRange", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 1, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 70.0, "double"));

        using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
        using var templateWrapper = new ImageWrapper(templateMat.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper.AddRef(),
            ["Template"] = templateWrapper.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        try
        {
            outImage.Width.Should().Be(20000);
            outImage.Height.Should().Be(64);
            Convert.ToBoolean(result.OutputData["IsMatch"]).Should().BeTrue();
            var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
            pos.X.Should().BeApproximately(targetX + (templateMat.Width / 2), 2.0);
            pos.Y.Should().BeApproximately(targetY + (templateMat.Height / 2), 2.0);
        }
        finally
        {
            outImage.Dispose();
        }
    }

    private static Mat CreateAsymmetricLTemplate(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(10, 8, 8, height - 18), Scalar.White, -1);
        Cv2.Rectangle(mat, new Rect(10, height - 18, width - 22, 8), Scalar.White, -1);
        Cv2.Circle(mat, new Point(width - 16, 16), 5, Scalar.White, -1);
        return mat;
    }

    private static Mat RotatePatch(Mat src, double clockwiseAngleDeg)
    {
        var center = new Point2f((src.Width - 1) * 0.5f, (src.Height - 1) * 0.5f);
        using var rotMat = Cv2.GetRotationMatrix2D(center, -clockwiseAngleDeg, 1.0);
        var dst = new Mat();
        Cv2.WarpAffine(src, dst, rotMat, src.Size(), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        return dst;
    }

    private static Mat ConvertChannels(Mat bgr, int channels)
    {
        if (channels == 3)
            return bgr.Clone();

        var dst = new Mat();
        Cv2.CvtColor(bgr, dst, channels == 1 ? ColorConversionCodes.BGR2GRAY : ColorConversionCodes.BGR2BGRA);
        return dst;
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedOfflineTemplateExecutions_ShouldDecodeTemplateOnlyOnceWhenCacheEnabled()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"grad_offline_cache_{Guid.NewGuid():N}.png");
        try
        {
            using var templateMat = CreateAsymmetricLTemplate(48, 48);
            Cv2.ImWrite(tempPath, templateMat);

            using var sceneMat = new Mat(140, 160, MatType.CV_8UC3, Scalar.Black);
            using (var roi = new Mat(sceneMat, new Rect(50, 40, 48, 48)))
            {
                templateMat.CopyTo(roi);
            }

            using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
            var op = new Operator("grad_offline_cached", OperatorType.GradientShapeMatch, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("TemplatePath", tempPath, "file"));
            op.AddParameter(TestHelpers.CreateParameter("EnableCache", true, "bool"));
            op.AddParameter(TestHelpers.CreateParameter("AngleRange", 10, "int"));
            op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
            op.AddParameter(TestHelpers.CreateParameter("MinScore", 75.0, "double"));

            for (var i = 0; i < 3; i++)
            {
                using var sceneWrapper = new ImageWrapper(sceneMat.Clone());
                var res = await sut.ExecuteAsync(op, new Dictionary<string, object>
                {
                    ["Image"] = sceneWrapper.AddRef()
                });
                res.IsSuccess.Should().BeTrue(res.ErrorMessage);
                Convert.ToBoolean(res.OutputData!["IsMatch"]).Should().BeTrue();
                (res.OutputData["Image"] as ImageWrapper)?.Dispose();
            }

            sut.OfflineTemplateDecodeCount.Should().Be(1);
            sut.CachedOfflineTemplateCount.Should().Be(1);
            sut.CachedMatcherCount.Should().Be(1);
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
