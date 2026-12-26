using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class LocalDeformableMatchingOperatorTests
{
    private sealed class WindowsOnlyFactAttribute : FactAttribute
    {
        public WindowsOnlyFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows OpenCvSharp native runtime.";
            }
        }
    }

    private readonly LocalDeformableMatchingOperator _operator;

    public LocalDeformableMatchingOperatorTests()
    {
        _operator = new LocalDeformableMatchingOperator(Substitute.For<ILogger<LocalDeformableMatchingOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeLocalDeformableMatching()
    {
        _operator.OperatorType.Should().Be(OperatorType.LocalDeformableMatching);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutTemplate_ShouldReturnFailure()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        // 没有模板时算子保持成功返回，但在输出中标记匹配失败。
        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowFeatureSeedCandidate_ShouldNotSucceedBySeedFallback()
    {
        var op = new Operator("LocalDeformableMatching_Seed", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.2));
        op.Parameters.Add(TestHelpers.CreateParameter("CandidateThreshold", 0.2));

        using var template = new Mat(60, 60, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(template, new Rect(6, 6, 48, 48), Scalar.White, -1);
        using var scene = new Mat(220, 220, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(scene, new Rect(80, 80, 48, 48), Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene),
            ["Template"] = new ImageWrapper(template)
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        result.OutputData["FailureReason"].Should().NotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WithSameImageAsTemplate_ShouldMatch()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.3)); // 降低阈值以便测试
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 2)); // 减少层数以加快测试

        using var image = CreateFeatureRichImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Template"] = image;

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("IsMatch");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnDeformationInfo()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.3));
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 2));

        using var image = CreateFeatureRichImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["Template"] = image;

        var result = await _operator.ExecuteAsync(op, inputs);
        result.OutputData.Should().ContainKey("Method");
        result.OutputData.Should().ContainKey("ProcessingTimeMs");
    }
    [Fact]
    public async Task ExecuteAsync_WithLocallyWarpedTemplate_ShouldNotReportUnsafeSuccess()
    {
        var op = new Operator("LocalDeformableMatching_LocalWarp", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.05));
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 2));
        op.Parameters.Add(TestHelpers.CreateParameter("CandidateThreshold", 0.1));
        op.Parameters.Add(TestHelpers.CreateParameter("MaxDeformation", 18.0));

        using var template = CreatePatternTemplate();
        using var scene = CreateLocallyWarpedScene(template);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(scene),
            ["Template"] = new ImageWrapper(template)
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["VerificationPassed"].Should().Be(true);
        result.OutputData["Method"].Should().Be("MLS_Deformable");
        result.OutputData["OcclusionMask"].Should().BeOfType<ImageWrapper>();
        Convert.ToDouble(result.OutputData["DeformationMagnitude"]).Should().BeGreaterThan(0.5);
    }

    [Fact]
    public void ComputeMatchScoreAndOcclusion_ShouldUseSupportAreaForOcclusionRate()
    {
        using var warped = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(100));
        using var search = warped.Clone();
        using var supportMask = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(supportMask, new Rect(2, 2, 4, 4), Scalar.All(255), -1);
        Cv2.Rectangle(search, new Rect(2, 2, 2, 4), Scalar.All(220), -1);

        var (score, occlusionMask, _, occlusionRate) = InvokeComputeMatchScoreAndOcclusion(warped, supportMask, search, 0.6);
        using (occlusionMask)
        {
            score.Should().BeLessThan(1.0);
            occlusionRate.Should().BeApproximately(0.5, 0.001);
        }
    }

    [Fact]
    public void ComputeMatchScoreAndOcclusion_ShouldPenalizeMatchesThatExceedOcclusionThreshold()
    {
        using var warped = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(100));
        using var search = warped.Clone();
        using var supportMask = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(supportMask, new Rect(2, 2, 4, 4), Scalar.All(255), -1);
        Cv2.Rectangle(search, new Rect(2, 2, 2, 4), Scalar.All(220), -1);

        var (relaxedScore, relaxedMask, _, relaxedRate) = InvokeComputeMatchScoreAndOcclusion(warped, supportMask, search, 0.75);
        using (relaxedMask)
        {
            var (strictScore, strictMask, _, strictRate) = InvokeComputeMatchScoreAndOcclusion(warped, supportMask, search, 0.25);
            using (strictMask)
            {
                relaxedRate.Should().BeApproximately(strictRate, 0.0001);
                strictScore.Should().BeLessThan(relaxedScore);
            }
        }
    }

    [Fact]
    public void IterativeRefinement_ShouldFeedBackLatestDeformationIntoNextSolve()
    {
        var controlPoints = new[]
        {
            new Point2f(0, 0),
            new Point2f(12, 0),
            new Point2f(24, 0),
            new Point2f(0, 12),
            new Point2f(12, 12),
            new Point2f(24, 12),
            new Point2f(0, 24),
            new Point2f(12, 24),
            new Point2f(24, 24)
        };
        var initialDeformedPoints = new[]
        {
            new Point2f(1.1f, 0.8f),
            new Point2f(13.4f, 0.5f),
            new Point2f(25.5f, 1.0f),
            new Point2f(0.6f, 13.1f),
            new Point2f(13.2f, 13.9f),
            new Point2f(25.4f, 14.4f),
            new Point2f(0.2f, 25.0f),
            new Point2f(12.9f, 25.9f),
            new Point2f(25.3f, 26.4f)
        };
        var templateKeypoints = new[]
        {
            new KeyPoint(4, 5, 1),
            new KeyPoint(18, 4, 1),
            new KeyPoint(7, 18, 1),
            new KeyPoint(19, 19, 1),
            new KeyPoint(12, 11, 1)
        };
        var searchKeypoints = new[]
        {
            new KeyPoint(6, 6, 1),
            new KeyPoint(22, 7, 1),
            new KeyPoint(5, 21, 1),
            new KeyPoint(23, 22, 1),
            new KeyPoint(14, 14, 1)
        };
        var matches = Enumerable.Range(0, templateKeypoints.Length)
            .Select(index => new DMatch(index, index, 0))
            .ToList();

        using var identityHomography = Mat.Eye(3, 3, MatType.CV_64FC1);
        var firstCorrespondences = InvokeComputeCorrespondences(controlPoints, initialDeformedPoints, matches, templateKeypoints, searchKeypoints, identityHomography);
        var firstRefinement = InvokeEstimateTpsDeformation(initialDeformedPoints, firstCorrespondences, 0.01, 6.0);
        var secondCorrespondences = InvokeComputeCorrespondences(controlPoints, firstRefinement, matches, templateKeypoints, searchKeypoints, identityHomography);
        var secondRefinement = InvokeEstimateTpsDeformation(firstRefinement, secondCorrespondences, 0.01, 6.0);

        SumPointwiseDistance(secondCorrespondences.templatePts, firstCorrespondences.templatePts).Should().BeGreaterThan(0.25);
        SumPointwiseDistance(secondRefinement, firstRefinement).Should().BeGreaterThan(0.25);
    }

    [Fact]
    public void ValidateParameters_WithValidParams_ShouldBeValid()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.6));
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 3));
        op.Parameters.Add(TestHelpers.CreateParameter("TPSLambda", 0.01));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidMinScore_ShouldBeInvalid()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", -0.1)); // 无效值

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithInvalidPyramidLevels_ShouldBeInvalid()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 0)); // 低于最小值

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithTooHighPyramidLevels_ShouldBeInvalid()
    {
        var op = new Operator("LocalDeformableMatching", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 10)); // 超过最大值

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Metadata_ShouldDisableFallbackByDefault()
    {
        var fallbackParam = typeof(LocalDeformableMatchingOperator)
            .GetCustomAttributes(typeof(OperatorParamAttribute), inherit: false)
            .Cast<OperatorParamAttribute>()
            .Single(attribute => attribute.Name == "EnableFallback");

        fallbackParam.DefaultValue.Should().Be(false);
    }

    [Fact]
    public void ValidateParameters_WhenEnableNmsIsFalse_ShouldIgnoreDirtyNmsThreshold()
    {
        var op = new Operator("LocalDeformableMatching_NmsOff", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("EnableNms", false, "bool"));
        op.Parameters.Add(TestHelpers.CreateParameter("NmsThreshold", 9.99, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WhenEnableNmsIsTrue_ShouldRejectInvalidNmsThreshold()
    {
        var op = new Operator("LocalDeformableMatching_NmsOn", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("EnableNms", true, "bool"));
        op.Parameters.Add(TestHelpers.CreateParameter("NmsThreshold", 1.5, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("TPSGridSize", 1)]
    [InlineData("TPSGridSize", 9)]
    [InlineData("MaxIterations", 0)]
    [InlineData("MaxIterations", 25)]
    [InlineData("MaxMatches", 0)]
    [InlineData("MaxMatches", 25)]
    public void ValidateParameters_WithInvalidIntBounds_ShouldBeInvalid(string paramName, int value)
    {
        var op = new Operator("LocalDeformableMatching_IntInvalid", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter(paramName, value, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithFloat32NaNInput_ShouldFailClosed()
    {
        var op = new Operator("LocalDeformableMatching_NaN", OperatorType.LocalDeformableMatching, 0, 0);
        using var scene = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0.5));
        scene.Set(10, 10, float.NaN);
        using var template = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.5));
        using var sceneWrap = new ImageWrapper(scene.Clone());
        using var templateWrap = new ImageWrapper(template.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrap,
            ["Template"] = templateWrap
        });

        result.IsSuccess.Should().BeFalse();
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithFloat32InfInput_ShouldFailClosed()
    {
        var op = new Operator("LocalDeformableMatching_Inf", OperatorType.LocalDeformableMatching, 0, 0);
        using var scene = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0.5));
        scene.Set(5, 5, float.PositiveInfinity);
        using var template = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.5));
        using var sceneWrap = new ImageWrapper(scene.Clone());
        using var templateWrap = new ImageWrapper(template.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrap,
            ["Template"] = templateWrap
        });

        result.IsSuccess.Should().BeFalse();
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_With16UAnd32FC3Inputs_ShouldProduceBgr8Visualization()
    {
        var op = new Operator("LocalDeformableMatching_MultiDepth", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 2, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.3, "double"));

        using var baseTemplate = CreatePatternTemplate();
        using var baseScene = CreateLocallyWarpedScene(baseTemplate);

        using var tmpl16 = new Mat();
        using var scene16 = new Mat();
        baseTemplate.ConvertTo(tmpl16, MatType.CV_16UC3, 257.0);
        baseScene.ConvertTo(scene16, MatType.CV_16UC3, 257.0);
        using (var sw = new ImageWrapper(scene16.Clone()))
        using (var tw = new ImageWrapper(tmpl16.Clone()))
        {
            var res16 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = sw, ["Template"] = tw });
            res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
            using var out16 = res16.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out16.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        using var tmpl32 = new Mat();
        using var scene32 = new Mat();
        baseTemplate.ConvertTo(tmpl32, MatType.CV_32FC3, 1.0 / 255.0);
        baseScene.ConvertTo(scene32, MatType.CV_32FC3, 1.0 / 255.0);
        using (var sw = new ImageWrapper(scene32.Clone()))
        using (var tw = new ImageWrapper(tmpl32.Clone()))
        {
            var res32 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = sw, ["Template"] = tw });
            res32.IsSuccess.Should().BeTrue(res32.ErrorMessage);
            using var out32 = res32.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            out32.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithParallelCandidatesAndNmsDisabled_ShouldMatchSerialDeterministically()
    {
        using var template = CreatePatternTemplate();
        using var scene = CreateLocallyWarpedScene(template);

        var opSerial = new Operator("LocalDeformableMatching_Serial", OperatorType.LocalDeformableMatching, 0, 0);
        opSerial.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 2, "int"));
        opSerial.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.05, "double"));
        opSerial.Parameters.Add(TestHelpers.CreateParameter("CandidateThreshold", 0.1, "double"));
        opSerial.Parameters.Add(TestHelpers.CreateParameter("EnableNms", false, "bool"));
        opSerial.Parameters.Add(TestHelpers.CreateParameter("NmsThreshold", 99.0, "double"));
        opSerial.Parameters.Add(TestHelpers.CreateParameter("ParallelCandidates", false, "bool"));

        var opParallel = new Operator("LocalDeformableMatching_Parallel", OperatorType.LocalDeformableMatching, 0, 0);
        opParallel.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 2, "int"));
        opParallel.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.05, "double"));
        opParallel.Parameters.Add(TestHelpers.CreateParameter("CandidateThreshold", 0.1, "double"));
        opParallel.Parameters.Add(TestHelpers.CreateParameter("EnableNms", false, "bool"));
        opParallel.Parameters.Add(TestHelpers.CreateParameter("NmsThreshold", 99.0, "double"));
        opParallel.Parameters.Add(TestHelpers.CreateParameter("ParallelCandidates", true, "bool"));

        using var s1 = new ImageWrapper(scene.Clone());
        using var t1 = new ImageWrapper(template.Clone());
        var resSerial = await _operator.ExecuteAsync(opSerial, new Dictionary<string, object> { ["Image"] = s1, ["Template"] = t1 });

        using var s2 = new ImageWrapper(scene.Clone());
        using var t2 = new ImageWrapper(template.Clone());
        var resParallel = await _operator.ExecuteAsync(opParallel, new Dictionary<string, object> { ["Image"] = s2, ["Template"] = t2 });

        resSerial.IsSuccess.Should().BeTrue(resSerial.ErrorMessage);
        resParallel.IsSuccess.Should().BeTrue(resParallel.ErrorMessage);
        Convert.ToInt32(resParallel.OutputData!["MatchCount"]).Should().Be(Convert.ToInt32(resSerial.OutputData!["MatchCount"]));
        Convert.ToDouble(resParallel.OutputData["Score"]).Should().BeApproximately(Convert.ToDouble(resSerial.OutputData["Score"]), 1e-6);
    }

    [Theory]
    [InlineData(20, 20, true)]
    [InlineData(10, 10, true)]
    [InlineData(9, 9, true)]
    [InlineData(8, 8, false)]
    [InlineData(5, 5, false)]
    [InlineData(20, 8, false)]
    [InlineData(8, 20, false)]
    [InlineData(4, 4, false)]
    [InlineData(0, 16, false)]
    public void CanDownsamplePyramidLevel_ShouldEnforceMinimumDimensionFloor(int width, int height, bool expected)
    {
        LocalDeformableMatchingOperator.CanDownsamplePyramidLevel(width, height).Should().Be(expected);
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithSmall20x20TemplateAndPyramidLevels6_ShouldClampPyramidSafelyWithoutException()
    {
        using var template = new Mat(20, 20, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(template, new Rect(2, 2, 7, 7), Scalar.White, -1);
        Cv2.Circle(template, new Point(14, 6), 3, new Scalar(200, 200, 200), -1);
        Cv2.Line(template, new Point(2, 17), new Point(17, 11), Scalar.White, 2);

        using var scene = new Mat(160, 160, MatType.CV_8UC3, Scalar.Black);
        using (var patch = new Mat(scene, new Rect(64, 64, template.Width, template.Height)))
        {
            template.CopyTo(patch);
        }

        // Verify BuildImagePyramid stops before dimensions collapse below 4x4 (20 -> 10 -> 5 = 3 levels).
        var buildImagePyramidMethod = typeof(LocalDeformableMatchingOperator).GetMethod(
            "BuildImagePyramid",
            BindingFlags.Instance | BindingFlags.NonPublic);
        buildImagePyramidMethod.Should().NotBeNull();
        var smallPyramid = (List<Mat>)buildImagePyramidMethod!.Invoke(_operator, new object[] { template, 6 })!;
        try
        {
            smallPyramid.Count.Should().Be(3);
            smallPyramid.Should().OnlyContain(level => level.Width >= 4 && level.Height >= 4);
        }
        finally
        {
            foreach (var level in smallPyramid)
            {
                level.Dispose();
            }
        }

        var op = new Operator("LocalDeformableMatching_SmallTemplateHighLevels", OperatorType.LocalDeformableMatching, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("PyramidLevels", 6, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("MinMatchScore", 0.2, "double"));
        op.Parameters.Add(TestHelpers.CreateParameter("CandidateThreshold", 0.2, "double"));

        using var sceneWrapper = new ImageWrapper(scene.Clone());
        using var templateWrapper = new ImageWrapper(template.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = sceneWrapper,
            ["Template"] = templateWrapper
        });
        using var outputImage = result.OutputData?["Image"] as IDisposable;

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKeys("Image", "IsMatch", "MatchCount", "FailureReason");
        result.OutputData!["FailureReason"].Should().BeOfType<string>()
            .Which.Should().NotStartWith("Exception:");
    }

    private static Mat CreatePatternTemplate()
    {
        var template = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(template, new Rect(12, 10, 28, 24), Scalar.White, -1);
        Cv2.Circle(template, new Point(84, 28), 14, Scalar.White, -1);
        Cv2.Line(template, new Point(8, 96), new Point(110, 68), new Scalar(180, 180, 180), 3);
        Cv2.Line(template, new Point(20, 54), new Point(92, 102), Scalar.White, 2);
        Cv2.Rectangle(template, new Rect(54, 62, 28, 18), new Scalar(120, 120, 120), -1);
        for (var index = 0; index < 5; index++)
        {
            Cv2.Line(template, new Point(4 + (index * 20), 0), new Point(4 + (index * 20), 119), new Scalar(40, 40, 40), 1);
        }

        return template;
    }

    private static Mat CreateLocallyWarpedScene(Mat template)
    {
        using var mapX = new Mat(template.Size(), MatType.CV_32FC1);
        using var mapY = new Mat(template.Size(), MatType.CV_32FC1);
        for (var y = 0; y < template.Rows; y++)
        {
            for (var x = 0; x < template.Cols; x++)
            {
                var offsetX = 3.0 * Math.Sin((Math.PI * y) / template.Rows);
                var offsetY = 2.0 * Math.Sin((Math.PI * x) / template.Cols) * Math.Exp(-Math.Pow((y - (template.Rows / 2.0)) / 40.0, 2));
                mapX.Set(y, x, (float)Math.Clamp(x - offsetX, 0, template.Cols - 1));
                mapY.Set(y, x, (float)Math.Clamp(y - offsetY, 0, template.Rows - 1));
            }
        }

        using var warped = new Mat();
        Cv2.Remap(template, warped, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        var scene = new Mat(260, 260, MatType.CV_8UC3, Scalar.Black);
        using var roi = new Mat(scene, new Rect(70, 80, warped.Width, warped.Height));
        warped.CopyTo(roi);
        return scene;
    }

    private (Point2f[] templatePts, Point2f[] searchPts) InvokeComputeCorrespondences(
        Point2f[] controlPoints,
        Point2f[] currentDeformedPoints,
        List<DMatch> matches,
        KeyPoint[] templateKeypoints,
        KeyPoint[] searchKeypoints,
        Mat homography)
    {
        var method = typeof(LocalDeformableMatchingOperator).GetMethod(
            "ComputeCorrespondences",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();
        return ((Point2f[] templatePts, Point2f[] searchPts))method!.Invoke(
            _operator,
            new object[] { matches, templateKeypoints, searchKeypoints, controlPoints, currentDeformedPoints, homography })!;
    }

    private Point2f[] InvokeEstimateTpsDeformation(
        Point2f[] evaluationPoints,
        (Point2f[] templatePts, Point2f[] searchPts) correspondences,
        double lambda,
        double maxDeformation)
    {
        var method = typeof(LocalDeformableMatchingOperator).GetMethod(
            "EstimateTPSDeformation",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();
        return (Point2f[])method!.Invoke(
            _operator,
            new object?[] { evaluationPoints, correspondences, lambda, maxDeformation, null })!;
    }

    private (double score, Mat occlusionMask, double meanError, double occlusionRate) InvokeComputeMatchScoreAndOcclusion(
        Mat warpedImage,
        Mat warpedMask,
        Mat searchImage,
        double occlusionThreshold)
    {
        var method = typeof(LocalDeformableMatchingOperator).GetMethod(
            "ComputeMatchScoreAndOcclusion",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();
        return ((double score, Mat occlusionMask, double meanError, double occlusionRate))method!.Invoke(
            _operator,
            new object[] { warpedImage, warpedMask, searchImage, occlusionThreshold })!;
    }

    private static double SumPointwiseDistance(IReadOnlyList<Point2f> left, IReadOnlyList<Point2f> right)
    {
        left.Count.Should().Be(right.Count);

        var totalDistance = 0.0;
        for (var index = 0; index < left.Count; index++)
        {
            var dx = left[index].X - right[index].X;
            var dy = left[index].Y - right[index].Y;
            totalDistance += Math.Sqrt((dx * dx) + (dy * dy));
        }

        return totalDistance;
    }

    private static ImageWrapper CreateFeatureRichImage()
    {
        // 创建包含丰富特征的图像
        var mat = new Mat(400, 400, MatType.CV_8UC3, Scalar.Gray);

        // 添加一些几何形状以产生特征
        Cv2.Rectangle(mat, new Rect(50, 50, 100, 100), Scalar.Black, -1);
        Cv2.Rectangle(mat, new Rect(200, 150, 120, 80), Scalar.White, -1);
        Cv2.Circle(mat, new Point(300, 300), 50, Scalar.Black, -1);
        Cv2.Circle(mat, new Point(150, 300), 30, Scalar.White, -1);

        // 添加线条纹理
        for (int i = 0; i < 8; i++)
        {
            Cv2.Line(mat, new Point(i * 50, 0), new Point(i * 50, 400), Scalar.DarkGray, 2);
            Cv2.Line(mat, new Point(0, i * 50), new Point(400, i * 50), Scalar.DarkGray, 2);
        }

        return new ImageWrapper(mat);
    }

    [WindowsOnlyFact]
    public void ComputeMaskedCorrelation_WithOffsetRoiAndOutsideNoise_ShouldMatchExactPearsonOnVisiblePixels()
    {
        using var warped = new Mat(120, 160, MatType.CV_8UC1, Scalar.All(250));
        using var search = new Mat(120, 160, MatType.CV_8UC1, Scalar.All(10));
        using var mask = new Mat(120, 160, MatType.CV_8UC1, Scalar.All(0));

        // 仅在 (30, 40, 20, 20) 有效区域写入线性相关信号，区域外全为强干扰
        for (var y = 40; y < 60; y++)
        {
            for (var x = 30; x < 50; x++)
            {
                var v = (byte)(((x - 30) * 5) + ((y - 40) * 3) + 20);
                warped.Set(y, x, v);
                search.Set(y, x, (byte)Math.Min(255, v + 15));
                mask.Set(y, x, (byte)255);
            }
        }

        var corr = LocalDeformableMatchingOperator.ComputeMaskedCorrelation(warped, search, mask);
        corr.Should().BeApproximately(1.0, 1e-6);

        // 掩膜全零或尺寸不匹配时安全返回 0
        using var emptyMask = new Mat(120, 160, MatType.CV_8UC1, Scalar.All(0));
        LocalDeformableMatchingOperator.ComputeMaskedCorrelation(warped, search, emptyMask).Should().Be(0.0);

        using var wrongSize = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(255));
        LocalDeformableMatchingOperator.ComputeMaskedCorrelation(warped, wrongSize, mask).Should().Be(0.0);
    }

    [WindowsOnlyFact]
    public void EstimateTPSDeformation_AcrossMultipleIterations_ShouldClampCumulativeDriftToBaseline()
    {
        var method = typeof(LocalDeformableMatchingOperator).GetMethod(
            "EstimateTPSDeformation",
            BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        var baseline = new[]
        {
            new Point2f(0f, 0f),
            new Point2f(20f, 0f),
            new Point2f(0f, 20f),
            new Point2f(20f, 20f)
        };
        var current = baseline.ToArray();
        const double maxDeformation = 5.0;

        // 连续 4 轮施加同方向大位移目标（+12px），传入 baseline 作为 clampReferencePoints 后累计漂移不得超过 5px
        for (var iter = 0; iter < 4; iter++)
        {
            var targets = current.Select(p => new Point2f(p.X + 12f, p.Y)).ToArray();
            var correspondences = (current.ToArray(), targets);
            current = (Point2f[])method!.Invoke(
                _operator,
                new object?[] { current, correspondences, 0.01, maxDeformation, baseline })!;
        }

        for (var i = 0; i < baseline.Length; i++)
        {
            var dx = current[i].X - baseline[i].X;
            var dy = current[i].Y - baseline[i].Y;
            Math.Sqrt((dx * dx) + (dy * dy)).Should().BeLessThanOrEqualTo(maxDeformation + 1e-3);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_ShouldPropagateOperationCanceledException()
    {
        var op = new Operator("LocalDeformable_Cancel", OperatorType.LocalDeformableMatching, 0, 0);
        using var template = CreatePatternTemplate();
        using var scene = template.Clone();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => _operator.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(scene),
                ["Template"] = new ImageWrapper(template)
            },
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
