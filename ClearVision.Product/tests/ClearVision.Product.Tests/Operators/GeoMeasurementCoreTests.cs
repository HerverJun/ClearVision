using System.Collections;
using System.Globalization;
using System.Numerics;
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
public sealed class GeoMeasurementCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_GenerationDependencies_AndSingleCnfRulePerParameter()
    {
        var operatorType = typeof(GeoMeasurementOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(GeoMeasurementCore));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(group => group.Count() == 1);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.GeoMeasurement);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Element1", "Element2");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Distance", "Angle", "Intersection1", "Intersection2", "MeasureType");
        metadata.ImageInputContracts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Element1Type", "Ellipse")]
    [InlineData("Element2Type", "Polygon")]
    [InlineData("Element1Type", "")]
    [InlineData("DistanceModel", "Ray")]
    [InlineData("DistanceModel", "   ")]
    public void ValidateParameters_WithInvalidEnumToken_ShouldFailClosed(string paramName, string invalidValue)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            [paramName] = invalidValue
        });

        var validation = GeoMeasurementCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithNonStringParameterPayload_ShouldFailClosed()
    {
        var boolOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = true });
        GeoMeasurementCore.ValidateParameters(boolOp).IsValid.Should().BeFalse();

        var intOp = CreateOperator(new Dictionary<string, object> { ["Element1Type"] = 123 });
        GeoMeasurementCore.ValidateParameters(intOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldAcceptCaseInsensitiveAndOptionLabelForms()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Circle|圆",
            ["Element2Type"] = "LINE",
            ["DistanceModel"] = "InfiniteLine|无限直线模型"
        });

        GeoMeasurementCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        resolved.Element1Type.Should().Be(GeoMeasurementElementKind.Circle);
        resolved.CanonicalElement1Type.Should().Be("Circle");
        resolved.Element2Type.Should().Be(GeoMeasurementElementKind.Line);
        resolved.CanonicalElement2Type.Should().Be("Line");
        resolved.DistanceModel.Should().Be(GeoMeasurementLineModel.InfiniteLine);
        resolved.CanonicalDistanceModel.Should().Be("InfiniteLine");
    }

    [Fact]
    public void PointPoint_And_SwapSymmetry_ShouldPreserveExactDistanceAndElementMappedClosestPoints()
    {
        var op = CreateOperator();
        var p1 = new Position(10.25, 20.5);
        var p2 = new Point2d(13.25, 24.5);

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = p1, ["Element2"] = p2 },
            out var forward,
            out var err1).Should().BeTrue(err1);

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = p2, ["Element2"] = p1 },
            out var backward,
            out var err2).Should().BeTrue(err2);

        forward.Distance.Should().BeApproximately(5.0, 1e-12);
        forward.CenterDistance.Should().BeApproximately(5.0, 1e-12);
        forward.MaxDistance.Should().BeApproximately(5.0, 1e-12);
        forward.MeasureType.Should().Be("Point-Point");
        forward.Relation.Should().Be("Separated");
        forward.IntersectionCount.Should().Be(0);
        forward.ClosestPoint1.Should().Be(new Position(10.25, 20.5));
        forward.ClosestPoint2.Should().Be(new Position(13.25, 24.5));

        backward.Distance.Should().BeApproximately(forward.Distance, 1e-15);
        backward.ClosestPoint1.Should().Be(forward.ClosestPoint2);
        backward.ClosestPoint2.Should().Be(forward.ClosestPoint1);
    }

    [Fact]
    public void PointLine_SegmentVsInfiniteLine_And_ReverseOrder_ShouldMapClosestPointsAccurately()
    {
        var point = new Position(30.0, 12.0);
        var lineDict = new Dictionary<string, object>
        {
            ["StartX"] = 0.0,
            ["StartY"] = 0.0,
            ["EndX"] = 20.0,
            ["EndY"] = 0.0
        };

        var segOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = point, ["Element2"] = lineDict },
            out var segForward,
            out var err1).Should().BeTrue(err1);

        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = lineDict, ["Element2"] = point },
            out var segReverse,
            out var err2).Should().BeTrue(err2);

        // Segment: 投影超出终点 (20,0)，钳位 t = 1 => 距离 hypot(10, 12) = sqrt(244)
        var expectedSegDist = Math.Sqrt(244.0);
        segForward.Distance.Should().BeApproximately(expectedSegDist, 1e-12);
        segForward.MaxDistance.Should().BeApproximately(Math.Sqrt(900.0 + 144.0), 1e-12);
        segForward.Intersection1.X.Should().BeApproximately(20.0, 1e-12);
        segForward.Intersection1.Y.Should().BeApproximately(0.0, 1e-12);
        segForward.ClosestPoint1.Should().Be(point);
        segForward.ClosestPoint2.Should().Be(new Position(20.0, 0.0));
        segForward.MeasureType.Should().Be("Point-Line");

        segReverse.Distance.Should().BeApproximately(segForward.Distance, 1e-15);
        segReverse.MeasureType.Should().Be("Point-Line");
        segReverse.ClosestPoint1.Should().Be(new Position(20.0, 0.0));
        segReverse.ClosestPoint2.Should().Be(point);

        var infOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });
        GeoMeasurementCore.TryExecute(
            infOp,
            new Dictionary<string, object> { ["Element1"] = point, ["Element2"] = lineDict },
            out var infResult,
            out var err3).Should().BeTrue(err3);

        infResult.Distance.Should().BeApproximately(12.0, 1e-12);
        infResult.MaxDistance.Should().BeNull();
        infResult.Intersection1.X.Should().BeApproximately(30.0, 1e-12);
        infResult.Intersection1.Y.Should().BeApproximately(0.0, 1e-12);
        infResult.DistanceMeaning.Should().Be("PointToInfiniteLineDistance");
    }

    [Fact]
    public void LineLine_SegmentVsInfiniteLine_ShouldDistinguishDisjointSegmentsThatIntersectAsInfiniteLines()
    {
        var l1 = new Dictionary<string, object> { ["X1"] = 0.0, ["Y1"] = 0.0, ["X2"] = 10.0, ["Y2"] = 0.0 };
        var l2 = new Dictionary<string, object> { ["X1"] = 20.0, ["Y1"] = 5.0, ["X2"] = 20.0, ["Y2"] = 15.0 };

        var segOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = l1, ["Element2"] = l2 },
            out var segRes,
            out var err1).Should().BeTrue(err1);

        segRes.Distance.Should().BeApproximately(Math.Sqrt(125.0), 1e-12);
        segRes.Angle.Should().BeApproximately(90.0, 1e-12);
        segRes.Relation.Should().Be("Separated");
        segRes.IntersectionCount.Should().Be(0);
        double.IsNaN(segRes.Intersection1.X).Should().BeTrue();
        segRes.ClosestPoint1.Should().Be(new Position(10.0, 0.0));
        segRes.ClosestPoint2.Should().Be(new Position(20.0, 5.0));

        var infOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });
        GeoMeasurementCore.TryExecute(
            infOp,
            new Dictionary<string, object> { ["Element1"] = l1, ["Element2"] = l2 },
            out var infRes,
            out var err2).Should().BeTrue(err2);

        infRes.Distance.Should().BeApproximately(0.0, 1e-12);
        infRes.Angle.Should().BeApproximately(90.0, 1e-12);
        infRes.Relation.Should().Be("Intersecting");
        infRes.IntersectionCount.Should().Be(1);
        infRes.Intersection1.X.Should().BeApproximately(20.0, 1e-12);
        infRes.Intersection1.Y.Should().BeApproximately(0.0, 1e-12);
    }

    [Fact]
    public void LineCircle_SegmentStrictlyInsideCircle_ShouldReturnTrueCircumferenceBoundaryGapAndSwapCleanly()
    {
        // 圆心 (0,0), R = 10；线段 (-3, 4) -> (0, 4) 完全位于圆内，rMax = 5，到圆周最短净距应为 10 - 5 = 5（而非 0！）
        var seg = new Dictionary<string, object>
        {
            ["StartX"] = -3.0,
            ["StartY"] = 4.0,
            ["EndX"] = 0.0,
            ["EndY"] = 4.0
        };
        var circle = new Dictionary<string, object>
        {
            ["CenterX"] = 0.0,
            ["CenterY"] = 0.0,
            ["Radius"] = 10.0
        };

        var segOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = seg, ["Element2"] = circle },
            out var forward,
            out var err1).Should().BeTrue(err1);

        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = circle, ["Element2"] = seg },
            out var reverse,
            out var err2).Should().BeTrue(err2);

        forward.Distance.Should().BeApproximately(5.0, 1e-12);
        forward.Relation.Should().Be("Contained");
        forward.IntersectionCount.Should().Be(0);
        double.IsNaN(forward.Intersection1.X).Should().BeTrue();
        forward.ClosestPoint1.X.Should().BeApproximately(-3.0, 1e-12);
        forward.ClosestPoint1.Y.Should().BeApproximately(4.0, 1e-12);
        forward.ClosestPoint2.X.Should().BeApproximately(-6.0, 1e-12);
        forward.ClosestPoint2.Y.Should().BeApproximately(8.0, 1e-12);

        reverse.Distance.Should().BeApproximately(5.0, 1e-12);
        reverse.Relation.Should().Be("Contained");
        reverse.MeasureType.Should().Be("Line-Circle");
        reverse.ClosestPoint1.X.Should().BeApproximately(-6.0, 1e-12);
        reverse.ClosestPoint1.Y.Should().BeApproximately(8.0, 1e-12);
        reverse.ClosestPoint2.X.Should().BeApproximately(-3.0, 1e-12);
        reverse.ClosestPoint2.Y.Should().BeApproximately(4.0, 1e-12);

        // 同一几何若切为 InfiniteLine，则无限延长线与圆相割产生两个交点 (-sqrt(84), 4) 与 (+sqrt(84), 4)
        var infOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });
        GeoMeasurementCore.TryExecute(
            infOp,
            new Dictionary<string, object> { ["Element1"] = seg, ["Element2"] = circle },
            out var infRes,
            out var err3).Should().BeTrue(err3);

        infRes.Distance.Should().BeApproximately(0.0, 1e-12);
        infRes.Relation.Should().Be("Overlap");
        infRes.IntersectionCount.Should().Be(2);
        infRes.Intersection1.X.Should().BeApproximately(-Math.Sqrt(84.0), 1e-12);
        infRes.Intersection2.X.Should().BeApproximately(Math.Sqrt(84.0), 1e-12);
    }

    [Fact]
    public void LineCircle_SegmentSinglePenetrationAndTangency_ShouldReturnExactIntersections()
    {
        var circle = new Dictionary<string, object>
        {
            ["CenterX"] = 0.0,
            ["CenterY"] = 0.0,
            ["Radius"] = 10.0
        };

        // 单穿出交点：起点在圆内 (0, 6)，终点在圆外 (20, 6)，仅穿过右侧 (8, 6)
        var singlePierceSeg = new Dictionary<string, object>
        {
            ["StartX"] = 0.0,
            ["StartY"] = 6.0,
            ["EndX"] = 20.0,
            ["EndY"] = 6.0
        };

        var segOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = singlePierceSeg, ["Element2"] = circle },
            out var pierceRes,
            out var err1).Should().BeTrue(err1);

        pierceRes.Distance.Should().Be(0.0);
        pierceRes.Relation.Should().Be("Overlap");
        pierceRes.IntersectionCount.Should().Be(1);
        pierceRes.Intersection1.X.Should().BeApproximately(8.0, 1e-12);
        pierceRes.Intersection1.Y.Should().BeApproximately(6.0, 1e-12);
        double.IsNaN(pierceRes.Intersection2.X).Should().BeTrue();

        // 旋转 37° 相切：法向 n = (-sin 37°, cos 37°)，切点 T = 10 * n，切向 u = (cos 37°, sin 37°)
        var theta = 37.0 * Math.PI / 180.0;
        var ux = Math.Cos(theta);
        var uy = Math.Sin(theta);
        var tx = -10.0 * uy;
        var ty = 10.0 * ux;
        var tangentSeg = new Dictionary<string, object>
        {
            ["StartX"] = tx - (25.0 * ux),
            ["StartY"] = ty - (25.0 * uy),
            ["EndX"] = tx + (25.0 * ux),
            ["EndY"] = ty + (25.0 * uy)
        };

        GeoMeasurementCore.TryExecute(
            segOp,
            new Dictionary<string, object> { ["Element1"] = tangentSeg, ["Element2"] = circle },
            out var tanRes,
            out var err2).Should().BeTrue(err2);

        tanRes.Distance.Should().Be(0.0);
        tanRes.Relation.Should().Be("Tangent");
        tanRes.IntersectionCount.Should().Be(1);
        tanRes.Intersection1.X.Should().BeApproximately(tx, 1e-11);
        tanRes.Intersection1.Y.Should().BeApproximately(ty, 1e-11);
    }

    [Fact]
    public void CircleCircle_RotatedTangencyAndIntersection_ShouldNotDropTangentPointDueToFloatRoundoff()
    {
        // 30° 旋转外切：d = sqrt((10*sqrt(3))^2 + 10^2) 在 binary64 下为 20.000000000000004 > 20.0
        var c1 = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 10.0 };
        var c2 = new Dictionary<string, object>
        {
            ["CenterX"] = 10.0 * Math.Sqrt(3.0),
            ["CenterY"] = 10.0,
            ["Radius"] = 10.0
        };

        var op = CreateOperator();
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = c1, ["Element2"] = c2 },
            out var extTan,
            out var err1).Should().BeTrue(err1);

        extTan.Distance.Should().Be(0.0);
        extTan.Relation.Should().Be("Tangent");
        extTan.IntersectionCount.Should().Be(1);
        extTan.Intersection1.X.Should().BeApproximately(5.0 * Math.Sqrt(3.0), 1e-11);
        extTan.Intersection1.Y.Should().BeApproximately(5.0, 1e-11);

        // 双点相交与交换对称性：(0,0,R=10) 与 (16,0,R=10) => 交点 (8, +6) 与 (8, -6)
        var sec2 = new Dictionary<string, object> { ["CenterX"] = 16.0, ["CenterY"] = 0.0, ["Radius"] = 10.0 };
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = c1, ["Element2"] = sec2 },
            out var secForward,
            out var err2).Should().BeTrue(err2);
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = sec2, ["Element2"] = c1 },
            out var secBackward,
            out var err3).Should().BeTrue(err3);

        secForward.Distance.Should().Be(0.0);
        secForward.Relation.Should().Be("Intersecting");
        secForward.IntersectionCount.Should().Be(2);
        secForward.Intersection1.X.Should().BeApproximately(8.0, 1e-12);
        Math.Abs(secForward.Intersection1.Y).Should().BeApproximately(6.0, 1e-12);

        secBackward.Distance.Should().Be(0.0);
        secBackward.IntersectionCount.Should().Be(2);
        var forwardSet = new[] { secForward.Intersection1, secForward.Intersection2 };
        var backwardSet = new[] { secBackward.Intersection1, secBackward.Intersection2 };
        backwardSet.Should().BeEquivalentTo(forwardSet);
    }

    [Fact]
    public void LargeWorldCoordinates_At1e8_ShouldPreventCatastrophicCancellationAcrossAllCombinations()
    {
        const double offset = 1.0e8;

        // 1. Point-Line 在 (1e8, 1e8) 附近 + 远端点 (-1e8 -> +1e8) 正交投影无损
        var infOp = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });
        var p = new Position(offset + 20.25, offset + 10.50);
        var line = new Dictionary<string, object>
        {
            ["StartX"] = offset + 0.25,
            ["StartY"] = offset + 0.25,
            ["EndX"] = offset + 40.25,
            ["EndY"] = offset + 0.25
        };

        GeoMeasurementCore.TryExecute(
            infOp,
            new Dictionary<string, object> { ["Element1"] = p, ["Element2"] = line },
            out var plRes,
            out var err1).Should().BeTrue(err1);

        plRes.Distance.Should().BeApproximately(10.25, 1e-7);
        (plRes.Intersection1.X - offset).Should().BeApproximately(20.25, 1e-7);
        (plRes.Intersection1.Y - offset).Should().BeApproximately(0.25, 1e-7);

        // 2. 旋转 37° 的平行双线平移到 (1e8, 1e8)：不应因端点 ULP 量化误差被误判为相交直线而输出 0！
        var theta = 37.0 * Math.PI / 180.0;
        var ux = Math.Cos(theta);
        var uy = Math.Sin(theta);
        var nx = -uy;
        var ny = ux;
        const double gap = 12.5;
        var rotL1 = new Dictionary<string, object>
        {
            ["StartX"] = offset,
            ["StartY"] = offset,
            ["EndX"] = offset + (100.0 * ux),
            ["EndY"] = offset + (100.0 * uy)
        };
        var rotL2 = new Dictionary<string, object>
        {
            ["StartX"] = offset + (gap * nx),
            ["StartY"] = offset + (gap * ny),
            ["EndX"] = offset + (gap * nx) + (100.0 * ux),
            ["EndY"] = offset + (gap * ny) + (100.0 * uy)
        };

        GeoMeasurementCore.TryExecute(
            infOp,
            new Dictionary<string, object> { ["Element1"] = rotL1, ["Element2"] = rotL2 },
            out var llRes,
            out var err2).Should().BeTrue(err2);

        llRes.Distance.Should().BeApproximately(gap, 1e-6);
        llRes.Relation.Should().Be("Separated");
        llRes.IntersectionCount.Should().Be(0);

        // 3. Line-Circle 在 (1e8, 1e8) 处的双交点还原精度
        var secLine = new Dictionary<string, object>
        {
            ["StartX"] = offset - 50.0,
            ["StartY"] = offset + 6.0,
            ["EndX"] = offset + 50.0,
            ["EndY"] = offset + 6.0
        };
        var secCircle = new Dictionary<string, object>
        {
            ["CenterX"] = offset,
            ["CenterY"] = offset,
            ["Radius"] = 10.0
        };

        GeoMeasurementCore.TryExecute(
            infOp,
            new Dictionary<string, object> { ["Element1"] = secLine, ["Element2"] = secCircle },
            out var lcRes,
            out var err3).Should().BeTrue(err3);

        lcRes.IntersectionCount.Should().Be(2);
        (lcRes.Intersection1.X - offset).Should().BeApproximately(-8.0, 1e-7);
        (lcRes.Intersection1.Y - offset).Should().BeApproximately(6.0, 1e-7);
        (lcRes.Intersection2.X - offset).Should().BeApproximately(8.0, 1e-7);
        (lcRes.Intersection2.Y - offset).Should().BeApproximately(6.0, 1e-7);
    }

    [Fact]
    public void MicroScalePhysicalCoordinates_ShouldNotMisclassifyMicronGapAsTangent()
    {
        // 微米级间隙：半径 5e-5，圆心距 1.005e-4 => 真实净间隙 5e-7（旧版 1e-6 固定阈值会误判为 Tangent！）
        var c1 = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 5.0e-5 };
        var c2 = new Dictionary<string, object> { ["CenterX"] = 1.005e-4, ["CenterY"] = 0.0, ["Radius"] = 5.0e-5 };

        var op = CreateOperator();
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = c1, ["Element2"] = c2 },
            out var ccRes,
            out var err1).Should().BeTrue(err1);

        ccRes.Relation.Should().Be("Separated");
        ccRes.Distance.Should().BeApproximately(5.0e-7, 1e-13);

        // 微米级线圆净距：线段长 1e-4，距圆周净距 5e-7
        var microLine = new Dictionary<string, object>
        {
            ["StartX"] = -5.0e-5,
            ["StartY"] = 5.05e-5,
            ["EndX"] = 5.0e-5,
            ["EndY"] = 5.05e-5
        };

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = microLine, ["Element2"] = c1 },
            out var lcRes,
            out var err2).Should().BeTrue(err2);

        lcRes.Relation.Should().Be("Separated");
        lcRes.Distance.Should().BeApproximately(5.0e-7, 1e-13);
    }

    [Fact]
    public void DegenerateZeroLengthLine_And_InvalidInputs_ShouldFailClosed()
    {
        var op = CreateOperator();

        // 1. 零长度线段
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new LineData(10f, 20f, 10f, 20f),
                ["Element2"] = new Position(0, 0)
            },
            out _,
            out var zeroLineErr).Should().BeFalse();
        zeroLineErr.Should().Contain("[DegenerateGeometry]");

        // 2. 相对于 1e8 坐标尺度退化至无法定义方向的亚 ULP 噪声线段
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object>
                {
                    ["StartX"] = 1.0e8,
                    ["StartY"] = 1.0e8,
                    ["EndX"] = 1.0e8 + 2.0e-8,
                    ["EndY"] = 1.0e8
                },
                ["Element2"] = new Position(1.0e8, 1.0e8 + 10.0)
            },
            out _,
            out var scaleDegenErr).Should().BeFalse();
        scaleDegenErr.Should().Contain("[DegenerateGeometry]");

        // 3. 空字典、Hashtable null 值、bool 伪造、千分位字符串、垃圾后缀字符串
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object>(),
                ["Element2"] = new Position(0, 0)
            },
            out _,
            out _).Should().BeFalse();

        var legacyNullHashtable = new Hashtable { ["X"] = null, ["Y"] = 10.0 };
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = legacyNullHashtable,
                ["Element2"] = new Position(0, 0)
            },
            out _,
            out _).Should().BeFalse();

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["X"] = true, ["Y"] = 0.0 },
                ["Element2"] = new Position(0, 0)
            },
            out _,
            out _).Should().BeFalse();

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["X"] = "1,000.5", ["Y"] = "2.0" },
                ["Element2"] = new Position(0, 0)
            },
            out _,
            out _).Should().BeFalse();

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["X"] = "12.5px", ["Y"] = "2.0" },
                ["Element2"] = new Position(0, 0)
            },
            out _,
            out _).Should().BeFalse();
    }

    [Fact]
    public void PolymorphicInputs_JsonElementAndOpenCvStructs_ShouldParseInInvariantCulture()
    {
        using var jsonDoc = JsonDocument.Parse(
            """
            {
              "line": { "StartX": "0.5", "StartY": "1.25", "EndX": "10.5", "EndY": "1.25" },
              "circle": { "X": 5.5, "Y": 6.25, "R": "2.0" }
            }
            """);

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Element1Type"] = "Auto",
            ["Element2Type"] = "Circle",
            ["DistanceModel"] = "Segment"
        });

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            GeoMeasurementCore.TryExecute(
                op,
                new Dictionary<string, object>
                {
                    ["Element1"] = jsonDoc.RootElement.GetProperty("line"),
                    ["Element2"] = jsonDoc.RootElement.GetProperty("circle")
                },
                out var res,
                out var err).Should().BeTrue(err);

            res.Distance.Should().BeApproximately(3.0, 1e-12);
            res.MeasureType.Should().Be("Line-Circle");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        // OpenCvSharp 纯托管值类型：LineSegmentPoint / CircleSegment / Vector2
        var autoOp = CreateOperator();
        GeoMeasurementCore.TryExecute(
            autoOp,
            new Dictionary<string, object>
            {
                ["Element1"] = new LineSegmentPoint(new Point(0, 0), new Point(10, 0)),
                ["Element2"] = new CircleSegment(new Point2f(5f, 8f), 3f)
            },
            out var cvRes,
            out var cvErr).Should().BeTrue(cvErr);

        cvRes.Distance.Should().BeApproximately(5.0, 1e-6);

        GeoMeasurementCore.TryExecute(
            autoOp,
            new Dictionary<string, object>
            {
                ["Element1"] = new Vector2(1.5f, 2.0f),
                ["Element2"] = new Point(1, 2)
            },
            out var vecRes,
            out var vecErr).Should().BeTrue(vecErr);

        vecRes.Distance.Should().BeApproximately(0.5, 1e-6);
    }

    [Fact]
    public void TryClipSegmentLiangBarsky_ShouldClampHugeCoordinatesWithinSafeFixedPointLimit()
    {
        var viewport = GeoMeasurementCore.CreateSafeViewport(1920, 1080);
        GeoMeasurementCore.TryClipSegmentLiangBarsky(
            -1.0e9,
            500.0,
            1.0e9,
            500.0,
            viewport,
            out var clipped).Should().BeTrue();

        Math.Abs(clipped.StartX).Should().BeLessThanOrEqualTo(GeoMeasurementCore.SafeFixedPointDrawLimit);
        Math.Abs(clipped.EndX).Should().BeLessThanOrEqualTo(GeoMeasurementCore.SafeFixedPointDrawLimit);
        clipped.StartY.Should().Be(500);
        clipped.EndY.Should().Be(500);
    }

    [Fact]
    public void AllSixCombinations_ElementSwapSymmetryAndClosestPointRealization_ShouldHoldInBothModels()
    {
        var cases = new (string Name, object E1, object E2)[]
        {
            ("Point-Point", new Position(12.25, -7.5), new Position(-3.75, 4.5)),
            ("Point-Line-Outside", new Position(25.0, 9.0), new Dictionary<string, object> { ["StartX"] = 2.0, ["StartY"] = 1.0, ["EndX"] = 18.0, ["EndY"] = 5.0 }),
            ("Point-Circle-Inside", new Position(3.0, 4.0), new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 12.0 }),
            ("Point-Circle-OnBoundary", new Position(6.0, 8.0), new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 10.0 }),
            ("Line-Line-Separated", new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 20.0, ["EndY"] = 0.0 }, new Dictionary<string, object> { ["StartX"] = 5.0, ["StartY"] = 7.5, ["EndX"] = 10.0, ["EndY"] = 7.5 }),
            ("Line-Line-CollinearOverlap", new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 3.0, ["EndX"] = 15.0, ["EndY"] = 3.0 }, new Dictionary<string, object> { ["StartX"] = 10.0, ["StartY"] = 3.0, ["EndX"] = 25.0, ["EndY"] = 3.0 }),
            ("Line-Circle-Separated", new Dictionary<string, object> { ["StartX"] = -10.0, ["StartY"] = 18.0, ["EndX"] = 10.0, ["EndY"] = 18.0 }, new Dictionary<string, object> { ["CenterX"] = 2.0, ["CenterY"] = 3.0, ["Radius"] = 6.0 }),
            ("Line-Circle-Contained", new Dictionary<string, object> { ["StartX"] = 1.0, ["StartY"] = 2.0, ["EndX"] = 4.0, ["EndY"] = 6.0 }, new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 15.0 }),
            ("Circle-Circle-Separated", new Dictionary<string, object> { ["CenterX"] = -10.0, ["CenterY"] = 2.0, ["Radius"] = 4.5 }, new Dictionary<string, object> { ["CenterX"] = 14.0, ["CenterY"] = 9.0, ["Radius"] = 5.5 }),
            ("Circle-Circle-InternalTangent", new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 15.0 }, new Dictionary<string, object> { ["CenterX"] = 9.0, ["CenterY"] = 0.0, ["Radius"] = 6.0 })
        };

        foreach (var model in new[] { "Segment", "InfiniteLine" })
        {
            var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = model });
            foreach (var (name, e1, e2) in cases)
            {
                GeoMeasurementCore.TryExecute(
                    op,
                    new Dictionary<string, object> { ["Element1"] = e1, ["Element2"] = e2 },
                    out var fwd,
                    out var fwdErr).Should().BeTrue($"{name} ({model}) forward: {fwdErr}");

                GeoMeasurementCore.TryExecute(
                    op,
                    new Dictionary<string, object> { ["Element1"] = e2, ["Element2"] = e1 },
                    out var bwd,
                    out var bwdErr).Should().BeTrue($"{name} ({model}) backward: {bwdErr}");

                fwd.Distance.Should().BeApproximately(bwd.Distance, 1e-12, $"{name} ({model}) distance");
                fwd.CenterDistance.Should().BeApproximately(bwd.CenterDistance, 1e-12, $"{name} ({model}) center distance");
                fwd.Angle.Should().BeApproximately(bwd.Angle, 1e-12, $"{name} ({model}) angle");
                fwd.MeasureType.Should().Be(bwd.MeasureType, $"{name} ({model}) measure type");
                fwd.Relation.Should().Be(bwd.Relation, $"{name} ({model}) relation");
                fwd.IntersectionCount.Should().Be(bwd.IntersectionCount, $"{name} ({model}) intersection count");
                fwd.UncertaintyPx.Should().BeApproximately(bwd.UncertaintyPx, 1e-11, $"{name} ({model}) uncertainty");

                var realizedDist = GeoMeasurementCore.SafeHypot(
                    fwd.ClosestPoint2.X - fwd.ClosestPoint1.X,
                    fwd.ClosestPoint2.Y - fwd.ClosestPoint1.Y);
                realizedDist.Should().BeApproximately(fwd.Distance, 1e-11, $"{name} ({model}) closest pair realizes Distance");

                fwd.ClosestPoint1.X.Should().BeApproximately(bwd.ClosestPoint2.X, 1e-11, $"{name} ({model}) ClosestPoint1 <-> ClosestPoint2 X");
                fwd.ClosestPoint1.Y.Should().BeApproximately(bwd.ClosestPoint2.Y, 1e-11, $"{name} ({model}) ClosestPoint1 <-> ClosestPoint2 Y");
                fwd.ClosestPoint2.X.Should().BeApproximately(bwd.ClosestPoint1.X, 1e-11, $"{name} ({model}) ClosestPoint2 <-> ClosestPoint1 X");
                fwd.ClosestPoint2.Y.Should().BeApproximately(bwd.ClosestPoint1.Y, 1e-11, $"{name} ({model}) ClosestPoint2 <-> ClosestPoint1 Y");
            }
        }
    }

    [Fact]
    public void ExtremeMagnitudeGeometries_1e80And1e160_ShouldNotOverflowHeronProductChordOrSegmentProjection()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });

        // 1. Circle-Circle at scale 1e80 (4-factor Heron product 1e80^4 = 1e320 > double.MaxValue) and 1e160 (R^2 = 1e320 > double.MaxValue)
        foreach (var scale in new[] { 1e80, 1e160 })
        {
            GeoMeasurementCore.TryExecute(
                op,
                new Dictionary<string, object>
                {
                    ["Element1"] = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = scale },
                    ["Element2"] = new Dictionary<string, object> { ["CenterX"] = scale, ["CenterY"] = 0.0, ["Radius"] = scale }
                },
                out var ccRes,
                out var ccErr).Should().BeTrue(ccErr);

            ccRes.Relation.Should().Be("Intersecting");
            ccRes.IntersectionCount.Should().Be(2);
            ccRes.Distance.Should().Be(0.0);
            double.IsFinite(ccRes.Intersection1.X).Should().BeTrue();
            double.IsFinite(ccRes.Intersection1.Y).Should().BeTrue();
            double.IsFinite(ccRes.Intersection2.X).Should().BeTrue();
            double.IsFinite(ccRes.Intersection2.Y).Should().BeTrue();
            ccRes.Intersection1.X.Should().BeApproximately(0.5 * scale, scale * 1e-12);
            ccRes.Intersection2.X.Should().BeApproximately(0.5 * scale, scale * 1e-12);
            var expectedH = (Math.Sqrt(3.0) * 0.5) * scale;
            Math.Abs(ccRes.Intersection1.Y).Should().BeApproximately(expectedH, scale * 1e-12);
            Math.Abs(ccRes.Intersection2.Y).Should().BeApproximately(expectedH, scale * 1e-12);
            ccRes.Intersection1.Y.Should().BeApproximately(-ccRes.Intersection2.Y, scale * 1e-12);
        }

        // Unequal radii at 1e160 where (R1 - R2) * (R1 + R2) would overflow 1e320
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 2.0e160 },
                ["Element2"] = new Dictionary<string, object> { ["CenterX"] = 1.0e160, ["CenterY"] = 0.0, ["Radius"] = 1.5e160 }
            },
            out var unequalCc,
            out var unequalErr).Should().BeTrue(unequalErr);
        unequalCc.IntersectionCount.Should().Be(2);
        unequalCc.Intersection1.X.Should().BeApproximately(1.375e160, 1e148);
        double.IsFinite(unequalCc.Intersection1.Y).Should().BeTrue();

        // 2. Line-Circle at 1e160 where (R - dPerp) * (R + dPerp) would overflow 1e320
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["StartX"] = -2.0e160, ["StartY"] = 0.6e160, ["EndX"] = 2.0e160, ["EndY"] = 0.6e160 },
                ["Element2"] = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 1.0e160 }
            },
            out var lcRes,
            out var lcErr).Should().BeTrue(lcErr);
        lcRes.IntersectionCount.Should().Be(2);
        lcRes.Intersection1.X.Should().BeApproximately(-0.8e160, 1e148);
        lcRes.Intersection2.X.Should().BeApproximately(0.8e160, 1e148);

        // 3. Segment-Segment projection at 1e160 where dx^2 + dy^2 would overflow 1e320
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 1.0e160, ["EndY"] = 0.0 },
                ["Element2"] = new Dictionary<string, object> { ["StartX"] = 0.5e160, ["StartY"] = 1.0e150, ["EndX"] = 0.5e160, ["EndY"] = 2.0e150 }
            },
            out var segRes,
            out var segErr).Should().BeTrue(segErr);
        segRes.Distance.Should().BeApproximately(1.0e150, 1e138);
        segRes.ClosestPoint1.X.Should().BeApproximately(0.5e160, 1e148);
        segRes.ClosestPoint1.Y.Should().BeApproximately(0.0, 1e138);
    }

    [Fact]
    public void EvaluateLineLine_ShortOrthogonalLinesAtHighOffset_ShouldNotMisclassifyAsParallel()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["StartX"] = 1e5, ["StartY"] = 0.0, ["EndX"] = 1e5 + 2e-9, ["EndY"] = 0.0 },
                ["Element2"] = new Dictionary<string, object> { ["StartX"] = 1e5, ["StartY"] = 0.0, ["EndX"] = 1e5, ["EndY"] = 2e-9 }
            },
            out var res,
            out var err).Should().BeTrue(err);

        res.Angle.Should().BeApproximately(90.0, 1e-6);
        res.Relation.Should().Be("Intersecting");
        res.IntersectionCount.Should().Be(1);
        res.Intersection1.X.Should().BeApproximately(1e5, 1e-9);
        res.Intersection1.Y.Should().BeApproximately(0.0, 1e-9);
    }

    [Fact]
    public void EvaluateCircleCircle_TinyConcentricEqualRadiusCircles_ShouldClassifyAsCoincidentNotTangent()
    {
        var op = CreateOperator();

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 1e-12 },
                ["Element2"] = new Dictionary<string, object> { ["CenterX"] = 0.0, ["CenterY"] = 0.0, ["Radius"] = 1e-12 }
            },
            out var res1,
            out var err1).Should().BeTrue(err1);

        res1.Relation.Should().Be("Coincident");
        res1.IntersectionCount.Should().Be(0);
        double.IsNaN(res1.Intersection1.X).Should().BeTrue();
        res1.Distance.Should().Be(0.0);

        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Element1"] = new Dictionary<string, object> { ["CenterX"] = 1e8, ["CenterY"] = 1e8, ["Radius"] = 1e-7 },
                ["Element2"] = new Dictionary<string, object> { ["CenterX"] = 1e8, ["CenterY"] = 1e8, ["Radius"] = 1e-7 }
            },
            out var res2,
            out var err2).Should().BeTrue(err2);

        res2.Relation.Should().Be("Coincident");
        res2.IntersectionCount.Should().Be(0);
        double.IsNaN(res2.Intersection1.X).Should().BeTrue();
        res2.Distance.Should().Be(0.0);
    }

    [Fact]
    public void LineCircle_LongSegmentSecantSmallCircle_ShouldKeepBothDistinctIntersections()
    {
        var circle = new Dictionary<string, object>
        {
            ["CenterX"] = 0.0,
            ["CenterY"] = 0.0,
            ["Radius"] = 5e-7
        };
        var longSeg = new Dictionary<string, object>
        {
            ["StartX"] = -1000.0,
            ["StartY"] = 0.0,
            ["EndX"] = 1000.0,
            ["EndY"] = 0.0
        };

        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "Segment" });
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = longSeg, ["Element2"] = circle },
            out var res,
            out var err).Should().BeTrue(err);

        res.Distance.Should().Be(0.0);
        res.IntersectionCount.Should().Be(2);
        res.Intersection1.X.Should().BeApproximately(-5e-7, 1e-12);
        res.Intersection2.X.Should().BeApproximately(5e-7, 1e-12);
    }

    [Fact]
    public void LineCircle_LargeCoordinateTangency_ShouldPreserveNonZeroUncertainty()
    {
        const double offset = 1.0e11;
        var circle = new Dictionary<string, object>
        {
            ["CenterX"] = offset,
            ["CenterY"] = offset,
            ["Radius"] = 50.0
        };
        var tangentLine = new Dictionary<string, object>
        {
            ["StartX"] = offset - 100.0,
            ["StartY"] = offset + 50.0,
            ["EndX"] = offset + 100.0,
            ["EndY"] = offset + 50.0
        };

        var op = CreateOperator(new Dictionary<string, object> { ["DistanceModel"] = "InfiniteLine" });
        GeoMeasurementCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Element1"] = tangentLine, ["Element2"] = circle },
            out var res,
            out var err).Should().BeTrue(err);

        res.Distance.Should().BeApproximately(0.0, 1e-6);
        res.UncertaintyPx.Should().BeGreaterThan(1e-3);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("GeoMeasurement", OperatorType.GeoMeasurement, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }
}
