using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class GeometricFittingEngineTests
{
    [Fact]
    public void FitLine_WithVerticalLine_ShouldAvoidSlopeSingularityAndProjectExactSpan()
    {
        var points = Enumerable.Range(0, 41)
            .Select(i => new GeoPoint2D(84.25, 30.5 + (i * 4.0)))
            .ToArray();

        var result = GeometricFittingEngine.FitLine(points, GeoRobustEstimator.Tukey);

        result.Success.Should().BeTrue(result.FailureReason);
        result.X0.Should().BeApproximately(84.25, 1e-6);
        Math.Abs(result.AngleDegrees).Should().BeApproximately(90.0, 1e-4);
        result.SegmentLength.Should().BeApproximately(160.0, 1e-5);
        Math.Min(result.SegmentStartY, result.SegmentEndY).Should().BeApproximately(30.5, 1e-5);
        Math.Max(result.SegmentStartY, result.SegmentEndY).Should().BeApproximately(190.5, 1e-5);
    }

    [Fact]
    public void FitLine_WithWeldSpatterOutliers_GeoTukeyShouldRejectOutliersAndKeepUnpollutedUncertainty()
    {
        const double gtAngleDeg = -21.5;
        var rad = gtAngleDeg * Math.PI / 180.0;
        var dx = Math.Cos(rad);
        var dy = Math.Sin(rad);
        var nx = -dy;
        var ny = dx;
        var rng = new Random(20261210);

        var points = new GeoPoint2D[140];
        for (var i = 0; i < points.Length; i++)
        {
            var s = -130.0 + (260.0 * i / (points.Length - 1.0));
            var offset = (rng.NextDouble() - 0.5) * 0.20;
            if (i is >= 90 and < 112)
            {
                offset += 16.0;
            }

            points[i] = new GeoPoint2D(
                180.0 + (s * dx) + (offset * nx),
                140.0 + (s * dy) + (offset * ny));
        }

        var result = GeometricFittingEngine.FitLine(points, GeoRobustEstimator.Tukey);

        result.Success.Should().BeTrue(result.FailureReason);
        NormalizeLineAngleDiff(result.AngleDegrees, gtAngleDeg).Should().BeLessThan(0.05);
        var centerOffsetErr = Math.Abs((nx * (result.X0 - 180.0)) + (ny * (result.Y0 - 140.0)));
        centerOffsetErr.Should().BeLessThan(0.05);
        result.SegmentLength.Should().BeApproximately(260.0, 0.5);
        result.InlierCount.Should().Be(118);
        result.InlierResidualMax.Should().BeLessThan(0.30);
        result.AllResidualMax.Should().BeGreaterThan(14.0);
        result.UncertaintyPx.Should().BeLessThan(0.05);
    }

    [Fact]
    public void FitCircle_On75DegreePartialArcWithBurrOutliers_TaubinGeoTukeyShouldEliminateKasaCollapse()
    {
        const double gtCx = 160.0;
        const double gtCy = 150.0;
        const double gtR = 85.0;
        var rng = new Random(4207);

        var points = new GeoPoint2D[80];
        for (var i = 0; i < points.Length; i++)
        {
            var deg = 20.0 + (75.0 * i / (points.Length - 1.0));
            var rad = deg * Math.PI / 180.0;
            var rNoise = (rng.NextDouble() - 0.5) * 0.40;
            if (i % 13 == 4)
            {
                rNoise += 8.5;
            }

            var r = gtR + rNoise;
            points[i] = new GeoPoint2D(gtCx + (r * Math.Cos(rad)), gtCy + (r * Math.Sin(rad)));
        }

        var result = GeometricFittingEngine.FitCircle(points, GeoRobustEstimator.Tukey);

        result.Success.Should().BeTrue(result.FailureReason);
        result.Radius.Should().BeApproximately(gtR, 0.80);
        result.CenterX.Should().BeApproximately(gtCx, 0.90);
        result.CenterY.Should().BeApproximately(gtCy, 0.90);
        result.AngularSpanDegrees.Should().BeApproximately(75.0, 3.0);
        result.InlierCount.Should().BeLessThan(points.Length);
        result.UncertaintyPx.Should().BeLessThan(0.10);
    }

    [Fact]
    public void FitCircle_With40PercentClusteredOutliers_RansacTukeyShouldRecoverExactCircle()
    {
        const double gtCx = 110.5;
        const double gtCy = 95.25;
        const double gtR = 48.6;
        var points = new List<GeoPoint2D>(150);

        for (var i = 0; i < 90; i++)
        {
            var rad = 2.0 * Math.PI * i / 90.0;
            var r = gtR + (Math.Sin(i * 1.7) * 0.08);
            points.Add(new GeoPoint2D(gtCx + (r * Math.Cos(rad)), gtCy + (r * Math.Sin(rad))));
        }

        for (var i = 0; i < 60; i++)
        {
            points.Add(new GeoPoint2D(200.0 + (i * 0.8), 160.0 + ((i % 7) * 2.5)));
        }

        var result = GeometricFittingEngine.FitCircle(
            points.ToArray(),
            GeoRobustEstimator.RansacTukey,
            ransacIterations: 250,
            ransacInlierThreshold: 1.5);

        result.Success.Should().BeTrue(result.FailureReason);
        result.CenterX.Should().BeApproximately(gtCx, 0.08);
        result.CenterY.Should().BeApproximately(gtCy, 0.08);
        result.Radius.Should().BeApproximately(gtR, 0.08);
        result.InlierCount.Should().Be(90);
    }

    [Fact]
    public void FitCircle_WithCollinearPoints_ShouldFailClosedInsteadOfInfiniteRadius()
    {
        var collinear = Enumerable.Range(0, 20)
            .Select(i => new GeoPoint2D(10.0 + (i * 3.0), 25.0 + (i * 1.5)))
            .ToArray();

        var result = GeometricFittingEngine.FitCircle(collinear, GeoRobustEstimator.Tukey);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public void FitEllipse_WithExact5Points_HalirFlusserShouldRecoverTrueEllipse()
    {
        const double cx = 140.0;
        const double cy = 115.0;
        const double major = 120.0;
        const double minor = 64.0;
        const double angleDeg = 35.0;

        double[] sampleAngles = [10.0, 75.0, 145.0, 225.0, 305.0];
        var points = sampleAngles
            .Select(deg => SampleEllipsePoint(cx, cy, major, minor, angleDeg, deg))
            .ToArray();

        var result = GeometricFittingEngine.FitEllipse(points, GeoRobustEstimator.L2);

        result.Success.Should().BeTrue(result.FailureReason);
        result.CenterX.Should().BeApproximately(cx, 1e-3);
        result.CenterY.Should().BeApproximately(cy, 1e-3);
        result.MajorAxis.Should().BeApproximately(major, 1e-3);
        result.MinorAxis.Should().BeApproximately(minor, 1e-3);
        NormalizeLineAngleDiff(result.AngleDegrees, angleDeg).Should().BeLessThan(1e-3);
    }

    [Fact]
    public void FitEllipse_OnOccludedArcWithSpecularSpur_RansacTukeyShouldRecoverGeometry()
    {
        const double cx = 180.0;
        const double cy = 150.0;
        const double major = 170.0;
        const double minor = 92.0;
        const double angleDeg = 32.5;
        var rng = new Random(7788);

        var points = new List<GeoPoint2D>(200);
        for (var i = 0; i < 160; i++)
        {
            var tDeg = 25.0 + (290.0 * i / 159.0);
            var pt = SampleEllipsePoint(cx, cy, major, minor, angleDeg, tDeg);
            points.Add(new GeoPoint2D(
                pt.X + ((rng.NextDouble() - 0.5) * 0.40),
                pt.Y + ((rng.NextDouble() - 0.5) * 0.40)));
        }

        for (var i = 0; i < 36; i++)
        {
            var t = i / 35.0;
            points.Add(new GeoPoint2D(
                245.0 + (42.0 * t),
                195.0 + (24.0 * Math.Sin(t * 3.0))));
        }

        var result = GeometricFittingEngine.FitEllipse(
            points.ToArray(),
            GeoRobustEstimator.RansacTukey,
            ransacIterations: 220,
            ransacInlierThreshold: 2.5);

        result.Success.Should().BeTrue(result.FailureReason);
        result.CenterX.Should().BeApproximately(cx, 0.35);
        result.CenterY.Should().BeApproximately(cy, 0.35);
        result.MajorAxis.Should().BeApproximately(major, 0.80);
        result.MinorAxis.Should().BeApproximately(minor, 0.80);
        NormalizeLineAngleDiff(result.AngleDegrees, angleDeg).Should().BeLessThan(0.50);
        result.InlierCount.Should().BeGreaterThanOrEqualTo(155);
    }

    [Fact]
    public void FitEllipse_WithCollinearPoints_ShouldFailClosed()
    {
        var collinear = Enumerable.Range(0, 12)
            .Select(i => new GeoPoint2D(5.0 * i, (2.0 * i) + 3.0))
            .ToArray();

        var result = GeometricFittingEngine.FitEllipse(collinear, GeoRobustEstimator.Tukey);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public void FitMethods_WithNonFiniteAndCoincidentPoints_ShouldFilterOrFailClosedCleanly()
    {
        GeoPoint2D[] pointsWithNaN =
        [
            new(double.NaN, 10.0),
            new(10.0, 20.0),
            new(20.0, 30.0),
            new(30.0, 40.0),
            new(double.PositiveInfinity, 50.0)
        ];

        var line = GeometricFittingEngine.FitLine(pointsWithNaN, GeoRobustEstimator.Huber);
        line.Success.Should().BeTrue();
        line.AngleDegrees.Should().BeApproximately(45.0, 1e-4);

        GeoPoint2D[] coincident = [new(15.0, 15.0), new(15.0, 15.0), new(15.0, 15.0)];
        GeometricFittingEngine.FitLine(coincident).Success.Should().BeFalse();
        GeometricFittingEngine.FitCircle(coincident).Success.Should().BeFalse();
    }

    [Fact]
    public void FitMethods_WithCanceledToken_ShouldThrowOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var points = Enumerable.Range(0, 20)
            .Select(i => SampleEllipsePoint(100, 100, 80, 50, 15, i * 18.0))
            .ToArray();

        Action actLine = () => GeometricFittingEngine.FitLine(points, GeoRobustEstimator.RansacTukey, cancellationToken: cts.Token);
        Action actCircle = () => GeometricFittingEngine.FitCircle(points, GeoRobustEstimator.RansacTukey, cancellationToken: cts.Token);
        Action actEllipse = () => GeometricFittingEngine.FitEllipse(points, GeoRobustEstimator.RansacTukey, cancellationToken: cts.Token);

        actLine.Should().Throw<OperationCanceledException>();
        actCircle.Should().Throw<OperationCanceledException>();
        actEllipse.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void FitCircle_RepeatedRuns_ShouldBeBitwiseDeterministic()
    {
        var points = Enumerable.Range(0, 64)
            .Select(i =>
            {
                var rad = 2.0 * Math.PI * i / 64.0;
                var r = 42.35 + (i % 11 == 0 ? 9.0 : Math.Cos(i) * 0.05);
                return new GeoPoint2D(80.2 + (r * Math.Cos(rad)), 75.8 + (r * Math.Sin(rad)));
            })
            .ToArray();

        var first = GeometricFittingEngine.FitCircle(points, GeoRobustEstimator.RansacTukey);
        for (var run = 0; run < 20; run++)
        {
            var next = GeometricFittingEngine.FitCircle(points, GeoRobustEstimator.RansacTukey);
            BitConverter.DoubleToInt64Bits(next.CenterX).Should().Be(BitConverter.DoubleToInt64Bits(first.CenterX));
            BitConverter.DoubleToInt64Bits(next.CenterY).Should().Be(BitConverter.DoubleToInt64Bits(first.CenterY));
            BitConverter.DoubleToInt64Bits(next.Radius).Should().Be(BitConverter.DoubleToInt64Bits(first.Radius));
        }
    }


    [Fact]
    public void DevernayPlusFitCircle_OnUnevenLightingBlurredDisk_ShouldAchieveSubpixelAccuracy()
    {
        const int width = 320;
        const int height = 240;
        const double gtCx = 162.35;
        const double gtCy = 118.65;
        const double gtR = 56.40;

        var gray = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var dist = Math.Sqrt(((x - gtCx) * (x - gtCx)) + ((y - gtCy) * (y - gtCy)));
                var edgeCoverage = 1.0 / (1.0 + Math.Exp((dist - gtR) / 0.75));
                var scale = 0.45 + (0.75 * x / (width - 1.0));
                gray[(y * width) + x] = Math.Clamp(Math.Round((38.0 + (165.0 * edgeCoverage)) * scale), 0, 255);
            }
        }

        var edges = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(gray, width, height, sigma: 1.3, lowThreshold: 22.0, highThreshold: 50.0, minContourLength: 10);
        var pts = edges.Points.Select(p => new GeoPoint2D(p.X, p.Y)).ToArray();
        var fit = GeometricFittingEngine.FitCircle(pts, GeoRobustEstimator.Tukey);

        fit.Success.Should().BeTrue(fit.FailureReason);
        fit.CenterX.Should().BeApproximately(gtCx, 0.08);
        fit.CenterY.Should().BeApproximately(gtCy, 0.08);
        fit.Radius.Should().BeApproximately(gtR, 0.08);
    }


    [Fact]
    public void RansacTukey_With60PercentDispersedOutliers_ShouldPreserveConsensusScaleAndNeverReadmitOutliers()
    {
        // 复现 >50% 离群占比场景：40 个精确水平线内点 (x in [20, 137], y = 50) + 60 个广泛分散离群点 (残差 10..600，且 x 延伸至 500)
        var linePoints = new List<GeoPoint2D>(100);
        for (var i = 0; i < 40; i++)
        {
            linePoints.Add(new GeoPoint2D(20.0 + (i * 3.0), 50.0));
        }

        for (var i = 1; i <= 60; i++)
        {
            linePoints.Add(new GeoPoint2D(20.0 + ((i * 37) % 117), 50.0 + (i * 10.0)));
        }

        var lineFit = GeometricFittingEngine.FitLine(
            linePoints.ToArray(),
            GeoRobustEstimator.RansacTukey,
            ransacIterations: 400,
            ransacInlierThreshold: 2.0);

        lineFit.Success.Should().BeTrue(lineFit.FailureReason);
        lineFit.InlierCount.Should().Be(40);
        NormalizeLineAngleDiff(lineFit.AngleDegrees, 0.0).Should().BeLessThan(1e-4);
        lineFit.SegmentLength.Should().BeApproximately(117.0, 1e-4);

        // 圆拟合同样验证 40 内点 + 60 大残差离群点（60% 离群率）
        var circlePoints = new List<GeoPoint2D>(100);
        for (var i = 0; i < 40; i++)
        {
            var rad = 2.0 * Math.PI * i / 40.0;
            circlePoints.Add(new GeoPoint2D(100.0 + (45.0 * Math.Cos(rad)), 100.0 + (45.0 * Math.Sin(rad))));
        }

        for (var i = 1; i <= 60; i++)
        {
            circlePoints.Add(new GeoPoint2D(180.0 + (i * 7.0), 180.0 + ((i % 11) * 19.0)));
        }

        var circleFit = GeometricFittingEngine.FitCircle(
            circlePoints.ToArray(),
            GeoRobustEstimator.RansacTukey,
            ransacIterations: 500,
            ransacInlierThreshold: 1.5);

        circleFit.Success.Should().BeTrue(circleFit.FailureReason);
        circleFit.InlierCount.Should().Be(40);
        circleFit.Radius.Should().BeApproximately(45.0, 1e-3);

        // 椭圆拟合验证 45 内点 + 55 大残差离群点（55% 离群率）
        var ellipsePoints = new List<GeoPoint2D>(100);
        for (var i = 0; i < 45; i++)
        {
            ellipsePoints.Add(SampleEllipsePoint(120.0, 110.0, 110.0, 60.0, 25.0, i * 8.0));
        }

        for (var i = 1; i <= 55; i++)
        {
            ellipsePoints.Add(new GeoPoint2D(240.0 + (i * 8.0), 220.0 + ((i % 9) * 23.0)));
        }

        var ellipseFit = GeometricFittingEngine.FitEllipse(
            ellipsePoints.ToArray(),
            GeoRobustEstimator.RansacTukey,
            ransacIterations: 800,
            ransacInlierThreshold: 2.0);

        ellipseFit.Success.Should().BeTrue(ellipseFit.FailureReason);
        ellipseFit.InlierCount.Should().Be(45);
        ellipseFit.MajorAxis.Should().BeApproximately(110.0, 0.05);
        ellipseFit.MinorAxis.Should().BeApproximately(60.0, 0.05);
    }


    [Fact]
    public void FitEllipse_WithAlternatingBimodalRadialNoise_GeoTukeyShouldPreserveSignedMadAndRetainAllInliers()
    {
        // 100 个在半径 49 与 51 之间交替采样的圆/椭圆轮廓点：无符号残差恒为 ~1.0，若未保留符号会导致中心化 MAD 塌缩为 0 并误杀全部内点
        var points = new GeoPoint2D[100];
        for (var i = 0; i < points.Length; i++)
        {
            var rad = 2.0 * Math.PI * i / points.Length;
            var r = (i & 1) == 0 ? 49.0 : 51.0;
            points[i] = new GeoPoint2D(120.0 + (r * Math.Cos(rad)), 95.0 + (r * Math.Sin(rad)));
        }

        var result = GeometricFittingEngine.FitEllipse(points, GeoRobustEstimator.Tukey);

        result.Success.Should().BeTrue(result.FailureReason);
        result.InlierCount.Should().Be(100);
        result.CenterX.Should().BeApproximately(120.0, 0.05);
        result.CenterY.Should().BeApproximately(95.0, 0.05);
        result.MajorAxis.Should().BeApproximately(100.0, 0.15);
        result.MinorAxis.Should().BeApproximately(100.0, 0.15);
    }


    [Fact]
    public void FitLineAndCircle_WithParallelAndLeverageBiasedL2Seeds_GeoTukeyShouldRecenterAndConvergeToExactInliers()
    {
        // 1. 平行偏移离群点：80 个精确共线内点 (i, 0) + 20 个平行偏移离群点 (1.5 + 4*i, 10)，初始 L2 直线在 y=2
        var parallelPoints = new List<GeoPoint2D>(100);
        for (var i = 0; i < 80; i++)
        {
            parallelPoints.Add(new GeoPoint2D(i, 0.0));
        }

        for (var i = 0; i < 20; i++)
        {
            parallelPoints.Add(new GeoPoint2D(1.5 + (4.0 * i), 10.0));
        }

        var parallelFit = GeometricFittingEngine.FitLine(parallelPoints.ToArray(), GeoRobustEstimator.Tukey);
        parallelFit.Success.Should().BeTrue(parallelFit.FailureReason);
        parallelFit.InlierCount.Should().Be(80);
        parallelFit.Y0.Should().BeApproximately(0.0, 1e-6);
        NormalizeLineAngleDiff(parallelFit.AngleDegrees, 0.0).Should().BeLessThan(1e-5);
        parallelFit.SegmentLength.Should().BeApproximately(79.0, 1e-5);

        // 2. 末端高杠杆斜率拉偏离群点：80 个精确共线内点 (i, 0) + 18 个集中在末端的离群点 (70 + 0.5*i, 22)
        var leveragePoints = new List<GeoPoint2D>(98);
        for (var i = 0; i < 80; i++)
        {
            leveragePoints.Add(new GeoPoint2D(i, 0.0));
        }

        for (var i = 0; i < 18; i++)
        {
            leveragePoints.Add(new GeoPoint2D(70.0 + (0.5 * i), 22.0));
        }

        var leverageFit = GeometricFittingEngine.FitLine(leveragePoints.ToArray(), GeoRobustEstimator.Tukey);
        leverageFit.Success.Should().BeTrue(leverageFit.FailureReason);
        leverageFit.InlierCount.Should().Be(80);
        NormalizeLineAngleDiff(leverageFit.AngleDegrees, 0.0).Should().BeLessThan(1e-4);

        // 3. 非 RANSAC GeoTukey 圆拟合带单侧偏置离群点：80 个精确圆点 + 16 个外侧偏置点
        var circlePoints = new List<GeoPoint2D>(96);
        for (var i = 0; i < 80; i++)
        {
            var rad = 2.0 * Math.PI * i / 80.0;
            circlePoints.Add(new GeoPoint2D(100.0 + (50.0 * Math.Cos(rad)), 100.0 + (50.0 * Math.Sin(rad))));
        }

        for (var i = 0; i < 16; i++)
        {
            var rad = 2.0 * Math.PI * i / 16.0;
            circlePoints.Add(new GeoPoint2D(100.0 + (62.0 * Math.Cos(rad)), 100.0 + (62.0 * Math.Sin(rad))));
        }

        var circleFit = GeometricFittingEngine.FitCircle(circlePoints.ToArray(), GeoRobustEstimator.Tukey);
        circleFit.Success.Should().BeTrue(circleFit.FailureReason);
        circleFit.InlierCount.Should().Be(80);
        circleFit.Radius.Should().BeApproximately(50.0, 1e-4);
    }


    [Fact]
    public void TryFitWeightedCircleTaubin_WithAlternatingRadii_ShouldMatchExactTaubinMomentFormulaWithoutEigenvalueInflation()
    {
        var points = new GeoPoint2D[100];
        var weights = new double[100];
        for (var i = 0; i < points.Length; i++)
        {
            var rad = 2.0 * Math.PI * i / points.Length;
            var r = (i & 1) == 0 ? 40.0 : 60.0;
            points[i] = new GeoPoint2D(80.0 + (r * Math.Cos(rad)), 65.0 + (r * Math.Sin(rad)));
            weights[i] = 1.0;
        }

        var ok = GeometricFittingEngine.TryFitWeightedCircleTaubin(points, weights, maxAllowedRadius: 1e6, out var circle);

        ok.Should().BeTrue();
        circle.CenterX.Should().BeApproximately(80.0, 1e-6);
        circle.CenterY.Should().BeApproximately(65.0, 1e-6);
        // Taubin 在对称双半径环上的精确解析解为 sqrt((40^2 + 60^2) / 2) = sqrt(2600) ≈ 50.990195
        circle.Radius.Should().BeApproximately(Math.Sqrt(2600.0), 1e-4);
    }

    private static GeoPoint2D SampleEllipsePoint(
        double cx,
        double cy,
        double major,
        double minor,
        double angleDeg,
        double paramDeg)
    {
        var rad = angleDeg * Math.PI / 180.0;
        var t = paramDeg * Math.PI / 180.0;
        var lx = 0.5 * major * Math.Cos(t);
        var ly = 0.5 * minor * Math.Sin(t);
        return new GeoPoint2D(
            cx + (lx * Math.Cos(rad)) - (ly * Math.Sin(rad)),
            cy + (lx * Math.Sin(rad)) + (ly * Math.Cos(rad)));
    }

    private static double NormalizeLineAngleDiff(double a, double b)
    {
        var diff = (a - b) % 180.0;
        if (diff > 90.0) diff -= 180.0;
        if (diff < -90.0) diff += 180.0;
        return Math.Abs(diff);
    }

    [Fact]
    public void FitEllipse_WithOutlierNearCenter_ShouldBoundSampsonResidualAndAvoidBlowup()
    {
        var points = new List<GeoPoint2D>();
        for (var i = 0; i < 48; i++)
        {
            points.Add(SampleEllipsePoint(120.0, 90.0, 100.0, 60.0, 25.0, i * (360.0 / 48.0)));
        }

        // Inject an outlier right next to the ellipse center where Sampson gradient norm approaches zero.
        points.Add(new GeoPoint2D(120.0 + 1e-4, 90.0));

        var result = GeometricFittingEngine.FitEllipse(points.ToArray(), GeoRobustEstimator.Tukey);

        result.Success.Should().BeTrue();
        result.CenterX.Should().BeApproximately(120.0, 0.2);
        result.CenterY.Should().BeApproximately(90.0, 0.2);
        result.MajorAxis.Should().BeApproximately(100.0, 0.4);
        result.MinorAxis.Should().BeApproximately(60.0, 0.4);
        // True geometric distance from any interior point to the boundary cannot exceed min(a, b) = 30.
        result.AllResidualMax.Should().BeLessOrEqualTo(35.0);
    }
}
