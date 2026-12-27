// TemplateMatchOperatorTests.cs
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class TemplateMatchOperatorTests
{
    private readonly TemplateMatchOperator _operator;

    public TemplateMatchOperatorTests()
    {
        _operator = new TemplateMatchOperator(Substitute.For<ILogger<TemplateMatchOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeTemplateMatching()
    {
        _operator.OperatorType.Should().Be(OperatorType.TemplateMatching);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.TemplateMatching, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutTemplate_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.TemplateMatching, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithTemplate_ShouldKeepOutputImageUsable()
    {
        var op = new Operator("test", OperatorType.TemplateMatching, 0, 0);

        using var src = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(src, new Rect(30, 30, 40, 40), Scalar.White, -1);

        using var templateRoi = new Mat(src, new Rect(30, 30, 40, 40));
        using var template = templateRoi.Clone();

        var inputs = new Dictionary<string, object>
        {
            { "Image", src.ToBytes(".png") },
            { "Template", template.ToBytes(".png") }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKeys("SubpixelOffsetX", "SubpixelOffsetY", "PeakCurvature");
        Convert.ToDouble(result.OutputData!["SubpixelOffsetX"]).Should().BeInRange(-0.5, 0.5);
        Convert.ToDouble(result.OutputData["SubpixelOffsetY"]).Should().BeInRange(-0.5, 0.5);
        Convert.ToDouble(result.OutputData["PeakCurvature"]).Should().BeGreaterThanOrEqualTo(0.0);

        var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outputBytes = outputImage.GetBytes();
        outputBytes.Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.TemplateMatching, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithMismatchedTemplate_ShouldExposeFailureReason()
    {
        var op = new Operator("test", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.95, "double"));

        using var src = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(src, new Point(60, 60), 18, Scalar.White, -1);

        using var template = new Mat(40, 40, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(template, new Rect(4, 4, 32, 32), Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        result.OutputData["FailureReason"].Should().Be("No match above threshold.");
        result.OutputData["Method"].Should().Be("CCoeffNormed");
    }

    [Fact]
    public async Task ExecuteAsync_WithRoiExcludingTarget_ShouldReturnNoMatch()
    {
        var op = new Operator("template_roi", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiHeight", 60, "int"));

        using var src = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        CopyTemplate(src, template, 110, 110);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_WithMask_ShouldRestrictAllowedMatchRegion()
    {
        var op = new Operator("template_mask", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", 1, "int"));

        using var src = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        using var mask = new Mat(180, 180, MatType.CV_8UC1, Scalar.Black);

        CopyTemplate(src, template, 20, 20);
        CopyTemplate(src, template, 100, 110);
        Cv2.Rectangle(mask, new Rect(95, 105, 50, 50), Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png"),
            ["Mask"] = mask.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        var position = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        position.X.Should().BeGreaterThan(110);
        position.Y.Should().BeGreaterThan(120);
    }

    [Fact]
    public async Task ExecuteAsync_WithMaskExcludingAllCandidates_ShouldReturnFailureContract()
    {
        var op = new Operator("template_mask_blocked", OperatorType.TemplateMatching, 0, 0);

        using var src = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        using var mask = new Mat(180, 180, MatType.CV_8UC1, Scalar.Black);

        CopyTemplate(src, template, 80, 70);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png"),
            ["Mask"] = mask.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        result.OutputData["MatchCount"].Should().Be(0);
        result.OutputData["FailureReason"].Should().Be("No match above threshold.");
    }

    [Fact]
    public async Task ExecuteAsync_WithRoiAndNonOverlappingMask_ShouldTreatSearchAreaAsBlocked()
    {
        var op = new Operator("template_roi_mask_disjoint", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", 90, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", 80, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", 80, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiHeight", 80, "int"));

        using var src = new Mat(220, 220, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        using var mask = new Mat(40, 40, MatType.CV_8UC1, Scalar.White);

        CopyTemplate(src, template, 108, 96);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png"),
            ["Mask"] = mask.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        result.OutputData["MatchCount"].Should().Be(0);
        result.OutputData["FailureReason"].Should().Be("No match above threshold.");
    }

    [Fact]
    public async Task ExecuteAsync_WithLowContrastFilledTemplate_ShouldStillMatch()
    {
        var op = new Operator("template_low_contrast_pad", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.95, "double"));

        using var src = new Mat(180, 180, MatType.CV_8UC3, new Scalar(120, 120, 120));
        using var template = CreateLowContrastPadTemplate();
        CopyTemplate(src, template, 68, 74);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["FailureReason"].Should().Be(string.Empty);
        var position = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        position.X.Should().BeApproximately(86, 1.0);
        position.Y.Should().BeApproximately(92, 1.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMultipleSeparatedTargets_ShouldReturnDistinctMatches()
    {
        var op = new Operator("template_multi", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", 2, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.75, "double"));

        using var src = new Mat(220, 220, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        CopyTemplate(src, template, 20, 25);
        CopyTemplate(src, template, 150, 135);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["MatchCount"].Should().Be(2);

        var matches = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Select(match => match["Position"].Should().BeOfType<Position>().Subject)
            .OrderBy(position => position.X)
            .ToList();

        matches.Should().HaveCount(2);
        matches[0].X.Should().BeApproximately(36, 1.0);
        matches[0].Y.Should().BeApproximately(41, 1.0);
        matches[1].X.Should().BeApproximately(166, 1.0);
        matches[1].Y.Should().BeApproximately(151, 1.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithBroadPrimaryPeak_ShouldKeepRoomForSecondaryTarget()
    {
        var op = new Operator("template_plateau_multi", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCorrNormed", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.78, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", 2, "int"));

        using var src = new Mat(260, 260, MatType.CV_8UC3, new Scalar(40, 40, 40));
        using var template = CreateBroadPeakTemplate();
        using var weakerTarget = template.Clone();
        Cv2.Rectangle(weakerTarget, new Rect(44, 20, 12, 18), new Scalar(70, 70, 70), -1);

        CopyTemplate(src, template, 22, 28);
        CopyTemplate(src, weakerTarget, 154, 148);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["MatchCount"].Should().Be(2);

        var matches = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Select(match => match["Position"].Should().BeOfType<Position>().Subject)
            .OrderBy(position => position.X)
            .ToList();

        matches.Should().HaveCount(2);
        matches[0].X.Should().BeApproximately(58, 2.0);
        matches[0].Y.Should().BeApproximately(64, 2.0);
        matches[1].X.Should().BeApproximately(190, 2.0);
        matches[1].Y.Should().BeApproximately(184, 2.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithGradientDomainAndRoiMask_ShouldUseGlobalCoordinates()
    {
        var op = new Operator("template_gradient_roi_mask", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Gradient", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.45, "double"));
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", 60, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiY", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", 120, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiHeight", 120, "int"));

        using var src = new Mat(220, 220, MatType.CV_8UC3, new Scalar(20, 20, 20));
        using var template = CreatePatternTemplate();
        using var shifted = template.Clone();
        using var mask = new Mat(220, 220, MatType.CV_8UC1, Scalar.Black);

        shifted.ConvertTo(shifted, shifted.Type(), 1.2, 40);
        CopyTemplate(src, shifted, 96, 88);
        Cv2.Rectangle(mask, new Rect(90, 82, 50, 50), Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png"),
            ["Mask"] = mask.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["Method"].Should().Be("CCoeffNormed:Gradient");
        var position = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        position.X.Should().BeApproximately(112, 1.5);
        position.Y.Should().BeApproximately(104, 1.5);
    }

    [Fact]
    public async Task ExecuteAsync_WithEdgeDomain_ShouldHandleBrightnessShift()
    {
        var op = new Operator("template_edge", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Edge", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.55, "double"));

        using var template = CreatePatternTemplate();
        using var src = new Mat(180, 180, MatType.CV_8UC3, new Scalar(30, 30, 30));
        using var shifted = template.Clone();
        shifted.ConvertTo(shifted, shifted.Type(), 0.5, 120);
        CopyTemplate(src, shifted, 70, 60);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["Method"].Should().Be("CCoeffNormed:Edge");
    }

    [Fact]
    public async Task ExecuteAsync_WithPoseSearchRotationScale_ShouldReportPose()
    {
        var op = new Operator("template_pose_search", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.55, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", -10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 20.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 0.9, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 1.1, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", 0.05, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 3, "int"));

        using var template = CreatePatternTemplate();
        using var transformed = TransformTemplate(template, 6.0, 1.05);
        using var transformedMask = TransformTemplateMask(template.Size(), 6.0, 1.05);
        using var src = new Mat(220, 220, MatType.CV_8UC3, new Scalar(128, 128, 128));
        CopyTemplate(src, transformed, transformedMask, 76, 84);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["PoseSearchEnabled"].Should().Be(true);
        Convert.ToInt32(result.OutputData["PyramidLevels"]).Should().Be(3);
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(6.0, 4.1);
        Convert.ToDouble(result.OutputData["Scale"]).Should().BeApproximately(1.05, 0.051);

        var position = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        position.X.Should().BeApproximately(76 + transformed.Width / 2.0, 1.5);
        position.Y.Should().BeApproximately(84 + transformed.Height / 2.0, 1.5);
        Convert.ToInt32(result.OutputData["MatchedTemplateWidth"]).Should().BeInRange(transformed.Width - 3, transformed.Width + 3);
        Convert.ToInt32(result.OutputData["MatchedTemplateHeight"]).Should().BeInRange(transformed.Height - 3, transformed.Height + 3);
    }

    [Fact]
    public async Task ExecuteAsync_WithPoseSearchNoMatch_ShouldPreservePoseDiagnostics()
    {
        var op = new Operator("template_pose_search_no_match", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.99, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", -12.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 24.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 3.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 0.85, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 1.15, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", 0.05, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 3, "int"));

        using var src = new Mat(120, 120, MatType.CV_8UC3, new Scalar(80, 80, 80));
        Cv2.Circle(src, new Point(60, 60), 18, new Scalar(170, 170, 170), -1);
        using var template = CreatePatternTemplate();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        result.OutputData["PoseSearchEnabled"].Should().Be(true);
        Convert.ToInt32(result.OutputData["PyramidLevels"]).Should().Be(3);
        Convert.ToDouble(result.OutputData["AngleStep"]).Should().Be(3.0);
        Convert.ToDouble(result.OutputData["ScaleMin"]).Should().Be(0.85);
        Convert.ToDouble(result.OutputData["ScaleMax"]).Should().Be(1.15);
    }

    [Theory]
    [InlineData("SqDiff")]
    [InlineData("SqDiffNormed")]
    public async Task ExecuteAsync_WithSqDiffMethods_ShouldExposeCanonicalAndRawScores(string method)
    {
        var op = new Operator($"template_{method}", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.98, "double"));

        using var src = new Mat(160, 160, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        CopyTemplate(src, template, 52, 48);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData.Should().ContainKeys("Score", "NormalizedScore", "RawResponse");

        var score = Convert.ToDouble(result.OutputData["Score"]);
        var normalizedScore = Convert.ToDouble(result.OutputData["NormalizedScore"]);
        var rawResponse = Convert.ToDouble(result.OutputData["RawResponse"]);

        score.Should().BeApproximately(normalizedScore, 1e-6);
        normalizedScore.Should().BeGreaterThan(0.98);
        rawResponse.Should().BeGreaterThanOrEqualTo(0.0);
        if (method == "SqDiffNormed")
        {
            rawResponse.Should().BeInRange(0.0, 0.02);
        }
        else
        {
            // OpenCV FFT-based CV_32F SqDiff can produce ~10.0 float32 rounding residual on ARM64 vs x86 (~1e-7 relative to full-scale 1e8).
            rawResponse.Should().BeLessThan(20.0);
        }

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["NormalizedScore"]).Should().BeApproximately(normalizedScore, 1e-6);
        Convert.ToDouble(match["RawResponse"]).Should().BeApproximately(rawResponse, 1e-6);
    }

    [Theory]
    [InlineData("SqDiff")]
    [InlineData("SqDiffNormed")]
    public async Task ExecuteAsync_WithSqDiffMethodsAndMismatchedTemplate_ShouldRespectThreshold(string method)
    {
        var op = new Operator($"template_{method}_negative", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.95, "double"));

        using var src = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(src, new Point(60, 60), 18, Scalar.White, -1);

        using var template = new Mat(40, 40, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(template, new Rect(4, 4, 32, 32), Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        Convert.ToDouble(result.OutputData["NormalizedScore"]).Should().Be(0.0);
        Convert.ToDouble(result.OutputData["RawResponse"]).Should().Be(0.0);
    }


    [Fact]
    public async Task ExecuteAsync_WithGradientVectorDomain_ShouldResistGlareLowContrastAndOcclusion()
    {
        using var template = CreateIndustrialWorkpieceTemplate(140);
        const int gtX = 360;
        const int gtY = 255;

        // 1. Specular glare + non-uniform illumination ramp
        using var glareScene = CreateIndustrialScene(template, 640, 480, gtX, gtY, 0.0);
        ApplySpecularGlareAndRamp(glareScene, gtX, gtY);
        var glareResult = await RunGradientVectorMatchAsync(glareScene, template, threshold: 0.80);
        using (glareResult.OutputData?["Image"] as IDisposable)
        {
            glareResult.IsSuccess.Should().BeTrue(glareResult.ErrorMessage);
            glareResult.OutputData!["IsMatch"].Should().Be(true);
            glareResult.OutputData["Method"].Should().Be("CCorr:GradientVector");
            glareResult.OutputData["Domain"].Should().Be("GradientVector");
            Convert.ToDouble(glareResult.OutputData["Score"]).Should().BeGreaterThan(0.85);
            var glarePos = glareResult.OutputData["Position"].Should().BeOfType<Position>().Subject;
            glarePos.X.Should().BeApproximately(gtX, 2.0);
            glarePos.Y.Should().BeApproximately(gtY, 2.0);
        }

        // 2. Low contrast + defocus blur
        using var lowContrastScene = CreateIndustrialScene(template, 640, 480, gtX, gtY, 0.0);
        lowContrastScene.ConvertTo(lowContrastScene, MatType.CV_8UC1, 0.22, 70.0);
        Cv2.GaussianBlur(lowContrastScene, lowContrastScene, new Size(5, 5), 1.4);
        var lowContrastResult = await RunGradientVectorMatchAsync(lowContrastScene, template, threshold: 0.80);
        using (lowContrastResult.OutputData?["Image"] as IDisposable)
        {
            lowContrastResult.IsSuccess.Should().BeTrue(lowContrastResult.ErrorMessage);
            lowContrastResult.OutputData!["IsMatch"].Should().Be(true);
            Convert.ToDouble(lowContrastResult.OutputData["Score"]).Should().BeGreaterThan(0.80);
            var lcPos = lowContrastResult.OutputData["Position"].Should().BeOfType<Position>().Subject;
            lcPos.X.Should().BeApproximately(gtX, 2.0);
            lcPos.Y.Should().BeApproximately(gtY, 2.0);
        }

        // 3. ~25% partial occlusion + scratches
        using var occludedScene = CreateIndustrialScene(template, 640, 480, gtX, gtY, 0.0);
        Cv2.Rectangle(occludedScene, new Rect(gtX - 70, gtY + 8, 82, 62), new Scalar(30), -1);
        Cv2.Line(occludedScene, new Point(gtX - 48, gtY - 36), new Point(gtX + 50, gtY + 14), new Scalar(230), 2, LineTypes.AntiAlias);
        var occResult = await RunGradientVectorMatchAsync(occludedScene, template, threshold: 0.55);
        using (occResult.OutputData?["Image"] as IDisposable)
        {
            occResult.IsSuccess.Should().BeTrue(occResult.ErrorMessage);
            occResult.OutputData!["IsMatch"].Should().Be(true);
            var occPos = occResult.OutputData["Position"].Should().BeOfType<Position>().Subject;
            occPos.X.Should().BeApproximately(gtX, 2.5);
            occPos.Y.Should().BeApproximately(gtY, 2.5);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithSpatialPyramidPoseSearch_ShouldLocateRotatedPartAccuratelyAndFast()
    {
        using var template = CreateIndustrialWorkpieceTemplate(140);
        const int gtX = 360;
        const int gtY = 255;
        const double gtAngle = 14.0;

        using var scene = CreateIndustrialScene(template, 640, 480, gtX, gtY, gtAngle);
        ApplySpecularGlareAndRamp(scene, gtX, gtY);

        var op = new Operator("template_pose_pyramid_perf", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Domain", "GradientVector", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.70, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", -20.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 40.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", 0.05, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 3, "int"));

        // Warmup JIT & OpenCV thread pool
        using (var warmImg = new ImageWrapper(scene.Clone()))
        using (var warmTpl = new ImageWrapper(template.Clone()))
        {
            var warmup = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = warmImg,
                ["Template"] = warmTpl
            });
            using var _ = warmup.OutputData?["Image"] as IDisposable;
            warmup.IsSuccess.Should().BeTrue(warmup.ErrorMessage);
        }

        using var imgInput = new ImageWrapper(scene.Clone());
        using var tplInput = new ImageWrapper(template.Clone());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = imgInput,
            ["Template"] = tplInput
        });
        sw.Stop();

        using var outputImage = result.OutputData?["Image"] as IDisposable;
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeGreaterThan(0.75);
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(gtAngle, 1.5);
        var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        pos.X.Should().BeApproximately(gtX, 2.5);
        pos.Y.Should().BeApproximately(gtY, 2.5);
        if (string.Equals(Environment.GetEnvironmentVariable("CV_STRICT_PERF"), "1", StringComparison.Ordinal))
        {
            sw.ElapsedMilliseconds.Should().BeLessThan(500, $"Actual spatial pyramid runtime was {sw.ElapsedMilliseconds}ms");
        }
        Console.WriteLine($"[PERF] Spatial Pyramid NGVC (41 angles, 640x480, 140x140): {sw.ElapsedMilliseconds} ms, Score={Convert.ToDouble(result.OutputData["Score"]):F3}, Angle={Convert.ToDouble(result.OutputData["Angle"]):F1}");
    }

    [Fact]
    public async Task ExecuteAsync_WithEdgeDomainPoseSearchPyramid_ShouldFallbackAndFindMatch()
    {
        using var template = CreateIndustrialWorkpieceTemplate(120);
        const int gtX = 320;
        const int gtY = 220;
        const double gtAngle = 10.0;

        using var scene = CreateIndustrialScene(template, 520, 400, gtX, gtY, gtAngle);

        var op = new Operator("template_edge_pose_pyramid", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Edge", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.50, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 20.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", 0.05, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 3, "int"));

        using var imgInput = new ImageWrapper(scene.Clone());
        using var tplInput = new ImageWrapper(template.Clone());
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = imgInput,
            ["Template"] = tplInput
        });
        using var outputImage = result.OutputData?["Image"] as IDisposable;

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(gtAngle, 2.0);
        var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        pos.X.Should().BeApproximately(gtX, 3.0);
        pos.Y.Should().BeApproximately(gtY, 3.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithSpatialPyramidAndMultipleDecoys_ShouldNotPruneTrueTarget()
    {
        using var template = CreateIndustrialWorkpieceTemplate(120);
        const int gtX = 480;
        const int gtY = 240;
        const double gtAngle = 12.0;

        using var scene = CreateIndustrialScene(template, 640, 480, gtX, gtY, gtAngle);

        // Place two decoy parts sharing the outer silhouette/pocket but missing inner fine details.
        using var decoy = CreateDecoyWorkpiece(120);
        CopyTemplate(scene, decoy, 60, 80);
        CopyTemplate(scene, decoy, 220, 260);

        var op = new Operator("template_pose_pyramid_decoys", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Domain", "GradientVector", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.70, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", 1, "int"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", -16.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 32.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", 0.05, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 3, "int"));

        using var imgInput = new ImageWrapper(scene.Clone());
        using var tplInput = new ImageWrapper(template.Clone());
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = imgInput,
            ["Template"] = tplInput
        });
        using var outputImage = result.OutputData?["Image"] as IDisposable;

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Angle"]).Should().BeApproximately(gtAngle, 2.0);
        var pos = result.OutputData["Position"].Should().BeOfType<Position>().Subject;
        pos.X.Should().BeApproximately(gtX, 3.0);
        pos.Y.Should().BeApproximately(gtY, 3.0);
    }

    private async Task<ClearVision.Product.Core.Operators.OperatorExecutionOutput> RunGradientVectorMatchAsync(Mat scene, Mat template, double threshold)
    {
        var op = new Operator("template_ngvc", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Domain", "GradientVector", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", threshold, "double"));
        using var imgInput = new ImageWrapper(scene.Clone());
        using var tplInput = new ImageWrapper(template.Clone());
        return await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = imgInput,
            ["Template"] = tplInput
        });
    }

    private static Mat CreateDecoyWorkpiece(int size)
    {
        var decoy = new Mat(size, size, MatType.CV_8UC1, new Scalar(115));
        const int m = 16;
        const int c = 22;
        var pts = new[]
        {
            new Point(m + c, m), new Point(size - m - c, m),
            new Point(size - m, m + c), new Point(size - m, size - m - c),
            new Point(size - m - c, size - m), new Point(m + c, size - m),
            new Point(m, size - m - c), new Point(m, m + c)
        };
        Cv2.FillPoly(decoy, new[] { pts }, new Scalar(185));
        Cv2.Polylines(decoy, new[] { pts }, true, new Scalar(65), 2, LineTypes.AntiAlias);
        Cv2.Rectangle(decoy, new Rect(34, 34, size - 68, size - 68), new Scalar(145), -1);
        Cv2.Rectangle(decoy, new Rect(34, 34, size - 68, size - 68), new Scalar(75), 2, LineTypes.AntiAlias);
        Cv2.GaussianBlur(decoy, decoy, new Size(3, 3), 0.7);
        return decoy;
    }

    private static Mat CreateIndustrialWorkpieceTemplate(int size)
    {
        var tpl = new Mat(size, size, MatType.CV_8UC1, new Scalar(115));
        var cx = size / 2;
        var cy = size / 2;
        const int m = 16;
        const int c = 22;
        var pts = new[]
        {
            new Point(m + c, m), new Point(size - m - c, m),
            new Point(size - m, m + c), new Point(size - m, size - m - c),
            new Point(size - m - c, size - m), new Point(m + c, size - m),
            new Point(m, size - m - c), new Point(m, m + c)
        };
        Cv2.FillPoly(tpl, new[] { pts }, new Scalar(185));
        Cv2.Polylines(tpl, new[] { pts }, true, new Scalar(65), 2, LineTypes.AntiAlias);
        Cv2.Rectangle(tpl, new Rect(34, 34, size - 68, size - 68), new Scalar(145), -1);
        Cv2.Rectangle(tpl, new Rect(34, 34, size - 68, size - 68), new Scalar(75), 2, LineTypes.AntiAlias);
        Cv2.Circle(tpl, new Point(cx, cy), 22, new Scalar(200), -1, LineTypes.AntiAlias);
        Cv2.Circle(tpl, new Point(cx, cy), 22, new Scalar(70), 2, LineTypes.AntiAlias);
        Cv2.Circle(tpl, new Point(cx, cy), 11, new Scalar(55), -1, LineTypes.AntiAlias);
        Cv2.Rectangle(tpl, new Rect(cx - 6, 16, 12, 20), new Scalar(60), -1);
        foreach (var (hx, hy) in new[] { (32, 32), (size - 32, 32), (32, size - 32) })
        {
            Cv2.Circle(tpl, new Point(hx, hy), 7, new Scalar(50), -1, LineTypes.AntiAlias);
            Cv2.Circle(tpl, new Point(hx, hy), 7, new Scalar(215), 1, LineTypes.AntiAlias);
        }
        Cv2.Line(tpl, new Point(size - 48, size - 28), new Point(size - 26, size - 28), new Scalar(235), 3, LineTypes.AntiAlias);
        Cv2.Line(tpl, new Point(size - 28, size - 48), new Point(size - 28, size - 26), new Scalar(235), 3, LineTypes.AntiAlias);
        Cv2.GaussianBlur(tpl, tpl, new Size(3, 3), 0.7);
        return tpl;
    }

    private static Mat CreateIndustrialScene(Mat template, int width, int height, int centerX, int centerY, double angleDeg)
    {
        var scene = new Mat(height, width, MatType.CV_8UC1, new Scalar(112));
        Cv2.Rectangle(scene, new Rect(0, 25, width, 17), new Scalar(82), -1);
        Cv2.Rectangle(scene, new Rect(0, height - 40, width, 18), new Scalar(82), -1);
        if (Math.Abs(angleDeg) < 1e-6)
        {
            CopyTemplate(scene, template, centerX - template.Width / 2, centerY - template.Height / 2);
        }
        else
        {
            using var rot = TransformTemplate(template, angleDeg, 1.0);
            using var mask = TransformTemplateMask(template.Size(), angleDeg, 1.0);
            CopyTemplate(scene, rot, mask, centerX - rot.Width / 2, centerY - rot.Height / 2);
        }
        return scene;
    }

    private static void ApplySpecularGlareAndRamp(Mat img, int centerX, int centerY)
    {
        for (var y = 0; y < img.Rows; y++)
        {
            for (var x = 0; x < img.Cols; x++)
            {
                var ramp = 0.65 + 0.65 * ((double)x / img.Cols);
                var dx = x - (centerX + 22);
                var dy = y - (centerY - 18);
                var glare = 220.0 * Math.Exp(-((dx * dx) / (2.0 * 28.0 * 28.0) + (dy * dy) / (2.0 * 22.0 * 22.0)));
                var v = Math.Clamp(img.At<byte>(y, x) * ramp + glare, 0.0, 255.0);
                img.Set(y, x, (byte)Math.Round(v));
            }
        }
        Cv2.Line(img, new Point(480, 90), new Point(575, 130), new Scalar(255), 4);
        Cv2.Circle(img, new Point(540, 380), 18, new Scalar(255), -1);
    }

    private static Mat CreatePatternTemplate()
    {
        var mat = new Mat(32, 32, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(4, 4, 24, 24), Scalar.White, -1);
        Cv2.Line(mat, new Point(4, 16), new Point(28, 16), Scalar.Black, 2);
        Cv2.Circle(mat, new Point(16, 10), 4, Scalar.Black, -1);
        return mat;
    }

    private static Mat CreateLowContrastPadTemplate()
    {
        var mat = new Mat(36, 36, MatType.CV_8UC3, new Scalar(120, 120, 120));
        Cv2.Rectangle(mat, new Rect(4, 4, 28, 28), new Scalar(126, 126, 126), -1);
        return mat;
    }

    private static Mat CreateBroadPeakTemplate()
    {
        var mat = new Mat(72, 72, MatType.CV_8UC3, new Scalar(40, 40, 40));
        Cv2.Rectangle(mat, new Rect(6, 6, 60, 60), new Scalar(220, 220, 220), -1);
        Cv2.Rectangle(mat, new Rect(18, 18, 12, 12), new Scalar(70, 70, 70), -1);
        return mat;
    }

    private static void CopyTemplate(Mat scene, Mat template, int x, int y)
    {
        using var roi = new Mat(scene, new Rect(x, y, template.Width, template.Height));
        template.CopyTo(roi);
    }

    private static void CopyTemplate(Mat scene, Mat template, Mat mask, int x, int y)
    {
        using var roi = new Mat(scene, new Rect(x, y, template.Width, template.Height));
        template.CopyTo(roi, mask);
    }

    private static Mat TransformTemplate(Mat src, double angle, double scale)
    {
        var center = new Point2f(src.Width / 2f, src.Height / 2f);
        using var matrix = Cv2.GetRotationMatrix2D(center, angle, scale);
        var m00 = matrix.Get<double>(0, 0);
        var m01 = matrix.Get<double>(0, 1);
        var m10 = matrix.Get<double>(1, 0);
        var m11 = matrix.Get<double>(1, 1);
        var boundWidth = Math.Max(1, (int)Math.Ceiling((src.Width * Math.Abs(m00)) + (src.Height * Math.Abs(m01))));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((src.Width * Math.Abs(m10)) + (src.Height * Math.Abs(m11))));
        matrix.Set(0, 2, matrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        matrix.Set(1, 2, matrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        var transformed = new Mat();
        Cv2.WarpAffine(src, transformed, matrix, new Size(boundWidth, boundHeight), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        return transformed;
    }

    private static Mat TransformTemplateMask(Size sourceSize, double angle, double scale)
    {
        var center = new Point2f(sourceSize.Width / 2f, sourceSize.Height / 2f);
        using var matrix = Cv2.GetRotationMatrix2D(center, angle, scale);
        var m00 = matrix.Get<double>(0, 0);
        var m01 = matrix.Get<double>(0, 1);
        var m10 = matrix.Get<double>(1, 0);
        var m11 = matrix.Get<double>(1, 1);
        var boundWidth = Math.Max(1, (int)Math.Ceiling((sourceSize.Width * Math.Abs(m00)) + (sourceSize.Height * Math.Abs(m01))));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((sourceSize.Width * Math.Abs(m10)) + (sourceSize.Height * Math.Abs(m11))));
        matrix.Set(0, 2, matrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        matrix.Set(1, 2, matrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        using var sourceMask = new Mat(sourceSize, MatType.CV_8UC1, Scalar.White);
        var transformed = new Mat();
        Cv2.WarpAffine(sourceMask, transformed, matrix, new Size(boundWidth, boundHeight), InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.Black);
        return transformed;
    }

    // ---- Added B9 depth-audit tests (all existing tests above preserved verbatim) ----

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

    [Fact]
    public void ValidateParameters_WithUnknownMethodOrDomain_ShouldReturnInvalid()
    {
        var badMethodOp = new Operator("tm_bad_method", OperatorType.TemplateMatching, 0, 0);
        badMethodOp.AddParameter(TestHelpers.CreateParameter("Method", "InvalidMethod", "string"));
        _operator.ValidateParameters(badMethodOp).IsValid.Should().BeFalse();

        var badDomainOp = new Operator("tm_bad_domain", OperatorType.TemplateMatching, 0, 0);
        badDomainOp.AddParameter(TestHelpers.CreateParameter("Domain", "InvalidDomain", "string"));
        _operator.ValidateParameters(badDomainOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithDirtyInactiveConditionalParams_ShouldRemainValid()
    {
        var op = new Operator("tm_dirty_inactive", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseRoi", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("RoiX", -99, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RoiWidth", -10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("OriginMode", "Center", "string"));
        op.AddParameter(TestHelpers.CreateParameter("OriginX", "NaN", "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 3.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 0.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 99, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithFrameworkInjectedParametersButMissingRequiredPorts_ShouldFailOnMissingImageNotInjectedParams()
    {
        var op = new Operator("tm_flow_injected", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.8, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCoeffNormed", "enum"));
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Threshold"] = 0.8,
            ["Method"] = "CCoeffNormed",
            ["__spatial_context"] = "ctx"
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("未提供输入图像");
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithFlowExecutorInjectedParametersInInputs_ShouldMatchSuccessfully()
    {
        using var tpl = CreatePatternTemplate();
        using var src = new Mat(140, 140, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(src, tpl, 48, 52);

        var op = new Operator("tm_flow_e2e", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.75, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCoeffNormed", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Gray", "enum"));

        var flowInputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Threshold"] = 0.75,
            ["Method"] = "CCoeffNormed",
            ["Domain"] = "Gray",
            ["__spatial_context"] = "propagated-ctx",
            ["Image"] = new ImageWrapper(src.Clone()),
            ["Template"] = new ImageWrapper(tpl.Clone())
        };

        var result = await _operator.ExecuteAsync(op, flowInputs);
        using var outImg = result.OutputData?["Image"] as IDisposable;

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithSupportedDepthAndChannelMatrix_ShouldSucceed()
    {
        var layouts = new[]
        {
            MatType.CV_8UC1, MatType.CV_8UC3, MatType.CV_8UC4,
            MatType.CV_16UC1, MatType.CV_16UC3, MatType.CV_16UC4,
            MatType.CV_32FC1, MatType.CV_32FC3, MatType.CV_32FC4
        };

        using var baseTpl = CreatePatternTemplate();
        using var baseSrc = new Mat(140, 140, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(baseSrc, baseTpl, 52, 46);

        foreach (var matType in layouts)
        {
            var depth = matType.Depth;
            var channels = matType.Channels;
            using var src = ConvertLayout(baseSrc, depth, channels);
            using var tpl = ConvertLayout(baseTpl, depth, channels);
            using var srcWrap = new ImageWrapper(src.Clone());
            using var tplWrap = new ImageWrapper(tpl.Clone());

            var op = new Operator($"tm_layout_{depth}_{channels}", OperatorType.TemplateMatching, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.7, "double"));

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = srcWrap,
                ["Template"] = tplWrap
            });
            using var outImg = result.OutputData?["Image"] as IDisposable;

            result.IsSuccess.Should().BeTrue($"layout {matType} failed: {result.ErrorMessage}");
            result.OutputData!["IsMatch"].Should().Be(true);
            (result.OutputData["Image"] as ImageWrapper)!.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithNonFiniteFloatInputs_ShouldFailClosed()
    {
        using var baseTpl = CreatePatternTemplate();
        using var baseSrc = new Mat(120, 120, MatType.CV_8UC1, Scalar.Black);
        using var tplGray = new Mat();
        Cv2.CvtColor(baseTpl, tplGray, ColorConversionCodes.BGR2GRAY);
        CopyTemplate(baseSrc, tplGray, 40, 40);

        using var srcF = new Mat();
        using var tplF = new Mat();
        baseSrc.ConvertTo(srcF, MatType.CV_32FC1, 1.0 / 255.0);
        tplGray.ConvertTo(tplF, MatType.CV_32FC1, 1.0 / 255.0);

        // NaN in Image
        using (var badSrc = srcF.Clone())
        {
            badSrc.Set(5, 5, float.NaN);
            using var srcWrap = new ImageWrapper(badSrc.Clone());
            using var tplWrap = new ImageWrapper(tplF.Clone());
            var res = await _operator.ExecuteAsync(new Operator("tm_nan_img", OperatorType.TemplateMatching, 0, 0), new Dictionary<string, object>
            {
                ["Image"] = srcWrap,
                ["Template"] = tplWrap
            });
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain(TemplateMatchCore.FailureCodeNonFiniteInput);
        }

        // Infinity in Template
        using (var badTpl = tplF.Clone())
        {
            badTpl.Set(2, 2, float.PositiveInfinity);
            using var srcWrap = new ImageWrapper(srcF.Clone());
            using var tplWrap = new ImageWrapper(badTpl.Clone());
            var res = await _operator.ExecuteAsync(new Operator("tm_inf_tpl", OperatorType.TemplateMatching, 0, 0), new Dictionary<string, object>
            {
                ["Image"] = srcWrap,
                ["Template"] = tplWrap
            });
            res.IsSuccess.Should().BeFalse();
            res.ErrorMessage.Should().Contain(TemplateMatchCore.FailureCodeNonFiniteInput);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithUnsupportedDepthOrChannels_ShouldFailClosed()
    {
        using var tpl = new Mat(24, 24, MatType.CV_64FC1, Scalar.All(0.5));
        using var src = new Mat(80, 80, MatType.CV_64FC1, Scalar.All(0.1));
        using var srcWrap = new ImageWrapper(src.Clone());
        using var tplWrap = new ImageWrapper(tpl.Clone());

        var res = await _operator.ExecuteAsync(new Operator("tm_64f", OperatorType.TemplateMatching, 0, 0), new Dictionary<string, object>
        {
            ["Image"] = srcWrap,
            ["Template"] = tplWrap
        });
        res.IsSuccess.Should().BeFalse();

        using var tplC2 = new Mat(24, 24, MatType.CV_8UC2, Scalar.All(100));
        using var srcC2 = new Mat(80, 80, MatType.CV_8UC2, Scalar.All(50));
        using var srcC2Wrap = new ImageWrapper(srcC2.Clone());
        using var tplC2Wrap = new ImageWrapper(tplC2.Clone());

        var resC2 = await _operator.ExecuteAsync(new Operator("tm_c2", OperatorType.TemplateMatching, 0, 0), new Dictionary<string, object>
        {
            ["Image"] = srcC2Wrap,
            ["Template"] = tplC2Wrap
        });
        resC2.IsSuccess.Should().BeFalse();
    }

    private static Mat ConvertLayout(Mat bgr8, int depth, int channels)
    {
        using var channelConverted = channels switch
        {
            1 => bgr8.CvtColor(ColorConversionCodes.BGR2GRAY),
            4 => bgr8.CvtColor(ColorConversionCodes.BGR2BGRA),
            _ => bgr8.Clone()
        };

        var result = new Mat();
        var scale = depth switch
        {
            MatType.CV_16U => 257.0,
            MatType.CV_32F => 1.0 / 255.0,
            _ => 1.0
        };
        channelConverted.ConvertTo(result, MatType.MakeType(depth, channels), scale);
        return result;
    }

    [Fact]
    public async Task ExecuteAsync_WithZeroThresholdAndFullyMaskedRegion_ShouldNotMatchMaskedArea()
    {
        var op = new Operator("template_zero_threshold_masked", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCoeffNormed", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.0, "double"));

        using var src = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        CopyTemplate(src, template, 40, 40);
        using var emptyMask = new Mat(120, 120, MatType.CV_8UC1, Scalar.Black);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png"),
            ["Mask"] = emptyMask.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        Convert.ToInt32(result.OutputData["MatchCount"]).Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithBinary01SearchMask_ShouldKeepValidRegion()
    {
        var op = new Operator("template_binary01_mask", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCoeffNormed", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.8, "double"));

        using var src = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        CopyTemplate(src, template, 40, 40);
        using var mask01 = new Mat(120, 120, MatType.CV_8UC1, Scalar.All(1));

        using var srcWrapper = new ImageWrapper(src.Clone());
        using var tplWrapper = new ImageWrapper(template.Clone());
        using var maskWrapper = new ImageWrapper(mask01.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = srcWrapper,
            ["Template"] = tplWrapper,
            ["Mask"] = maskWrapper
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithCCorrMethod_ShouldReturnScoreInUnitRange()
    {
        var op = new Operator("template_ccorr_unit", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCorr", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.9, "double"));

        using var src = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        using var template = CreatePatternTemplate();
        CopyTemplate(src, template, 45, 38);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeInRange(0.9, 1.0 + 1e-6);
    }

    [Theory]
    [InlineData("CCorr")]
    [InlineData("CCoeff")]
    public async Task ExecuteAsync_WithEqualSizeTemplateAndUnnormalizedMethod_ShouldPreservePerfectMatch(string method)
    {
        var op = new Operator($"template_equal_size_{method}", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.8, "double"));

        using var template = CreatePatternTemplate();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = template.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeApproximately(1.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_WithAnticorrelatedCCoeffResponseMap_ShouldRejectMatch()
    {
        var op = new Operator("template_ccoeff_anticorrelated", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCoeff", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Gray", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.8, "double"));

        using var template = new Mat(16, 16, MatType.CV_8UC1);
        using var search = new Mat(16, 17, MatType.CV_8UC1);
        byte[] searchRow = { 255, 250, 245, 235, 225, 210, 195, 180, 160, 140, 120, 100, 80, 60, 40, 20, 0 };
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                template.Set(y, x, (byte)(x * 16));
            }
            for (var x = 0; x < 17; x++)
            {
                search.Set(y, x, searchRow[x]);
            }
        }

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = search.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        Convert.ToInt32(result.OutputData["MatchCount"]).Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithCCorrAndSearchMask_ShouldIgnoreMaskedOutBrighterCopyDuringNormalization()
    {
        var op = new Operator("template_ccorr_masked_norm", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCorr", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Gray", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.8, "double"));

        using var template = new Mat(16, 16, MatType.CV_8UC1, Scalar.Black);
        using (var rightHalf = new Mat(template, new Rect(8, 0, 8, 16)))
        {
            rightHalf.SetTo(Scalar.All(100));
        }

        using var search = new Mat(16, 64, MatType.CV_8UC1, Scalar.Black);
        using (var validCopy = new Mat(search, new Rect(8, 0, 16, 16)))
        {
            template.CopyTo(validCopy);
        }
        using (var brighterMaskedCopy = new Mat(search, new Rect(40, 0, 16, 16)))
        {
            template.ConvertTo(brighterMaskedCopy, MatType.CV_8UC1, 2.0);
        }

        using var mask = new Mat(16, 64, MatType.CV_8UC1, Scalar.Black);
        using (var allowedRegion = new Mat(mask, new Rect(8, 0, 16, 16)))
        {
            allowedRegion.SetTo(Scalar.White);
        }

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = search.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png"),
            ["Mask"] = mask.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeApproximately(1.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_WithCCorrNormedPoseSearchOnZeroEnergyBlackImage_ShouldNotMatchInfiniteResponse()
    {
        var op = new Operator("template_ccorrnormed_zero_energy", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CCorrNormed", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Gray", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.8, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", -10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 20.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 10.0, "double"));

        using var template = CreatePatternTemplate();
        using var zeroBlackSearch = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = zeroBlackSearch.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        Convert.ToInt32(result.OutputData["MatchCount"]).Should().Be(0);
    }

    [Theory]
    [InlineData("CCorr")]
    [InlineData("CCoeff")]
    public async Task ExecuteAsync_WithUnnormalizedMethodAndScalePoseSearch_ShouldRankFullScaleMatchAboveUpperSmallDistractor(string methodName)
    {
        var op = new Operator("template_pose_comparable_score", OperatorType.TemplateMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", methodName, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Domain", "Gray", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", 1, "int"));
        op.AddParameter(TestHelpers.CreateParameter("EnablePoseSearch", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("PyramidLevels", 1, "int"));

        using var template = CreatePatternTemplate(); // 32x32 rich pattern
        using var smallDistractor = new Mat();
        Cv2.Resize(template, smallDistractor, new Size(template.Width / 2, template.Height / 2), 0, 0, InterpolationFlags.Area);
        using var dimmedSmallDistractor = new Mat();
        smallDistractor.ConvertTo(dimmedSmallDistractor, MatType.CV_8UC3, 0.6);

        using var search = new Mat(220, 160, MatType.CV_8UC3, Scalar.Black);
        // Put weaker 0.5x distractor at upper Y=12 (would wrongly win Y/X tie-break if per-pose peaks both stretched to 1.0)
        using (var topRoi = new Mat(search, new Rect(40, 12, dimmedSmallDistractor.Width, dimmedSmallDistractor.Height)))
        {
            dimmedSmallDistractor.CopyTo(topRoi);
        }

        // Put exact 1.0x full-scale match at lower Y=140
        using (var bottomRoi = new Mat(search, new Rect(60, 140, template.Width, template.Height)))
        {
            template.CopyTo(bottomRoi);
        }

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = search.ToBytes(".png"),
            ["Template"] = template.ToBytes(".png")
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Scale"]).Should().BeApproximately(1.0, 1e-6);
        Convert.ToDouble(result.OutputData["Y"]).Should().BeGreaterThan(120.0);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeApproximately(1.0, 1e-6);
    }
}
