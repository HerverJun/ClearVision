using System.Reflection;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ShapeMatchingOperatorTests
{
    private readonly ShapeMatchingOperator _operator;

    public ShapeMatchingOperatorTests()
    {
        _operator = new ShapeMatchingOperator(Substitute.For<ILogger<ShapeMatchingOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeShapeMatching()
    {
        _operator.OperatorType.Should().Be(OperatorType.ShapeMatching);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("Shape", OperatorType.ShapeMatching, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyInputs_ShouldReturnFailure()
    {
        var op = new Operator("Shape", OperatorType.ShapeMatching, 0, 0);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithNumLevels_ShouldExposeLevelsUsed()
    {
        var op = new Operator("Shape", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.6, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", 0.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 0.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 4, 1, 6, true));

        using var template = CreateTemplateImage();
        using var scene = CreateSceneImage(template.MatReadOnly);
        var inputs = new Dictionary<string, object>
        {
            { "Image", scene },
            { "Template", template }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("NumLevelsUsed");
        result.OutputData!["NumLevelsUsed"].Should().BeOfType<int>();
        ((int)result.OutputData["NumLevelsUsed"]).Should().BeGreaterThan(1);
    }

    [Theory]
    [InlineData(30.0)]
    [InlineData(45.0)]
    [InlineData(90.0)]
    public async Task ExecuteAsync_WithRotatedTightTemplate_ShouldKeepMatch(double angle)
    {
        var op = new Operator("ShapeRotate", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.45, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", -120.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 240.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", 0.1, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 2, 1, 6, true));

        using var template = CreateTightRotationTemplate();
        using var rotated = RotateExpanded(template.MatReadOnly, angle);
        using var sceneMat = new Mat(240, 240, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(sceneMat, new Rect(70, 60, rotated.Width, rotated.Height)))
        {
            rotated.CopyTo(roi);
        }

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["FailureReason"].Should().Be(string.Empty);
        var matches = result.OutputData["Matches"].Should().BeAssignableTo<IEnumerable<object>>().Subject.Cast<Dictionary<string, object>>().ToList();
        matches.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WithScaledRotatedTarget_ShouldReportApproximatePose()
    {
        var op = new Operator("ShapeScaledRotate", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.45, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", -60.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 120.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", 0.8, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", 1.4, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", 0.05, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 3, 1, 6, true));

        using var template = CreateTightRotationTemplate();
        using var rotatedScaled = RotateExpanded(ResizeTemplate(template.MatReadOnly, 1.2), 30.0);
        using var sceneMat = new Mat(260, 260, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(sceneMat, new Rect(70, 80, rotatedScaled.Width, rotatedScaled.Height)))
        {
            rotatedScaled.CopyTo(roi);
        }

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["Angle"]).Should().BeApproximately(30.0, 3.0);
        Convert.ToDouble(match["Scale"]).Should().BeApproximately(1.2, 0.12);
        Convert.ToDouble(match["CenterX"]).Should().BeInRange(95.0, 150.0);
        Convert.ToDouble(match["CenterY"]).Should().BeInRange(105.0, 165.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithTransparentRotatedTargetOnGrayScene_ShouldIgnoreWarpFillBlackCorners()
    {
        var op = new Operator("ShapeMaskAwareRotate", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.7, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", -60.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 120.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", 0.1, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 2, 1, 6, true));

        using var template = CreateBrightBackgroundRotationTemplate();
        var (rotated, rotatedMask) = RotateExpandedWithMask(template.MatReadOnly, 37.0);
        using var rotatedTemplate = rotated;
        using var rotatedTemplateMask = rotatedMask;
        using var sceneMat = new Mat(240, 240, MatType.CV_8UC3, new Scalar(96, 96, 96));
        CopyTemplateWithMask(sceneMat, rotatedTemplate, rotatedTemplateMask, 78, 64);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["FailureReason"].Should().Be(string.Empty);

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["Angle"]).Should().BeApproximately(37.0, 4.0);
        Convert.ToDouble(match["CenterX"]).Should().BeInRange(95.0, 145.0);
        Convert.ToDouble(match["CenterY"]).Should().BeInRange(90.0, 145.0);
    }

    [Fact]
    public void ComputeVerificationScore_WithUniformMaskedForeground_ShouldFallbackToFiniteMaskedCorrelation()
    {
        using var srcGray = new Mat(80, 80, MatType.CV_8UC1, Scalar.All(24));
        using var transformedTemplate = new Mat(32, 32, MatType.CV_8UC1, Scalar.All(180));
        using var transformedMask = new Mat(32, 32, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(transformedMask, new Rect(4, 4, 8, 22), Scalar.White, -1);
        Cv2.Rectangle(transformedMask, new Rect(4, 18, 20, 8), Scalar.White, -1);

        using (var roi = new Mat(srcGray, new Rect(18, 20, 32, 32)))
        {
            roi.SetTo(Scalar.All(180), transformedMask);
        }

        var method = typeof(ShapeMatchingOperator).GetMethod(
            "ComputeVerificationScore",
            BindingFlags.NonPublic | BindingFlags.Static);

        method.Should().NotBeNull();
        var score = (double)method!.Invoke(null, new object[] { srcGray, transformedTemplate, transformedMask, 18, 20 })!;
        score.Should().BeGreaterThan(0.99);
    }

    [Fact]
    public void SanitizeMatchTemplateResult_ShouldReplaceNonFiniteResponses()
    {
        using var matchResult = new Mat(1, 3, MatType.CV_32FC1);
        matchResult.Set(0, 0, float.PositiveInfinity);
        matchResult.Set(0, 1, float.NaN);
        matchResult.Set(0, 2, 0.75f);

        var method = typeof(ShapeMatchingOperator).GetMethod(
            "SanitizeMatchTemplateResult",
            BindingFlags.NonPublic | BindingFlags.Static);

        method.Should().NotBeNull();
        method!.Invoke(null, new object[] { matchResult });

        matchResult.At<float>(0, 0).Should().Be(-1f);
        matchResult.At<float>(0, 1).Should().Be(-1f);
        matchResult.At<float>(0, 2).Should().Be(0.75f);
    }

    [Fact]
    public async Task ExecuteAsync_WithBlankScene_ShouldReturnFailureReason()
    {
        var op = new Operator("ShapeNegative", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.75, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", -30.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 60.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));

        using var template = CreateTightRotationTemplate();
        using var sceneMat = new Mat(220, 220, MatType.CV_8UC3, Scalar.Black);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        result.OutputData["MatchCount"].Should().Be(0);
        result.OutputData["FailureReason"].Should().Be("No rotation-scale template match satisfied the score threshold.");
    }

    [Fact]
    public void HasSufficientSignal_WithLowContrastTemplate_ShouldReturnTrue()
    {
        using var gray = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(100));
        Cv2.Rectangle(gray, new Rect(5, 5, 30, 30), Scalar.All(102), -1);
        Cv2.Line(gray, new Point(8, 20), new Point(32, 20), Scalar.All(98), 2);
        Cv2.Line(gray, new Point(20, 8), new Point(20, 32), Scalar.All(98), 2);
        Cv2.Circle(gray, new Point(14, 14), 4, Scalar.All(104), -1);

        var method = typeof(ShapeMatchingOperator).GetMethod(
            "HasSufficientSignal",
            BindingFlags.NonPublic | BindingFlags.Static);

        method.Should().NotBeNull();
        var accepted = (bool)method!.Invoke(null, new object[] { gray })!;
        accepted.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithTwoSamePoseTargets_ShouldReturnTwoMatches()
    {
        var op = new Operator("ShapeMultiSamePose", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.6, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", "MaxMatches", "int", 2, 1, 50, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", 0.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 0.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", 0.1, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 1, 1, 6, true));

        using var template = CreateTightRotationTemplate();
        using var sceneMat = new Mat(260, 260, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(sceneMat, template.MatReadOnly, 28, 36);
        CopyTemplate(sceneMat, template.MatReadOnly, 164, 152);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["MatchCount"].Should().Be(2);

        var matches = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .OrderBy(match => Convert.ToDouble(match["CenterX"]))
            .ToList();

        matches.Should().HaveCount(2);
        Convert.ToDouble(matches[0]["CenterX"]).Should().BeApproximately(52.0, 2.0);
        Convert.ToDouble(matches[0]["CenterY"]).Should().BeApproximately(60.0, 2.0);
        Convert.ToDouble(matches[1]["CenterX"]).Should().BeApproximately(188.0, 2.0);
        Convert.ToDouble(matches[1]["CenterY"]).Should().BeApproximately(176.0, 2.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithTwoSamePoseTargets_ShouldReturnStableMultiMatchOrdering()
    {
        var op = new Operator("ShapeMultiStable", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.6, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("MaxMatches", "MaxMatches", "int", 2, 1, 50, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", 0.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 0.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 1.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", 1.0, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", 0.1, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 1, 1, 6, true));

        using var template = CreateTightRotationTemplate();
        using var sceneMat = new Mat(260, 260, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(sceneMat, template.MatReadOnly, 24, 30);
        CopyTemplate(sceneMat, template.MatReadOnly, 170, 164);

        List<(double X, double Y)>? baseline = null;
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = sceneMat.ToBytes(".png"),
                ["Template"] = template.GetBytes(".png")
            });

            result.IsSuccess.Should().BeTrue();
            result.OutputData!["MatchCount"].Should().Be(2);

            var current = result.OutputData["Matches"]
                .Should().BeAssignableTo<IEnumerable<object>>()
                .Subject
                .Cast<Dictionary<string, object>>()
                .OrderBy(match => Convert.ToDouble(match["CenterX"]))
                .Select(match => (Convert.ToDouble(match["CenterX"]), Convert.ToDouble(match["CenterY"])))
                .ToList();

            baseline ??= current;
            current.Should().BeEquivalentTo(baseline);
        }
    }

    [Fact]
    public async Task ExecuteAsync_SparseGradient_WithRotatedScaledTarget_ShouldMatchAndExposeContractFields()
    {
        var op = CreateSparseGradientOperator(
            minScore: 0.55,
            angleStart: -45.0,
            angleExtent: 90.0,
            angleStep: 1.0,
            scaleMin: 0.9,
            scaleMax: 1.3,
            scaleStep: 0.05,
            numLevels: 3,
            ignorePolarity: false);

        using var template = CreateBrightBackgroundRotationTemplate();
        using var scaled = ResizeTemplate(template.MatReadOnly, 1.15);
        var (rotated, rotatedMask) = RotateExpandedWithMask(scaled, 25.0);
        using var rotatedTemplate = rotated;
        using var rotatedTemplateMask = rotatedMask;
        using var sceneMat = new Mat(280, 280, MatType.CV_8UC3, new Scalar(96, 96, 96));
        CopyTemplateWithMask(sceneMat, rotatedTemplate, rotatedTemplateMask, 85, 75);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        result.OutputData["Method"].Should().Be("SparseGradientShapeMatch");
        result.OutputData["MatchMode"].Should().Be("SparseGradient");
        result.OutputData["MaskAwareTransforms"].Should().Be(false);
        result.OutputData["IgnorePolarity"].Should().Be(false);
        ((int)result.OutputData["ModelPointCount"]).Should().BeGreaterThan(0);
        result.OutputData.Should().ContainKey("Position");

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["Angle"]).Should().BeApproximately(25.0, 3.0);
        Convert.ToDouble(match["Scale"]).Should().BeApproximately(1.15, 0.10);
        Convert.ToDouble(match["CenterX"]).Should().BeApproximately(85.0 + (rotatedTemplate.Width / 2.0), 3.0);
        Convert.ToDouble(match["CenterY"]).Should().BeApproximately(75.0 + (rotatedTemplate.Height / 2.0), 3.0);
    }

    [Fact]
    public async Task ExecuteAsync_SparseGradient_WithSmallTemplateAndHighNumLevels_ShouldFallbackToValidTopLevel()
    {
        var op = CreateSparseGradientOperator(
            minScore: 0.55,
            angleStart: -30.0,
            angleExtent: 60.0,
            angleStep: 1.0,
            scaleMin: 1.0,
            scaleMax: 1.0,
            scaleStep: 0.1,
            numLevels: 4,
            ignorePolarity: false);

        using var template = CreateSmallAsymmetricTemplate();
        using var rotated = RotateExpanded(template.MatReadOnly, 15.0);
        using var sceneMat = new Mat(200, 200, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(sceneMat, rotated, 80, 70);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        ((int)result.OutputData["NumLevelsUsed"]).Should().BeLessThan(4);

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["Angle"]).Should().BeApproximately(15.0, 3.0);
        Convert.ToDouble(match["CenterX"]).Should().BeApproximately(80.0 + (rotated.Width / 2.0), 3.0);
        Convert.ToDouble(match["CenterY"]).Should().BeApproximately(70.0 + (rotated.Height / 2.0), 3.0);
    }

    [Fact]
    public async Task ExecuteAsync_SparseGradient_WithLocalPolarityInversion_ShouldMatchWhenIgnorePolarityEnabled()
    {
        using var template = CreateSplitPolarityTemplate();
        using var scene = CreateSplitPolarityScene(template.MatReadOnly);

        var strictOp = CreateSparseGradientOperator(
            minScore: 0.60,
            angleStart: -15.0,
            angleExtent: 30.0,
            angleStep: 2.0,
            scaleMin: 1.0,
            scaleMax: 1.0,
            scaleStep: 0.1,
            numLevels: 2,
            ignorePolarity: false);

        var polarityFreeOp = CreateSparseGradientOperator(
            minScore: 0.60,
            angleStart: -15.0,
            angleExtent: 30.0,
            angleStep: 2.0,
            scaleMin: 1.0,
            scaleMax: 1.0,
            scaleStep: 0.1,
            numLevels: 2,
            ignorePolarity: true);

        var strictResult = await _operator.ExecuteAsync(strictOp, new Dictionary<string, object>
        {
            ["Image"] = scene.AddRef(),
            ["Template"] = template.AddRef()
        });

        var polarityFreeResult = await _operator.ExecuteAsync(polarityFreeOp, new Dictionary<string, object>
        {
            ["Image"] = scene.AddRef(),
            ["Template"] = template.AddRef()
        });

        strictResult.IsSuccess.Should().BeTrue();
        strictResult.OutputData!["IsMatch"].Should().Be(false);

        polarityFreeResult.IsSuccess.Should().BeTrue();
        polarityFreeResult.OutputData!["IsMatch"].Should().Be(true);
        polarityFreeResult.OutputData["IgnorePolarity"].Should().Be(true);
        Convert.ToDouble(polarityFreeResult.OutputData["Score"]).Should().BeGreaterThan(0.70);

        var match = polarityFreeResult.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["CenterX"]).Should().BeApproximately(120.0, 2.5);
        Convert.ToDouble(match["CenterY"]).Should().BeApproximately(120.0, 2.5);
        Convert.ToDouble(match["Angle"]).Should().BeApproximately(0.0, 2.5);
    }

    [Fact]
    public async Task ExecuteAsync_GrayTemplate_NearBorderRotatedScaledTarget_ShouldNotBeClippedByPyramidRoi()
    {
        var op = new Operator("ShapeNearBorder", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "GrayTemplate", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", 0.45, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", 0.0, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", 90.0, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", 2.0, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", 0.9, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", 1.4, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", 0.1, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", 3, 1, 6, true));

        using var template = CreateTightRotationTemplate();
        using var scaled = ResizeTemplate(template.MatReadOnly, 1.3);
        using var rotatedScaled = RotateExpanded(scaled, 45.0);
        using var sceneMat = new Mat(512, 512, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(sceneMat, rotatedScaled, 4, 4);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["Angle"]).Should().BeApproximately(45.0, 4.0);
        Convert.ToDouble(match["Scale"]).Should().BeApproximately(1.3, 0.15);
        Convert.ToDouble(match["CenterX"]).Should().BeApproximately(4.0 + (rotatedScaled.Width / 2.0), 5.0);
        Convert.ToDouble(match["CenterY"]).Should().BeApproximately(4.0 + (rotatedScaled.Height / 2.0), 5.0);
    }

    [Fact]
    public async Task ExecuteAsync_SparseGradient_WithOddSizedTemplate_ShouldPreserveExactAlignmentAndCoordinates()
    {
        var op = CreateSparseGradientOperator(
            minScore: 0.85,
            angleStart: -10.0,
            angleExtent: 20.0,
            angleStep: 1.0,
            scaleMin: 1.0,
            scaleMax: 1.0,
            scaleStep: 0.1,
            numLevels: 2,
            ignorePolarity: false);

        var tmplMat = new Mat(47, 49, MatType.CV_8UC3, new Scalar(35, 35, 35));
        Cv2.Rectangle(tmplMat, new Rect(7, 7, 35, 33), new Scalar(215, 215, 215), -1);
        Cv2.Circle(tmplMat, new Point(19, 23), 6, new Scalar(40, 40, 40), -1);
        Cv2.Rectangle(tmplMat, new Rect(29, 14, 8, 18), new Scalar(45, 45, 45), -1);
        using var template = new ImageWrapper(tmplMat);

        using var sceneMat = new Mat(220, 220, MatType.CV_8UC3, new Scalar(35, 35, 35));
        CopyTemplate(sceneMat, template.MatReadOnly, 70, 60);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat),
            ["Template"] = template
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(true);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeGreaterThan(0.90);

        var match = result.OutputData["Matches"]
            .Should().BeAssignableTo<IEnumerable<object>>()
            .Subject
            .Cast<Dictionary<string, object>>()
            .Single();

        Convert.ToDouble(match["CenterX"]).Should().BeApproximately(70.0 + (49.0 * 0.5), 1.0);
        Convert.ToDouble(match["CenterY"]).Should().BeApproximately(60.0 + (47.0 * 0.5), 1.0);
        Convert.ToInt32(match["X"]).Should().BeInRange(69, 71);
        Convert.ToInt32(match["Y"]).Should().BeInRange(59, 61);
        Convert.ToDouble(match["Angle"]).Should().BeApproximately(0.0, 1.0);
    }

    private static ImageWrapper CreateTemplateImage()
    {
        var mat = new Mat(40, 40, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(8, 8, 24, 24), Scalar.White, -1);
        Cv2.Circle(mat, new Point(20, 20), 6, Scalar.Black, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateSceneImage(Mat template)
    {
        var mat = new Mat(220, 220, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(mat, new Rect(90, 70, template.Width, template.Height)))
        {
            template.CopyTo(roi);
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTightRotationTemplate()
    {
        var mat = new Mat(48, 48, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(2, 2, 44, 44), Scalar.White, -1);
        Cv2.Line(mat, new Point(4, 24), new Point(44, 24), Scalar.Black, 2);
        Cv2.Line(mat, new Point(24, 4), new Point(24, 44), Scalar.Black, 2);
        Cv2.Circle(mat, new Point(15, 15), 5, Scalar.Black, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateLowContrastTemplate()
    {
        var mat = new Mat(40, 40, MatType.CV_8UC3, new Scalar(100, 100, 100));
        Cv2.Rectangle(mat, new Rect(5, 5, 30, 30), new Scalar(102, 102, 102), -1);
        Cv2.Line(mat, new Point(8, 20), new Point(32, 20), new Scalar(98, 98, 98), 2);
        Cv2.Line(mat, new Point(20, 8), new Point(20, 32), new Scalar(98, 98, 98), 2);
        Cv2.Circle(mat, new Point(14, 14), 4, new Scalar(104, 104, 104), -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBrightBackgroundRotationTemplate()
    {
        var mat = new Mat(56, 56, MatType.CV_8UC3, new Scalar(220, 220, 220));
        Cv2.Rectangle(mat, new Rect(6, 6, 44, 44), new Scalar(40, 40, 40), 2);
        Cv2.Line(mat, new Point(10, 18), new Point(46, 18), new Scalar(25, 25, 25), 2);
        Cv2.Line(mat, new Point(16, 10), new Point(16, 46), new Scalar(25, 25, 25), 2);
        Cv2.Circle(mat, new Point(38, 38), 8, new Scalar(70, 70, 70), -1);
        Cv2.Circle(mat, new Point(22, 34), 5, Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static Mat RotateExpanded(Mat src, double angle)
    {
        var center = new Point2f(src.Width / 2f, src.Height / 2f);
        using var rotMatrix = Cv2.GetRotationMatrix2D(center, angle, 1.0);
        var cos = Math.Abs(rotMatrix.Get<double>(0, 0));
        var sin = Math.Abs(rotMatrix.Get<double>(0, 1));
        var boundWidth = Math.Max(1, (int)Math.Ceiling((src.Height * sin) + (src.Width * cos)));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((src.Height * cos) + (src.Width * sin)));
        rotMatrix.Set(0, 2, rotMatrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        rotMatrix.Set(1, 2, rotMatrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        var rotated = new Mat();
        Cv2.WarpAffine(src, rotated, rotMatrix, new Size(boundWidth, boundHeight), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        return rotated;
    }

    private static (Mat Rotated, Mat Mask) RotateExpandedWithMask(Mat src, double angle)
    {
        using var sourceMask = new Mat(src.Size(), MatType.CV_8UC1, Scalar.All(255));
        var center = new Point2f(src.Width / 2f, src.Height / 2f);
        using var rotMatrix = Cv2.GetRotationMatrix2D(center, angle, 1.0);
        var cos = Math.Abs(rotMatrix.Get<double>(0, 0));
        var sin = Math.Abs(rotMatrix.Get<double>(0, 1));
        var boundWidth = Math.Max(1, (int)Math.Ceiling((src.Height * sin) + (src.Width * cos)));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((src.Height * cos) + (src.Width * sin)));
        rotMatrix.Set(0, 2, rotMatrix.Get<double>(0, 2) + (boundWidth / 2.0) - center.X);
        rotMatrix.Set(1, 2, rotMatrix.Get<double>(1, 2) + (boundHeight / 2.0) - center.Y);

        var rotated = new Mat();
        var mask = new Mat();
        Cv2.WarpAffine(src, rotated, rotMatrix, new Size(boundWidth, boundHeight), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        Cv2.WarpAffine(sourceMask, mask, rotMatrix, new Size(boundWidth, boundHeight), InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.Black);
        Cv2.Threshold(mask, mask, 0, 255, ThresholdTypes.Binary);
        return (rotated, mask);
    }

    private static Mat ResizeTemplate(Mat src, double scale)
    {
        var resized = new Mat();
        Cv2.Resize(src, resized, new Size(0, 0), scale, scale, InterpolationFlags.Linear);
        return resized;
    }

    private static void CopyTemplate(Mat scene, Mat template, int x, int y)
    {
        using var roi = new Mat(scene, new Rect(x, y, template.Width, template.Height));
        template.CopyTo(roi);
    }

    private static Operator CreateSparseGradientOperator(
        double minScore,
        double angleStart,
        double angleExtent,
        double angleStep,
        double scaleMin,
        double scaleMax,
        double scaleStep,
        int numLevels,
        bool ignorePolarity)
    {
        var op = new Operator("ShapeSparseE2E", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "SparseGradient", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", "MinScore", "double", minScore, 0.1, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", "AngleStart", "double", angleStart, -180.0, 180.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", "AngleExtent", "double", angleExtent, 0.0, 360.0, true));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", "AngleStep", "double", angleStep, 0.1, 10.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMin", "ScaleMin", "double", scaleMin, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleMax", "ScaleMax", "double", scaleMax, 0.2, 3.0, true));
        op.AddParameter(TestHelpers.CreateParameter("ScaleStep", "ScaleStep", "double", scaleStep, 0.01, 1.0, true));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", "NumLevels", "int", numLevels, 1, 6, true));
        op.AddParameter(TestHelpers.CreateParameter("IgnorePolarity", ignorePolarity, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MaxModelPoints", 260, "int"));
        return op;
    }

    private static ImageWrapper CreateSmallAsymmetricTemplate()
    {
        var mat = new Mat(32, 32, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(4, 4, 24, 24), new Scalar(220, 220, 220), -1);
        Cv2.Circle(mat, new Point(12, 14), 4, new Scalar(30, 30, 30), -1);
        Cv2.Rectangle(mat, new Rect(18, 10, 6, 14), new Scalar(30, 30, 30), -1);
        Cv2.Line(mat, new Point(6, 23), new Point(24, 23), new Scalar(30, 30, 30), 2);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateSplitPolarityTemplate()
    {
        var mat = new Mat(64, 64, MatType.CV_8UC1, Scalar.All(30));
        Cv2.Rectangle(mat, new Rect(10, 12, 18, 40), Scalar.All(220), -1);
        Cv2.Circle(mat, new Point(19, 26), 5, Scalar.All(30), -1);
        Cv2.Rectangle(mat, new Rect(36, 12, 18, 40), Scalar.All(220), -1);
        Cv2.Rectangle(mat, new Rect(42, 22, 6, 18), Scalar.All(30), -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateSplitPolarityScene(Mat template)
    {
        var scene = new Mat(240, 240, MatType.CV_8UC1, Scalar.All(30));
        Cv2.Rectangle(scene, new Rect(120, 0, 120, 240), Scalar.All(220), -1);
        for (var ty = 0; ty < template.Height; ty++)
        {
            for (var tx = 0; tx < template.Width; tx++)
            {
                var value = template.At<byte>(ty, tx);
                var mapped = tx < (template.Width / 2) ? value : (byte)(250 - value);
                scene.Set<byte>(88 + ty, 88 + tx, mapped);
            }
        }

        return new ImageWrapper(scene);
    }

    private static void CopyTemplateWithMask(Mat scene, Mat template, Mat mask, int x, int y)
    {
        using var roi = new Mat(scene, new Rect(x, y, template.Width, template.Height));
        template.CopyTo(roi, mask);
    }

    [Fact]
    public void ValidateParameters_WithEmptyTemplatePathAndDefaults_ShouldBeValid()
    {
        var op = new Operator("ShapeValidateDefault", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("TemplatePath", "", "file"));
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_GrayTemplate_WithDirtySparseGradientParams_ShouldBeValid()
    {
        var op = new Operator("ShapeValidateGrayIsolation", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "GrayTemplate", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("IgnorePolarity", "not-bool", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MaxModelPoints", 9999, "int"));
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_SparseGradient_WithInvalidMaxModelPoints_ShouldBeInvalid()
    {
        var op = new Operator("ShapeValidateSparseInvalid", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "SparseGradient", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MaxModelPoints", 5, "int"));
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_NonCustomOrigin_WithDirtyOriginXY_ShouldBeValid()
    {
        var op = new Operator("ShapeValidateOriginIsolation", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("OriginMode", "TopLeft", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("OriginX", "NaN", "double"));
        op.AddParameter(TestHelpers.CreateParameter("OriginY", "Infinity", "double"));
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_CustomOrigin_WithNonFiniteOriginX_ShouldBeInvalid()
    {
        var op = new Operator("ShapeValidateOriginInvalid", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("OriginMode", "Custom", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("OriginX", "NaN", "double"));
        op.AddParameter(TestHelpers.CreateParameter("OriginY", 10.0, "double"));
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [WindowsOnlyTheory]
    [InlineData("GrayTemplate")]
    [InlineData("SparseGradient")]
    public async Task ExecuteAsync_WithCaseInsensitivePorts_ShouldSucceed(string matchMode)
    {
        var op = new Operator("ShapePorts", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", matchMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 0.55, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", 2, "int"));

        using var template = CreateTemplateImage();
        using var scene = CreateSceneImage(template.MatReadOnly);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image"] = scene.AddRef(),
            ["template"] = template.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsMatch"].Should().Be(true);
    }

    [WindowsOnlyTheory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_8UC3")]
    [InlineData("CV_8UC4")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16UC3")]
    [InlineData("CV_16UC4")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_32FC3")]
    [InlineData("CV_32FC4")]
    public async Task ExecuteAsync_SupportedDepthChannelMatrix_ShouldSucceedAndOutputBgr8(string matTypeName)
    {
        var matType = ParseMatType(matTypeName);
        var op = new Operator("ShapeMatrix", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "GrayTemplate", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 0.5, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NumLevels", 2, "int"));

        using var baseTmpl = CreateTemplateImage();
        using var baseScene = CreateSceneImage(baseTmpl.MatReadOnly);
        using var tmplMat = ConvertToMatType(baseTmpl.MatReadOnly, matType);
        using var sceneMat = ConvertToMatType(baseScene.MatReadOnly, matType);
        using var tmpl = new ImageWrapper(tmplMat.Clone());
        using var scene = new ImageWrapper(sceneMat.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = scene.AddRef(),
            ["Template"] = tmpl.AddRef()
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.GetMat().Type().Should().Be(MatType.CV_8UC3);
        result.OutputData["IsMatch"].Should().Be(true);
    }

    [WindowsOnlyTheory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public async Task ExecuteAsync_Float32WithNonFiniteImage_ShouldFailClosed(float badValue)
    {
        var op = new Operator("ShapeNonFinite", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 0.5, "double"));

        using var tmplMat = new Mat(40, 40, MatType.CV_32FC1, Scalar.All(0.2f));
        Cv2.Rectangle(tmplMat, new Rect(8, 8, 24, 24), Scalar.All(0.8f), -1);
        using var sceneMat = new Mat(120, 120, MatType.CV_32FC1, Scalar.All(0.2f));
        sceneMat.Set(10, 10, badValue);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(sceneMat.Clone()),
            ["Template"] = new ImageWrapper(tmplMat.Clone())
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_RepeatedCallsWithAddRef_ShouldReuseWrapperSafely()
    {
        var op = CreateSparseGradientOperator(0.55, -15.0, 30.0, 2.0, 1.0, 1.0, 0.1, 2, false);
        using var template = CreateSmallAsymmetricTemplate();
        using var sceneMat = new Mat(180, 180, MatType.CV_8UC3, Scalar.Black);
        CopyTemplate(sceneMat, template.MatReadOnly, 60, 60);
        using var scene = new ImageWrapper(sceneMat.Clone());

        var r1 = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = scene.AddRef(),
            ["Template"] = template.AddRef()
        });
        var r2 = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = scene.AddRef(),
            ["Template"] = template.AddRef()
        });

        r1.IsSuccess.Should().BeTrue(r1.ErrorMessage);
        r2.IsSuccess.Should().BeTrue(r2.ErrorMessage);
    }

    private static MatType ParseMatType(string name) => name switch
    {
        "CV_8UC1" => MatType.CV_8UC1,
        "CV_8UC3" => MatType.CV_8UC3,
        "CV_8UC4" => MatType.CV_8UC4,
        "CV_16UC1" => MatType.CV_16UC1,
        "CV_16UC3" => MatType.CV_16UC3,
        "CV_16UC4" => MatType.CV_16UC4,
        "CV_32FC1" => MatType.CV_32FC1,
        "CV_32FC3" => MatType.CV_32FC3,
        "CV_32FC4" => MatType.CV_32FC4,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported MatType")
    };

    private static Mat ConvertToMatType(Mat bgr8, MatType targetType)
    {
        using var gray8 = new Mat();
        Cv2.CvtColor(bgr8, gray8, ColorConversionCodes.BGR2GRAY);
        using var convertedChannel = new Mat();
        if (targetType.Depth == MatType.CV_16U)
        {
            gray8.ConvertTo(convertedChannel, MatType.CV_16UC1, 257.0);
        }
        else if (targetType.Depth == MatType.CV_32F)
        {
            gray8.ConvertTo(convertedChannel, MatType.CV_32FC1, 1.0 / 255.0);
        }
        else
        {
            gray8.CopyTo(convertedChannel);
        }

        if (targetType.Channels == 1)
        {
            return convertedChannel.Clone();
        }

        var merged = new Mat();
        if (targetType.Channels == 3)
        {
            Cv2.Merge([convertedChannel, convertedChannel, convertedChannel], merged);
        }
        else
        {
            using var alpha = new Mat(convertedChannel.Size(), convertedChannel.Type(),
                targetType.Depth == MatType.CV_16U ? Scalar.All(65535) : targetType.Depth == MatType.CV_32F ? Scalar.All(1.0) : Scalar.All(255));
            Cv2.Merge([convertedChannel, convertedChannel, convertedChannel, alpha], merged);
        }

        return merged;
    }

    private sealed class WindowsOnlyFactAttribute : FactAttribute
    {
        public WindowsOnlyFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows OpenCvSharpExtern native runtime.";
            }
        }
    }

    private sealed class WindowsOnlyTheoryAttribute : TheoryAttribute
    {
        public WindowsOnlyTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows OpenCvSharpExtern native runtime.";
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_GrayTemplate_TexturedTemplateAgainstConstantNonZeroBackground_ShouldNotFalseMatch()
    {
        var op = new Operator("shape_const_bg_guard", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "GrayTemplate", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinScore", 0.6, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStart", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleExtent", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5.0, "double"));

        // Constant non-zero dark-gray background (intensity 30) with zero texture.
        using var src = new Mat(180, 180, MatType.CV_8UC1, Scalar.All(30));
        using var tpl = new Mat(48, 48, MatType.CV_8UC1, Scalar.All(30));
        Cv2.Rectangle(tpl, new Rect(8, 8, 32, 10), Scalar.All(220), -1);
        Cv2.Rectangle(tpl, new Rect(8, 8, 10, 32), Scalar.All(220), -1);

        using var srcWrapper = new ImageWrapper(src.Clone());
        using var tplWrapper = new ImageWrapper(tpl.Clone());
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = srcWrapper,
            ["Template"] = tplWrapper
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsMatch"].Should().Be(false);
        Convert.ToInt32(result.OutputData["MatchCount"]).Should().Be(0);
    }
}
