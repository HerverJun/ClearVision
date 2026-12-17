using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class OperatorFourChannelInterconnectRegressionTests
{
    [Theory]
    [InlineData("Horizontal", 3)]
    [InlineData("Grid", 3)]
    [InlineData("ChannelMerge", 3)]
    public async Task ImageComposeOperator_WithBgraInputs_ShouldSucceedAndOutputBgr(string mode, int expectedChannels)
    {
        var sut = new ImageComposeOperator(Substitute.For<ILogger<ImageComposeOperator>>());
        var op = CreateOperator(OperatorType.ImageCompose, new Dictionary<string, object>
        {
            ["Mode"] = mode,
            ["Padding"] = 2
        });

        using var img1 = new ImageWrapper(new Mat(24, 32, MatType.CV_8UC4, new Scalar(255, 40, 20, 128)));
        using var img2 = new ImageWrapper(new Mat(24, 32, MatType.CV_8UC4, new Scalar(20, 200, 60, 0)));
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = img1,
            ["Image2"] = img2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        output.GetMat().Type().Should().Be(MatType.CV_8UC3);
        output.GetMat().Channels().Should().Be(expectedChannels);
    }

    [Theory]
    [InlineData("Global")]
    [InlineData("CLAHE")]
    public async Task HistogramEqualizationOperator_LumaModeWithBgra_ShouldPreserveFourChannelsAndAlpha(string method)
    {
        var sut = new HistogramEqualizationOperator(Substitute.For<ILogger<HistogramEqualizationOperator>>());
        var op = CreateOperator(OperatorType.HistogramEqualization, new Dictionary<string, object>
        {
            ["Method"] = method,
            ["ApplyToEachChannel"] = false
        });

        using var bgra = CreateGradientBgraImage(alphaValue: 73);
        using var wrapper = new ImageWrapper(bgra.Clone());
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = output.GetMat();
        outMat.Type().Should().Be(MatType.CV_8UC4);
        outMat.At<Vec4b>(10, 12).Item3.Should().Be(73);
    }

    [Theory]
    [InlineData("MinMax", "LumaOnly", 4)]
    [InlineData("Histogram", "LumaOnly", 4)]
    [InlineData("ZScore", "PerChannel", 4)]
    public async Task ImageNormalizeOperator_WithBgraInput_ShouldPreserveAlphaOrNormalizeFourChannels(
        string method,
        string colorMode,
        int expectedChannels)
    {
        var sut = new ImageNormalizeOperator(Substitute.For<ILogger<ImageNormalizeOperator>>());
        var op = CreateOperator(OperatorType.ImageNormalize, new Dictionary<string, object>
        {
            ["Method"] = method,
            ["ColorMode"] = colorMode
        });

        using var bgra = CreateGradientBgraImage(alphaValue: 91);
        using var wrapper = new ImageWrapper(bgra.Clone());
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = output.GetMat();
        outMat.Channels().Should().Be(expectedChannels);
        if (colorMode == "LumaOnly")
        {
            outMat.At<Vec4b>(8, 8).Item3.Should().Be(91);
        }
    }

    [Theory]
    [InlineData("Range")]
    [InlineData("HsvInspection")]
    public async Task ColorDetectionOperator_WithBgraInput_ShouldOutputThreeChannelVisualization(string analysisMode)
    {
        var sut = new ColorDetectionOperator(Substitute.For<ILogger<ColorDetectionOperator>>());
        var op = CreateOperator(OperatorType.ColorDetection, new Dictionary<string, object>
        {
            ["AnalysisMode"] = analysisMode
        });

        using var bgra = CreateGradientBgraImage(alphaValue: 0);
        using var wrapper = new ImageWrapper(bgra.Clone());
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var output = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        output.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task RegionOperators_WithBgraAndGrayBackgroundImages_ShouldRenderThreeChannelVisualizationsWithoutCrash()
    {
        var region = new Region(Enumerable.Range(8, 12).Select(y => new RunLength(y, 8, 20)));
        var operators = new (Core.Operators.IOperatorExecutor Executor, OperatorType Type)[]
        {
            (new RegionDilationOperator(Substitute.For<ILogger<RegionDilationOperator>>()), OperatorType.RegionDilation),
            (new RegionErosionOperator(Substitute.For<ILogger<RegionErosionOperator>>()), OperatorType.RegionErosion),
            (new RegionOpeningOperator(Substitute.For<ILogger<RegionOpeningOperator>>()), OperatorType.RegionOpening),
            (new RegionClosingOperator(Substitute.For<ILogger<RegionClosingOperator>>()), OperatorType.RegionClosing),
            (new RegionSkeletonOperator(Substitute.For<ILogger<RegionSkeletonOperator>>()), OperatorType.RegionSkeleton)
        };

        foreach (var matType in new[] { MatType.CV_8UC4, MatType.CV_8UC1 })
        {
            foreach (var (executor, type) in operators)
            {
                using var bg = new ImageWrapper(new Mat(40, 40, matType, Scalar.All(64)));
                var op = new Operator(type.ToString(), type, 0, 0);
                var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
                {
                    ["Region"] = region,
                    ["Image"] = bg
                });

                result.IsSuccess.Should().BeTrue($"{type} with {matType}: {result.ErrorMessage}");
                using var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
            }
        }
    }

    [Theory]
    [InlineData("Linear")]
    [InlineData("MultiBand")]
    public async Task ImageStitchingOperator_WithBgraAndMixedChannelInputs_ShouldOutputThreeChannelPanorama(string blendMode)
    {
        var sut = new ImageStitchingOperator(Substitute.For<ILogger<ImageStitchingOperator>>());
        var op = CreateOperator(OperatorType.ImageStitching, new Dictionary<string, object>
        {
            ["Method"] = "Manual",
            ["OverlapPercent"] = 25.0,
            ["BlendMode"] = blendMode
        });

        using var bgra1 = new ImageWrapper(CreateGradientBgraImage(alphaValue: 0));
        using var gray2 = new ImageWrapper(new Mat(48, 64, MatType.CV_8UC1, new Scalar(150)));
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = bgra1,
            ["Image2"] = gray2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var stitched = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        stitched.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task MatchingOperators_WithBgraInput_ShouldEmitOpaqueBgrVisualization()
    {
        using var templateBgra = new Mat(36, 36, MatType.CV_8UC4, new Scalar(30, 30, 30, 0));
        Cv2.Rectangle(templateBgra, new Rect(6, 6, 24, 24), new Scalar(220, 220, 220, 0), -1);
        Cv2.Circle(templateBgra, new Point(18, 18), 6, new Scalar(50, 180, 240, 0), -1);

        using var sceneBgra = new Mat(120, 120, MatType.CV_8UC4, new Scalar(30, 30, 30, 0));
        using (var roi = new Mat(sceneBgra, new Rect(42, 38, 36, 36)))
        {
            templateBgra.CopyTo(roi);
        }

        // 1. TemplateMatchOperator
        var tmplSut = new TemplateMatchOperator(Substitute.For<ILogger<TemplateMatchOperator>>());
        using (var sceneWrap = new ImageWrapper(sceneBgra.Clone()))
        using (var tmplWrap = new ImageWrapper(templateBgra.Clone()))
        {
            var tmplRes = await tmplSut.ExecuteAsync(
                new Operator("TemplateMatch", OperatorType.TemplateMatching, 0, 0),
                new Dictionary<string, object> { ["Image"] = sceneWrap, ["Template"] = tmplWrap });
            tmplRes.IsSuccess.Should().BeTrue(tmplRes.ErrorMessage);
            using var outImg = tmplRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 2. ShapeMatchingOperator
        var shapeSut = new ShapeMatchingOperator(Substitute.For<ILogger<ShapeMatchingOperator>>());
        using (var sceneWrap = new ImageWrapper(sceneBgra.Clone()))
        using (var tmplWrap = new ImageWrapper(templateBgra.Clone()))
        {
            var shapeOp = CreateOperator(OperatorType.ShapeMatching, new Dictionary<string, object>
            {
                ["AngleStart"] = 0.0,
                ["AngleExtent"] = 0.0,
                ["MinScore"] = 0.5
            });
            var shapeRes = await shapeSut.ExecuteAsync(
                shapeOp,
                new Dictionary<string, object> { ["Image"] = sceneWrap, ["Template"] = tmplWrap });
            shapeRes.IsSuccess.Should().BeTrue(shapeRes.ErrorMessage);
            using var outImg = shapeRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 3. LocalDeformableMatchingOperator
        var deformSut = new LocalDeformableMatchingOperator(Substitute.For<ILogger<LocalDeformableMatchingOperator>>());
        using (var sceneWrap = new ImageWrapper(sceneBgra.Clone()))
        using (var tmplWrap = new ImageWrapper(templateBgra.Clone()))
        {
            var deformRes = await deformSut.ExecuteAsync(
                new Operator("LocalDeformable", OperatorType.LocalDeformableMatching, 0, 0),
                new Dictionary<string, object> { ["Image"] = sceneWrap, ["Template"] = tmplWrap });
            deformRes.IsSuccess.Should().BeTrue(deformRes.ErrorMessage);
            using var outImg = deformRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [Fact]
    public async Task IndustrialCaliperKernel_ShouldRejectMultiChannelInput_AndCaliperToolShouldHandleBgra()
    {
        using var multiChannel = new Mat(32, 64, MatType.CV_8UC4, new Scalar(10, 20, 30, 255));
        var act = () => IndustrialCaliperKernel.SampleBandProfile(
            multiChannel,
            new Point2d(2, 16),
            new Point2d(60, 16),
            averagingThickness: 3.0,
            sampleCount: 32);
        act.Should().Throw<ArgumentException>()
            .WithMessage("*IndustrialCaliperKernel expects a single-channel image*");

        using var caliperBgra = new Mat(100, 180, MatType.CV_8UC4, new Scalar(20, 20, 20, 0));
        Cv2.Rectangle(caliperBgra, new Rect(60, 10, 50, 80), new Scalar(230, 230, 230, 0), -1);
        using var wrapper = new ImageWrapper(caliperBgra.Clone());

        var caliperSut = new CaliperToolOperator(Substitute.For<ILogger<CaliperToolOperator>>());
        var caliperOp = CreateOperator(OperatorType.CaliperTool, new Dictionary<string, object>
        {
            ["Direction"] = "Horizontal",
            ["ExpectedCount"] = 1
        });
        var result = await caliperSut.ExecuteAsync(caliperOp, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Width"]).Should().BeApproximately(50.0, 2.0);
        using var vis = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task PixelStatistics_And_CannyEdgeOnnxInput_ShouldUseExplicitBgraConversions()
    {
        // 1. PixelStatisticsOperator with CV_8UC4 image & CV_8UC4 mask
        using var bgra = new Mat(4, 4, MatType.CV_8UC4, new Scalar(100, 100, 100, 0));
        using var maskBgra = new Mat(4, 4, MatType.CV_8UC4, new Scalar(255, 255, 255, 0));
        using var imgWrap = new ImageWrapper(bgra.Clone());
        using var maskWrap = new ImageWrapper(maskBgra.Clone());

        var statsSut = new PixelStatisticsOperator(Substitute.For<ILogger<PixelStatisticsOperator>>());
        var statsOp = CreateOperator(OperatorType.PixelStatistics, new Dictionary<string, object>
        {
            ["Channel"] = "Gray"
        });
        var statsRes = await statsSut.ExecuteAsync(statsOp, new Dictionary<string, object>
        {
            ["Image"] = imgWrap,
            ["Mask"] = maskWrap
        });

        statsRes.IsSuccess.Should().BeTrue(statsRes.ErrorMessage);
        Convert.ToDouble(statsRes.OutputData!["Mean"]).Should().BeApproximately(100.0, 1e-3);

        // 2. CannyEdgeOperator.BuildOnnxEdgeInput with CV_8UC4 (B=10, G=40, R=200, A=77 -> RGB order)
        using var edgeSrcBgra = new Mat(4, 4, MatType.CV_8UC4, new Scalar(10, 40, 200, 77));
        var tensor = CannyEdgeOperator.BuildOnnxEdgeInput(edgeSrcBgra, width: 4, height: 4);
        tensor[0, 0, 0, 0].Should().BeApproximately(200f / 255f, 1e-4f);
        tensor[0, 1, 0, 0].Should().BeApproximately(40f / 255f, 1e-4f);
        tensor[0, 2, 0, 0].Should().BeApproximately(10f / 255f, 1e-4f);
    }

    [Fact]
    public async Task SemanticSegmentationAndDeepLearning_WithBgraInput_ShouldPreprocessWithoutChannelException()
    {
        var catalogPath = ResolveRepoPath("models/model_catalog.json");
        using var bgra = new Mat(2, 2, MatType.CV_8UC4);
        bgra.Set(0, 0, new Vec4b(20, 30, 240, 128));
        bgra.Set(0, 1, new Vec4b(20, 240, 30, 64));
        bgra.Set(1, 0, new Vec4b(240, 30, 20, 0));
        bgra.Set(1, 1, new Vec4b(15, 25, 220, 255));

        var segSut = new SemanticSegmentationOperator(Substitute.For<ILogger<SemanticSegmentationOperator>>());
        var segOp = CreateOperator(OperatorType.SemanticSegmentation, new Dictionary<string, object>
        {
            ["ModelId"] = "semantic_identity_2x2",
            ["ModelCatalogPath"] = catalogPath,
            ["ModelPath"] = string.Empty,
            ["ExecutionProvider"] = "cpu",
            ["ChannelOrder"] = "RGB"
        });
        using var segInput = new ImageWrapper(bgra.Clone());
        var segResult = await segSut.ExecuteAsync(segOp, TestHelpers.CreateImageInputs(segInput));

        segResult.IsSuccess.Should().BeTrue(segResult.ErrorMessage);
        using var segMap = segResult.OutputData!["SegmentationMap"].Should().BeOfType<ImageWrapper>().Subject;
        using var coloredMap = segResult.OutputData["ColoredMap"].Should().BeOfType<ImageWrapper>().Subject;
        segMap.GetMat().Type().Should().Be(MatType.CV_8UC1);
        coloredMap.GetMat().Type().Should().Be(MatType.CV_8UC3);
        foreach (var mask in ((Dictionary<string, object>)segResult.OutputData["ClassMasks"]).Values.OfType<ImageWrapper>())
        {
            mask.Dispose();
        }
    }

    [Fact]
    public async Task ImageCompose_ChannelMerge_ShouldPreserve16UDepthLosslesslyAndFallbackTo8UOnlyOnMixedDepths()
    {
        var sut = new ImageComposeOperator(Substitute.For<ILogger<ImageComposeOperator>>());
        var op = CreateOperator(OperatorType.ImageCompose, new Dictionary<string, object>
        {
            ["Mode"] = "ChannelMerge"
        });

        using var ch1 = new Mat(8, 8, MatType.CV_16UC1, new Scalar(1234));
        using var ch2 = new Mat(8, 8, MatType.CV_16UC1, new Scalar(45678));
        using var wrap1 = new ImageWrapper(ch1.Clone());
        using var wrap2 = new ImageWrapper(ch2.Clone());

        var sameDepthResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = wrap1,
            ["Image2"] = wrap2
        });

        sameDepthResult.IsSuccess.Should().BeTrue(sameDepthResult.ErrorMessage);
        using var merged16 = sameDepthResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var merged16Mat = merged16.GetMat();
        merged16Mat.Type().Should().Be(MatType.CV_16UC3);
        var pixel = merged16Mat.At<Vec3w>(4, 4);
        pixel.Item0.Should().Be(1234);
        pixel.Item1.Should().Be(45678);
        pixel.Item2.Should().Be(0);

        // Mixed depth (8U + 16U) should gracefully normalize to CV_8UC3 without throwing.
        using var ch8 = new Mat(8, 8, MatType.CV_8UC1, new Scalar(100));
        using var wrap8 = new ImageWrapper(ch8.Clone());
        using var wrap16 = new ImageWrapper(ch2.Clone());

        var mixedResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = wrap8,
            ["Image2"] = wrap16
        });

        mixedResult.IsSuccess.Should().BeTrue(mixedResult.ErrorMessage);
        using var mergedMixed = mixedResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        mergedMixed.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task FourChannelBgra_ShouldSucceedAcrossSubpixelEdge_FrameChangeTrigger_ImageDiff_And_ImageSubtract()
    {
        using var bgraA = new Mat(48, 64, MatType.CV_8UC4, new Scalar(20, 20, 20, 255));
        Cv2.Rectangle(bgraA, new Rect(16, 12, 32, 24), new Scalar(220, 220, 220, 255), -1);

        using var bgraB = bgraA.Clone();
        Cv2.Rectangle(bgraB, new Rect(20, 16, 12, 12), new Scalar(60, 180, 240, 128), -1);

        // 1. SubpixelEdgeDetection Traditional + Steger branches
        var edgeSut = new SubpixelEdgeDetectionOperator(Substitute.For<ILogger<SubpixelEdgeDetectionOperator>>());
        foreach (var method in new[] { "GradientInterp", "Steger" })
        {
            var edgeOp = CreateOperator(OperatorType.SubpixelEdgeDetection, new Dictionary<string, object>
            {
                ["Method"] = method,
                ["LowThreshold"] = 30.0,
                ["HighThreshold"] = 90.0,
                ["Sigma"] = 1.0
            });
            using var edgeWrap = new ImageWrapper(bgraA.Clone());
            var edgeRes = await edgeSut.ExecuteAsync(edgeOp, TestHelpers.CreateImageInputs(edgeWrap));
            edgeRes.IsSuccess.Should().BeTrue($"{method} failed on BGRA: {edgeRes.ErrorMessage}");
            using var vis = edgeRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 2. FrameChangeTriggerKernel.BuildGrayRoi
        using (var grayRoi = FrameChangeTriggerKernel.BuildGrayRoi(
            bgraA,
            new Rect(0, 0, bgraA.Width, bgraA.Height),
            FrameChangeTriggerOptions.LineFastDefault))
        {
            grayRoi.Type().Should().Be(MatType.CV_8UC1);
        }

        // 3. ImageDiffOperator
        var diffSut = new ImageDiffOperator(Substitute.For<ILogger<ImageDiffOperator>>());
        var diffOp = CreateOperator(OperatorType.ImageDiff, new Dictionary<string, object>());
        using var diffWrapA = new ImageWrapper(bgraA.Clone());
        using var diffWrapB = new ImageWrapper(bgraB.Clone());
        var diffRes = await diffSut.ExecuteAsync(diffOp, new Dictionary<string, object>
        {
            ["BaseImage"] = diffWrapA,
            ["CompareImage"] = diffWrapB
        });
        diffRes.IsSuccess.Should().BeTrue(diffRes.ErrorMessage);
        Convert.ToDouble(diffRes.OutputData!["DiffRate"]).Should().BeGreaterThan(0.0);
        using (diffRes.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject) { }

        // 4. ImageSubtractOperator
        var subSut = new ImageSubtractOperator(Substitute.For<ILogger<ImageSubtractOperator>>());
        var subOp = CreateOperator(OperatorType.ImageSubtract, new Dictionary<string, object>
        {
            ["AbsoluteDiff"] = true
        });
        using var subWrapA = new ImageWrapper(bgraA.Clone());
        using var subWrapB = new ImageWrapper(bgraB.Clone());
        var subRes = await subSut.ExecuteAsync(subOp, new Dictionary<string, object>
        {
            ["Image1"] = subWrapA,
            ["Image2"] = subWrapB
        });
        subRes.IsSuccess.Should().BeTrue(subRes.ErrorMessage);
        Convert.ToDouble(subRes.OutputData!["MaxDifference"]).Should().BeGreaterThan(0.0);
        using (subRes.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject) { }
    }

    private static Operator CreateOperator(OperatorType type, Dictionary<string, object> parameters)
    {
        var op = new Operator(type.ToString(), type, 0, 0);
        foreach (var (key, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
        }

        return op;
    }

    private static Mat CreateGradientBgraImage(byte alphaValue)
    {
        var mat = new Mat(48, 64, MatType.CV_8UC4);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                mat.Set(y, x, new Vec4b(
                    (byte)((x * 255) / mat.Cols),
                    (byte)((y * 255) / mat.Rows),
                    (byte)(((x + y) * 255) / (mat.Rows + mat.Cols)),
                    alphaValue));
            }
        }

        return mat;
    }

    private static string ResolveRepoPath(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null &&
               (!File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) ||
                !Directory.Exists(Path.Combine(dir.FullName, "ClearVision.Product"))))
        {
            dir = dir.Parent;
        }

        if (dir == null)
        {
            throw new DirectoryNotFoundException("Failed to resolve repository root.");
        }

        return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }
}
