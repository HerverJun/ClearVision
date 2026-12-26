using System.Collections;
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
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class LineLineDistanceCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_GenerationDependencies_AndActiveSingleParameterCnfRules()
    {
        var operatorType = typeof(LineLineDistanceOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(LineLineDistanceCore));

        var ruleAttributes = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttributes.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(group => group.Count() == 1, "each parameter must have at most one CNF rule");

        var rulesByParam = ruleAttributes.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["ParallelThreshold"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);
        rulesByParam["DistanceModel"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);
        rulesByParam["Unit"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);

        // ParallelThreshold 同时控制公开输出端口 IsParallel，因此在 Segment 与 InfiniteLine 模式下均须保持活跃
        var metadata = new OperatorFactory().GetMetadata(OperatorType.LineLineDistance)!;
        foreach (var model in new[] { "Segment", "InfiniteLine" })
        {
            var states = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["DistanceModel"] = model })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

            states["ParallelThreshold"].EffectiveDisabled.Should().BeFalse();
            states["ParallelThreshold"].EffectiveIgnored.Should().BeFalse();
            states["DistanceModel"].EffectiveDisabled.Should().BeFalse();
            states["Unit"].EffectiveDisabled.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void ParameterAndLineParsing_UnderCommaAndTurkishCultures_ShouldEnforceInvariantCulture(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            var validOp = CreateOperator(new Dictionary<string, object>
            {
                ["ParallelThreshold"] = "2.5",
                ["DistanceModel"] = "INFINITELINE",
                ["Unit"] = "PIXEL"
            });

            LineLineDistanceCore.ValidateParameters(validOp).IsValid.Should().BeTrue();
            LineLineDistanceCore.TryResolveParameters(validOp, out var resolved, out var err).Should().BeTrue(err);
            resolved.ParallelThresholdDeg.Should().BeApproximately(2.5, 1e-12);
            resolved.DistanceModel.Should().Be(LineLineDistanceModelKind.InfiniteLine);
            resolved.CanonicalDistanceModel.Should().Be("InfiniteLine");
            resolved.CanonicalUnit.Should().Be("Pixel");

            var commaThresholdOp = CreateOperator(new Dictionary<string, object>
            {
                ["ParallelThreshold"] = "2,5"
            });
            LineLineDistanceCore.ValidateParameters(commaThresholdOp).IsValid.Should().BeFalse();

            var inputs = new Dictionary<string, object>
            {
                ["Line1"] = new Dictionary<string, object>
                {
                    ["StartX"] = "0.5",
                    ["StartY"] = "1.25",
                    ["EndX"] = "20.5",
                    ["EndY"] = "1.25"
                },
                ["Line2"] = new Dictionary<string, object>
                {
                    ["x1"] = "0.5",
                    ["y1"] = "11.25",
                    ["x2"] = "20.5",
                    ["y2"] = "11.25"
                }
            };

            LineLineDistanceCore.TryMeasure(validOp, inputs, out var measurement, out var measureErr)
                .Should().BeTrue(measureErr);
            measurement.Distance.Should().BeApproximately(10.0, 1e-12);

            var commaCoordInputs = new Dictionary<string, object>
            {
                ["Line1"] = new Dictionary<string, object>
                {
                    ["StartX"] = "0,5",
                    ["StartY"] = "1.25",
                    ["EndX"] = "20.5",
                    ["EndY"] = "1.25"
                },
                ["Line2"] = new LineData(0, 10, 20, 10)
            };
            LineLineDistanceCore.TryMeasure(validOp, commaCoordInputs, out _, out _).Should().BeFalse();
        });
    }

    [Fact]
    public void ValidateParameters_AndTryMeasure_ShouldRejectNonFiniteOutOfRangeAndInvalidEnumsWithoutClamping()
    {
        // 直接核验原始非有限浮点数在 TryParseStrictDouble 中的严格拦截
        foreach (var rawNonFinite in new object[]
                 {
                     double.NaN,
                     double.PositiveInfinity,
                     double.NegativeInfinity,
                     float.NaN,
                     float.PositiveInfinity,
                     float.NegativeInfinity
                 })
        {
            LineLineDistanceCore.TryParseStrictDouble(rawNonFinite, out _, out var isNonFinite).Should().BeFalse();
            isNonFinite.Should().BeTrue();
        }

        // 通过 Parameter JSON 存储可承载的所有越界、非有限字面量与非法类型检验静态+运行期双重拒绝
        object[] badThresholds =
        [
            -0.001,
            45.001,
            100.0,
            "NaN",
            "Infinity",
            "-Infinity",
            "∞",
            "abc",
            "",
            true
        ];

        var validInputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineData(0, 0, 10, 0),
            ["Line2"] = new LineData(0, 5, 10, 5)
        };

        foreach (var bad in badThresholds)
        {
            var op = CreateOperator(new Dictionary<string, object> { ["ParallelThreshold"] = bad });
            LineLineDistanceCore.ValidateParameters(op).IsValid.Should().BeFalse($"threshold '{bad}' must be rejected");
            LineLineDistanceCore.TryMeasure(op, validInputs, out _, out _).Should().BeFalse($"threshold '{bad}' must not be clamped at runtime");
        }

        foreach (var badModel in new object[] { "Ray", "", 123, true })
        {
            var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = badModel });
            LineLineDistanceCore.ValidateParameters(op).IsValid.Should().BeFalse();
        }

        foreach (var badUnit in new object[] { "Millimeter", "mm", "", 0 })
        {
            var op = CreateOperator(new Dictionary<string, object> { ["Unit"] = badUnit });
            LineLineDistanceCore.ValidateParameters(op).IsValid.Should().BeFalse();
        }
    }

    [Fact]
    public void TryParseLineStrict_AndTryMeasure_ShouldSupportMultiFormats_AndFailClosedOnNullNonFiniteOrDegenerateLines()
    {
        var op = CreateOperator();

        using var jsonDoc1 = JsonDocument.Parse("""{"startX": 1.5, "startY": 2.0, "endX": 21.5, "endY": 2.0}""");
        using var jsonDoc2 = JsonDocument.Parse("""{"X1": 1.5, "Y1": 14.5, "X2": 21.5, "Y2": 14.5}""");

        var jsonInputs = new Dictionary<string, object>
        {
            ["line1"] = jsonDoc1.RootElement,
            ["LINE2"] = jsonDoc2.RootElement
        };
        LineLineDistanceCore.TryMeasure(op, jsonInputs, out var jsonResult, out var jsonErr).Should().BeTrue(jsonErr);
        jsonResult.Distance.Should().BeApproximately(12.5, 1e-12);

        // OpenCvSharp 纯值类型结构体 LineSegmentPoint
        var segPtInputs = new Dictionary<string, object>
        {
            ["Line1"] = new LineSegmentPoint(new Point(0, 0), new Point(10, 0)),
            ["Line2"] = new LineSegmentPoint(new Point(0, 6), new Point(10, 6))
        };
        LineLineDistanceCore.TryMeasure(op, segPtInputs, out var segPtResult, out var segPtErr).Should().BeTrue(segPtErr);
        segPtResult.Distance.Should().BeApproximately(6.0, 1e-12);
        segPtResult.Line1SigmaPx.Should().Be(0.5);

        // 遗留 Hashtable 含 null 字段时必须失败关闭，禁止静默替换为 0.0
        var hashtableWithNull = new Hashtable
        {
            ["StartX"] = 0.0,
            ["StartY"] = 0.0,
            ["EndX"] = null,
            ["EndY"] = 10.0
        };
        LineLineDistanceCore.TryParseLineStrict(hashtableWithNull, "Line1", out _, out _, out var nullFieldErr)
            .Should().BeFalse();
        nullFieldErr.Should().Contain("Line1");

        // 混合且冲突的 StartX..EndY 与 X1..Y2 字段必须失败关闭
        var conflictingDict = new Dictionary<string, object>
        {
            ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 10.0, ["EndY"] = 0.0,
            ["X1"] = 0.0, ["Y1"] = 5.0, ["X2"] = 10.0, ["Y2"] = 5.0
        };
        LineLineDistanceCore.TryParseLineStrict(conflictingDict, "Line1", out _, out _, out var conflictErr)
            .Should().BeFalse();
        conflictErr.Should().Contain("conflicting");

        // 非有限坐标与零长/极短退化线段（<= 1e-6 px）必须以 [DegenerateGeometry] 失败关闭
        var degenerateCandidates = new object[]
        {
            new LineData(float.NaN, 0, 10, 0),
            new LineData(0, float.PositiveInfinity, 10, 0),
            new Dictionary<string, object> { ["X1"] = double.NaN, ["Y1"] = 0.0, ["X2"] = 10.0, ["Y2"] = 0.0 },
            new LineData(5, 5, 5, 5),
            new Dictionary<string, object> { ["X1"] = 10.0, ["Y1"] = 20.0, ["X2"] = 10.0 + 1e-7, ["Y2"] = 20.0 },
            new Dictionary<string, object> { ["X1"] = 10.0, ["Y1"] = 20.0, ["X2"] = 10.0 + 1e-6, ["Y2"] = 20.0 }
        };

        foreach (var badLine in degenerateCandidates)
        {
            var inputs = new Dictionary<string, object>
            {
                ["Line1"] = badLine,
                ["Line2"] = new LineData(0, 10, 20, 10)
            };
            LineLineDistanceCore.TryMeasure(op, inputs, out _, out var degErr).Should().BeFalse();
            degErr.Should().Contain("[DegenerateGeometry]");
        }
    }

    [Fact]
    public void SegmentModel_Intersections_ShouldCoverCrossing_TJunction_EndpointTouch_AndCollinearOverlap()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });

        // 1. 十字横截相交
        MeasureSegment(op, new ExactLine2D(0, 0, 10, 10), new ExactLine2D(0, 10, 10, 0), out var cross);
        cross.Distance.Should().Be(0.0);
        cross.HasIntersection.Should().BeTrue();
        cross.Intersection.X.Should().BeApproximately(5.0, 1e-12);
        cross.Intersection.Y.Should().BeApproximately(5.0, 1e-12);
        cross.ClosestPoint1.Should().Be(cross.Intersection);
        cross.ClosestPoint2.Should().Be(cross.Intersection);

        // 2. 旋转斜角下的 T 型接触（37° 旋转防止轴对齐巧合）
        var theta = 37.0 * Math.PI / 180.0;
        double cos = Math.Cos(theta), sin = Math.Sin(theta);
        (double X, double Y) Rot(double x, double y) => ((x * cos) - (y * sin) + 12.3, (x * sin) + (y * cos) - 7.7);
        var a1 = Rot(0, 0);
        var a2 = Rot(20, 0);
        var tTouch = Rot(8, 0);
        var b2 = Rot(8, 15);
        MeasureSegment(op, new ExactLine2D(a1.X, a1.Y, a2.X, a2.Y), new ExactLine2D(tTouch.X, tTouch.Y, b2.X, b2.Y), out var tJoint);
        tJoint.Distance.Should().Be(0.0);
        tJoint.HasIntersection.Should().BeTrue();
        tJoint.Intersection.X.Should().BeApproximately(tTouch.X, 1e-9);
        tJoint.Intersection.Y.Should().BeApproximately(tTouch.Y, 1e-9);

        // 3. 端点对端点 L 型接触
        MeasureSegment(op, new ExactLine2D(0, 0, 10, 0), new ExactLine2D(10, 0, 10, 12), out var lTouch);
        lTouch.Distance.Should().Be(0.0);
        lTouch.HasIntersection.Should().BeTrue();
        lTouch.Intersection.X.Should().BeApproximately(10.0, 1e-12);
        lTouch.Intersection.Y.Should().BeApproximately(0.0, 1e-12);

        // 4. 共线端点单点相接
        MeasureSegment(op, new ExactLine2D(0, 3, 10, 3), new ExactLine2D(10, 3, 25, 3), out var collinearTouch);
        collinearTouch.Distance.Should().Be(0.0);
        collinearTouch.HasIntersection.Should().BeTrue();
        collinearTouch.Intersection.X.Should().BeApproximately(10.0, 1e-12);
        collinearTouch.Intersection.Y.Should().BeApproximately(3.0, 1e-12);

        // 5. 共线区间部分重叠（原代码曾漏判 HasIntersection = false）
        var overlapA = new ExactLine2D(0, 4, 12, 4);
        var overlapB = new ExactLine2D(6, 4, 20, 4);
        MeasureSegment(op, overlapA, overlapB, out var overlap12);
        MeasureSegment(op, overlapB, overlapA, out var overlap21);
        overlap12.Distance.Should().Be(0.0);
        overlap12.HasIntersection.Should().BeTrue();
        overlap12.Intersection.X.Should().BeApproximately(9.0, 1e-12);
        overlap12.Intersection.Y.Should().BeApproximately(4.0, 1e-12);
        overlap21.Intersection.X.Should().BeApproximately(overlap12.Intersection.X, 1e-12);
        overlap21.Intersection.Y.Should().BeApproximately(overlap12.Intersection.Y, 1e-12);
    }

    [Fact]
    public void SegmentModel_NonIntersecting_ShouldEvaluateAllFourEndpointsCompleteness_AndNearMissGap()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });

        // Case 1: 唯一最短距离由 Line1.Start 投影到 Line2 内部取得
        MeasureSegment(op, new ExactLine2D(5, 3, 20, 20), new ExactLine2D(0, 0, 10, 0), out var c1);
        c1.HasIntersection.Should().BeFalse();
        double.IsNaN(c1.Intersection.X).Should().BeTrue();
        c1.Distance.Should().BeApproximately(3.0, 1e-12);
        c1.ClosestPoint1.X.Should().BeApproximately(5.0, 1e-12);
        c1.ClosestPoint1.Y.Should().BeApproximately(3.0, 1e-12);
        c1.ClosestPoint2.X.Should().BeApproximately(5.0, 1e-12);
        c1.ClosestPoint2.Y.Should().BeApproximately(0.0, 1e-12);

        // Case 2: 唯一最短距离由 Line1.End 投影到 Line2 内部取得
        MeasureSegment(op, new ExactLine2D(20, 20, 6, 4), new ExactLine2D(0, 0, 10, 0), out var c2);
        c2.HasIntersection.Should().BeFalse();
        c2.Distance.Should().BeApproximately(4.0, 1e-12);
        c2.ClosestPoint1.X.Should().BeApproximately(6.0, 1e-12);
        c2.ClosestPoint1.Y.Should().BeApproximately(4.0, 1e-12);
        c2.ClosestPoint2.X.Should().BeApproximately(6.0, 1e-12);
        c2.ClosestPoint2.Y.Should().BeApproximately(0.0, 1e-12);

        // Case 3: 唯一最短距离由 Line2.Start 投影到 Line1 内部取得（仅投射 Line1 端点或中点的实现会漏算！）
        MeasureSegment(op, new ExactLine2D(0, 0, 100, 0), new ExactLine2D(30, 2.5, 30, 25), out var c3);
        c3.HasIntersection.Should().BeFalse();
        c3.Distance.Should().BeApproximately(2.5, 1e-12);
        c3.ClosestPoint1.X.Should().BeApproximately(30.0, 1e-12);
        c3.ClosestPoint1.Y.Should().BeApproximately(0.0, 1e-12);
        c3.ClosestPoint2.X.Should().BeApproximately(30.0, 1e-12);
        c3.ClosestPoint2.Y.Should().BeApproximately(2.5, 1e-12);

        // Case 4: 唯一最短距离由 Line2.End 投影到 Line1 内部取得
        MeasureSegment(op, new ExactLine2D(0, 0, 100, 0), new ExactLine2D(70, 25, 70, 1.75), out var c4);
        c4.HasIntersection.Should().BeFalse();
        c4.Distance.Should().BeApproximately(1.75, 1e-12);
        c4.ClosestPoint1.X.Should().BeApproximately(70.0, 1e-12);
        c4.ClosestPoint1.Y.Should().BeApproximately(0.0, 1e-12);
        c4.ClosestPoint2.X.Should().BeApproximately(70.0, 1e-12);
        c4.ClosestPoint2.Y.Should().BeApproximately(1.75, 1e-12);

        // Case 5: 共线分离
        MeasureSegment(op, new ExactLine2D(0, 2, 10, 2), new ExactLine2D(16.5, 2, 30, 2), out var collinearGap);
        collinearGap.HasIntersection.Should().BeFalse();
        collinearGap.Distance.Should().BeApproximately(6.5, 1e-12);
        collinearGap.ClosestPoint1.X.Should().BeApproximately(10.0, 1e-12);
        collinearGap.ClosestPoint2.X.Should().BeApproximately(16.5, 1e-12);

        // Case 6: T 型微间隙（1e-4 px）不得被假相交误归零
        MeasureSegment(op, new ExactLine2D(0, 0, 10, 0), new ExactLine2D(5, 1e-4, 5, 10), out var nearMiss);
        nearMiss.HasIntersection.Should().BeFalse();
        nearMiss.Distance.Should().BeApproximately(1e-4, 1e-12);

        // Case 7 (Codex #4957599342 regression): 1e8 超长平行线段间的真实法向微间距（0.05 px）及共线纵向微间距（0.05 px）不得被长度缩放容差吞没为重叠相交
        MeasureSegment(op, new ExactLine2D(0, 0, 100_000_000, 0), new ExactLine2D(0, 0.05, 100_000_000, 0.05), out var longParallelGap);
        longParallelGap.HasIntersection.Should().BeFalse();
        double.IsNaN(longParallelGap.Intersection.X).Should().BeTrue();
        longParallelGap.Distance.Should().BeApproximately(0.05, 1e-9);

        MeasureSegment(op, new ExactLine2D(0, 0, 100_000_000, 0), new ExactLine2D(100_000_000.05, 0, 200_000_000.05, 0), out var longCollinearGap);
        longCollinearGap.HasIntersection.Should().BeFalse();
        double.IsNaN(longCollinearGap.Intersection.X).Should().BeTrue();
        longCollinearGap.Distance.Should().BeApproximately(0.05, 1e-7);

        MeasureSegment(op, new ExactLine2D(0, 0, 100_000_000, 0), new ExactLine2D(50_000_000, 0.05, 50_000_000, 100_000_000), out var longTJointGap);
        longTJointGap.HasIntersection.Should().BeFalse();
        longTJointGap.Distance.Should().BeApproximately(0.05, 1e-9);
    }

    [Fact]
    public void InfiniteLineModel_NearParallelLines_ShouldSatisfyExactPortSwapAndEndpointReversalSymmetry()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "InfiniteLine",
            ["ParallelThreshold"] = 2.0
        });

        // 夹角 0.8° <= ParallelThreshold 2.0°，且两线段存在纵向错位
        var tiltRad = 0.8 * Math.PI / 180.0;
        var line1 = new ExactLine2D(10.0, 25.0, 110.0, 25.0);
        var line2 = new ExactLine2D(60.0, 5.0, 60.0 + (80.0 * Math.Cos(tiltRad)), 5.0 + (80.0 * Math.Sin(tiltRad)));
        var line1Reversed = new ExactLine2D(line1.EndX, line1.EndY, line1.StartX, line1.StartY);
        var line2Reversed = new ExactLine2D(line2.EndX, line2.EndY, line2.StartX, line2.StartY);

        MeasureExact(op, line1, line2, out var r12);
        MeasureExact(op, line2, line1, out var r21);
        MeasureExact(op, line1Reversed, line2Reversed, out var rRev);

        r12.IsParallel.Should().BeTrue();
        r12.HasIntersection.Should().BeFalse();
        double.IsNaN(r12.Intersection.X).Should().BeTrue();

        // 交换 Line1 与 Line2：Distance、Angle、UncertaintyPx、Confidence 严格一致，最近点对严格对调
        r12.Distance.Should().BeApproximately(r21.Distance, 1e-13);
        r12.AngleDegrees.Should().BeApproximately(0.8, 1e-12);
        r12.AngleDegrees.Should().BeApproximately(r21.AngleDegrees, 1e-13);
        r12.UncertaintyPx.Should().BeApproximately(r21.UncertaintyPx, 1e-12);
        r12.Confidence.Should().BeApproximately(r21.Confidence, 1e-12);
        r12.ClosestPoint1.X.Should().BeApproximately(r21.ClosestPoint2.X, 1e-12);
        r12.ClosestPoint1.Y.Should().BeApproximately(r21.ClosestPoint2.Y, 1e-12);
        r12.ClosestPoint2.X.Should().BeApproximately(r21.ClosestPoint1.X, 1e-12);
        r12.ClosestPoint2.Y.Should().BeApproximately(r21.ClosestPoint1.Y, 1e-12);

        // 反转线段起止端点：输出完全不变
        r12.Distance.Should().BeApproximately(rRev.Distance, 1e-13);
        r12.UncertaintyPx.Should().BeApproximately(rRev.UncertaintyPx, 1e-12);

        // 阈值边界附近（Angle = 1.99999° <= ParallelThreshold = 2.0°）不得发生跨分支阶跃导数爆炸
        var boundaryRad = 1.99999 * Math.PI / 180.0;
        var nearBoundaryLine2 = new ExactLine2D(10.0, 5.0, 10.0 + (100.0 * Math.Cos(boundaryRad)), 5.0 + (100.0 * Math.Sin(boundaryRad)));
        MeasureExact(op, line1, nearBoundaryLine2, out var boundaryRes);
        boundaryRes.IsParallel.Should().BeTrue();
        boundaryRes.UncertaintyPx.Should().BeGreaterThan(0.01);
        boundaryRes.UncertaintyPx.Should().BeLessThan(1.0, "uncertainty must differentiate smooth parallel functional without step-jump blowup");
    }

    [Fact]
    public void LargeCoordinateOffset_ShouldAvoidCatastrophicCancellationAndFloatCollapse()
    {
        const double offsetX = 1.0e8;
        const double offsetY = -1.0e8;

        var segOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        var infOp = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "InfiniteLine",
            ["ParallelThreshold"] = 1.0
        });

        // 1. 大坐标偏移下的正交相交（Cramer 全局行列式 x1*y2 - y1*x2 在 1e16 量级会严重失真）
        MeasureSegment(
            segOp,
            new ExactLine2D(offsetX + 0.25, offsetY + 5.5, offsetX + 20.25, offsetY + 5.5),
            new ExactLine2D(offsetX + 12.75, offsetY - 4.5, offsetX + 12.75, offsetY + 15.5),
            out var shiftedCross);
        shiftedCross.HasIntersection.Should().BeTrue();
        shiftedCross.Distance.Should().Be(0.0);
        (shiftedCross.Intersection.X - offsetX).Should().BeApproximately(12.75, 1e-7);
        (shiftedCross.Intersection.Y - offsetY).Should().BeApproximately(5.5, 1e-7);

        // 2. 大坐标偏移下的亚像素平行间距（float 强转会把 1e8 + 2.5 量化为 1e8 + 0 或 +8）
        MeasureExact(
            infOp,
            new ExactLine2D(offsetX + 0.25, offsetY + 2.50, offsetX + 40.25, offsetY + 2.50),
            new ExactLine2D(offsetX + 0.25, offsetY + 15.00, offsetX + 40.25, offsetY + 15.00),
            out var shiftedParallel);
        shiftedParallel.IsParallel.Should().BeTrue();
        shiftedParallel.Distance.Should().BeApproximately(12.50, 1e-7);
        shiftedParallel.UncertaintyPx.Should().BeApproximately(0.05, 1e-4);
    }

    [Fact]
    public void BuildOverlayPlan_WithFarFieldCoordinates_ShouldClipWithinSafeFixedPointLimit()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "InfiniteLine",
            ["ParallelThreshold"] = 0.01
        });

        // 微倾交点远在视场外（约 x = 100,000 px），且输入线段跨越 [-1e9, 1e9]
        MeasureExact(
            op,
            new ExactLine2D(-1.0e9, 120.0, 1.0e9, 120.0),
            new ExactLine2D(50.0, 220.0, 250.0, 219.8),
            out var farResult);

        farResult.HasIntersection.Should().BeTrue();
        farResult.Intersection.X.Should().BeGreaterThan(50_000.0);

        var plan = LineLineDistanceCore.BuildOverlayPlan(farResult, imageWidth: 640, imageHeight: 480);
        plan.Segments.Should().NotBeEmpty();
        plan.Segments.Count.Should().BeLessThanOrEqualTo(1030, "dashed extension count must be bounded");

        foreach (var seg in plan.Segments)
        {
            Math.Abs(seg.StartX).Should().BeLessThanOrEqualTo(LineLineDistanceCore.SafeFixedPointDrawLimit);
            Math.Abs(seg.StartY).Should().BeLessThanOrEqualTo(LineLineDistanceCore.SafeFixedPointDrawLimit);
            Math.Abs(seg.EndX).Should().BeLessThanOrEqualTo(LineLineDistanceCore.SafeFixedPointDrawLimit);
            Math.Abs(seg.EndY).Should().BeLessThanOrEqualTo(LineLineDistanceCore.SafeFixedPointDrawLimit);
        }

        foreach (var circle in plan.Circles)
        {
            Math.Abs(circle.CenterX).Should().BeLessThanOrEqualTo(LineLineDistanceCore.SafeFixedPointDrawLimit);
            Math.Abs(circle.CenterY).Should().BeLessThanOrEqualTo(LineLineDistanceCore.SafeFixedPointDrawLimit);
        }

        plan.LabelAnchor.X.Should().BeInRange(0, 639);
        plan.LabelAnchor.Y.Should().BeInRange(18, 479);
        plan.LabelText.Should().Contain("Dist:");

        var viewport = LineLineDistanceCore.CreateSafeViewport(640, 480);
        LineLineDistanceCore.TryClipSegmentLiangBarsky(double.NaN, 0, 10, 10, viewport, out _).Should().BeFalse();
        LineLineDistanceCore.TryClipSegmentLiangBarsky(1e9, -500, 1e9, 500, viewport, out _).Should().BeFalse();
    }

    private static void MeasureSegment(
        Operator op,
        ExactLine2D l1,
        ExactLine2D l2,
        out LineLineDistanceMeasurementResult result) =>
        MeasureExact(op, l1, l2, out result);

    private static void MeasureExact(
        Operator op,
        ExactLine2D l1,
        ExactLine2D l2,
        out LineLineDistanceMeasurementResult result)
    {
        var inputs = new Dictionary<string, object>
        {
            ["Line1"] = new Dictionary<string, object>
            {
                ["StartX"] = l1.StartX,
                ["StartY"] = l1.StartY,
                ["EndX"] = l1.EndX,
                ["EndY"] = l1.EndY
            },
            ["Line2"] = new Dictionary<string, object>
            {
                ["StartX"] = l2.StartX,
                ["StartY"] = l2.StartY,
                ["EndX"] = l2.EndX,
                ["EndY"] = l2.EndY
            }
        };

        LineLineDistanceCore.TryMeasure(op, inputs, out result, out var error).Should().BeTrue(error);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("L2L_Core", OperatorType.LineLineDistance, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    [Fact]
    public void Evaluate_InfiniteLineWithZeroParallelThresholdAndNearParallelLines_ShouldReturnTrueParallelDistance()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "InfiniteLine",
            ["ParallelThreshold"] = 0.0
        });

        // Two virtually parallel horizontal lines separated by 50 px with tiny 1e-13 rad skew (|unitCross| < 1e-12)
        MeasureExact(
            op,
            new ExactLine2D(0.0, 0.0, 1000.0, 0.0),
            new ExactLine2D(0.0, 50.0, 1000.0, 50.0 + 1e-10),
            out var result);

        result.HasIntersection.Should().BeFalse();
        result.Distance.Should().BeApproximately(50.0, 1e-6);
        result.UncertaintyPx.Should().BeGreaterThan(0.0);
    }

    [Fact]
    public void Evaluate_SegmentEndpointTouchAtTinyAngle_ShouldReportIntersectionConsistentWithZeroDistance()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["DistanceModel"] = "Segment",
            ["ParallelThreshold"] = 0.01
        });

        // Long segments sharing endpoint (1000, 0) at angle ~1e-13 rad (falling into parallel endpoint-distance branch)
        MeasureExact(
            op,
            new ExactLine2D(0.0, 0.0, 1000.0, 0.0),
            new ExactLine2D(1000.0, 0.0, 2000.0, 1e-10),
            out var result);

        result.Distance.Should().Be(0.0);
        result.HasIntersection.Should().BeTrue();
        result.Intersection.X.Should().BeApproximately(1000.0, 1e-6);
        result.Intersection.Y.Should().BeApproximately(0.0, 1e-6);
    }

    private static void RunWithCulture(string cultureName, Action action)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var target = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = target;
            CultureInfo.CurrentUICulture = target;
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
