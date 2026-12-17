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
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Core,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "operator-quality")]
public sealed class EdgeIntersectionCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_CoreGenerationDependency_SingleParameterRule_AndStablePorts()
    {
        var operatorClrType = typeof(EdgeIntersectionOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("边线交点");
        meta.CategoryId.Should().Be(OperatorCategoryId.MatchingAndLocalization);
        meta.Version.Should().Be("1.1.0");

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(EdgeIntersectionCore));

        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);
        rules.Should().ContainSingle(r =>
            r.Parameter == "IntersectionMode" &&
            r.RequiredPolicy == OperatorParameterRequiredPolicy.Required);

        var scanned = new OperatorFactory().GetMetadata(OperatorType.EdgeIntersection)!;
        scanned.InputPorts.Select(p => (p.Name, p.DataType, p.IsRequired)).Should().Equal(
            ("Line1", PortDataType.LineData, true),
            ("Line2", PortDataType.LineData, true));
        scanned.OutputPorts.Select(p => (p.Name, p.DataType)).Should().Equal(
            ("Point", PortDataType.Point),
            ("Angle", PortDataType.Float),
            ("HasIntersection", PortDataType.Boolean),
            ("SegmentsIntersect", PortDataType.Boolean));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void CultureInvariance_UnderGermanAndTurkishCultures_ShouldParseModeAndInvariantCoordinatesDeterministically(
        string cultureName)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            // tr-TR 下 'I' 与 'i' 在 CurrentCultureIgnoreCase 下不等价，验证 OrdinalIgnoreCase 正常解析
            var opInfinite = CreateOperator(("IntersectionMode", "infiniteline"));
            EdgeIntersectionCore.ValidateParameters(opInfinite).IsValid.Should().BeTrue();

            var opSegment = CreateOperator(("IntersectionMode", "  segmentonly  "));
            EdgeIntersectionCore.ValidateParameters(opSegment).IsValid.Should().BeTrue();

            // de-DE 下 "12.5" 若按 CurrentCulture 会把 '.' 当千分位解析成 125；InvariantCulture 必须严格得到 12.5
            var inputs = new Dictionary<string, object>
            {
                ["Line1"] = new Dictionary<string, object>
                {
                    ["StartX"] = "0.0",
                    ["StartY"] = "12.5",
                    ["EndX"] = "25.0",
                    ["EndY"] = "12.5"
                },
                ["Line2"] = new Dictionary<string, object>
                {
                    ["X1"] = "10.25",
                    ["Y1"] = "0.0",
                    ["X2"] = "10.25",
                    ["Y2"] = "30.0"
                }
            };

            EdgeIntersectionCore.TryExecute(opSegment, inputs, out var result, out var error)
                .Should().BeTrue(error);
            result.HasIntersection.Should().BeTrue();
            result.SegmentsIntersect.Should().BeTrue();
            result.Point.X.Should().BeApproximately(10.25, 1e-12);
            result.Point.Y.Should().BeApproximately(12.5, 1e-12);
            result.AngleDegrees.Should().BeApproximately(90.0, 1e-12);

            // 区域逗号小数串 "12,5" 必须被严格拒绝，严禁在 de-DE 下被接纳或误当千分位
            var commaDict = new Dictionary<string, object>
            {
                ["StartX"] = "0,0",
                ["StartY"] = "12,5",
                ["EndX"] = "25,0",
                ["EndY"] = "12,5"
            };
            EdgeIntersectionCore.TryParseLine(commaDict, "Line1", out _, out _)
                .Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public void ValidateParameters_And_TryExecute_ShouldRejectInvalidOrNonStringIntersectionMode()
    {
        foreach (var badMode in new object[]
                 {
                     "",
                     "   ",
                     "UnknownMode",
                     123,
                     true,
                     JsonSerializer.SerializeToElement(42),
                     JsonSerializer.SerializeToElement(false),
                     JsonSerializer.SerializeToElement(new { Mode = "InfiniteLine" })
                 })
        {
            var op = CreateOperator(("IntersectionMode", badMode));
            EdgeIntersectionCore.ValidateParameters(op).IsValid.Should().BeFalse($"mode={badMode}");

            var inputs = new Dictionary<string, object>
            {
                ["Line1"] = new LineData(0, 0, 10, 10),
                ["Line2"] = new LineData(0, 10, 10, 0)
            };
            EdgeIntersectionCore.TryExecute(op, inputs, out _, out var err).Should().BeFalse();
            err.Should().Contain("IntersectionMode");
        }
    }

    [Fact]
    public void TryParseLine_MultiFormatPayloads_ShouldParseExactDoubleCoordinates()
    {
        // 1. LineData
        EdgeIntersectionCore.TryParseLine(new LineData(1.5f, 2.5f, 11.5f, 22.5f), "Line1", out var fromLineData, out var err1)
            .Should().BeTrue(err1);
        fromLineData.StartX.Should().BeApproximately(1.5, 1e-6);
        fromLineData.EndY.Should().BeApproximately(22.5, 1e-6);

        // 2. StartX/StartY/EndX/EndY 字典（保留超过 float 精度的双精度坐标）
        var dictStartEnd = new Dictionary<string, object>
        {
            ["StartX"] = 1_000_000.125,
            ["StartY"] = 2_000_000.25,
            ["EndX"] = 1_000_010.125,
            ["EndY"] = 2_000_020.25
        };
        EdgeIntersectionCore.TryParseLine(dictStartEnd, "Line1", out var fromStartEnd, out var err2)
            .Should().BeTrue(err2);
        fromStartEnd.StartX.Should().Be(1_000_000.125);
        fromStartEnd.EndY.Should().Be(2_000_020.25);

        // 3. X1/Y1/X2/Y2 非泛型 Hashtable
        var legacyTable = new Hashtable
        {
            ["x1"] = 3.25,
            ["y1"] = -4.5,
            ["x2"] = 13.25,
            ["y2"] = 5.5
        };
        EdgeIntersectionCore.TryParseLine(legacyTable, "Line2", out var fromLegacy, out var err3)
            .Should().BeTrue(err3);
        fromLegacy.StartX.Should().Be(3.25);
        fromLegacy.EndY.Should().Be(5.5);

        // 4. 端点字典 Start/End 与 P1/P2
        var endpointDict = new Dictionary<string, object>
        {
            ["Start"] = new Position(10.5, 20.5),
            ["End"] = new Dictionary<string, object> { ["X"] = 30.5, ["Y"] = 40.5 }
        };
        EdgeIntersectionCore.TryParseLine(endpointDict, "Line1", out var fromEndpointDict, out var err4)
            .Should().BeTrue(err4);
        fromEndpointDict.StartX.Should().Be(10.5);
        fromEndpointDict.EndX.Should().Be(30.5);

        // 5. ValueTuple 点对 (Position, Position) / (Point2d, Point2d) 与 Position[2] 数组
        EdgeIntersectionCore.TryParseLine((new Position(0, 0), new Position(5, 12)), "Line1", out var fromTuple, out var err5)
            .Should().BeTrue(err5);
        fromTuple.Length.Should().BeApproximately(13.0, 1e-12);

        EdgeIntersectionCore.TryParseLine((new Point2d(1.25, 2.25), new Point2d(4.25, 6.25)), "Line1", out var fromP2d, out var err6)
            .Should().BeTrue(err6);
        fromP2d.Length.Should().BeApproximately(5.0, 1e-12);

        EdgeIntersectionCore.TryParseLine(new[] { new Position(-5, 0), new Position(5, 0) }, "Line1", out var fromPosArr, out var err7)
            .Should().BeTrue(err7);
        fromPosArr.Length.Should().BeApproximately(10.0, 1e-12);

        // 6. JsonElement 对象与 JsonElement 数组（2 点对象数组 & 4 数值数组）
        var jsonObj = JsonSerializer.SerializeToElement(new { X1 = 0.5, Y1 = 1.5, X2 = 10.5, Y2 = 1.5 });
        EdgeIntersectionCore.TryParseLine(jsonObj, "Line1", out var fromJsonObj, out var err8)
            .Should().BeTrue(err8);
        fromJsonObj.Length.Should().BeApproximately(10.0, 1e-12);

        var jsonPts = JsonSerializer.SerializeToElement(new[] { new { X = 0.0, Y = 2.0 }, new { X = 8.0, Y = 2.0 } });
        EdgeIntersectionCore.TryParseLine(jsonPts, "Line1", out var fromJsonPts, out var err9)
            .Should().BeTrue(err9);
        fromJsonPts.Length.Should().BeApproximately(8.0, 1e-12);

        var jsonFour = JsonSerializer.SerializeToElement(new[] { 1.0, 2.0, 4.0, 6.0 });
        EdgeIntersectionCore.TryParseLine(jsonFour, "Line1", out var fromJsonFour, out var err10)
            .Should().BeTrue(err10);
        fromJsonFour.Length.Should().BeApproximately(5.0, 1e-12);
    }

    [Fact]
    public void TryParseLine_NonFinite_Boolean_Incomplete_NullLegacyEntry_AndZeroLength_ShouldFailClosed()
    {
        // LineData 含 NaN / Infinity / 零长或 <= 1e-6 微退化线段必须全部拒绝
        EdgeIntersectionCore.TryParseLine(new LineData(float.NaN, 0, 10, 10), "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(new LineData(0, float.PositiveInfinity, 10, 10), "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(new LineData(0, 0, float.NegativeInfinity, 10), "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(new LineData(5, 5, 5, 5), "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(new LineData(0, 0, 1e-6f, 0), "Line1", out _, out _).Should().BeFalse();

        // 字典含 NaN / Infinity / 字符串 Infinity / bool / 残缺或跨族混搭键必须拒绝
        EdgeIntersectionCore.TryParseLine(
            new Dictionary<string, object> { ["StartX"] = double.PositiveInfinity, ["StartY"] = 0, ["EndX"] = 10, ["EndY"] = 10 },
            "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(
            new Dictionary<string, object> { ["StartX"] = "Infinity", ["StartY"] = 0, ["EndX"] = 10, ["EndY"] = 10 },
            "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(
            new Dictionary<string, object> { ["StartX"] = true, ["StartY"] = 0, ["EndX"] = 10, ["EndY"] = 10 },
            "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(
            new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["X2"] = 10.0, ["Y2"] = 10.0 },
            "Line1", out _, out _).Should().BeFalse();
        EdgeIntersectionCore.TryParseLine(
            new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 10.0 },
            "Line1", out _, out _).Should().BeFalse();

        // 非泛型 Hashtable 中含 null 值严禁静默替换为 0f！大小写冲突重复键严禁抛未捕获异常！
        var nullValueHashtable = new Hashtable
        {
            ["StartX"] = null,
            ["StartY"] = 0.0,
            ["EndX"] = 10.0,
            ["EndY"] = 10.0
        };
        EdgeIntersectionCore.TryParseLine(nullValueHashtable, "Line1", out _, out _).Should().BeFalse();

        var duplicateKeyHashtable = new Hashtable
        {
            ["StartX"] = 0.0,
            ["startx"] = 5.0,
            ["StartY"] = 0.0,
            ["EndX"] = 10.0,
            ["EndY"] = 10.0
        };
        EdgeIntersectionCore.TryParseLine(duplicateKeyHashtable, "Line1", out _, out var dupErr).Should().BeFalse();
        dupErr.Should().Contain("duplicate");

        // JSON 布尔或残缺字段必须拒绝
        var jsonWithBool = JsonDocument.Parse("""{"X1": true, "Y1": 0, "X2": 10, "Y2": 10}""").RootElement;
        EdgeIntersectionCore.TryParseLine(jsonWithBool, "Line1", out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryComputeGeometry_LargeCoordinateOffset_ShouldPreserveSubpixelPrecisionWithoutCatastrophicCancellation()
    {
        // 在 (1e8, 2e8) 大偏移坐标系下构造交点精确位于 (1e8 + 3.125, 2e8 + 7.875) 的两条斜线：
        // 旧代码因 float 截断（1e8 处 float ulp = 8.0 px！）与 x1*y2-y1*x2 二阶行列式相消，误差高达数像素乃至十余像素。
        const double baseX = 100_000_000.0;
        const double baseY = 200_000_000.0;
        const double expectedX = baseX + 3.125;
        const double expectedY = baseY + 7.875;

        // Line1 方向 (4, 3)，参数 t = 0.25 处通过 expected；长度 = 20
        var line1 = new EdgeLineSegment2D(
            expectedX - (0.25 * 16.0),
            expectedY - (0.25 * 12.0),
            expectedX + (0.75 * 16.0),
            expectedY + (0.75 * 12.0));

        // Line2 方向 (-3, 4)（与 Line1 严格垂直 90°），参数 u = 0.6 处通过 expected；长度 = 25
        var line2 = new EdgeLineSegment2D(
            expectedX - (0.6 * -15.0),
            expectedY - (0.6 * 20.0),
            expectedX + (0.4 * -15.0),
            expectedY + (0.4 * 20.0));

        EdgeIntersectionCore.TryComputeGeometry(line1, line2, EdgeIntersectionMode.SegmentOnly, out var result, out var error)
            .Should().BeTrue(error);

        result.HasIntersection.Should().BeTrue();
        result.SegmentsIntersect.Should().BeTrue();
        result.Point.X.Should().BeApproximately(expectedX, 1e-7);
        result.Point.Y.Should().BeApproximately(expectedY, 1e-7);
        result.AngleDegrees.Should().BeApproximately(90.0, 1e-12);
        result.ParameterT.Should().BeApproximately(0.25, 1e-9);
        result.ParameterU.Should().BeApproximately(0.60, 1e-9);

        // 大坐标下长度为 0.05 的短线段（旧代码转 float 后两端点坍缩为同一值误报退化）
        var shortHighOffsetDict1 = new Dictionary<string, object>
        {
            ["StartX"] = baseX,
            ["StartY"] = baseY - 0.025,
            ["EndX"] = baseX,
            ["EndY"] = baseY + 0.025
        };
        var shortHighOffsetDict2 = new Dictionary<string, object>
        {
            ["StartX"] = baseX - 0.025,
            ["StartY"] = baseY,
            ["EndX"] = baseX + 0.025,
            ["EndY"] = baseY
        };
        EdgeIntersectionCore.TryExecute(
                CreateOperator(("IntersectionMode", "SegmentOnly")),
                new Dictionary<string, object> { ["Line1"] = shortHighOffsetDict1, ["Line2"] = shortHighOffsetDict2 },
                out var shortRes,
                out var shortErr)
            .Should().BeTrue(shortErr);
        shortRes.HasIntersection.Should().BeTrue();
        shortRes.Point.X.Should().BeApproximately(baseX, 1e-8);
        shortRes.Point.Y.Should().BeApproximately(baseY, 1e-8);
    }

    [Fact]
    public void TryComputeGeometry_ScaleInvariantParallelGate_ShouldAcceptShortOrthogonalLinesAndRejectLongNearParallelNoise()
    {
        // 1. 短线段正交（长 2e-5 > 1e-6）：原始叉积仅 4e-10 <= 1e-9（旧代码误判平行），无量纲 |sin(90°)| = 1.0 必须精确相交
        var short1 = new EdgeLineSegment2D(-1e-5, 0.0, 1e-5, 0.0);
        var short2 = new EdgeLineSegment2D(0.0, -1e-5, 0.0, 1e-5);

        EdgeIntersectionCore.TryComputeGeometry(short1, short2, EdgeIntersectionMode.SegmentOnly, out var shortRes, out var err1)
            .Should().BeTrue(err1);
        shortRes.HasIntersection.Should().BeTrue();
        shortRes.SegmentsIntersect.Should().BeTrue();
        shortRes.AngleDegrees.Should().BeApproximately(90.0, 1e-12);
        shortRes.Point.X.Should().BeApproximately(0.0, 1e-15);
        shortRes.Point.Y.Should().BeApproximately(0.0, 1e-15);

        // 2. 超长线段（长 100000）带 1e-12 rad 级数值噪声微倾：原始叉积 = 1e10 * 1e-12 = 0.01 >> 1e-9（旧代码产生 1e14 远场伪交点），
        // 无量纲 |sin(theta)| = 1e-12 <= 1e-9 必须稳定拦截为平行无交点
        var long1 = new EdgeLineSegment2D(0.0, 0.0, 100_000.0, 0.0);
        var long2 = new EdgeLineSegment2D(0.0, 10.0, 100_000.0, 10.0 + 1e-7); // sin(theta) = 1e-12

        EdgeIntersectionCore.TryComputeGeometry(long1, long2, EdgeIntersectionMode.InfiniteLine, out var longRes, out var err2)
            .Should().BeTrue(err2);
        longRes.HasIntersection.Should().BeFalse();
        longRes.SegmentsIntersect.Should().BeFalse();
        longRes.Relation.Should().Be(EdgeIntersectionRelation.ParallelDisjoint);
        longRes.Point.Should().Be(new Position(0.0, 0.0));
    }

    [Fact]
    public void TryComputeGeometry_TJunction_SharedEndpoints_MicroBoundaryEpsilon_AndCollinearRelations_ShouldBeDeterministic()
    {
        // 1. 斜向长线段（长 2500 px）上的 T 型交点 + 1e-9 级浮点微误差边界：必须精确命中 SegmentOnly
        var mainBeam = new EdgeLineSegment2D(100.0, 200.0, 2100.0, 1700.0); // (dx, dy) = (2000, 1500), len = 2500
        var tPointX = 100.0 + (0.4 * 2000.0); // 900
        var tPointY = 200.0 + (0.4 * 1500.0); // 800
        // 沿法向 (-0.6, 0.8) 从 T 接触点微退 1e-9 * 100 = 1e-7 px（对应参数 u = -1e-9）
        var branchStartX = tPointX - (-0.6 * 1e-7);
        var branchStartY = tPointY - (0.8 * 1e-7);
        var branchEndX = tPointX + (-0.6 * 100.0);
        var branchEndY = tPointY + (0.8 * 100.0);
        var branch = new EdgeLineSegment2D(branchStartX, branchStartY, branchEndX, branchEndY);

        EdgeIntersectionCore.TryComputeGeometry(mainBeam, branch, EdgeIntersectionMode.SegmentOnly, out var tRes, out var tErr)
            .Should().BeTrue(tErr);
        tRes.HasIntersection.Should().BeTrue();
        tRes.SegmentsIntersect.Should().BeTrue();
        tRes.Point.X.Should().BeApproximately(tPointX, 1e-9);
        tRes.Point.Y.Should().BeApproximately(tPointY, 1e-9);
        tRes.AngleDegrees.Should().BeApproximately(90.0, 1e-12);

        // 2. L 型共端点（大坐标下严格零误差保持）
        var cornerX = 5_000_000.375;
        var cornerY = -3_000_000.625;
        var lArm1 = new EdgeLineSegment2D(cornerX, cornerY, cornerX + 50.0, cornerY + 10.0);
        var lArm2 = new EdgeLineSegment2D(cornerX, cornerY, cornerX - 10.0, cornerY + 50.0);

        EdgeIntersectionCore.TryComputeGeometry(lArm1, lArm2, EdgeIntersectionMode.SegmentOnly, out var lRes, out var lErr)
            .Should().BeTrue(lErr);
        lRes.HasIntersection.Should().BeTrue();
        lRes.SegmentsIntersect.Should().BeTrue();
        lRes.Point.X.Should().Be(cornerX);
        lRes.Point.Y.Should().Be(cornerY);

        // 3. 刚超出线段端点（t = 1 + 1e-4）在 SegmentOnly 下应拒绝线段命中但保留理论延长交点
        var nearMiss1 = new EdgeLineSegment2D(0.0, 0.0, 10.0, 0.0);
        var nearMiss2 = new EdgeLineSegment2D(10.001, -5.0, 10.001, 5.0);
        EdgeIntersectionCore.TryComputeGeometry(nearMiss1, nearMiss2, EdgeIntersectionMode.SegmentOnly, out var missRes, out _)
            .Should().BeTrue();
        missRes.HasIntersection.Should().BeFalse();
        missRes.SegmentsIntersect.Should().BeFalse();
        missRes.Relation.Should().Be(EdgeIntersectionRelation.IntersectingExtendedLines);
        missRes.Point.X.Should().BeApproximately(10.001, 1e-9);

        // 3b. 1e8 超长线段存在 0.05 px 真实 T 型间隙或平行间隙时，不得因归一化参数容差乘以长度而误判命中或共线
        var hugeBeam = new EdgeLineSegment2D(0.0, 0.0, 100_000_000.0, 0.0);
        var hugeBranchWithGap = new EdgeLineSegment2D(50_000_000.0, 0.05, 50_000_000.0, 100_000_000.0);
        EdgeIntersectionCore.TryComputeGeometry(hugeBeam, hugeBranchWithGap, EdgeIntersectionMode.SegmentOnly, out var hugeGapRes, out _)
            .Should().BeTrue();
        hugeGapRes.HasIntersection.Should().BeFalse();
        hugeGapRes.SegmentsIntersect.Should().BeFalse();

        var hugeParallelWithGap = new EdgeLineSegment2D(0.0, 0.05, 100_000_000.0, 0.05);
        EdgeIntersectionCore.TryComputeGeometry(hugeBeam, hugeParallelWithGap, EdgeIntersectionMode.SegmentOnly, out var hugeParRes, out _)
            .Should().BeTrue();
        hugeParRes.Relation.Should().Be(EdgeIntersectionRelation.ParallelDisjoint);

        // 4. 共线分离 vs 共线重叠：两种模式下均无唯一横截角点（HasIntersection=false, SegmentsIntersect=false, Point=(0,0)），且关系分类确定
        var col1 = new EdgeLineSegment2D(10.0, 20.0, 30.0, 20.0);
        var colSep = new EdgeLineSegment2D(40.0, 20.0, 60.0, 20.0);
        var colOverlap = new EdgeLineSegment2D(25.0, 20.0, 50.0, 20.0);

        foreach (var mode in new[] { EdgeIntersectionMode.InfiniteLine, EdgeIntersectionMode.SegmentOnly })
        {
            EdgeIntersectionCore.TryComputeGeometry(col1, colSep, mode, out var sepRes, out _).Should().BeTrue();
            sepRes.HasIntersection.Should().BeFalse();
            sepRes.SegmentsIntersect.Should().BeFalse();
            sepRes.Relation.Should().Be(EdgeIntersectionRelation.CollinearSeparated);
            sepRes.Point.Should().Be(new Position(0.0, 0.0));
            sepRes.AngleDegrees.Should().Be(0.0);

            EdgeIntersectionCore.TryComputeGeometry(col1, colOverlap, mode, out var ovRes, out _).Should().BeTrue();
            ovRes.HasIntersection.Should().BeFalse();
            ovRes.SegmentsIntersect.Should().BeFalse();
            ovRes.Relation.Should().Be(EdgeIntersectionRelation.CollinearOverlapping);
            ovRes.Point.Should().Be(new Position(0.0, 0.0));
            ovRes.AngleDegrees.Should().Be(0.0);
        }
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(15.0, 15.0)]
    [InlineData(45.0, 45.0)]
    [InlineData(90.0, 90.0)]
    [InlineData(120.0, 60.0)]
    [InlineData(165.0, 15.0)]
    [InlineData(180.0, 0.0)]
    [InlineData(-35.0, 35.0)]
    [InlineData(-145.0, 35.0)]
    public void TryComputeGeometry_UnorientedAngleFolding_ShouldMatchExactAcuteRightGroundTruth_WithoutNegativeZero(
        double rawDirectedDeg,
        double expectedUnorientedDeg)
    {
        var rad = rawDirectedDeg * (Math.PI / 180.0);
        var line1 = new EdgeLineSegment2D(0.0, 0.0, 100.0, 0.0);
        var line2 = new EdgeLineSegment2D(0.0, 10.0, 100.0 * Math.Cos(rad), 10.0 + (100.0 * Math.Sin(rad)));

        EdgeIntersectionCore.TryComputeGeometry(line1, line2, EdgeIntersectionMode.InfiniteLine, out var result, out var error)
            .Should().BeTrue(error);

        result.AngleDegrees.Should().BeApproximately(expectedUnorientedDeg, 1e-11);
        BitConverter.DoubleToInt64Bits(result.AngleDegrees).Should().NotBe(BitConverter.DoubleToInt64Bits(-0.0));
        BitConverter.DoubleToInt64Bits(result.Point.X).Should().NotBe(BitConverter.DoubleToInt64Bits(-0.0));
        BitConverter.DoubleToInt64Bits(result.Point.Y).Should().NotBe(BitConverter.DoubleToInt64Bits(-0.0));
    }

    [Fact]
    public void TryComputeGeometry_TinySubMicroDegreeAngle_ShouldPreserveAtan2PrecisionWhereAcosCollapses()
    {
        // theta = 1e-6 deg (~1.745e-8 rad)：cos(theta) = 1 - 1.52e-16 接近 double 机器精度极限，acos 严重失真，atan2 保持精确
        const double expectedDeg = 1e-6;
        var rad = expectedDeg * (Math.PI / 180.0);
        var line1 = new EdgeLineSegment2D(0.0, 0.0, 100.0, 0.0);
        var line2 = new EdgeLineSegment2D(0.0, 0.0, 100.0 * Math.Cos(rad), 100.0 * Math.Sin(rad));

        EdgeIntersectionCore.TryComputeGeometry(line1, line2, EdgeIntersectionMode.InfiniteLine, out var result, out var error)
            .Should().BeTrue(error);

        result.HasIntersection.Should().BeTrue();
        result.AngleDegrees.Should().BeApproximately(expectedDeg, 1e-13);
    }

    [Fact]
    public void LiangBarskyOverlayPlan_WithFarFieldIntersectionAt1e7_ShouldClampAllDrawCoordinatesWithinFixedPoint16384Bounds()
    {
        // 构造两条画面内近似平行微倾边线，真实延长线交点落在画面外约 (1e7, 200) 远场，
        // 验证 BuildOverlayPlan 不会发出越界圆标记，且所有裁剪后线段与延长虚线严格满足 [-16384, 16384] 防 XY_SHIFT=16 溢出。
        var line1 = new EdgeLineSegment2D(50.0, 200.0, 250.0, 200.0);
        // 在 x = 10,000,000 处与 y = 200 相交：斜率 = -100 / (1e7 - 50) ≈ -1e-5
        var slope = -100.0 / (10_000_000.0 - 50.0);
        var line2 = new EdgeLineSegment2D(
            50.0,
            300.0,
            250.0,
            300.0 + (200.0 * slope));

        EdgeIntersectionCore.TryComputeGeometry(line1, line2, EdgeIntersectionMode.InfiniteLine, out var result, out var error)
            .Should().BeTrue(error);
        result.HasIntersection.Should().BeTrue();
        result.Point.X.Should().BeApproximately(10_000_000.0, 1e-2);
        result.Point.Y.Should().BeApproximately(200.0, 1e-6);

        var plan = EdgeIntersectionCore.BuildOverlayPlan(result, imageWidth: 640, imageHeight: 480);
        plan.IsIntersectionVisible.Should().BeFalse("far-field intersection (1e7, 200) lies far outside safe viewport");
        plan.Markers.Should().BeEmpty();
        plan.Segments.Should().NotBeEmpty();
        plan.Segments.Should().Contain(s => s.Role == EdgeOverlayElementRole.ExtensionGuide);

        foreach (var seg in plan.Segments)
        {
            seg.StartX.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
            seg.StartY.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
            seg.EndX.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
            seg.EndY.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
        }

        plan.LabelAnchor.X.Should().BeInRange(0, 639);
        plan.LabelAnchor.Y.Should().BeInRange(0, 479);

        // 同时验证超大幅面图像（例如 40000x40000 线扫大图）中跨越 (-1e8, -1e8) -> (1e8, 1e8) 的线段裁剪亦被严格钳位在 ±16384
        var hugeViewport = EdgeIntersectionCore.CreateSafeViewport(40_000, 40_000);
        EdgeIntersectionCore.TryClipSegmentLiangBarsky(-1e8, -1e8, 1e8, 1e8, hugeViewport, out var clippedHuge)
            .Should().BeTrue();
        clippedHuge.StartX.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
        clippedHuge.StartY.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
        clippedHuge.EndX.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
        clippedHuge.EndY.Should().BeInRange(-EdgeIntersectionCore.SafeFixedPointDrawLimit, EdgeIntersectionCore.SafeFixedPointDrawLimit);
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("EdgeIntersection", OperatorType.EdgeIntersection, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "enum", value));
        }

        return op;
    }
}
