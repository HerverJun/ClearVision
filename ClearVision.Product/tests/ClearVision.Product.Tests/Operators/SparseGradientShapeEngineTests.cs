using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class SparseGradientShapeEngineTests
{
    private readonly ShapeMatchingOperator _operator;

    public SparseGradientShapeEngineTests()
    {
        _operator = new ShapeMatchingOperator(Substitute.For<ILogger<ShapeMatchingOperator>>());
    }

    [Fact]
    public void ValidateParameters_WithSparseGradientModeAndValidRange_ShouldBeValid()
    {
        var op = new Operator("ShapeSparse", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", "SparseGradient", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("IgnorePolarity", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MaxModelPoints", 300, "int"));

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("InvalidMode", 260)]
    [InlineData("SparseGradient", 10)]
    [InlineData("SparseGradient", 5000)]
    public void ValidateParameters_WithInvalidSparseGradientSettings_ShouldFail(string matchMode, int maxModelPoints)
    {
        var op = new Operator("ShapeSparseInvalid", OperatorType.ShapeMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MatchMode", matchMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MaxModelPoints", maxModelPoints, "int"));

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void SparseEdgeModel_TransformTo_ShouldPreserveUnitGradientLengthAndRotation()
    {
        var model = new SparseEdgeModel(
            100,
            80,
            new[] { new SparseEdgePoint(10f, 0f, 1f, 0f) });

        var dst = new TransformedEdgePoint[1];
        model.TransformTo(90.0, 1.5, dst);

        // OpenCV 约定：+90° 为逆时针（图像 Y 向下，+X 旋转到 -Y）
        dst[0].OffsetX.Should().Be(0);
        dst[0].OffsetY.Should().Be(-15);
        dst[0].Ux.Should().BeApproximately(0f, 1e-4f);
        dst[0].Uy.Should().BeApproximately(-1f, 1e-4f);

        var (refDx, refDy) = SparseGradientShapeEngine.ComputeRotatedReferenceOffset(
            angleDeg: 90.0,
            scale: 1.5,
            templateWidth: 100,
            templateHeight: 80,
            originX: 60,
            originY: 40);

        refDx.Should().BeApproximately(0.0, 1e-6);
        refDy.Should().BeApproximately(-15.0, 1e-6);
    }

    [Fact]
    public void PyramidPipeline_BaselineRotatedScaledTarget_ShouldLocateAccurately()
    {
        var (tmpl, tw, th) = CreateSyntheticPartTemplate();
        var (scene, sw, sh) = CreateBaseScene(360, 280);
        const double gtCx = 225.0;
        const double gtCy = 155.0;
        const double gtAngle = 22.0;
        const double gtScale = 0.90;

        PlaceTransformedPart(scene, sw, sh, tmpl, tw, th, gtCx, gtCy, gtAngle, gtScale);

        var hit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -30.0, angleEnd: 30.0, angleStep: 1.0,
            scaleMin: 0.85, scaleMax: 1.15, scaleStep: 0.05,
            numLevels: 3, ignorePolarity: false);

        hit.Should().NotBeNull();
        hit!.Score.Should().BeGreaterThan(0.80);
        double.Hypot(hit.CenterX - gtCx, hit.CenterY - gtCy).Should().BeLessThan(1.5);
        Math.Abs(hit.Angle - gtAngle).Should().BeLessThan(1.5);
        Math.Abs(hit.Scale - gtScale).Should().BeLessThan(0.06);
    }

    [Fact]
    public void PyramidPipeline_WithSpecularOverexposureAndNonUniformLighting_ShouldStayLocked()
    {
        var (tmpl, tw, th) = CreateSyntheticPartTemplate();
        var (scene, sw, sh) = CreateBaseScene(360, 280);
        const double gtCx = 215.0;
        const double gtCy = 148.0;
        const double gtAngle = -18.0;
        const double gtScale = 1.10;

        PlaceTransformedPart(scene, sw, sh, tmpl, tw, th, gtCx, gtCy, gtAngle, gtScale);

        // 注入斜向非均匀照明 + 工件局部饱和过曝反光斑 + 背景强反光斑
        for (var y = 0; y < sh; y++)
        {
            for (var x = 0; x < sw; x++)
            {
                var illum = 0.55 + (0.70 * x / sw);
                var val = scene[(y * sw) + x] * illum;

                var gPart = Math.Exp(-(Math.Pow((x - 228.0) / 28.0, 2) + Math.Pow((y - 130.0) / 18.0, 2)));
                var gBg1 = Math.Exp(-(Math.Pow((x - 300.0) / 45.0, 2) + Math.Pow((y - 60.0) / 35.0, 2)));
                var gBg2 = Math.Exp(-(Math.Pow((x - 75.0) / 40.0, 2) + Math.Pow((y - 220.0) / 35.0, 2)));
                val += (180.0 * gPart) + (160.0 * gBg1) + (155.0 * gBg2);

                scene[(y * sw) + x] = (byte)Math.Clamp((int)Math.Round(val), 0, 255);
            }
        }

        var hit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -30.0, angleEnd: 30.0, angleStep: 1.0,
            scaleMin: 0.85, scaleMax: 1.15, scaleStep: 0.05,
            numLevels: 3, ignorePolarity: false);

        hit.Should().NotBeNull();
        hit!.Score.Should().BeGreaterThan(0.75);
        double.Hypot(hit.CenterX - gtCx, hit.CenterY - gtCy).Should().BeLessThan(2.0);
        Math.Abs(hit.Angle - gtAngle).Should().BeLessThan(2.0);
    }

    [Fact]
    public void PyramidPipeline_With25PercentOcclusionAndDistractor_ShouldLockTrueTargetNotDistractor()
    {
        var (tmpl, tw, th) = CreateSyntheticPartTemplate();
        var (scene, sw, sh) = CreateBaseScene(360, 280);
        const double gtCx = 230.0;
        const double gtCy = 155.0;
        const double gtAngle = 15.0;
        const double gtScale = 1.00;

        // 放置相似干扰件在左上角
        var (distractor, dw, dh) = CreateDistractorPart();
        PlaceTransformedPart(scene, sw, sh, distractor, dw, dh, 88.0, 80.0, -10.0, 1.0);

        // 放置真实目标并遮挡右侧约 25% 区域
        PlaceTransformedPart(scene, sw, sh, tmpl, tw, th, gtCx, gtCy, gtAngle, gtScale);
        FillRect(scene, sw, sh, 250, 110, 32, 90, 25);

        var hit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -30.0, angleEnd: 30.0, angleStep: 1.0,
            scaleMin: 0.90, scaleMax: 1.10, scaleStep: 0.05,
            numLevels: 3, ignorePolarity: false);

        hit.Should().NotBeNull();
        hit!.Score.Should().BeGreaterThan(0.60);
        double.Hypot(hit.CenterX - gtCx, hit.CenterY - gtCy).Should().BeLessThan(2.0);
        Math.Abs(hit.Angle - gtAngle).Should().BeLessThan(2.5);
    }

    [Fact]
    public void PyramidPipeline_WithInvertedPolarity_ShouldFailStrictAndMatchWhenIgnorePolarityEnabled()
    {
        var (tmpl, tw, th) = CreateSyntheticPartTemplate();
        var (scene, sw, sh) = CreateBaseScene(320, 240);
        const double gtCx = 175.0;
        const double gtCy = 125.0;
        const double gtAngle = 12.0;

        PlaceTransformedPart(scene, sw, sh, tmpl, tw, th, gtCx, gtCy, gtAngle, 1.0);

        // 全局明暗极性反转（黑底白件 -> 白底黑件）
        for (var i = 0; i < scene.Length; i++)
        {
            scene[i] = (byte)(255 - scene[i]);
        }

        var strictHit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -20.0, angleEnd: 20.0, angleStep: 2.0,
            scaleMin: 1.0, scaleMax: 1.0, scaleStep: 0.1,
            numLevels: 2, ignorePolarity: false, minScore: 0.55);

        var polarityFreeHit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -20.0, angleEnd: 20.0, angleStep: 2.0,
            scaleMin: 1.0, scaleMax: 1.0, scaleStep: 0.1,
            numLevels: 2, ignorePolarity: true, minScore: 0.55);

        strictHit.Should().BeNull();
        polarityFreeHit.Should().NotBeNull();
        polarityFreeHit!.Score.Should().BeGreaterThan(0.80);
        double.Hypot(polarityFreeHit.CenterX - gtCx, polarityFreeHit.CenterY - gtCy).Should().BeLessThan(1.5);
    }

    [Fact]
    public void DeduplicateCandidates_ShouldSuppressNearbyLowerScoreAndBeDeterministic()
    {
        var candidates = new List<SparseMatchCandidate>
        {
            new() { CenterX = 100.0, CenterY = 100.0, Angle = 10.0, Scale = 1.0, Score = 0.82 },
            new() { CenterX = 102.0, CenterY = 101.0, Angle = 11.0, Scale = 1.0, Score = 0.91 },
            new() { CenterX = 220.0, CenterY = 180.0, Angle = 10.0, Scale = 1.0, Score = 0.88 }
        };

        var result = SparseGradientShapeEngine.DeduplicateCandidates(candidates, minCenterDistance: 12.0, angleTolerance: 360.0, maxCandidates: 5);

        result.Should().HaveCount(2);
        result[0].Score.Should().Be(0.91);
        result[1].Score.Should().Be(0.88);
    }

    [Fact]
    public void DeduplicateCandidates_WithReducedScaleTargets_ShouldScaleSuppressionDistanceToCandidateSize()
    {
        // 100x100 模板基准抑制距 35px；当目标缩小至 0.2 (20x20) 且两目标相距 30px 时应同时保留，仅抑制 4px 重复峰
        var candidates = new List<SparseMatchCandidate>
        {
            new() { CenterX = 100.0, CenterY = 100.0, Angle = 0.0, Scale = 0.2, Score = 0.93 },
            new() { CenterX = 104.0, CenterY = 100.0, Angle = 0.0, Scale = 0.2, Score = 0.85 },
            new() { CenterX = 130.0, CenterY = 100.0, Angle = 0.0, Scale = 0.2, Score = 0.90 }
        };

        var result = SparseGradientShapeEngine.DeduplicateCandidates(
            candidates,
            minCenterDistance: 35.0,
            angleTolerance: 360.0,
            maxCandidates: 5,
            scaleDistanceByCandidate: true);

        result.Should().HaveCount(2);
        result[0].CenterX.Should().Be(100.0);
        result[1].CenterX.Should().Be(130.0);
    }


    [Fact]
    public void ExtractSparseModelFromGray_WithLowContrastTemplate_ShouldFallbackAndExtractFeatures()
    {
        // 仅 4 灰度级差的低对比度模板（模拟暗场弱信号）
        const int w = 48;
        const int h = 48;
        var data = new byte[w * h];
        Array.Fill(data, (byte)100);
        FillRect(data, w, h, 8, 8, 32, 32, 104);
        FillCircle(data, w, h, 24, 24, 8, 97);

        var model = SparseGradientShapeEngine.ExtractSparseModelFromGray(data, w, h, maxPoints: 120);

        model.Points.Length.Should().BeGreaterOrEqualTo(20);
    }

    [Fact]
    public void TrackFineLevel_WithSingleLevelScaleFactorOne_ShouldRefineSubpixelAndSubangle()
    {
        var (tmpl, tw, th) = CreateSyntheticPartTemplate();
        var (scene, sw, sh) = CreateBaseScene(240, 200);
        const double gtCx = 124.3;
        const double gtCy = 102.4;
        const double gtAngle = 11.4;
        PlaceTransformedPart(scene, sw, sh, tmpl, tw, th, gtCx, gtCy, gtAngle, 1.0);

        var field = SparseGradientShapeEngine.BuildUnitGradientFieldFromGray(scene, sw, sh);
        var model = SparseGradientShapeEngine.ExtractSparseModelFromGray(tmpl, tw, th, maxPoints: 220);

        // 模拟 NumLevels == 1 顶层粗峰（有 1px / 0.4° 误差）
        var coarse = new List<SparseMatchCandidate>
        {
            new() { CenterX = 123.0, CenterY = 103.0, Angle = 11.0, Scale = 1.0, Score = 0.70 }
        };

        var refined = SparseGradientShapeEngine.TrackFineLevel(
            field,
            model,
            coarse,
            angleStart: -20.0,
            angleEnd: 20.0,
            angleStep: 1.0,
            scaleMin: 1.0,
            scaleMax: 1.0,
            scaleStep: 0.1,
            searchRadius: 2,
            isFinalLevel: true,
            ignorePolarity: false,
            maxOutputCandidates: 3,
            dedupCenterDistance: 12.0,
            centerScaleFactor: 1.0);

        refined.Should().ContainSingle();
        refined[0].Score.Should().BeGreaterThan(0.85);
        double.Hypot(refined[0].CenterX - gtCx, refined[0].CenterY - gtCy).Should().BeLessThan(0.8);
        Math.Abs(refined[0].Angle - gtAngle).Should().BeLessThan(0.8);
    }

    [Fact]
    public void FitParabolicPeakOffset_ShouldRejectNonConcaveValleyAndFitConcavePeak()
    {
        SparseGradientShapeEngine.FitParabolicPeakOffset(0.92, 0.90, 0.91).Should().Be(0.0);
        SparseGradientShapeEngine.FitParabolicPeakOffset(0.80, 0.80, 0.80).Should().Be(0.0);
        SparseGradientShapeEngine.FitParabolicPeakOffset(0.80, 0.90, 0.80).Should().BeApproximately(0.0, 1e-9);
        SparseGradientShapeEngine.FitParabolicPeakOffset(0.80, 0.90, 0.85).Should().BeApproximately(1.0 / 6.0, 1e-9);
    }

    [Fact]
    public void BuildLocalRange_WhenClippedByBounds_ShouldAlwaysPreserveCandidatePose()
    {
        var scales = SparseGradientShapeEngine.BuildLocalRange(
            center: 1.0,
            halfSpan: 0.3,
            minBound: 0.8,
            maxBound: 1.2,
            step: 0.3);

        scales.Should().Contain(1.0);
        scales.Should().BeInAscendingOrder();
    }

    [Fact]
    public void PyramidPipeline_WithLocalPolarityInversion_ShouldFailStrictAndMatchWhenIgnorePolarityEnabled()
    {
        const int tw = 64;
        const int th = 64;
        var tmpl = new byte[tw * th];
        Array.Fill(tmpl, (byte)30);
        FillRect(tmpl, tw, th, 10, 12, 18, 40, 220);
        FillCircle(tmpl, tw, th, 19, 26, 5, 30);
        FillRect(tmpl, tw, th, 36, 12, 18, 40, 220);
        FillRect(tmpl, tw, th, 42, 22, 6, 18, 30);

        const int sw = 240;
        const int sh = 240;
        var scene = new byte[sw * sh];
        FillRect(scene, sw, sh, 0, 0, 120, sh, 30);
        FillRect(scene, sw, sh, 120, 0, 120, sh, 220);

        // 左半保持原极性、右半反相，制造严格 50/50 局部极性反转
        for (var ty = 0; ty < th; ty++)
        {
            for (var tx = 0; tx < tw; tx++)
            {
                var v = tmpl[(ty * tw) + tx];
                scene[((88 + ty) * sw) + (88 + tx)] = tx < (tw / 2) ? v : (byte)(250 - v);
            }
        }

        var strictHit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -15.0, angleEnd: 15.0, angleStep: 2.0,
            scaleMin: 1.0, scaleMax: 1.0, scaleStep: 0.1,
            numLevels: 2, ignorePolarity: false, minScore: 0.60);

        var localPolarityHit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -15.0, angleEnd: 15.0, angleStep: 2.0,
            scaleMin: 1.0, scaleMax: 1.0, scaleStep: 0.1,
            numLevels: 2, ignorePolarity: true, minScore: 0.60);

        strictHit.Should().BeNull();
        localPolarityHit.Should().NotBeNull();
        localPolarityHit!.Score.Should().BeGreaterThan(0.75);
        double.Hypot(localPolarityHit.CenterX - 120.0, localPolarityHit.CenterY - 120.0).Should().BeLessThan(1.5);
    }

    [Fact]
    public void ExtractAndTransform_WithOddSizedTemplateAtZeroAngle_ShouldPreservePixelSpacingAndMatchExactPlacement()
    {
        const int tw = 49;
        const int th = 47;
        var tmpl = new byte[tw * th];
        Array.Fill(tmpl, (byte)35);
        FillRect(tmpl, tw, th, 7, 7, 35, 33, 215);
        FillCircle(tmpl, tw, th, 19, 23, 6, 40);
        FillRect(tmpl, tw, th, 29, 14, 8, 18, 45);

        var model = SparseGradientShapeEngine.ExtractSparseModelFromGray(tmpl, tw, th, maxPoints: 220);
        model.Points.Length.Should().BeGreaterOrEqualTo(40);

        var transformed = new TransformedEdgePoint[model.Points.Length];
        model.TransformTo(0.0, 1.0, transformed);
        var distinctOffsets = transformed.Select(p => (p.OffsetX, p.OffsetY)).Distinct().Count();
        distinctOffsets.Should().Be(model.Points.Length);

        const int sw = 200;
        const int sh = 200;
        var scene = new byte[sw * sh];
        Array.Fill(scene, (byte)35);
        for (var ty = 0; ty < th; ty++)
        {
            for (var tx = 0; tx < tw; tx++)
            {
                scene[((60 + ty) * sw) + (70 + tx)] = tmpl[(ty * tw) + tx];
            }
        }

        var hit = RunManagedPyramidSearch(
            scene, sw, sh, tmpl, tw, th,
            angleStart: -10.0, angleEnd: 10.0, angleStep: 1.0,
            scaleMin: 1.0, scaleMax: 1.0, scaleStep: 0.1,
            numLevels: 2, ignorePolarity: false, minScore: 0.85);

        hit.Should().NotBeNull();
        hit!.Score.Should().BeGreaterThan(0.95);
        hit.CenterX.Should().BeApproximately(70.0 + (tw * 0.5), 0.5);
        hit.CenterY.Should().BeApproximately(60.0 + (th * 0.5), 0.5);
        Math.Abs(hit.Angle).Should().BeLessThan(0.5);
    }

    private static SparseMatchCandidate? RunManagedPyramidSearch(
        byte[] src, int sw, int sh,
        byte[] tmpl, int tw, int th,
        double angleStart, double angleEnd, double angleStep,
        double scaleMin, double scaleMax, double scaleStep,
        int numLevels, bool ignorePolarity, double minScore = 0.50)
    {
        var srcPyr = new List<(byte[] Data, int W, int H)> { (src, sw, sh) };
        var tmplPyr = new List<(byte[] Data, int W, int H)> { (tmpl, tw, th) };

        for (var i = 1; i < numLevels; i++)
        {
            var prevS = srcPyr[i - 1];
            var prevT = tmplPyr[i - 1];
            if (prevS.W < 32 || prevS.H < 32 || prevT.W < 16 || prevT.H < 16)
            {
                break;
            }

            srcPyr.Add(SparseGradientShapeEngine.PyrDownGray(prevS.Data, prevS.W, prevS.H));
            tmplPyr.Add(SparseGradientShapeEngine.PyrDownGray(prevT.Data, prevT.W, prevT.H));
        }

        var levels = srcPyr.Count;
        var fields = new UnitGradientField[levels];
        var models = new SparseEdgeModel[levels];
        for (var lv = 0; lv < levels; lv++)
        {
            fields[lv] = SparseGradientShapeEngine.BuildUnitGradientFieldFromGray(srcPyr[lv].Data, srcPyr[lv].W, srcPyr[lv].H);
            models[lv] = SparseGradientShapeEngine.ExtractSparseModelFromGray(tmplPyr[lv].Data, tmplPyr[lv].W, tmplPyr[lv].H, maxPoints: Math.Max(60, 240 / (1 << lv)));
        }

        var topLv = levels - 1;
        var coarseAngles = BuildRange(angleStart, angleEnd, angleStep * (1 << topLv));
        var coarseScales = BuildRange(scaleMin, scaleMax, scaleStep * (1 << topLv));

        var active = SparseGradientShapeEngine.SearchCoarseLevel(
            fields[topLv],
            models[topLv],
            coarseAngles,
            coarseScales,
            coarseMinScore: Math.Max(0.30, minScore * 0.65),
            ignorePolarity: ignorePolarity,
            maxCandidates: 10,
            spatialStride: 1);

        for (var lv = topLv - 1; lv >= 0; lv--)
        {
            var isFinal = lv == 0;
            active = SparseGradientShapeEngine.TrackFineLevel(
                fields[lv],
                models[lv],
                active,
                angleStart,
                angleEnd,
                angleStep * (1 << lv),
                scaleMin,
                scaleMax,
                scaleStep * (1 << lv),
                searchRadius: isFinal ? 3 : 4,
                isFinalLevel: isFinal,
                ignorePolarity: ignorePolarity,
                maxOutputCandidates: isFinal ? 3 : 6,
                dedupCenterDistance: isFinal ? 12.0 : 8.0);
        }

        return active.FirstOrDefault(c => c.Score >= minScore);
    }

    private static List<double> BuildRange(double start, double end, double step)
    {
        var safe = Math.Max(0.01, step);
        var list = new List<double>();
        for (var v = start; v <= end + 1e-9; v += safe)
        {
            list.Add(Math.Round(v, 4));
        }

        return list.Count > 0 ? list : new List<double> { Math.Round(start, 4) };
    }

    private static (byte[] Data, int W, int H) CreateBaseScene(int w, int h)
    {
        var data = new byte[w * h];
        Array.Fill(data, (byte)82);
        for (var y = 0; y < h; y++)
        {
            var stripe = (y % 4) - 2;
            for (var x = 0; x < w; x++)
            {
                data[(y * w) + x] = (byte)Math.Clamp(82 + stripe, 0, 255);
            }
        }

        return (data, w, h);
    }

    private static (byte[] Data, int W, int H) CreateSyntheticPartTemplate(int w = 84, int h = 72)
    {
        var data = new byte[w * h];
        Array.Fill(data, (byte)82);
        // 主体块（带斜倒角，打破对称性）
        for (var y = 10; y < h - 10; y++)
        {
            for (var x = 10; x < w - 10; x++)
            {
                if ((x - (w - 24)) + (10 - y) > 0)
                {
                    continue; // 右上斜倒角
                }

                data[(y * w) + x] = 185;
            }
        }

        // 左侧定位圆孔
        FillCircle(data, w, h, 30, 36, 11, 50);
        // 右侧矩形长槽
        FillRect(data, w, h, 49, 22, 16, 28, 55);
        // 左上定位小孔与底部刻槽
        FillCircle(data, w, h, 20, 20, 4, 42);
        FillRect(data, w, h, 20, 52, 42, 4, 40);
        return (data, w, h);
    }

    private static (byte[] Data, int W, int H) CreateDistractorPart(int w = 84, int h = 72)
    {
        var data = new byte[w * h];
        Array.Fill(data, (byte)82);
        FillRect(data, w, h, 10, 10, w - 20, h - 20, 178);
        // 圆孔与槽位左右互换
        FillCircle(data, w, h, 54, 36, 11, 50);
        FillRect(data, w, h, 19, 22, 16, 28, 55);
        return (data, w, h);
    }

    private static void PlaceTransformedPart(
        byte[] scene, int sw, int sh,
        byte[] tmpl, int tw, int th,
        double cx, double cy, double angleDeg, double scale)
    {
        var rad = angleDeg * (Math.PI / 180.0);
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var invS = 1.0 / scale;
        var halfW = tw * 0.5;
        var halfH = th * 0.5;
        var boundR = (int)Math.Ceiling(double.Hypot(halfW, halfH) * scale) + 2;

        var y0 = Math.Max(0, (int)Math.Floor(cy - boundR));
        var y1 = Math.Min(sh - 1, (int)Math.Ceiling(cy + boundR));
        var x0 = Math.Max(0, (int)Math.Floor(cx - boundR));
        var x1 = Math.Min(sw - 1, (int)Math.Ceiling(cx + boundR));

        for (var y = y0; y <= y1; y++)
        {
            var dy = y - cy;
            for (var x = x0; x <= x1; x++)
            {
                var dx = x - cx;
                // 逆映射回模板坐标（与 OpenCV 正角逆时针对应）
                var sx = (invS * ((dx * cos) - (dy * sin))) + halfW;
                var sy = (invS * ((dx * sin) + (dy * cos))) + halfH;
                var ix = (int)Math.Floor(sx);
                var iy = (int)Math.Floor(sy);
                if (ix < 0 || ix >= tw - 1 || iy < 0 || iy >= th - 1)
                {
                    continue;
                }

                var fx = sx - ix;
                var fy = sy - iy;
                var v00 = tmpl[(iy * tw) + ix];
                var v10 = tmpl[(iy * tw) + ix + 1];
                var v01 = tmpl[((iy + 1) * tw) + ix];
                var v11 = tmpl[((iy + 1) * tw) + ix + 1];
                var interp =
                    (v00 * (1 - fx) * (1 - fy)) +
                    (v10 * fx * (1 - fy)) +
                    (v01 * (1 - fx) * fy) +
                    (v11 * fx * fy);
                scene[(y * sw) + x] = (byte)Math.Clamp((int)Math.Round(interp), 0, 255);
            }
        }
    }

    private static void FillRect(byte[] buf, int w, int h, int rx, int ry, int rw, int rh, byte val)
    {
        var y0 = Math.Max(0, ry);
        var y1 = Math.Min(h, ry + rh);
        var x0 = Math.Max(0, rx);
        var x1 = Math.Min(w, rx + rw);
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                buf[(y * w) + x] = val;
            }
        }
    }

    private static void FillCircle(byte[] buf, int w, int h, int cx, int cy, int r, byte val)
    {
        var r2 = r * r;
        for (var y = Math.Max(0, cy - r); y <= Math.Min(h - 1, cy + r); y++)
        {
            for (var x = Math.Max(0, cx - r); x <= Math.Min(w - 1, cx + r); x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                if ((dx * dx) + (dy * dy) <= r2)
                {
                    buf[(y * w) + x] = val;
                }
            }
        }
    }
}
