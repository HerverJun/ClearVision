using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class MinEnclosingGeometryCoreTests
{
    [Fact]
    public void TryCreateCircleModel_WithShiftedPoints_ShouldRecoverExactPositiveCircumcenter()
    {
        var p1 = new GeometryPoint2D(320.0, 180.0);
        var p2 = new GeometryPoint2D(220.0, 280.0);
        var p3 = new GeometryPoint2D(120.0, 180.0);

        var ok = MinEnclosingGeometryCore.TryCreateCircleModel(p1, p2, p3, out var circle);

        ok.Should().BeTrue();
        circle.CenterX.Should().BeApproximately(220.0, 1e-9);
        circle.CenterY.Should().BeApproximately(180.0, 1e-9);
        circle.Radius.Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void CalculateArcSpanDegrees_WhenArcCrossesPlusMinus180BranchCut_ShouldReturnTrueShortArcInsteadOf300Degrees()
    {
        // Points spanning 150° -> 180° (-180°) -> 210° (-150°): true span is 60°, naive max-min on atan2 gives 300°~353°
        double[] rawAtan2Angles = [-150.0, -160.0, -170.0, 180.0, 170.0, 160.0, 150.0];

        var (startAngle, endAngle, arcAngle) = MinEnclosingGeometryCore.CalculateArcSpanDegrees(rawAtan2Angles);

        arcAngle.Should().BeApproximately(60.0, 1e-9);
        startAngle.Should().BeApproximately(150.0, 1e-9);
        endAngle.Should().BeApproximately(210.0, 1e-9);
    }

    [Fact]
    public void CalculateArcSpanDegrees_WhenArcCrossesZeroDegreeBoundary_ShouldWrapCleanly()
    {
        double[] rawAtan2Angles = [-30.0, -15.0, 0.0, 15.0, 30.0];

        var (startAngle, endAngle, arcAngle) = MinEnclosingGeometryCore.CalculateArcSpanDegrees(rawAtan2Angles);

        arcAngle.Should().BeApproximately(60.0, 1e-9);
        startAngle.Should().BeApproximately(330.0, 1e-9);
        endAngle.Should().BeApproximately(30.0, 1e-9);
    }

    [Fact]
    public void CalculateArcSpanDegrees_WhenMajorReflexArcCrosses180_ShouldReturn240Degrees()
    {
        double[] rawAtan2Angles = [60.0, 90.0, 120.0, 150.0, 180.0, -150.0, -120.0, -90.0, -60.0];

        var (startAngle, endAngle, arcAngle) = MinEnclosingGeometryCore.CalculateArcSpanDegrees(rawAtan2Angles);

        arcAngle.Should().BeApproximately(240.0, 1e-9);
        startAngle.Should().BeApproximately(60.0, 1e-9);
        endAngle.Should().BeApproximately(300.0, 1e-9);
    }

    [Fact]
    public void NormalizeAngleDegrees_AndArcSpan_WithDegenerateOrNonFiniteInputs_ShouldRemainSafeAndBounded()
    {
        MinEnclosingGeometryCore.NormalizeAngleDegrees(double.NaN).Should().Be(0.0);
        MinEnclosingGeometryCore.NormalizeAngleDegrees(double.NegativeInfinity).Should().Be(0.0);
        MinEnclosingGeometryCore.NormalizeAngleDegrees(-1e-16).Should().BeInRange(0.0, 359.99999999999994);

        MinEnclosingGeometryCore.CalculateArcSpanDegrees([]).ArcAngle.Should().Be(0.0);
        MinEnclosingGeometryCore.CalculateArcSpanDegrees([45.0]).ArcAngle.Should().Be(0.0);
        MinEnclosingGeometryCore.CalculateArcSpanDegrees([90.0, 90.0, 90.0]).ArcAngle.Should().Be(0.0);
        MinEnclosingGeometryCore.CalculateArcSpanDegrees([10.0, double.NaN, 30.0]).ArcAngle.Should().Be(0.0);
    }

    [Fact]
    public void FitArcRansac_Across180BranchCutWithOutliers_ShouldBeDeterministicAndAccurate()
    {
        const double trueCx = 210.0;
        const double trueCy = 185.0;
        const double trueRadius = 95.0;
        var points = new List<GeometryPoint2D>();

        // 41 arc points from 150° to 210° (crossing ±180°), even under default MaxArcAngle=330° or tight MaxArcAngle=100°
        for (var i = 0; i <= 40; i++)
        {
            var deg = 150.0 + (60.0 * i / 40.0);
            var rad = deg * Math.PI / 180.0;
            var radialJitter = ((i % 3) - 1) * 0.15;
            var r = trueRadius + radialJitter;
            points.Add(new GeometryPoint2D(trueCx + (r * Math.Cos(rad)), trueCy + (r * Math.Sin(rad))));
        }

        // Add 12 gross outliers inside/chordal/outside the arc
        for (var k = 0; k < 12; k++)
        {
            points.Add(new GeometryPoint2D(130.0 + (k * 4.5), 140.0 + ((k % 4) * 22.0)));
        }

        var run1 = MinEnclosingGeometryCore.FitArcRansac(
            points,
            iterations: 300,
            threshold: 1.5,
            minArcAngle: 30.0,
            maxArcAngle: 100.0);
        var run2 = MinEnclosingGeometryCore.FitArcRansac(
            points,
            iterations: 300,
            threshold: 1.5,
            minArcAngle: 30.0,
            maxArcAngle: 100.0);

        run1.Success.Should().BeTrue(run1.Error);
        run1.Circle.CenterX.Should().BeApproximately(trueCx, 0.6);
        run1.Circle.CenterY.Should().BeApproximately(trueCy, 0.6);
        run1.Circle.Radius.Should().BeApproximately(trueRadius, 0.6);
        run1.ArcAngle.Should().BeApproximately(60.0, 2.0);
        run1.Inliers.Length.Should().BeGreaterOrEqualTo(40);

        // Deterministic across runs (zero jitter)
        run2.Circle.Should().Be(run1.Circle);
        run2.ArcAngle.Should().Be(run1.ArcAngle);
        run2.StartAngle.Should().Be(run1.StartAngle);
        run2.EndAngle.Should().Be(run1.EndAngle);
        run2.Inliers.Length.Should().Be(run1.Inliers.Length);

        // Also verify under default wide MaxArcAngle=330° that MSAC does not pick a smaller chordal circle with larger apparent angle
        var wideMaxRun = MinEnclosingGeometryCore.FitArcRansac(
            points,
            iterations: 300,
            threshold: 1.5,
            minArcAngle: 30.0,
            maxArcAngle: 330.0);
        wideMaxRun.Success.Should().BeTrue();
        wideMaxRun.Circle.Radius.Should().BeApproximately(trueRadius, 0.8);
        wideMaxRun.ArcAngle.Should().BeApproximately(60.0, 3.0);
    }

    [Fact]
    public void FitCircleRobustMsac_WithShiftedCoordinatesAndOutliers_ShouldRefineDeterministicallyAndSyncResiduals()
    {
        const double trueCx = 1650.25;
        const double trueCy = 2420.75;
        const double trueRadius = 82.5;
        var points = new List<GeometryPoint2D>();

        for (var i = 0; i < 48; i++)
        {
            var rad = 2.0 * Math.PI * i / 48.0;
            var r = trueRadius + (((i % 5) - 2) * 0.08);
            points.Add(new GeometryPoint2D(trueCx + (r * Math.Cos(rad)), trueCy + (r * Math.Sin(rad))));
        }

        for (var k = 0; k < 14; k++)
        {
            points.Add(new GeometryPoint2D(trueCx - 160.0 + (k * 23.0), trueCy + 145.0 - ((k % 3) * 55.0)));
        }

        var first = MinEnclosingGeometryCore.FitCircleRobustMsac(points, iterations: 400, threshold: 1.5);
        var second = MinEnclosingGeometryCore.FitCircleRobustMsac(points, iterations: 400, threshold: 1.5);

        first.Success.Should().BeTrue(first.Error);
        first.Circle.CenterX.Should().BeApproximately(trueCx, 0.15);
        first.Circle.CenterY.Should().BeApproximately(trueCy, 0.15);
        first.Circle.Radius.Should().BeApproximately(trueRadius, 0.15);
        first.Inliers.Length.Should().Be(48);
        first.InlierMask.Count(static flag => flag).Should().Be(48);
        first.MeanResidual.Should().BeLessThan(0.2);
        first.MaxResidual.Should().BeLessThan(0.3);

        second.Circle.Should().Be(first.Circle);
        second.MeanResidual.Should().Be(first.MeanResidual);
        second.MaxResidual.Should().Be(first.MaxResidual);

        // 单侧近阈值非对称边缘扰动 + 低迭代次数下，迭代重拟合不得因相同内点数而接受更差的 MSAC 代价
        var asymmetric = new List<GeometryPoint2D>(points.Take(48));
        asymmetric.Add(new GeometryPoint2D(trueCx + trueRadius + 1.42, trueCy));
        asymmetric.Add(new GeometryPoint2D(trueCx + trueRadius + 1.45, trueCy + 2.0));
        var asymFit = MinEnclosingGeometryCore.FitCircleRobustMsac(asymmetric, iterations: 10, threshold: 1.5);
        asymFit.Success.Should().BeTrue();
        asymFit.Circle.CenterX.Should().BeApproximately(trueCx, 0.25);
        asymFit.Circle.CenterY.Should().BeApproximately(trueCy, 0.25);
        asymFit.Circle.Radius.Should().BeApproximately(trueRadius, 0.25);
    }

    [Fact]
    public void TryValidateEllipsePoints_AndConditionNumbers_ShouldHandleDuplicateCollinearAndIdealShapes()
    {
        // 6 points but only 4 distinct coordinates -> must fail
        GeometryPoint2D[] duplicateFour =
        [
            new(10, 10), new(20, 10), new(20, 30), new(10, 30), new(10, 10), new(20, 10)
        ];
        MinEnclosingGeometryCore.TryValidateEllipsePoints(duplicateFour, out var distinctFour, out var dupError).Should().BeFalse();
        distinctFour.Should().HaveCount(4);
        dupError.Should().Contain("5 distinct");

        // 8 distinct strictly collinear diagonal points -> must fail
        var collinear = Enumerable.Range(0, 8).Select(i => new GeometryPoint2D(50.0 + (i * 12.0), 80.0 + (i * 24.0))).ToArray();
        MinEnclosingGeometryCore.TryValidateEllipsePoints(collinear, out _, out var colError).Should().BeFalse();
        colError.Should().Contain("collinear");
        MinEnclosingGeometryCore.CalculatePointDistributionCondition(collinear).Should().Be(double.MaxValue);

        // Ideal symmetric circle -> distribution condition ~ 1.0 (no NaN) and circle fit condition ~ 2.0
        var circlePts = Enumerable.Range(0, 36)
            .Select(i =>
            {
                var rad = 2.0 * Math.PI * i / 36.0;
                return new GeometryPoint2D(100.0 + (50.0 * Math.Cos(rad)), 100.0 + (50.0 * Math.Sin(rad)));
            })
            .ToArray();
        MinEnclosingGeometryCore.TryValidateEllipsePoints(circlePts, out _, out _).Should().BeTrue();
        MinEnclosingGeometryCore.CalculatePointDistributionCondition(circlePts).Should().BeApproximately(1.0, 1e-6);
        MinEnclosingGeometryCore.CalculateCircleFitCondition(circlePts, new CircleModel2D(100.0, 100.0, 50.0))
            .Should().BeApproximately(2.0, 1e-6);

        // Narrow 12° short arc -> ill-conditioned circle fit (> 1e3)
        var narrowArcPts = Enumerable.Range(0, 15)
            .Select(i =>
            {
                var rad = (-6.0 + (12.0 * i / 14.0)) * Math.PI / 180.0;
                return new GeometryPoint2D(100.0 + (50.0 * Math.Cos(rad)), 100.0 + (50.0 * Math.Sin(rad)));
            })
            .ToArray();
        MinEnclosingGeometryCore.CalculateCircleFitCondition(narrowArcPts, new CircleModel2D(100.0, 100.0, 50.0))
            .Should().BeGreaterThan(1e3);
    }

    [Fact]
    public void ValidateParameters_MinArcAngleExceedingMaxArcAngle_ShouldRejectOnlyInFitArcMode()
    {
        var sut = new MinEnclosingGeometryOperator(Substitute.For<ILogger<MinEnclosingGeometryOperator>>());

        // FitArc must reject MinArcAngle > MaxArcAngle
        var fitArcOp = CreateOperator(new Dictionary<string, object>
        {
            ["Operation"] = "FitArc",
            ["MinArcAngle"] = 220.0,
            ["MaxArcAngle"] = 90.0
        });
        sut.ValidateParameters(fitArcOp).IsValid.Should().BeFalse();

        // Non-FitArc modes (including default SmallestCircle, FitCircleRobust, FitEllipseDirect) must ignore MinArcAngle/MaxArcAngle
        foreach (var inactiveMode in new[] { "SmallestCircle", "MinAreaRect", "MinAreaTriangle", "ConvexHull", "FitCircleRobust", "FitEllipseDirect", "FitEllipse" })
        {
            var op = CreateOperator(new Dictionary<string, object>
            {
                ["Operation"] = inactiveMode,
                ["MinArcAngle"] = 280.0,
                ["MaxArcAngle"] = 60.0
            });
            sut.ValidateParameters(op).IsValid.Should().BeTrue($"mode {inactiveMode} ignores arc angle bounds");
        }

        // Omitted Operation defaults to SmallestCircle and must also ignore inactive RANSAC / ArcAngle parameters
        var defaultModeWithInactiveBadRansacAndArc = CreateOperator(new Dictionary<string, object>
        {
            ["RansacIterations"] = 2,
            ["RansacInlierThreshold"] = "NaN",
            ["OutlierRatio"] = "Infinity",
            ["MinArcAngle"] = 300.0,
            ["MaxArcAngle"] = 50.0
        });
        sut.ValidateParameters(defaultModeWithInactiveBadRansacAndArc).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("SmallestCircle", "Threshold", "NaN")]
    [InlineData("SmallestCircle", "Threshold", "Infinity")]
    [InlineData("SmallestCircle", "Threshold", "-Infinity")]
    [InlineData("SmallestCircle", "Threshold", -0.1)]
    [InlineData("SmallestCircle", "Threshold", 255.1)]
    [InlineData("SmallestCircle", "MinArea", -1)]
    [InlineData("SmallestCircle", "MinArea", "12.5")]
    [InlineData("SmallestCircle", "Operation", "UnknownMode")]
    [InlineData("SmallestCircle", "ContourSelection", "RandomContour")]
    [InlineData("SmallestCircle", "CheckConditionNumber", "not-a-bool")]
    [InlineData("FitCircleRobust", "RansacIterations", 9)]
    [InlineData("FitCircleRobust", "RansacIterations", 5001)]
    [InlineData("FitCircleRobust", "RansacInlierThreshold", "NaN")]
    [InlineData("FitCircleRobust", "RansacInlierThreshold", 0.05)]
    [InlineData("FitCircleRobust", "RansacInlierThreshold", 55.0)]
    [InlineData("FitCircleRobust", "OutlierRatio", "Infinity")]
    [InlineData("FitCircleRobust", "OutlierRatio", -0.1)]
    [InlineData("FitCircleRobust", "OutlierRatio", 0.95)]
    [InlineData("FitArc", "MinArcAngle", "NaN")]
    [InlineData("FitArc", "MinArcAngle", 4.0)]
    [InlineData("FitArc", "MaxArcAngle", "Infinity")]
    [InlineData("FitArc", "MaxArcAngle", 361.0)]
    public void ValidateParameters_ShouldRejectNonFiniteOutOfRangeAndMalformedActiveParameters(
        string operation,
        string paramName,
        object invalidValue)
    {
        var sut = new MinEnclosingGeometryOperator(Substitute.For<ILogger<MinEnclosingGeometryOperator>>());
        var dict = new Dictionary<string, object>
        {
            ["Operation"] = operation,
            [paramName] = invalidValue
        };

        var op = CreateOperator(dict);
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_ShouldParseInvariantCultureStringsAndJsonElementsIndependentOfCurrentCulture()
    {
        var sut = new MinEnclosingGeometryOperator(Substitute.For<ILogger<MinEnclosingGeometryOperator>>());
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            using var doc = JsonDocument.Parse("""{"thresh": 128.5, "iters": 250, "inlier": "2.5"}""");
            var op = CreateOperator(new Dictionary<string, object>
            {
                ["Operation"] = "FitArc",
                ["Threshold"] = doc.RootElement.GetProperty("thresh").Clone(),
                ["RansacIterations"] = doc.RootElement.GetProperty("iters").Clone(),
                ["RansacInlierThreshold"] = doc.RootElement.GetProperty("inlier").Clone(),
                ["MinArcAngle"] = "35.5",
                ["MaxArcAngle"] = "280.5",
                ["OutlierRatio"] = "0.25"
            });

            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionDependenciesAndConsistentParameterRules()
    {
        var operatorType = typeof(MinEnclosingGeometryOperator);
        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");

        var contractProviderAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(MinEnclosingGeometryImageContractProvider));

        var dependencies = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(MinEnclosingGeometryCore));
        dependencies.Should().Contain(typeof(MinEnclosingGeometryImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));
        dependencies.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        dependencies.Should().Contain(typeof(OperatorImageDepthHelper));
        dependencies.Should().Contain(typeof(GeometricFittingEngine));
        dependencies.Should().Contain(typeof(GeometricFittingMath));
        dependencies.Should().Contain(typeof(GeometricFittingCircleSolver));

        var rawRules = operatorType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        rawRules.GroupBy(static r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(static g => g.Count() == 1);

        var rulesByParam = rawRules.ToDictionary(static r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var ransacParam in new[] { "RansacIterations", "RansacInlierThreshold", "OutlierRatio" })
        {
            rulesByParam.Should().ContainKey(ransacParam);
            var rule = rulesByParam[ransacParam];
            rule.ReasonCode.Should().Be("MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC");
            rule.DisabledWhenAll.Should().BeEquivalentTo(["Operation!=FitArc", "Operation!=FitCircleRobust"]);
            rule.HiddenWhenAll.Should().BeEquivalentTo(["Operation!=FitArc", "Operation!=FitCircleRobust"]);
            rule.IgnoredWhenAll.Should().BeEquivalentTo(["Operation!=FitArc", "Operation!=FitCircleRobust"]);
        }

        foreach (var arcParam in new[] { "MinArcAngle", "MaxArcAngle" })
        {
            rulesByParam.Should().ContainKey(arcParam);
            var rule = rulesByParam[arcParam];
            rule.ReasonCode.Should().Be("MIN_ENCLOSING_ARC_ANGLE_ONLY_IN_FIT_ARC");
            rule.DisabledWhenAll.Should().BeEquivalentTo(["Operation!=FitArc"]);
            rule.HiddenWhenAll.Should().BeEquivalentTo(["Operation!=FitArc"]);
            rule.IgnoredWhenAll.Should().BeEquivalentTo(["Operation!=FitArc"]);
        }

        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.MinEnclosingGeometry);

        var smallestCircleStates = ResolveStates(metadata, new Dictionary<string, object?> { ["Operation"] = "SmallestCircle" });
        AssertInactive(smallestCircleStates["RansacIterations"]);
        AssertInactive(smallestCircleStates["RansacInlierThreshold"]);
        AssertInactive(smallestCircleStates["OutlierRatio"]);
        AssertInactive(smallestCircleStates["MinArcAngle"]);
        AssertInactive(smallestCircleStates["MaxArcAngle"]);

        var robustCircleStates = ResolveStates(metadata, new Dictionary<string, object?> { ["Operation"] = "FitCircleRobust" });
        AssertActive(robustCircleStates["RansacIterations"]);
        AssertActive(robustCircleStates["RansacInlierThreshold"]);
        AssertActive(robustCircleStates["OutlierRatio"]);
        AssertInactive(robustCircleStates["MinArcAngle"]);
        AssertInactive(robustCircleStates["MaxArcAngle"]);

        var fitArcStates = ResolveStates(metadata, new Dictionary<string, object?> { ["Operation"] = "FitArc" });
        AssertActive(fitArcStates["RansacIterations"]);
        AssertActive(fitArcStates["RansacInlierThreshold"]);
        AssertActive(fitArcStates["OutlierRatio"]);
        AssertActive(fitArcStates["MinArcAngle"]);
        AssertActive(fitArcStates["MaxArcAngle"]);
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28ExactVariantsWithNoMinMaxAndRejectNonFiniteForFloats()
    {
        var provider = new MinEnclosingGeometryImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.MinEnclosingGeometry, ["Image"], OperatorLifecycle.Stable);
        contracts.Should().HaveCount(1);

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => v.Mode == "Default");
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToList();
        allowed.Should().HaveCount(15);
        rejected.Should().HaveCount(13);

        allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 1)
            .Verification.Should().Be(ImageContractVerification.VerifiedSupport);
        allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 1))
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);

        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        rejected.Where(v => v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S"))
            .Should().HaveCount(5)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        rejected.Where(v => v.Depth is "CV_8S" or "CV_32S")
            .Should().HaveCount(8)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Theory]
    [InlineData("SmallestCircle", "Threshold", "1,000")]
    [InlineData("SmallestCircle", "Threshold", true)]
    [InlineData("SmallestCircle", "MinArea", "1,000")]
    [InlineData("SmallestCircle", "MinArea", true)]
    [InlineData("FitCircleRobust", "RansacIterations", "1,000")]
    [InlineData("FitCircleRobust", "RansacIterations", false)]
    [InlineData("FitCircleRobust", "RansacInlierThreshold", "1,0")]
    [InlineData("FitArc", "MinArcAngle", true)]
    public void ValidateParameters_ShouldRejectThousandsSeparatorsAndBooleansForNumericParams(
        string operation,
        string paramName,
        object invalidValue)
    {
        var sut = new MinEnclosingGeometryOperator(Substitute.For<ILogger<MinEnclosingGeometryOperator>>());
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Operation"] = operation,
            [paramName] = invalidValue
        });

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlacePreserveExtensionKeysAndRejectCaseConflicts()
    {
        var imageToken = new object();
        var ctxToken = new object();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = imageToken,
            ["Operation"] = "SmallestCircle",
            ["Threshold"] = 127.0,
            ["__spatial_context__"] = ctxToken
        };

        var ok = MinEnclosingGeometryCore.TryNormalizeInputPorts(inputs, out var error);
        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs["Image"].Should().BeSameAs(imageToken);
        inputs.Should().NotContainKey("image");
        inputs["Operation"].Should().Be("SmallestCircle");
        inputs["Threshold"].Should().Be(127.0);
        inputs["__spatial_context__"].Should().BeSameAs(ctxToken);

        var conflicting = new Dictionary<string, object>
        {
            ["Image"] = imageToken,
            ["image"] = new object()
        };
        MinEnclosingGeometryCore.TryNormalizeInputPorts(conflicting, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("Conflicting");
    }

    [Fact]
    public void BisectLineSegment_ShouldKeepShortSegmentsAndSplitWideSegmentsWithinMaxSpan()
    {
        var shortSegs = MinEnclosingGeometryCore.BisectLineSegment(10, 20, 300, 40, maxSpan: 8192);
        shortSegs.Should().ContainSingle();
        shortSegs[0].Should().Be(new MinEnclosingGeometryLineSegment(10, 20, 300, 40));

        var wideSegs = MinEnclosingGeometryCore.BisectLineSegment(0, 10, 25000, 110, maxSpan: 8192);
        wideSegs.Count.Should().BeGreaterOrEqualTo(4);
        wideSegs[0].X1.Should().Be(0);
        wideSegs[0].Y1.Should().Be(10);
        wideSegs[^1].X2.Should().Be(25000);
        wideSegs[^1].Y2.Should().Be(110);
        wideSegs.Should().OnlyContain(s =>
            Math.Abs((long)s.X2 - s.X1) <= 8192 &&
            Math.Abs((long)s.Y2 - s.Y1) <= 8192);
    }

    [Fact]
    public void TryRefineCircleLeastSquares_ShouldRecoverExactCircleAndRejectDegenerateOrNonFiniteInputs()
    {
        var circlePoints = Enumerable.Range(0, 24)
            .Select(i =>
            {
                var rad = (20.0 + (120.0 * i / 23.0)) * Math.PI / 180.0;
                return new GeometryPoint2D(312.5 + (64.25 * Math.Cos(rad)), 184.75 + (64.25 * Math.Sin(rad)));
            })
            .ToArray();

        MinEnclosingGeometryCore.TryRefineCircleLeastSquares(circlePoints, out var fitted).Should().BeTrue();
        fitted.CenterX.Should().BeApproximately(312.5, 1e-6);
        fitted.CenterY.Should().BeApproximately(184.75, 1e-6);
        fitted.Radius.Should().BeApproximately(64.25, 1e-6);

        // Fewer than 3 points
        MinEnclosingGeometryCore.TryRefineCircleLeastSquares([new GeometryPoint2D(0, 0), new GeometryPoint2D(10, 0)], out _)
            .Should().BeFalse();

        // Strictly collinear points
        MinEnclosingGeometryCore.TryRefineCircleLeastSquares(
                [new GeometryPoint2D(0, 0), new GeometryPoint2D(10, 5), new GeometryPoint2D(20, 10), new GeometryPoint2D(30, 15)],
                out _)
            .Should().BeFalse();

        // Non-finite coordinates must be rejected even if >= 3 other points are finite
        MinEnclosingGeometryCore.TryRefineCircleLeastSquares(
                [circlePoints[0], circlePoints[4], circlePoints[8], new GeometryPoint2D(double.NaN, 10.0)],
                out _)
            .Should().BeFalse();
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStates(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> overrides)
    {
        return OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, overrides)
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
    }

    private static void AssertActive(OperatorParameterConstraintState state)
    {
        state.EffectiveDisabled.Should().BeFalse(state.Constraint.Parameter);
        state.EffectiveVisible.Should().BeTrue(state.Constraint.Parameter);
        state.EffectiveIgnored.Should().BeFalse(state.Constraint.Parameter);
    }

    [Fact]
    public void DeduplicatePoints_WithHugeCoordinates_AndSubpixelEllipseCondition_ShouldRemainSafeAndBounded()
    {
        var huge = new[]
        {
            new GeometryPoint2D(1e16, 1e16),
            new GeometryPoint2D(1e16 + 1e10, 1e16),
            new GeometryPoint2D(1e16, 1e16)
        };
        var deduped = MinEnclosingGeometryCore.DeduplicatePoints(huge);
        deduped.Should().HaveCount(2);

        MinEnclosingGeometryCore.CalculateEllipseCondition(0.8, 0.4).Should().BeApproximately(4.0, 1e-9);
        MinEnclosingGeometryCore.CalculateEllipseCondition(0.5, 0.5).Should().BeApproximately(1.0, 1e-9);
    }

    private static void AssertInactive(OperatorParameterConstraintState state)
    {
        state.EffectiveDisabled.Should().BeTrue(state.Constraint.Parameter);
        state.EffectiveVisible.Should().BeFalse(state.Constraint.Parameter);
        state.EffectiveIgnored.Should().BeTrue(state.Constraint.Parameter);
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("MinEnclosingCore", OperatorType.MinEnclosingGeometry, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
