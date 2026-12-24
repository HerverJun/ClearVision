using System.Reflection;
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
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CircleMeasurementPureLogicTests
{
    private static readonly string[] HoughOnlyParams = ["Dp", "MinDist", "Param1", "Param2"];

    private static readonly string[] CaliperV2GeneralParams =
    [
        "SearchCenterMode",
        "NominalRadius",
        "CaliperCount",
        "AveragingThickness",
        "ProfileSampleCount",
        "GaussianSigma",
        "EdgePolarity",
        "EdgeThreshold",
        "MinEdgeStrength",
        "MinValidCalipers",
        "MinCoverageRatio",
        "MinAngularCoverageDegrees",
        "OutlierMode",
        "RefinementLoss",
        "MaxResidualRmse"
    ];

    private static readonly string[] CaliperV2AllConditionalParams =
    [
        .. CaliperV2GeneralParams,
        "SearchCenterX",
        "SearchCenterY",
        "OutlierThreshold",
        "MaxOutlierIterations"
    ];

    [Fact]
    public void GenerationDependencies_ShouldDeclareAllExternalKernelsAndHelpers()
    {
        var dependencyTypes = typeof(CircleMeasurementOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attribute => attribute.DependencyType)
            .Where(type => type != null)
            .ToArray();

        dependencyTypes.Should().BeEquivalentTo(new[]
        {
            typeof(CircleMeasurementCore),
            typeof(CircleMeasurementImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(CircleCaliperFitV2Kernel),
            typeof(CaliperMeasurementEngine),
            typeof(IndustrialCaliperKernel),
            typeof(GeometricFittingEngine),
            typeof(GeometricFittingMath),
            typeof(GeometricFittingCircleSolver),
            typeof(GeometryRefinementKernel),
            typeof(MeasurementStatisticsHelper),
            typeof(MeasurementEvidenceFactory),
            typeof(OperatorImageDepthHelper)
        });
    }

    [Fact]
    public void ParameterRules_InHoughCircleMode_ShouldEnableHoughAndDisableV2Params()
    {
        var states = ResolveParameterStates(new Dictionary<string, object?>
        {
            ["Method"] = "HoughCircle"
        });

        foreach (var param in HoughOnlyParams)
        {
            states[param].EffectiveDisabled.Should().BeFalse(param);
            states[param].EffectiveVisible.Should().BeTrue(param);
            states[param].EffectiveIgnored.Should().BeFalse(param);
        }

        foreach (var param in CaliperV2AllConditionalParams)
        {
            states[param].EffectiveDisabled.Should().BeTrue(param);
            states[param].EffectiveVisible.Should().BeFalse(param);
            states[param].EffectiveIgnored.Should().BeTrue(param);
        }
    }

    [Fact]
    public void ParameterRules_InFitEllipseMode_ShouldDisableBothHoughAndV2Params()
    {
        var states = ResolveParameterStates(new Dictionary<string, object?>
        {
            ["Method"] = "FitEllipse"
        });

        foreach (var param in HoughOnlyParams.Concat(CaliperV2AllConditionalParams))
        {
            states[param].EffectiveDisabled.Should().BeTrue(param);
            states[param].EffectiveVisible.Should().BeFalse(param);
            states[param].EffectiveIgnored.Should().BeTrue(param);
        }
    }

    [Fact]
    public void ParameterRules_InCaliperFitV2_ShouldToggleSearchCenterAndOutlierSubModes()
    {
        var imageCenterMad = ResolveParameterStates(new Dictionary<string, object?>
        {
            ["Method"] = "CaliperFitV2",
            ["SearchCenterMode"] = "ImageCenter",
            ["OutlierMode"] = "Mad",
            ["RefinementLoss"] = "Legacy"
        });

        foreach (var param in HoughOnlyParams)
        {
            imageCenterMad[param].EffectiveDisabled.Should().BeTrue(param);
            imageCenterMad[param].EffectiveVisible.Should().BeFalse(param);
            imageCenterMad[param].EffectiveIgnored.Should().BeTrue(param);
        }

        foreach (var param in CaliperV2GeneralParams)
        {
            imageCenterMad[param].EffectiveDisabled.Should().BeFalse(param);
            imageCenterMad[param].EffectiveVisible.Should().BeTrue(param);
            imageCenterMad[param].EffectiveIgnored.Should().BeFalse(param);
        }

        imageCenterMad["SearchCenterX"].EffectiveDisabled.Should().BeTrue();
        imageCenterMad["SearchCenterX"].EffectiveVisible.Should().BeFalse();
        imageCenterMad["SearchCenterY"].EffectiveDisabled.Should().BeTrue();
        imageCenterMad["SearchCenterY"].EffectiveVisible.Should().BeFalse();
        imageCenterMad["OutlierThreshold"].EffectiveDisabled.Should().BeFalse();
        imageCenterMad["OutlierThreshold"].EffectiveVisible.Should().BeTrue();
        imageCenterMad["MaxOutlierIterations"].EffectiveDisabled.Should().BeFalse();
        imageCenterMad["MaxOutlierIterations"].EffectiveVisible.Should().BeTrue();

        var explicitNoneLegacy = ResolveParameterStates(new Dictionary<string, object?>
        {
            ["Method"] = "CaliperFitV2",
            ["SearchCenterMode"] = "Explicit",
            ["OutlierMode"] = "None",
            ["RefinementLoss"] = "Legacy"
        });

        explicitNoneLegacy["SearchCenterX"].EffectiveDisabled.Should().BeFalse();
        explicitNoneLegacy["SearchCenterX"].EffectiveVisible.Should().BeTrue();
        explicitNoneLegacy["SearchCenterY"].EffectiveDisabled.Should().BeFalse();
        explicitNoneLegacy["SearchCenterY"].EffectiveVisible.Should().BeTrue();
        explicitNoneLegacy["OutlierThreshold"].EffectiveDisabled.Should().BeTrue();
        explicitNoneLegacy["OutlierThreshold"].EffectiveVisible.Should().BeFalse();
        explicitNoneLegacy["OutlierThreshold"].EffectiveIgnored.Should().BeTrue();
        explicitNoneLegacy["MaxOutlierIterations"].EffectiveDisabled.Should().BeTrue();
        explicitNoneLegacy["MaxOutlierIterations"].EffectiveVisible.Should().BeFalse();

        var noneWithHuberRefinement = ResolveParameterStates(new Dictionary<string, object?>
        {
            ["Method"] = "CaliperFitV2",
            ["SearchCenterMode"] = "ImageCenter",
            ["OutlierMode"] = "None",
            ["RefinementLoss"] = "Huber"
        });

        noneWithHuberRefinement["OutlierThreshold"].EffectiveDisabled.Should().BeTrue();
        noneWithHuberRefinement["OutlierThreshold"].EffectiveVisible.Should().BeFalse();
        noneWithHuberRefinement["MaxOutlierIterations"].EffectiveDisabled.Should().BeFalse();
        noneWithHuberRefinement["MaxOutlierIterations"].EffectiveVisible.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_CaliperFitV2_ShouldRejectZeroMinRadiusAndRespectSearchCenterMode()
    {
        var sut = new CircleMeasurementOperator(Substitute.For<ILogger<CircleMeasurementOperator>>());

        var zeroMinRadius = CreateV2Operator(minRadius: 0, maxRadius: 100, nominalRadius: 50);
        sut.ValidateParameters(zeroMinRadius).IsValid.Should().BeFalse();

        var trimmedMode = CreateV2Operator(minRadius: 10, maxRadius: 100, nominalRadius: 50);
        trimmedMode.AddParameter(TestHelpers.CreateParameter("SearchCenterMode", " ImageCenter ", "enum"));
        trimmedMode.AddParameter(TestHelpers.CreateParameter("SearchCenterX", "NaN", "double"));
        trimmedMode.AddParameter(TestHelpers.CreateParameter("SearchCenterY", "Infinity", "double"));
        sut.ValidateParameters(trimmedMode).IsValid.Should().BeTrue();

        var explicitNonFinite = CreateV2Operator(minRadius: 10, maxRadius: 100, nominalRadius: 50);
        explicitNonFinite.AddParameter(TestHelpers.CreateParameter("SearchCenterMode", "Explicit", "enum"));
        explicitNonFinite.AddParameter(TestHelpers.CreateParameter("SearchCenterX", "NaN", "double"));
        sut.ValidateParameters(explicitNonFinite).IsValid.Should().BeFalse();

        var explicitStringInfinity = CreateV2Operator(minRadius: 10, maxRadius: 100, nominalRadius: 50);
        explicitStringInfinity.AddParameter(TestHelpers.CreateParameter("GaussianSigma", "Infinity", "double"));
        sut.ValidateParameters(explicitStringInfinity).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("Dp", "NaN")]
    [InlineData("Dp", "Infinity")]
    [InlineData("MinDist", "NaN")]
    [InlineData("Param1", "-Infinity")]
    [InlineData("Param2", "not-a-number")]
    [InlineData("MinRadius", "12.5")]
    public void ValidateParameters_InHoughCircleMode_ShouldRejectNonFiniteAndMalformedValues(string paramName, object badValue)
    {
        var sut = new CircleMeasurementOperator(Substitute.For<ILogger<CircleMeasurementOperator>>());
        var op = new Operator("circle-hough-bad", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "HoughCircle", "enum"));
        op.AddParameter(TestHelpers.CreateParameter(paramName, badValue, "string"));
        // Inactive V2 parameter should remain ignored in HoughCircle mode
        op.AddParameter(TestHelpers.CreateParameter("NominalRadius", -999.0, "double"));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryFitRefinedCircleFromCaliperPoints_ShouldTrimSpecularGlintOutliersAndRejectLargeSeedDrift()
    {
        const double trueCx = 120.0;
        const double trueCy = 95.0;
        const double trueR = 45.0;

        var pointsWithGlints = Enumerable.Range(0, 36)
            .Select(index =>
            {
                var angle = index * (2.0 * Math.PI / 36.0);
                // 3 localized caliper rays snap to a +16 px external specular glint
                var r = index is 4 or 5 or 6 ? trueR + 16.0 : trueR;
                return new Point2f(
                    (float)(trueCx + (r * Math.Cos(angle))),
                    (float)(trueCy + (r * Math.Sin(angle))));
            })
            .ToArray();

        var ok = CircleMeasurementOperator.TryFitRefinedCircleFromCaliperPoints(
            pointsWithGlints,
            seedCenterX: 120.5,
            seedCenterY: 94.5,
            seedRadius: 45.2,
            minRadius: 30,
            maxRadius: 60,
            out var refinedCenter,
            out var refinedRadius,
            out var rmse,
            out var inlierCount);

        ok.Should().BeTrue();
        inlierCount.Should().Be(33);
        refinedCenter.X.Should().BeApproximately(trueCx, 0.05);
        refinedCenter.Y.Should().BeApproximately(trueCy, 0.05);
        refinedRadius.Should().BeApproximately(trueR, 0.05);
        rmse.Should().BeLessThan(0.05);

        // Grossly drifted circle far from Hough seed must be rejected so caller retains Hough seed
        var driftedPoints = Enumerable.Range(0, 24)
            .Select(index =>
            {
                var angle = index * (2.0 * Math.PI / 24.0);
                return new Point2f(
                    (float)(160.0 + (95.0 * Math.Cos(angle))),
                    (float)(140.0 + (95.0 * Math.Sin(angle))));
            })
            .ToArray();

        CircleMeasurementOperator.TryFitRefinedCircleFromCaliperPoints(
            driftedPoints,
            seedCenterX: trueCx,
            seedCenterY: trueCy,
            seedRadius: trueR,
            minRadius: 30,
            maxRadius: 60,
            out _,
            out _,
            out _,
            out _).Should().BeFalse();
    }

    [Fact]
    public void ResolveNonV2UncertaintyPx_ShouldFallbackToDefaultWhenResidualRmseIsNaN()
    {
        var unrefinedHough = new List<Dictionary<string, object>>
        {
            new() { ["ResidualRmse"] = double.NaN }
        };
        var refinedHough = new List<Dictionary<string, object>>
        {
            new() { ["ResidualRmse"] = 0.23 }
        };
        var fitEllipse = new List<Dictionary<string, object>>
        {
            new() { ["Circularity"] = 0.96 }
        };

        CircleMeasurementOperator.ResolveNonV2UncertaintyPx(true, unrefinedHough).Should().Be(0.5);
        CircleMeasurementOperator.ResolveNonV2UncertaintyPx(true, refinedHough).Should().BeApproximately(0.23, 1e-12);
        CircleMeasurementOperator.ResolveNonV2UncertaintyPx(true, fitEllipse).Should().Be(0.5);
        double.IsNaN(CircleMeasurementOperator.ResolveNonV2UncertaintyPx(false, unrefinedHough)).Should().BeTrue();
    }

    [Fact]
    public void BuildMeasurementQualityFlags_ShouldOnlyAttachLegacyCompatibilityForCaliperFitV2()
    {
        var nonV2Flags = CircleMeasurementOperator.BuildMeasurementQualityFlags(null, Array.Empty<double>(), "Legacy");
        nonV2Flags.Should().Contain("HeuristicUncertainty");
        nonV2Flags.Should().NotContain("LegacyCompatibility");
        nonV2Flags.Should().NotContain("UncalibratedCovariance");
        nonV2Flags.Should().NotContain("OutliersPresent");

        var v2Result = new CircleCaliperFitV2Result
        {
            Success = true,
            OutlierPoints = [new CircleCaliperFitV2Point(1, 2, 0, 0, 10, 5, "DarkToLight")]
        };
        var v2LegacyFlags = CircleMeasurementOperator.BuildMeasurementQualityFlags(v2Result, [1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0], "Legacy");
        v2LegacyFlags.Should().Contain(["HeuristicUncertainty", "UncalibratedCovariance", "OutliersPresent", "LegacyCompatibility"]);

        var v2HuberFlags = CircleMeasurementOperator.BuildMeasurementQualityFlags(v2Result, Array.Empty<double>(), "Huber");
        v2HuberFlags.Should().NotContain("LegacyCompatibility");
        v2HuberFlags.Should().Contain("OutliersPresent");
    }

    [Fact]
    public void TryComputeCircularityRoi_ShouldClipLeftAndTopEdgesWithoutOverExtending()
    {
        var imageSize = new Size(200, 150);

        CircleMeasurementOperator.TryComputeCircularityRoi(imageSize, new Point(100, 75), 30, out var interior).Should().BeTrue();
        interior.Should().Be(new OpenCvSharp.Rect(70, 45, 60, 60));

        CircleMeasurementOperator.TryComputeCircularityRoi(imageSize, new Point(20, 15), 50, out var clipped).Should().BeTrue();
        clipped.Should().Be(new OpenCvSharp.Rect(0, 0, 70, 65));

        CircleMeasurementOperator.TryComputeCircularityRoi(imageSize, new Point(-60, 50), 50, out _).Should().BeFalse();
        CircleMeasurementOperator.TryComputeCircularityRoi(imageSize, new Point(50, 50), 0, out _).Should().BeFalse();
    }

    [Fact]
    public void IsValidFittedEllipse_And_IsFrameSizedContour_ShouldEnforceGeometryGuards()
    {
        CircleMeasurementOperator.IsValidFittedEllipse(new RotatedRect(new Point2f(50, 50), new Size2f(40, 40), 0)).Should().BeTrue();
        CircleMeasurementOperator.IsValidFittedEllipse(new RotatedRect(new Point2f(50, 50), new Size2f(0, 40), 0)).Should().BeFalse();
        CircleMeasurementOperator.IsValidFittedEllipse(new RotatedRect(new Point2f(50, 50), new Size2f(-5, 40), 0)).Should().BeFalse();
        CircleMeasurementOperator.IsValidFittedEllipse(new RotatedRect(new Point2f(float.NaN, 50), new Size2f(40, 40), 0)).Should().BeFalse();

        CircleMeasurementOperator.IsFrameSizedContour(new OpenCvSharp.Rect(0, 0, 200, 200), new Size(200, 200)).Should().BeTrue();
        CircleMeasurementOperator.IsFrameSizedContour(new OpenCvSharp.Rect(40, 40, 80, 80), new Size(200, 200)).Should().BeFalse();
    }

    [Fact]
    public void SortCircleCandidates_And_LeastSquaresFit_ShouldMaintainOrderAndAccuracy()
    {
        var results = new List<Dictionary<string, object>>
        {
            new() { ["ResidualRmse"] = double.NaN, ["Circularity"] = 0.99 },
            new() { ["ResidualRmse"] = 0.80, ["Circularity"] = 0.85 },
            new() { ["ResidualRmse"] = 0.25, ["Circularity"] = 0.90 }
        };
        var dataList = new List<CircleData>
        {
            new(10f, 10f, 10f),
            new(20f, 20f, 20f),
            new(30f, 30f, 30f)
        };

        CircleMeasurementOperator.SortCircleCandidates(results, dataList);

        dataList.Select(circle => circle.Radius).Should().ContainInOrder(30f, 20f, 10f);

        var points = Enumerable.Range(0, 36)
            .Select(index =>
            {
                var angle = index * (2.0 * Math.PI / 36.0);
                return new Point2f(
                    (float)(120.5 + (42.25 * Math.Cos(angle))),
                    (float)(88.75 + (42.25 * Math.Sin(angle))));
            })
            .ToArray();

        var (cx, cy, r) = CircleMeasurementOperator.FitCircleLeastSquares(points);
        cx.Should().BeApproximately(120.5, 1e-4);
        cy.Should().BeApproximately(88.75, 1e-4);
        r.Should().BeApproximately(42.25, 1e-4);
        CircleMeasurementOperator.ComputeCircleRmse(points, cx, cy, r).Should().BeLessThan(1e-4);

        var collinear = new[] { new Point2f(0, 0), new Point2f(10, 0), new Point2f(20, 0) };
        var degenerate = CircleMeasurementOperator.FitCircleLeastSquares(collinear);
        double.IsNaN(degenerate.r).Should().BeTrue();

        var withNonFinite = new[] { new Point2f(0, 0), new Point2f(float.NaN, 10), new Point2f(20, 0), new Point2f(10, 10) };
        var nonFiniteResult = CircleMeasurementOperator.FitCircleLeastSquares(withNonFinite);
        double.IsNaN(nonFiniteResult.r).Should().BeTrue();
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.4)]
    [InlineData(0.25)]
    public void MigratedCircleCaliperPaths_Across1x25x4xOversampling_ShouldLocateContinuousStepEdgeWithin005Px(
        double samplePitchPx)
    {
        const double scanLengthPx = 32.0;
        const double trueEdgePx = 12.37;
        var sampleCount = (int)Math.Round(scanLengthPx / samplePitchPx) + 1;
        var profile = new double[sampleCount];
        var invDenom = 1.0 / (0.6 * Math.Sqrt(2.0));
        for (var i = 0; i < sampleCount; i++)
        {
            var x = i * samplePitchPx;
            var step = 0.5 * (1.0 + ApproximateErf((x - trueEdgePx) * invDenom));
            profile[i] = 220.0 - (180.0 * step);
        }

        // 1. CircleMeasurementOperator radial caliper refinement path
        var radialOk = CircleMeasurementOperator.TrySelectRadialCaliperEdge(
            profile,
            searchHalfWidth: scanLengthPx * 0.5,
            CancellationToken.None,
            out var radialEdge);
        radialOk.Should().BeTrue();
        Math.Abs(radialEdge.PhysicalPositionPx - trueEdgePx).Should().BeLessThan(0.05);

        // 2. CircleCaliperFitV2Kernel profile edge detection path (including GaussianSigma = 0.0 clamping to 0.5)
        var expectedSamplePos = trueEdgePx / samplePitchPx;
        foreach (var sigma in new[] { 1.2, 0.0 })
        {
            var v2Edges = CircleCaliperFitV2Kernel.DetectAndOrderProfileEdges(
                profile,
                samplePitchPx,
                expectedSamplePos,
                gaussianSigma: sigma,
                edgeThreshold: 0.0,
                minEdgeStrength: 4.0,
                polarityName: "LightToDark",
                CancellationToken.None,
                out var effectiveThreshold);

            v2Edges.Should().ContainSingle();
            effectiveThreshold.Should().BeGreaterThanOrEqualTo(4.0);
            Math.Abs(v2Edges[0].PhysicalPositionPx - trueEdgePx).Should().BeLessThan(0.05);
        }
    }

    private static double ApproximateErf(double x)
    {
        var sign = x < 0.0 ? -1.0 : 1.0;
        var ax = Math.Abs(x);
        var t = 1.0 / (1.0 + (0.3275911 * ax));
        var y = 1.0 - (((((((((1.061405429 * t) - 1.453152027) * t) + 1.421413741) * t) - 0.284496736) * t) + 0.254829592) * t * Math.Exp(-(ax * ax)));
        return sign * y;
    }

    [Fact]
    public void ExtractRefinementCovariance_ShouldOrderByIndex()
    {
        var diagnostics = new List<CircleCaliperFitV2Diagnostic>
        {
            new("refinement.covariance.2", "c2", 2.0),
            new("fit.radius", "r", 50.0),
            new("refinement.covariance.0", "c0", 0.5),
            new("refinement.covariance.1", "c1", 1.0)
        };

        CircleMeasurementOperator.ExtractRefinementCovariance(diagnostics)
            .Should().ContainInOrder(0.5, 1.0, 2.0);
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveParameterStates(
        IReadOnlyDictionary<string, object?> values)
    {
        var metadata = new OperatorMetadataScanner().Scan()
            .Single(item => item.Type == OperatorType.CircleMeasurement);
        return OperatorParameterConstraintEvaluator.ResolveStates(metadata, values)
            .ToDictionary(state => state.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
    }

    private static Operator CreateV2Operator(int minRadius, int maxRadius, double nominalRadius)
    {
        var op = new Operator("circle-v2-pure", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "CaliperFitV2", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MinRadius", minRadius, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxRadius", maxRadius, "int"));
        op.AddParameter(TestHelpers.CreateParameter("NominalRadius", nominalRadius, "double"));
        return op;
    }
}
